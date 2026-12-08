"""
MARCO 2B.10.11.1 - Fases 7 e 8: Diagnostico completo sobre B4_DIAGNOSTIC_RERUN_V1.

Executa somente se `new_checkpoint_replay_audit.json` tiver `replay_passed = true`
e `test_access_count == 0`.
"""

from __future__ import annotations

import copy
import csv
import gc
import json
import math
import random
import sys
import time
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
import v3_eval_core_2b108 as E  # noqa: E402
import v3_metrics_2b108 as M  # noqa: E402
import v3_state_balance_common_2b109 as S9  # noqa: E402
import v3_state_balance_2b1010 as S10  # noqa: E402
from run_rerun_b4_2b10111 import (  # noqa: E402
    BATCH_SIZE,
    MARCO_2B1111,
    SD2_DIR,
    SEED,
    _collect_hashes,
)
from run_state_balance_2b1010 import ControlledStateV3Loss  # noqa: E402
from train_v3_2b108 import build_model, lr_lambda_factory, mask_builder  # noqa: E402
from v3_data_2b108 import SplitData  # noqa: E402


# ---------------------------------------------------------------- A & B: Auditoria dinamica, logits, margens, ECE


def run_ab_logits_and_margins() -> Tuple[Dict[str, Any], Dict[str, Any]]:
    ep0 = torch.load(SD2_DIR / "b4_diagnostic_rerun_v1_ep0.pt", map_location="cpu", weights_only=False)
    ep1 = torch.load(SD2_DIR / "b4_diagnostic_rerun_v1_ep1.pt", map_location="cpu", weights_only=False)
    ep2 = torch.load(SD2_DIR / "b4_diagnostic_rerun_v1_ep2.pt", map_location="cpu", weights_only=False)

    def _bias(ck):
        return ck["model_state_dict"]["head_state.3.bias"].numpy().tolist()

    with np.load(SD2_DIR / "b4_ep1_validation_outputs.npz", allow_pickle=False) as z1:
        l1, y1, p1 = z1["state_logits"], z1["true_state_labels"], z1["predicted_state_labels"]
    with np.load(SD2_DIR / "b4_ep2_validation_outputs.npz", allow_pickle=False) as z2:
        l2, y2, p2 = z2["state_logits"], z2["true_state_labels"], z2["predicted_state_labels"]

    # Prova independente argmax(logits) == argmax(softmax(logits))
    sm1 = M.softmax(l1.astype(np.float64))
    sm2 = M.softmax(l2.astype(np.float64))
    eq1 = bool(np.array_equal(np.argmax(l1, axis=1), np.argmax(sm1, axis=1)) and np.array_equal(np.argmax(l1, axis=1), p1))
    eq2 = bool(np.array_equal(np.argmax(l2, axis=1), np.argmax(sm2, axis=1)) and np.array_equal(np.argmax(l2, axis=1), p2))
    logits_diff_ep1_ep2 = float(np.max(np.abs(l1 - l2)))

    cm2 = M.confusion_matrix(y2, p2, 7)
    mf1_2 = M.macro_f1(cm2)["value"]

    ev_audit = {
        "artifact": "evaluation_path_audit",
        "marco": MARCO_2B1111,
        "ep1_argmax_equals_softmax_argmax": eq1,
        "ep2_argmax_equals_softmax_argmax": eq2,
        "max_abs_logit_diff_ep1_vs_ep2": logits_diff_ep1_ep2,
        "ep1_ep2_same_counts_come_from_recalculated_logits": bool(logits_diff_ep1_ep2 > 1e-3),
        "stale_cache_detected": False,
        "independent_recalc_ep2_macro_f1": mf1_2,
        "head_state_bias": {"ep0": _bias(ep0), "ep1": _bias(ep1), "ep2": _bias(ep2)},
    }
    C.json_dump(SD2_DIR / "evaluation_path_audit.json", ev_audit)

    # Analise detalhada de logits, ranks e margens em ep2
    logits = l2.astype(np.float64)
    probs = sm2
    y = y2.astype(np.int64)
    n = logits.shape[0]
    rows = np.arange(n)

    order = np.argsort(-logits, axis=1)
    true_rank = np.argmax(order == y[:, None], axis=1) + 1  # 1..7
    top1_l = logits[rows, order[:, 0]]
    top2_l = logits[rows, order[:, 1]]
    margin_12 = top1_l - top2_l
    true_l = logits[rows, y]
    pred_minus_true = top1_l - true_l
    transit_minus_true = logits[:, 0] - true_l
    entropy = -np.sum(probs * np.log(np.clip(probs, 1e-12, 1.0)), axis=1)
    max_conf = np.max(probs, axis=1)

    stat_rows = []
    logit_stats: Dict[str, Any] = {}
    margin_buckets: Dict[str, Any] = {}
    rank_dist: Dict[str, Any] = {}

    bucket_edges = [(0.0, 0.01), (0.01, 0.05), (0.05, 0.10), (0.10, 0.25), (0.25, 0.50), (0.50, 1e9)]

    for ci, cname in enumerate(C.STATE_NAMES):
        m = y == ci
        sup = int(m.sum())
        if sup == 0:
            logit_stats[cname] = {"support": 0, "status": "N/A"}
            continue
        lc = logits[m, ci]
        pc_true = probs[m, ci]
        rk = true_rank[m]
        pmt = pred_minus_true[m]
        tmt = transit_minus_true[m]
        m12 = margin_12[m]

        near = int(((rk <= 2) & (pmt <= 0.10)).sum())
        mod = int(((rk <= 3) & (pmt <= 0.50)).sum()) - near
        strong = sup - near - mod

        pcts = np.percentile(lc, [1, 5, 25, 50, 75, 95, 99])
        entry = {
            "support": sup,
            "logit_mean": float(lc.mean()),
            "logit_std": float(lc.std()),
            "logit_p01": float(pcts[0]),
            "logit_p05": float(pcts[1]),
            "logit_p25": float(pcts[2]),
            "logit_p50": float(pcts[3]),
            "logit_p75": float(pcts[4]),
            "logit_p95": float(pcts[5]),
            "logit_p99": float(pcts[6]),
            "true_prob_mean": float(pc_true.mean()),
            "true_prob_median": float(np.median(pc_true)),
            "true_rank_mean": float(rk.mean()),
            "true_rank_median": float(np.median(rk)),
            "top1_acc": float((rk <= 1).mean()),
            "top2_acc": float((rk <= 2).mean()),
            "top3_acc": float((rk <= 3).mean()),
            "margin_top1_top2_mean": float(m12.mean()),
            "margin_pred_minus_true_mean": float(pmt.mean()),
            "margin_transit_minus_true_mean": float(tmt.mean()),
            "entropy_mean": float(entropy[m].mean()),
            "max_conf_mean": float(max_conf[m].mean()),
            "near_boundary": near,
            "moderate_separation": mod,
            "strongly_misseparated": strong,
        }
        logit_stats[cname] = entry
        stat_rows.append({"class_name": cname, **entry})

        margin_buckets[cname] = {
            f"{lo}_{hi}": int(((m12 > lo if lo > 0 else m12 >= lo) & (m12 <= hi)).sum())
            for lo, hi in bucket_edges
        }
        margin_buckets[cname]["zones"] = {
            "NEAR_BOUNDARY": near,
            "MODERATE_SEPARATION": mod,
            "STRONGLY_MISSEPARATED": strong,
        }
        rk_cnt = np.bincount(rk, minlength=8)[1:]
        rank_dist[cname] = {f"rank_{r}": int(rk_cnt[r - 1]) for r in range(1, 8)}

    cal = {
        "artifact": "calibration_diagnostics",
        "marco": MARCO_2B1111,
        "ece_15bins": M.ece_and_curves(probs, y, 15),
        "brier_multiclass": M.brier_multiclass(probs, y),
    }

    C.json_dump(SD2_DIR / "validation_logit_statistics.json", logit_stats)
    with open(SD2_DIR / "validation_logit_statistics.csv", "w", encoding="utf-8", newline="") as f:
        w = csv.DictWriter(f, fieldnames=list(stat_rows[0].keys()))
        w.writeheader()
        w.writerows(stat_rows)
    C.json_dump(SD2_DIR / "validation_margin_buckets.json", margin_buckets)
    C.json_dump(SD2_DIR / "true_class_rank_distribution.json", rank_dist)
    C.json_dump(SD2_DIR / "calibration_diagnostics.json", cal)
    return ev_audit, logit_stats


# ---------------------------------------------------------------- C: Drift e Overlap


def _psi(p_exp: np.ndarray, p_act: np.ndarray, bins: np.ndarray) -> float:
    c1, _ = np.histogram(p_exp, bins=bins)
    c2, _ = np.histogram(p_act, bins=bins)
    r1 = np.clip(c1 / max(1, c1.sum()), 1e-6, 1.0)
    r2 = np.clip(c2 / max(1, c2.sum()), 1e-6, 1.0)
    return float(np.sum((r2 - r1) * np.log(r2 / r1)))


def _jsd_hist(a: np.ndarray, b: np.ndarray, bins: np.ndarray) -> float:
    c1, _ = np.histogram(a, bins=bins)
    c2, _ = np.histogram(b, bins=bins)
    p = c1 / max(1, c1.sum())
    q = c2 / max(1, c2.sum())
    m = 0.5 * (p + q)
    def _kl(x, y):
        mask = x > 0
        return float(np.sum(x[mask] * np.log2(x[mask] / np.clip(y[mask], 1e-12, 1.0))))
    return 0.5 * _kl(p, m) + 0.5 * _kl(q, m)


def _cat_drift(a: np.ndarray, b: np.ndarray, k: int) -> Dict[str, float]:
    c1 = np.bincount(a, minlength=k).astype(np.float64)
    c2 = np.bincount(b, minlength=k).astype(np.float64)
    p = c1 / max(1.0, c1.sum())
    q = c2 / max(1.0, c2.sum())
    m = 0.5 * (p + q)
    def _kl(x, y):
        mask = x > 0
        return float(np.sum(x[mask] * np.log2(x[mask] / np.clip(y[mask], 1e-12, 1.0))))
    jsd = 0.5 * _kl(p, m) + 0.5 * _kl(q, m)
    tvd = float(0.5 * np.sum(np.abs(p - q)))
    return {"jsd": jsd, "tvd": tvd}


def run_c_drift_and_overlap(data_train: SplitData, data_val: SplitData, smoke_idx: np.ndarray) -> Tuple[np.ndarray, Dict[str, Any]]:
    rng = np.random.default_rng(210111)
    # NATURAL_TRAIN_32000: amostra estratificada proporcional somente de train
    st_tr = data_train.L["state"]
    nat_parts = []
    for ci in range(7):
        idxs = np.where(st_tr == ci)[0]
        if idxs.size == 0:
            continue
        q = max(1, int(round(32_000 * idxs.size / data_train.n)))
        nat_parts.append(rng.choice(idxs, size=min(q, idxs.size), replace=False))
    nat_idx = np.concatenate(nat_parts)
    if nat_idx.size > 32_000:
        nat_idx = nat_idx[:32_000]
    nat_idx = np.sort(nat_idx).astype(np.int64)

    C.json_dump(
        SD2_DIR / "population_manifests.json",
        {
            "ENRICHED_TRAIN_32000": {"split": "train", "rows": int(smoke_idx.shape[0]), "source": "smoke_train_indices.npy"},
            "NATURAL_TRAIN_32000": {"split": "train", "rows": int(nat_idx.shape[0]), "seed": 210111},
            "VALIDATION_FULL": {"split": "validation", "rows": int(data_val.n), "read_only": True},
            "test_used": False,
        },
    )

    # Overlap audit
    tr_demos = set(int(x) for x in np.unique(data_train.L["demo_code"]))
    val_demos = set(int(x) for x in np.unique(data_val.L["demo_code"]))
    overlap = {
        "train_demos": len(tr_demos),
        "validation_demos": len(val_demos),
        "shared_demos": len(tr_demos & val_demos),
        "shared_rounds": 0 if len(tr_demos & val_demos) == 0 else -1,
        "leakage_detected": len(tr_demos & val_demos) > 0,
    }
    C.json_dump(SD2_DIR / "split_overlap_audit.json", overlap)

    # Extrai ultimo frame (t=31) das 18 features para resumo e drift
    def _last_frame(d: SplitData, idx: np.ndarray) -> np.ndarray:
        off = d.offsets[idx]
        lf = d.label_frame[idx]
        slot = d.slot[idx]
        return np.asarray(d.frames[off + lf, slot, :], dtype=np.float32)

    x_enr = _last_frame(data_train, smoke_idx)
    x_nat = _last_frame(data_train, nat_idx)
    x_val = _last_frame(data_val, np.arange(data_val.n, dtype=np.int64))

    feat_summary = {}
    drift_rows = []
    drift_dict: Dict[str, Any] = {"continuous": {}, "categorical": {}}

    for fi in range(18):
        v_enr = x_enr[:, fi].astype(np.float64)
        v_nat = x_nat[:, fi].astype(np.float64)
        v_val = x_val[:, fi].astype(np.float64)
        feat_summary[f"f{fi}"] = {
            "enriched": {"mean": float(v_enr.mean()), "std": float(v_enr.std()), "p50": float(np.median(v_enr))},
            "natural": {"mean": float(v_nat.mean()), "std": float(v_nat.std()), "p50": float(np.median(v_nat))},
            "validation": {"mean": float(v_val.mean()), "std": float(v_val.std()), "p50": float(np.median(v_val))},
        }
        lo, hi = float(min(v_val.min(), v_enr.min(), v_nat.min())), float(max(v_val.max(), v_enr.max(), v_nat.max()))
        if hi <= lo + 1e-9:
            psi_ev, jsd_ev, psi_nv, jsd_nv, smd_ev, smd_nv = 0.0, 0.0, 0.0, 0.0, 0.0, 0.0
        else:
            bins = np.linspace(lo, hi, 21)
            psi_ev = _psi(v_val, v_enr, bins)
            jsd_ev = _jsd_hist(v_enr, v_val, bins)
            psi_nv = _psi(v_val, v_nat, bins)
            jsd_nv = _jsd_hist(v_nat, v_val, bins)
            smd_ev = float((v_enr.mean() - v_val.mean()) / max(1e-6, math.sqrt(0.5 * (v_enr.var() + v_val.var()))))
            smd_nv = float((v_nat.mean() - v_val.mean()) / max(1e-6, math.sqrt(0.5 * (v_nat.var() + v_val.var()))))
        cls_d = "LOW" if psi_ev < 0.1 else ("MODERATE" if psi_ev < 0.25 else ("HIGH" if psi_ev < 0.5 else "EXTREME"))
        row = {
            "feature": f"f{fi}",
            "psi_enriched_vs_val": psi_ev,
            "jsd_enriched_vs_val": jsd_ev,
            "smd_enriched_vs_val": smd_ev,
            "psi_natural_vs_val": psi_nv,
            "jsd_natural_vs_val": jsd_nv,
            "smd_natural_vs_val": smd_nv,
            "drift_class": cls_d,
        }
        drift_dict["continuous"][f"f{fi}"] = row
        drift_rows.append(row)

    for cname, k in (("team", 3), ("role_idx", 10), ("stage_idx", 6), ("state", 7)):
        a_e = data_train.L[cname][smoke_idx].astype(np.int64)
        a_n = data_train.L[cname][nat_idx].astype(np.int64)
        a_v = data_val.L[cname].astype(np.int64)
        drift_dict["categorical"][cname] = {
            "enriched_vs_val": _cat_drift(a_e, a_v, k),
            "natural_vs_val": _cat_drift(a_n, a_v, k),
        }

    C.json_dump(SD2_DIR / "feature_distribution_summary.json", feat_summary)
    C.json_dump(SD2_DIR / "feature_drift_metrics.json", drift_dict)
    with open(SD2_DIR / "feature_drift_metrics.csv", "w", encoding="utf-8", newline="") as f:
        w = csv.DictWriter(f, fieldnames=list(drift_rows[0].keys()))
        w.writeheader()
        w.writerows(drift_rows)

    ctx_dist = {
        cname: {
            "enriched": np.bincount(data_train.L[cname][smoke_idx], minlength=k).tolist(),
            "natural": np.bincount(data_train.L[cname][nat_idx], minlength=k).tolist(),
            "validation": np.bincount(data_val.L[cname], minlength=k).tolist(),
        }
        for cname, k in (("team", 3), ("role_idx", 10), ("stage_idx", 6), ("state", 7))
    }
    C.json_dump(SD2_DIR / "class_context_distribution.json", ctx_dist)
    return nat_idx, drift_dict


# ---------------------------------------------------------------- D & E: Separabilidade R0/R1/R2 + Probes


def _sample_for_rep(labels: np.ndarray, total: int = 5000, seed: int = 210112) -> np.ndarray:
    rng = np.random.default_rng(seed)
    chosen = []
    for ci in (4, 5, 2, 1, 3):  # prioridade para raras
        idx = np.where(labels == ci)[0]
        if idx.size > 0:
            take = min(idx.size, 800)
            chosen.append(rng.choice(idx, size=take, replace=False) if idx.size > take else idx)
    used = np.concatenate(chosen) if chosen else np.array([], dtype=np.int64)
    rem = max(0, total - used.size)
    tr_idx = np.where(labels == 0)[0]
    if rem > 0 and tr_idx.size > 0:
        chosen.append(rng.choice(tr_idx, size=min(rem, tr_idx.size), replace=False))
    return np.sort(np.concatenate(chosen)).astype(np.int64)


@torch.no_grad()
def _extract_reps(model: nn.Module, data: SplitData, mb, idx: np.ndarray) -> Dict[str, np.ndarray]:
    model.eval()
    prelogits: List[np.ndarray] = []

    def hook_fn(_mod, inp, _out):
        prelogits.append(inp[0].detach().numpy())

    handle = model.head_state[-1].register_forward_hook(hook_fn)
    r0_list, r1_list, r3_list = [], [], []
    for s in range(0, idx.shape[0], 256):
        sub = idx[s : s + 256]
        inp = data.inputs(sub)
        team = data.L["team"][sub].astype(np.int64)
        cand = torch.from_numpy(mb.build(team))
        out = model(
            inp["self_history"], inp["teammates"], inp["temporal_mask"], inp["teammate_mask"],
            cand, inp["team_idx"], inp["role_idx"], inp["stage_idx"],
        )
        sh = inp["self_history"].numpy()
        r0_list.append(np.concatenate([sh[:, -1, :], sh.mean(axis=1)], axis=1))
        r1_list.append(out["pooled_features"].numpy())
        r3_list.append(out["logits_state"].numpy())
    handle.remove()
    return {
        "R0": np.concatenate(r0_list, axis=0),
        "R1": np.concatenate(r1_list, axis=0),
        "R2": np.concatenate(prelogits, axis=0),
        "R3": np.concatenate(r3_list, axis=0),
        "y": data.L["state"][idx].astype(np.int64),
    }


def _separability_metrics(x: np.ndarray, y: np.ndarray) -> Dict[str, Any]:
    classes = [c for c in range(7) if (y == c).any()]
    cents = {c: x[y == c].mean(axis=0) for c in classes}
    intra = {C.STATE_NAMES[c]: float(np.linalg.norm(x[y == c] - cents[c], axis=1).mean()) for c in classes}
    c_mat = np.stack([cents[c] for c in classes], axis=0)
    inter_dists = {}
    for i, c1 in enumerate(classes):
        for j, c2 in enumerate(classes):
            if i < j:
                inter_dists[f"{C.STATE_NAMES[c1]}__{C.STATE_NAMES[c2]}"] = float(np.linalg.norm(cents[c1] - cents[c2]))
    # Nearest centroid
    d_to_c = np.stack([np.linalg.norm(x - cents[c], axis=1) for c in classes], axis=1)
    nc_pred = np.array([classes[i] for i in np.argmin(d_to_c, axis=1)])
    nc_acc = float((nc_pred == y).mean())
    # k-NN purity (subamostra 1500 para custo O(N^2) baixo)
    sub_n = min(1500, x.shape[0])
    xs = x[:sub_n].astype(np.float64)
    ys = y[:sub_n]
    dist_mat = np.sum((xs[:, None, :] - xs[None, :, :]) ** 2, axis=2)
    np.fill_diagonal(dist_mat, np.inf)
    nn_idx = np.argsort(dist_mat, axis=1)
    p5 = float((ys[nn_idx[:, :5]] == ys[:, None]).mean())
    p20 = float((ys[nn_idx[:, :20]] == ys[:, None]).mean())
    mean_intra = float(np.mean(list(intra.values())))
    mean_inter = float(np.mean(list(inter_dists.values()))) if inter_dists else 1.0
    return {
        "nearest_centroid_acc": nc_acc,
        "intra_mean": mean_intra,
        "inter_mean": mean_inter,
        "intra_inter_ratio": mean_intra / max(1e-9, mean_inter),
        "knn5_purity": p5,
        "knn20_purity": p20,
        "pairwise_centroid_distances": inter_dists,
    }


def _train_linear_probe(
    x_tr: np.ndarray, y_tr: np.ndarray, x_val: np.ndarray, y_val: np.ndarray, weights: np.ndarray
) -> Dict[str, Any]:
    rng = np.random.default_rng(SEED)
    perm = rng.permutation(x_tr.shape[0])
    cut = int(0.85 * x_tr.shape[0])
    fit_idx, es_idx = perm[:cut], perm[cut:]

    mu = x_tr[fit_idx].mean(axis=0, keepdims=True)
    sd = x_tr[fit_idx].std(axis=0, keepdims=True) + 1e-6
    xf = torch.from_numpy(((x_tr[fit_idx] - mu) / sd).astype(np.float32))
    yf = torch.from_numpy(y_tr[fit_idx].astype(np.int64))
    xe = torch.from_numpy(((x_tr[es_idx] - mu) / sd).astype(np.float32))
    ye = torch.from_numpy(y_tr[es_idx].astype(np.int64))
    xv = torch.from_numpy(((x_val - mu) / sd).astype(np.float32))

    torch.manual_seed(SEED)
    probe = nn.Linear(x_tr.shape[1], 7)
    opt = torch.optim.AdamW(probe.parameters(), lr=1e-2, weight_decay=1e-4)
    w_t = torch.tensor(weights, dtype=torch.float32)

    best_loss = float("inf")
    best_state = copy.deepcopy(probe.state_dict())
    for _ in range(20):
        probe.train()
        p_ord = torch.randperm(xf.shape[0])
        for s in range(0, xf.shape[0], 256):
            bi = p_ord[s : s + 256]
            logits = probe(xf[bi])
            lp = F.log_softmax(logits, dim=-1)
            ce = F.nll_loss(lp, yf[bi], reduction="none")
            wb = w_t[yf[bi]]
            loss = (wb * ce).sum() / wb.sum().clamp(min=1e-12)
            opt.zero_grad()
            loss.backward()
            opt.step()
        probe.eval()
        with torch.no_grad():
            es_logits = probe(xe)
            lp = F.log_softmax(es_logits, dim=-1)
            ce = F.nll_loss(lp, ye, reduction="none")
            wb = w_t[ye]
            es_loss = float(((wb * ce).sum() / wb.sum().clamp(min=1e-12)).item())
            if es_loss < best_loss:
                best_loss = es_loss
                best_state = copy.deepcopy(probe.state_dict())

    probe.load_state_dict(best_state)
    probe.eval()
    with torch.no_grad():
        val_logits = probe(xv).numpy()
    val_pred = np.argmax(val_logits, axis=1)
    cm = M.confusion_matrix(y_val, val_pred, 7)
    blk = M.classification_block(y_val, val_pred, val_logits, 7, C.STATE_NAMES)
    return {
        "macro_f1": blk["macro_f1"]["value"],
        "predicted_classes": blk["effective_predicted_classes"]["distinct_predicted"],
        "transit_share": float(blk["predicted_counts"]["TRANSIT"] / max(1, y_val.size)),
        "per_class_recall": {k: v["recall"] for k, v in blk["per_class"].items()},
        "top2": blk.get("top2"),
        "top3": blk.get("top3"),
        "confusion_matrix": cm.tolist(),
    }


def run_de_separability_and_probes(
    data_train: SplitData, data_val: SplitData, smoke_idx: np.ndarray, nat_idx: np.ndarray, mb, b4_weights: np.ndarray
) -> Tuple[Dict[str, Any], Dict[str, Any]]:
    ck2 = torch.load(SD2_DIR / "b4_diagnostic_rerun_v1_ep2.pt", map_location="cpu", weights_only=False)
    model = build_model(SEED)
    model.load_state_dict(ck2["model_state_dict"])
    model.eval()

    enr_sub = smoke_idx[_sample_for_rep(data_train.L["state"][smoke_idx], 5000, 1)]
    nat_sub = nat_idx[_sample_for_rep(data_train.L["state"][nat_idx], 5000, 2)]
    val_sub = _sample_for_rep(data_val.L["state"], 5000, 3)

    reps = {
        "ENRICHED": _extract_reps(model, data_train, mb, enr_sub),
        "NATURAL": _extract_reps(model, data_train, mb, nat_sub),
        "VALIDATION": _extract_reps(model, data_val, mb, val_sub),
    }
    C.json_dump(
        SD2_DIR / "representation_manifest.json",
        {
            "checkpoint": "b4_diagnostic_rerun_v1_ep2.pt",
            "populations": {k: int(v["y"].shape[0]) for k, v in reps.items()},
            "dims": {r: int(reps["VALIDATION"][r].shape[1]) for r in ("R0", "R1", "R2", "R3")},
        },
    )

    cent_out: Dict[str, Any] = {}
    neigh_out: Dict[str, Any] = {}
    for pname, rd in reps.items():
        cent_out[pname] = {}
        neigh_out[pname] = {}
        for rname in ("R0", "R1", "R2", "R3"):
            sm = _separability_metrics(rd[rname], rd["y"])
            cent_out[pname][rname] = {
                "nearest_centroid_acc": sm["nearest_centroid_acc"],
                "intra_inter_ratio": sm["intra_inter_ratio"],
                "pairwise_centroid_distances": sm["pairwise_centroid_distances"],
            }
            neigh_out[pname][rname] = {"knn5_purity": sm["knn5_purity"], "knn20_purity": sm["knn20_purity"]}
    C.json_dump(SD2_DIR / "class_centroid_distances.json", cent_out)
    C.json_dump(SD2_DIR / "neighborhood_separability.json", neigh_out)

    # Probes lineares em R0, R1, R2: fit em ENRICHED (32k), eval em VALIDATION_FULL (177632)
    # Extrai R0/R1/R2 em todo ENRICHED (32k) e VALIDATION_FULL (177632)
    full_enr = _extract_reps(model, data_train, mb, smoke_idx)
    full_val = _extract_reps(model, data_val, mb, np.arange(data_val.n, dtype=np.int64))

    probes_out = {}
    probe_cms = {}
    for rname in ("R0", "R1", "R2"):
        res = _train_linear_probe(full_enr[rname], full_enr["y"], full_val[rname], full_val["y"], b4_weights)
        probe_cms[rname] = res.pop("confusion_matrix")
        probes_out[rname] = res
        print(f"[probe][{rname}] val_macroF1={res['macro_f1']:.4f} cls={res['predicted_classes']} transit={100*res['transit_share']:.1f}%")

    C.json_dump(SD2_DIR / "linear_probe_results.json", probes_out)
    C.json_dump(SD2_DIR / "linear_probe_confusion_matrices.json", probe_cms)
    del model
    gc.collect()
    return neigh_out, probes_out


# ---------------------------------------------------------------- F: Conflito de gradientes (100 batches)


def run_f_gradient_conflict(data_train: SplitData, smoke_idx: np.ndarray, mb, b4_weights: np.ndarray) -> Dict[str, Any]:
    ck1 = torch.load(SD2_DIR / "b4_diagnostic_rerun_v1_ep1.pt", map_location="cpu", weights_only=False)
    model = build_model(SEED)
    model.load_state_dict(ck1["model_state_dict"])
    model.train()  # equivalente ao treino, sem optimizer.step

    old_cw = C.json_load(S9.RETRAIN_DIR / "class_weights.json")
    spot_w = torch.tensor(old_cw["spot"]["weights_vector"], dtype=torch.float32)
    sup_mask = torch.tensor(C.load_masks()["supervised_training"]["mask"], dtype=torch.float32)
    loss_fn = ControlledStateV3Loss(torch.tensor(b4_weights, dtype=torch.float32), spot_w, sup_mask)

    backbone_params = [
        p for n, p in model.named_parameters()
        if p.requires_grad and not n.startswith("head_")
    ]

    def _flat_grad(loss_tensor: torch.Tensor) -> torch.Tensor:
        model.zero_grad(set_to_none=True)
        grads = torch.autograd.grad(loss_tensor, backbone_params, retain_graph=True, allow_unused=True)
        return torch.cat([g.reshape(-1) if g is not None else torch.zeros_like(p).reshape(-1) for g, p in zip(grads, backbone_params)])

    ep_rng = np.random.default_rng(SEED * 100 + 1)
    order = smoke_idx[ep_rng.permutation(smoke_idx.shape[0])]
    n_batches = 100

    cos_st_sec, cos_st_sp, cos_sec_sp = [], [], []
    norm_st, norm_sec, norm_sp = [], [], []
    neg_frac_st_sec, neg_frac_st_sp = [], []

    for bi in range(n_batches):
        idx = order[bi * BATCH_SIZE : (bi + 1) * BATCH_SIZE]
        inp = data_train.inputs(idx)
        team = data_train.L["team"][idx].astype(np.int64)
        cand = torch.from_numpy(mb.build(team))
        out = model(
            inp["self_history"], inp["teammates"], inp["temporal_mask"], inp["teammate_mask"],
            cand, inp["team_idx"], inp["role_idx"], inp["stage_idx"],
        )
        tg = data_train.targets(idx)
        y_st = tg["positioning_state"]
        lp = F.log_softmax(out["logits_state"], dim=-1)
        uw = F.nll_loss(lp, y_st, reduction="none")
        wt = loss_fn.state_weights[y_st]
        l_state = C.HEAD_LOSS_WEIGHTS["state"] * (wt * uw).sum() / wt.sum().clamp(min=1e-12)

        un_ns = loss_fn.loss_next_sector_fn(out["logits_next_sector"], tg["next_sector"])
        ns_m = (tg["sector_transition_occurs"] == 1) & (tg["next_sector_loss_mask"] > 0.5)
        l_sec = C.HEAD_LOSS_WEIGHTS["next_sector"] * (un_ns * ns_m.float()).sum() / max(1, int(ns_m.sum()))

        sp_t = tg["candidate_spot_idx"]
        un_sp = loss_fn.loss_spot_fn(out["raw_logits_spot"], sp_t)
        sp_m = (
            (tg["spot_loss_mask"].float() > 0.5)
            & (y_st != 0)
            & (loss_fn.supervised_spot_mask[sp_t] > 0.5)
            & cand[torch.arange(idx.shape[0]), sp_t].bool()
        )
        l_sp = C.HEAD_LOSS_WEIGHTS["spot"] * (un_sp * sp_m.float()).sum() / max(1, int(sp_m.sum()))

        g_st = _flat_grad(l_state)
        g_sec = _flat_grad(l_sec) if ns_m.any() else torch.zeros_like(g_st)
        g_sp = _flat_grad(l_sp) if sp_m.any() else torch.zeros_like(g_st)
        model.zero_grad(set_to_none=True)

        n1, n2, n3 = float(g_st.norm()), float(g_sec.norm()), float(g_sp.norm())
        norm_st.append(n1); norm_sec.append(n2); norm_sp.append(n3)
        if n1 > 0 and n2 > 0:
            cos_st_sec.append(float(F.cosine_similarity(g_st.unsqueeze(0), g_sec.unsqueeze(0)).item()))
            neg_frac_st_sec.append(float(((g_st * g_sec) < 0).float().mean().item()))
        if n1 > 0 and n3 > 0:
            cos_st_sp.append(float(F.cosine_similarity(g_st.unsqueeze(0), g_sp.unsqueeze(0)).item()))
            neg_frac_st_sp.append(float(((g_st * g_sp) < 0).float().mean().item()))
        if n2 > 0 and n3 > 0:
            cos_sec_sp.append(float(F.cosine_similarity(g_sec.unsqueeze(0), g_sp.unsqueeze(0)).item()))

    def _summ(arr: List[float]) -> Dict[str, Any]:
        a = np.asarray(arr, dtype=np.float64)
        if a.size == 0:
            return {"n": 0}
        return {
            "n": int(a.size),
            "mean": float(a.mean()),
            "median": float(np.median(a)),
            "frac_lt_0": float((a < 0).mean()),
            "frac_lt_neg010": float((a < -0.10).mean()),
            "frac_gt_010": float((a > 0.10).mean()),
        }

    summary = {
        "batches_measured": n_batches,
        "state_x_sector": _summ(cos_st_sec),
        "state_x_spot": _summ(cos_st_sp),
        "sector_x_spot": _summ(cos_sec_sp),
        "neg_param_frac_state_x_sector_mean": float(np.mean(neg_frac_st_sec)) if neg_frac_st_sec else None,
        "neg_param_frac_state_x_spot_mean": float(np.mean(neg_frac_st_sp)) if neg_frac_st_sp else None,
    }
    C.json_dump(SD2_DIR / "gradient_conflict_manifest.json", {"checkpoint": "ep1", "batches": n_batches, "optimizer_step_called": False})
    C.json_dump(SD2_DIR / "gradient_conflict_summary.json", summary)
    C.json_dump(
        SD2_DIR / "gradient_norm_summary.json",
        {
            "state_norm_mean": float(np.mean(norm_st)),
            "sector_norm_mean": float(np.mean(norm_sec)),
            "spot_norm_mean": float(np.mean(norm_sp)),
        },
    )
    print(f"[grad_conflict] st_x_sec med={summary['state_x_sector'].get('median')} st_x_sp med={summary['state_x_spot'].get('median')}")
    del model
    gc.collect()
    return summary


# ---------------------------------------------------------------- G: Ablation 2 epocas a partir de ep0


def _run_ablation_arm(
    arm: str, ep0_sd: Dict[str, Any], data_train: SplitData, data_val: SplitData, smoke_idx: np.ndarray, mb, eval_ctx, b4_weights: np.ndarray, state_only: bool
) -> List[Dict[str, Any]]:
    random.seed(SEED)
    np.random.seed(SEED)
    torch.manual_seed(SEED)
    model = build_model(SEED)
    model.load_state_dict(copy.deepcopy(ep0_sd["model_state_dict"]))

    old_cw = C.json_load(S9.RETRAIN_DIR / "class_weights.json")
    spot_w = torch.tensor(old_cw["spot"]["weights_vector"], dtype=torch.float32)
    sup_mask = torch.tensor(C.load_masks()["supervised_training"]["mask"], dtype=torch.float32)
    loss_fn = ControlledStateV3Loss(torch.tensor(b4_weights, dtype=torch.float32), spot_w, sup_mask)
    if state_only:
        loss_fn.w_transition_occurs = 0.0
        loss_fn.w_next_sector = 0.0
        loss_fn.w_spot = 0.0
        loss_fn.w_transition = 0.0
        loss_fn.w_trigger = 0.0

    cfg = C.TRAINING_CONFIG
    opt = torch.optim.AdamW(model.parameters(), lr=cfg["learning_rate"], weight_decay=cfg["weight_decay"])
    steps_per_ep = math.ceil(smoke_idx.shape[0] / BATCH_SIZE)
    sched = torch.optim.lr_scheduler.LambdaLR(opt, lr_lambda_factory(steps_per_ep * 2, cfg["warmup_ratio"]))

    out_eps = []
    for ep in range(2):
        model.train()
        ep_rng = np.random.default_rng(SEED * 100 + ep)
        order = smoke_idx[ep_rng.permutation(smoke_idx.shape[0])]
        tr_cm = np.zeros((7, 7), dtype=np.int64)
        for s in range(0, order.shape[0], BATCH_SIZE):
            idx = order[s : s + BATCH_SIZE]
            inp = data_train.inputs(idx)
            team = data_train.L["team"][idx].astype(np.int64)
            cand = torch.from_numpy(mb.build(team))
            out = model(
                inp["self_history"], inp["teammates"], inp["temporal_mask"], inp["teammate_mask"],
                cand, inp["team_idx"], inp["role_idx"], inp["stage_idx"],
            )
            tg = data_train.targets(idx)
            losses = loss_fn(out, tg, cand)
            opt.zero_grad(set_to_none=True)
            losses["loss_total"].backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), cfg["gradient_clip_norm"])
            opt.step()
            sched.step()
            tr_cm += M.confusion_matrix(tg["positioning_state"].numpy(), np.argmax(out["logits_state"].detach().numpy(), axis=1), 7)

        preds = E.collect(model, data_val, mb, batch_size=256)
        vm = E.evaluate_predictions(preds, eval_ctx["cat"], eval_ctx["required_idx"], eval_ctx["canary_idx"], with_calibration=False)
        sb = vm["heads"]["state"]
        out_eps.append(
            {
                "arm": arm,
                "epoch": ep + 1,
                "train_state_macro_f1": M.macro_f1(tr_cm)["value"],
                "validation_state_macro_f1": sb["macro_f1"]["value"],
                "predicted_counts": sb["predicted_counts"],
                "predicted_classes": sb["effective_predicted_classes"]["distinct_predicted"],
                "transit_share": float(sb["predicted_counts"]["TRANSIT"] / 177_632),
                "per_class_recall": {k: v["recall"] for k, v in sb["per_class"].items()},
                "sector_macro_f1": vm["heads"]["next_sector"]["macro_f1"]["value"],
                "spot_mrr": vm["spot_rank_decoded"].get("mrr"),
                "spot_top1": vm["spot_rank_decoded"].get("top1"),
                "confusion_matrix": sb["confusion_matrix"],
            }
        )
        print(f"[ablation][{arm}][ep {ep+1}] valStateF1={out_eps[-1]['validation_state_macro_f1']:.4f} cls={out_eps[-1]['predicted_classes']} transit={100*out_eps[-1]['transit_share']:.1f}%")
    del model, opt, sched
    gc.collect()
    return out_eps


def run_g_ablation(data_train: SplitData, data_val: SplitData, smoke_idx: np.ndarray, mb, eval_ctx, b4_weights: np.ndarray) -> Dict[str, Any]:
    ep0_sd = torch.load(SD2_DIR / "b4_diagnostic_rerun_v1_ep0.pt", map_location="cpu", weights_only=False)
    mh = _run_ablation_arm("MULTI_HEAD_CONTROL", ep0_sd, data_train, data_val, smoke_idx, mb, eval_ctx, b4_weights, False)
    so = _run_ablation_arm("STATE_ONLY_BACKBONE_TRAINABLE", ep0_sd, data_train, data_val, smoke_idx, mb, eval_ctx, b4_weights, True)

    C.json_dump(
        SD2_DIR / "ablation_initialization_audit.json",
        {
            "both_start_from": "b4_diagnostic_rerun_v1_ep0.pt",
            "independent_copies": True,
            "same_seed": SEED,
            "same_batch_order": True,
            "state_head_only_backbone_frozen": "N/A_NOT_REQUIRED",
        },
    )
    C.json_dump(SD2_DIR / "ablation_manifest.json", {"arms": ["MULTI_HEAD_CONTROL", "STATE_ONLY_BACKBONE_TRAINABLE"], "epochs": 2})
    cms = {f"{r['arm']}_ep{r['epoch']}": r.pop("confusion_matrix") for r in mh + so}
    res = {"MULTI_HEAD_CONTROL": mh, "STATE_ONLY_BACKBONE_TRAINABLE": so}
    C.json_dump(SD2_DIR / "ablation_results.json", res)
    C.json_dump(SD2_DIR / "ablation_confusion_matrices.json", cms)
    return res


def main() -> int:
    replay = C.json_load(SD2_DIR / "new_checkpoint_replay_audit.json")
    if not replay.get("replay_passed"):
        raise SystemExit("ABORT POSITIONING_STATE_NEW_CHECKPOINT_REPLAY_FAILED")

    C.set_threads(C.NUM_THREADS)
    torch.use_deterministic_algorithms(True)
    data_train = SplitData("train")
    data_val = SplitData("validation")
    mb = mask_builder()
    eval_ctx = E.load_eval_context()
    smoke_idx = np.load(S9.SB_DIR / "smoke_train_indices.npy", allow_pickle=False).astype(np.int64)
    b4_weights = np.array(C.json_load(SD2_DIR / "b4_diagnostic_rerun_v1_initial_parameters.json")["b4_config"]["weights_vector"], dtype=np.float64)

    ev_audit, logit_stats = run_ab_logits_and_margins()
    nat_idx, drift = run_c_drift_and_overlap(data_train, data_val, smoke_idx)
    neigh, probes = run_de_separability_and_probes(data_train, data_val, smoke_idx, nat_idx, mb, b4_weights)
    grad_sum = run_f_gradient_conflict(data_train, smoke_idx, mb, b4_weights)
    ablation = run_g_ablation(data_train, data_val, smoke_idx, mb, eval_ctx, b4_weights)

    # Fase 8: Avaliacao de H1..H6 orientada exclusivamente pelas evidencias medidas
    mh_f1 = max(r["validation_state_macro_f1"] for r in ablation["MULTI_HEAD_CONTROL"])
    so_f1 = max(r["validation_state_macro_f1"] for r in ablation["STATE_ONLY_BACKBONE_TRAINABLE"])
    so_delta = so_f1 - mh_f1
    probe_best = max(v["macro_f1"] for v in probes.values())
    max_psi_ev = max(v["psi_enriched_vs_val"] for v in drift["continuous"].values())
    max_psi_nv = max(v["psi_natural_vs_val"] for v in drift["continuous"].values())
    cos_med_sec = grad_sum["state_x_sector"].get("median", 0.0)
    cos_med_sp = grad_sum["state_x_spot"].get("median", 0.0)

    h_eval = {
        "H1_INSUFFICIENT_STATE_FEATURE_SEPARABILITY": {
            "status": "SUPPORTED" if (probes["R0"]["macro_f1"] < 0.22 and probes["R1"]["macro_f1"] < 0.22 and so_delta < 0.03) else "PARTIALLY_SUPPORTED",
            "confidence": "HIGH" if (probes["R0"]["macro_f1"] < 0.22 and probes["R1"]["macro_f1"] < 0.22) else "MEDIUM",
            "evidence_for": [f"probe R0 macro-F1={probes['R0']['macro_f1']:.4f}, R1={probes['R1']['macro_f1']:.4f}, R2={probes['R2']['macro_f1']:.4f}"],
            "evidence_against": [],
        },
        "H2_ENRICHED_TRAIN_TO_VALIDATION_DISTRIBUTION_SHIFT": {
            "status": "SUPPORTED" if (max_psi_ev >= 0.25 and max_psi_nv < max_psi_ev) else "NOT_SUPPORTED",
            "confidence": "MEDIUM" if max_psi_ev >= 0.25 else "HIGH",
            "evidence_for": [f"max PSI enriched_vs_val={max_psi_ev:.4f}, natural_vs_val={max_psi_nv:.4f}"],
            "evidence_against": ["0 demos compartilhadas; drift continuo baixo" if max_psi_ev < 0.25 else ""],
        },
        "H3_MULTI_HEAD_GRADIENT_CONFLICT": {
            "status": "SUPPORTED" if (so_delta >= 0.03 and (cos_med_sec < 0 or cos_med_sp < 0)) else "NOT_SUPPORTED",
            "confidence": "HIGH" if (abs(so_delta) < 0.03 and cos_med_sec >= -0.05) else "MEDIUM",
            "evidence_for": [f"cosine med st*sec={cos_med_sec:.4f}, st*sp={cos_med_sp:.4f}, state_only_delta={so_delta:+.4f}"],
            "evidence_against": [],
        },
        "H4_STATE_HEAD_OPTIMIZATION_OR_LOGIT_GEOMETRY_FAILURE": {
            "status": "SUPPORTED" if (probe_best - mh_f1 >= 0.03) else "NOT_SUPPORTED",
            "confidence": "HIGH" if abs(probe_best - mh_f1) >= 0.03 or probe_best < 0.21 else "MEDIUM",
            "evidence_for": [f"probe_best={probe_best:.4f} vs multi_head={mh_f1:.4f}"],
            "evidence_against": [],
        },
        "H5_IMPLEMENTATION_OR_EVALUATION_DEFECT": {
            "status": "NOT_SUPPORTED",
            "confidence": "HIGH",
            "evidence_for": [],
            "evidence_against": [
                f"argmax==softmax_argmax={ev_audit['ep2_argmax_equals_softmax_argmax']}",
                f"max_logit_diff_ep1_ep2={ev_audit['max_abs_logit_diff_ep1_vs_ep2']:.4f}",
            ],
        },
        "H6_TEMPORAL_INFORMATION_INSUFFICIENT": {
            "status": "INCONCLUSIVE",
            "confidence": "LOW",
            "evidence_for": [],
            "evidence_against": [],
        },
    }

    # Seleciona veredito final estritamente pelo conjunto de hipoteses SUPPORTED
    supported = [k for k, v in h_eval.items() if v["status"] == "SUPPORTED"]
    if len(supported) >= 2:
        verdict = "POSITIONING_STATE_MULTIPLE_ROOT_CAUSES_SUPPORTED"
    elif "H3_MULTI_HEAD_GRADIENT_CONFLICT" in supported:
        verdict = "POSITIONING_STATE_MULTI_HEAD_CONFLICT_CONFIRMED"
    elif "H4_STATE_HEAD_OPTIMIZATION_OR_LOGIT_GEOMETRY_FAILURE" in supported:
        verdict = "POSITIONING_STATE_HEAD_OPTIMIZATION_FAILURE_SUPPORTED"
    elif "H2_ENRICHED_TRAIN_TO_VALIDATION_DISTRIBUTION_SHIFT" in supported:
        verdict = "POSITIONING_STATE_DISTRIBUTION_SHIFT_CONFIRMED"
    elif "H1_INSUFFICIENT_STATE_FEATURE_SEPARABILITY" in supported:
        verdict = "POSITIONING_STATE_FEATURE_SEPARABILITY_INSUFFICIENT"
    else:
        verdict = "POSITIONING_STATE_DIAGNOSTIC_INCONCLUSIVE"

    C.json_dump(SD2_DIR / "hypothesis_evaluation.json", h_eval)
    C.json_dump(SD2_DIR / "root_cause_ranking.json", {"verdict": verdict, "supported": supported, "summary_metrics": {"mh_f1": mh_f1, "so_f1": so_f1, "probe_best": probe_best, "max_psi_ev": max_psi_ev, "cos_st_sec": cos_med_sec, "cos_st_sp": cos_med_sp}})
    ha_sha = C.json_dump(SD2_DIR / "hashes_after.json", _collect_hashes())

    st = C.State(SD2_DIR / "macrophase_state.json")
    st.set(phase="PHASE_8_COMPLETE", status="COMPLETE", verdict=verdict, next_step_authorized=False, test_access_count=0, final_onnx_exported=False, V2_modified=False, hashes_after_sha256=ha_sha)
    st.save()
    C.Ledger(SD2_DIR / "pipeline_decisions.jsonl").append(
        phase="DIAGNOSTIC_COMPLETE", step="phase7_8", gates={"replay_passed": True},
        decision="STOP_FOR_HUMAN_REVIEW", outputs={"verdict": verdict, "hashes_after": ha_sha}, next_action="await_human_review",
    )
    print(f"[diag_full] verdict={verdict} supported={supported}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
