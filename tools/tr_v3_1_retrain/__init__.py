"""Macrofase 2B.10.21B: Auditoria final do corpus profissional e retreino Positioning V3.1 TR."""

from __future__ import annotations

import hashlib
import json
import os
import shutil
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

MARCO = "2B.10.21B"
DATASET_VERSION = "professional_tr_corpus_v3_1_v1"
DEFAULT_CORPUS_ROOT = r"D:\CsBot_Mirage_Pro_Corpus"
REPO_ROOT = Path(__file__).resolve().parents[2]
CANDIDATE_ROOT = REPO_ROOT / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate"
REPO_ARTIFACT_DIR = CANDIDATE_ROOT / "tr_retrain_v3_1_candidate_v1"
PRO_CORPUS_REPORT_DIR = CANDIDATE_ROOT / "tr_professional_corpus_v1"

V3_1_ONNX_PATH = REPO_ROOT / "models" / "positioning" / "de_mirage_positioning_hybrid_v3_1_tr_candidate.onnx"
V3_1_ONNX_DATA_PATH = (
    REPO_ROOT / "models" / "positioning" / "positioning_transformer_hybrid_v3_1_tr_candidate.onnx.data"
)

BASELINE_TR_THRESHOLDS_VAL = {
    "spot_top1": 0.223418,
    "spot_top5": 0.613431,
    "spot_macro_f1": 0.025902,
    "sector_macro_f1": 0.161167,
    "projected_eligible_rounds_min": 5,
    "projected_eligible_rounds_den": 30,
    "unsafe_accepts_max": 0,
}

CANONICAL_ELIGIBILITY_THRESHOLDS = {
    "state": 0.80,
    "sector": 0.35,
    "spot": 0.35,
    "joint_margin": 0.30,
    "stability": 5,
}

REPO_ARTIFACT_FILENAMES = (
    "input_snapshot.json",
    "protected_hashes.json",
    "corpus_overlap_reconciliation.json",
    "corpus_split_lock_final.json",
    "audit_holdout_decision.json",
    "spot_supervision_quality_audit.json",
    "frozen_dataset_manifest.json",
    "dataset_composition_manifest.json",
    "ablation_results.json",
    "training_runs.json",
    "validation_selection.json",
    "frozen_candidate.json",
    "test_result.json",
    "onnx_export_manifest.json",
    "pytorch_onnx_parity.json",
    "offline_comparison.json",
    "targeted_test_result.json",
    "shadow3_verification.json",
    "shadow30_verification.json",
    "findings.json",
    "deliverable_evidence.json",
    "tr_retrain_v3_1_candidate_final_report.md",
)

BINDING_GATE_ARTIFACT_FILENAMES = (
    "training_binding_probe.json",
    "device_audit.json",
    "parameter_update_probe.json",
    "checkpoint_binding_audit.json",
    "metrics_cache_audit.json",
    "fixed_batch_overfit.json",
    "label_mask_index_audit.json",
    "prediction_collapse_audit.json",
    "loss_semantics_audit.json",
    "repair_cycle_1.json",
    "repair_cycle_2.json",
    "ablation_invalidation.json",
    "training_resume_decision.json",
)

IMMUTABLE_CORE_FILES: dict[str, str] = {
    "onnx_v3_candidate": "models/positioning/de_mirage_positioning_hybrid_v3_candidate.onnx",
    "onnx_v3_candidate_data": "models/positioning/positioning_transformer_hybrid_v3_candidate.onnx.data",
    "onnx_v2": "models/positioning/de_mirage_positioning_hybrid_v2.onnx",
    "onnx_v2_data": "models/positioning/positioning_transformer_hybrid_v2.onnx.data",
    "onnx_v1_candidate": "models/positioning/de_mirage_positioning_hybrid_v1_candidate.onnx",
    "map_profile_de_mirage": "src/CsBotManager/MapProfiles/de_mirage.json",
    "nav_graph_de_mirage": "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json",
    "original_canonical_splits": "datasets/mirage_v2/canonical_temporal_splits_v1.json",
    "original_train_split_v2": "datasets/mirage_v2/train_split_v2.json",
    "original_validation_split_v2": "datasets/mirage_v2/validation_split_v2.json",
    "original_test_split_v2": "datasets/mirage_v2/test_split_v2.json",
    "original_dataset_manifest_v2": "datasets/mirage_v2/dataset_manifest_v2.json",
    "original_demo_inventory_v2": "datasets/mirage_v2/manifests/demo_inventory_v2.json",
    "original_spot_catalog_v3": "datasets/mirage_v2/contracts/mirage_spot_catalog_v3.json",
    "causal_train_parquet": "datasets/mirage_v2/positioning_v2_state_target_v2/full/train_causal_state_v2.parquet",
    "causal_validation_parquet": "datasets/mirage_v2/positioning_v2_state_target_v2/full/validation_causal_state_v2.parquet",
    "causal_test_parquet": "datasets/mirage_v2/positioning_v2_state_target_v2/full/test_causal_state_v2.parquet",
    "labels_train_npz": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/retrain_offline_v1/labels/labels_train.npz",
    "labels_validation_npz": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/retrain_offline_v1/labels/labels_validation.npz",
    "labels_test_npz": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/retrain_offline_v1/labels/labels_test.npz",
}

HISTORICAL_DELIVERABLES: dict[str, str] = {
    "2B.10.17.10": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_extended_canary30_v1/deliverable_evidence.json",
    "2B.10.18": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_single_preflight_v1/deliverable_evidence.json",
    "2B.10.18.1": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_single_same_area_fix_v1/deliverable_evidence.json",
    "2B.10.18.2": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_single_extended_shadow30_v1/deliverable_evidence.json",
    "2B.10.19": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_single_authority_v1/deliverable_evidence.json",
    "2B.10.19.1": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_single_authority_telemetry_fix_v1/deliverable_evidence.json",
    "2B.10.19.2": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_single_shadow_authority_parity_v1/deliverable_evidence.json",
    "2B.10.20": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_confidence_calibration_v1/deliverable_evidence.json",
    "2B.10.21A": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_professional_corpus_v1/deliverable_evidence.json",
}


def utc_now_iso() -> str:
    return datetime.now(timezone.utc).isoformat()


def resolve_corpus_root(cli_root: str | Path | None = None) -> Path:
    raw = str(cli_root) if cli_root else os.environ.get("CSBOT_PRO_MIRAGE_CORPUS_ROOT", DEFAULT_CORPUS_ROOT)
    return Path(raw).resolve()


def sha256_file(path: Path | str, chunk_size: int = 8 * 1024 * 1024) -> str:
    p = Path(path)
    h = hashlib.sha256()
    with p.open("rb") as f:
        while True:
            chunk = f.read(chunk_size)
            if not chunk:
                break
            h.update(chunk)
    return h.hexdigest()


def json_load(path: Path | str) -> Any:
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def write_json_atomic(path: Path | str, payload: Any) -> str:
    p = Path(path)
    p.parent.mkdir(parents=True, exist_ok=True)
    tmp = p.with_name(f"{p.name}.tmp.{os.getpid()}")
    text = json.dumps(payload, indent=2, ensure_ascii=False) + "\n"
    with tmp.open("w", encoding="utf-8", newline="\n") as f:
        f.write(text)
        f.flush()
        os.fsync(f.fileno())
    os.replace(tmp, p)
    return sha256_file(p)


def to_portable_path(path: Path | str, corpus_root: Path | None = None, repo_root: Path | None = None) -> str:
    p = Path(path).resolve()
    r_root = (repo_root or REPO_ROOT).resolve()
    try:
        return p.relative_to(r_root).as_posix()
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


def check_storage_free(corpus_root: Path) -> dict[str, Any]:
    usage = shutil.disk_usage(corpus_root if corpus_root.exists() else Path(corpus_root.anchor))
    return {
        "drive": corpus_root.drive.upper() or "LOCAL",
        "total_bytes": int(usage.total),
        "used_bytes": int(usage.used),
        "free_bytes": int(usage.free),
        "free_gb": round(usage.free / (1024.0 ** 3), 3),
    }


def compute_protected_hashes(repo_root: Path | None = None) -> dict[str, Any]:
    r_root = (repo_root or REPO_ROOT).resolve()
    files = dict(IMMUTABLE_CORE_FILES)
    shard_dir = r_root / "datasets" / "mirage_v2" / "positioning_v2_spot_target_v2" / "full"
    if shard_dir.exists():
        for sp in sorted(shard_dir.glob("shard_*.parquet")):
            files[f"spot_target_v2_{sp.stem}"] = sp.relative_to(r_root).as_posix()

    core_rec: dict[str, Any] = {}
    missing_core: list[str] = []
    for k, rel in sorted(files.items()):
        p = r_root / rel
        if p.exists():
            core_rec[k] = {"path": rel, "exists": True, "size_bytes": int(p.stat().st_size), "sha256": sha256_file(p)}
        else:
            missing_core.append(k)
            core_rec[k] = {"path": rel, "exists": False, "size_bytes": 0, "sha256": None}

    hist_rec: dict[str, Any] = {}
    missing_hist: list[str] = []
    for marco, rel in sorted(HISTORICAL_DELIVERABLES.items()):
        p = r_root / rel
        if p.exists():
            hist_rec[marco] = {"path": rel, "exists": True, "size_bytes": int(p.stat().st_size), "sha256": sha256_file(p)}
        else:
            missing_hist.append(marco)
            hist_rec[marco] = {"path": rel, "exists": False, "size_bytes": 0, "sha256": None}

    dll_rel = "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
    dll_p = r_root / dll_rel
    dll_info = {
        "path": dll_rel,
        "exists": dll_p.exists(),
        "size_bytes": int(dll_p.stat().st_size) if dll_p.exists() else 0,
        "sha256": sha256_file(dll_p) if dll_p.exists() else None,
        "note": "Baseline DLL pré-FASE O (Shadow sidecar C# opt-in e restrito a Shadow sem autoridade).",
    }

    all_ok = (len(missing_core) == 0) and (len(missing_hist) == 0)
    return {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "core_artifacts": core_rec,
        "historical_deliverables": hist_rec,
        "pre_phase_o_dll_reference": dll_info,
        "missing_core": missing_core,
        "missing_historical": missing_hist,
        "all_present": all_ok,
        "all_intact": all_ok,
    }


def verify_protected_hashes(protected_json_path: Path, repo_root: Path | None = None) -> dict[str, Any]:
    r_root = (repo_root or REPO_ROOT).resolve()
    baseline = json_load(protected_json_path)
    mismatches: list[dict[str, Any]] = []
    checked = 0
    for section in ("core_artifacts", "historical_deliverables"):
        for key, rec in baseline.get(section, {}).items():
            checked += 1
            p = r_root / rec["path"]
            if not rec.get("exists"):
                continue
            if not p.exists():
                mismatches.append({"section": section, "key": key, "path": rec["path"], "reason": "MISSING"})
                continue
            actual = sha256_file(p)
            if actual != rec.get("sha256"):
                mismatches.append(
                    {
                        "section": section,
                        "key": key,
                        "path": rec["path"],
                        "expected_sha256": rec.get("sha256"),
                        "actual_sha256": actual,
                        "reason": "SHA256_MISMATCH",
                    }
                )
    return {
        "checked_count": checked,
        "mismatches": mismatches,
        "all_intact": len(mismatches) == 0,
        "verified_at_utc": utc_now_iso(),
    }
