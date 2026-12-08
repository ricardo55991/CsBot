"""Macrofase 2B.10.22: Dataset TR V3.2 Unificado (semantica causal, features consistentes e prontidao)."""

from __future__ import annotations

import hashlib
import json
import os
import subprocess
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

from tools.tr_v3_1_retrain import (
    CANDIDATE_ROOT,
    HISTORICAL_DELIVERABLES,
    IMMUTABLE_CORE_FILES,
    REPO_ROOT,
    compute_protected_hashes,
    json_load,
    resolve_corpus_root,
    sha256_file,
    verify_protected_hashes,
    write_json_atomic,
)

MARCO = "2B.10.22"
DATASET_VERSION_V32 = "professional_internal_tr_v3_2_unified_v1"
SCHEMA_VERSION_V32 = "tr_v3_2_unified_schema_v1.0.0"
LABEL_CONTRACT_VERSION_V32 = "causal_tr_v3_2_current_spot_contract_v1"
MASK_CONTRACT_VERSION_V32 = "tr_v3_2_separated_masks_v1"

PORTABLE_ENV_VAR = "CSBOT_TR_V32_DATASET_ROOT"
DEFAULT_V32_ROOT = r"F:\CsBot_Mirage_Pro_Corpus\dataset_v3_2_unified"
INTERNAL_CACHE_DIR = Path(r"F:\CS2_MLMove_Pipeline\derived\v3_frame_cache_2b108")
INTERNAL_LABELS_DIR = (
    REPO_ROOT / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate" / "retrain_offline_v1" / "labels"
)
REPO_V32_ART_DIR = CANDIDATE_ROOT / "tr_v3_2_unified_dataset_v1"

RETIRED_OLD_TEST_MARCO = "2B.10.21B"
MAX_ROUND_SLOTS_V32 = 16
PADDING_SLOT_ID = -1
NA_ROLE_EMBEDDING_IDX = 10

HISTORICAL_DELIVERABLES_EXTENDED: dict[str, str] = {
    **HISTORICAL_DELIVERABLES,
    "2B.10.21B": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_retrain_v3_1_candidate_v1/deliverable_evidence.json",
    "2B.10.21C": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_v3_1_comparability_audit_v1/deliverable_evidence.json",
}

ALL_PROTECTED_FILES_V32: dict[str, str] = {
    **IMMUTABLE_CORE_FILES,
    "dll_release": "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll",
    "test_result_2b1021b": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_retrain_v3_1_candidate_v1/test_result.json",
    "frozen_candidate_2b1021b": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_retrain_v3_1_candidate_v1/frozen_candidate.json",
    "decision_2b1021c": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_v3_1_comparability_audit_v1/decision.json",
}

V32_DELIVERABLE_FILENAMES = (
    "input_snapshot.json",
    "protected_hashes.json",
    "source_dataset_inventory.json",
    "unified_feature_contract.json",
    "feature_parity_audit.json",
    "unified_causal_state_contract.json",
    "state_relabel_audit.json",
    "unified_spot_contract.json",
    "internal_spot_relabel_audit.json",
    "professional_spot_parity_audit.json",
    "unified_role_contract.json",
    "role_relabel_audit.json",
    "unified_slot_identity_contract.json",
    "slot_collision_repair_audit.json",
    "unified_mask_contract.json",
    "mask_parity_audit.json",
    "internal_v32_relabel_manifest.json",
    "legacy_exclusion_manifest.json",
    "cross_source_match_dedup_audit.json",
    "professional_v32_conversion_manifest.json",
    "internal_professional_parity_audit.json",
    "split_manifest_v32.json",
    "split_leakage_audit.json",
    "audit_holdout_manifest_v32.json",
    "frozen_dataset_manifest_v32.json",
    "shard_inventory_v32.json",
    "dataset_statistics_v32.json",
    "dataset_balance_audit_v32.json",
    "class_support_v32.json",
    "source_balance_v32.json",
    "smoke_train_v32_diagnostic.json",
    "targeted_test_result.json",
    "findings.json",
    "decision.json",
    "deliverable_evidence.json",
    "tr_v3_2_unified_dataset_final_report.md",
)


def utc_now_iso() -> str:
    return datetime.now(timezone.utc).isoformat()


def resolve_v32_root(cli_root: str | Path | None = None) -> Path:
    raw = str(cli_root) if cli_root else os.environ.get(PORTABLE_ENV_VAR, DEFAULT_V32_ROOT)
    return Path(raw).resolve()


def to_portable_v32_path(
    path: Path | str,
    *,
    v32_root: Path | None = None,
    corpus_root: Path | None = None,
    repo_root: Path | None = None,
) -> str:
    p = Path(path).resolve()
    r_root = (repo_root or REPO_ROOT).resolve()
    try:
        return p.relative_to(r_root).as_posix()
    except ValueError:
        pass
    if v32_root is not None:
        v_root = v32_root.resolve()
        try:
            rel_v = p.relative_to(v_root).as_posix()
            return f"${{{PORTABLE_ENV_VAR}}}/{rel_v}" if rel_v != "." else f"${{{PORTABLE_ENV_VAR}}}"
        except ValueError:
            pass
    if corpus_root is not None:
        c_root = corpus_root.resolve()
        try:
            rel_c = p.relative_to(c_root).as_posix()
            return f"${{CSBOT_PRO_MIRAGE_CORPUS_ROOT}}/{rel_c}" if rel_c != "." else "${CSBOT_PRO_MIRAGE_CORPUS_ROOT}"
        except ValueError:
            pass
    return p.as_posix()


def count_active_cs2_processes() -> int:
    try:
        res = subprocess.run(
            ["tasklist", "/FI", "IMAGENAME eq cs2.exe", "/NH"],
            capture_output=True,
            text=True,
            check=False,
            timeout=5,
        )
        return sum(1 for ln in res.stdout.splitlines() if "cs2.exe" in ln.lower())
    except Exception:
        return 0


def ensure_v32_directory_layout(v32_root: Path) -> dict[str, Path]:
    subdirs = (
        "source_inventory",
        "reprocessed_internal",
        "reprocessed_professional",
        "unified_shards",
        "train",
        "validation",
        "test",
        "audit_holdout",
        "manifests",
        "schemas",
        "reports",
        "temp",
    )
    out: dict[str, Path] = {"root": v32_root}
    v32_root.mkdir(parents=True, exist_ok=True)
    for sd in subdirs:
        p = v32_root / sd
        p.mkdir(parents=True, exist_ok=True)
        out[sd] = p
    return out


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def sha256_json_canonical(payload: Any) -> str:
    return sha256_bytes(json.dumps(payload, sort_keys=True, ensure_ascii=False).encode("utf-8"))
