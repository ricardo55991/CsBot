"""
MARCO 2B.10.14 - Constantes, caminhos, mascaras e avaliadores compartilhados.
"""

from __future__ import annotations

import sys
from pathlib import Path
from typing import Any, Dict, List

import numpy as np
import torch

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_metrics_2b108 as M  # noqa: E402

MARCO_2B114 = "2B.10.14"

FULL_DS_DIR = C.REPO / "datasets" / "mirage_v2" / "positioning_v2_state_target_v2" / "full"
RUN_14_DIR = (
    C.REPO
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "causal_state_full_and_retrain_v1"
)

ACTIVE_STATE_INDICES = [0, 1, 2, 3]  # TRANSIT, CLEARANCE, STAGING, HOLD
UNSUPPORTED_STATE_INDICES = [4, 5, 6]  # OBJECTIVE, RETAKE, SAVE
ACTIVE_STATE_NAMES = [C.STATE_NAMES[i] for i in ACTIVE_STATE_INDICES]
UNSUPPORTED_STATE_NAMES = [C.STATE_NAMES[i] for i in UNSUPPORTED_STATE_INDICES]

# Mascara de candidatos para decoder e runtime futuro: somente 4 classes observaveis
CAUSAL_STATE_CANDIDATE_MASK = np.array([True, True, True, True, False, False, False], dtype=bool)
AUTHORITATIVE_CANARY_STATE_MASK = CAUSAL_STATE_CANDIDATE_MASK.copy()


def eval_state_logits_raw_and_masked(y_true: np.ndarray, logits: np.ndarray) -> Dict[str, Any]:
    """Avalia logits de 7 estados separando argmax bruto (raw) e decodificacao mascarada (CausalStateCandidateMask)."""
    n = int(logits.shape[0])
    probs = M.softmax(logits.astype(np.float64))
    raw_preds = np.argmax(logits, axis=1)

    masked_logits = logits.astype(np.float64).copy()
    masked_logits[:, ~CAUSAL_STATE_CANDIDATE_MASK] = -1e9
    masked_preds = np.argmax(masked_logits, axis=1)

    blk_masked = M.classification_block(y_true, masked_preds, masked_logits, 7, C.STATE_NAMES, with_calibration=True)
    raw_cnt = np.bincount(raw_preds, minlength=7)
    msk_cnt = np.bincount(masked_preds, minlength=7)

    raw_unsup_cnt = int(sum(raw_cnt[i] for i in UNSUPPORTED_STATE_INDICES))
    msk_unsup_cnt = int(sum(msk_cnt[i] for i in UNSUPPORTED_STATE_INDICES))
    mean_prob = probs.mean(axis=0) if n > 0 else np.zeros(7, dtype=np.float64)

    unsupported_audit = {
        C.STATE_NAMES[i]: {
            "raw_prediction_count": int(raw_cnt[i]),
            "masked_prediction_count": int(msk_cnt[i]),
            "mean_probability_mass": float(mean_prob[i]),
            "support": 0,
            "status": "N/A",
        }
        for i in UNSUPPORTED_STATE_INDICES
    }

    mf1_obj = blk_masked["macro_f1"]
    return {
        "n_samples": n,
        "macro_f1": float(mf1_obj["value"]) if mf1_obj["value"] is not None else 0.0,
        "macro_f1_detail": mf1_obj,
        "balanced_accuracy": float(blk_masked["balanced_accuracy"]) if blk_masked["balanced_accuracy"] is not None else 0.0,
        "accuracy": float(blk_masked["micro_f1"]) if blk_masked["micro_f1"] is not None else 0.0,
        "ece": float(blk_masked["calibration"]["ece"]) if blk_masked.get("calibration") else None,
        "brier": blk_masked.get("brier"),
        "predicted_classes_count": int((msk_cnt > 0).sum()),
        "predicted_counts": {C.STATE_NAMES[i]: int(msk_cnt[i]) for i in range(7)},
        "raw_predicted_counts": {C.STATE_NAMES[i]: int(raw_cnt[i]) for i in range(7)},
        "transit_share": float(msk_cnt[0] / max(1, n)),
        "raw_unsupported_state_prediction_rate": float(raw_unsup_cnt / max(1, n)),
        "masked_decoded_unsupported_state_prediction_rate": float(msk_unsup_cnt / max(1, n)),
        "unsupported_classes_audit": unsupported_audit,
        "per_class": blk_masked["per_class"],
        "confusion_matrix": blk_masked["confusion_matrix"],
    }


def collect_protected_hashes_2b1014() -> Dict[str, Any]:
    import build_causal_state_pilot_2b1013 as B13  # noqa: E402

    prot = B13.collect_protected_hashes()
    pilot_pq = B13.PILOT_DS_DIR / "pilot_causal_state_v2.parquet"
    prot["marco"] = MARCO_2B114
    prot["causal_pilot_parquet"] = (
        {"path": C.rel(pilot_pq), "sha256": C.sha256_file(pilot_pq)} if pilot_pq.exists() else None
    )
    prot["previous_v3_attempts"] = {
        "retrain_offline_v1": (C.RUN_DIR / "macrophase_state.json").exists(),
        "state_balance_v1": (C.RUN_DIR.parent / "state_balance_v1" / "findings.json").exists(),
        "state_balance_v2": (C.RUN_DIR.parent / "state_balance_v2" / "gate_evaluation.json").exists(),
        "state_diagnostics_v1": (C.RUN_DIR.parent / "state_diagnostics_v1" / "reproduction_check.json").exists(),
        "state_diagnostics_v2": (C.RUN_DIR.parent / "state_diagnostics_v2" / "root_cause_ranking.json").exists(),
        "state_observability_v1": (C.RUN_DIR.parent / "state_observability_v1" / "state_label_provenance.json").exists(),
        "causal_state_target_v2_pilot": (B13.PILOT_OUT_DIR / "findings.json").exists(),
    }
    return prot
