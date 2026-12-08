"""
MARCO 2B.10.10 - Modulo base: diretorio state_balance_v2, BalanceStrategy e guardas fail-closed.
"""

from __future__ import annotations

import sys
from pathlib import Path
from typing import Any, Dict, List, Optional

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_state_balance_common_2b109 as S9  # noqa: E402

MARCO_2B110 = "2B.10.10"
SB2_DIR = (
    C.REPO
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "state_balance_v2"
)

# Constantes congeladas da Fase 3 e Fase 5
MIN_TARGET_MASS_SHARE = 0.05
MAX_TARGET_MASS_SHARE = 0.45
MAX_MASS_RATIO = 9.0
MAX_OBSERVED_MASS_SHARE = 0.60
MIN_OBSERVED_MASS_SHARE = 0.01

GATE_MIN_STATE_MACRO_F1 = 0.2106
GATE_MIN_PREDICTED_CLASSES = 4
GATE_MIN_TRANSIT_SHARE = 0.05
GATE_MAX_TRANSIT_SHARE = 0.75
GATE_MAX_CLASS_PRED_SHARE = 0.85
GATE_MIN_SECTOR_MACRO_F1 = 0.1430
GATE_MIN_SPOT_MRR = 0.3000
GATE_MIN_SPOT_TOP1 = 0.1400

V2_BASELINE_STATE_F1 = 0.2306
V2_BASELINE_SECTOR_F1 = 0.1630


class BalanceInvariantError(ValueError):
    """Erro de invariante de balanceamento (fail-closed)."""


def validate_balance_strategy(
    variant: str,
    sampling_strategy: str,
    sampled_counts: np.ndarray,
    weight_source_distribution: str,
    raw_weights: np.ndarray,
    normalized_weights: np.ndarray,
    allow_double_correction: bool = False,
    weight_application_count: int = 1,
    normalization_count: int = 1,
) -> Dict[str, Any]:
    """Valida invariante unico de balanceamento e retorna o registro estruturado."""
    if sampled_counts.shape != (7,) or raw_weights.shape != (7,) or normalized_weights.shape != (7,):
        raise BalanceInvariantError(f"{variant}: vetor de classes desalinhado (esperado 7)")

    if weight_application_count != 1:
        raise BalanceInvariantError(f"{variant}: aplicacao de class weight != 1 ({weight_application_count})")
    if normalization_count != 1:
        raise BalanceInvariantError(f"{variant}: normalizacao aplicada != 1 ({normalization_count})")

    if not np.all(np.isfinite(raw_weights)) or not np.all(np.isfinite(normalized_weights)):
        raise BalanceInvariantError(f"{variant}: NaN ou Infinity detectado nos pesos")

    # Proibe combinacao silenciosa de sampler enriquecido com pesos da distribuicao natural
    if (
        sampling_strategy == "ENRICHED"
        and weight_source_distribution == "NATURAL_TRAIN"
        and not allow_double_correction
    ):
        raise BalanceInvariantError(
            f"{variant}: sampler enriquecido combinado com pesos derivados da distribuicao natural sem autorizacao"
        )

    save_idx = C.STATE_MAP["SAVE"]
    if sampled_counts[save_idx] != 0:
        raise BalanceInvariantError(f"{variant}: SAVE deve ter support 0")
    if raw_weights[save_idx] != 0.0 or normalized_weights[save_idx] != 0.0:
        raise BalanceInvariantError(f"{variant}: SAVE com support 0 deve ter peso 0.0")

    active = sampled_counts > 0
    if not active.any():
        raise BalanceInvariantError(f"{variant}: nenhuma classe ativa amostrada")
    if np.any(normalized_weights[active] <= 0.0):
        raise BalanceInvariantError(f"{variant}: peso zero ou negativo acidental em classe ativa")

    tot_sampled = float(sampled_counts.sum())
    sampled_share = sampled_counts / tot_sampled
    weighted_mean = float(np.sum(sampled_share[active] * normalized_weights[active]))
    if abs(weighted_mean - 1.0) > 1e-4:
        raise BalanceInvariantError(
            f"{variant}: sum(sampled_share * normalized_weight) = {weighted_mean:.6f} != 1.0"
        )

    eff_mass = sampled_counts * normalized_weights
    tot_mass = float(eff_mass.sum())
    if not np.isfinite(tot_mass) or tot_mass <= 0.0:
        raise BalanceInvariantError(f"{variant}: massa efetiva total invalida")
    eff_share = eff_mass / tot_mass

    active_sh = eff_share[active]
    min_sh = float(active_sh.min())
    max_sh = float(active_sh.max())
    ratio = float(max_sh / min_sh) if min_sh > 0 else float("inf")

    precheck_reasons: List[str] = []
    if min_sh < MIN_TARGET_MASS_SHARE:
        precheck_reasons.append(f"min_mass_share={min_sh:.6f} < {MIN_TARGET_MASS_SHARE}")
    if max_sh > MAX_TARGET_MASS_SHARE:
        precheck_reasons.append(f"max_mass_share={max_sh:.6f} > {MAX_TARGET_MASS_SHARE}")
    if ratio > MAX_MASS_RATIO:
        precheck_reasons.append(f"max_min_ratio={ratio:.4f} > {MAX_MASS_RATIO}")

    precheck_status = "PRECHECK_APPROVED" if not precheck_reasons else "PRECHECK_REJECTED"

    return {
        "variant": variant,
        "sampling_strategy": sampling_strategy,
        "weight_source_distribution": weight_source_distribution,
        "sampled_class_distribution": {
            C.STATE_NAMES[i]: {"count": int(sampled_counts[i]), "share": float(sampled_share[i])}
            for i in range(7)
        },
        "raw_class_weights": {C.STATE_NAMES[i]: float(raw_weights[i]) for i in range(7)},
        "normalized_class_weights": {C.STATE_NAMES[i]: float(normalized_weights[i]) for i in range(7)},
        "weights_vector": [float(x) for x in normalized_weights],
        "weighted_mean_check": weighted_mean,
        "expected_effective_mass": {
            C.STATE_NAMES[i]: {
                "mass": float(eff_mass[i]),
                "share": float(eff_share[i]),
                "status": "N/A" if i == save_idx else "ACTIVE",
            }
            for i in range(7)
        },
        "min_active_mass_share": min_sh,
        "max_active_mass_share": max_sh,
        "max_min_mass_ratio": ratio,
        "precheck_status": precheck_status,
        "precheck_rejection_reasons": precheck_reasons,
    }


def sb2_ledger() -> C.Ledger:
    return C.Ledger(SB2_DIR / "pipeline_decisions.jsonl")


def sb2_state() -> C.State:
    return C.State(SB2_DIR / "macrophase_state.json")
