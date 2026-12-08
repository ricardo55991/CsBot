"""
MARCO 2B.10.8 - Nucleo de avaliacao: coleta de predicoes e metricas completas.

Distingue explicitamente:
  raw_*       -> diagnostico de qualidade das heads independentes
  decoded_*   -> gate estrutural do decoder conjunto / mascara efetiva
"""

from __future__ import annotations

from typing import Any, Dict, List, Optional, Sequence

import numpy as np
import torch

import v3_common_2b108 as C
import v3_metrics_2b108 as M
from v3_data_2b108 import CandidateMaskBuilder, SplitData, joint_decode


@torch.no_grad()
def collect(
    model: torch.nn.Module,
    data: SplitData,
    mb: CandidateMaskBuilder,
    batch_size: int = 256,
    max_rows: Optional[int] = None,
) -> Dict[str, np.ndarray]:
    model.eval()
    n = data.n if max_rows is None else min(data.n, max_rows)
    chunks: Dict[str, List[np.ndarray]] = {}

    def push(k: str, v: np.ndarray) -> None:
        chunks.setdefault(k, []).append(v)

    for s in range(0, n, batch_size):
        idx = np.arange(s, min(n, s + batch_size))
        inp = data.inputs(idx)
        team = data.L["team"][idx].astype(np.int64)
        cand = mb.build(team)
        out = model(
            inp["self_history"],
            inp["teammates"],
            inp["temporal_mask"],
            inp["teammate_mask"],
            torch.from_numpy(cand),
            inp["team_idx"],
            inp["role_idx"],
            inp["stage_idx"],
        )
        push("state_logits", out["logits_state"].numpy())
        push("sector_logits", out["logits_next_sector"].numpy())
        push("spot_logits", out["raw_logits_spot"].numpy())
        push("tr_occurs_logits", out["logits_transition_occurs"].numpy())
        push("transition_logits", out["logits_transition"].numpy())
        push("trigger_logits", out["logits_trigger"].numpy())
        push("cand", cand)
        push("team", team)

    for k in ["state", "transition_occurs", "next_sector", "next_sector_mask", "spot", "spot_mask", "transition", "exit_trigger", "role_idx", "stage_idx"]:
        chunks.setdefault(k, []).append(data.L[k][:n])

    return {k: np.concatenate(v, axis=0) for k, v in chunks.items()}


def _rank_stats(x: np.ndarray) -> Dict[str, Any]:
    x = x[np.isfinite(x)]
    if x.size == 0:
        return {"mean": None, "median": None, "p90": None, "label": M.NA}
    return {
        "mean": float(np.mean(x)),
        "median": float(np.median(x)),
        "p90": float(np.percentile(x, 90)),
        "n": int(x.size),
    }


def _share_block(labels: np.ndarray, names: Sequence[str], top_n: int = 8) -> Dict[str, Any]:
    counts = np.bincount(labels[labels >= 0], minlength=len(names)).astype(np.int64)
    total = int(counts.sum())
    if total == 0:
        return {"total": 0, "top_share": None}
    order = np.argsort(-counts)[:top_n]
    return {
        "total": total,
        "top_share": float(counts[order[0]] / total),
        "top": [{"class": names[int(i)], "count": int(counts[i]), "share": float(counts[i] / total)} for i in order],
        "effective_classes": M.effective_classes(counts),
    }


def evaluate_predictions(
    preds: Dict[str, np.ndarray],
    cat: Dict[str, Any],
    required_idx: Sequence[int],
    canary_idx: Sequence[int],
    with_calibration: bool = True,
) -> Dict[str, Any]:
    macro_idx = np.array([C.NEXT_SECTOR_MAP[m] for m in cat["macros"]], dtype=np.int64)
    sides = np.array(cat["sides"], dtype=object)

    y_state = preds["state"].astype(np.int64)
    p_state = np.argmax(preds["state_logits"], axis=1)
    state_block = M.classification_block(
        y_state, p_state, preds["state_logits"], 7, C.STATE_NAMES, with_calibration=with_calibration
    )

    ns_sel = preds["next_sector_mask"] > 0.5
    y_ns = preds["next_sector"][ns_sel].astype(np.int64)
    p_ns = np.argmax(preds["sector_logits"], axis=1)[ns_sel]
    sector_block = M.classification_block(
        y_ns, p_ns, preds["sector_logits"][ns_sel], 5, C.NEXT_SECTOR_NAMES, with_calibration=False
    )

    y_tr = preds["transition"].astype(np.int64)
    tr_block = M.classification_block(
        y_tr, np.argmax(preds["transition_logits"], axis=1), preds["transition_logits"], 7, C.TRANSITION_NAMES
    )

    y_tg = preds["exit_trigger"].astype(np.int64)
    tg_block = M.classification_block(
        y_tg, np.argmax(preds["trigger_logits"], axis=1), preds["trigger_logits"], 8, C.EXIT_TRIGGER_NAMES
    )

    y_to = preds["transition_occurs"].astype(np.int64)
    to_block = M.classification_block(
        y_to,
        np.argmax(preds["tr_occurs_logits"], axis=1),
        preds["tr_occurs_logits"],
        2,
        C.SECTOR_TRANSITION_NAMES,
    )

    # ------------------------------------------------ spot
    cand = preds["cand"].astype(bool)
    spot_logits = preds["spot_logits"]
    dec = joint_decode(spot_logits, preds["sector_logits"], cand, macro_idx)
    has_cand = dec["has_candidate"]
    sel = dec["selected_spot"]

    spot_rows = preds["spot_mask"] > 0.5
    y_spot = preds["spot"][spot_rows].astype(np.int64)
    score_rows = dec["score"][spot_rows]
    sel_rows = sel[spot_rows]
    raw_rows = dec["raw_argmax_spot"][spot_rows]
    cand_rows = cand[spot_rows]

    # ranking decodificado (score): posicao do alvo
    def _ranked_metrics(score: np.ndarray, y: np.ndarray) -> Dict[str, Any]:
        if score.shape[0] == 0:
            return {"top1": None, "top3": None, "top5": None, "mrr": None, "label": M.NA}
        order = np.argsort(-score, axis=1)
        pos = np.argmax(order == y[:, None], axis=1)
        out = {"mrr": float(np.mean(1.0 / (pos + 1.0)))}
        for k in (1, 3, 5):
            hit = (order[:, :k] == y[:, None]).any(axis=1)
            out[f"top{k}"] = float(hit.mean())
            out[f"top{k}_expression"] = f"{int(hit.sum())}/{int(hit.size)}"
        out["mean_rank"] = float(np.mean(pos) + 1.0)
        return out

    decoded_rank = _ranked_metrics(score_rows, y_spot)
    raw_rank = _ranked_metrics(spot_logits[spot_rows], y_spot)

    decoded_block = M.classification_block(
        y_spot, np.where(sel_rows >= 0, sel_rows, 0), score_rows, 53, cat["ids"], with_calibration=with_calibration
    )
    raw_block = M.classification_block(
        y_spot, raw_rows, spot_logits[spot_rows], 53, cat["ids"], with_calibration=False
    )

    # ------------------------------------------------ raw x decoded
    B = preds["state"].shape[0]
    sec_argmax = np.argmax(preds["sector_logits"], axis=1)
    raw_spot_sec = macro_idx[dec["raw_argmax_spot"]]
    raw_mismatch = raw_spot_sec != sec_argmax
    side_ok_ct = np.array([s in ("CT", "ANY") for s in sides], dtype=bool)
    side_ok_tr = np.array([s in ("TR", "ANY") for s in sides], dtype=bool)
    team_ok = np.where(preds["team"] == 0, side_ok_ct[dec["raw_argmax_spot"]], side_ok_tr[dec["raw_argmax_spot"]])

    raw_mismatch_spot_rows = raw_spot_sec[spot_rows] != sec_argmax[spot_rows]
    decoded_mismatch = np.where(
        sel >= 0, macro_idx[np.clip(sel, 0, 52)] != dec["decoded_sector"], True
    )
    masked_side_invalid = np.where(sel >= 0, ~cand[np.arange(B), np.clip(sel, 0, 52)], False)

    structural = {
        "raw_independent_sector_spot_mismatch": {
            "all_rows": C.frac(int(raw_mismatch.sum()), int(B)),
            "spot_supervised_rows": C.frac(int(raw_mismatch_spot_rows.sum()), int(spot_rows.sum())),
            "role": "DIAGNOSTIC",
        },
        "raw_side_invalid_rate": {
            "all_rows": C.frac(int((~team_ok).sum()), int(B)),
            "spot_supervised_rows": C.frac(int((~team_ok[spot_rows]).sum()), int(spot_rows.sum())),
            "role": "DIAGNOSTIC",
        },
        "decoded_joint_sector_spot_mismatch": {
            "value": C.frac(int(decoded_mismatch.sum()), int(B)),
            "role": "HARD_GATE",
            "note": "invariante estrutural: setor emitido = macro-setor do spot selecionado",
        },
        "masked_decoded_side_invalid_rate": {
            "value": C.frac(int(masked_side_invalid.sum()), int(B)),
            "role": "HARD_GATE",
        },
        "neural_no_valid_candidate": {
            "count": int((~has_cand).sum()),
            "denominator": int(B),
            "fraction": C.frac(int((~has_cand).sum()), int(B)),
            "fallback": "Utility AI, authority NONE",
        },
    }

    decoder_diag = {
        "first_coherent_rank": _rank_stats(dec["first_coherent_rank"].astype(np.float64)),
        "first_coherent_rank_zero_share": C.frac(
            int((dec["first_coherent_rank"] == 0).sum()), int(B)
        ),
        "sector_probability_sacrifice": _rank_stats(dec["sector_prob_sacrifice"]),
        "spot_probability_sacrifice": _rank_stats(dec["spot_prob_sacrifice"]),
        "joint_margin": _rank_stats(dec["joint_margin"]),
    }

    # ------------------------------------------------ recall por conjunto
    required_recall = M.recall_over_set(
        y_spot, np.where(sel_rows >= 0, sel_rows, 0), [int(i) for i in required_idx]
    )
    canary_recall = M.recall_over_set(
        y_spot, np.where(sel_rows >= 0, sel_rows, 0), [int(i) for i in canary_idx]
    )

    # ------------------------------------------------ diversidade contextual
    pred_names = cat["ids"]
    macro_names = ["A", "B", "MID", "CT", "T"]
    ctx: Dict[str, Any] = {"overall": _share_block(sel_rows, pred_names)}
    for key, label in (("team", "team"), ("role_idx", "role"), ("stage_idx", "stage")):
        vals = preds[key][spot_rows]
        block = {}
        for v in np.unique(vals):
            m = vals == v
            name = {0: "CT", 1: "TR"}.get(int(v), str(int(v)))
            if label == "role":
                name = C.ROLE_NAMES[int(v)]
            if label == "stage":
                name = C.STAGE_NAMES[int(v)]
            block[name] = _share_block(sel_rows[m], pred_names, top_n=3)
        ctx[f"by_{label}"] = block
    # macro-setor previsto
    ctx["by_macro_predicted"] = {}
    for i, name in enumerate(macro_names):
        m = np.where(sel_rows >= 0, macro_index_safe(sel_rows, macro_idx), -1) == i
        if m.any():
            ctx["by_macro_predicted"][name] = {
                "count": int(m.sum()),
                "share": float(m.sum() / max(1, int((sel_rows >= 0).sum()))),
            }

    # ------------------------------------------------ composite
    terms = {
        "spot_macro_f1": decoded_block["macro_f1"]["value"],
        "spot_mrr": decoded_rank.get("mrr"),
        "spot_top1": decoded_rank.get("top1"),
        "required_class_recall": required_recall.get("value"),
        "sector_macro_f1": sector_block["macro_f1"]["value"],
        "state_macro_f1": state_block["macro_f1"]["value"],
        "one_minus_ece": None
        if not with_calibration or decoded_block.get("calibration", {}).get("ece") is None
        else 1.0 - decoded_block["calibration"]["ece"],
    }
    composite, missing = compute_composite(terms)

    return {
        "n_rows": int(B),
        "n_spot_supervised": int(spot_rows.sum()),
        "n_next_sector_supervised": int(ns_sel.sum()),
        "heads": {
            "state": state_block,
            "next_sector": sector_block,
            "spot_decoded": decoded_block,
            "spot_raw": raw_block,
            "transition": tr_block,
            "transition_occurs": to_block,
            "exit_trigger": tg_block,
        },
        "spot_rank_decoded": decoded_rank,
        "spot_rank_raw": raw_rank,
        "structural": structural,
        "decoder_diagnostics": decoder_diag,
        "required_class_recall": required_recall,
        "authoritative_mask_recall": canary_recall,
        "contextual_diversity": ctx,
        "composite": {
            "value": composite,
            "terms": terms,
            "missing_terms": missing,
            "weights": C.COMPOSITE_WEIGHTS,
            "rule": "spot_target_v3_composite congelado em 2B.10.8",
        },
        "nature_by_head": {
            "state": "REAL",
            "next_sector": "REAL",
            "spot": "REAL",
            "transition": "INFERRED_DETERMINISTIC_RULE",
            "exit_trigger": "INFERRED_DETERMINISTIC_RULE",
            "transition_occurs": "REAL",
        },
        "composite_uses_inferred_heads": False,
    }


def macro_index_safe(sel: np.ndarray, macro_idx: np.ndarray) -> np.ndarray:
    return macro_idx[np.clip(sel, 0, len(macro_idx) - 1)]


def compute_composite(terms: Dict[str, Optional[float]]) -> tuple:
    total = 0.0
    missing = []
    for k, w in C.COMPOSITE_WEIGHTS.items():
        v = terms.get(k)
        if v is None:
            missing.append(k)
            continue
        total += w * float(v)
    return total, missing


def load_eval_context() -> Dict[str, Any]:
    cat = C.load_catalog()
    masks = C.load_masks()
    sup = np.array(masks["supervised_training"]["mask"])
    canary = np.array(masks["authoritative_canary"]["mask"])
    runtime = np.array(masks["runtime_candidate"]["mask"])
    allow = C.json_load(C.PREFLIGHT_DIR / "authoritative_canary_mask.json")
    in_allow = np.array([bool(r["in_allowlist"]) for r in allow["per_class"]])
    sup_train = C.load_class_support("train")
    support = np.array(sup_train)
    required = in_allow & sup & (support > 0)
    return {
        "cat": cat,
        "masks": masks,
        "runtime": runtime,
        "canary": canary,
        "required_idx": np.where(required)[0].tolist(),
        "canary_idx": np.where(canary)[0].tolist(),
        "sup_idx": np.where(sup)[0].tolist(),
        "required_count": int(required.sum()),
    }
