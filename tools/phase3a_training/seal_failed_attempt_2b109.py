"""
MARCO 2B.10.9 - Passo 1: Interromper/selar a tentativa V3 anterior e inicializar state_balance_v1.

Nao apaga nem sobrescreve nenhum arquivo da tentativa anterior (seed 42028).
"""

from __future__ import annotations

import json
import sys
from pathlib import Path
from typing import Any, Dict, List

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_state_balance_common_2b109 as S  # noqa: E402


def _file_info(path: Path) -> Dict[str, Any]:
    if not path.exists():
        raise SystemExit(f"ABORT: artefato obrigatorio da tentativa anterior ausente: {C.rel(path)}")
    return {
        "path": C.rel(path),
        "sha256": C.sha256_file(path),
        "bytes": path.stat().st_size,
    }


def main() -> int:
    S.SB_DIR.mkdir(parents=True, exist_ok=True)
    seed_dir = S.RETRAIN_DIR / "seed_42028"

    preserved = {
        "best_checkpoint": _file_info(seed_dir / "best_checkpoint.pt"),
        "last_checkpoint": _file_info(seed_dir / "last_checkpoint.pt"),
        "training_state": _file_info(seed_dir / "training_state.json"),
        "metrics_train": _file_info(seed_dir / "metrics_train.jsonl"),
        "metrics_validation": _file_info(seed_dir / "metrics_validation.jsonl"),
        "training_log": _file_info(seed_dir / "training_log.txt"),
        "state_head_collapse_diagnostic": _file_info(S.RETRAIN_DIR / "state_head_collapse_diagnostic.json"),
        "class_weights": _file_info(S.RETRAIN_DIR / "class_weights.json"),
        "dataset_contract": _file_info(S.RETRAIN_DIR / "dataset_contract.json"),
        "dataset_accounting": _file_info(S.RETRAIN_DIR / "dataset_accounting.json"),
        "head_supervision_accounting": _file_info(S.RETRAIN_DIR / "head_supervision_accounting.json"),
        "masks_contract": _file_info(S.RETRAIN_DIR / "masks_contract.json"),
        "window_boundary_policy": _file_info(S.RETRAIN_DIR / "window_boundary_policy.json"),
        "cache_index": _file_info(C.CACHE_DIR / "index.json"),
        "retrain_pipeline_decisions": _file_info(S.RETRAIN_DIR / "pipeline_decisions.jsonl"),
        "retrain_macrophase_state": _file_info(S.RETRAIN_DIR / "macrophase_state.json"),
    }

    val_epochs: List[Dict[str, Any]] = []
    with open(seed_dir / "metrics_validation.jsonl", "r", encoding="utf-8") as f:
        for line in f:
            if line.strip():
                r = json.loads(line)
                val_epochs.append(
                    {
                        "epoch": r["epoch"],
                        "state_macro_f1": r["state_macro_f1"]["value"],
                        "sector_macro_f1": r["sector_macro_f1"]["value"],
                        "spot_macro_f1_decoded": r["spot_macro_f1_decoded"]["value"],
                        "spot_mrr_decoded": r["spot_mrr_decoded"],
                        "composite": r["composite"],
                    }
                )

    st_old = C.State(S.RETRAIN_DIR / "macrophase_state.json")
    if int(st_old.data.get("test_access_count", 0)) != 0:
        raise SystemExit("ABORT: test_access_count inesperado != 0 na tentativa anterior")

    # Registra selamento no ledger e estado do 2B.10.8 sem apagar nada
    st_old.fail_gate(
        "POSITIONING_V3_HEAD_REGRESSION",
        {
            "stop_reason": "STATE_HEAD_COLLAPSE_CAUSED_BY_EFFECTIVE_LOSS_MASS_IMBALANCE",
            "epochs_completed": len(val_epochs),
            "state_macro_f1_per_epoch": [e["state_macro_f1"] for e in val_epochs],
        },
    )
    st_old.set(
        status="STOPPED_RED",
        verdict="POSITIONING_V3_HEAD_REGRESSION",
        stop_reason="STATE_HEAD_COLLAPSE_CAUSED_BY_EFFECTIVE_LOSS_MASS_IMBALANCE",
        next_step_authorized=False,
        test_access_count=0,
        final_onnx_exported=False,
        authority_granted=False,
        V2_modified=False,
    )
    st_old_sha = st_old.save()

    old_ledger = C.Ledger(S.RETRAIN_DIR / "pipeline_decisions.jsonl")
    old_ledger.append(
        phase="TRAIN",
        step="seal_failed_attempt_2b109",
        gates={"state_macro_f1_ge_0_2106": False},
        decision="ABORT",
        outputs={
            "verdict": "POSITIONING_V3_HEAD_REGRESSION",
            "stop_reason": "STATE_HEAD_COLLAPSE_CAUSED_BY_EFFECTIVE_LOSS_MASS_IMBALANCE",
            "test_access_count": 0,
            "final_onnx_exported": False,
            "authority_granted": False,
            "V2_modified": False,
            "macrophase_state": st_old_sha,
        },
        next_action="marco_2b109_state_balance",
    )

    # Atualiza hashes apos append no ledger/state do 2B.10.8
    preserved["retrain_pipeline_decisions"] = _file_info(S.RETRAIN_DIR / "pipeline_decisions.jsonl")
    preserved["retrain_macrophase_state"] = _file_info(S.RETRAIN_DIR / "macrophase_state.json")

    prot = S.collect_protected_hashes()
    prot_sha = C.json_dump(S.SB_DIR / "protected_hashes.json", prot)

    failed_manifest = {
        "artifact": "failed_training_attempt_manifest",
        "marco": S.MARCO_2B109,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "verdict": "POSITIONING_V3_HEAD_REGRESSION",
        "stop_reason": "STATE_HEAD_COLLAPSE_CAUSED_BY_EFFECTIVE_LOSS_MASS_IMBALANCE",
        "seed_stopped": 42028,
        "seeds_not_started": [42029, 42030],
        "test_access_count": 0,
        "final_onnx_exported": False,
        "authority_granted": False,
        "V2_modified": False,
        "validation_epochs_observed": val_epochs,
        "preserved_artifacts": preserved,
    }
    fail_sha = C.json_dump(S.SB_DIR / "failed_training_attempt_manifest.json", failed_manifest)

    snap = {
        "artifact": "input_snapshot",
        "marco": S.MARCO_2B109,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "protected_hashes": {"path": C.rel(S.SB_DIR / "protected_hashes.json"), "sha256": prot_sha},
        "failed_training_attempt_manifest": {
            "path": C.rel(S.SB_DIR / "failed_training_attempt_manifest.json"),
            "sha256": fail_sha,
        },
        "retrain_dir": C.rel(S.RETRAIN_DIR),
        "cache_dir": str(C.CACHE_DIR),
        "test_access_count": 0,
    }
    snap_sha = C.json_dump(S.SB_DIR / "input_snapshot.json", snap)

    st_sb = S.sb_state()
    st_sb.data["marco"] = S.MARCO_2B109
    st_sb.set(
        phase="SEAL_FAILED_ATTEMPT",
        status="RUNNING",
        test_access_count=0,
        final_onnx_exported=False,
        authority_granted=False,
        V2_modified=False,
    )
    st_sb.complete(
        "seal_failed_attempt",
        {
            "protected_hashes.json": prot_sha,
            "failed_training_attempt_manifest.json": fail_sha,
            "input_snapshot.json": snap_sha,
        },
    )
    S.sb_ledger().append(
        phase="SEAL",
        step="seal_failed_attempt",
        gates={"test_access_count_zero": True, "v2_unchanged": True, "dataset_unchanged": True},
        decision="PROCEED",
        outputs={"failed_training_attempt_manifest": fail_sha, "protected_hashes": prot_sha},
        next_action="state_label_semantic_audit",
    )
    print(f"[seal] OK epochs={len(val_epochs)} fail_sha={fail_sha[:16]} prot_sha={prot_sha[:16]}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
