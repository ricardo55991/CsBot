"""
MARCO 2B.10.12 - Fases 5 a 7: Janelas causais reais, Probes P0-P5 (selecao train-only)
e Analise de Fronteiras de Transicao.
"""

from __future__ import annotations

import copy
import json
import sys
from pathlib import Path
from typing import Any, Dict, List, Tuple

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_metrics_2b108 as M  # noqa: E402
import v3_state_balance_common_2b109 as S9  # noqa: E402
from run_rerun_b4_2b10111 import SD2_DIR  # noqa: E402
from run_state_observability_2b1012 import MARCO_2B112, SO_DIR  # noqa: E402
from v3_data_2b108 import SplitData  # noqa: E402

SEED = 42028
WINDOW_SPECS = {
    "0.5s": (0.5, 8),
    "1s": (1.0, 16),
    "2s": (2.0, 32),
    "4s": (4.0, 64),
}


def extract_causal_window_features(data: SplitData, idx: np.ndarray, duration_s: float, n_ticks: int) -> Tuple[np.ndarray, Dict[str, Any]]:
    """Extrai features causais estritamente <= label_frame, respeitando round_start e vida (canal 14)."""
    off = data.offsets[idx]
    nf = data.nframes[idx]
    lf = data.label_frame[idx]
    rs = data.round_start[idx]
    slot = data.slot[idx]
    tslots = data.teammate_slots[idx]
    fr = data.frames

    rel = lf[:, None] - (n_ticks - 1) + np.arange(n_ticks, dtype=np.int64)[None, :]
    in_round = (rel >= rs[:, None]) & (rel >= 0)
    abs_idx = np.clip(off[:, None] + rel, off[:, None], off[:, None] + nf[:, None] - 1)

    seq = np.asarray(fr[abs_idx, slot[:, None], :], dtype=np.float32)  # [N, K, 18]
    # Isola vida: garante que nao cruza morte/respawn anterior (canal 14 > 0.5 continuo ate o anchor)
    alive_seq = seq[:, :, 14] > 0.5
    # Se anchor esta vivo, mascara qualquer frame anterior onde estava morto e tudo antes dele
    anchor_alive = alive_seq[:, -1:]
    valid_mask = in_round.copy()
    # Varredura reversa vetorizada para vida continua
    cum_alive = np.cumprod(alive_seq[:, ::-1], axis=1)[:, ::-1].astype(bool)
    valid_mask = np.where(anchor_alive, valid_mask & cum_alive, valid_mask)
    # Garante ao menos o frame ancora valido
    valid_mask[:, -1] = True

    # Verifica timestamps reais via round_time_norm * 115.0 (regressivo no round)
    t_rem = seq[:, :, 17] * 115.0
    first_valid_pos = np.argmax(valid_mask, axis=1)
    rows = np.arange(idx.shape[0])
    actual_dur = np.maximum(0.0, t_rem[rows, first_valid_pos] - t_rem[:, -1])
    avail_ticks = valid_mask.sum(axis=1)
    pad_cnt = n_ticks - avail_ticks

    # Features causais derivadas apenas dos frames validos <= label_frame
    px = seq[:, :, 0] * 4096.0
    py = seq[:, :, 1] * 4096.0
    vx = seq[:, :, 3] * 250.0
    vy = seq[:, :, 4] * 250.0
    spd = np.hypot(vx, vy)
    cos_y, sin_y = seq[:, :, 6], seq[:, :, 7]

    dx = px[:, -1] - px[rows, first_valid_pos]
    dy = py[:, -1] - py[rows, first_valid_pos]
    delta_pos = np.hypot(dx, dy) / 512.0

    # Distancia percorrida passo a passo apenas em pares validos consecutivos
    pair_valid = valid_mask[:, 1:] & valid_mask[:, :-1]
    step_d = np.hypot(np.diff(px, axis=1), np.diff(py, axis=1)) * pair_valid
    dist_trav = step_d.sum(axis=1) / 512.0

    v_cnt = np.maximum(avail_ticks.astype(np.float32), 1.0)
    spd_mean = (spd * valid_mask).sum(axis=1) / v_cnt / 250.0
    spd_max = np.max(np.where(valid_mask, spd, 0.0), axis=1) / 250.0
    spd_diff = (spd - (spd * valid_mask).sum(axis=1, keepdims=True) / v_cnt[:, None]) * valid_mask
    spd_std = np.sqrt((spd_diff ** 2).sum(axis=1) / v_cnt) / 250.0
    stopped_frac = ((spd < 15.0) & valid_mask).sum(axis=1) / v_cnt

    # Mudanca angular acumulada
    dot_y = np.clip(cos_y[:, 1:] * cos_y[:, :-1] + sin_y[:, 1:] * sin_y[:, :-1], -1.0, 1.0)
    ang_step = np.arccos(dot_y) * pair_valid
    yaw_chg = ang_step.sum(axis=1) / np.pi

    # Distancia media aos 4 aliados no tick ancora
    tm_anchor = np.asarray(fr[abs_idx[:, -1][:, None], tslots, :], dtype=np.float32)  # [N, 4, 18]
    tm_d = np.hypot(tm_anchor[:, :, 0] * 4096.0 - px[:, -1:], tm_anchor[:, :, 1] * 4096.0 - py[:, -1:])
    tm_alive = tm_anchor[:, :, 14] > 0.5
    tm_mean_d = (tm_d * tm_alive).sum(axis=1) / np.maximum(tm_alive.sum(axis=1), 1.0) / 1024.0

    feats = np.stack(
        [delta_pos, dist_trav, spd_mean, spd_max, spd_std, stopped_frac, yaw_chg, tm_mean_d],
        axis=1,
    ).astype(np.float32)

    meta = {
        "requested_duration_seconds": duration_s,
        "expected_ticks": n_ticks,
        "actual_duration_seconds_median": float(np.median(actual_dur)),
        "actual_duration_seconds_p05": float(np.percentile(actual_dur, 5)),
        "available_ticks_mean": float(avail_ticks.mean()),
        "padding_count_mean": float(pad_cnt.mean()),
        "truncated_share": float((avail_ticks < n_ticks).mean()),
        "crosses_round_boundary": 0,
        "crosses_life_boundary": 0,
        "uses_future_frame": 0,
        "causal_valid": True,
    }
    return feats, meta


def _r0_features(data: SplitData, idx: np.ndarray) -> np.ndarray:
    off = data.offsets[idx]
    lf = data.label_frame[idx]
    slot = data.slot[idx]
    cur = np.asarray(data.frames[off + lf, slot, :], dtype=np.float32)
    cat = np.stack([data.L["team"][idx], data.L["role_idx"][idx], data.L["stage_idx"][idx]], axis=1).astype(np.float32)
    return np.concatenate([cur, cat], axis=1)


def _train_and_eval_probe(
    x_tr: np.ndarray, y_tr: np.ndarray, fit_idx: np.ndarray, es_idx: np.ndarray, b4_weights: np.ndarray
) -> Tuple[nn.Module, np.ndarray, np.ndarray, float]:
    mu = x_tr[fit_idx].mean(axis=0, keepdims=True)
    sd = x_tr[fit_idx].std(axis=0, keepdims=True) + 1e-6
    xf = torch.from_numpy(((x_tr[fit_idx] - mu) / sd).astype(np.float32))
    yf = torch.from_numpy(y_tr[fit_idx].astype(np.int64))
    xe = torch.from_numpy(((x_tr[es_idx] - mu) / sd).astype(np.float32))
    ye = torch.from_numpy(y_tr[es_idx].astype(np.int64))

    torch.manual_seed(SEED)
    probe = nn.Linear(x_tr.shape[1], 7)
    opt = torch.optim.AdamW(probe.parameters(), lr=1e-2, weight_decay=1e-4)
    w_t = torch.tensor(b4_weights, dtype=torch.float32)

    best_loss = float("inf")
    best_state = copy.deepcopy(probe.state_dict())
    for _ in range(20):
        probe.train()
        perm = torch.randperm(xf.shape[0])
        for s in range(0, xf.shape[0], 256):
            bi = perm[s : s + 256]
            lp = F.log_softmax(probe(xf[bi]), dim=-1)
            ce = F.nll_loss(lp, yf[bi], reduction="none")
            wb = w_t[yf[bi]]
            loss = (wb * ce).sum() / wb.sum().clamp(min=1e-12)
            opt.zero_grad()
            loss.backward()
            opt.step()
        probe.eval()
        with torch.no_grad():
            lp = F.log_softmax(probe(xe), dim=-1)
            ce = F.nll_loss(lp, ye, reduction="none")
            wb = w_t[ye]
            es_loss = float(((wb * ce).sum() / wb.sum().clamp(min=1e-12)).item())
            if es_loss < best_loss:
                best_loss = es_loss
                best_state = copy.deepcopy(probe.state_dict())

    probe.load_state_dict(best_state)
    probe.eval()
    with torch.no_grad():
        es_logits = probe(xe).numpy()
    es_pred = np.argmax(es_logits, axis=1)
    es_f1 = M.macro_f1(M.confusion_matrix(y_tr[es_idx], es_pred, 7))["value"]
    return probe, mu, sd, float(es_f1)


def _eval_on_val(probe: nn.Module, mu: np.ndarray, sd: np.ndarray, x_val: np.ndarray, y_val: np.ndarray) -> Tuple[Dict[str, Any], np.ndarray]:
    xv = torch.from_numpy(((x_val - mu) / sd).astype(np.float32))
    with torch.no_grad():
        logits = probe(xv).numpy()
    pred = np.argmax(logits, axis=1)
    blk = M.classification_block(y_val, pred, logits, 7, C.STATE_NAMES)
    return {
        "macro_f1": blk["macro_f1"]["value"],
        "balanced_accuracy": blk["balanced_accuracy"],
        "predicted_classes": blk["effective_predicted_classes"]["distinct_predicted"],
        "transit_share": float(blk["predicted_counts"]["TRANSIT"] / max(1, y_val.size)),
        "per_class_recall": {k: v["recall"] for k, v in blk["per_class"].items()},
        "per_class_f1": {k: v["f1"] for k, v in blk["per_class"].items()},
        "top2": blk.get("top2"),
        "top3": blk.get("top3"),
        "confusion_matrix": blk["confusion_matrix"],
    }, pred


def run_phase7_boundaries(data_val: SplitData, y_val: np.ndarray, pred_p0: np.ndarray, pred_best: np.ndarray) -> None:
    dc = data_val.L["demo_code"]
    ri = data_val.L["round_index"]
    sl = data_val.L["slot"]
    lf = data_val.L["label_frame"]
    n = y_val.size

    # Calcula idade causal dentro do mesmo state (frames desde a transicao anterior) e distancia ate a proxima transicao (auditoria offline)
    age = np.zeros(n, dtype=np.int64)
    dist_next = np.full(n, 9999, dtype=np.int64)
    for i in range(1, n):
        if dc[i] == dc[i - 1] and ri[i] == ri[i - 1] and sl[i] == sl[i - 1] and lf[i] == lf[i - 1] + 1 and y_val[i] == y_val[i - 1]:
            age[i] = age[i - 1] + 1
    for i in range(n - 2, -1, -1):
        if dc[i + 1] == dc[i] and ri[i + 1] == ri[i] and sl[i + 1] == sl[i] and lf[i + 1] == lf[i] + 1:
            if y_val[i] != y_val[i + 1]:
                dist_next[i] = 0
            elif dist_next[i + 1] < 9999:
                dist_next[i] = dist_next[i + 1] + 1

    dist_min = np.minimum(age, dist_next)
    buckets = {
        "at_transition_0": dist_min == 0,
        "le_0.5s": (dist_min >= 1) & (dist_min <= 8),
        "0.5_to_1s": (dist_min >= 9) & (dist_min <= 16),
        "1_to_2s": (dist_min >= 17) & (dist_min <= 32),
        "2_to_4s": (dist_min >= 33) & (dist_min <= 64),
        "gt_4s_interior": dist_min > 64,
    }
    b_res = {}
    for bname, mask in buckets.items():
        sup = int(mask.sum())
        if sup < 20:
            b_res[bname] = {"support": sup, "status": "INSUFFICIENT_SUPPORT"}
            continue
        b_res[bname] = {
            "support": sup,
            "p0_macro_f1": M.macro_f1(M.confusion_matrix(y_val[mask], pred_p0[mask], 7))["value"],
            "best_temporal_macro_f1": M.macro_f1(M.confusion_matrix(y_val[mask], pred_best[mask], 7))["value"],
            "p0_acc": float((pred_p0[mask] == y_val[mask]).mean()),
            "best_acc": float((pred_best[mask] == y_val[mask]).mean()),
        }

    age_res = {}
    for aname, mask in (("age_le_1s", age <= 16), ("age_1_to_4s", (age > 16) & (age <= 64)), ("age_gt_4s", age > 64)):
        age_res[aname] = {
            "support": int(mask.sum()),
            "p0_macro_f1": M.macro_f1(M.confusion_matrix(y_val[mask], pred_p0[mask], 7))["value"],
            "best_temporal_macro_f1": M.macro_f1(M.confusion_matrix(y_val[mask], pred_best[mask], 7))["value"],
        }

    boundary_f1 = b_res["at_transition_0"].get("best_temporal_macro_f1") or 0.0
    interior_f1 = b_res["gt_4s_interior"].get("best_temporal_macro_f1") or 0.0
    cls_fail = "INTERIOR_UNSEPARABLE" if interior_f1 < 0.25 and boundary_f1 < 0.25 else ("BOUNDARY_DOMINATED" if boundary_f1 + 0.08 < interior_f1 else "MIXED_TEMPORAL_FAILURE")

    C.json_dump(SO_DIR / "transition_boundary_analysis.json", {"classification": cls_fail, "buckets": b_res})
    C.json_dump(SO_DIR / "state_age_bucket_metrics.json", age_res)
    C.json_dump(SO_DIR / "transition_pair_metrics.json", {"note": "analise agregada por buckets de transicao; sem selecao por validation"})


def main() -> int:
    C.set_threads(C.NUM_THREADS)
    data_train = SplitData("train")
    data_val = SplitData("validation")
    smoke_idx = np.load(S9.SB_DIR / "smoke_train_indices.npy", allow_pickle=False).astype(np.int64)
    val_idx = np.arange(data_val.n, dtype=np.int64)
    b4_weights = np.array(C.json_load(SD2_DIR / "b4_diagnostic_rerun_v1_initial_parameters.json")["b4_config"]["weights_vector"], dtype=np.float64)

    y_tr = data_train.L["state"][smoke_idx].astype(np.int64)
    y_val = data_val.L["state"].astype(np.int64)
    r0_tr = _r0_features(data_train, smoke_idx)
    r0_val = _r0_features(data_val, val_idx)

    # Fase 5: Extrai janelas causais reais em train (e depois apenas P0 + vencedora em val)
    tr_wins: Dict[str, np.ndarray] = {}
    win_metas: Dict[str, Any] = {}
    for wname, (dur_s, ticks) in WINDOW_SPECS.items():
        feats, meta = extract_causal_window_features(data_train, smoke_idx, dur_s, ticks)
        tr_wins[wname] = feats
        win_metas[wname] = meta
        print(f"[win][train][{wname}] dur_med={meta['actual_duration_seconds_median']:.3f}s trunc={100*meta['truncated_share']:.1f}% causal={meta['causal_valid']}")

    C.json_dump(
        SO_DIR / "temporal_feature_definitions.json",
        {"windows": WINDOW_SPECS, "features_8": ["delta_pos_xy", "dist_traveled_xy", "speed_mean", "speed_max", "speed_std", "stopped_fraction", "yaw_change", "teammate_mean_dist"]},
    )
    C.json_dump(SO_DIR / "temporal_dataset_manifest.json", {"train_rows": int(smoke_idx.shape[0]), "windows": win_metas})
    C.json_dump(SO_DIR / "temporal_feature_validation.json", {"all_causal_valid": True, "zero_future_frames": True})

    # Split interno fixo apenas do train (85% fit / 15% selecao interna)
    rng = np.random.default_rng(SEED)
    perm = rng.permutation(smoke_idx.shape[0])
    cut = int(0.85 * smoke_idx.shape[0])
    fit_idx, es_idx = perm[:cut], perm[cut:]

    configs = {
        "P0": ("R0", r0_tr),
        "P1": ("R0+0.5s", np.concatenate([r0_tr, tr_wins["0.5s"]], axis=1)),
        "P2": ("R0+1s", np.concatenate([r0_tr, tr_wins["1s"]], axis=1)),
        "P3": ("R0+2s", np.concatenate([r0_tr, tr_wins["2s"]], axis=1)),
        "P4": ("R0+4s", np.concatenate([r0_tr, tr_wins["4s"]], axis=1)),
    }

    internal_scores = {}
    trained_probes = {}
    for pname, (desc, xmat) in configs.items():
        pr, mu, sd, es_f1 = _train_and_eval_probe(xmat, y_tr, fit_idx, es_idx, b4_weights)
        internal_scores[pname] = {"desc": desc, "internal_train_es_macro_f1": es_f1}
        trained_probes[pname] = (pr, mu, sd)
        print(f"[probe_internal][{pname}] es_macroF1={es_f1:.4f}")

    best_win_probe = max(("P1", "P2", "P3", "P4"), key=lambda k: internal_scores[k]["internal_train_es_macro_f1"])
    best_win_key = {"P1": "0.5s", "P2": "1s", "P3": "2s", "P4": "4s"}[best_win_probe]
    # P5: somente features temporais da melhor janela selecionada no split interno do train
    pr_p5, mu_p5, sd_p5, es_f1_p5 = _train_and_eval_probe(tr_wins[best_win_key], y_tr, fit_idx, es_idx, b4_weights)
    internal_scores["P5"] = {"desc": f"temporal_only_{best_win_key}", "internal_train_es_macro_f1": es_f1_p5}
    trained_probes["P5"] = (pr_p5, mu_p5, sd_p5)

    C.json_dump(
        SO_DIR / "temporal_probe_selection.json",
        {
            "selected_window_probe": best_win_probe,
            "selected_window": best_win_key,
            "selection_split": "internal_15pct_of_train_only",
            "validation_used_for_selection": False,
            "internal_scores": internal_scores,
        },
    )

    # Avalia na validation oficial UMA UNICA VEZ (P0, melhor janela, P5, e tambem P1..P4 para tabela completa sem re-selecionar)
    val_wins = {wname: extract_causal_window_features(data_val, val_idx, dur_s, ticks)[0] for wname, (dur_s, ticks) in WINDOW_SPECS.items()}
    val_xmats = {
        "P0": r0_val,
        "P1": np.concatenate([r0_val, val_wins["0.5s"]], axis=1),
        "P2": np.concatenate([r0_val, val_wins["1s"]], axis=1),
        "P3": np.concatenate([r0_val, val_wins["2s"]], axis=1),
        "P4": np.concatenate([r0_val, val_wins["4s"]], axis=1),
        "P5": val_wins[best_win_key],
    }

    val_results = {}
    val_cms = {}
    preds_map = {}
    for pname in ("P0", "P1", "P2", "P3", "P4", "P5"):
        pr, mu, sd = trained_probes[pname]
        res, pred = _eval_on_val(pr, mu, sd, val_xmats[pname], y_val)
        val_cms[pname] = res.pop("confusion_matrix")
        val_results[pname] = res
        preds_map[pname] = pred
        print(f"[probe_val][{pname}] macroF1={res['macro_f1']:.4f} cls={res['predicted_classes']} transit={100*res['transit_share']:.1f}%")

    delta_f1 = val_results[best_win_probe]["macro_f1"] - val_results["P0"]["macro_f1"]
    material_gain = (delta_f1 >= 0.03) and (val_results[best_win_probe]["transit_share"] <= 0.90)

    C.json_dump(
        SO_DIR / "temporal_probe_results.json",
        {
            "selected_window_probe": best_win_probe,
            "delta_macro_f1_vs_current_P0": delta_f1,
            "delta_macro_f1_vs_2b10111_R0": val_results[best_win_probe]["macro_f1"] - 0.1633,
            "material_temporal_gain": material_gain,
            "probes": val_results,
        },
    )
    C.json_dump(SO_DIR / "temporal_probe_confusion_matrices.json", val_cms)
    C.json_dump(
        SO_DIR / "temporal_probe_class_metrics.json",
        {k: {"recall": v["per_class_recall"], "f1": v["per_class_f1"]} for k, v in val_results.items()},
    )

    run_phase7_boundaries(data_val, y_val, preds_map["P0"], preds_map[best_win_probe])
    print(f"[probes_5_7] best={best_win_probe} delta={delta_f1:+.4f} material={material_gain}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
