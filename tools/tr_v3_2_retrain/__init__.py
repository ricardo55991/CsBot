"""Macrofase 2B.10.23: Retreino Positioning V3.2 TR (Selecao, Test, ONNX, Paridade e Shadow)."""

from __future__ import annotations

import os
from pathlib import Path

from tools.tr_v3_1_retrain import (
    CANDIDATE_ROOT,
    CANONICAL_ELIGIBILITY_THRESHOLDS,
    IMMUTABLE_CORE_FILES,
    REPO_ROOT,
    json_load,
    sha256_file,
    verify_protected_hashes,
    write_json_atomic,
)
from tools.tr_v3_2_dataset import (
    DATASET_VERSION_V32,
    NA_ROLE_EMBEDDING_IDX,
    REPO_V32_ART_DIR,
    SCHEMA_VERSION_V32,
    count_active_cs2_processes,
    resolve_v32_root,
    sha256_json_canonical,
    utc_now_iso,
)


MARCO = "2B.10.23"
DATASET_VERSION = DATASET_VERSION_V32
EXPECTED_DATASET_MANIFEST_SHA256 = "1f16969b3dd504278469016e19a0655de875609c797875d48996f73e01ff25a3"
EXPECTED_DLL_SHA256 = "0e1bfb2e3debc67df4c14f6a729717e34e353b397870d2319e4fc3e06af915b3"

REPO_V32_RETRAIN_DIR = CANDIDATE_ROOT / "tr_retrain_v3_2_candidate_v1"
BASE_PROTECTED_HASHES_JSON = CANDIDATE_ROOT / "tr_retrain_v3_1_candidate_v1" / "protected_hashes.json"
DLL_RELEASE_PATH = REPO_ROOT / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
V3_BASELINE_ONNX_PATH = REPO_ROOT / IMMUTABLE_CORE_FILES["onnx_v3_candidate"]

V3_2_ONNX_PATH = REPO_ROOT / "models" / "positioning" / "de_mirage_positioning_hybrid_v3_2_tr_candidate.onnx"
V3_2_ONNX_DATA_PATH = (
    REPO_ROOT / "models" / "positioning" / "positioning_transformer_hybrid_v3_2_tr_candidate.onnx.data"
)

SEEDS_V32 = (42101, 42102, 42103)

VERDICT_FAILED = "POSITIONING_V3_TR_RETRAIN_CANDIDATE_FAILED"
VERDICT_ONNX_PARITY_FAILED = "POSITIONING_V3_TR_ONNX_PARITY_FAILED"
VERDICT_SHADOW_REGRESSION = "POSITIONING_V3_TR_SHADOW_REGRESSION"
VERDICT_READY_FOR_CANARY = "POSITIONING_V3_2_TR_CANDIDATE_READY_FOR_CANARY"

DEFAULT_CORPUS_ROOT_F = r"F:\CsBot_Mirage_Pro_Corpus"


def resolve_v32_corpus_root(cli_root: str | Path | None = None) -> Path:
    raw = str(cli_root) if cli_root else os.environ.get("CSBOT_PRO_MIRAGE_CORPUS_ROOT", DEFAULT_CORPUS_ROOT_F)
    return Path(raw).resolve()


def resolve_v32_train_out_root(corpus_root: Path | None = None) -> Path:
    c_root = resolve_v32_corpus_root(corpus_root)
    out = c_root / "v3_2_training"
    out.mkdir(parents=True, exist_ok=True)
    return out


def to_portable_corpus_path(path: Path | str, corpus_root: Path | None = None) -> str:
    p = Path(path).resolve()
    try:
        return p.relative_to(REPO_ROOT.resolve()).as_posix()
    except ValueError:
        pass
    c_root = resolve_v32_corpus_root(corpus_root)
    try:
        rel = p.relative_to(c_root).as_posix()
        return f"${{CSBOT_PRO_MIRAGE_CORPUS_ROOT}}/{rel}" if rel != "." else "${CSBOT_PRO_MIRAGE_CORPUS_ROOT}"
    except ValueError:
        return p.as_posix()
