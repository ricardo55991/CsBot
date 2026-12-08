"""
MARCO 2B.10.9 - Base comum para reparacao da head de estado e retomada condicional.
Reutiliza constantes, catalogo, masks e utilidades de `v3_common_2b108.py`.
"""

from __future__ import annotations

import sys
from pathlib import Path
from typing import Any, Dict

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402

MARCO_2B109 = "2B.10.9"
RETRAIN_DIR = C.RUN_DIR
SB_DIR = (
    C.REPO
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "state_balance_v1"
)

STATE_SMOKE_DIR_NAMES = {
    "S0": "s0_current_weights",
    "S1": "s1_inverse_sqrt",
    "S2": "s2_effective_mass",
    "S3": "s3_focal_inverse_sqrt",
}

GATE_MIN_STATE_MACRO_F1 = 0.2106
GATE_MIN_SECTOR_MACRO_F1 = 0.1430
GATE_MAX_TRANSIT_SHARE = 0.90
GATE_MIN_PREDICTED_CLASSES = 3
SPOT_MATERIAL_REGRESSION_PP = 2.0


def sb_ledger() -> C.Ledger:
    return C.Ledger(SB_DIR / "pipeline_decisions.jsonl")


def sb_state() -> C.State:
    return C.State(SB_DIR / "macrophase_state.json")


def collect_protected_hashes() -> Dict[str, Any]:
    """Calcula hashes SHA-256 reais no disco de V2, catalogo e todos os 37 shards."""
    contract = C.json_load(RETRAIN_DIR / "dataset_contract.json")
    shards = []
    for s in contract["shards"]:
        p = C.REPO / s["path"]
        sha = C.sha256_file(p)
        if sha != s["sha256"]:
            raise SystemExit(f"ABORT: hash divergente em shard protegido {s['path']}")
        shards.append({"path": s["path"], "sha256": sha, "rows": s["rows"]})

    v2_onnx = C.sha256_file(C.ONNX_V2)
    v2_data = C.sha256_file(C.ONNX_V2_DATA)
    if v2_onnx != C.ONNX_V2_SHA256 or v2_data != C.ONNX_V2_DATA_SHA256:
        raise SystemExit("ABORT: ONNX V2 alterado")

    return {
        "artifact": "protected_hashes",
        "marco": MARCO_2B109,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "v2_onnx": {"path": C.rel(C.ONNX_V2), "sha256": v2_onnx, "matches_expected": True},
        "v2_onnx_data": {"path": C.rel(C.ONNX_V2_DATA), "sha256": v2_data, "matches_expected": True},
        "catalog": {"path": C.rel(C.CATALOG_PATH), "sha256": C.sha256_file(C.CATALOG_PATH)},
        "dataset_shard_count": len(shards),
        "dataset_shards": shards,
    }
