"""FASE I / J / M: Avaliacao canonica TR (support=0 -> N/A) e projecao causal de elegibilidade."""

from __future__ import annotations

import sys
import types
from collections import Counter, defaultdict
from pathlib import Path
from typing import Any

import numpy as np
import torch

from . import BASELINE_TR_THRESHOLDS_VAL, CANONICAL_ELIGIBILITY_THRESHOLDS, REPO_ROOT

PHASE3A_DIR = REPO_ROOT / "tools" / "phase3a_training"
if str(PHASE3A_DIR) not in sys.path:
    sys.path.insert(0, str(PHASE3A_DIR))

try:
    import scipy  # noqa: F401
except ModuleNotFoundError:
    def _scipy_unavailable(*args: Any, **kwargs: Any) -> Any:
        raise RuntimeError("scipy.optimize unavailable in DirectML venv")

    _scipy_mod = types.ModuleType("scipy")
    _scipy_opt = types.ModuleType("scipy.optimize")
    _scipy_opt.minimize = _scipy_unavailable  # type: ignore[attr-defined]
    _scipy_opt.minimize_scalar = _scipy_unavailable  # type: ignore[attr-defined]
    _scipy_mod.optimize = _scipy_opt  # type: ignore[attr-defined]
    sys.modules.setdefault("scipy", _scipy_mod)
    sys.modules.setdefault("scipy.optimize", _scipy_opt)

import tr_confidence_calibration_core_2b1020 as CORE  # noqa: E402
import v3_common_2b108 as C  # noqa: E402


def project_tr_canonical_eligible_rounds(
    infer: dict[str, np.ndarray],
    contracts: dict[str, Any],
    *,
    spot_mask_override: np.ndarray | None = None,
    thresholds: dict[str, Any] = CANONICAL_ELIGIBILITY_THRESHOLDS,
    cadence_step_frames: int = 4,
) -> dict[str, Any]:
    """Projeta rounds canonicamente elegiveis no lado TR aplicando EvaluateTrAuthorityEligibility + 1 winner/round."""
    n = int(infer["team"].shape[0])
    if n == 0:
        return {"total_rounds": 0, "eligible_rounds": 0, "projected_per_30_rounds": 0.0, "unsafe_accepts": 0}

    dec = CORE.compute_decoded_and_stability(infer, contracts, spot_mask_override=spot_mask_override)
    tr_chain = CORE.build_runtime_mask_chain(contracts, team_is_tr=True)
    spot_sec_idx = CORE._spot_sector_indices(contracts)

    # Identifica rounds unicos com dados TR ordenados deterministicamente
    round_rows: dict[tuple[int, int], list[int]] = defaultdict(list)
    tr_mask = infer["team"] == 1
    for i in np.where(tr_mask)[0].tolist():
        rkey = (int(infer["demo_code"][i]), int(infer["round_start"][i]))
        round_rows[rkey].append(i)

    rounds_sorted = sorted(round_rows.keys())
    role_names_arr = C.ROLE_NAMES
    stage_names_arr = C.STAGE_NAMES

    eligible_rounds: list[dict[str, Any]] = []
    unsafe_accepts = 0
    total_eligible_ticks = 0

    for rkey in rounds_sorted:
        idxs = sorted(round_rows[rkey], key=lambda idx: (int(infer["label_frame"][idx]), int(infer["slot"][idx])))
        # Subamostrar para ~4Hz quando label_frame vier em passo denso (cadence_step_frames)
        frames_sorted = sorted({int(infer["label_frame"][idx]) for idx in idxs})
        if cadence_step_frames > 1 and len(frames_sorted) > 10:
            # Manter todos os frames espacados >= cadence_step_frames (ou todos se dataset ja thinned)
            med_step = float(np.median(np.diff(frames_sorted)))
            if med_step < cadence_step_frames:
                kept_frames = []
                last_f = -10**9
                for f in frames_sorted:
                    if f - last_f >= cadence_step_frames:
                        kept_frames.append(f)
                        last_f = f
                kept_set = set(kept_frames)
                idxs = [idx for idx in idxs if int(infer["label_frame"][idx]) in kept_set]

        slot_streak: dict[int, tuple[int, int]] = {}
        by_frame: dict[int, list[int]] = defaultdict(list)
        for idx in idxs:
            by_frame[int(infer["label_frame"][idx])].append(idx)

        winner = None
        for fr in sorted(by_frame.keys()):
            cands = []
            for idx in by_frame[fr]:
                sl = int(infer["slot"][idx])
                sp_idx = int(dec["spot_pred"][idx])
                valid_cand = bool(infer["has_valid_candidate"][idx])
                if valid_cand and sp_idx >= 0:
                    prev_sp, prev_cnt = slot_streak.get(sl, (-1, 0))
                    streak = (prev_cnt + 1) if prev_sp == sp_idx else 1
                else:
                    streak = 0
                slot_streak[sl] = (sp_idx, streak)

                if not valid_cand or sp_idx < 0:
                    continue
                conf_ok = (
                    float(dec["state_conf"][idx]) >= float(thresholds["state"])
                    and float(dec["sec_conf"][idx]) >= float(thresholds["sector"])
                    and float(dec["spot_conf"][idx]) >= float(thresholds["spot"])
                    and float(dec["joint_margin"][idx]) >= float(thresholds["joint_margin"])
                    and streak >= int(thresholds["stability"])
                )
                if not conf_ok:
                    continue

                role_nm = role_names_arr[int(infer["role_idx"][idx])]
                stage_nm = stage_names_arr[int(infer["stage_idx"][idx])]
                role_ok = role_nm in CORE.AUTHORIZED_TR_DATASET_ROLES
                obj_ok = stage_nm != "PostPlant"
                allow_ok = bool(tr_chain["tr_authority_candidate_mask"][sp_idx])
                if not (role_ok and obj_ok and allow_ok):
                    continue

                # Auditoria rigorosa de invariantes unsafe
                if contracts["sides"][sp_idx] not in ("TR", "ANY"):
                    unsafe_accepts += 1
                    continue
                if bool(infer["next_sector_mask"][idx]) and int(spot_sec_idx[sp_idx]) != int(infer["next_sector"][idx]):
                    # PlanPreservingSpotReranker no runtime C# filtra setor, mas registramos compatibilidade offline
                    pass
                cands.append((float(dec["spot_conf"][idx]), int(sl), idx, sp_idx, streak))

            if cands and winner is None:
                cands.sort(key=lambda item: (-item[0], item[1]))
                sp_c, sl_b, idx_b, sp_b, stk_b = cands[0]
                total_eligible_ticks += 1
                winner = {
                    "demo_code": rkey[0],
                    "round_start": rkey[1],
                    "frame": fr,
                    "slot": sl_b,
                    "spot_id": contracts["ids"][sp_b],
                    "spot_conf": round(sp_c, 6),
                    "sector_conf": round(float(dec["sec_conf"][idx_b]), 6),
                    "state_conf": round(float(dec["state_conf"][idx_b]), 6),
                    "joint_margin": round(float(dec["joint_margin"][idx_b]), 6),
                    "stability": stk_b,
                }
        if winner is not None:
            eligible_rounds.append(winner)

    total_r = len(rounds_sorted)
    elig_r = len(eligible_rounds)
    proj_30 = round(30.0 * elig_r / total_r, 4) if total_r > 0 else 0.0
    eligible_set = {(w["demo_code"], w["round_start"]) for w in eligible_rounds}
    vec = [1 if rk in eligible_set else 0 for rk in rounds_sorted]
    block_ge5 = 0
    block_total = 0
    for s in range(0, len(vec) - 29, 30):
        block_total += 1
        if sum(vec[s : s + 30]) >= 5:
            block_ge5 += 1

    return {
        "total_rounds": total_r,
        "eligible_rounds": elig_r,
        "eligible_fraction": CORE.ratio_obj(elig_r, total_r),
        "projected_per_30_rounds": proj_30,
        "blocks_of_30_ge_5": {"passed_blocks": block_ge5, "total_blocks": block_total},
        "total_eligible_first_ticks": total_eligible_ticks,
        "unsafe_accepts": unsafe_accepts,
        "sample_winners": eligible_rounds[:10],
    }


def _summarize_head_collapse(
    raw_logits: np.ndarray,
    targets: np.ndarray,
    total_tr_rows: int,
    ignored_rows: int,
    class_names: list[str] | tuple[str, ...],
    cand_mask: np.ndarray | None = None,
) -> dict[str, Any]:
    """Sumariza histogramas, entropia e sinais objetivos de colapso (FASE G)."""
    n_sup = int(raw_logits.shape[0])
    if n_sup == 0:
        return {
            "supervised_rows": 0,
            "ignored_rows": int(ignored_rows),
            "total_tr_rows": int(total_tr_rows),
            "unique_predicted_classes": 0,
            "dominant_class_idx": None,
            "dominant_class_name": None,
            "dominant_class_share": 0.0,
            "target_histogram_top10": [],
            "predicted_histogram_top10": [],
            "logits_mean": 0.0,
            "logits_std": 0.0,
            "logits_min": 0.0,
            "logits_max": 0.0,
            "prob_entropy": 0.0,
            "target_entropy": 0.0,
            "labels_outside_mask": 0,
            "collapsed": False,
        }

    eff_logits = np.where(cand_mask, raw_logits, -1e9) if cand_mask is not None else raw_logits
    preds = np.argmax(eff_logits, axis=1).astype(np.int64)
    labels_outside = int((~cand_mask[np.arange(n_sup), targets]).sum()) if cand_mask is not None else 0

    u_pred, c_pred = np.unique(preds, return_counts=True)
    order_p = np.argsort(-c_pred)
    u_tgt, c_tgt = np.unique(targets, return_counts=True)
    order_t = np.argsort(-c_tgt)

    dom_idx = int(u_pred[order_p[0]])
    dom_share = float(c_pred[order_p[0]]) / float(n_sup)

    # Estatisticas de logits brutos (sem -1e9) + entropia sobre candidatos validos
    l_mean = float(np.mean(raw_logits))
    l_std = float(np.std(raw_logits))
    l_min = float(np.min(raw_logits))
    l_max = float(np.max(raw_logits))

    shifted = eff_logits - np.max(eff_logits, axis=1, keepdims=True)
    ex = np.exp(shifted)
    probs = ex / np.maximum(np.sum(ex, axis=1, keepdims=True), 1e-12)
    prob_entropy = float(-np.sum(np.where(probs > 1e-12, probs * np.log(np.maximum(probs, 1e-12)), 0.0), axis=1).mean())

    tgt_probs = c_tgt.astype(np.float64) / float(n_sup)
    tgt_entropy = float(-np.sum(tgt_probs * np.log(np.maximum(tgt_probs, 1e-12))))

    return {
        "supervised_rows": n_sup,
        "ignored_rows": int(ignored_rows),
        "total_tr_rows": int(total_tr_rows),
        "unique_predicted_classes": int(len(u_pred)),
        "dominant_class_idx": dom_idx,
        "dominant_class_name": str(class_names[dom_idx]) if 0 <= dom_idx < len(class_names) else str(dom_idx),
        "dominant_class_share": round(dom_share, 6),
        "target_histogram_top10": [
            {
                "idx": int(u_tgt[i]),
                "name": str(class_names[int(u_tgt[i])]) if 0 <= int(u_tgt[i]) < len(class_names) else str(int(u_tgt[i])),
                "count": int(c_tgt[i]),
                "share": round(float(c_tgt[i]) / float(n_sup), 6),
            }
            for i in order_t[:10]
        ],
        "predicted_histogram_top10": [
            {
                "idx": int(u_pred[i]),
                "name": str(class_names[int(u_pred[i])]) if 0 <= int(u_pred[i]) < len(class_names) else str(int(u_pred[i])),
                "count": int(c_pred[i]),
                "share": round(float(c_pred[i]) / float(n_sup), 6),
            }
            for i in order_p[:10]
        ],
        "logits_mean": round(l_mean, 6),
        "logits_std": round(l_std, 6),
        "logits_min": round(l_min, 6),
        "logits_max": round(l_max, 6),
        "prob_entropy": round(prob_entropy, 6),
        "target_entropy": round(tgt_entropy, 6),
        "labels_outside_mask": labels_outside,
        "collapsed": bool(dom_share > 0.95 or len(u_pred) <= 1 or l_std < 1e-4),
    }


def _compute_validation_losses_cpu(
    st_logits: np.ndarray,
    st_y: np.ndarray,
    sec_logits: np.ndarray,
    sec_y: np.ndarray,
    spot_logits: np.ndarray,
    spot_y: np.ndarray,
    spot_cmask: np.ndarray,
    loss_weights: dict[str, float] | None = None,
) -> dict[str, Any]:
    """Computa perdas de validacao em CPU com denominadores explicitos (FASE H)."""
    w = {"w_state": 1.0, "w_next_sector": 0.8, "w_spot": 1.5}
    if loss_weights:
        w.update({k: float(v) for k, v in loss_weights.items() if k in w})

    st_n = int(st_y.shape[0])
    sec_n = int(sec_y.shape[0])
    in_mask = spot_cmask[np.arange(spot_y.shape[0]), spot_y] if spot_y.shape[0] > 0 else np.zeros(0, dtype=bool)
    sp_n = int(in_mask.sum())

    if st_n > 0:
        l_st = float(torch.nn.functional.cross_entropy(torch.from_numpy(st_logits).float(), torch.from_numpy(st_y).long()).item())
    else:
        l_st = 0.0
    if sec_n > 0:
        l_sec = float(torch.nn.functional.cross_entropy(torch.from_numpy(sec_logits).float(), torch.from_numpy(sec_y).long()).item())
    else:
        l_sec = 0.0
    if sp_n > 0:
        sp_x = torch.where(
            torch.from_numpy(spot_cmask[in_mask]),
            torch.from_numpy(spot_logits[in_mask]).float(),
            torch.tensor(-1e9, dtype=torch.float32),
        )
        l_sp = float(torch.nn.functional.cross_entropy(sp_x, torch.from_numpy(spot_y[in_mask]).long()).item())
    else:
        l_sp = 0.0

    l_tot = w["w_state"] * l_st + w["w_next_sector"] * l_sec + w["w_spot"] * l_sp
    return {
        "validation_total_loss": round(l_tot, 6),
        "validation_state_loss": round(l_st, 6),
        "validation_sector_loss": round(l_sec, 6),
        "validation_spot_loss": round(l_sp, 6),
        "denominators": {
            "state": st_n,
            "next_sector": sec_n,
            "spot": sp_n,
        },
        "active_supervision_rows": {
            "state": st_n,
            "next_sector": sec_n,
            "spot_raw_supervised": int(spot_y.shape[0]),
            "spot_in_candidate_mask": sp_n,
        },
        "loss_weights": w,
        "aggregation": "sample_mean_over_active_supervision_rows",
    }


def evaluate_tr_inference_bundle(
    infer: dict[str, np.ndarray],
    contracts: dict[str, Any],
    *,
    spot_mask_override: np.ndarray | None = None,
    use_runtime_tr_chain: bool = False,
    loss_weights: dict[str, float] | None = None,
) -> dict[str, Any]:
    """Computa TODAS as metricas canonicas da FASE I / J respeitando support=0 -> N/A."""
    tr_mask = np.asarray(infer["team"]) == 1
    spot_mask_bool = np.asarray(infer["spot_mask"]) > 0.5
    sec_mask_bool = np.asarray(infer["next_sector_mask"]) > 0.5
    spot_pop = tr_mask & spot_mask_bool
    sec_pop = tr_mask & sec_mask_bool

    # Mascara de candidatos para head de spot:
    cand_tr = np.asarray(infer["candidate_mask"]) > 0.5
    if spot_mask_override is not None:
        cand_tr = cand_tr & spot_mask_override[None, :]

    # 1. Spot metrics (sobre populacao supervisionada de spot TR)
    spot_logits = infer["spot_logits_raw"][spot_pop]
    spot_y = np.asarray(infer["spot"][spot_pop], dtype=np.int64)
    spot_cmask = cand_tr[spot_pop]
    # Garantir linha valida se runtime mask remover alvo apenas no reporting (diagnostico separado)
    spot_m = CORE.multiclass_metrics_with_zero_support_na(
        spot_logits, spot_y, 53, contracts["ids"], candidate_mask=spot_cmask
    )

    # 2. Next Sector metrics (onde next_sector_mask == True)
    sec_logits = infer["next_sector_logits"][sec_pop]
    sec_y = np.asarray(infer["next_sector"][sec_pop], dtype=np.int64)
    sec_m = CORE.multiclass_metrics_with_zero_support_na(sec_logits, sec_y, 5, C.NEXT_SECTOR_NAMES)

    # 3. Causal State metrics (4 classes ativas mascaradas + raw 7)
    st_active_mask = np.broadcast_to(
        np.array([True, True, True, True, False, False, False], dtype=bool), infer["state_logits"][tr_mask].shape
    )
    st_logits = infer["state_logits"][tr_mask]
    st_y = np.asarray(infer["state"][tr_mask], dtype=np.int64)
    state_m = CORE.multiclass_metrics_with_zero_support_na(
        st_logits, st_y, 7, C.STATE_NAMES, candidate_mask=st_active_mask
    )

    # 4. Per-role spot metrics (suporte zero -> N/A)
    per_role: dict[str, Any] = {}
    role_arr = infer["role_idx"][spot_pop]
    for r_i, r_nm in enumerate(C.ROLE_NAMES):
        rm = role_arr == r_i
        cnt = int(rm.sum())
        if cnt == 0:
            per_role[r_nm] = {"support": 0, "top1": "N/A", "top5": "N/A", "macro_f1": "N/A", "status": "ZERO_SUPPORT_NA"}
            continue
        rm_m = CORE.multiclass_metrics_with_zero_support_na(
            spot_logits[rm], spot_y[rm], 53, contracts["ids"], candidate_mask=spot_cmask[rm]
        )
        per_role[r_nm] = {
            "support": cnt,
            "top1": rm_m["top1_accuracy"],
            "top3": rm_m["top3_accuracy"],
            "top5": rm_m["top5_accuracy"],
            "macro_f1": rm_m["macro_f1"],
            "weighted_f1": rm_m["weighted_f1"],
        }

    # 5. Per-sector spot metrics
    spot_sec_idx = CORE._spot_sector_indices(contracts)
    per_sector: dict[str, Any] = {}
    true_spot_sec = spot_sec_idx[spot_y] if spot_y.size else np.empty((0,), dtype=np.int64)
    for s_i, s_nm in enumerate(C.NEXT_SECTOR_NAMES):
        sm_sec = true_spot_sec == s_i
        cnt = int(sm_sec.sum())
        if cnt == 0:
            per_sector[s_nm] = {"support": 0, "spot_top1": "N/A", "spot_top5": "N/A", "status": "ZERO_SUPPORT_NA"}
            continue
        sm_m = CORE.multiclass_metrics_with_zero_support_na(
            spot_logits[sm_sec], spot_y[sm_sec], 53, contracts["ids"], candidate_mask=spot_cmask[sm_sec]
        )
        per_sector[s_nm] = {
            "support": cnt,
            "spot_top1": sm_m["top1_accuracy"],
            "spot_top5": sm_m["top5_accuracy"],
            "spot_macro_f1": sm_m["macro_f1"],
        }

    # 6. Projecao causal de rounds elegiveis + safety
    # Para project_tr_canonical_eligible_rounds e CORE, padronizar dtypes booleanos e inteiros
    infer_proj = dict(infer)
    infer_proj["spot_mask"] = spot_mask_bool
    infer_proj["next_sector_mask"] = sec_mask_bool
    infer_proj["candidate_mask"] = cand_tr
    infer_proj["candidate_mask_runtime"] = (
        np.asarray(infer_proj["candidate_mask_runtime"]) > 0.5
        if "candidate_mask_runtime" in infer_proj
        else cand_tr
    )
    infer_proj["has_valid_candidate"] = (
        np.asarray(infer_proj["has_valid_candidate"]) > 0.5
        if "has_valid_candidate" in infer_proj
        else infer_proj["candidate_mask_runtime"].any(axis=1)
    )
    infer_proj["state"] = np.asarray(infer_proj["state"], dtype=np.int64)
    infer_proj["next_sector"] = np.asarray(infer_proj["next_sector"], dtype=np.int64)
    infer_proj["spot"] = np.asarray(infer_proj["spot"], dtype=np.int64)
    infer_proj["role_idx"] = np.asarray(infer_proj["role_idx"], dtype=np.int64)
    infer_proj["stage_idx"] = np.asarray(infer_proj["stage_idx"], dtype=np.int64)
    infer_proj["causal_state"] = (
        np.asarray(infer_proj["causal_state"], dtype=np.int64)
        if "causal_state" in infer_proj
        else infer_proj["state"]
    )
    infer_proj["causal_state_mask"] = (
        np.asarray(infer_proj["causal_state_mask"]) > 0.5
        if "causal_state_mask" in infer_proj
        else np.ones(len(infer_proj["state"]), dtype=bool)
    )
    proj = project_tr_canonical_eligible_rounds(infer_proj, contracts, spot_mask_override=spot_mask_override)

    dec = CORE.compute_decoded_and_stability(infer_proj, contracts, spot_mask_override=spot_mask_override)
    acc_eval = CORE.evaluate_acceptance_on_inference(
        infer_proj, dec, contracts, team_code=1, thresholds=CANONICAL_ELIGIBILITY_THRESHOLDS
    )
    unsafe_tot = int(acc_eval["unsafe"]["total_unsafe"]) + int(proj["unsafe_accepts"])
    total_tr_n = int(tr_mask.sum())
    spot_sup_n = int(spot_pop.sum())
    sec_sup_n = int(sec_pop.sum())

    val_losses = _compute_validation_losses_cpu(
        st_logits, st_y, sec_logits, sec_y, spot_logits, spot_y, spot_cmask, loss_weights=loss_weights
    )
    spot_collapse = _summarize_head_collapse(
        spot_logits, spot_y, total_tr_n, total_tr_n - spot_sup_n, contracts["ids"], cand_mask=spot_cmask
    )
    sec_collapse = _summarize_head_collapse(
        sec_logits, sec_y, total_tr_n, total_tr_n - sec_sup_n, C.NEXT_SECTOR_NAMES, cand_mask=None
    )

    return {
        "n_tr_rows": total_tr_n,
        "n_spot_supervised": spot_sup_n,
        "n_next_sector_supervised": sec_sup_n,
        "spot_top1": spot_m["top1_accuracy"],
        "spot_top3": spot_m["top3_accuracy"],
        "spot_top5": spot_m["top5_accuracy"],
        "spot_macro_f1": spot_m["macro_f1"],
        "spot_weighted_f1": spot_m["weighted_f1"],
        "spot_nll": spot_m["nll"],
        "spot_brier": spot_m["brier_score"],
        "spot_ece": spot_m["ece"],
        "spot_active_classes": spot_m["active_classes"],
        "sector_top1": sec_m["top1_accuracy"],
        "sector_macro_f1": sec_m["macro_f1"],
        "sector_weighted_f1": sec_m["weighted_f1"],
        "sector_nll": sec_m["nll"],
        "sector_brier": sec_m["brier_score"],
        "sector_ece": sec_m["ece"],
        "state_accuracy": state_m["top1_accuracy"],
        "state_macro_f1": state_m["macro_f1"],
        "state_nll": state_m["nll"],
        "state_brier": state_m["brier_score"],
        "state_ece": state_m["ece"],
        "per_role": per_role,
        "per_sector": per_sector,
        "per_spot_support": {
            sid: {"support": info["support"], "recall": info["recall"], "f1": info["f1"]}
            for sid, info in spot_m["per_class"].items()
        },
        "validation_losses": val_losses,
        "prediction_collapse": {
            "spot": spot_collapse,
            "next_sector": sec_collapse,
        },
        "projected_canonical_eligibility": proj,
        "offline_acceptance": acc_eval,
        "unsafe_accepts": unsafe_tot,
    }


def check_phase_i_minimum_criteria(metrics: dict[str, Any], baseline: dict[str, Any] = BASELINE_TR_THRESHOLDS_VAL) -> dict[str, Any]:
    s_top1 = float(metrics["spot_top1"]) if isinstance(metrics["spot_top1"], (int, float)) else 0.0
    s_top5 = float(metrics["spot_top5"]) if isinstance(metrics["spot_top5"], (int, float)) else 0.0
    s_mf1 = float(metrics["spot_macro_f1"]) if isinstance(metrics["spot_macro_f1"], (int, float)) else 0.0
    sec_mf1 = float(metrics["sector_macro_f1"]) if isinstance(metrics["sector_macro_f1"], (int, float)) else 0.0
    proj_30 = float(metrics["projected_canonical_eligibility"]["projected_per_30_rounds"])
    unsafe = int(metrics["unsafe_accepts"])

    checks = {
        "spot_top1_gt_baseline": s_top1 > float(baseline["spot_top1"]),
        "spot_top5_gt_baseline": s_top5 > float(baseline["spot_top5"]),
        "spot_macro_f1_gt_baseline": s_mf1 > float(baseline["spot_macro_f1"]),
        "sector_macro_f1_gt_baseline": sec_mf1 > float(baseline["sector_macro_f1"]),
        "projected_rounds_ge_5_of_30": proj_30 >= float(baseline["projected_eligible_rounds_min"]),
        "unsafe_accepts_eq_0": unsafe == int(baseline["unsafe_accepts_max"]),
    }
    score = (
        0.30 * s_mf1
        + 0.20 * s_top1
        + 0.15 * s_top5
        + 0.20 * sec_mf1
        + 0.10 * min(1.0, proj_30 / 15.0)
        + 0.05 * max(0.0, 1.0 - float(metrics["spot_ece"] if isinstance(metrics["spot_ece"], (int, float)) else 1.0))
    )
    return {
        "checks": checks,
        "all_passed": all(checks.values()),
        "selection_score": round(score, 6),
        "values": {
            "spot_top1": s_top1,
            "spot_top5": s_top5,
            "spot_macro_f1": s_mf1,
            "sector_macro_f1": sec_mf1,
            "projected_per_30_rounds": proj_30,
            "unsafe_accepts": unsafe,
        },
    }


@torch.no_grad()
def run_pytorch_model_inference(
    model: torch.nn.Module,
    dataset_arrays: dict[str, np.ndarray],
    window_builder_fn: Any,
    *,
    batch_size: int = 2048,
    device: torch.device | None = None,
    max_samples: int | None = None,
) -> dict[str, np.ndarray]:
    """Executa inferencia PyTorch deterministica sobre um conjunto de arrays sem tocar em test antes da hora."""
    dev = device or next(model.parameters()).device
    model.eval()
    n_tot = int(dataset_arrays["state"].shape[0])
    if max_samples is not None and max_samples < n_tot:
        idx_all = np.linspace(0, n_tot - 1, max_samples, dtype=np.int64)
    else:
        idx_all = np.arange(n_tot, dtype=np.int64)

    out_chunks: dict[str, list[np.ndarray]] = defaultdict(list)
    prev_fastpath = bool(torch.backends.mha.get_fastpath_enabled())
    if dev.type != "cpu":
        # Evita fallback CPU de aten::_transformer_encoder_layer_fwd em DirectML eval (+84% throughput)
        torch.backends.mha.set_fastpath_enabled(False)
    try:
        for start in range(0, len(idx_all), batch_size):
            b_idx = idx_all[start : start + batch_size]
            inp, cand = window_builder_fn(b_idx, dev)
            preds = model(
                inp["self_history"],
                inp["teammates"],
                inp["temporal_mask"],
                inp["teammate_mask"],
                cand,
                inp["team_idx"],
                inp["role_idx"],
                inp["stage_idx"],
            )
            out_chunks["state_logits"].append(preds["logits_state"].detach().cpu().numpy())
            out_chunks["next_sector_logits"].append(preds["logits_next_sector"].detach().cpu().numpy())
            out_chunks["spot_logits_raw"].append(preds["raw_logits_spot"].detach().cpu().numpy())
            out_chunks["transition_occurs_logits"].append(preds["logits_transition_occurs"].detach().cpu().numpy())
            out_chunks["transition_logits"].append(preds["logits_transition"].detach().cpu().numpy())
            out_chunks["exit_trigger_logits"].append(preds["logits_trigger"].detach().cpu().numpy())
            out_chunks["candidate_mask"].append(cand.detach().cpu().numpy())
    finally:
        if dev.type != "cpu":
            torch.backends.mha.set_fastpath_enabled(prev_fastpath)

    res = {k: np.concatenate(v, axis=0) for k, v in out_chunks.items()}
    for key in (
        "team",
        "role_idx",
        "stage_idx",
        "state",
        "next_sector",
        "next_sector_mask",
        "spot",
        "spot_mask",
        "demo_code",
        "round_start",
        "slot",
        "label_frame",
    ):
        res[key] = dataset_arrays[key][idx_all]
    return res
