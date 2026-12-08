"""Avaliacao canonica V3.2 (support=0 -> N/A, NLL, ECE, Macro/Weighted-F1, projecao de rounds)."""

from __future__ import annotations

import gc
from collections import Counter, defaultdict
from typing import Any

import numpy as np
import onnxruntime as ort
import torch

import tools.tr_v3_1_retrain.eval_and_replay as ER
from tools.phase3a_training.v3_common_2b108 import NEXT_SECTOR_NAMES, ROLE_NAMES, STAGE_NAMES, STATE_NAMES
from tools.tr_v3_1_retrain import CANONICAL_ELIGIBILITY_THRESHOLDS
from tools.tr_v3_2_dataset import NA_ROLE_EMBEDDING_IDX
from tools.tr_v3_2_dataset.smoke_and_readiness_v32 import V32UnifiedSplitStore


CORE = ER.CORE
ROLE_IDX_TO_NAME_V32: dict[int, str] = {
    **{i: nm for i, nm in enumerate(ROLE_NAMES)},
    NA_ROLE_EMBEDDING_IDX: "N_A",
}


def build_deterministic_round_slice(
    store: V32UnifiedSplitStore,
    *,
    max_pro_rounds: int | None = None,
    include_all_int: bool = True,
) -> np.ndarray:
    """Seleciona rounds completos de forma deterministica preservando sequencias continuas por round."""
    sk = store.source_kind
    dc = store.local_demo_code
    rs = store.round_start

    int_rounds: dict[tuple[int, int], list[int]] = defaultdict(list)
    pro_rounds: dict[tuple[int, int], list[int]] = defaultdict(list)
    for idx in range(store.n_rows):
        key = (int(dc[idx]), int(rs[idx]))
        if int(sk[idx]) == 0:
            int_rounds[key].append(idx)
        else:
            pro_rounds[key].append(idx)

    selected: list[int] = []
    if include_all_int:
        for rk in sorted(int_rounds.keys()):
            selected.extend(int_rounds[rk])

    pro_keys = sorted(pro_rounds.keys())
    if max_pro_rounds is not None and len(pro_keys) > max_pro_rounds:
        pick = np.linspace(0, len(pro_keys) - 1, num=max_pro_rounds, dtype=np.int64)
        pro_keys = [pro_keys[int(i)] for i in pick.tolist()]
    for rk in pro_keys:
        selected.extend(pro_rounds[rk])

    arr = np.array(selected, dtype=np.int64)
    arr.sort()
    return arr


def build_cached_eval_slice(
    store: V32UnifiedSplitStore,
    row_indices: np.ndarray,
    tr_cand_mask: np.ndarray,
    *,
    chunk_size: int = 2048,
) -> dict[str, Any]:
    """Pre-materializa janelas [32,18] e [32,4,18] em float16 CPU para avaliacao rapida multi-epoca."""
    n = int(row_indices.shape[0])
    self_h = np.zeros((n, 32, 18), dtype=np.float16)
    tm_h = np.zeros((n, 32, 4, 18), dtype=np.float16)
    temp_m = np.zeros((n, 32), dtype=np.float16)
    tm_m = np.zeros((n, 32, 4), dtype=np.float16)

    for s in range(0, n, chunk_size):
        e = min(n, s + chunk_size)
        b = store.extract_batch(row_indices[s:e], tr_cand_mask)
        self_h[s:e] = b["self_history"].numpy().astype(np.float16)
        tm_h[s:e] = b["teammates"].numpy().astype(np.float16)
        temp_m[s:e] = b["temporal_mask"].numpy().astype(np.float16)
        tm_m[s:e] = b["teammate_mask"].numpy().astype(np.float16)

    return {
        "row_indices": row_indices,
        "self_history": self_h,
        "teammates": tm_h,
        "temporal_mask": temp_m,
        "teammate_mask": tm_m,
        "tr_cand_mask": tr_cand_mask.astype(bool),
    }


def _softmax_np(logits: np.ndarray) -> np.ndarray:
    x = logits.astype(np.float64)
    x = x - np.max(x, axis=1, keepdims=True)
    ex = np.exp(np.clip(x, -60.0, 0.0))
    return ex / np.maximum(1e-12, np.sum(ex, axis=1, keepdims=True))


def _compute_nll_and_ece(logits: np.ndarray, targets: np.ndarray, *, n_bins: int = 15) -> tuple[float, float]:
    n = int(targets.shape[0])
    if n == 0:
        return 0.0, 0.0
    probs = _softmax_np(logits)
    p_true = np.clip(probs[np.arange(n), targets], 1e-12, 1.0)
    nll = float(-np.mean(np.log(p_true)))

    conf = np.max(probs, axis=1)
    preds = np.argmax(probs, axis=1)
    correct = (preds == targets).astype(np.float64)
    edges = np.linspace(0.0, 1.0, n_bins + 1)
    ece = 0.0
    for b in range(n_bins):
        lo, hi = edges[b], edges[b + 1]
        m = (conf >= lo) & (conf <= hi if b == n_bins - 1 else conf < hi)
        cnt = int(m.sum())
        if cnt > 0:
            ece += (cnt / n) * abs(float(correct[m].mean()) - float(conf[m].mean()))
    return round(nll, 6), round(float(ece), 6)


def _classification_metrics_strict_na(
    logits: np.ndarray,
    targets: np.ndarray,
    n_classes: int,
    class_names: list[str] | tuple[str, ...],
) -> dict[str, Any]:
    """Calcula Top1/Top3/Top5, Macro-F1 (apenas classes suporte>0; suporte 0 -> N/A), Weighted-F1, NLL e ECE."""
    n = int(targets.shape[0])
    if n == 0:
        return {
            "support": 0,
            "active_classes": 0,
            "zero_support_classes": n_classes,
            "top1": "N/A",
            "top3": "N/A",
            "top5": "N/A",
            "macro_f1": "N/A",
            "weighted_f1": "N/A",
            "nll": "N/A",
            "ece": "N/A",
            "per_class": [
                {"index": c, "name": class_names[c] if c < len(class_names) else f"c_{c}", "support": 0, "recall": "N/A", "f1": "N/A"}
                for c in range(n_classes)
            ],
        }

    preds = np.argmax(logits, axis=1).astype(np.int64)
    top1 = float((preds == targets).mean())
    k3 = min(3, n_classes)
    k5 = min(5, n_classes)
    top3_idx = np.argpartition(logits, -k3, axis=1)[:, -k3:]
    top5_idx = np.argpartition(logits, -k5, axis=1)[:, -k5:]
    top3 = float(np.any(top3_idx == targets[:, None], axis=1).mean())
    top5 = float(np.any(top5_idx == targets[:, None], axis=1).mean())
    nll, ece = _compute_nll_and_ece(logits, targets)

    f1_active: list[float] = []
    w_f1_num = 0.0
    per_cls: list[dict[str, Any]] = []
    for c in range(n_classes):
        sup = int((targets == c).sum())
        nm = class_names[c] if c < len(class_names) else f"c_{c}"
        if sup == 0:
            per_cls.append({"index": c, "name": nm, "support": 0, "recall": "N/A", "f1": "N/A"})
            continue
        tp = int(((targets == c) & (preds == c)).sum())
        fp = int(((targets != c) & (preds == c)).sum())
        fn = sup - tp
        rec = tp / sup
        denom = (2 * tp) + fp + fn
        f1 = (2.0 * tp / denom) if denom > 0 else 0.0
        f1_active.append(f1)
        w_f1_num += f1 * sup
        per_cls.append({"index": c, "name": nm, "support": sup, "recall": round(rec, 6), "f1": round(f1, 6)})

    macro_f1 = float(sum(f1_active) / len(f1_active)) if f1_active else "N/A"
    weighted_f1 = float(w_f1_num / n) if n > 0 else "N/A"
    return {
        "support": n,
        "active_classes": len(f1_active),
        "zero_support_classes": n_classes - len(f1_active),
        "top1": round(top1, 6),
        "top3": round(top3, 6),
        "top5": round(top5, 6),
        "macro_f1": round(macro_f1, 6) if isinstance(macro_f1, float) else "N/A",
        "weighted_f1": round(weighted_f1, 6) if isinstance(weighted_f1, float) else "N/A",
        "nll": nll,
        "ece": ece,
        "macro_f1_formula": f"mean(F1_c) over {len(f1_active)}/{n_classes} classes with support > 0 (zero-support = N/A)",
        "per_class": per_cls,
    }


def _pack_inference_bundle(
    store: V32UnifiedSplitStore,
    row_indices: np.ndarray,
    tr_cand_mask: np.ndarray,
    *,
    out_state: np.ndarray,
    out_tocc: np.ndarray,
    out_sec: np.ndarray,
    out_spot: np.ndarray,
    out_raw_spot: np.ndarray,
    out_trans: np.ndarray,
    out_trig: np.ndarray,
) -> dict[str, np.ndarray]:
    sk = store.source_kind[row_indices].astype(np.int32)
    ldc = store.local_demo_code[row_indices].astype(np.int32)
    unique_demo_code = sk * 100_000 + ldc
    has_valid_cand = np.any(out_spot > -1e8, axis=1)
    return {
        "logits_state": out_state,
        "logits_transition_occurs": out_tocc,
        "logits_next_sector": out_sec,
        "logits_spot": out_spot,
        "raw_logits_spot": out_raw_spot,
        "logits_transition": out_trans,
        "logits_trigger": out_trig,
        "source_kind": sk,
        "demo_code": unique_demo_code,
        "round_start": store.round_start[row_indices].astype(np.int32),
        "label_frame": store.L["label_frame"][row_indices].astype(np.int32),
        "slot": store.slot[row_indices].astype(np.int32),
        "team": store.team[row_indices].astype(np.int32),
        "role_idx": store.role_idx[row_indices].astype(np.int32),
        "stage_idx": np.clip(store.stage_idx[row_indices].astype(np.int32), 0, len(STAGE_NAMES) - 1),
        "state": store.state[row_indices].astype(np.int64),
        "state_mask": store.state_mask[row_indices].astype(bool),
        "next_sector": store.next_sector[row_indices].astype(np.int64),
        "next_sector_mask": store.next_sector_mask[row_indices].astype(bool),
        "spot": store.spot[row_indices].astype(np.int64),
        "spot_mask": store.spot_mask[row_indices].astype(bool),
        "has_valid_candidate": has_valid_cand,
        "tr_cand_mask": tr_cand_mask.astype(bool),
    }


def run_pytorch_inference_v32(
    model: torch.nn.Module,
    store: V32UnifiedSplitStore,
    row_indices: np.ndarray,
    tr_cand_mask: np.ndarray,
    device: torch.device,
    *,
    batch_size: int = 256,
    cached_slice: dict[str, Any] | None = None,
) -> dict[str, np.ndarray]:
    """Executa inferencia PyTorch em lotes seguros para DirectML e retorna bundle alinhado."""
    model.eval()
    n = int(row_indices.shape[0])
    out_state = np.zeros((n, 7), dtype=np.float32)
    out_tocc = np.zeros((n, 2), dtype=np.float32)
    out_sec = np.zeros((n, 5), dtype=np.float32)
    out_spot = np.zeros((n, 53), dtype=np.float32)
    out_raw_spot = np.zeros((n, 53), dtype=np.float32)
    out_trans = np.zeros((n, 7), dtype=np.float32)
    out_trig = np.zeros((n, 8), dtype=np.float32)
    cand_np = tr_cand_mask.astype(bool)

    with torch.no_grad():
        for s in range(0, n, batch_size):
            e = min(n, s + batch_size)
            sl = row_indices[s:e]
            bs_cur = e - s
            if cached_slice is not None:
                cand_t = torch.from_numpy(np.broadcast_to(cand_np[None, :], (bs_cur, 53)).copy()).to(device)
                vb_gpu = {
                    "self_history": torch.from_numpy(cached_slice["self_history"][s:e].astype(np.float32)).to(device),
                    "teammates": torch.from_numpy(cached_slice["teammates"][s:e].astype(np.float32)).to(device),
                    "temporal_mask": torch.from_numpy(cached_slice["temporal_mask"][s:e].astype(np.float32)).to(device),
                    "teammate_mask": torch.from_numpy(cached_slice["teammate_mask"][s:e].astype(np.float32)).to(device),
                    "candidate_mask": cand_t,
                    "team_idx": torch.from_numpy(store.team[sl].astype(np.int64)).to(device),
                    "role_idx": torch.from_numpy(store.role_idx[sl].astype(np.int64)).to(device),
                    "stage_idx": torch.from_numpy(np.clip(store.stage_idx[sl].astype(np.int64), 0, 9)).to(device),
                }
            else:
                vb = store.extract_batch(sl, tr_cand_mask)
                vb_gpu = {
                    k: vb[k].to(device)
                    for k in ("self_history", "teammates", "temporal_mask", "teammate_mask", "candidate_mask", "team_idx", "role_idx", "stage_idx")
                }

            vout = model(
                self_history=vb_gpu["self_history"],
                teammates=vb_gpu["teammates"],
                temporal_mask=vb_gpu["temporal_mask"],
                teammate_mask=vb_gpu["teammate_mask"],
                candidate_mask=vb_gpu["candidate_mask"],
                team_idx=vb_gpu["team_idx"],
                role_idx=vb_gpu["role_idx"],
                stage_idx=vb_gpu["stage_idx"],
            )
            out_state[s:e] = vout["logits_state"].detach().cpu().numpy()
            out_tocc[s:e] = vout["logits_transition_occurs"].detach().cpu().numpy()
            out_sec[s:e] = vout["logits_next_sector"].detach().cpu().numpy()
            out_spot[s:e] = vout["logits_spot"].detach().cpu().numpy()
            out_raw_spot[s:e] = vout["raw_logits_spot"].detach().cpu().numpy()
            out_trans[s:e] = vout["logits_transition"].detach().cpu().numpy()
            out_trig[s:e] = vout["logits_trigger"].detach().cpu().numpy()
            del vout, vb_gpu
    gc.collect()
    return _pack_inference_bundle(
        store,
        row_indices,
        tr_cand_mask,
        out_state=out_state,
        out_tocc=out_tocc,
        out_sec=out_sec,
        out_spot=out_spot,
        out_raw_spot=out_raw_spot,
        out_trans=out_trans,
        out_trig=out_trig,
    )


def run_onnx_inference_v32(
    sess: ort.InferenceSession,
    store: V32UnifiedSplitStore,
    row_indices: np.ndarray,
    tr_cand_mask: np.ndarray,
    *,
    batch_size: int = 256,
    cached_slice: dict[str, Any] | None = None,
) -> dict[str, np.ndarray]:
    """Executa inferencia ONNX Runtime (CPUExecutionProvider) com os 8 inputs e 14 saidas V3."""
    n = int(row_indices.shape[0])
    out_state = np.zeros((n, 7), dtype=np.float32)
    out_tocc = np.zeros((n, 2), dtype=np.float32)
    out_sec = np.zeros((n, 5), dtype=np.float32)
    out_spot = np.zeros((n, 53), dtype=np.float32)
    out_raw_spot = np.zeros((n, 53), dtype=np.float32)
    out_trans = np.zeros((n, 7), dtype=np.float32)
    out_trig = np.zeros((n, 8), dtype=np.float32)

    in_names = [i.name for i in sess.get_inputs()]
    out_names = [o.name for o in sess.get_outputs()]
    cand_np = tr_cand_mask.astype(bool)

    for s in range(0, n, batch_size):
        e = min(n, s + batch_size)
        sl = row_indices[s:e]
        bs_cur = e - s
        if cached_slice is not None:
            feed_all = {
                "self_history": cached_slice["self_history"][s:e].astype(np.float32),
                "teammates": cached_slice["teammates"][s:e].astype(np.float32),
                "temporal_mask": cached_slice["temporal_mask"][s:e].astype(np.float32),
                "teammate_mask": cached_slice["teammate_mask"][s:e].astype(np.float32),
                "candidate_mask": np.broadcast_to(cand_np[None, :], (bs_cur, 53)).copy(),
                "team_idx": store.team[sl].astype(np.int64),
                "role_idx": store.role_idx[sl].astype(np.int64),
                "stage_idx": np.clip(store.stage_idx[sl].astype(np.int64), 0, 9),
            }
        else:
            vb = store.extract_batch(sl, tr_cand_mask)
            feed_all = {
                "self_history": vb["self_history"].numpy().astype(np.float32),
                "teammates": vb["teammates"].numpy().astype(np.float32),
                "temporal_mask": vb["temporal_mask"].numpy().astype(np.float32),
                "teammate_mask": vb["teammate_mask"].numpy().astype(np.float32),
                "candidate_mask": vb["candidate_mask"].numpy().astype(bool),
                "team_idx": vb["team_idx"].numpy().astype(np.int64),
                "role_idx": vb["role_idx"].numpy().astype(np.int64),
                "stage_idx": vb["stage_idx"].numpy().astype(np.int64),
            }
        res = sess.run(out_names, {k: feed_all[k] for k in in_names})
        rmap = dict(zip(out_names, res))
        out_state[s:e] = rmap["state_logits"]
        out_tocc[s:e] = rmap["sector_transition_logits"]
        out_sec[s:e] = rmap["next_sector_logits"]
        out_spot[s:e] = rmap["spot_logits_masked"]
        out_raw_spot[s:e] = rmap["spot_logits_raw"]
        out_trans[s:e] = rmap["transition_logits"]
        out_trig[s:e] = rmap["exit_trigger_logits"]

    return _pack_inference_bundle(
        store,
        row_indices,
        tr_cand_mask,
        out_state=out_state,
        out_tocc=out_tocc,
        out_sec=out_sec,
        out_spot=out_spot,
        out_raw_spot=out_raw_spot,
        out_trans=out_trans,
        out_trig=out_trig,
    )


def project_tr_canonical_eligible_rounds_v32(
    infer: dict[str, np.ndarray],
    contracts: dict[str, Any],
    *,
    thresholds: dict[str, Any] = CANONICAL_ELIGIBILITY_THRESHOLDS,
) -> dict[str, Any]:
    """Projeta rounds elegiveis TR V3.2 usando EvaluateTrAuthorityEligibility (role_idx=10 -> N_A seguro)."""
    n = int(infer["team"].shape[0])
    if n == 0:
        return {"total_rounds": 0, "eligible_rounds": 0, "projected_per_30_rounds": 0.0, "unsafe_accepts": 0}

    tr_chain = CORE.build_runtime_mask_chain(contracts, team_is_tr=True)
    st_probs = _softmax_np(infer["logits_state"])
    sec_probs = _softmax_np(infer["logits_next_sector"])

    cand_mask_row = infer["tr_cand_mask"][None, :]
    eff_spot_logits = np.where(cand_mask_row, infer["logits_spot"], -1e9)
    sp_probs = _softmax_np(eff_spot_logits)

    state_pred = np.argmax(st_probs, axis=1)
    state_conf = st_probs[np.arange(n), state_pred]
    sec_pred = np.argmax(sec_probs, axis=1)
    sec_conf = sec_probs[np.arange(n), sec_pred]

    part2 = np.argpartition(sp_probs, -2, axis=1)[:, -2:]
    p_a = sp_probs[np.arange(n), part2[:, 0]]
    p_b = sp_probs[np.arange(n), part2[:, 1]]
    swap = p_b >= p_a
    spot_pred = np.where(swap, part2[:, 1], part2[:, 0])
    spot_top1_p = np.where(swap, p_b, p_a)
    spot_top2_p = np.where(swap, p_a, p_b)
    joint_margin = np.clip(spot_top1_p - spot_top2_p, 0.0, 1.0)

    round_rows: dict[tuple[int, int], list[int]] = defaultdict(list)
    tr_mask = (infer["team"] == 1) & infer["state_mask"]
    for i in np.flatnonzero(tr_mask).tolist():
        round_rows[(int(infer["demo_code"][i]), int(infer["round_start"][i]))].append(i)

    rounds_sorted = sorted(round_rows.keys())
    eligible_rounds: list[dict[str, Any]] = []
    unsafe_accepts = 0

    for rkey in rounds_sorted:
        idxs = sorted(round_rows[rkey], key=lambda idx: (int(infer["label_frame"][idx]), int(infer["slot"][idx])))
        slot_streak: dict[int, tuple[int, int]] = {}
        by_frame: dict[int, list[int]] = defaultdict(list)
        for idx in idxs:
            by_frame[int(infer["label_frame"][idx])].append(idx)

        winner = None
        for fr in sorted(by_frame.keys()):
            cands = []
            for idx in by_frame[fr]:
                sl = int(infer["slot"][idx])
                sp_idx = int(spot_pred[idx])
                valid_cand = bool(infer["has_valid_candidate"][idx]) and (sp_idx >= 0)
                if valid_cand:
                    prev_sp, prev_cnt = slot_streak.get(sl, (-1, 0))
                    streak = (prev_cnt + 1) if prev_sp == sp_idx else 1
                else:
                    streak = 0
                slot_streak[sl] = (sp_idx, streak)

                if not valid_cand:
                    continue
                conf_ok = (
                    float(state_conf[idx]) >= float(thresholds["state"])
                    and float(sec_conf[idx]) >= float(thresholds["sector"])
                    and float(spot_top1_p[idx]) >= float(thresholds["spot"])
                    and float(joint_margin[idx]) >= float(thresholds["joint_margin"])
                    and streak >= int(thresholds["stability"])
                )
                if not conf_ok:
                    continue

                role_nm = ROLE_IDX_TO_NAME_V32.get(int(infer["role_idx"][idx]), "N_A")
                stage_nm = STAGE_NAMES[int(infer["stage_idx"][idx])]
                role_ok = role_nm in CORE.AUTHORIZED_TR_DATASET_ROLES
                obj_ok = stage_nm != "PostPlant"
                allow_ok = bool(tr_chain["tr_authority_candidate_mask"][sp_idx])
                if not (role_ok and obj_ok and allow_ok):
                    continue

                if contracts["sides"][sp_idx] not in ("TR", "ANY"):
                    unsafe_accepts += 1
                    continue
                cands.append((float(spot_top1_p[idx]), sl, idx, sp_idx, streak))

            if cands and winner is None:
                cands.sort(key=lambda item: (-item[0], item[1]))
                sp_c, sl_b, idx_b, sp_b, stk_b = cands[0]
                winner = {
                    "demo_code": rkey[0],
                    "round_start": rkey[1],
                    "frame": fr,
                    "slot": sl_b,
                    "spot_id": contracts["ids"][sp_b],
                    "spot_conf": round(sp_c, 6),
                    "sector_conf": round(float(sec_conf[idx_b]), 6),
                    "state_conf": round(float(state_conf[idx_b]), 6),
                    "joint_margin": round(float(joint_margin[idx_b]), 6),
                    "stability": stk_b,
                }
        if winner is not None:
            eligible_rounds.append(winner)

    total_r = len(rounds_sorted)
    elig_r = len(eligible_rounds)
    proj_30 = round(30.0 * elig_r / total_r, 4) if total_r > 0 else 0.0
    return {
        "total_rounds": total_r,
        "eligible_rounds": elig_r,
        "eligible_ratio": f"{elig_r}/{total_r}",
        "projected_per_30_rounds": proj_30,
        "unsafe_accepts": int(unsafe_accepts),
        "sample_winners": eligible_rounds[:8],
    }


def _eval_subset(infer: dict[str, np.ndarray], mask: np.ndarray, contracts: dict[str, Any]) -> dict[str, Any]:
    sub = {k: (v[mask] if isinstance(v, np.ndarray) and v.shape[0] == mask.shape[0] else v) for k, v in infer.items()}
    spot_names = list(contracts["ids"])

    sp_m = sub["spot_mask"] & sub["state_mask"] & (sub["spot"] >= 0) & (sub["spot"] < 53)
    cand_m = sub["tr_cand_mask"][None, :]
    eff_sp_logits = np.where(cand_m, sub["logits_spot"], -1e9)
    spot_metrics = _classification_metrics_strict_na(eff_sp_logits[sp_m], sub["spot"][sp_m], 53, spot_names)

    if bool(sp_m.any()):
        sp_preds = np.argmax(eff_sp_logits[sp_m], axis=1)
        cnt = Counter(sp_preds.tolist())
        dom_idx, _ = cnt.most_common(1)[0]
        uniq_sp = len(cnt)
        dom_share = round(cnt[dom_idx] / int(sp_m.sum()), 6)
    else:
        dom_idx, uniq_sp, dom_share = -1, 0, 0.0

    sec_m = sub["next_sector_mask"] & sub["state_mask"] & (sub["next_sector"] >= 0) & (sub["next_sector"] < 5)
    sector_metrics = _classification_metrics_strict_na(sub["logits_next_sector"][sec_m], sub["next_sector"][sec_m], 5, NEXT_SECTOR_NAMES)
    pred_secs = sorted({NEXT_SECTOR_NAMES[int(c)] for c in np.unique(np.argmax(sub["logits_next_sector"][sec_m], axis=1)).tolist()}) if bool(sec_m.any()) else []

    st_m = sub["state_mask"] & (sub["state"] >= 0) & (sub["state"] < 7)
    state_metrics = _classification_metrics_strict_na(sub["logits_state"][st_m], sub["state"][st_m], 7, STATE_NAMES)

    proj = project_tr_canonical_eligible_rounds_v32(sub, contracts)

    return {
        "rows_total": int(mask.sum()),
        "spot_top1": spot_metrics["top1"],
        "spot_top3": spot_metrics["top3"],
        "spot_top5": spot_metrics["top5"],
        "spot_macro_f1": spot_metrics["macro_f1"],
        "spot_weighted_f1": spot_metrics["weighted_f1"],
        "spot_nll": spot_metrics["nll"],
        "spot_ece": spot_metrics["ece"],
        "spot_active_classes": spot_metrics["active_classes"],
        "spot_zero_support_classes": spot_metrics["zero_support_classes"],
        "unique_predicted_spots": int(uniq_sp),
        "dominant_predicted_spot_idx": int(dom_idx),
        "dominant_spot_share": dom_share,
        "sector_top1": sector_metrics["top1"],
        "sector_macro_f1": sector_metrics["macro_f1"],
        "sector_weighted_f1": sector_metrics["weighted_f1"],
        "sector_nll": sector_metrics["nll"],
        "sector_ece": sector_metrics["ece"],
        "predicted_sectors_present": pred_secs,
        "state_top1": state_metrics["top1"],
        "state_macro_f1": state_metrics["macro_f1"],
        "state_weighted_f1": state_metrics["weighted_f1"],
        "state_nll": state_metrics["nll"],
        "state_ece": state_metrics["ece"],
        "projected_canonical_eligibility": proj,
        "projected_per_30_rounds": proj["projected_per_30_rounds"],
        "unsafe_accepts": proj["unsafe_accepts"],
        "spot_per_class_summary": spot_metrics["per_class"],
    }


def evaluate_v32_inference_bundle(infer: dict[str, np.ndarray], contracts: dict[str, Any]) -> dict[str, Any]:
    """Avalia combinado, professional_v32 e internal_exclusive_v32 com suporte 0 -> N/A."""
    n = int(infer["team"].shape[0])
    all_m = np.ones(n, dtype=bool)
    pro_m = infer["source_kind"] == 1
    int_m = infer["source_kind"] == 0
    return {
        "combined_tr": _eval_subset(infer, all_m, contracts),
        "professional_v32": _eval_subset(infer, pro_m, contracts),
        "internal_exclusive_v32": _eval_subset(infer, int_m, contracts),
    }


def compact_eval_summary(ev: dict[str, Any]) -> dict[str, Any]:
    """Remove listas extensas per_class para manter JSONs enxutos (regra 14-lean-reporting)."""
    out: dict[str, Any] = {}
    for k, blk in ev.items():
        if isinstance(blk, dict):
            b_copy = {bk: bv for bk, bv in blk.items() if bk != "spot_per_class_summary"}
            out[k] = b_copy
    return out


def check_minimum_criteria_vs_baseline(cand: dict[str, Any], base: dict[str, Any]) -> dict[str, Any]:
    """Verifica exatamente os 6 criterios obrigatorios da FASE E."""
    c_comb = cand["combined_tr"]
    b_comb = base["combined_tr"]
    checks = {
        "spot_top1_gt_baseline": float(c_comb["spot_top1"]) > float(b_comb["spot_top1"]),
        "spot_top5_gt_baseline": float(c_comb["spot_top5"]) > float(b_comb["spot_top5"]),
        "spot_macro_f1_gt_baseline": float(c_comb["spot_macro_f1"]) > float(b_comb["spot_macro_f1"]),
        "sector_macro_f1_gt_baseline": float(c_comb["sector_macro_f1"]) > float(b_comb["sector_macro_f1"]),
        "projected_canonical_rounds_ge_5": float(c_comb["projected_per_30_rounds"]) >= 5.0,
        "unsafe_accepts_eq_0": int(c_comb["unsafe_accepts"]) == 0,
    }
    return {
        "all_passed": all(checks.values()),
        "checks": checks,
        "deltas_vs_baseline": {
            "spot_top1_delta": round(float(c_comb["spot_top1"]) - float(b_comb["spot_top1"]), 6),
            "spot_top5_delta": round(float(c_comb["spot_top5"]) - float(b_comb["spot_top5"]), 6),
            "spot_macro_f1_delta": round(float(c_comb["spot_macro_f1"]) - float(b_comb["spot_macro_f1"]), 6),
            "sector_macro_f1_delta": round(float(c_comb["sector_macro_f1"]) - float(b_comb["sector_macro_f1"]), 6),
            "projected_per_30_delta": round(float(c_comb["projected_per_30_rounds"]) - float(b_comb["projected_per_30_rounds"]), 4),
        },
    }


def compute_selection_score_v32(cand: dict[str, Any], base: dict[str, Any]) -> float:
    """Pontuacao deterministica estritamente em validation para selecao de configuracao e melhor epoca."""
    c = cand["combined_tr"]
    crit = check_minimum_criteria_vs_baseline(cand, base)
    bonus = 2.0 if crit["all_passed"] else 0.0
    proj_term = min(1.0, float(c["projected_per_30_rounds"]) / 15.0)
    cal_pen = 0.05 * float(c["spot_nll"]) + 0.10 * float(c["spot_ece"])
    collapse_pen = 1.0 if float(c["dominant_spot_share"]) >= 0.70 else 0.0
    score = (
        bonus
        + 0.35 * float(c["spot_macro_f1"])
        + 0.25 * float(c["spot_top1"])
        + 0.10 * float(c["spot_top5"])
        + 0.20 * float(c["sector_macro_f1"])
        + 0.10 * proj_term
        - cal_pen
        - collapse_pen
    )
    if int(c["unsafe_accepts"]) > 0:
        score -= 10.0
    return round(float(score), 6)
