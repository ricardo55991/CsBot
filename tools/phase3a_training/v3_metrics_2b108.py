"""
MARCO 2B.10.8 - Metricas em NumPy puro (sem sklearn/matplotlib no ambiente).

Regras de governanca aplicadas:
- classe com support 0 => "N/A", nunca 0.0 nem 0%.
- macro-medidas sempre com denominador de classes ativas explicito.
"""

from __future__ import annotations

from typing import Any, Dict, List, Optional, Sequence

import numpy as np

NA = "N/A"


def confusion_matrix(y_true: np.ndarray, y_pred: np.ndarray, n_classes: int) -> np.ndarray:
    cm = np.zeros((n_classes, n_classes), dtype=np.int64)
    for t, p in zip(y_true.astype(np.int64), y_pred.astype(np.int64)):
        if 0 <= t < n_classes and 0 <= p < n_classes:
            cm[t, p] += 1
    return cm


def per_class_prf(cm: np.ndarray) -> Dict[str, np.ndarray]:
    """P/R/F1 por classe.

    Classe ativa (support > 0) que nunca e predita tem precision = 0 e F1 = 0,
    NUNCA NaN: descartar essa classe da macro-media inflaria o resultado.
    Classe com support 0 permanece NaN (reportada como N/A).
    """
    tp = np.diag(cm).astype(np.float64)
    support = cm.sum(axis=1).astype(np.float64)
    predicted = cm.sum(axis=0).astype(np.float64)

    precision = np.full_like(tp, np.nan)
    recall = np.full_like(tp, np.nan)
    f1 = np.full_like(tp, np.nan)

    has_pred = predicted > 0
    precision[has_pred] = tp[has_pred] / predicted[has_pred]
    # classe ativa nunca predita -> precision 0 (penaliza, nao desaparece)
    precision[(~has_pred) & (support > 0)] = 0.0

    has_sup = support > 0
    recall[has_sup] = tp[has_sup] / support[has_sup]

    both = has_sup & (precision + recall > 0)
    f1[both] = 2 * precision[both] * recall[both] / (precision[both] + recall[both])
    f1[has_sup & ~both] = 0.0
    return {"tp": tp, "support": support, "predicted": predicted, "precision": precision, "recall": recall, "f1": f1}


def macro_f1(cm: np.ndarray) -> Dict[str, Any]:
    prf = per_class_prf(cm)
    support = prf["support"]
    active = support > 0
    if not active.any():
        return {"value": None, "label": NA, "active_classes": 0, "total_classes": int(cm.shape[0])}
    vals = prf["f1"][active]
    vals = vals[~np.isnan(vals)]
    return {
        "value": float(np.mean(vals)),
        "active_classes": int(active.sum()),
        "total_classes": int(cm.shape[0]),
        "n_classes_with_defined_f1": int(vals.size),
        "expression": f"sobre {int(active.sum())} de {int(cm.shape[0])} classes com support > 0",
        "label": None,
    }


def micro_f1(cm: np.ndarray) -> Optional[float]:
    tp = float(np.diag(cm).sum())
    total = float(cm.sum())
    if total == 0:
        return None
    return tp / total


def balanced_accuracy(cm: np.ndarray) -> Optional[float]:
    prf = per_class_prf(cm)
    active = prf["support"] > 0
    if not active.any():
        return None
    rec = prf["recall"][active]
    rec = rec[~np.isnan(rec)]
    return float(np.mean(rec))


def topk_accuracy(logits: np.ndarray, y: np.ndarray, ks: Sequence[int] = (1, 3, 5)) -> Dict[str, Any]:
    if logits.shape[0] == 0:
        return {f"top{k}": None for k in ks}
    order = np.argsort(-logits, axis=1)
    out: Dict[str, Any] = {}
    for k in ks:
        hit = (order[:, :k] == y[:, None]).any(axis=1)
        out[f"top{k}"] = float(hit.mean())
        out[f"top{k}_expression"] = f"{int(hit.sum())}/{int(hit.size)}"
    return out


def mrr(logits: np.ndarray, y: np.ndarray) -> Dict[str, Any]:
    if logits.shape[0] == 0:
        return {"value": None, "label": NA}
    order = np.argsort(-logits, axis=1)
    pos = np.argmax(order == y[:, None], axis=1)
    rr = 1.0 / (pos + 1.0)
    return {"value": float(rr.mean()), "expression": f"media de 1/rank sobre {int(rr.size)} amostras"}


def softmax(x: np.ndarray) -> np.ndarray:
    m = np.max(x, axis=1, keepdims=True)
    z = x - m
    e = np.exp(z)
    return e / (np.sum(e, axis=1, keepdims=True) + 1e-12)


def ece_and_curves(probs: np.ndarray, y: np.ndarray, n_bins: int = 15) -> Dict[str, Any]:
    if probs.shape[0] == 0:
        return {"ece": None, "label": NA, "bins": []}
    conf = np.max(probs, axis=1)
    pred = np.argmax(probs, axis=1)
    correct = (pred == y).astype(np.float64)
    edges = np.linspace(0.0, 1.0, n_bins + 1)
    bins: List[Dict[str, Any]] = []
    ece = 0.0
    for i in range(n_bins):
        lo, hi = edges[i], edges[i + 1]
        sel = (conf >= lo) & (conf < hi) if i < n_bins - 1 else (conf >= lo) & (conf <= hi)
        n = int(sel.sum())
        if n == 0:
            bins.append({"bin": i, "lo": float(lo), "hi": float(hi), "count": 0, "accuracy": None, "confidence": None})
            continue
        acc = float(correct[sel].mean())
        cnf = float(conf[sel].mean())
        ece += (n / probs.shape[0]) * abs(acc - cnf)
        bins.append(
            {
                "bin": i,
                "lo": float(lo),
                "hi": float(hi),
                "count": n,
                "accuracy": acc,
                "confidence": cnf,
                "gap": acc - cnf,
            }
        )
    return {"ece": float(ece), "bins": bins, "n_samples": int(probs.shape[0])}


def brier_multiclass(probs: np.ndarray, y: np.ndarray) -> Optional[float]:
    if probs.shape[0] == 0:
        return None
    onehot = np.zeros_like(probs)
    onehot[np.arange(probs.shape[0]), y] = 1.0
    return float(np.mean(np.sum((probs - onehot) ** 2, axis=1)))


def effective_classes(counts: np.ndarray) -> Dict[str, Any]:
    total = counts.sum()
    if total <= 0:
        return {"distinct_predicted": 0, "entropy_effective": None}
    p = counts[counts > 0] / total
    h = -float(np.sum(p * np.log(p)))
    return {
        "distinct_predicted": int((counts > 0).sum()),
        "entropy_effective": float(np.exp(h)),
        "entropy": h,
    }


def classification_block(
    y_true: np.ndarray,
    y_pred: np.ndarray,
    logits: Optional[np.ndarray],
    n_classes: int,
    class_names: Sequence[str],
    with_calibration: bool = False,
) -> Dict[str, Any]:
    cm = confusion_matrix(y_true, y_pred, n_classes)
    prf = per_class_prf(cm)
    block: Dict[str, Any] = {
        "n_samples": int(y_true.size),
        "macro_f1": macro_f1(cm),
        "micro_f1": micro_f1(cm),
        "balanced_accuracy": balanced_accuracy(cm),
        "predicted_counts": {class_names[i]: int(cm[:, i].sum()) for i in range(n_classes)},
        "support": {class_names[i]: int(cm[i, :].sum()) for i in range(n_classes)},
        "per_class": {},
        "effective_predicted_classes": effective_classes(cm.sum(axis=0)),
        "confusion_matrix": cm.tolist(),
    }
    for i, name in enumerate(class_names):
        sup = int(prf["support"][i])
        entry: Dict[str, Any] = {
            "support": sup,
            "predicted": int(prf["predicted"][i]),
            "precision": None if sup == 0 or np.isnan(prf["precision"][i]) else float(prf["precision"][i]),
            "recall": None if sup == 0 else float(prf["recall"][i]),
            "f1": None if sup == 0 else float(prf["f1"][i]),
        }
        if sup == 0:
            entry["status"] = NA
            entry["precision"] = None
            entry["recall"] = None
            entry["f1"] = None
        block["per_class"][name] = entry

    if logits is not None and y_true.size:
        block.update(topk_accuracy(logits, y_true))
        block["mrr"] = mrr(logits, y_true)
        if with_calibration:
            probs = softmax(logits.astype(np.float64))
            block["calibration"] = ece_and_curves(probs, y_true)
            block["brier"] = brier_multiclass(probs, y_true)
    return block


def recall_over_set(y_true: np.ndarray, y_pred: np.ndarray, indices: Sequence[int]) -> Dict[str, Any]:
    """Recall restrito a classes de um conjunto (required / canary)."""
    idx = np.array([i for i in indices], dtype=np.int64)
    if idx.size == 0:
        return {"value": None, "label": NA}
    sel = np.isin(y_true, idx)
    if not sel.any():
        return {"value": None, "label": NA, "support": 0}
    hit = (y_pred[sel] == y_true[sel]).sum()
    return {
        "value": float(hit) / float(sel.sum()),
        "support": int(sel.sum()),
        "expression": f"{int(hit)}/{int(sel.sum())}",
    }
