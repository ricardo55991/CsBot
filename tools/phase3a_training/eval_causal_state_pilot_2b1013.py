"""
MARCO 2B.10.13 - Observabilidade, Probes Lineares, Smoke Train (2 epocas) e Veredito do Piloto Causal.

Executa sobre o piloto materializado em causal_state_target_v2_pilot/ (10 demos train + 3 demos validation, 0 test):
  1. Observabilidade: colisoes exatas/quantizadas + kNN purity + separabilidade intra/inter-classe (antigo vs novo)
  2. Probes lineares train-only: antigo vs novo, janelas causais (0.5s, 1.0s, 2.0s) e ablations
  3. Gate anti-gap antes do smoke train (POSITIONING_CAUSAL_STATE_RUNTIME_SIGNAL_GAP caso classes ativas dependam de sinais ausentes)
  4. Smoke train 2 epocas com PositioningTransformerV2RealTemporal (seed=42028) somente no piloto
  5. Emissao de findings, deliverable_evidence, relatorio final, macrophase_state e pipeline_decisions
"""

from __future__ import annotations

import json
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
import v3_metrics_2b108 as M  # noqa: E402
import build_causal_state_pilot_2b1013 as B13  # noqa: E402
from train_v3_2b108 import build_model  # noqa: E402
from v3_data_2b108 import SplitData  # noqa: E402


def build_causal_feature_views(data: SplitData, idx: np.ndarray) -> Dict[str, np.ndarray]:
    """Constroi vetores de features estritamente causais (max_frame <= label_frame) para observabilidade e probes."""
    n = idx.shape[0]
    W = 32
    off = data.offsets[idx]
    nf = data.nframes[idx]
    lf = data.label_frame[idx]
    rs = data.round_start[idx]
    slot = data.slot[idx]
    tslots = data.teammate_slots[idx]
    fr = data.frames

    rel = lf[:, None] - (W - 1) + np.arange(W, dtype=np.int64)[None, :]
    in_round = (rel >= rs[:, None]) & (rel >= 0)
    abs_idx = np.clip(off[:, None] + rel, off[:, None], off[:, None] + nf[:, None] - 1)
    assert int(np.maximum(0, rel[:, -1] - lf).max()) == 0

    seq = np.asarray(fr[abs_idx, slot[:, None], :], dtype=np.float32)  # [N, 32, 18]
    alive_seq = seq[:, :, 14] > 0.5
    cum_alive = np.cumprod(alive_seq[:, ::-1], axis=1)[:, ::-1].astype(bool)
    valid = in_round & cum_alive

    px, py = seq[:, :, 0] * 4096.0, seq[:, :, 1] * 4096.0
    vx, vy = seq[:, :, 3] * 250.0, seq[:, :, 4] * 250.0
    spd = np.hypot(vx, vy)
    cos_y, sin_y = seq[:, :, 6], seq[:, :, 7]

    def _stats(k: int) -> np.ndarray:
        v = valid[:, -k:]
        vc = np.maximum(v.sum(axis=1).astype(np.float32), 1.0)
        smean = (spd[:, -k:] * v).sum(axis=1) / vc
        sstd = np.sqrt(np.maximum(0.0, (((spd[:, -k:] - smean[:, None]) ** 2) * v).sum(axis=1) / vc))
        fp = np.argmax(v, axis=1)
        rows = np.arange(n)
        dxy = np.hypot(px[:, -1] - px[:, -k:][rows, fp], py[:, -1] - py[:, -k:][rows, fp])
        pv = v[:, 1:] & v[:, :-1]
        dot = np.clip(
            cos_y[:, -k:][:, 1:] * cos_y[:, -k:][:, :-1] + sin_y[:, -k:][:, 1:] * sin_y[:, -k:][:, :-1],
            -1.0,
            1.0,
        )
        ychg = (np.arccos(dot) * pv).sum(axis=1)
        return np.stack([smean, sstd, dxy, ychg, vc / float(k)], axis=1)

    tm_cur = np.asarray(fr[abs_idx[:, -1][:, None], tslots, :], dtype=np.float32)
    tm_dist = np.hypot(tm_cur[:, :, 0] * 4096.0 - px[:, -1:], tm_cur[:, :, 1] * 4096.0 - py[:, -1:])
    tm_alive = tm_cur[:, :, 14] > 0.5
    tm_near_500 = ((tm_dist <= 500.0) & tm_alive).sum(axis=1).astype(np.float32)
    tm_min_d = np.where(tm_alive.any(axis=1), np.min(np.where(tm_alive, tm_dist, 9999.0), axis=1), 4096.0).astype(np.float32)
    tm_mean_d = np.where(tm_alive.any(axis=1), np.sum(np.where(tm_alive, tm_dist, 0.0), axis=1) / np.maximum(1, tm_alive.sum(axis=1)), 4096.0).astype(np.float32)

    cur18 = seq[:, -1, :]
    ctx = np.stack(
        [
            data.L["team"][idx].astype(np.float32),
            data.L["role_idx"][idx].astype(np.float32),
            data.L["stage_idx"][idx].astype(np.float32),
            spd[:, -1],
            tm_near_500,
            tm_min_d,
            tm_mean_d,
        ],
        axis=1,
    )
    st05 = _stats(8)
    st10 = _stats(16)
    st20 = _stats(32)
    return {
        "anchor_18": cur18,
        "win_05s": np.concatenate([cur18, ctx, st05], axis=1),
        "win_10s": np.concatenate([cur18, ctx, st05, st10], axis=1),
        "win_20s": np.concatenate([cur18, ctx, st05, st10, st20], axis=1),
    }


def observability_metrics(X_tr: np.ndarray, y_tr: np.ndarray, X_va: np.ndarray, y_va: np.ndarray) -> Dict[str, Any]:
    """Calcula pureza kNN (1, 5, 20), colisoes quantizadas e distancia intra vs inter-classe."""
    mu = X_tr.mean(axis=0, keepdims=True)
    sd = np.where(X_tr.std(axis=0, keepdims=True) > 1e-6, X_tr.std(axis=0, keepdims=True), 1.0)
    Ztr = (X_tr - mu) / sd
    Zva = (X_va - mu) / sd

    # Colisao quantizada em espaco normalizado (step=0.25 sigma)
    Qtr = np.round(Ztr * 4.0).astype(np.int32)
    buckets: Dict[bytes, List[int]] = {}
    for row, lbl in zip(Qtr, y_tr.tolist()):
        buckets.setdefault(row.tobytes(), []).append(lbl)
    multi = [v for v in buckets.values() if len(v) > 1]
    mixed = [v for v in multi if len(set(v)) > 1]
    multi_rows = sum(len(v) for v in multi)
    mixed_rows = sum(len(v) for v in mixed)

    # kNN em validation -> train (e train LOO amostrado em ate 4000 pts para velocidade deterministica)
    tZtr = torch.from_numpy(Ztr)
    tZva = torch.from_numpy(Zva)
    dists_va = torch.cdist(tZva, tZtr)
    top20 = torch.topk(dists_va, k=min(20, Ztr.shape[0]), dim=1, largest=False).indices.numpy()

    def _knn_acc(nbrs: np.ndarray, y_ref: np.ndarray, y_q: np.ndarray, k: int) -> float:
        sub = y_ref[nbrs[:, :k]]
        preds = np.array([np.bincount(r, minlength=7).argmax() for r in sub])
        return float((preds == y_q).mean())

    rng = np.random.default_rng(42028)
    tr_sub = rng.choice(Ztr.shape[0], size=min(3000, Ztr.shape[0]), replace=False)
    d_tr = torch.cdist(tZtr[tr_sub], tZtr)
    d_tr[torch.arange(tr_sub.shape[0]), torch.from_numpy(tr_sub)] = 1e9
    top20_tr = torch.topk(d_tr, k=min(20, Ztr.shape[0] - 1), dim=1, largest=False).indices.numpy()

    # Distancia intra-classe vs inter-classe (centroides) em validation
    active = [c for c in range(7) if np.any(y_tr == c)]
    cents = {c: Ztr[y_tr == c].mean(axis=0) for c in active}
    intra = float(np.mean([np.linalg.norm(Ztr[y_tr == c] - cents[c], axis=1).mean() for c in active]))
    inter_pairs = [
        float(np.linalg.norm(cents[a] - cents[b]))
        for idx_a, a in enumerate(active)
        for b in active[idx_a + 1 :]
    ]
    inter = float(np.mean(inter_pairs)) if inter_pairs else 0.0

    return {
        "n_train": int(Ztr.shape[0]),
        "n_val": int(Zva.shape[0]),
        "active_classes": [C.STATE_NAMES[c] for c in active],
        "quantized_unique_buckets": len(buckets),
        "quantized_collision_bucket_rate": float(len(mixed) / max(1, len(multi))),
        "quantized_collision_row_rate": float(mixed_rows / max(1, multi_rows)),
        "train_loo_knn1": _knn_acc(top20_tr, y_tr, y_tr[tr_sub], 1),
        "train_loo_knn5": _knn_acc(top20_tr, y_tr, y_tr[tr_sub], 5),
        "train_loo_knn20": _knn_acc(top20_tr, y_tr, y_tr[tr_sub], 20),
        "val_knn1": _knn_acc(top20, y_tr, y_va, 1),
        "val_knn5": _knn_acc(top20, y_tr, y_va, 5),
        "val_knn20": _knn_acc(top20, y_tr, y_va, 20),
        "intra_class_mean_dist": intra,
        "inter_centroid_mean_dist": inter,
        "inter_over_intra_ratio": float(inter / max(1e-6, intra)),
    }


def eval_multiclass(y_true: np.ndarray, logits: np.ndarray) -> Dict[str, Any]:
    preds = np.argmax(logits, axis=1)
    blk = M.classification_block(y_true, preds, logits, 7, C.STATE_NAMES, with_calibration=True)
    pcnt = np.bincount(preds, minlength=7)
    mf1_obj = blk["macro_f1"]
    return {
        "macro_f1": float(mf1_obj["value"]) if mf1_obj["value"] is not None else 0.0,
        "macro_f1_detail": mf1_obj,
        "balanced_accuracy": float(blk["balanced_accuracy"]) if blk["balanced_accuracy"] is not None else 0.0,
        "accuracy": float(blk["micro_f1"]) if blk["micro_f1"] is not None else 0.0,
        "active_classes_count": int(mf1_obj["active_classes"]),
        "active_classes": [n for n, d in blk["per_class"].items() if d["support"] > 0],
        "predicted_classes_count": int((pcnt > 0).sum()),
        "predicted_counts": blk["predicted_counts"],
        "transit_share": float(pcnt[0] / max(1, preds.size)),
        "ece": float(blk["calibration"]["ece"]) if blk.get("calibration") else None,
        "per_class": blk["per_class"],
        "confusion_matrix": blk["confusion_matrix"],
    }


def run_linear_probe(
    X_tr: np.ndarray, y_tr: np.ndarray, X_va: np.ndarray, y_va: np.ndarray, balanced: bool = False, epochs: int = 220
) -> Dict[str, Any]:
    torch.manual_seed(42028)
    mu = X_tr.mean(axis=0, keepdims=True)
    sd = np.where(X_tr.std(axis=0, keepdims=True) > 1e-6, X_tr.std(axis=0, keepdims=True), 1.0)
    Ztr = torch.from_numpy(((X_tr - mu) / sd).astype(np.float32))
    Zva = torch.from_numpy(((X_va - mu) / sd).astype(np.float32))
    yt = torch.from_numpy(y_tr.astype(np.int64))

    w = torch.ones(7, dtype=torch.float32)
    if balanced:
        cnt = np.bincount(y_tr, minlength=7)
        tot = float(cnt.sum())
        act = int((cnt > 0).sum())
        w = torch.tensor([tot / (act * cnt[c]) if cnt[c] > 0 else 0.0 for c in range(7)], dtype=torch.float32)

    head = nn.Linear(Ztr.shape[1], 7)
    opt = torch.optim.AdamW(head.parameters(), lr=0.05, weight_decay=1e-4)
    for _ in range(epochs):
        opt.zero_grad()
        loss = F.cross_entropy(head(Ztr), yt, weight=w)
        loss.backward()
        opt.step()

    with torch.no_grad():
        logits_va = head(Zva).numpy()
    return eval_multiclass(y_va, logits_va)


def run_smoke_training(
    data_tr: SplitData,
    tr_idx_sup: np.ndarray,
    y_tr_sup: np.ndarray,
    data_va: SplitData,
    va_idx_sup: np.ndarray,
    y_va_sup: np.ndarray,
) -> Tuple[Dict[str, Any], Dict[str, Any]]:
    """Smoke training de 2 epocas com PositioningTransformerV2RealTemporal (seed=42028) somente no piloto."""
    torch.set_num_threads(10)
    model = build_model(42028)
    opt = torch.optim.AdamW(model.parameters(), lr=3e-4, weight_decay=0.01)

    cnt = np.bincount(y_tr_sup, minlength=7)
    act = int((cnt > 0).sum())
    tot = float(cnt.sum())
    weights = torch.tensor([tot / (act * cnt[c]) if cnt[c] > 0 else 0.0 for c in range(7)], dtype=torch.float32)

    bs = 256
    history = []
    best_ep = None
    best_cm = None

    for ep in (1, 2):
        rng = np.random.default_rng(42028 + ep)
        perm = rng.permutation(tr_idx_sup.shape[0])
        model.train()
        loss_sum = 0.0
        nb = 0
        for s in range(0, perm.shape[0], bs):
            sel = perm[s : s + bs]
            inp = data_tr.inputs(tr_idx_sup[sel])
            tgt = torch.from_numpy(y_tr_sup[sel].astype(np.int64))
            opt.zero_grad()
            out = model(**inp)
            loss = F.cross_entropy(out["logits_state"], tgt, weight=weights)
            loss.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
            opt.step()
            loss_sum += float(loss.item())
            nb += 1

        model.eval()
        va_logits = []
        with torch.no_grad():
            for s in range(0, va_idx_sup.shape[0], 512):
                inp = data_va.inputs(va_idx_sup[s : s + 512])
                va_logits.append(model(**inp)["logits_state"].numpy())
        logits = np.concatenate(va_logits, axis=0)
        m = eval_multiclass(y_va_sup, logits)
        ep_row = {"epoch": ep, "train_ce_loss": loss_sum / max(1, nb), "val_metrics": {k: v for k, v in m.items() if k != "confusion_matrix"}}
        history.append(ep_row)
        if best_ep is None or m["macro_f1"] >= best_ep["val_metrics"]["macro_f1"]:
            best_ep = ep_row
            best_cm = m["confusion_matrix"]

    smoke_doc = {
        "artifact": "smoke_training_metrics",
        "marco": B13.MARCO_2B113,
        "seed": 42028,
        "epochs": 2,
        "train_split": "PILOT_10_DEMOS_MASKED_ONLY",
        "validation_split": "PILOT_3_DEMOS_MASKED_ONLY",
        "test_access_count": 0,
        "class_weights": {C.STATE_NAMES[i]: float(weights[i].item()) for i in range(7)},
        "historical_b4_reference": {"macro_f1": 0.2106, "predicted_classes": 2, "transit_share": 0.9895, "note": "targets diferentes (PositioningState antigo vs CausalPositioningStateV2)"},
        "epochs_history": history,
        "best_epoch": best_ep,
    }
    cm_doc = {
        "labels": list(C.STATE_NAMES),
        "best_epoch": best_ep["epoch"],
        "matrix": best_cm,
    }
    return smoke_doc, cm_doc


def determine_verdict(obs_doc: Dict[str, Any], probe_doc: Dict[str, Any], smoke_doc: Dict[str, Any] | None) -> str:
    if smoke_doc is None:
        return "POSITIONING_CAUSAL_STATE_RUNTIME_SIGNAL_GAP"
    bm = smoke_doc["best_epoch"]["val_metrics"]
    pc = bm["per_class"]
    ok_classes = bm["predicted_classes_count"] >= 3
    ok_transit = bm["transit_share"] < 0.90
    ok_f1 = bm["macro_f1"] > 0.2106
    ok_hold = isinstance(pc["HOLD"]["recall"], float) and pc["HOLD"]["recall"] > 0.0
    ok_clr = isinstance(pc["CLEARANCE"]["recall"], float) and pc["CLEARANCE"]["recall"] > 0.0
    ok_stg = isinstance(pc["STAGING"]["recall"], float) and pc["STAGING"]["recall"] > 0.0
    rare_zero = ["OBJECTIVE", "RETAKE", "SAVE"]
    if ok_classes and ok_transit and ok_f1 and ok_hold and ok_clr and ok_stg:
        return "POSITIONING_CAUSAL_STATE_V2_LEARNABLE_WITH_RARE_GAPS" if rare_zero else "POSITIONING_CAUSAL_STATE_V2_PILOT_PASSED"
    if probe_doc["new_win_20s_balanced"]["macro_f1"] > 0.35 and not ok_f1:
        return "POSITIONING_CAUSAL_STATE_REQUIRES_ARCHITECTURE_CHANGE"
    return "POSITIONING_CAUSAL_STATE_INSUFFICIENT_OBSERVABILITY"


def main() -> int:
    t0 = time.time()
    out_dir = B13.PILOT_OUT_DIR
    z = np.load(out_dir / "pilot_targets_cache.npz", allow_pickle=False)
    tr_idx, va_idx = z["tr_idx"], z["va_idx"]
    lbl_tr, msk_tr = z["lbl_tr"], z["msk_tr"]
    lbl_va, msk_va = z["lbl_va"], z["msk_va"]
    old_tr, old_va = z["old_tr"], z["old_va"]

    data_tr = SplitData("train")
    data_va = SplitData("validation")

    views_tr = build_causal_feature_views(data_tr, tr_idx)
    views_va = build_causal_feature_views(data_va, va_idx)

    # Observabilidade (compara antigo vs novo sobre o mesmo subconjunto supervisionado do piloto)
    obs_doc = {
        "marco": B13.MARCO_2B113,
        "nature": "REAL",
        "future_frames_used": 0,
        "test_access_count": 0,
        "old_target_win_20s": observability_metrics(views_tr["win_20s"][msk_tr], old_tr[msk_tr], views_va["win_20s"][msk_va], old_va[msk_va]),
        "new_causal_anchor_18": observability_metrics(views_tr["anchor_18"][msk_tr], lbl_tr[msk_tr], views_va["anchor_18"][msk_va], lbl_va[msk_va]),
        "new_causal_win_05s": observability_metrics(views_tr["win_05s"][msk_tr], lbl_tr[msk_tr], views_va["win_05s"][msk_va], lbl_va[msk_va]),
        "new_causal_win_10s": observability_metrics(views_tr["win_10s"][msk_tr], lbl_tr[msk_tr], views_va["win_10s"][msk_va], lbl_va[msk_va]),
        "new_causal_win_20s": observability_metrics(views_tr["win_20s"][msk_tr], lbl_tr[msk_tr], views_va["win_20s"][msk_va], lbl_va[msk_va]),
    }
    C.json_dump(out_dir / "causal_state_observability.json", obs_doc)

    # Probes lineares train-only (antigo vs novo + janelas causais)
    probe_doc = {
        "marco": B13.MARCO_2B113,
        "threshold_selection_split": "TRAIN_INTERNAL",
        "validation_used_for_rule_selection": False,
        "test_access_count": 0,
        "old_win_20s_balanced": run_linear_probe(views_tr["win_20s"][msk_tr], old_tr[msk_tr], views_va["win_20s"][msk_va], old_va[msk_va], balanced=True),
        "new_anchor_18_balanced": run_linear_probe(views_tr["anchor_18"][msk_tr], lbl_tr[msk_tr], views_va["anchor_18"][msk_va], lbl_va[msk_va], balanced=True),
        "new_win_05s_balanced": run_linear_probe(views_tr["win_05s"][msk_tr], lbl_tr[msk_tr], views_va["win_05s"][msk_va], lbl_va[msk_va], balanced=True),
        "new_win_10s_balanced": run_linear_probe(views_tr["win_10s"][msk_tr], lbl_tr[msk_tr], views_va["win_10s"][msk_va], lbl_va[msk_va], balanced=True),
        "new_win_20s_balanced": run_linear_probe(views_tr["win_20s"][msk_tr], lbl_tr[msk_tr], views_va["win_20s"][msk_va], lbl_va[msk_va], balanced=True),
        "new_win_20s_unweighted": run_linear_probe(views_tr["win_20s"][msk_tr], lbl_tr[msk_tr], views_va["win_20s"][msk_va], lbl_va[msk_va], balanced=False),
    }
    C.json_dump(out_dir / "causal_probe_results.json", probe_doc)

    # Gate de Runtime Signal Gap antes do smoke train
    active_cnt = int((np.bincount(lbl_tr[msk_tr], minlength=7) > 0).sum())
    if active_cnt < 3:
        smoke_doc = None
        cm_doc = {"status": "SKIPPED_RUNTIME_SIGNAL_GAP"}
    else:
        smoke_doc, cm_doc = run_smoke_training(
            data_tr, tr_idx[msk_tr], lbl_tr[msk_tr], data_va, va_idx[msk_va], lbl_va[msk_va]
        )
    if smoke_doc is not None:
        C.json_dump(out_dir / "smoke_training_metrics.json", smoke_doc)
    C.json_dump(out_dir / "confusion_matrix.json", cm_doc)

    verdict = determine_verdict(obs_doc, probe_doc, smoke_doc)
    dist_doc = C.json_load(out_dir / "causal_state_distribution.json")

    rare_gaps = [
        {"class": "OBJECTIVE", "support_train": 0, "support_val": 0, "status": "N/A", "diagnosis": "OBJECTIVE_LABEL_CAUSAL_BUT_NOT_OBSERVABLE", "recommended_data_action": "Capturar flag runtime active_planting_or_defusing (ex: m_bStartedArming/m_bBeingDefused) + eventos C4 e adicionar demos direcionadas de exec/plant/defuse."},
        {"class": "RETAKE", "support_train": 0, "support_val": 0, "status": "N/A", "diagnosis": "c16_is_bomb_planted_zero_in_cache", "recommended_data_action": "Popular canal 16 (is_bomb_planted) no extrator offline das demos (em 680.100 frames amostrados c16==0) e adicionar cenarios CT pos-plant."},
        {"class": "SAVE", "support_train": 0, "support_val": 0, "status": "N/A", "diagnosis": "MISSING_CAUSAL_SIGNAL", "recommended_data_action": "Adicionar estado economico/dano/vivo-ratio pos-plant ou manter N/A na mascara supervisionada."},
    ]

    bm = smoke_doc["best_epoch"]["val_metrics"] if smoke_doc else None
    findings = {
        "marco": B13.MARCO_2B113,
        "verdict": verdict,
        "future_frames_used": 0,
        "threshold_selection_split": "TRAIN_INTERNAL",
        "validation_used_for_rule_selection": False,
        "test_access_count": 0,
        "final_onnx_exported": False,
        "V2_modified": False,
        "distribution_summary": {
            "train_counts_all": dist_doc["train"]["counts_all"],
            "val_counts_all": dist_doc["validation"]["counts_all"],
            "effective_classes_train": dist_doc["train"]["effective_classes"],
        },
        "observability_summary": {
            "old_val_knn5": obs_doc["old_target_win_20s"]["val_knn5"],
            "new_val_knn5": obs_doc["new_causal_win_20s"]["val_knn5"],
            "old_inter_over_intra": obs_doc["old_target_win_20s"]["inter_over_intra_ratio"],
            "new_inter_over_intra": obs_doc["new_causal_win_20s"]["inter_over_intra_ratio"],
        },
        "probe_summary": {
            "old_win_20s_macro_f1": probe_doc["old_win_20s_balanced"]["macro_f1"],
            "new_anchor_18_macro_f1": probe_doc["new_anchor_18_balanced"]["macro_f1"],
            "new_win_05s_macro_f1": probe_doc["new_win_05s_balanced"]["macro_f1"],
            "new_win_10s_macro_f1": probe_doc["new_win_10s_balanced"]["macro_f1"],
            "new_win_20s_macro_f1": probe_doc["new_win_20s_balanced"]["macro_f1"],
        },
        "smoke_summary": (
            {
                "best_epoch": smoke_doc["best_epoch"]["epoch"],
                "macro_f1": bm["macro_f1"],
                "balanced_accuracy": bm["balanced_accuracy"],
                "predicted_classes": bm["predicted_classes_count"],
                "transit_share": bm["transit_share"],
                "per_class_recall": {k: v["recall"] for k, v in bm["per_class"].items()},
            }
            if bm
            else None
        ),
        "rare_class_gaps": rare_gaps,
        "elapsed_seconds": round(time.time() - t0, 2),
    }
    C.json_dump(out_dir / "findings.json", findings)

    # Evidencias com SHA-256
    artifact_names = [
        "input_snapshot.json",
        "protected_hashes.json",
        "causal_signal_authority_matrix.json",
        "available_runtime_signals.json",
        "unavailable_signal_audit.json",
        "causal_state_contract_v2.json",
        "causal_rule_simulation.json",
        "causal_state_pilot_manifest.json",
        "causal_state_distribution.json",
        "causal_state_transition_matrix.json",
        "causal_state_duration_statistics.json",
        "state_label_comparison_old_vs_new.json",
        "causal_state_observability.json",
        "causal_probe_results.json",
        "smoke_training_metrics.json",
        "confusion_matrix.json",
        "findings.json",
    ]
    ev_items = []
    for name in artifact_names:
        p = out_dir / name
        if p.exists():
            ev_items.append({"path": C.rel(p), "sha256": C.sha256_file(p), "bytes": p.stat().st_size, "nature": "REAL"})
    pq_p = B13.PILOT_DS_DIR / "pilot_causal_state_v2.parquet"
    ev_items.append({"path": C.rel(pq_p), "sha256": C.sha256_file(pq_p), "bytes": pq_p.stat().st_size, "nature": "REAL"})

    C.json_dump(
        out_dir / "deliverable_evidence.json",
        {"marco": B13.MARCO_2B113, "verdict": verdict, "review_label": C.REVIEW_LABEL, "artifacts": ev_items},
    )

    # Atualiza macrophase_state.json e pipeline_decisions.jsonl (append controlado)
    ledger = C.Ledger(C.RUN_DIR / "pipeline_decisions.jsonl")
    ledger.append(
        phase=B13.MARCO_2B113,
        step="CAUSAL_POSITIONING_STATE_PILOT_SEAL",
        decision=verdict,
        outputs={"verdict": verdict, "future_frames_used": 0, "smoke_macro_f1": bm["macro_f1"] if bm else None},
        next_action="AWAIT_HUMAN_DECISION",
    )
    st = C.State(C.RUN_DIR / "macrophase_state.json")
    st.set(
        phase=B13.MARCO_2B113,
        status=verdict,
        current_step="CAUSAL_POSITIONING_STATE_PILOT_SEAL",
        next_step_authorized=False,
        stop_reason="AWAIT_HUMAN_DECISION_2B1013",
        test_access_count=0,
    )
    st.save()

    print(
        f"[pilot_eval] verdict={verdict} old_knn5={obs_doc['old_target_win_20s']['val_knn5']:.4f} "
        f"new_knn5={obs_doc['new_causal_win_20s']['val_knn5']:.4f} "
        f"probe_new={probe_doc['new_win_20s_balanced']['macro_f1']:.4f} "
        f"smoke_f1={bm['macro_f1'] if bm else 'SKIPPED'} pred_cls={bm['predicted_classes_count'] if bm else 0} "
        f"transit={bm['transit_share'] if bm else 'N/A'}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
