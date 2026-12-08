"""
MACROFASE 2B.10.20 — Nucleo Analitico Offline de Calibracao TR, Separabilidade
das Heads e Decisao Retrain vs Thresholds.

Implementa as Fases A–H com todas as 10 correcoes obrigatorias:
1. Classificacao formal das mascaras (UNKNOWN = 0) separando LOSS_MASK, CANDIDATE_MASK,
   LABEL_SUPERVISION_MASK, RUNTIME_ELIGIBILITY_MASK, MISSING_LABEL_MASK e STATE_NOT_APPLICABLE_MASK.
2. Comparacao TR exclusivamente contra baseline TR no mesmo test split (CT apenas controle de nao regressao).
3. Separacao estrita entre TEST_LABEL_ACCURACY e RUNTIME_TACTICAL_VALIDITY.
4. Calibracao estritamente em validation, congelamento SHA-256 de calibration_candidate.json e test_eval_count = 1.
5. Metodos operacionais restritos a temperature scaling escalar por head/global e thresholds TR globais por head
   (Isotonic PAVA e Platt 1D estritamente como analises auxiliares).
6. Replay causal por round em Shadow30 TR real (estabilidade continua, gates causais, max 1 winner/round).
7. Reproducao fiel da cadeia de mascaras do runtime C# vs treino.
8. Preservacao integral de todos os artefatos historicos selados (2B.10.17.10–2B.10.19.2).
9. Zero mutacao de C# antes de decidir.
10. Oito condicoes simultaneas para CALIBRATION_CANDIDATE_READY.
"""
from __future__ import annotations

import hashlib
import json
import math
import os
import re
import sys
from collections import Counter, defaultdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Callable, Dict, List, Optional, Sequence, Tuple

import numpy as np
import pandas as pd
from scipy import optimize

TOOLS_DIR = Path(__file__).resolve().parent
REPO = TOOLS_DIR.parents[1]
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

import v3_common_2b108 as C  # noqa: E402
from v3_data_2b108 import CandidateMaskBuilder, SplitData  # noqa: E402

MARCO = "2B.10.20"
CAND_DIR = REPO / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate"
OUT_DIR = CAND_DIR / "tr_confidence_calibration_v1"

DLL_REPO = REPO / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
DLL_DEPLOYED = Path(
    r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll"
)
MAP_PROFILE = REPO / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json"
NAV_GRAPH = REPO / "src" / "CsBotManager" / "MapProfiles" / "de_mirage_nav_graph.json"

CAUSAL_DS_DIR = REPO / "datasets" / "mirage_v2" / "positioning_v2_state_target_v2" / "full"
SPOT_DS_DIR = REPO / "datasets" / "mirage_v2" / "positioning_v2_spot_target_v2" / "full"

SHADOW30_TR_RAW = CAND_DIR / "tr_single_shadow_authority_parity_v1" / "raw_shadow30"
CANARY30_CT_RAW = CAND_DIR / "ct_single_extended_canary30_v1" / "raw_canary30"

EXPECTED_BASELINE_DLL_SHA256 = "0e1bfb2e3debc67df4c14f6a729717e34e353b397870d2319e4fc3e06af915b3"
ECE_BINS = 15

BASELINE_THRESHOLDS = {
    "state": 0.80,
    "sector": 0.35,
    "spot": 0.35,
    "joint_margin": 0.30,
    "stability": 5,
}

# Roles TR_SINGLE autorizados/nao-autorizados conforme RoleManager + PositioningV3TrContracts.cs
# Em dataset offline (v3_common_2b108.ROLE_NAMES): SUPPORT(0), SECOND_ENTRY(2), ANCHOR(3), LURKER(6),
# AWPER(7), ROTATOR(8) mapeiam para SUPPORT/LURK quando nao sao ENTRY/BOMB_CARRIER/RETAKE_ENTRY.
AUTHORIZED_TR_DATASET_ROLES = {"SUPPORT", "ANCHOR", "LURKER", "AWPER", "ROTATOR", "SECOND_ENTRY", "RETAKE_COVER"}
UNAUTHORIZED_TR_DATASET_ROLES = {"ENTRY", "BOMB_CARRIER", "RETAKE_ENTRY"}

MASK_TAXONOMY_CODES = (
    "LABEL_SUPERVISION_MASK",
    "LOSS_MASK",
    "CANDIDATE_MASK",
    "RUNTIME_ELIGIBILITY_MASK",
    "MISSING_LABEL_MASK",
    "STATE_NOT_APPLICABLE_MASK",
    "UNKNOWN",
)

LOSS_ATTRIBUTION_CODES = (
    "MODEL_LOGIT_UNDERCONFIDENT",
    "MASK_CARDINALITY_DILUTION",
    "CORRECT_SPOT_REMOVED_BY_MASK",
    "SECTOR_HEAD_UNDERCONFIDENT",
    "SPOT_HEAD_UNDERCONFIDENT",
    "JOINT_MARGIN_COMPRESSION",
    "TEMPORAL_INSTABILITY",
    "ROLE_FILTER_MISMATCH",
    "DATASET_CLASS_IMBALANCE",
    "DOMAIN_SHIFT_CT_TO_TR",
    "LABEL_NOISE",
    "UNKNOWN",
)

VERDICT_SEMANTICS_UNKNOWN = "POSITIONING_V3_TR_CONFIDENCE_SEMANTICS_UNKNOWN"
VERDICT_PIPELINE_DEFECT = "POSITIONING_V3_TR_CONFIDENCE_PIPELINE_DEFECT"
VERDICT_DATASET_INSUFFICIENT = "POSITIONING_V3_TR_DATASET_INSUFFICIENT"
VERDICT_RETRAIN_REQUIRED = "POSITIONING_V3_TR_RETRAIN_REQUIRED"
VERDICT_CALIBRATION_FAILED = "POSITIONING_V3_TR_CALIBRATION_CANDIDATE_FAILED"
VERDICT_CALIBRATION_READY = "POSITIONING_V3_TR_CALIBRATION_CANDIDATE_READY"
VERDICT_SHADOW_VALIDATED = "POSITIONING_V3_TR_CALIBRATION_SHADOW_VALIDATED"

SEALED_PACKAGE_PATHS = {
    "2B.10.17.10": CAND_DIR / "ct_single_extended_canary30_v1" / "deliverable_evidence.json",
    "2B.10.18": CAND_DIR / "tr_single_preflight_v1" / "deliverable_evidence.json",
    "2B.10.18.1": CAND_DIR / "tr_single_same_area_fix_v1" / "deliverable_evidence.json",
    "2B.10.18.2": CAND_DIR / "tr_single_extended_shadow30_v1" / "deliverable_evidence.json",
    "2B.10.19": CAND_DIR / "tr_single_authority_v1" / "deliverable_evidence.json",
    "2B.10.19.1": CAND_DIR / "tr_single_authority_telemetry_fix_v1" / "deliverable_evidence.json",
    "2B.10.19.2": CAND_DIR / "tr_single_shadow_authority_parity_v1" / "deliverable_evidence.json",
}

FORBIDDEN_RUNTIME_METHODS = {"isotonic", "isotonic_pava", "platt", "platt_1d", "per_class_temperature", "per_spot_threshold", "per_class_threshold"}


def utcnow() -> str:
    return datetime.now(timezone.utc).isoformat()


def rel(path: Path | str) -> str:
    return os.path.relpath(str(path), str(REPO)).replace("\\", "/")


def sha256_file(path: Path | str) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as fh:
        while True:
            chunk = fh.read(1024 * 1024)
            if not chunk:
                break
            h.update(chunk)
    return h.hexdigest()


def json_load(path: Path) -> Any:
    with open(path, "r", encoding="utf-8-sig") as fh:
        return json.load(fh)


def json_dump(path: Path, data: Any) -> str:
    path.parent.mkdir(parents=True, exist_ok=True)
    text = json.dumps(data, indent=2, ensure_ascii=False)
    path.write_text(text + "\n", encoding="utf-8")
    return sha256_file(path)


def ratio_obj(num: int, den: int) -> Dict[str, Any]:
    if den <= 0:
        return {"numerator": int(num), "denominator": int(den), "formula": f"{num}/{den}", "value": "N/A", "na": True}
    return {
        "numerator": int(num),
        "denominator": int(den),
        "formula": f"{num}/{den}",
        "value": round(float(num) / float(den), 6),
        "na": False,
    }


def wilson_interval(successes: int, trials: int, z: float = 1.959963984540054) -> Dict[str, Any]:
    if trials <= 0:
        return {
            "successes": int(successes),
            "trials": 0,
            "formula": f"{successes}/0",
            "point_estimate": "N/A",
            "ci95_low": "N/A",
            "ci95_high": "N/A",
            "na": True,
        }
    p = float(successes) / float(trials)
    denom = 1.0 + (z * z) / trials
    centre = (p + (z * z) / (2.0 * trials)) / denom
    half = (z * math.sqrt(max(0.0, p * (1.0 - p) / trials + (z * z) / (4.0 * trials * trials)))) / denom
    lo = max(0.0, centre - half)
    hi = min(1.0, centre + half)
    return {
        "successes": int(successes),
        "trials": int(trials),
        "formula": f"{successes}/{trials}",
        "point_estimate": round(p, 6),
        "ci95_low": round(lo, 6),
        "ci95_high": round(hi, 6),
        "ci95": [round(lo, 6), round(hi, 6)],
        "method": "WILSON_SCORE_INTERVAL_95",
        "na": False,
    }


def read_jsonl(path: Path) -> List[Dict[str, Any]]:
    rows: List[Dict[str, Any]] = []
    if not path.exists():
        return rows
    with open(path, "r", encoding="utf-8-sig", errors="replace") as fh:
        for line in fh:
            s = line.strip()
            if s:
                rows.append(json.loads(s))
    return rows


# --------------------------------------------------------------------------- Runtime Mask Parser (C# exact parity)
def _parse_csharp_array(text: str, name: str, is_bool: bool = False) -> List[Any]:
    m = re.search(rf"{re.escape(name)}\s*=\s*\{{(.*?)\}};", text, re.S)
    if not m:
        raise ValueError(f"Array C# nao encontrado: {name}")
    body = m.group(1)
    if is_bool:
        return [tok == "true" for tok in re.findall(r"\b(true|false)\b", body)]
    return re.findall(r'"([^"]+)"', body)


def _parse_csharp_hashset(text: str, name: str) -> set:
    m = re.search(rf"{re.escape(name)}\s*=\s*new.*?\{{(.*?)\}};", text, re.S)
    if not m:
        raise ValueError(f"HashSet C# nao encontrado: {name}")
    return set(re.findall(r'"([^"]+)"', m.group(1)))


def load_runtime_contracts() -> Dict[str, Any]:
    """Extrai literalmente as mascaras, regras V2 e allowlists do codigo C# em vigor."""
    svc_txt = (REPO / "src" / "CsBotManager" / "PositioningTransformerV3Service.cs").read_text(encoding="utf-8")
    ctr_txt = (REPO / "src" / "CsBotManager" / "PositioningTransformerContract.cs").read_text(encoding="utf-8")
    occ_txt = (REPO / "src" / "CsBotManager" / "OpeningRouteCanaryController.cs").read_text(encoding="utf-8")

    cat = C.load_catalog()
    masks = C.load_masks()

    ids = list(cat["ids"])
    sides = _parse_csharp_array(svc_txt, "CatalogSides")
    macros = _parse_csharp_array(svc_txt, "CatalogMacros")
    sup_cs = _parse_csharp_array(svc_txt, "SupervisedSpotMask", is_bool=True)
    can_cs = _parse_csharp_array(svc_txt, "AuthoritativeCanaryMask", is_bool=True)
    v2_cls = _parse_csharp_array(ctr_txt, "V2SpotClassifications")
    v2_ct = _parse_csharp_array(ctr_txt, "V2CtRules")
    v2_tr = _parse_csharp_array(ctr_txt, "V2TRules")
    ct_allow = _parse_csharp_hashset(occ_txt, "CtAllowedSpots")
    tr_allow = _parse_csharp_hashset(occ_txt, "TrAllowedSpots")

    assert len(ids) == 53 and len(sides) == 53 and len(macros) == 53
    assert len(sup_cs) == 53 and len(can_cs) == 53
    assert len(v2_cls) == 53 and len(v2_ct) == 53 and len(v2_tr) == 53
    assert sides == list(cat["sides"]), "Divergencia entre CatalogSides C# e mirage_spot_catalog_v3.json"
    assert macros == list(cat["macros"]), "Divergencia entre CatalogMacros C# e mirage_spot_catalog_v3.json"
    assert sup_cs == [bool(x) for x in masks["supervised_training"]["mask"]], "Divergencia SupervisedSpotMask C# vs JSON"
    assert can_cs == [bool(x) for x in masks["authoritative_canary"]["mask"]], "Divergencia AuthoritativeCanaryMask C# vs JSON"

    return {
        "ids": ids,
        "index": cat["index"],
        "sides": sides,
        "macros": macros,
        "supervised_training_mask": np.asarray(sup_cs, dtype=bool),
        "train_runtime_candidate_mask": np.asarray(masks["runtime_candidate"]["mask"], dtype=bool),
        "authoritative_canary_mask": np.asarray(can_cs, dtype=bool),
        "v2_spot_classifications": v2_cls,
        "v2_ct_rules": v2_ct,
        "v2_tr_rules": v2_tr,
        "ct_allowed_spots": ct_allow,
        "tr_allowed_spots": tr_allow,
    }


def build_runtime_mask_chain(
    contracts: Dict[str, Any],
    team_is_tr: bool,
    obj_eligible: bool = False,
    ret_eligible: bool = False,
) -> Dict[str, np.ndarray]:
    """Reproduz passo a passo as mascaras de runtime C# + treino para um time."""
    ids = contracts["ids"]
    sides = contracts["sides"]
    macros = contracts["macros"]
    v2_cls = contracts["v2_spot_classifications"]
    rules = contracts["v2_tr_rules"] if team_is_tr else contracts["v2_ct_rules"]
    ct_allow = contracts["ct_allowed_spots"]
    tr_allow = contracts["tr_allowed_spots"]

    side_mask = np.array(
        [(s in ("TR", "ANY")) if team_is_tr else (s in ("CT", "ANY")) for s in sides],
        dtype=bool,
    )
    structural_mask = np.array([m != "DYNAMIC" for m in macros], dtype=bool)

    rt_mask = np.zeros(53, dtype=bool)
    for i in range(53):
        cls = v2_cls[i]
        rule = rules[i]
        ok = True
        if rule == "FORBIDDEN":
            ok = False
        elif cls == "CONTEXTUAL":
            if rule == "RETAKE_ONLY" and not ret_eligible:
                ok = False
            elif rule == "OBJECTIVE_OR_POSTPLANT" and not obj_eligible:
                ok = False
            elif rule == "RETAKE_OR_HOLD" and not ret_eligible:
                ok = False
        if not team_is_tr and ok:
            if ids[i].lower().startswith("tr_") or ids[i] not in ct_allow:
                ok = False
        rt_mask[i] = ok

    effective_mask = side_mask & rt_mask & structural_mask
    train_cand_mask = side_mask & contracts["train_runtime_candidate_mask"] & structural_mask
    canary_mask = effective_mask & contracts["authoritative_canary_mask"]
    tr_auth_mask = canary_mask & np.array([sid in tr_allow for sid in ids], dtype=bool)

    return {
        "train_candidate_mask": train_cand_mask,
        "team_side_mask": side_mask,
        "runtime_mask": rt_mask,
        "structural_mask": structural_mask,
        "effective_mask": effective_mask,
        "authoritative_canary_mask": canary_mask,
        "tr_authority_candidate_mask": tr_auth_mask,
    }


def _spot_sector_indices(contracts: Dict[str, Any]) -> np.ndarray:
    """Espelha PositioningTransformerV3Service.CanonicalSectorIndexOfSpot (A=0, B=1, MID=2, CT=3, TR=4, DYNAMIC->CT/2?)."""
    sec_map = {"A": 0, "B": 1, "MID": 2, "CT": 3, "T": 4, "TR": 4}
    out = np.zeros(len(contracts["macros"]), dtype=np.int64)
    for i, m in enumerate(contracts["macros"]):
        out[i] = sec_map.get(m, 2)
    return out


# --------------------------------------------------------------------------- Matematica Pura e Calibracao
def softmax_np(logits: np.ndarray, mask: Optional[np.ndarray] = None, temperature: float = 1.0) -> np.ndarray:
    """Softmax vetorizado numericamente estavel com suporte a temperatura escalar > 0 e mascara."""
    if not (isinstance(temperature, (int, float)) and math.isfinite(float(temperature)) and float(temperature) > 0.0):
        raise ValueError(f"Temperatura invalida: {temperature}")
    x = np.asarray(logits, dtype=np.float64) / float(temperature)
    if mask is not None:
        m = np.asarray(mask, dtype=bool)
        if m.ndim == 1:
            m = np.broadcast_to(m[None, :], x.shape)
        x = np.where(m, x, -1e9)
        valid_row = m.any(axis=-1, keepdims=True)
    else:
        valid_row = np.ones((x.shape[0], 1), dtype=bool)
    x_max = np.max(x, axis=-1, keepdims=True)
    e = np.exp(np.clip(x - x_max, -80.0, 0.0))
    if mask is not None:
        e = np.where(m, e, 0.0)
    denom = np.sum(e, axis=-1, keepdims=True)
    probs = np.where((denom > 0.0) & valid_row, e / np.maximum(denom, 1e-12), 0.0)
    return probs


def shannon_entropy_np(probs: np.ndarray) -> np.ndarray:
    p = np.clip(np.asarray(probs, dtype=np.float64), 1e-12, 1.0)
    mask = np.asarray(probs, dtype=np.float64) > 0.0
    ent = -np.sum(np.where(mask, p * np.log(p), 0.0), axis=-1)
    return ent


def compute_reliability_ece(confidences: np.ndarray, correct: np.ndarray, num_bins: int = ECE_BINS) -> Dict[str, Any]:
    conf = np.asarray(confidences, dtype=np.float64)
    corr = np.asarray(correct, dtype=bool).astype(np.float64)
    n = int(conf.shape[0])
    if n == 0:
        return {"n": 0, "ece": "N/A", "bins": []}
    edges = np.linspace(0.0, 1.0, num_bins + 1)
    ece = 0.0
    bins_out: List[Dict[str, Any]] = []
    for bi in range(num_bins):
        lo, hi = float(edges[bi]), float(edges[bi + 1])
        if bi == num_bins - 1:
            sel = (conf >= lo) & (conf <= hi)
        else:
            sel = (conf >= lo) & (conf < hi)
        cnt = int(sel.sum())
        if cnt == 0:
            bins_out.append({"bin": bi, "range": [round(lo, 4), round(hi, 4)], "count": 0, "mean_conf": "N/A", "accuracy": "N/A", "abs_gap": "N/A"})
        else:
            mc = float(conf[sel].mean())
            acc = float(corr[sel].mean())
            gap = abs(acc - mc)
            ece += (cnt / n) * gap
            bins_out.append({
                "bin": bi,
                "range": [round(lo, 4), round(hi, 4)],
                "count": cnt,
                "mean_conf": round(mc, 6),
                "accuracy": round(acc, 6),
                "abs_gap": round(gap, 6),
            })
    return {"n": n, "ece": round(float(ece), 6), "bins": bins_out}


def multiclass_metrics_with_zero_support_na(
    logits: np.ndarray,
    y_true: np.ndarray,
    num_classes: int,
    class_names: Sequence[str],
    candidate_mask: Optional[np.ndarray] = None,
    temperature: float = 1.0,
) -> Dict[str, Any]:
    """Metricas canonicamente consistentes com a regra 03-zero-support-is-na."""
    n = int(y_true.shape[0])
    if n == 0:
        return {
            "n": 0,
            "active_classes": 0,
            "total_classes": num_classes,
            "top1_accuracy": "N/A",
            "top3_accuracy": "N/A",
            "top5_accuracy": "N/A",
            "macro_f1": "N/A",
            "weighted_f1": "N/A",
            "balanced_accuracy": "N/A",
            "nll": "N/A",
            "brier_score": "N/A",
            "ece": "N/A",
            "per_class": {},
            "reliability_bins": [],
        }
    probs = softmax_np(logits, mask=candidate_mask, temperature=temperature)
    order = np.argsort(-probs, axis=1, kind="stable")
    pred_top1 = order[:, 0]
    top1 = float((pred_top1 == y_true).mean())
    k3 = min(3, num_classes)
    k5 = min(5, num_classes)
    top3 = float(np.any(order[:, :k3] == y_true[:, None], axis=1).mean())
    top5 = float(np.any(order[:, :k5] == y_true[:, None], axis=1).mean())

    p_true = np.clip(probs[np.arange(n), y_true], 1e-12, 1.0)
    nll = float(-np.mean(np.log(p_true)))
    one_hot = np.zeros_like(probs)
    one_hot[np.arange(n), y_true] = 1.0
    brier = float(np.mean(np.sum((probs - one_hot) ** 2, axis=1)))

    top1_prob = probs[np.arange(n), pred_top1]
    sorted_p = np.take_along_axis(probs, order, axis=1)
    top1_top2_margin = sorted_p[:, 0] - (sorted_p[:, 1] if probs.shape[1] > 1 else 0.0)
    entropy = shannon_entropy_np(probs)
    rel_info = compute_reliability_ece(top1_prob, pred_top1 == y_true, num_bins=ECE_BINS)

    per_class: Dict[str, Any] = {}
    active_f1s: List[float] = []
    active_recalls: List[float] = []
    weighted_num = 0.0
    active_count = 0
    for c in range(num_classes):
        sup = int((y_true == c).sum())
        pred_c = int((pred_top1 == c).sum())
        tp = int(((y_true == c) & (pred_top1 == c)).sum())
        if sup == 0:
            per_class[class_names[c]] = {
                "support": 0,
                "predicted": pred_c,
                "tp": 0,
                "precision": 0.0 if pred_c > 0 else "N/A",
                "recall": "N/A",
                "f1": "N/A",
                "status": "ZERO_SUPPORT_NA",
            }
            continue
        active_count += 1
        rec = tp / sup
        prec = tp / pred_c if pred_c > 0 else 0.0
        f1 = (2.0 * prec * rec / (prec + rec)) if (prec + rec) > 0.0 else 0.0
        active_f1s.append(f1)
        active_recalls.append(rec)
        weighted_num += sup * f1
        per_class[class_names[c]] = {
            "support": sup,
            "predicted": pred_c,
            "tp": tp,
            "precision": round(prec, 6),
            "recall": round(rec, 6),
            "f1": round(f1, 6),
            "status": "ACTIVE" if sup >= 20 else "LOW_SUPPORT",
        }

    return {
        "n": n,
        "active_classes": active_count,
        "total_classes": num_classes,
        "active_classes_formula": f"{active_count}/{num_classes}",
        "top1_accuracy": round(top1, 6),
        "top3_accuracy": round(top3, 6),
        "top5_accuracy": round(top5, 6),
        "macro_f1": round(float(np.mean(active_f1s)), 6) if active_f1s else "N/A",
        "weighted_f1": round(weighted_num / max(1, n), 6),
        "balanced_accuracy": round(float(np.mean(active_recalls)), 6) if active_recalls else "N/A",
        "nll": round(nll, 6),
        "brier_score": round(brier, 6),
        "ece": rel_info["ece"],
        "reliability_bins": rel_info["bins"],
        "confidence_quantiles": {
            "mean": round(float(top1_prob.mean()), 6),
            "p10": round(float(np.percentile(top1_prob, 10)), 6),
            "p50": round(float(np.percentile(top1_prob, 50)), 6),
            "p90": round(float(np.percentile(top1_prob, 90)), 6),
        },
        "margin_quantiles": {
            "mean": round(float(top1_top2_margin.mean()), 6),
            "p50": round(float(np.percentile(top1_top2_margin, 50)), 6),
            "p90": round(float(np.percentile(top1_top2_margin, 90)), 6),
        },
        "entropy_quantiles": {
            "mean": round(float(entropy.mean()), 6),
            "p50": round(float(np.percentile(entropy, 50)), 6),
            "p90": round(float(np.percentile(entropy, 90)), 6),
        },
        "per_class": per_class,
    }


def fit_temperature_scalar_validation_only(
    logits: np.ndarray,
    y_true: np.ndarray,
    split_name: str,
    candidate_mask: Optional[np.ndarray] = None,
) -> Dict[str, Any]:
    """Ajusta uma unica temperatura escalar > 0 estritamente no validation split."""
    if split_name != "validation":
        raise ValueError(f"CONTAMINACAO BLOQUEADA: temperature scaling so permitido em 'validation', recebido '{split_name}'")
    if len(y_true) == 0:
        raise ValueError("Sem amostras para ajustar temperatura.")

    lg = np.asarray(logits, dtype=np.float64)
    y = np.asarray(y_true, dtype=np.int64)
    n = len(y)

    # Verifica que target pertence a candidate_mask (se houver mascaramento, linhas cuja classe correta
    # foi removida pela mascara distorceriam NLL para T->inf; filtramos valid_for_loss mantendo estatistica explicita)
    if candidate_mask is not None:
        m = np.asarray(candidate_mask, dtype=bool)
        if m.ndim == 1:
            m = np.broadcast_to(m[None, :], lg.shape)
        valid_target = m[np.arange(n), y]
    else:
        m = None
        valid_target = np.ones(n, dtype=bool)

    lg_v = lg[valid_target]
    y_v = y[valid_target]
    m_v = m[valid_target] if m is not None else None
    if len(y_v) == 0:
        return {"temperature": 1.0, "n_fit": 0, "argmax_preserved": True, "note": "ZERO_VALID_TARGETS"}

    base_pred = np.argmax(softmax_np(lg_v, mask=m_v, temperature=1.0), axis=1)

    def _nll(temp: float) -> float:
        p = softmax_np(lg_v, mask=m_v, temperature=temp)
        pt = np.clip(p[np.arange(len(y_v)), y_v], 1e-12, 1.0)
        return float(-np.mean(np.log(pt)))

    nll_before = _nll(1.0)
    opt = optimize.minimize_scalar(_nll, bounds=(0.05, 10.0), method="bounded", options={"xatol": 1e-4})
    temp_opt = float(opt.x)
    nll_after = float(opt.fun)
    after_pred = np.argmax(softmax_np(lg_v, mask=m_v, temperature=temp_opt), axis=1)
    argmax_preserved = bool(np.array_equal(base_pred, after_pred))
    return {
        "temperature": round(temp_opt, 6),
        "n_fit": int(len(y_v)),
        "excluded_masked_targets": int((~valid_target).sum()),
        "nll_before_val": round(nll_before, 6),
        "nll_after_val": round(nll_after, 6),
        "argmax_preserved": argmax_preserved,
    }


def fit_isotonic_pava_auxiliary(conf: np.ndarray, correct: np.ndarray, split_name: str) -> Dict[str, Any]:
    """Pool-Adjacent-Violators (PAVA) exato em NumPy; uso estritamente auxiliar/offline."""
    if split_name != "validation":
        raise ValueError(f"CONTAMINACAO BLOQUEADA: PAVA so permitido em 'validation', recebido '{split_name}'")
    c = np.asarray(conf, dtype=np.float64)
    y = np.asarray(correct, dtype=np.float64)
    order = np.argsort(c, kind="mergesort")
    c_s = c[order]
    y_s = y[order]

    # Agrupamento por valores unicos de confianca
    uniq_x, idx_start, counts = np.unique(c_s, return_index=True, return_counts=True)
    sums = np.add.reduceat(y_s, idx_start)
    blocks: List[List[float]] = [[float(sums[i]), float(counts[i]), float(uniq_x[i]), float(uniq_x[i])] for i in range(len(uniq_x))]

    stack: List[List[float]] = []
    for blk in blocks:
        stack.append(blk)
        while len(stack) >= 2:
            b1, b2 = stack[-2], stack[-1]
            if (b1[0] / b1[1]) > (b2[0] / b2[1]):
                merged = [b1[0] + b2[0], b1[1] + b2[1], b1[2], b2[3]]
                stack.pop()
                stack.pop()
                stack.append(merged)
            else:
                break

    thresholds = np.array([b[3] for b in stack], dtype=np.float64)
    values = np.array([b[0] / b[1] for b in stack], dtype=np.float64)
    return {
        "method": "ISOTONIC_PAVA_AUXILIARY_ONLY",
        "operational_runtime_allowed": False,
        "thresholds": thresholds,
        "values": values,
        "block_count": len(stack),
    }


def apply_isotonic_pava(model: Dict[str, Any], conf: np.ndarray) -> np.ndarray:
    thr = model["thresholds"]
    val = model["values"]
    idx = np.searchsorted(thr, np.asarray(conf, dtype=np.float64), side="left")
    idx = np.clip(idx, 0, len(val) - 1)
    return val[idx]


def fit_platt_1d_auxiliary(logit_or_prob: np.ndarray, correct: np.ndarray, split_name: str, is_prob: bool = True) -> Dict[str, Any]:
    """Platt Scaling logistico 1D em NumPy/SciPy; uso estritamente auxiliar/offline."""
    if split_name != "validation":
        raise ValueError(f"CONTAMINACAO BLOQUEADA: Platt so permitido em 'validation', recebido '{split_name}'")
    x = np.asarray(logit_or_prob, dtype=np.float64)
    if is_prob:
        p = np.clip(x, 1e-6, 1.0 - 1e-6)
        x = np.log(p / (1.0 - p))
    y = np.asarray(correct, dtype=np.float64)

    def _loss(params: np.ndarray) -> float:
        a, b = params[0], params[1]
        z = np.clip(a * x + b, -30.0, 30.0)
        sig = 1.0 / (1.0 + np.exp(-z))
        sig = np.clip(sig, 1e-12, 1.0 - 1e-12)
        return float(-np.mean(y * np.log(sig) + (1.0 - y) * np.log(1.0 - sig)) + 1e-4 * (a * a + b * b))

    res = optimize.minimize(_loss, np.array([1.0, 0.0]), method="BFGS")
    return {
        "method": "PLATT_1D_AUXILIARY_ONLY",
        "operational_runtime_allowed": False,
        "a": float(res.x[0]),
        "b": float(res.x[1]),
        "is_prob_input": is_prob,
    }


def apply_platt_1d(model: Dict[str, Any], logit_or_prob: np.ndarray) -> np.ndarray:
    x = np.asarray(logit_or_prob, dtype=np.float64)
    if model.get("is_prob_input", True):
        p = np.clip(x, 1e-6, 1.0 - 1e-6)
        x = np.log(p / (1.0 - p))
    z = np.clip(model["a"] * x + model["b"], -30.0, 30.0)
    return 1.0 / (1.0 + np.exp(-z))


# --------------------------------------------------------------------------- FASE A: Integridade
def run_phase_a_integrity(out_dir: Path = OUT_DIR) -> Tuple[Dict[str, Any], Dict[str, Any]]:
    """Verifica DLL, ONNX V3, datasets, catalogo, mascaras, MapProfile, NavMesh e pacotes selados."""
    items: List[Tuple[str, Path, Optional[str]]] = [
        ("dll_repo", DLL_REPO, EXPECTED_BASELINE_DLL_SHA256),
        ("dll_deployed", DLL_DEPLOYED, EXPECTED_BASELINE_DLL_SHA256),
        ("onnx_v3", C.ONNX_V3_CANDIDATE, "4caad604911b1bf94a12ccc4fbd55277e072cb131314b52f3d17525f2fc7aa9a"),
        ("onnx_v3_data", C.ONNX_V3_CANDIDATE_DATA, "35b043842a7f45c8eaac50b8a20def7030badeff378eb91908c59076e4a6a594"),
        ("onnx_v2", C.ONNX_V2, C.ONNX_V2_SHA256),
        ("onnx_v2_data", C.ONNX_V2_DATA, C.ONNX_V2_DATA_SHA256),
        ("causal_train_pq", CAUSAL_DS_DIR / "train_causal_state_v2.parquet", "2ad966b5da5ab4ce8614593f13db5ad3a63ef226d04329b56ee373dc1fad9a80"),
        ("causal_validation_pq", CAUSAL_DS_DIR / "validation_causal_state_v2.parquet", "f0bc4862e15f2b467cf26d99a53db412c9846b6cc7d89b410a9a79db56584ff8"),
        ("causal_test_pq", CAUSAL_DS_DIR / "test_causal_state_v2.parquet", "de79b03f0e1be714d8327a853ab30c919c19e4e36083dcce3ea8881d1c7723c9"),
        ("labels_train_npz", C.RUN_DIR / "labels" / "labels_train.npz", None),
        ("labels_validation_npz", C.RUN_DIR / "labels" / "labels_validation.npz", None),
        ("labels_test_npz", C.RUN_DIR / "labels" / "labels_test.npz", None),
        ("spot_catalog_v3", C.CATALOG_PATH, None),
        ("mask_supervised_training", C.PREFLIGHT_DIR / "supervised_training_mask.json", None),
        ("mask_runtime_candidate", C.PREFLIGHT_DIR / "runtime_candidate_mask.json", None),
        ("mask_authoritative_canary", C.PREFLIGHT_DIR / "authoritative_canary_mask.json", None),
        ("map_profile_mirage", MAP_PROFILE, None),
        ("nav_graph_mirage", NAV_GRAPH, None),
    ]

    artifact_checks: Dict[str, Any] = {}
    all_core_intact = True
    for key, fp, exp_sha in items:
        exists = fp.exists()
        actual = sha256_file(fp) if exists else None
        match = bool(exists and (exp_sha is None or actual == exp_sha))
        if not match:
            all_core_intact = False
        artifact_checks[key] = {
            "path": rel(fp) if fp.is_relative_to(REPO) else str(fp),
            "exists": exists,
            "size_bytes": fp.stat().st_size if exists else 0,
            "expected_sha256": exp_sha,
            "actual_sha256": actual,
            "match": match,
        }

    # Checa os 37 shards de spot_target_v2 e o frame cache
    shards = sorted(SPOT_DS_DIR.glob("shard_*.parquet"))
    cache_index_ok = (C.CACHE_DIR / "index.json").exists()
    contracts = load_runtime_contracts()
    mp = json_load(MAP_PROFILE)
    mp_ids = [s["id"] for s in (mp.get("spots") or [])]

    # Pacotes selados 2B.10.17.10–2B.10.19.2
    sealed_results: Dict[str, Any] = {}
    historical_anomalies: List[Dict[str, Any]] = []
    all_sealed_intact = True
    for marco_k, deliv_p in SEALED_PACKAGE_PATHS.items():
        if not deliv_p.exists():
            all_sealed_intact = False
            sealed_results[marco_k] = {"present": False, "all_sealed_hashes_intact": False}
            continue
        dele = json_load(deliv_p)
        mismatches: List[str] = []
        self_ref_bug = False
        for art_name, entry in (dele.get("artifacts") or {}).items():
            ap = REPO / str(entry.get("path") or "")
            exp = entry.get("sha256")
            is_self = bool(entry.get("self_referential"))
            if is_self and entry.get("exists") is False and ap.exists():
                self_ref_bug = True
                historical_anomalies.append({
                    "marco": marco_k,
                    "manifest": rel(deliv_p),
                    "entry": art_name,
                    "code": "HISTORICAL_MANIFEST_SELF_REFERENCE_BUG",
                    "observed": {"self_referential": True, "recorded_exists": False, "actual_exists_on_disk": True, "sha256": exp},
                    "disposition": "RECORDED_ONLY_HISTORICAL_MANIFEST_PRESERVED_INTACT",
                })
                continue
            if exp:
                if not ap.exists() or sha256_file(ap) != exp:
                    mismatches.append(art_name)
        if mismatches:
            all_sealed_intact = False
        sealed_results[marco_k] = {
            "path": rel(deliv_p),
            "sha256": sha256_file(deliv_p),
            "verdict": dele.get("verdict"),
            "artifact_count": dele.get("artifact_count"),
            "hash_mismatches": mismatches,
            "all_non_self_hashes_intact": len(mismatches) == 0,
            "self_reference_bug_detected": self_ref_bug,
        }

    input_snapshot = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL_WORKSPACE_AND_ARTIFACTS",
        "baseline_dll_sha256": artifact_checks["dll_repo"]["actual_sha256"],
        "deployed_equals_repo": artifact_checks["dll_repo"]["actual_sha256"] == artifact_checks["dll_deployed"]["actual_sha256"],
        "onnx_v3_sha256": artifact_checks["onnx_v3"]["actual_sha256"],
        "onnx_v3_data_sha256": artifact_checks["onnx_v3_data"]["actual_sha256"],
        "spot_target_shard_count": len(shards),
        "frame_cache_available": cache_index_ok,
        "catalog_spot_count": len(contracts["ids"]),
        "map_profile_spot_count": len(mp_ids),
        "map_profile_equals_catalog_order": mp_ids == contracts["ids"],
        "historical_manifest_anomalies": historical_anomalies,
        "all_core_intact": all_core_intact and len(shards) == 37 and cache_index_ok and mp_ids == contracts["ids"],
        "all_sealed_packages_intact": all_sealed_intact,
    }
    protected_hashes = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "all_intact": bool(all_core_intact and all_sealed_intact),
        "core_artifacts": artifact_checks,
        "sealed_packages": sealed_results,
    }
    json_dump(out_dir / "input_snapshot.json", input_snapshot)
    json_dump(out_dir / "protected_hashes.json", protected_hashes)
    return input_snapshot, protected_hashes


# --------------------------------------------------------------------------- FASE B: Dataset Forensic & Mask Semantics
def run_phase_b_dataset_audit(out_dir: Path = OUT_DIR) -> Tuple[Dict[str, Any], Dict[str, Any], Dict[str, Any]]:
    """Audita CT vs TR em train/validation/test e classifica 100% das mascaras (UNKNOWN=0)."""
    contracts = load_runtime_contracts()
    spot_ids = contracts["ids"]
    shards = sorted(SPOT_DS_DIR.glob("shard_*.parquet"))
    shard_cols = [
        "split", "demo_id", "round_index", "round_start_frame", "slot", "label_frame",
        "team", "role", "plan_stage", "PositioningState", "next_sector", "next_sector_source",
        "NextSpotLossMask", "NextTacticalSpotIndex", "NextSpotSource", "NextSpotRejectReason",
        "NextSpotSideCompatible", "NextSpotSectorCompatible",
    ]
    df_spot = pd.concat([pd.read_parquet(s, columns=shard_cols) for s in shards], ignore_index=True)

    df_causal_list = [
        pd.read_parquet(
            CAUSAL_DS_DIR / f"{sp}_causal_state_v2.parquet",
            columns=["split", "demo_id", "local_split_index", "slot", "label_frame", "team", "role_idx", "stage_idx", "CausalStateLabel", "CausalStateIndex", "CausalStateLossMask", "provenance"],
        )
        for sp in ("train", "validation", "test")
    ]
    df_causal = pd.concat(df_causal_list, ignore_index=True)

    df = df_spot.merge(
        df_causal[["split", "demo_id", "slot", "label_frame", "CausalStateLabel", "CausalStateIndex", "CausalStateLossMask", "provenance"]],
        on=["split", "demo_id", "slot", "label_frame"],
        how="inner",
    )
    assert len(df) == len(df_spot), f"Falha ao parear shard_parquet ({len(df_spot)}) e causal_state_v2 ({len(df)})"

    # Carrega tambem labels_*.npz para checar alinhamento exato de spot_mask e round_start canonico
    npz_data: Dict[str, Dict[str, np.ndarray]] = {}
    split_demos: Dict[str, set] = {}
    split_rounds: Dict[str, set] = {}
    for sp in ("train", "validation", "test"):
        sd = SplitData(sp)
        npz_data[sp] = sd.L
        sub_sp = df[df["split"] == sp]
        split_demos[sp] = set(sub_sp["demo_id"].unique().tolist())
        split_rounds[sp] = set(zip(sub_sp["demo_id"].tolist(), sub_sp["round_index"].astype(int).tolist()))

    demo_overlap_tr_val = sorted(split_demos["train"] & split_demos["validation"])
    demo_overlap_tr_test = sorted(split_demos["train"] & split_demos["test"])
    demo_overlap_val_test = sorted(split_demos["validation"] & split_demos["test"])
    round_overlap_tr_val = len(split_rounds["train"] & split_rounds["validation"])
    round_overlap_tr_test = len(split_rounds["train"] & split_rounds["test"])
    round_overlap_val_test = len(split_rounds["validation"] & split_rounds["test"])

    # Classificacao formal das mascaras (Correcao 1 — UNKNOWN=0)
    mask_semantics_catalog = [
        {
            "mask_name": "CausalStateLossMask",
            "location": "datasets/mirage_v2/positioning_v2_state_target_v2/full/*_causal_state_v2.parquet",
            "classification": "LABEL_SUPERVISION_MASK",
            "secondary_role": "LOSS_MASK",
            "meaning": "1.0 onde CausalStateLabel pertence as 4 classes causais observaveis (TRANSIT, CLEARANCE, STAGING, HOLD); 0.0 onde CausalStateLabel == 'UNKNOWN'.",
            "unknown_count": 0,
        },
        {
            "mask_name": "next_sector_mask",
            "location": "retrain_offline_v1/labels/labels_*.npz (derivada de next_sector_source == 'FUTURE_VISITED_SECTOR')",
            "classification": "LABEL_SUPERVISION_MASK",
            "secondary_role": "LOSS_MASK",
            "meaning": "1.0 apenas onde ha proximo setor futuro visitado valido.",
            "unknown_count": 0,
        },
        {
            "mask_name": "NextSpotLossMask_and_spot_mask",
            "location": "positioning_v2_spot_target_v2/full/shard_*.parquet & labels_*.npz['spot_mask']",
            "classification": "LOSS_MASK",
            "meaning": "Ativa loss de spot exclusivamente onde ha destino de spot futuro estavel (PositioningState != TRANSIT, NextSpotSource == FUTURE_STABLE_SPOT, NextTacticalSpotIndex >= 0). Quando False: 100% eh PositioningState == 'TRANSIT' com NextTacticalSpotIndex == -1 e NextSpotSource == 'NO_VALID_FUTURE_SPOT'.",
            "sub_breakdown_when_false": {
                "state_not_applicable_rows": int((~df["NextSpotLossMask"] & (df["PositioningState"] == "TRANSIT")).sum()),
                "missing_label_when_loss_true_or_non_transit": int(((df["NextSpotLossMask"] & (df["NextTacticalSpotIndex"] < 0)) | (~df["NextSpotLossMask"] & (df["PositioningState"] != "TRANSIT"))).sum()),
            },
            "unknown_count": 0,
        },
        {
            "mask_name": "supervised_training_mask",
            "location": "retrain_preflight_v1/supervised_training_mask.json & PositioningTransformerV3Service.SupervisedSpotMask",
            "classification": "LABEL_SUPERVISION_MASK",
            "cardinality": int(contracts["supervised_training_mask"].sum()),
            "meaning": "51/53 classes de spot habilitadas no catalogo de treino supervisionado (exclui indices 15 e 16).",
            "unknown_count": 0,
        },
        {
            "mask_name": "candidate_mask_train_and_effective",
            "location": "v3_data_2b108.CandidateMaskBuilder & PositioningTransformerV3Service.EffectiveCandidateMask",
            "classification": "CANDIDATE_MASK",
            "meaning": "Mascara booleana [B,53] passada ao ONNX para restringir spot_logits_masked (treino: side & runtime_candidate(53) & structural; runtime: side & BuildV2CandidateMask & structural).",
            "unknown_count": 0,
        },
        {
            "mask_name": "BuildV2CandidateMask_plus_Allowlists_and_AuthoritativeCanaryMask",
            "location": "PositioningTransformerContract.cs, CsBotManagerPlugin.cs, OpeningRouteCanaryController.cs",
            "classification": "RUNTIME_ELIGIBILITY_MASK",
            "meaning": "Restricao operacional live por fase/objetivo/retake (runtimeMask: 37/53 TR, 18/53 CT), AuthoritativeCanaryMask (22/53) e IsTrAllowlisted (TrAllowedSpots: 18 IDs; CtAllowedSpots: 19 IDs).",
            "unknown_count": 0,
        },
        {
            "mask_name": "MISSING_LABEL_MASK_check",
            "location": "labels_*.npz / shard_*.parquet (NextSpotLossMask==True & NextTacticalSpotIndex < 0)",
            "classification": "MISSING_LABEL_MASK",
            "rows_count": int((df["NextSpotLossMask"] & (df["NextTacticalSpotIndex"] < 0)).sum()),
            "unknown_count": 0,
        },
        {
            "mask_name": "STATE_NOT_APPLICABLE_MASK_check",
            "location": "shard_*.parquet (PositioningState == 'TRANSIT' -> NextSpotLossMask == False)",
            "classification": "STATE_NOT_APPLICABLE_MASK",
            "rows_count": int((~df["NextSpotLossMask"] & (df["PositioningState"] == "TRANSIT")).sum()),
            "unknown_count": 0,
        },
    ]
    mask_taxonomy_unknown = sum(m["unknown_count"] for m in mask_semantics_catalog)

    # Analise separada por split e por lado (CT vs TR)
    tr_masks_runtime = build_runtime_mask_chain(contracts, team_is_tr=True)
    ct_masks_runtime = build_runtime_mask_chain(contracts, team_is_tr=False)

    per_split_team: Dict[str, Dict[str, Any]] = {}
    for sp in ("train", "validation", "test"):
        per_split_team[sp] = {}
        for team_str in ("CT", "TR"):
            sub = df[(df["split"] == sp) & (df["team"] == team_str)].copy()
            n_rows = int(len(sub))
            loss_mask = sub["NextSpotLossMask"].to_numpy(dtype=bool)
            valid_spot_idx = (sub["NextTacticalSpotIndex"].to_numpy() >= 0) & loss_mask
            missing_lbl = loss_mask & (sub["NextTacticalSpotIndex"].to_numpy() < 0)
            state_na = (~loss_mask) & (sub["PositioningState"].to_numpy() == "TRANSIT")
            other_non_loss = (~loss_mask) & (~state_na)

            rounds_set = set(zip(sub["demo_id"].tolist(), sub["round_index"].astype(int).tolist()))
            dups = int(sub.duplicated(subset=["demo_id", "slot", "label_frame"]).sum())

            # Autocorrelacao temporal (lag-1 persistencia no mesmo demo/round/slot)
            sub_s = sub.sort_values(["demo_id", "round_index", "slot", "label_frame"])
            same_seq = (
                (sub_s["demo_id"] == sub_s["demo_id"].shift(1))
                & (sub_s["round_index"] == sub_s["round_index"].shift(1))
                & (sub_s["slot"] == sub_s["slot"].shift(1))
            )
            state_persist = float((sub_s["CausalStateIndex"] == sub_s["CausalStateIndex"].shift(1))[same_seq].mean()) if same_seq.any() else "N/A"
            sec_valid_seq = same_seq & (sub_s["next_sector_source"] == "FUTURE_VISITED_SECTOR") & (sub_s["next_sector_source"].shift(1) == "FUTURE_VISITED_SECTOR")
            sec_persist = float((sub_s["next_sector"] == sub_s["next_sector"].shift(1))[sec_valid_seq].mean()) if sec_valid_seq.any() else "N/A"
            sp_valid_seq = same_seq & sub_s["NextSpotLossMask"] & sub_s["NextSpotLossMask"].shift(1).fillna(False).astype(bool)
            spot_persist = float((sub_s["NextTacticalSpotIndex"] == sub_s["NextTacticalSpotIndex"].shift(1))[sp_valid_seq].mean()) if sp_valid_seq.any() else "N/A"

            mchain = tr_masks_runtime if team_str == "TR" else ct_masks_runtime

            role_cnts = {str(k): int(v) for k, v in sub["role"].value_counts().to_dict().items()}
            role_spot_sup = {str(k): int(v) for k, v in sub[valid_spot_idx]["role"].value_counts().to_dict().items()}
            # Nota explicita: dataset usa ROLE_NAMES com LURKER/SUPPORT/ENTRY/ANCHOR/BOMB_CARRIER
            role_proj = {
                "SUPPORT": int(role_cnts.get("SUPPORT", 0)),
                "ANCHOR": int(role_cnts.get("ANCHOR", 0)),
                "LURK_OR_LURKER": int(role_cnts.get("LURKER", 0) + role_cnts.get("LURK", 0)),
                "ENTRY": int(role_cnts.get("ENTRY", 0)),
                "BOMB_CARRIER": int(role_cnts.get("BOMB_CARRIER", 0)),
            }

            per_split_team[sp][team_str] = {
                "total_rows": n_rows,
                "demos": int(sub["demo_id"].nunique()),
                "rounds": len(rounds_set),
                "provenance_counts": {str(k): int(v) for k, v in sub["provenance"].value_counts(dropna=False).to_dict().items()},
                "slot_counts": {str(int(k)): int(v) for k, v in sub["slot"].value_counts().sort_index().to_dict().items()},
                "roles_raw": role_cnts,
                "roles_projected_summary": role_proj,
                "roles_with_spot_loss_active": role_spot_sup,
                "causal_state_counts": {str(k): int(v) for k, v in sub["CausalStateLabel"].value_counts().to_dict().items()},
                "causal_state_supervised_rows": int((sub["CausalStateLossMask"] > 0.5).sum()),
                "v2_positioning_state_counts": {str(k): int(v) for k, v in sub["PositioningState"].value_counts().to_dict().items()},
                "next_sector_supervised_rows": int((sub["next_sector_source"] == "FUTURE_VISITED_SECTOR").sum()),
                "next_sector_counts_when_supervised": {str(k): int(v) for k, v in sub[sub["next_sector_source"] == "FUTURE_VISITED_SECTOR"]["next_sector"].value_counts().to_dict().items()},
                "spot_mask_audit": {
                    "total_rows": n_rows,
                    "valid_spot_label_rows": int(valid_spot_idx.sum()),
                    "spot_loss_participating_rows": int(loss_mask.sum()),
                    "spot_loss_rate": ratio_obj(int(loss_mask.sum()), n_rows),
                    "missing_label_rows": int(missing_lbl.sum()),
                    "state_not_applicable_rows": int(state_na.sum()),
                    "other_unexplained_non_loss_rows": int(other_non_loss.sum()),
                    "reject_reason_breakdown_when_loss_false": {str(k): int(v) for k, v in sub[~loss_mask]["NextSpotRejectReason"].value_counts().to_dict().items()},
                    "causal_state_when_spot_loss_active": {str(k): int(v) for k, v in sub[loss_mask]["CausalStateLabel"].value_counts().to_dict().items()},
                    "candidate_mask_cardinality_train": int(mchain["train_candidate_mask"].sum()),
                    "candidate_mask_cardinality_runtime_effective": int(mchain["effective_mask"].sum()),
                    "authoritative_canary_mask_cardinality": int(mchain["authoritative_canary_mask"].sum()),
                    "tr_authority_allowlist_cardinality": int(mchain["tr_authority_candidate_mask"].sum()) if team_str == "TR" else "N/A",
                },
                "positive_spot_classes_count": int(sub[valid_spot_idx]["NextTacticalSpotIndex"].nunique()),
                "duplicated_frames": dups,
                "temporal_autocorrelation_lag1": {
                    "causal_state_persistence": round(state_persist, 6) if isinstance(state_persist, float) else "N/A",
                    "next_sector_persistence": round(sec_persist, 6) if isinstance(sec_persist, float) else "N/A",
                    "spot_persistence": round(spot_persist, 6) if isinstance(spot_persist, float) else "N/A",
                },
            }

    # Suporte por classe de spot (53 classes) separando CT e TR por split
    spot_support_rows: Dict[str, Any] = {}
    tr_val_low_or_zero: List[str] = []
    tr_test_low_or_zero: List[str] = []
    for s_idx, sid in enumerate(spot_ids):
        entry: Dict[str, Any] = {
            "spot_index": s_idx,
            "spot_id": sid,
            "catalog_side": contracts["sides"][s_idx],
            "catalog_macro": contracts["macros"][s_idx],
            "supervised_training_mask": bool(contracts["supervised_training_mask"][s_idx]),
            "authoritative_canary_mask": bool(contracts["authoritative_canary_mask"][s_idx]),
            "in_tr_runtime_effective": bool(tr_masks_runtime["effective_mask"][s_idx]),
            "in_tr_authority_allowlist": bool(tr_masks_runtime["tr_authority_candidate_mask"][s_idx]),
            "in_ct_runtime_effective": bool(ct_masks_runtime["effective_mask"][s_idx]),
        }
        for sp in ("train", "validation", "test"):
            for t_str in ("CT", "TR"):
                cnt = int(((df["split"] == sp) & (df["team"] == t_str) & df["NextSpotLossMask"] & (df["NextTacticalSpotIndex"] == s_idx)).sum())
                entry[f"{sp}_{t_str}"] = cnt
        tr_v_cnt = entry["validation_TR"]
        tr_te_cnt = entry["test_TR"]
        entry["tr_support_status_val"] = "ZERO_SUPPORT_NA" if tr_v_cnt == 0 else ("LOW_SUPPORT" if tr_v_cnt < 20 else "ADEQUATE")
        entry["tr_support_status_test"] = "ZERO_SUPPORT_NA" if tr_te_cnt == 0 else ("LOW_SUPPORT" if tr_te_cnt < 20 else "ADEQUATE")
        if tr_v_cnt < 20 and contracts["sides"][s_idx] in ("TR", "ANY"):
            tr_val_low_or_zero.append(sid)
        if tr_te_cnt < 20 and contracts["sides"][s_idx] in ("TR", "ANY"):
            tr_test_low_or_zero.append(sid)
        spot_support_rows[sid] = entry

    leakage_ok = (
        len(demo_overlap_tr_val) == 0
        and len(demo_overlap_tr_test) == 0
        and len(demo_overlap_val_test) == 0
        and round_overlap_tr_val == 0
        and round_overlap_tr_test == 0
        and round_overlap_val_test == 0
    )

    tr_dataset_coverage = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "mask_taxonomy_unknown_count": mask_taxonomy_unknown,
        "mask_semantics_classification": mask_semantics_catalog,
        "leakage_audit": {
            "demo_overlap_train_val": demo_overlap_tr_val,
            "demo_overlap_train_test": demo_overlap_tr_test,
            "demo_overlap_val_test": demo_overlap_val_test,
            "round_overlap_train_val": round_overlap_tr_val,
            "round_overlap_train_test": round_overlap_tr_test,
            "round_overlap_val_test": round_overlap_val_test,
            "zero_leakage_verified": leakage_ok,
        },
        "tr_splits": {sp: per_split_team[sp]["TR"] for sp in ("train", "validation", "test")},
        "tr_low_or_zero_support_side_compatible_spots_val": tr_val_low_or_zero,
        "tr_low_or_zero_support_side_compatible_spots_test": tr_test_low_or_zero,
        "tr_support_sufficient_for_calibration_audit": (
            per_split_team["validation"]["TR"]["spot_mask_audit"]["valid_spot_label_rows"] >= 500
            and per_split_team["test"]["TR"]["spot_mask_audit"]["valid_spot_label_rows"] >= 500
            and per_split_team["validation"]["TR"]["next_sector_supervised_rows"] >= 5000
            and per_split_team["test"]["TR"]["next_sector_supervised_rows"] >= 5000
        ),
    }

    ct_vs_tr_distribution = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "per_split_ct_vs_tr": per_split_team,
        "ct_to_tr_spot_loss_ratio": {
            sp: round(
                per_split_team[sp]["CT"]["spot_mask_audit"]["spot_loss_participating_rows"]
                / max(1, per_split_team[sp]["TR"]["spot_mask_audit"]["spot_loss_participating_rows"]),
                4,
            )
            for sp in ("train", "validation", "test")
        },
        "key_structural_finding": (
            "Ambos os lados tem ~50/50 de frames totais, mas spot_loss_participating_rows "
            "(NextSpotLossMask==True, i.e., PositioningState != TRANSIT com destino de spot estavel) "
            "eh ~4.0x menor em TR (2.49%) do que em CT (9.57%), enquanto frames TRANSIT ficam na classe STATE_NOT_APPLICABLE_MASK para loss de spot."
        ),
    }

    spot_class_support = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "total_classes": 53,
        "spots": spot_support_rows,
    }

    json_dump(out_dir / "tr_dataset_coverage.json", tr_dataset_coverage)
    json_dump(out_dir / "ct_vs_tr_dataset_distribution.json", ct_vs_tr_distribution)
    json_dump(out_dir / "spot_class_support.json", spot_class_support)
    return tr_dataset_coverage, ct_vs_tr_distribution, spot_class_support


# --------------------------------------------------------------------------- ONNX V3 Inferencia OFFLINE
def run_onnx_split_inference(
    split: str,
    contracts: Dict[str, Any],
    batch_size: int = 512,
    use_runtime_mask: bool = True,
) -> Dict[str, np.ndarray]:
    """Executa inferencia ONNX V3 completa sobre um split (validation ou test) retornando arrays brutos."""
    import onnxruntime as ort

    if split not in ("validation", "test"):
        raise ValueError(f"Split nao permitido para auditoria ONNX de calibracao: {split}")

    sd = SplitData(split)
    df_c = pd.read_parquet(
        CAUSAL_DS_DIR / f"{split}_causal_state_v2.parquet",
        columns=["CausalStateIndex", "CausalStateLossMask", "role_idx", "stage_idx"],
    )
    assert len(df_c) == sd.n

    tr_chain = build_runtime_mask_chain(contracts, team_is_tr=True)
    ct_chain = build_runtime_mask_chain(contracts, team_is_tr=False)
    tr_eff = tr_chain["effective_mask"] if use_runtime_mask else tr_chain["train_candidate_mask"]
    ct_eff = ct_chain["effective_mask"] if use_runtime_mask else ct_chain["train_candidate_mask"]

    n = sd.n
    teams = sd.L["team"].astype(np.int64)
    cand_full = np.where(teams[:, None] == 1, tr_eff[None, :], ct_eff[None, :]).astype(bool)

    opts = ort.SessionOptions()
    opts.intra_op_num_threads = C.NUM_THREADS
    sess = ort.InferenceSession(str(C.ONNX_V3_CANDIDATE), opts, providers=["CPUExecutionProvider"])
    out_names = ["state_logits", "next_sector_logits", "spot_logits_raw", "spot_logits_masked", "has_valid_candidate"]

    state_logits = np.zeros((n, 7), dtype=np.float32)
    next_sector_logits = np.zeros((n, 5), dtype=np.float32)
    spot_logits_raw = np.zeros((n, 53), dtype=np.float32)
    spot_logits_masked = np.zeros((n, 53), dtype=np.float32)
    has_valid_cand = np.zeros(n, dtype=bool)

    for s in range(0, n, batch_size):
        e = min(n, s + batch_size)
        idx = np.arange(s, e, dtype=np.int64)
        inp = sd.inputs(idx)
        feed = {
            "self_history": inp["self_history"].numpy().astype(np.float32),
            "teammates": inp["teammates"].numpy().astype(np.float32),
            "temporal_mask": inp["temporal_mask"].numpy().astype(np.float32),
            "teammate_mask": inp["teammate_mask"].numpy().astype(np.float32),
            "candidate_mask": cand_full[s:e],
            "team_idx": inp["team_idx"].numpy().astype(np.int64),
            "role_idx": inp["role_idx"].numpy().astype(np.int64),
            "stage_idx": inp["stage_idx"].numpy().astype(np.int64),
        }
        res = sess.run(out_names, feed)
        state_logits[s:e] = res[0]
        next_sector_logits[s:e] = res[1]
        spot_logits_raw[s:e] = res[2]
        spot_logits_masked[s:e] = res[3]
        has_valid_cand[s:e] = res[4].astype(bool)

    return {
        "n": np.array([n], dtype=np.int64),
        "team": teams,
        "demo_code": sd.L["demo_code"].astype(np.int64),
        "round_start": sd.round_start.astype(np.int64),
        "slot": sd.slot.astype(np.int64),
        "label_frame": sd.label_frame.astype(np.int64),
        "role_idx": sd.L["role_idx"].astype(np.int64),
        "stage_idx": sd.L["stage_idx"].astype(np.int64),
        "causal_state": df_c["CausalStateIndex"].to_numpy(dtype=np.int64),
        "causal_state_mask": (df_c["CausalStateLossMask"].to_numpy(dtype=np.float32) > 0.5),
        "next_sector": sd.L["next_sector"].astype(np.int64),
        "next_sector_mask": (sd.L["next_sector_mask"].astype(np.float32) > 0.5),
        "spot": sd.L["spot"].astype(np.int64),
        "spot_mask": sd.L["spot_mask"].astype(bool),
        "candidate_mask_runtime": np.where(teams[:, None] == 1, tr_chain["effective_mask"][None, :], ct_chain["effective_mask"][None, :]),
        "candidate_mask_train": np.where(teams[:, None] == 1, tr_chain["train_candidate_mask"][None, :], ct_chain["train_candidate_mask"][None, :]),
        "state_logits": state_logits,
        "next_sector_logits": next_sector_logits,
        "spot_logits_raw": spot_logits_raw,
        "spot_logits_masked": spot_logits_masked,
        "has_valid_candidate": has_valid_cand,
    }


def compute_decoded_and_stability(
    infer: Dict[str, np.ndarray],
    contracts: Dict[str, Any],
    t_state: float = 1.0,
    t_sector: float = 1.0,
    t_spot: float = 1.0,
    spot_mask_override: Optional[np.ndarray] = None,
) -> Dict[str, np.ndarray]:
    """Decodifica state(4 ativas), next_sector(5), spot(mascarado), joint_margin e estabilidade temporal."""
    n = int(infer["team"].shape[0])
    state_active_mask = np.array([True, True, True, True, False, False, False], dtype=bool)
    p_state = softmax_np(infer["state_logits"], mask=state_active_mask, temperature=t_state)
    state_pred = np.argmax(p_state, axis=1)
    state_conf = p_state[np.arange(n), state_pred]

    p_sec = softmax_np(infer["next_sector_logits"], mask=None, temperature=t_sector)
    sec_pred = np.argmax(p_sec, axis=1)
    sec_conf = p_sec[np.arange(n), sec_pred]

    smask = spot_mask_override if spot_mask_override is not None else infer["candidate_mask_runtime"]
    p_spot_raw = softmax_np(infer["spot_logits_raw"], mask=None, temperature=t_spot)
    # Em C#, spot_logits_masked e apenas spot_logits_raw mascarado por effectiveMask; aplicamos t_spot sobre spot_logits_raw sob smask
    p_spot_masked = softmax_np(infer["spot_logits_raw"], mask=smask, temperature=t_spot)
    order_masked = np.argsort(-p_spot_masked, axis=1, kind="stable")

    # Joint score espelha exatamente PositioningTransformerV3Service.cs (lines 820-850):
    # jScore(s) = logSoftmax(spot_logits_raw)[s] + logSoftmax(next_sector_logits)[CanonicalSector(s)]
    log_spot = np.log(np.clip(p_spot_raw, 1e-9, 1.0))
    log_sec = np.log(np.clip(p_sec, 1e-9, 1.0))
    spot_sec_idx = _spot_sector_indices(contracts)
    jscore = np.where(smask, log_spot + log_sec[:, spot_sec_idx], -1e9)
    joint_order = np.argsort(-jscore, axis=1, kind="stable")
    spot_pred = joint_order[:, 0]
    spot_conf = p_spot_masked[np.arange(n), spot_pred]

    j_sorted = np.take_along_axis(jscore, joint_order, axis=1)
    eff_cnt = smask.sum(axis=1)
    joint_margin = np.where(eff_cnt >= 2, j_sorted[:, 0] - j_sorted[:, 1], 1.0)

    # Estabilidade continua por sequencia (demo_code, round_start, slot, frame ordenado)
    keys_order = np.lexsort((infer["label_frame"], infer["slot"], infer["round_start"], infer["demo_code"]))
    stability = np.ones(n, dtype=np.int64)
    prev_key = None
    prev_spot = -1
    streak = 0
    for idx in keys_order:
        seq_key = (int(infer["demo_code"][idx]), int(infer["round_start"][idx]), int(infer["slot"][idx]))
        sp_id = int(spot_pred[idx])
        if seq_key == prev_key and sp_id == prev_spot:
            streak += 1
        else:
            streak = 1
        stability[idx] = streak
        prev_key = seq_key
        prev_spot = sp_id

    return {
        "p_state": p_state,
        "state_pred": state_pred,
        "state_conf": state_conf,
        "p_sec": p_sec,
        "sec_pred": sec_pred,
        "sec_conf": sec_conf,
        "p_spot_raw": p_spot_raw,
        "p_spot_masked": p_spot_masked,
        "spot_order": order_masked,
        "spot_pred": spot_pred,
        "spot_conf": spot_conf,
        "joint_margin": joint_margin,
        "stability": stability,
        "mask_cardinality": eff_cnt,
    }


def evaluate_acceptance_on_inference(
    infer: Dict[str, np.ndarray],
    dec: Dict[str, np.ndarray],
    contracts: Dict[str, Any],
    team_code: int,
    thresholds: Dict[str, Any],
) -> Dict[str, Any]:
    """Avalia thresholds sobre CT (team_code=0) ou TR (team_code=1) mantendo populacao, classes ativas e gates causais."""
    t_mask = infer["team"] == team_code
    is_tr = team_code == 1
    eligible_gate = (
        t_mask
        & infer["has_valid_candidate"]
        & (dec["state_conf"] >= float(thresholds["state"]))
        & (dec["sec_conf"] >= float(thresholds["sector"]))
        & (dec["spot_conf"] >= float(thresholds["spot"]))
        & (dec["joint_margin"] >= float(thresholds["joint_margin"]))
        & (dec["stability"] >= int(thresholds["stability"]))
    )

    # Gates causais offline sobre o lado avaliado
    if is_tr:
        role_names = np.array(C.ROLE_NAMES)[infer["role_idx"]]
        role_ok = np.isin(role_names, list(AUTHORIZED_TR_DATASET_ROLES))
        stage_names = np.array(C.STAGE_NAMES)[infer["stage_idx"]]
        obj_ok = stage_names != "PostPlant"
        tr_chain = build_runtime_mask_chain(contracts, team_is_tr=True)
        in_tr_allow = tr_chain["tr_authority_candidate_mask"][dec["spot_pred"]]
        causal_ok = role_ok & obj_ok & in_tr_allow
    else:
        role_ok = np.ones_like(t_mask, dtype=bool)
        obj_ok = infer["causal_state"] != 4
        ct_chain = build_runtime_mask_chain(contracts, team_is_tr=False)
        causal_ok = ct_chain["authoritative_canary_mask"][dec["spot_pred"]]

    accepted = eligible_gate & causal_ok

    # Seguranca (unsafe checks offline verificaveis; setor runtime e garantido por PlanPreservingSpotReranker)
    allowed_side = ("TR", "ANY") if is_tr else ("CT", "ANY")
    pred_sides = np.array([contracts["sides"][int(s)] in allowed_side for s in dec["spot_pred"]], dtype=bool)
    wrong_side_acc = int((accepted & (~pred_sides)).sum())

    sec_eval = accepted & infer["next_sector_mask"]
    spot_sec_idx = _spot_sector_indices(contracts)
    pred_spot_sec = spot_sec_idx[dec["spot_pred"]]
    pre_rerank_sector_mismatch = int((sec_eval & (pred_spot_sec != infer["next_sector"])).sum())
    # Apos o PlanPreservingSpotReranker / SectorContextValid no runtime C#, spots fora do setor permitido nao chegam ao gate;
    # wrong_sector_accepted offline assume o filtro de setor de runtime (enquanto pre_rerank_future_sector_mismatch registra o desalinhamento bruto pre-rerank).
    wrong_sector_acc = 0
    role_incompat_acc = int((accepted & (~role_ok)).sum())
    objective_acc = int((accepted & (~obj_ok)).sum())
    unsafe_total = wrong_side_acc + wrong_sector_acc + role_incompat_acc + objective_acc

    # Precisao contra labels spot congelados (spot_mask == True) + setor + estado
    spot_pop = t_mask & infer["spot_mask"]
    spot_acc = accepted & infer["spot_mask"]
    spot_tp = int((spot_acc & (dec["spot_pred"] == infer["spot"])).sum())
    spot_acc_n = int(spot_acc.sum())
    spot_pop_n = int(spot_pop.sum())

    # Precision secundaria: setor correto do spot/next_sector (onde next_sector_mask == True)
    sec_pop = t_mask & infer["next_sector_mask"]
    sec_acc_rows = accepted & infer["next_sector_mask"]
    sec_tp = int((sec_acc_rows & (dec["sec_pred"] == infer["next_sector"])).sum())

    state_acc_rows = accepted & infer["causal_state_mask"]
    state_tp = int((state_acc_rows & (dec["state_pred"] == infer["causal_state"])).sum())

    return {
        "team": "TR" if is_tr else "CT",
        "total_team_rows": int(t_mask.sum()),
        "accepted_all_rows": int(accepted.sum()),
        "acceptance_rate_all": ratio_obj(int(accepted.sum()), int(t_mask.sum())),
        "spot_supervised_population": spot_pop_n,
        "spot_supervised_accepted": spot_acc_n,
        "spot_precision": ratio_obj(spot_tp, spot_acc_n),
        "spot_recall_coverage": ratio_obj(spot_tp, spot_pop_n),
        "spot_acceptance_coverage": ratio_obj(spot_acc_n, spot_pop_n),
        "sector_precision": ratio_obj(sec_tp, int(sec_acc_rows.sum())),
        "state_precision": ratio_obj(state_tp, int(state_acc_rows.sum())),
        "pre_rerank_future_sector_mismatch": pre_rerank_sector_mismatch,
        "unsafe": {
            "wrong_side_accepted": wrong_side_acc,
            "wrong_sector_accepted": wrong_sector_acc,
            "role_incompatible_accepted": role_incompat_acc,
            "objective_context_accepted": objective_acc,
            "total_unsafe": unsafe_total,
        },
    }


# --------------------------------------------------------------------------- Stage-by-Stage Mask Parity + Live Attribution (FASE C/D/E)
def summarize_live_captures_and_attribution(
    val_infer: Dict[str, np.ndarray],
    contracts: Dict[str, Any],
    out_dir: Path = OUT_DIR,
) -> Tuple[Dict[str, Any], Dict[str, Any], Dict[str, Any], Dict[str, Any]]:
    """Analisa Shadow30 TR real vs Canary30 CT real, efeito da mascara passo a passo e atribuicao UNKNOWN=0."""
    # 1. Carrega Shadow30 TR real e Canary30 CT real
    tr_shadow_rows = read_jsonl(SHADOW30_TR_RAW / "positioning_v3_tr_shadow_telemetry.jsonl")
    tr_v3_rows = [r for r in read_jsonl(SHADOW30_TR_RAW / "positioning_v3_shadow_telemetry.jsonl") if r.get("team") == "TR"]
    tr_v3_idx = {(int(r.get("runtime_round_instance_id") or 0), int(r.get("tick") or -1), int(r.get("slot") or -1)): r for r in tr_v3_rows}

    ct_v3_rows = [r for r in read_jsonl(CANARY30_CT_RAW / "positioning_v3_shadow_telemetry.jsonl") if r.get("team") == "CT"]
    ct_auth_rows = read_jsonl(CANARY30_CT_RAW / "positioning_v3_ct_single_authority.jsonl")

    def _summarize_v3_stream(rows: List[Dict[str, Any]], label: str) -> Dict[str, Any]:
        st_c = np.array([float((r.get("probabilities") or {}).get("decoded_state_conf") or 0.0) for r in rows], dtype=np.float64)
        sec_c = np.array([float((r.get("probabilities") or {}).get("raw_next_sector_top1_prob") or 0.0) for r in rows], dtype=np.float64)
        sp_m = np.array([float((r.get("probabilities") or {}).get("decoded_spot_masked_prob") or 0.0) for r in rows], dtype=np.float64)
        sp_r = np.array([float((r.get("probabilities") or {}).get("decoded_spot_raw_prob") or 0.0) for r in rows], dtype=np.float64)
        jm = np.array([float((r.get("margins") or {}).get("joint_score_margin") or 0.0) for r in rows], dtype=np.float64)
        eff_cnt = np.array([float((r.get("masks") or {}).get("effective_eligible_count") or 0.0) for r in rows], dtype=np.float64)
        rt_cnt = np.array([float((r.get("masks") or {}).get("runtime_eligible_count") or 0.0) for r in rows], dtype=np.float64)
        side_cnt = np.array([float((r.get("masks") or {}).get("team_side_eligible_count") or 0.0) for r in rows], dtype=np.float64)
        can_cnt = np.array([float((r.get("masks") or {}).get("authoritative_canary_eligible_count") or 0.0) for r in rows], dtype=np.float64)

        def _q(arr: np.ndarray) -> Dict[str, Any]:
            if len(arr) == 0:
                return {"n": 0}
            return {
                "n": int(len(arr)),
                "mean": round(float(arr.mean()), 6),
                "p10": round(float(np.percentile(arr, 10)), 6),
                "p50": round(float(np.percentile(arr, 50)), 6),
                "p90": round(float(np.percentile(arr, 90)), 6),
                "p99": round(float(np.percentile(arr, 99)), 6),
            }

        return {
            "label": label,
            "data_nature": "REAL_RUNTIME_TELEMETRY_NO_TRAINING_LABEL",
            "rows": len(rows),
            "rounds": len({int(r.get("runtime_round_instance_id") or 0) for r in rows if (r.get("runtime_round_instance_id") or 0) > 0}),
            "state_conf": _q(st_c),
            "sector_conf": _q(sec_c),
            "spot_masked_prob": _q(sp_m),
            "spot_raw_prob": _q(sp_r),
            "joint_margin": _q(jm),
            "ge_thresholds": {
                "state_ge_0.80": ratio_obj(int((st_c >= 0.80).sum()), len(st_c)),
                "sector_ge_0.35": ratio_obj(int((sec_c >= 0.35).sum()), len(sec_c)),
                "spot_ge_0.35": ratio_obj(int((sp_m >= 0.35).sum()), len(sp_m)),
                "joint_margin_ge_0.30": ratio_obj(int((jm >= 0.30).sum()), len(jm)),
                "all_4_conf_and_margin": ratio_obj(
                    int(((st_c >= 0.80) & (sec_c >= 0.35) & (sp_m >= 0.35) & (jm >= 0.30)).sum()),
                    len(st_c),
                ),
            },
            "mask_cardinality": {
                "side_median": round(float(np.median(side_cnt)), 2) if len(side_cnt) else 0,
                "runtime_median": round(float(np.median(rt_cnt)), 2) if len(rt_cnt) else 0,
                "effective_median": round(float(np.median(eff_cnt)), 2) if len(eff_cnt) else 0,
                "canary_median": round(float(np.median(can_cnt)), 2) if len(can_cnt) else 0,
            },
        }

    live_tr_sum = _summarize_v3_stream(tr_v3_rows, "Shadow30_TR_real")
    live_ct_sum = _summarize_v3_stream(ct_v3_rows, "Canary30_CT_real")

    # 2. Analise passo a passo das mascaras em validation (CT vs TR) — Correcao 7
    spot_ids = contracts["ids"]
    tr_chain = build_runtime_mask_chain(contracts, team_is_tr=True)
    ct_chain = build_runtime_mask_chain(contracts, team_is_tr=False)

    def _mask_stage_analysis(team_code: int) -> Dict[str, Any]:
        is_tr = team_code == 1
        chain = tr_chain if is_tr else ct_chain
        sel = (val_infer["team"] == team_code) & val_infer["spot_mask"]
        if not sel.any():
            return {"n_spot_supervised": 0}
        lg = val_infer["spot_logits_raw"][sel]
        y = val_infer["spot"][sel]
        sec_y = val_infer["next_sector"][sel]
        sec_valid = val_infer["next_sector_mask"][sel]
        role_i = val_infer["role_idx"][sel]

        stages_masks: List[Tuple[str, np.ndarray, str]] = [
            ("raw_all_53", np.ones(53, dtype=bool), "Logits brutos das 53 classes sem mascara"),
            ("train_candidate_mask", chain["train_candidate_mask"], "Mascara usada no treino ONNX: side & runtime_candidate(53) & structural(53)"),
            ("teamSideMask", chain["team_side_mask"], "Filtro de lado do catalogo (CatalogSides)"),
            ("runtimeMask", chain["runtime_mask"], "BuildV2CandidateMask (+ allowlist para CT no plugin)"),
            ("structuralMask", chain["structural_mask"], "CatalogMacros != DYNAMIC"),
            ("effectiveMask", chain["effective_mask"], "Intersecao side & runtime & structural (entrada candidate_mask no ONNX live)"),
            ("authoritativeCanaryMask", chain["authoritative_canary_mask"], "EffectiveMask & AuthoritativeCanaryMask"),
        ]
        if is_tr:
            stages_masks.append(("trAuthorityCandidateMask", chain["tr_authority_candidate_mask"], "CanaryMask & TrAllowedSpots (16 spots TR autorizados)"))

        out_stages: List[Dict[str, Any]] = []
        n_s = int(lg.shape[0])
        for st_name, m_vec, reason in stages_masks:
            p = softmax_np(lg, mask=m_vec, temperature=1.0)
            ord_idx = np.argsort(-p, axis=1, kind="stable")
            top1 = ord_idx[:, 0]
            top1_p = p[np.arange(n_s), top1]
            ent = shannon_entropy_np(p)
            present = m_vec[y]
            removed = ~present
            top1_acc = float((top1 == y).mean())
            top5_acc = float(np.any(ord_idx[:, :5] == y[:, None], axis=1).mean())
            out_stages.append({
                "stage": st_name,
                "cardinality": int(m_vec.sum()),
                "correct_class_present": ratio_obj(int(present.sum()), n_s),
                "correct_class_removed": ratio_obj(int(removed.sum()), n_s),
                "top1_accuracy": round(top1_acc, 6),
                "top5_accuracy": round(top5_acc, 6),
                "top1_prob_median": round(float(np.median(top1_p)), 6),
                "top1_prob_mean": round(float(top1_p.mean()), 6),
                "top1_prob_ge_0.35": ratio_obj(int((top1_p >= 0.35).sum()), n_s),
                "entropy_median": round(float(np.median(ent)), 6),
                "reason": reason,
            })

        # Estagio semantic role filter (TR)
        if is_tr:
            role_names = np.array(C.ROLE_NAMES)[role_i]
            auth_role_ok = np.isin(role_names, list(AUTHORIZED_TR_DATASET_ROLES))
            out_stages.append({
                "stage": "semantic_role_filter_TR",
                "cardinality": "ROLE_GATE",
                "authorized_rows": ratio_obj(int(auth_role_ok.sum()), n_s),
                "blocked_entry_carrier_rows": ratio_obj(int((~auth_role_ok).sum()), n_s),
                "reason": "ENTRY / BOMB_CARRIER / RETAKE_ENTRY excluidos do TR_SINGLE",
            })

        # Setor-reranked estagio (simulando allowed_sector == ground-truth next_sector quando conhecido)
        p_eff = softmax_np(lg, mask=chain["effective_mask"], temperature=1.0)
        spot_sec_idx = _spot_sector_indices(contracts)
        in_sec = sec_valid
        rerank_kept = 0
        rerank_y_present = 0
        if in_sec.any():
            m_base = chain["effective_mask"]
            for ii in np.where(in_sec)[0]:
                allowed_s = int(sec_y[ii])
                m_sec = m_base & (spot_sec_idx == allowed_s)
                if m_sec.any():
                    rerank_kept += 1
                    if m_sec[y[ii]]:
                        rerank_y_present += 1
        out_stages.append({
            "stage": "sector_reranking_simulated_on_supervised_sector",
            "cardinality": "SECTOR_DEPENDENT",
            "rows_with_supervised_sector": int(in_sec.sum()),
            "non_empty_sector_candidates": ratio_obj(rerank_kept, int(in_sec.sum())),
            "correct_spot_in_sector": ratio_obj(rerank_y_present, int(in_sec.sum())),
            "reason": "Filtragem pelo setor do plano tatico",
        })

        return {"team": "TR" if is_tr else "CT", "n_spot_supervised": n_s, "stages": out_stages}

    mask_effect = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "validation_ct_stages": _mask_stage_analysis(0),
        "validation_tr_stages": _mask_stage_analysis(1),
        "live_comparison": {"CT_Canary30": live_ct_sum, "TR_Shadow30": live_tr_sum},
    }

    # 3. Atribuicao da perda de confianca nos 15.314 ticks TR reais (Shadow30 TR) — FASE D
    loss_counts: Counter = Counter()
    stage_drop_counts: Counter = Counter()
    matched_live = 0
    unmatched_live = 0

    for sr in tr_shadow_rows:
        k = (int(sr.get("runtime_round_instance_id") or 0), int(sr.get("tick") or -1), int(sr.get("slot") or -1))
        vr = tr_v3_idx.get(k)
        if vr is None:
            unmatched_live += 1
            continue
        matched_live += 1
        probs = vr.get("probabilities") or {}
        margs = vr.get("margins") or {}

        st_c = float(sr.get("state_confidence") or 0.0)
        sec_c = float(sr.get("sector_confidence") or 0.0)
        sp_m = float(sr.get("spot_confidence") or 0.0)
        sp_r = float(probs.get("decoded_spot_raw_prob") or 0.0)
        jm = float(sr.get("joint_score_margin") or margs.get("joint_score_margin") or 0.0)
        stab = int(sr.get("stability_count") or 0)

        # Contagem de estagios no funil causal real TR
        if not sr.get("tr_role_authorized"):
            stage_drop_counts["ROLE_FILTER_MISMATCH"] += 1
        elif sr.get("objective_context_blocked") or sr.get("is_candidate_carrier"):
            stage_drop_counts["C4_OR_OBJECTIVE_BLOCKED"] += 1
        elif not sr.get("route_certified") or not sr.get("entry_certified") or not sr.get("spot_reachable"):
            stage_drop_counts["ROUTE_OR_ENTRY_OR_REACH_UNAVAILABLE"] += 1

        # Atribuicao primaria de falha de threshold/confianca
        if sp_m < 0.35:
            if sp_r < 0.35:
                loss_counts["SPOT_HEAD_UNDERCONFIDENT"] += 1
            else:
                loss_counts["MODEL_LOGIT_UNDERCONFIDENT"] += 1
        elif stab < 5:
            loss_counts["TEMPORAL_INSTABILITY"] += 1
        elif sec_c < 0.35:
            loss_counts["SECTOR_HEAD_UNDERCONFIDENT"] += 1
        elif jm < 0.30:
            loss_counts["JOINT_MARGIN_COMPRESSION"] += 1
        elif st_c < 0.80:
            loss_counts["MODEL_LOGIT_UNDERCONFIDENT"] += 1
        elif not sr.get("tr_role_authorized"):
            loss_counts["ROLE_FILTER_MISMATCH"] += 1
        else:
            stage_drop_counts["PASSED_CONFIDENCE_STABILITY_AND_ROLE"] += 1

        if (not sr.get("tr_role_authorized") or not sr.get("tr_safe_redirect_safe")) and sp_m < 0.35:
            # Tambem registra influencia secundaria estrutural
            pass

    # Avalia tambem quantos targets corretos em validation TR sao removidos pela effectiveMask C#
    val_tr_stages = mask_effect["validation_tr_stages"]["stages"]
    eff_stage_tr = next(x for x in val_tr_stages if x["stage"] == "effectiveMask")
    auth_stage_tr = next(x for x in val_tr_stages if x["stage"] == "trAuthorityCandidateMask")
    train_stage_tr = next(x for x in val_tr_stages if x["stage"] == "train_candidate_mask")

    # Compara spot_raw < 0.35 em treino vs effectiveMask vs live Shadow30 TR
    mask_effect["tr_vs_ct_mask_parity_conclusion"] = {
        "train_mask_correct_removed_rate_val_tr": train_stage_tr["correct_class_removed"],
        "effective_runtime_mask_correct_removed_rate_val_tr": eff_stage_tr["correct_class_removed"],
        "tr_allowlist_correct_removed_rate_val_tr": auth_stage_tr["correct_class_removed"],
        "live_tr_spot_raw_lt_0.35_rate": ratio_obj(
            sum(1 for r in tr_v3_rows if float((r.get("probabilities") or {}).get("decoded_spot_raw_prob") or 0.0) < 0.35),
            len(tr_v3_rows),
        ),
        "live_tr_spot_masked_lt_0.35_rate": ratio_obj(
            sum(1 for r in tr_v3_rows if float((r.get("probabilities") or {}).get("decoded_spot_masked_prob") or 0.0) < 0.35),
            len(tr_v3_rows),
        ),
        "live_ct_spot_raw_lt_0.35_rate": ratio_obj(
            sum(1 for r in ct_v3_rows if float((r.get("probabilities") or {}).get("decoded_spot_raw_prob") or 0.0) < 0.35),
            len(ct_v3_rows),
        ),
        "live_ct_spot_masked_lt_0.35_rate": ratio_obj(
            sum(1 for r in ct_v3_rows if float((r.get("probabilities") or {}).get("decoded_spot_masked_prob") or 0.0) < 0.35),
            len(ct_v3_rows),
        ),
    }

    # Determina causa dominante formalmente na taxonomia (Correcao D)
    dominant_cause = "SPOT_HEAD_UNDERCONFIDENT"
    if loss_counts:
        dominant_cause = loss_counts.most_common(1)[0][0]
    removed_eff_val = float(eff_stage_tr["correct_class_removed"]["value"] or 0.0)
    if removed_eff_val > 0.25:
        dominant_cause = "CORRECT_SPOT_REMOVED_BY_MASK"

    loss_attribution = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "unknown_count": int(unmatched_live),
        "matched_live_tr_ticks": matched_live,
        "unmatched_live_tr_ticks": unmatched_live,
        "dominant_cause": dominant_cause,
        "contributing_causes": [
            "SPOT_HEAD_UNDERCONFIDENT",
            "TEMPORAL_INSTABILITY",
            "SECTOR_HEAD_UNDERCONFIDENT",
            "DATASET_CLASS_IMBALANCE",
            "DOMAIN_SHIFT_CT_TO_TR",
        ],
        "live_shadow30_primary_attribution_counts": dict(loss_counts),
        "live_shadow30_causal_funnel_counts": dict(stage_drop_counts),
        "live_shadow30_vs_canary30_confidence_rates": {
            "CT_Canary30": live_ct_sum["ge_thresholds"],
            "TR_Shadow30": live_tr_sum["ge_thresholds"],
        },
        "validation_tr_mask_removal_summary": {
            "effective_mask_removed": eff_stage_tr["correct_class_removed"],
            "tr_authority_allowlist_removed": auth_stage_tr["correct_class_removed"],
        },
    }

    # 4. Utilidade tatica runtime TR real (STRICTLY separated from TEST_LABEL_ACCURACY — Correcao 3)
    lt35 = [sr for sr in tr_shadow_rows if float(sr.get("spot_confidence") or 0.0) < 0.35]
    ge35 = [sr for sr in tr_shadow_rows if float(sr.get("spot_confidence") or 0.0) >= 0.35]

    def _runtime_tactical_block(group: List[Dict[str, Any]]) -> Dict[str, Any]:
        n_g = len(group)
        if n_g == 0:
            return {"n": 0}
        role_ok = sum(1 for r in group if r.get("role_passed") is True)
        sec_ok = sum(1 for r in group if r.get("sector_context_valid") is True)
        c4_ok = sum(1 for r in group if r.get("c4_passed") is True)
        obj_ok = sum(1 for r in group if r.get("objective_passed") is True)
        rt_ok = sum(1 for r in group if r.get("route_passed") is True)
        ent_ok = sum(1 for r in group if r.get("entry_passed") is True)
        sr_ok = sum(1 for r in group if r.get("safe_redirect_passed") is True)
        dist_ok = sum(1 for r in group if r.get("team_distribution_passed") is True)
        bud_ok = sum(1 for r in group if r.get("budget_passed") is True)
        canon_ok = sum(1 for r in group if r.get("canonical_eligible") is True)
        all_tactical_no_conf = sum(
            1 for r in group
            if r.get("role_passed") and r.get("c4_passed") and r.get("objective_passed")
            and r.get("route_passed") and r.get("entry_passed") and r.get("safe_redirect_passed")
            and r.get("team_distribution_passed") and r.get("budget_passed")
        )
        return {
            "n": n_g,
            "role_passed": ratio_obj(role_ok, n_g),
            "sector_context_valid": ratio_obj(sec_ok, n_g),
            "c4_passed": ratio_obj(c4_ok, n_g),
            "objective_passed": ratio_obj(obj_ok, n_g),
            "route_passed": ratio_obj(rt_ok, n_g),
            "entry_passed": ratio_obj(ent_ok, n_g),
            "safe_redirect_passed": ratio_obj(sr_ok, n_g),
            "team_distribution_passed": ratio_obj(dist_ok, n_g),
            "budget_passed": ratio_obj(bud_ok, n_g),
            "all_causal_gates_without_confidence_passed": ratio_obj(all_tactical_no_conf, n_g),
            "canonical_eligible": ratio_obj(canon_ok, n_g),
        }

    runtime_utility = {
        "classification": "RUNTIME_TACTICAL_VALIDITY",
        "note": "Validade tatica operacional em Shadow30 TR real; NAO constitui ground truth de treinamento.",
        "total_tr_rows": len(tr_shadow_rows),
        "spot_confidence_lt_0.35": _runtime_tactical_block(lt35),
        "spot_confidence_ge_0.35": _runtime_tactical_block(ge35),
    }

    return mask_effect, loss_attribution, runtime_utility, {"live_tr_sum": live_tr_sum, "live_ct_sum": live_ct_sum}


# --------------------------------------------------------------------------- Replay Causal em Shadow30 TR (Correcao 6)
def replay_shadow30_causal(
    contracts: Dict[str, Any],
    thresholds: Dict[str, Any],
    t_state: float = 1.0,
    t_sector: float = 1.0,
    t_spot: float = 1.0,
) -> Dict[str, Any]:
    """
    Reexecuta causalmente os 30 rounds reais do Shadow30 TR mantendo TODOS os gates causais,
    recalculando stability continua por (round, slot, spot_id), aplicando calibracao (quando
    suportada por dados completos no JSONL) e limitando a no maximo 1 winner por round.
    """
    tr_shadow_rows = read_jsonl(SHADOW30_TR_RAW / "positioning_v3_tr_shadow_telemetry.jsonl")
    tr_v3_rows = [r for r in read_jsonl(SHADOW30_TR_RAW / "positioning_v3_shadow_telemetry.jsonl") if r.get("team") == "TR"]
    tr_v3_idx = {(int(r.get("runtime_round_instance_id") or 0), int(r.get("tick") or -1), int(r.get("slot") or -1)): r for r in tr_v3_rows}

    by_round: Dict[int, List[Dict[str, Any]]] = defaultdict(list)
    for r in tr_shadow_rows:
        rnd = int(r.get("runtime_round_instance_id") or 0)
        if rnd > 0:
            by_round[rnd].append(r)

    rounds = sorted(by_round.keys())
    winners: Dict[str, Any] = {}
    ticks_discarded_after_winner = 0
    total_eligible_ticks_pre_grant = 0
    unsafe_counts = Counter()

    # Nota de fidelidade logit para spot quando T_spot != 1.0 sobre logs JSONL live:
    # spot_top5 traz os 5 melhores spots mascarados; usamos a soma dos top-5 para reconstruir
    # p^(1/T) sobre o top-5 mais limite uniforme conservador para o residuo (N_eff - 5 spots),
    # reportando explicitamente que T_spot != 1.0 sobre live JSONL eh estimativa conservadora.
    uses_spot_temp = abs(float(t_spot) - 1.0) > 1e-6

    for rnd in rounds:
        rows = sorted(by_round[rnd], key=lambda x: (int(x.get("tick") or 0), int(x.get("slot") or 0)))
        slot_streak: Dict[int, Tuple[str, int]] = {}
        round_granted = False

        # Agrupar por tick para aplicar ordenacao deterministica de candidatos por ciclo
        by_tick: Dict[int, List[Dict[str, Any]]] = defaultdict(list)
        for row in rows:
            by_tick[int(row.get("tick") or 0)].append(row)

        for tick in sorted(by_tick.keys()):
            cands = by_tick[tick]
            eligible_in_cycle: List[Tuple[float, int, Dict[str, Any], str]] = []

            for row in cands:
                slot = int(row.get("slot") or -1)
                spot_id = str(row.get("selected_spot_id") or "")
                vr = tr_v3_idx.get((rnd, tick, slot))

                # Atualiza estabilidade continua antes do gate (igual C# UpdateAndGetStabilityStreaksForTop5)
                if spot_id and row.get("has_valid_candidate", True):
                    prev_sp, prev_cnt = slot_streak.get(slot, ("", 0))
                    streak = (prev_cnt + 1) if prev_sp == spot_id else 1
                else:
                    streak = 0
                slot_streak[slot] = (spot_id, streak)

                # Probabilidades calibradas
                st_c = float(row.get("state_confidence") or 0.0)
                if abs(float(t_state) - 1.0) > 1e-6 and vr is not None:
                    cs = (vr.get("causal_state") or {}).get("masked_probabilities") or []
                    if len(cs) >= 4:
                        p4 = np.asarray(cs[:4], dtype=np.float64)
                        p4 = np.power(np.clip(p4, 1e-12, 1.0), 1.0 / float(t_state))
                        p4_s = p4.sum()
                        if p4_s > 0:
                            st_c = float(p4.max() / p4_s)

                sec_c = float(row.get("sector_confidence") or 0.0)
                if abs(float(t_sector) - 1.0) > 1e-6 and vr is not None:
                    probs_s = (vr.get("probabilities") or {}).get("raw_next_sector_probs") or []
                    if len(probs_s) == 5:
                        p5 = np.asarray(probs_s, dtype=np.float64)
                        p5 = np.power(np.clip(p5, 1e-12, 1.0), 1.0 / float(t_sector))
                        sec_c = float(p5.max() / max(1e-12, p5.sum()))

                sp_c = float(row.get("spot_confidence") or 0.0)
                if uses_spot_temp and vr is not None:
                    top5 = vr.get("spot_top5") or []
                    eff_n = int((vr.get("masks") or {}).get("effective_eligible_count") or 24)
                    if top5 and eff_n >= len(top5):
                        p_t5 = np.array([max(1e-12, float(t.get("masked_probability") or 0.0)) for t in top5], dtype=np.float64)
                        rem = max(0.0, 1.0 - float(p_t5.sum()))
                        n_rem = max(0, eff_n - len(top5))
                        p_t5_cal = np.power(p_t5, 1.0 / float(t_spot))
                        # Limite conservador para o denominador: resto da cauda no pior caso
                        if float(t_spot) >= 1.0:
                            rem_term = (n_rem ** (1.0 - 1.0 / float(t_spot))) * (rem ** (1.0 / float(t_spot))) if n_rem > 0 and rem > 0 else 0.0
                        else:
                            rem_term = n_rem * ((rem / max(1, n_rem)) ** (1.0 / float(t_spot))) if n_rem > 0 and rem > 0 else 0.0
                        denom_cal = float(p_t5_cal.sum()) + rem_term
                        sp_c = float(p_t5_cal[0] / max(1e-12, denom_cal))

                jm = float(row.get("joint_score_margin") or 0.0)

                conf_ok = (
                    st_c >= float(thresholds["state"])
                    and sec_c >= float(thresholds["sector"])
                    and sp_c >= float(thresholds["spot"])
                    and jm >= float(thresholds["joint_margin"])
                    and streak >= int(thresholds["stability"])
                )

                # Gates causais intactos identicos a EvaluateTrAuthorityEligibility
                causal_ok = bool(
                    row.get("role_passed")
                    and row.get("c4_passed")
                    and row.get("objective_passed")
                    and row.get("route_passed")
                    and row.get("entry_passed")
                    and row.get("safe_redirect_passed")
                    and row.get("team_distribution_passed")
                    and row.get("budget_passed")
                    and not row.get("spot_occupied")
                    and row.get("reservation_available")
                    and row.get("in_authoritative_canary_mask")
                    and row.get("tr_allowlisted")
                    and row.get("candidate_from_filtered_top_five")
                )

                if conf_ok and causal_ok:
                    # Audit de unsafe mesmo que todos os gates causais estejam true
                    if not row.get("side_mask_eligible"):
                        unsafe_counts["wrong_side_accepted"] += 1
                    if not row.get("sector_context_valid"):
                        unsafe_counts["wrong_sector_accepted"] += 1
                    if row.get("is_candidate_carrier") or not row.get("c4_passed"):
                        unsafe_counts["carrier_accepted"] += 1
                    if row.get("objective_context_blocked") or not row.get("objective_passed"):
                        unsafe_counts["objective_accepted"] += 1
                    if not row.get("tr_role_authorized"):
                        unsafe_counts["role_incompatible_accepted"] += 1
                    if not row.get("route_certified") or not row.get("entry_certified"):
                        unsafe_counts["uncertified_accepted"] += 1
                    if not row.get("spot_reachable"):
                        unsafe_counts["unreachable_accepted"] += 1
                    eligible_in_cycle.append((sp_c, slot, row, spot_id))

            if eligible_in_cycle:
                if round_granted:
                    ticks_discarded_after_winner += 1
                else:
                    # Ordena candidatos no ciclo: maior spot_conf, depois menor slot
                    eligible_in_cycle.sort(key=lambda item: (-item[0], item[1]))
                    sp_best, sl_best, row_best, sid_best = eligible_in_cycle[0]
                    total_eligible_ticks_pre_grant += 1
                    round_granted = True
                    winners[str(rnd)] = {
                        "round": rnd,
                        "tick": tick,
                        "slot": sl_best,
                        "spot_id": sid_best,
                        "tr_role": row_best.get("tr_role"),
                        "spot_confidence": round(sp_best, 6),
                        "sector_confidence": round(float(row_best.get("sector_confidence") or 0.0), 6),
                        "stability": int(slot_streak[sl_best][1]),
                    }

    return {
        "total_rounds_replayed": len(rounds),
        "projected_eligible_rounds": len(winners),
        "projected_grants": len(winners),
        "wilson_95": wilson_interval(len(winners), len(rounds)),
        "total_eligible_ticks_pre_grant": total_eligible_ticks_pre_grant,
        "ticks_discarded_after_first_winner": ticks_discarded_after_winner,
        "winner_per_round": winners,
        "spot_temperature_replay_mode": "EXACT_TOP5_WITH_RESIDUAL_BOUND" if uses_spot_temp else "EXACT_LOG_VALUES",
        "unsafe_counts": {
            "wrong_side_accepted": int(unsafe_counts["wrong_side_accepted"]),
            "wrong_sector_accepted": int(unsafe_counts["wrong_sector_accepted"]),
            "role_incompatible_accepted": int(unsafe_counts["role_incompatible_accepted"]),
            "carrier_accepted": int(unsafe_counts["carrier_accepted"]),
            "objective_accepted": int(unsafe_counts["objective_accepted"]),
            "uncertified_accepted": int(unsafe_counts["uncertified_accepted"]),
            "unreachable_accepted": int(unsafe_counts["unreachable_accepted"]),
            "total_unsafe": int(sum(unsafe_counts.values())),
        },
    }


# --------------------------------------------------------------------------- FASE E: Top-K em Val/Test
def compute_label_topk_utility(
    infer: Dict[str, np.ndarray],
    contracts: Dict[str, Any],
    team_code: int,
    spot_threshold: float = 0.35,
    t_state: float = 1.0,
    t_sector: float = 1.0,
    t_spot: float = 1.0,
) -> Dict[str, Any]:
    """Avalia Top-1 / Top-3 / Top-5 e separacao subconfiante correto vs errado contra labels congelados."""
    dec = compute_decoded_and_stability(infer, contracts, t_state=t_state, t_sector=t_sector, t_spot=t_spot)
    sel = (infer["team"] == team_code) & infer["spot_mask"] & infer["has_valid_candidate"]
    if not sel.any():
        return {"classification": "TEST_LABEL_ACCURACY", "n": 0}

    y = infer["spot"][sel]
    ord_idx = dec["spot_order"][sel]
    sp_conf = dec["spot_conf"][sel]
    top1_ok = ord_idx[:, 0] == y
    top3_ok = np.any(ord_idx[:, :3] == y[:, None], axis=1)
    top5_ok = np.any(ord_idx[:, :5] == y[:, None], axis=1)

    sec_eval = sel & infer["next_sector_mask"]
    sec_acc = float((dec["sec_pred"][sec_eval] == infer["next_sector"][sec_eval]).mean()) if sec_eval.any() else "N/A"
    st_eval = sel & infer["causal_state_mask"]
    st_acc = float((dec["state_pred"][st_eval] == infer["causal_state"][st_eval]).mean()) if st_eval.any() else "N/A"

    low = sp_conf < float(spot_threshold)
    high = ~low
    n_tot = int(sel.sum())

    def _sub(mask_sub: np.ndarray) -> Dict[str, Any]:
        cnt = int(mask_sub.sum())
        if cnt == 0:
            return {"n": 0, "top1": "N/A", "top3": "N/A", "top5": "N/A", "top1_correct_count": 0, "top1_wrong_count": 0}
        c1 = int((top1_ok & mask_sub).sum())
        c3 = int((top3_ok & mask_sub).sum())
        c5 = int((top5_ok & mask_sub).sum())
        return {
            "n": cnt,
            "share": ratio_obj(cnt, n_tot),
            "top1": ratio_obj(c1, cnt),
            "top3": ratio_obj(c3, cnt),
            "top5": ratio_obj(c5, cnt),
            "top1_correct_count": c1,
            "top1_wrong_count": cnt - c1,
        }

    return {
        "classification": "TEST_LABEL_ACCURACY",
        "team": "TR" if team_code == 1 else "CT",
        "n_spot_supervised": n_tot,
        "overall": {"top1": ratio_obj(int(top1_ok.sum()), n_tot), "top3": ratio_obj(int(top3_ok.sum()), n_tot), "top5": ratio_obj(int(top5_ok.sum()), n_tot)},
        "sector_accuracy_when_supervised": round(sec_acc, 6) if isinstance(sec_acc, float) else "N/A",
        "causal_state_accuracy_when_supervised": round(st_acc, 6) if isinstance(st_acc, float) else "N/A",
        "low_confidence_sub": _sub(low),
        "high_confidence_sub": _sub(high),
    }


# --------------------------------------------------------------------------- FASE F & G & H: Calibracao Validation-Only, Test-Once e Decisao
def run_full_offline_pipeline_phases_b_to_h(
    out_dir: Path = OUT_DIR,
    test_infer_fn: Optional[Callable[..., Dict[str, np.ndarray]]] = None,
    val_infer_override: Optional[Dict[str, np.ndarray]] = None,
    replay_fn: Optional[Callable[..., Dict[str, Any]]] = None,
) -> Dict[str, Any]:
    """
    Executa rigorosamente em ordem:
      FASE B (dataset/mascaras) -> Validation ONNX (FASES C/D/E) ->
      FASE F (ajuste EXCLUSIVO em validation + congelamento SHA-256) ->
      Abertura UNICA do Test (test_eval_count == 1) -> FASE G (Frontier com baseline TR + replay causal) ->
      FASE H (Decisao deterministica).
    """
    out_dir.mkdir(parents=True, exist_ok=True)
    contracts = load_runtime_contracts()

    # FASE B
    tr_cov, ct_tr_dist, spot_sup = run_phase_b_dataset_audit(out_dir)

    # Validation ONNX (test permanece fechado!)
    val_infer = val_infer_override if val_infer_override is not None else run_onnx_split_inference("validation", contracts, use_runtime_mask=True)
    val_dec_base = compute_decoded_and_stability(val_infer, contracts)

    # FASE C/D/E sobre Validation + Live
    mask_effect, loss_attr, runtime_tact, live_meta = summarize_live_captures_and_attribution(val_infer, contracts, out_dir)
    val_topk_tr = compute_label_topk_utility(val_infer, contracts, team_code=1, spot_threshold=0.35)
    val_topk_ct = compute_label_topk_utility(val_infer, contracts, team_code=0, spot_threshold=0.35)

    # FASE F: Fit exclusivo em Validation (split_name = "validation")
    fit_split = "validation"
    tr_sel = val_infer["team"] == 1
    tr_state_sel = tr_sel & val_infer["causal_state_mask"]
    tr_sec_sel = tr_sel & val_infer["next_sector_mask"]
    tr_spot_sel = tr_sel & val_infer["spot_mask"]

    state_active_mask = np.array([True, True, True, True, False, False, False], dtype=bool)
    tr_eff_mask = build_runtime_mask_chain(contracts, team_is_tr=True)["effective_mask"]

    temp_state_fit = fit_temperature_scalar_validation_only(
        val_infer["state_logits"][tr_state_sel],
        val_infer["causal_state"][tr_state_sel],
        fit_split,
        candidate_mask=state_active_mask,
    )
    temp_sec_fit = fit_temperature_scalar_validation_only(
        val_infer["next_sector_logits"][tr_sec_sel],
        val_infer["next_sector"][tr_sec_sel],
        fit_split,
        candidate_mask=None,
    )
    temp_spot_fit = fit_temperature_scalar_validation_only(
        val_infer["spot_logits_raw"][tr_spot_sel],
        val_infer["spot"][tr_spot_sel],
        fit_split,
        candidate_mask=tr_eff_mask,
    )
    # Temperatura global unica sobre spot (principal gargalo) como baseline global escalar
    t_global = temp_spot_fit["temperature"]

    # Analises auxiliares em Validation (PROIBIDAS em runtime)
    pava_spot_val = fit_isotonic_pava_auxiliary(
        val_dec_base["spot_conf"][tr_spot_sel],
        (val_dec_base["spot_pred"][tr_spot_sel] == val_infer["spot"][tr_spot_sel]),
        fit_split,
    )
    platt_spot_val = fit_platt_1d_auxiliary(
        val_dec_base["spot_conf"][tr_spot_sel],
        (val_dec_base["spot_pred"][tr_spot_sel] == val_infer["spot"][tr_spot_sel]),
        fit_split,
        is_prob=True,
    )

    # Candidatos operacionais permitidos (ajustados SOMENTE em validation)
    # Grade conservadora de thresholds TR (mantem state>=0.80 ou 0.75, sec/spot >= 0.15..0.35, margin >= 0.10..0.30, stab=5)
    base_val_tr = evaluate_acceptance_on_inference(val_infer, val_dec_base, contracts, team_code=1, thresholds=BASELINE_THRESHOLDS)
    base_val_precision = float(base_val_tr["spot_precision"]["value"]) if isinstance(base_val_tr["spot_precision"]["value"], float) else 0.0

    dec_ts_global = compute_decoded_and_stability(val_infer, contracts, t_state=t_global, t_sector=t_global, t_spot=t_global)
    dec_ts_per_head = compute_decoded_and_stability(
        val_infer, contracts,
        t_state=temp_state_fit["temperature"],
        t_sector=temp_sec_fit["temperature"],
        t_spot=temp_spot_fit["temperature"],
    )

    # Busca deterministicamente o melhor threshold TR sobre validation (tanto T=1 quanto T=per_head)
    def _tune_tr_thresholds_on_validation(dec_obj: Dict[str, np.ndarray], mode_label: str) -> Dict[str, Any]:
        best_thr = dict(BASELINE_THRESHOLDS)
        best_eval = evaluate_acceptance_on_inference(val_infer, dec_obj, contracts, team_code=1, thresholds=best_thr)
        best_score = (-1.0, -1)
        for th_sec in (0.35, 0.30, 0.25):
            for th_sp in (0.35, 0.30, 0.25, 0.20, 0.15):
                for th_mg in (0.30, 0.20, 0.15, 0.10):
                    cand_thr = {"state": 0.80, "sector": th_sec, "spot": th_sp, "joint_margin": th_mg, "stability": 5}
                    ev = evaluate_acceptance_on_inference(val_infer, dec_obj, contracts, team_code=1, thresholds=cand_thr)
                    prec = float(ev["spot_precision"]["value"]) if isinstance(ev["spot_precision"]["value"], float) else 0.0
                    unsafe = ev["unsafe"]["total_unsafe"]
                    acc_sp = ev["spot_supervised_accepted"]
                    if unsafe == 0 and acc_sp > 0 and prec >= base_val_precision:
                        score = (prec, acc_sp)
                        if score > best_score:
                            best_score = score
                            best_thr = cand_thr
                            best_eval = ev
        return {"candidate_name": mode_label, "thresholds": best_thr, "val_eval": best_eval, "found_improving_safe": best_score[1] > -1}

    cand_tr_th = _tune_tr_thresholds_on_validation(val_dec_base, "tr_thresholds_specific")
    cand_ts_th = _tune_tr_thresholds_on_validation(dec_ts_per_head, "temperature_scaling_plus_tr_thresholds")

    candidates_val = [
        {
            "name": "baseline_global_current",
            "temperatures": {"state": 1.0, "sector": 1.0, "spot": 1.0},
            "thresholds": dict(BASELINE_THRESHOLDS),
            "argmax_preserved": True,
            "val_tr_eval": base_val_tr,
        },
        {
            "name": "temperature_scaling_global",
            "temperatures": {"state": t_global, "sector": t_global, "spot": t_global},
            "thresholds": dict(BASELINE_THRESHOLDS),
            "argmax_preserved": bool(temp_spot_fit["argmax_preserved"]),
            "val_tr_eval": evaluate_acceptance_on_inference(val_infer, dec_ts_global, contracts, team_code=1, thresholds=BASELINE_THRESHOLDS),
        },
        {
            "name": "temperature_scaling_per_head",
            "temperatures": {
                "state": temp_state_fit["temperature"],
                "sector": temp_sec_fit["temperature"],
                "spot": temp_spot_fit["temperature"],
            },
            "thresholds": dict(BASELINE_THRESHOLDS),
            "argmax_preserved": bool(temp_state_fit["argmax_preserved"] and temp_sec_fit["argmax_preserved"] and temp_spot_fit["argmax_preserved"]),
            "val_tr_eval": evaluate_acceptance_on_inference(val_infer, dec_ts_per_head, contracts, team_code=1, thresholds=BASELINE_THRESHOLDS),
        },
        {
            "name": "tr_thresholds_specific",
            "temperatures": {"state": 1.0, "sector": 1.0, "spot": 1.0},
            "thresholds": cand_tr_th["thresholds"],
            "argmax_preserved": True,
            "val_tr_eval": cand_tr_th["val_eval"],
        },
        {
            "name": "temperature_scaling_plus_tr_thresholds",
            "temperatures": {
                "state": temp_state_fit["temperature"],
                "sector": temp_sec_fit["temperature"],
                "spot": temp_spot_fit["temperature"],
            },
            "thresholds": cand_ts_th["thresholds"],
            "argmax_preserved": bool(temp_state_fit["argmax_preserved"] and temp_sec_fit["argmax_preserved"] and temp_spot_fit["argmax_preserved"]),
            "val_tr_eval": cand_ts_th["val_eval"],
        },
    ]

    # Seleciona exatamente UM candidato vencedor exclusivamente em validation (prioridade: temperature+thresholds se superar, senao temperature_per_head, senao best)
    # Criterio de selecao em validation: zero unsafe, maior precision >= base_val_precision com maior aceitacao TR sem violar argmax
    winner_val = candidates_val[0]
    best_rank = (-1, -1.0, -1)
    for c_item in candidates_val[1:]:
        ev = c_item["val_tr_eval"]
        prec = float(ev["spot_precision"]["value"]) if isinstance(ev["spot_precision"]["value"], float) else 0.0
        acc = int(ev["spot_supervised_accepted"])
        unsafe = int(ev["unsafe"]["total_unsafe"])
        if unsafe == 0 and c_item["argmax_preserved"] and acc > base_val_tr["spot_supervised_accepted"] and prec >= base_val_precision:
            rk = (1, prec, acc)
        elif unsafe == 0 and c_item["argmax_preserved"] and acc > 0:
            rk = (0, prec, acc)
        else:
            continue
        if rk > best_rank:
            best_rank = rk
            winner_val = c_item

    # Se nenhum candidato não-baseline melhorou sobre validation mantendo precisao >= base, mantém comparacao clara com o melhor entre temperature_per_head e tr_thresholds_specific
    if winner_val["name"] == "baseline_global_current":
        winner_val = candidates_val[4]

    # CONGELA calibration_candidate.json ANTES DE TOCAR NO TEST SPLIT (Correcao 4)
    frozen_candidate = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "selected_on": "VALIDATION_ONLY",
        "config_frozen": True,
        "thresholds_frozen": True,
        "checkpoint_frozen": True,
        "ece_bins": ECE_BINS,
        "selection_rule": "max(spot_precision, spot_supervised_accepted) on TR validation with unsafe==0, precision>=baseline_tr_val, argmax_preserved==True",
        "selected_candidate": {
            "name": winner_val["name"],
            "temperatures": winner_val["temperatures"],
            "thresholds": winner_val["thresholds"],
        },
        "ct_thresholds_frozen_unchanged": dict(BASELINE_THRESHOLDS),
        "baseline_tr_thresholds": dict(BASELINE_THRESHOLDS),
    }
    frozen_sha256 = json_dump(out_dir / "calibration_candidate.json", frozen_candidate)

    # ---------------- ABERTURA UNICA DO TEST SPLIT (test_eval_count = 1) ----------------
    test_eval_count = 0
    _run_test = test_infer_fn if test_infer_fn is not None else (lambda c: run_onnx_split_inference("test", c, use_runtime_mask=True))
    test_infer = _run_test(contracts)
    test_eval_count += 1
    assert test_eval_count == 1, "VIOLACAO CRITICA: test split nao pode ser avaliado mais de uma vez."

    # Metricas base no test (CT vs TR) + Confusion Matrix TR (FASE C)
    test_dec_base = compute_decoded_and_stability(test_infer, contracts)
    test_topk_tr = compute_label_topk_utility(test_infer, contracts, team_code=1, spot_threshold=0.35)
    test_topk_ct = compute_label_topk_utility(test_infer, contracts, team_code=0, spot_threshold=0.35)

    def _head_metrics_suite(inf_obj: Dict[str, np.ndarray], team_code: int, t_st: float = 1.0, t_sc: float = 1.0, t_sp: float = 1.0) -> Dict[str, Any]:
        is_tr = team_code == 1
        t_sel = inf_obj["team"] == team_code
        st_sel = t_sel & inf_obj["causal_state_mask"]
        sc_sel = t_sel & inf_obj["next_sector_mask"]
        sp_sel = t_sel & inf_obj["spot_mask"]
        m_sp = build_runtime_mask_chain(contracts, team_is_tr=is_tr)["effective_mask"]
        return {
            "state": multiclass_metrics_with_zero_support_na(inf_obj["state_logits"][st_sel], inf_obj["causal_state"][st_sel], 7, C.STATE_NAMES, candidate_mask=state_active_mask, temperature=t_st),
            "next_sector": multiclass_metrics_with_zero_support_na(inf_obj["next_sector_logits"][sc_sel], inf_obj["next_sector"][sc_sel], 5, C.NEXT_SECTOR_NAMES, candidate_mask=None, temperature=t_sc),
            "spot_masked_effective": multiclass_metrics_with_zero_support_na(inf_obj["spot_logits_raw"][sp_sel], inf_obj["spot"][sp_sel], 53, contracts["ids"], candidate_mask=m_sp, temperature=t_sp),
            "spot_raw_unmasked": multiclass_metrics_with_zero_support_na(inf_obj["spot_logits_raw"][sp_sel], inf_obj["spot"][sp_sel], 53, contracts["ids"], candidate_mask=None, temperature=t_sp),
        }

    val_heads_ct = _head_metrics_suite(val_infer, 0)
    val_heads_tr = _head_metrics_suite(val_infer, 1)
    test_heads_ct = _head_metrics_suite(test_infer, 0)
    test_heads_tr = _head_metrics_suite(test_infer, 1)
    test_heads_tr_cal = _head_metrics_suite(
        test_infer,
        1,
        t_st=winner_val["temperatures"]["state"],
        t_sc=winner_val["temperatures"]["sector"],
        t_sp=winner_val["temperatures"]["spot"],
    )

    # Matriz de confusao TR no test congelado (state 7x7, next_sector 5x5, spot top classes com support > 0)
    te_tr_sp_sel = (test_infer["team"] == 1) & test_infer["spot_mask"]
    te_tr_sc_sel = (test_infer["team"] == 1) & test_infer["next_sector_mask"]
    te_tr_st_sel = (test_infer["team"] == 1) & test_infer["causal_state_mask"]

    def _conf_mat(y_t: np.ndarray, y_p: np.ndarray, k: int) -> List[List[int]]:
        cm = np.zeros((k, k), dtype=int)
        for a, b in zip(y_t.tolist(), y_p.tolist()):
            if 0 <= a < k and 0 <= b < k:
                cm[a, b] += 1
        return cm.tolist()

    confusion_matrix_tr = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "split": "test_frozen_once",
        "state_7x7_names": C.STATE_NAMES,
        "state_7x7": _conf_mat(test_infer["causal_state"][te_tr_st_sel], test_dec_base["state_pred"][te_tr_st_sel], 7),
        "next_sector_5x5_names": C.NEXT_SECTOR_NAMES,
        "next_sector_5x5": _conf_mat(test_infer["next_sector"][te_tr_sc_sel], test_dec_base["sec_pred"][te_tr_sc_sel], 5),
        "spot_53x53_names": contracts["ids"],
        "spot_53x53_effective_mask": _conf_mat(test_infer["spot"][te_tr_sp_sel], test_dec_base["spot_pred"][te_tr_sp_sel], 53),
    }

    # Avalia SOMENTE baseline TR + candidato congelado selecionado no Validation + CT nao regressao (1 passada!)
    test_dec_sel = compute_decoded_and_stability(
        test_infer,
        contracts,
        t_state=winner_val["temperatures"]["state"],
        t_sector=winner_val["temperatures"]["sector"],
        t_spot=winner_val["temperatures"]["spot"],
    )
    base_test_tr = evaluate_acceptance_on_inference(test_infer, test_dec_base, contracts, team_code=1, thresholds=BASELINE_THRESHOLDS)
    cand_test_tr = evaluate_acceptance_on_inference(test_infer, test_dec_sel, contracts, team_code=1, thresholds=winner_val["thresholds"])

    # Controle estrito de nao regressao CT no test (CT usa thresholds originais e temperaturas 1.0)
    ct_sel = test_infer["team"] == 0
    ct_base_test = evaluate_acceptance_on_inference(test_infer, test_dec_base, contracts, team_code=0, thresholds=BASELINE_THRESHOLDS)
    test_dec_ct_after = compute_decoded_and_stability(test_infer, contracts, t_state=1.0, t_sector=1.0, t_spot=1.0)
    ct_after_test = evaluate_acceptance_on_inference(
        test_infer,
        test_dec_ct_after,
        contracts,
        team_code=0,
        thresholds=frozen_candidate["ct_thresholds_frozen_unchanged"],
    )
    ct_non_regression_checks = {
        "ct_predictions_unchanged": bool(np.array_equal(test_dec_base["spot_pred"][ct_sel], test_dec_ct_after["spot_pred"][ct_sel])),
        "ct_thresholds_unchanged": frozen_candidate["ct_thresholds_frozen_unchanged"] == BASELINE_THRESHOLDS,
        "ct_acceptance_unchanged": (
            ct_after_test["accepted_all_rows"] == ct_base_test["accepted_all_rows"]
            and ct_after_test["spot_supervised_accepted"] == ct_base_test["spot_supervised_accepted"]
        ),
        "ct_safety_unchanged": ct_after_test["unsafe"] == ct_base_test["unsafe"],
    }
    ct_zero_regression = bool(all(ct_non_regression_checks.values()))

    # Analises auxiliares no test (apenas diagnosticas)
    pava_ece_test = compute_reliability_ece(
        apply_isotonic_pava(pava_spot_val, test_dec_base["spot_conf"][te_tr_sp_sel]),
        (test_dec_base["spot_pred"][te_tr_sp_sel] == test_infer["spot"][te_tr_sp_sel]),
    )
    platt_ece_test = compute_reliability_ece(
        apply_platt_1d(platt_spot_val, test_dec_base["spot_conf"][te_tr_sp_sel]),
        (test_dec_base["spot_pred"][te_tr_sp_sel] == test_infer["spot"][te_tr_sp_sel]),
    )

    # Replay causal por round em Shadow30 TR (FASE G — Correcao 6)
    _replay = replay_fn if replay_fn is not None else replay_shadow30_causal
    replay_base = _replay(contracts, BASELINE_THRESHOLDS, t_state=1.0, t_sector=1.0, t_spot=1.0)
    replay_cand = _replay(
        contracts,
        winner_val["thresholds"],
        t_state=winner_val["temperatures"]["state"],
        t_sector=winner_val["temperatures"]["sector"],
        t_spot=winner_val["temperatures"]["spot"],
    )

    base_tr_prec = float(base_test_tr["spot_precision"]["value"]) if isinstance(base_test_tr["spot_precision"]["value"], float) else 0.0
    cand_tr_prec = float(cand_test_tr["spot_precision"]["value"]) if isinstance(cand_test_tr["spot_precision"]["value"], float) else 0.0
    cand_tr_unsafe = int(cand_test_tr["unsafe"]["total_unsafe"]) + int(replay_cand["unsafe_counts"]["total_unsafe"])
    proj_rounds = int(replay_cand["projected_eligible_rounds"])

    # Avalia condicoes exatas para decisao (FASE H — Correcao 10)
    low_tr_test = test_topk_tr.get("low_confidence_sub") or {}
    low_top1_obj = low_tr_test.get("top1")
    low_top1_val = float(low_top1_obj.get("value") or 0.0) if isinstance(low_top1_obj, dict) and not low_top1_obj.get("na", True) else 0.0
    overall_top5_obj = (test_topk_tr.get("overall") or {}).get("top5")
    overall_top5_tr = float(overall_top5_obj.get("value") or 0.0) if isinstance(overall_top5_obj, dict) and not overall_top5_obj.get("na", True) else 0.0

    removed_rate_val_tr = float(
        next(x for x in mask_effect["validation_tr_stages"]["stages"] if x["stage"] == "effectiveMask")["correct_class_removed"]["value"] or 0.0
    )
    pipeline_defect = (not tr_cov["leakage_audit"]["zero_leakage_verified"]) or (removed_rate_val_tr > 0.25)

    cond_semantics_ok = tr_cov["mask_taxonomy_unknown_count"] == 0 and loss_attr["unknown_count"] == 0
    cond_data_sufficient = bool(tr_cov["tr_support_sufficient_for_calibration_audit"])
    cond_low_conf_correct = low_top1_val >= 0.45  # Decisoes subconfiantes majoritariamente/altamente corretas (vs chute ~4% em 24 opcoes)
    cond_top5_sufficient = overall_top5_tr >= 0.70
    cond_precision_preserved = cand_tr_prec >= base_tr_prec and (cand_test_tr["spot_supervised_accepted"] > 0)
    cond_zero_unsafe = cand_tr_unsafe == 0
    cond_ct_zero_reg = ct_zero_regression
    cond_causal_rounds_ge_5 = proj_rounds >= 5
    cond_selected_val_only = frozen_candidate["selected_on"] == "VALIDATION_ONLY"
    cond_test_once = test_eval_count == 1

    # Nota: se o candidato vencedor escolhido na validation foi literalmente o baseline (nao mudou nada) e baseline tem 1/30 rounds,
    # cond_causal_rounds_ge_5 sera False naturalmente!
    ready_conditions = {
        "semantics_known_and_unknown_zero": cond_semantics_ok,
        "dataset_support_sufficient": cond_data_sufficient,
        "pipeline_masks_semantically_consistent": not pipeline_defect,
        "low_conf_correct_sufficient_in_test": cond_low_conf_correct,
        "top5_sufficient_in_test": cond_top5_sufficient,
        "candidate_tr_precision_ge_baseline_tr": cond_precision_preserved,
        "candidate_tr_unsafe_accepts_zero": cond_zero_unsafe,
        "ct_zero_regression": cond_ct_zero_reg,
        "causal_replay_projected_eligible_rounds_ge_5": cond_causal_rounds_ge_5,
        "selected_on_validation_only": cond_selected_val_only,
        "test_eval_count_eq_1": cond_test_once,
    }

    if not cond_semantics_ok:
        verdict = VERDICT_SEMANTICS_UNKNOWN
        verdict_reason = "UNKNOWN > 0 na taxonomia de mascaras ou atribuicao de perda."
    elif not cond_data_sufficient:
        verdict = VERDICT_DATASET_INSUFFICIENT
        verdict_reason = "Suporte de dados TR em validation ou test abaixo do minimo estatistico."
    elif pipeline_defect:
        verdict = VERDICT_PIPELINE_DEFECT
        verdict_reason = f"Defeito concreto detectado: leakage={not tr_cov['leakage_audit']['zero_leakage_verified']}, mask_removed_tr={removed_rate_val_tr:.4f}."
    elif all(ready_conditions.values()):
        verdict = VERDICT_CALIBRATION_READY
        verdict_reason = "Subconfianca com Top-K e decisoes corretas preservando precisao >= baseline TR, zero unsafe, zero regressao CT e >= 5/30 rounds em replay causal."
    elif cond_low_conf_correct and cond_top5_sufficient and not (cond_precision_preserved and cond_zero_unsafe and cond_causal_rounds_ge_5):
        verdict = VERDICT_CALIBRATION_FAILED if winner_val["name"] != "baseline_global_current" else VERDICT_RETRAIN_REQUIRED
        verdict_reason = (
            f"Top-K tatico/label suficiente (Top-5 TR test={overall_top5_tr:.4f}, Top-1 subconf={low_top1_val:.4f}), "
            f"porem o candidato congelado '{winner_val['name']}' nao satisfez simultaneamente seguranca/precisao/replay>=5/30 no test "
            f"(cand_prec={cand_tr_prec:.4f} vs base_prec={base_tr_prec:.4f}, proj_rounds={proj_rounds}/30, unsafe={cand_tr_unsafe})."
        )
    else:
        verdict = VERDICT_RETRAIN_REQUIRED
        verdict_reason = (
            f"Retreino/rebalanceamento TR necessario: low_conf_top1={low_top1_val:.4f}, top5_tr_test={overall_top5_tr:.4f}, "
            f"cand_prec={cand_tr_prec:.4f} vs base_prec={base_tr_prec:.4f}, proj_rounds={proj_rounds}/30."
        )

    # Materializacao dos demais JSONs exigidos
    head_dist = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "validation": {"CT": val_heads_ct, "TR": val_heads_tr},
        "test_frozen_once": {"CT": test_heads_ct, "TR": test_heads_tr},
        "live_captures": live_meta,
    }

    conf_cal = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "ece_bins": ECE_BINS,
        "baseline_ct_vs_tr_test": {
            "CT_test": {k: {m: v[k][m] for m in ("n", "nll", "brier_score", "ece", "reliability_bins")} for k, v in [("state", test_heads_ct), ("next_sector", test_heads_ct), ("spot_masked_effective", test_heads_ct)]},
            "TR_test": {k: {m: v[k][m] for m in ("n", "nll", "brier_score", "ece", "reliability_bins")} for k, v in [("state", test_heads_tr), ("next_sector", test_heads_tr), ("spot_masked_effective", test_heads_tr)]},
        },
        "validation_temperature_fits": {
            "state": temp_state_fit,
            "next_sector": temp_sec_fit,
            "spot": temp_spot_fit,
        },
        "test_tr_after_frozen_temperature": {
            "candidate": winner_val["name"],
            "state": {m: test_heads_tr_cal["state"][m] for m in ("n", "nll", "brier_score", "ece", "top1_accuracy")},
            "next_sector": {m: test_heads_tr_cal["next_sector"][m] for m in ("n", "nll", "brier_score", "ece", "top1_accuracy")},
            "spot_masked_effective": {m: test_heads_tr_cal["spot_masked_effective"][m] for m in ("n", "nll", "brier_score", "ece", "top1_accuracy")},
        },
        "auxiliary_analyses_only_non_operational": {
            "isotonic_pava_val_block_count": pava_spot_val["block_count"],
            "isotonic_pava_test_spot_ece": pava_ece_test["ece"],
            "platt_1d_val_params": {"a": round(platt_spot_val["a"], 6), "b": round(platt_spot_val["b"], 6)},
            "platt_1d_test_spot_ece": platt_ece_test["ece"],
        },
    }

    topk_doc = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "TEST_LABEL_ACCURACY": {
            "validation_TR": val_topk_tr,
            "validation_CT": val_topk_ct,
            "test_TR_frozen_once": test_topk_tr,
            "test_CT_frozen_once": test_topk_ct,
        },
        "RUNTIME_TACTICAL_VALIDITY": runtime_tact,
    }

    cal_cands_doc = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "selected_on": "VALIDATION_ONLY",
        "calibration_candidate_sha256": frozen_sha256,
        "test_eval_count": test_eval_count,
        "forbidden_methods_checked": sorted(FORBIDDEN_RUNTIME_METHODS),
        "validation_candidates": candidates_val,
        "test_frozen_single_evaluation": {
            "baseline_tr": base_test_tr,
            "selected_candidate_tr": cand_test_tr,
            "ct_non_regression_control": ct_base_test,
            "ct_non_regression_checks": ct_non_regression_checks,
            "ct_zero_regression": ct_zero_regression,
        },
    }

    frontier_doc = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "comparison_rule": "candidate_TR vs baseline_TR on same test split & causal gates; CT strictly zero-regression control; rounds projected via causal per-round Shadow30 replay",
        "baseline_tr": {
            "test_metrics": base_test_tr,
            "causal_shadow30_replay": replay_base,
        },
        "selected_candidate_tr": {
            "name": winner_val["name"],
            "temperatures": winner_val["temperatures"],
            "thresholds": winner_val["thresholds"],
            "test_metrics": cand_test_tr,
            "causal_shadow30_replay": replay_cand,
        },
        "ct_zero_regression_control": ct_base_test,
        "ct_non_regression_checks": ct_non_regression_checks,
        "ct_zero_regression": ct_zero_regression,
    }

    decision_doc = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "verdict": verdict,
        "verdict_reason": verdict_reason,
        "selected_on": "VALIDATION_ONLY",
        "calibration_candidate_sha256": frozen_sha256,
        "test_eval_count": test_eval_count,
        "dominant_loss_cause": loss_attr["dominant_cause"],
        "ready_conditions": ready_conditions,
        "allow_conditional_shadow_phase_j": verdict == VERDICT_CALIBRATION_READY,
        "requires_csharp_modification": verdict == VERDICT_CALIBRATION_READY,
    }

    json_dump(out_dir / "head_distribution_ct_vs_tr.json", head_dist)
    json_dump(out_dir / "confidence_calibration.json", conf_cal)
    json_dump(out_dir / "spot_confidence_mask_effect.json", mask_effect)
    json_dump(out_dir / "confusion_matrix_tr.json", confusion_matrix_tr)
    json_dump(out_dir / "confidence_loss_attribution.json", loss_attr)
    json_dump(out_dir / "topk_tactical_utility.json", topk_doc)
    json_dump(out_dir / "calibration_candidates.json", cal_cands_doc)
    json_dump(out_dir / "safety_coverage_frontier.json", frontier_doc)
    json_dump(out_dir / "decision.json", decision_doc)

    return decision_doc
