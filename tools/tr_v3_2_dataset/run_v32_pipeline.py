"""Orquestrador CLI da Macrofase 2B.10.22 (Dataset TR V3.2 Unificado)."""

from __future__ import annotations

import argparse
from pathlib import Path
from typing import Any

from tools.tr_v3_1_retrain import REPO_ROOT, json_load, sha256_file, verify_protected_hashes, write_json_atomic
from tools.tr_v3_2_dataset import (
    MARCO,
    REPO_V32_ART_DIR,
    ensure_v32_directory_layout,
    resolve_corpus_root,
    resolve_v32_root,
    utc_now_iso,
)
from tools.tr_v3_2_dataset.build_unified_v32 import build_unified_dataset_v32
from tools.tr_v3_2_dataset.contracts_v32 import (
    build_feature_contract_and_audit,
    build_phase_c_d_e_f_g_contracts,
    run_phase_a_snapshot_and_inventory,
)
from tools.tr_v3_2_dataset.reprocess_sources_v32 import (
    build_internal_professional_parity_audit,
    reprocess_internal_to_v32,
    reprocess_professional_to_v32,
)
from tools.tr_v3_2_dataset.smoke_and_readiness_v32 import (
    build_deliverable_evidence_v32,
    build_findings_and_report_v32,
    build_v32_counterfactual_fixtures,
    evaluate_v32_dataset_readiness_decision,
    run_smoke_train_diagnostic_v32,
)


REQUIREMENT_TO_TEST_MAP_V32: list[dict[str, str]] = [
    {"requirement": "unified_feature_contract_18ch_parity", "test_name": "test_unified_feature_contract_18_channels_exact"},
    {"requirement": "causal_state_contract_zero_legacy_2b108", "test_name": "test_causal_state_relabel_no_legacy_2b108_in_v32"},
    {"requirement": "spot_contract_horizon_zero_current_position", "test_name": "test_spot_relabel_horizon_zero_current_position"},
    {"requirement": "spot_mask_excludes_dead_and_transit", "test_name": "test_spot_mask_excludes_dead_and_transit"},
    {"requirement": "tr_role_excludes_anchor", "test_name": "test_tr_role_excludes_anchor"},
    {"requirement": "role_na_mask_and_non_collision", "test_name": "test_role_na_sets_role_loss_mask_false_and_no_default_support"},
    {"requirement": "role_code_no_fixed_025_source_bias", "test_name": "test_role_code_does_not_inject_fixed_025_in_internal"},
    {"requirement": "role_idx_embedding_zero_semantic_collision", "test_name": "test_role_idx_no_semantic_collision_with_embedding_table"},
    {"requirement": "slot_identity_no_clip_9_and_exclude_coaches", "test_name": "test_slot_identity_no_clip_to_slot_9_and_excludes_coaches"},
    {"requirement": "teammate_padding_slot_minus_one_masked", "test_name": "test_padding_teammate_slot_minus_1_is_masked"},
    {"requirement": "slot_reconnection_revision_preservation", "test_name": "test_slot_reconnection_does_not_overwrite_earlier_ticks"},
    {"requirement": "internal_v32_relabel_removes_plus8s_future", "test_name": "test_internal_v32_relabel_removes_plus_8s_horizon"},
    {"requirement": "pro_v32_conversion_preserves_v1_hashes", "test_name": "test_pro_v32_conversion_does_not_mutate_v1_corpus"},
    {"requirement": "cross_source_dedup_no_double_counting", "test_name": "test_cross_source_match_dedup_no_double_counting"},
    {"requirement": "split_zero_cross_split_leakage", "test_name": "test_v32_split_has_zero_demo_match_event_and_old_test_leakage"},
    {"requirement": "split_multipart_maps_atomic", "test_name": "test_multipart_maps_stay_together_in_single_split"},
    {"requirement": "feature_and_spot_parity_aligned", "test_name": "test_internal_and_professional_spot_distance_parity"},
    {"requirement": "mask_parity_separated_invariant", "test_name": "test_separated_masks_state_spot_sector_role_invariant"},
    {"requirement": "source_and_event_balance_caps", "test_name": "test_source_and_event_balance_within_bounds"},
    {"requirement": "audit_holdout_isolated_zero_eval", "test_name": "test_audit_holdout_not_used_for_training_or_selection"},
    {"requirement": "test_v32_frozen_zero_eval", "test_name": "test_test_v32_eval_count_is_zero"},
    {"requirement": "smoke_train_preregistered_gates", "test_name": "test_smoke_gates_preserve_preregistered_thresholds_and_warnings"},
    {"requirement": "smoke_train_anti_collapse_and_checksum", "test_name": "test_smoke_train_v32_no_hard_collapse_and_checksum_changes"},
    {"requirement": "decision_engine_non_hardcoded_6_verdicts", "test_name": "test_readiness_decision_engine_counterfactual_all_6_verdicts"},
    {"requirement": "zero_support_strictly_na", "test_name": "test_zero_support_classes_strictly_na"},
    {"requirement": "portable_env_vars_zero_literal_drive", "test_name": "test_zero_literal_drive_paths_outside_local_only"},
    {"requirement": "all_36_deliverables_sha256_complete", "test_name": "test_all_36_deliverables_present_and_sha256_verified"},
    {"requirement": "historical_protected_artifacts_intact", "test_name": "test_protected_historical_artifacts_unchanged"},
    {"requirement": "zero_plus8s_or_legacy_state_leak_into_v32", "test_name": "test_no_legacy_2b108_or_plus8s_contamination_in_unified_npz"},
    {"requirement": "role_loss_mask_excludes_na_in_dataset", "test_name": "test_role_loss_mask_false_on_all_na_rows"},
    {"requirement": "metadata_parquet_schema_complete", "test_name": "test_samples_metadata_parquet_required_columns_and_types"},
    {"requirement": "v32_split_store_blocks_test_access", "test_name": "test_v32_split_store_blocks_test_and_audit_holdout"},
    {"requirement": "v32_split_store_8hz_to_16hz_causal_no_future", "test_name": "test_v32_split_store_temporal_mask_and_causal_interp"},
    {"requirement": "legacy_internal_kept_diagnostic_only", "test_name": "test_legacy_internal_categorized_diagnostic_only"},
    {"requirement": "no_human_approval_fabrication_or_auto_advance", "test_name": "test_no_human_approval_fabrication_in_deliverables"},
]


def _save_art(art_dir: Path, name: str, payload: dict[str, Any]) -> None:
    write_json_atomic(art_dir / f"{name}.json", payload)


def record_targeted_test_result_and_reseal(
    art_dir: Path,
    *,
    test_command: str,
    passed_count: int,
    failed_count: int,
    total_count: int,
    suite_breakdown: dict[str, int],
) -> None:
    """Registra targeted_test_result.json com requirement_to_test_map e resela deliverable_evidence.json."""
    decision = json_load(art_dir / "decision.json")
    t_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "command": test_command,
        "passed": int(passed_count),
        "failed": int(failed_count),
        "total": int(total_count),
        "all_passed": (failed_count == 0) and (passed_count == total_count) and (total_count >= 32),
        "nominal_v32_tests_count": int(suite_breakdown.get("tests/test_tr_unified_dataset_v32_2b1022.py", 0)),
        "suite_breakdown": suite_breakdown,
        "requirement_to_test_map": REQUIREMENT_TO_TEST_MAP_V32,
        "unknown_count": 0 if (failed_count == 0 and passed_count == total_count) else 1,
    }
    write_json_atomic(art_dir / "targeted_test_result.json", t_doc)
    de_doc = build_deliverable_evidence_v32(art_dir, decision=decision)
    write_json_atomic(art_dir / "deliverable_evidence.json", de_doc)
    print(
        f"[run_v32] targeted_test_result={passed_count}/{total_count} "
        f"deliverables={de_doc['materialized_excluding_self_count']}/35+self "
        f"leaks={len(de_doc['literal_drive_leaks_outside_local_only'])}",
        flush=True,
    )


def run_smoke_and_readiness_only(
    *,
    v32_root: Path | None = None,
    corpus_root: Path | None = None,
    art_dir: Path | None = None,
    epochs: int = 2,
    steps_per_epoch: int = 200,
    batch_size: int = 128,
) -> dict[str, Any]:
    """Atualiza local_only_runtime_binding para o volume atual (F:), re-executa smoke e recompila decisao."""
    v32_r = resolve_v32_root(v32_root)
    corp_r = resolve_corpus_root(corpus_root)
    ad = art_dir or REPO_V32_ART_DIR
    snap_p = ad / "input_snapshot.json"
    snap = json_load(snap_p)
    snap["local_only_runtime_binding"]["v32_root_local"] = str(v32_r)
    snap["local_only_runtime_binding"]["pro_corpus_v1_root_local"] = str(corp_r)
    write_json_atomic(snap_p, snap)

    c_fg = {"unified_mask_contract": json_load(ad / "unified_mask_contract.json")}
    smoke_doc = run_smoke_train_diagnostic_v32(
        v32_r,
        c_fg,
        epochs=epochs,
        steps_per_epoch=steps_per_epoch,
        batch_size=batch_size,
    )
    _save_art(ad, "smoke_train_v32_diagnostic", smoke_doc)
    return recompute_readiness_from_artifacts(ad)


def recompute_readiness_from_artifacts(art_dir: Path | None = None) -> dict[str, Any]:
    """Recalcula decision.json, findings.json e relatorio MD diretamente dos artefatos materializados."""
    ad = art_dir or REPO_V32_ART_DIR
    base_prot_json = (
        REPO_ROOT / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate" / "tr_retrain_v3_1_candidate_v1" / "protected_hashes.json"
    )
    pre_prot = verify_protected_hashes(base_prot_json, REPO_ROOT)
    if not pre_prot["all_intact"]:
        raise RuntimeError(f"PROTECTED_HASHES_BROKEN: {pre_prot['mismatches']}")

    keys_needed = (
        "source_dataset_inventory",
        "feature_parity_audit",
        "state_relabel_audit",
        "internal_spot_relabel_audit",
        "professional_spot_parity_audit",
        "unified_role_contract",
        "role_relabel_audit",
        "slot_collision_repair_audit",
        "mask_parity_audit",
        "cross_source_match_dedup_audit",
        "internal_professional_parity_audit",
        "split_leakage_audit",
        "audit_holdout_manifest_v32",
        "frozen_dataset_manifest_v32",
        "dataset_balance_audit_v32",
        "source_balance_v32",
        "dataset_statistics_v32",
        "smoke_train_v32_diagnostic",
    )
    evidence_bundle = {k: json_load(ad / f"{k}.json") for k in keys_needed}
    decision = evaluate_v32_dataset_readiness_decision(evidence_bundle)
    cf_res = build_v32_counterfactual_fixtures(evidence_bundle)
    findings, report_md = build_findings_and_report_v32(ad, evidence_bundle, decision, cf_res)
    _save_art(ad, "findings", findings)
    _save_art(ad, "decision", decision)
    (ad / "tr_v3_2_unified_dataset_final_report.md").write_text(report_md, encoding="utf-8")
    de_doc = build_deliverable_evidence_v32(ad, decision=decision)
    write_json_atomic(ad / "deliverable_evidence.json", de_doc)
    print(f"[recompute_v32] verdict={decision['verdict']} warnings={len(decision['warnings'])}", flush=True)
    return decision


def run_full_pipeline_v32(
    *,
    v32_root: Path | None = None,
    corpus_root: Path | None = None,
    art_dir: Path | None = None,
    force_reprocess: bool = False,
    epochs: int = 2,
    steps_per_epoch: int = 200,
    batch_size: int = 128,
) -> dict[str, Any]:
    v32_r = resolve_v32_root(v32_root)
    corp_r = resolve_corpus_root(corpus_root)
    ad = art_dir or REPO_V32_ART_DIR
    ad.mkdir(parents=True, exist_ok=True)
    ensure_v32_directory_layout(v32_r)

    base_prot_json = (
        REPO_ROOT / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate" / "tr_retrain_v3_1_candidate_v1" / "protected_hashes.json"
    )
    pre_prot = verify_protected_hashes(base_prot_json, REPO_ROOT)
    if not pre_prot["all_intact"]:
        raise RuntimeError(f"PROTECTED_HASHES_BROKEN_AT_START: {pre_prot['mismatches']}")

    # Fases A-G: Snapshot, hashes protegidos, inventario e contratos unificados
    snap, prot, inv = run_phase_a_snapshot_and_inventory(v32_r, corp_r)
    feat_c, feat_a = build_feature_contract_and_audit()
    c_fg = build_phase_c_d_e_f_g_contracts()
    for key, doc in (
        ("input_snapshot", snap),
        ("protected_hashes", prot),
        ("source_dataset_inventory", inv),
        ("unified_feature_contract", feat_c),
        ("feature_parity_audit", feat_a),
        *c_fg.items(),
    ):
        _save_art(ad, key, doc)

    # Fases H-I: Reprocessamento causal interno e conversao V3.2 profissional
    int_sum = reprocess_internal_to_v32(v32_r, c_fg, force=force_reprocess)
    pro_sum = reprocess_professional_to_v32(v32_r, corp_r, c_fg, force=force_reprocess)
    parity_aud = build_internal_professional_parity_audit(v32_r, int_sum, pro_sum, c_fg)
    for key, doc in (*int_sum.items(), *pro_sum.items(), ("internal_professional_parity_audit", parity_aud)):
        _save_art(ad, key, doc)

    # Fases J-L + Ajuste 1: Deduplicacao cross-source, splits, suporte e balanco
    built = build_unified_dataset_v32(v32_r, corp_r, c_fg, force=force_reprocess)
    for key, doc in built.items():
        _save_art(ad, key, doc)

    # Fase N: Smoke train diagnostico (GPU DirectML, zero abertura de test V3.2)
    smoke_doc = run_smoke_train_diagnostic_v32(
        v32_r,
        c_fg,
        epochs=epochs,
        steps_per_epoch=steps_per_epoch,
        batch_size=batch_size,
    )
    _save_art(ad, "smoke_train_v32_diagnostic", smoke_doc)

    # Fase O: Motor deterministico de decisao, contrafactuais e relatorio final
    evidence_bundle = {
        "source_dataset_inventory": inv,
        "feature_parity_audit": feat_a,
        **int_sum,
        **pro_sum,
        "unified_role_contract": c_fg["unified_role_contract"],
        "internal_professional_parity_audit": parity_aud,
        **built,
        "smoke_train_v32_diagnostic": smoke_doc,
    }
    decision = evaluate_v32_dataset_readiness_decision(evidence_bundle)
    cf_res = build_v32_counterfactual_fixtures(evidence_bundle)
    findings, report_md = build_findings_and_report_v32(ad, evidence_bundle, decision, cf_res)
    _save_art(ad, "findings", findings)
    _save_art(ad, "decision", decision)
    (ad / "tr_v3_2_unified_dataset_final_report.md").write_text(report_md, encoding="utf-8")

    # Placeholder inicial antes do pytest formal (--seal-tests-only atualiza e sela)
    record_targeted_test_result_and_reseal(
        ad,
        test_command="PENDING_PYTEST_EXECUTION",
        passed_count=0,
        failed_count=0,
        total_count=0,
        suite_breakdown={},
    )

    post_prot = verify_protected_hashes(base_prot_json, REPO_ROOT)
    if not post_prot["all_intact"]:
        raise RuntimeError(f"PROTECTED_HASHES_BROKEN_AT_END: {post_prot['mismatches']}")

    print(f"[run_v32] PIPELINE COMPLETED verdict={decision['verdict']}", flush=True)
    return decision


def main() -> None:
    parser = argparse.ArgumentParser(description="Macrofase 2B.10.22 Unified TR V3.2 Dataset Pipeline")
    parser.add_argument("--v32-root", default=None)
    parser.add_argument("--corpus-root", default=None)
    parser.add_argument("--force-reprocess", action="store_true")
    parser.add_argument("--epochs", type=int, default=2)
    parser.add_argument("--steps-per-epoch", type=int, default=200)
    parser.add_argument("--batch-size", type=int, default=128)
    parser.add_argument("--recompute-readiness-only", action="store_true")
    parser.add_argument("--smoke-and-readiness-only", action="store_true")
    parser.add_argument("--seal-tests-only", action="store_true")
    parser.add_argument("--test-command", default="")
    parser.add_argument("--passed", type=int, default=0)
    parser.add_argument("--failed", type=int, default=0)
    parser.add_argument("--total", type=int, default=0)
    parser.add_argument("--v32-tests", type=int, default=35)
    parser.add_argument("--c21-tests", type=int, default=14)
    parser.add_argument("--bg-tests", type=int, default=12)
    parser.add_argument("--rt-tests", type=int, default=16)
    args = parser.parse_args()

    if args.smoke_and_readiness_only:
        run_smoke_and_readiness_only(
            v32_root=args.v32_root,
            corpus_root=args.corpus_root,
            epochs=args.epochs,
            steps_per_epoch=args.steps_per_epoch,
            batch_size=args.batch_size,
        )
        return

    if args.recompute_readiness_only:
        recompute_readiness_from_artifacts(REPO_V32_ART_DIR)
        return

    if args.seal_tests_only:
        record_targeted_test_result_and_reseal(
            REPO_V32_ART_DIR,
            test_command=args.test_command,
            passed_count=args.passed,
            failed_count=args.failed,
            total_count=args.total,
            suite_breakdown={
                "tests/test_tr_unified_dataset_v32_2b1022.py": args.v32_tests,
                "tests/test_tr_comparability_audit_2b1021c.py": args.c21_tests,
                "tests/test_tr_binding_gate_2b1021b.py": args.bg_tests,
                "tests/test_tr_retrain_v3_1_2b1021b.py": args.rt_tests,
            },
        )
        return

    run_full_pipeline_v32(
        v32_root=args.v32_root,
        corpus_root=args.corpus_root,
        force_reprocess=args.force_reprocess,
        epochs=args.epochs,
        steps_per_epoch=args.steps_per_epoch,
        batch_size=args.batch_size,
    )


if __name__ == "__main__":
    main()
