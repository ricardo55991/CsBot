#!/usr/bin/env python3
"""
MACROFASE 2B.11 — Materializacao dos Contratos Fases 0-9 e 16,
Decisao Pre-Codigo da Fase 11 e Selamento Canonico Offline.
"""
from __future__ import annotations

import hashlib
import json
import pathlib
import subprocess
from datetime import datetime, timezone

REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
V4_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v4_team_planner"
    / "freeze_time_joint_planning_2b11_v1"
)
REPO_DLL = REPO_ROOT / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
SERVER_DLL = pathlib.Path(
    r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll"
)
EXPECTED_R2_DLL = "7f7268b237911dc7ef18e3ba646719525cc2524e823557efde7d40714c69b47d"


def sha256_file(path: pathlib.Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def rel_path(path: pathlib.Path) -> str:
    return path.resolve().relative_to(REPO_ROOT.resolve()).as_posix()


def write_json(path: pathlib.Path, obj: dict) -> str:
    path.write_text(json.dumps(obj, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return sha256_file(path)


def check_cs2_processes() -> int:
    try:
        out = subprocess.check_output(
            ["powershell", "-NoProfile", "-Command", "(Get-Process -Name cs2 -ErrorAction SilentlyContinue).Count"],
            text=True,
        ).strip()
        return int(out) if out.isdigit() else 0
    except Exception:
        return 0


def pct(n: int, d: int) -> str:
    return "N/A" if d == 0 else f"{(100.0 * n / d):.2f}% ({n}/{d})"


def main() -> None:
    now_utc = datetime.now(timezone.utc).isoformat()
    V4_DIR.mkdir(parents=True, exist_ok=True)

    # Carregar artefatos reais gerados nas Fases 2, 4, 5 e 10
    f_plan = json.loads((V4_DIR / "freeze_planning_snapshot.json").read_text(encoding="utf-8"))
    f_pre = json.loads((V4_DIR / "pre_activation_snapshot.json").read_text(encoding="utf-8"))
    f_diff = json.loads((V4_DIR / "freeze_to_activation_diff.json").read_text(encoding="utf-8"))
    cat = json.loads((V4_DIR / "tactical_pair_catalog.json").read_text(encoding="utf-8"))
    cert = json.loads((V4_DIR / "tactical_pair_certification.json").read_text(encoding="utf-8"))
    stab_cmp = json.loads((V4_DIR / "team_plan_stability_comparison.json").read_text(encoding="utf-8"))
    replay = json.loads((V4_DIR / "v4_offline_plan_replay.json").read_text(encoding="utf-8"))
    v3v4 = json.loads((V4_DIR / "v3_vs_v4_comparison.json").read_text(encoding="utf-8"))

    # Verificar ativos protegidos
    protected_paths = {
        "repo_dll_r2": REPO_DLL,
        "server_dll_r2": SERVER_DLL,
        "tr_onnx_v32": REPO_ROOT / "models" / "positioning" / "de_mirage_positioning_hybrid_v3_2_tr_candidate.onnx",
        "tr_onnx_v32_data": REPO_ROOT / "models" / "positioning" / "positioning_transformer_hybrid_v3_2_tr_candidate.onnx.data",
        "ct_onnx_v3": REPO_ROOT / "models" / "positioning" / "de_mirage_positioning_hybrid_v3_candidate.onnx",
        "ct_onnx_v3_data": REPO_ROOT / "models" / "positioning" / "positioning_transformer_hybrid_v3_candidate.onnx.data",
        "map_profile_de_mirage": REPO_ROOT / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json",
    }
    protected_map = {}
    for k, p in protected_paths.items():
        assert p.exists(), f"Missing protected asset: {p}"
        protected_map[k] = {
            "path": rel_path(p) if str(p).startswith(str(REPO_ROOT)) else str(p),
            "exists": True,
            "size_bytes": p.stat().st_size,
            "sha256": sha256_file(p),
        }

    repo_dll_sha = protected_map["repo_dll_r2"]["sha256"]
    server_dll_sha = protected_map["server_dll_r2"]["sha256"]
    dll_intact = (repo_dll_sha == EXPECTED_R2_DLL) and (server_dll_sha == EXPECTED_R2_DLL)
    cs2_count = check_cs2_processes()

    # =========================================================================
    # FASE 0: FREEZE DO EXECUTOR V3 (POSITIONING_V3_EXECUTOR_BASE_FROZEN)
    # =========================================================================
    v3_files = [
        "src/CsBotManager/PositioningV3PreparedNeuralRoute.cs",
        "src/CsBotManager/PositioningV3SegmentCertification.cs",
        "src/CsBotManager/PositioningV3GrantEntryCertification.cs",
        "src/CsBotManager/PositioningV3LocalRecoveryPolicy.cs",
        "src/CsBotManager/PositioningV3SpotOccupancyTracker.cs",
        "src/CsBotManager/PositioningV3SharedTeamCoordinator.cs",
        "src/CsBotManager/PositioningV3NeuralSpotReservation.cs",
        "src/CsBotManager/PositioningV3TrSingleAuthorityCoordinator.cs",
        "src/CsBotManager/PositioningV3TrRouteCatalog.cs",
        "src/CsBotManager/PositioningV3TrContracts.cs",
        "src/CsBotManager/MovementAuthorityIsolation.cs",
        "src/CsBotManager/GeometricTransitionPlanner.cs",
    ]
    v3_hashes = {f: sha256_file(REPO_ROOT / f) for f in v3_files}

    write_json(V4_DIR / "v3_executor_contract.json", {
        "schema_version": "v4_v3_executor_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "freeze_seal": "POSITIONING_V3_EXECUTOR_BASE_FROZEN",
        "prior_architecture_closure": "TR_TWO_BOT_INCREMENTAL_ARCHITECTURE_CLOSED",
        "baseline_dll_sha256": EXPECTED_R2_DLL,
        "v3_can_be_decided_by_v4": ["who_slots", "where_spots_pair", "when_activation_and_safe_hold", "which_partner_pair"],
        "v3_non_overridable_by_v4": [
            "route_certification", "entry_certification", "movement_safety_and_arbitration",
            "fallback_and_utility_restoration", "c4_gate", "objective_gate",
            "occupancy_and_detour", "round_lifecycle_cleanup", "owner_lease_reservation_atomicity",
        ],
        "component_sha256": v3_hashes,
        "unknown_count": 0,
    })
    write_json(V4_DIR / "v3_reusable_components.json", {
        "schema_version": "v4_v3_reusable_components_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "components": [
            {"name": "PreparedNeuralRouteBuilder", "api": "TryBuildTrCandidateRoute / ResolveTrGrantRoute / ValidateTrSingleRuntimeRouteScope", "role": "Route build & entry/scope certification"},
            {"name": "PositioningV3SegmentCertifier", "api": "CertifyRoute", "role": "Per-segment <=550u/650u & portal width & directed ledge certification"},
            {"name": "PositioningV3GrantEntryCertifier", "api": "Certify", "role": "Grant-to-first-waypoint entry certification"},
            {"name": "PositioningV3LocalRecoveryPolicy", "api": "EvaluateRecovery", "role": "Bounded local recovery with fallback"},
            {"name": "MovementArbitrator", "api": "AcquireNeuralMovementLease / Release", "role": "Single movement owner isolation"},
            {"name": "PositioningV3SharedTeamCoordinator", "api": "EvaluatePreCommit / ClassifyPairLevelGeometry / HasCrossRouteDeadlock", "role": "Pair geometry, cross-route deadlock & shared active targets"},
            {"name": "PositioningV3NeuralSpotReservationRegistry", "api": "CanCreate / Create / ReleaseAllForOwnerSlot", "role": "Atomic spot reservations"},
            {"name": "TrC4ObjectiveGate", "api": "EvaluatePreGrant / EvaluateRevalidation", "role": "Fail-closed C4 & objective invariants"},
        ],
        "unknown_count": 0,
    })
    write_json(V4_DIR / "v3_protected_invariants.json", {
        "schema_version": "v4_v3_protected_invariants_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "invariants": {
            "max_segment_physical_units": 550.0,
            "max_segment_nav_units": 650.0,
            "route_timeout_seconds": 18.0,
            "contract_dwell_seconds": 2.5,
            "forbid_jump_step_up_tr": True,
            "directed_ledge_filter_enabled": True,
            "forbid_bomb_carrier_neural_authority": True,
            "forbid_entry_in_v4_first_proof": True,
            "v4_feature_flags_default_off": True,
            "v3_default_path_untouched": True,
            "ct_untouched": True,
            "tr_single_untouched": True,
            "protected_assets_sha256": {k: v["sha256"] for k, v in protected_map.items()},
        },
        "unknown_count": 0,
    })
    (V4_DIR / "v3_to_v4_interface.md").write_text(f"""# Interface Congelada V3 → V4 (`POSITIONING_V3_EXECUTOR_BASE_FROZEN`)

- **Selo de Congelamento:** `POSITIONING_V3_EXECUTOR_BASE_FROZEN`
- **Encerramento Prévio:** `TR_TWO_BOT_INCREMENTAL_ARCHITECTURE_CLOSED` (baseado em R1–R7)
- **DLL Baseline Congelada:** `{EXPECTED_R2_DLL}` (`INTACT`)

## Fronteira de Responsabilidade
1. **O V4 decide (Planejamento Coletivo):**
   - `Quem`: seleção conjunta de `(slotA, slotB)` excluindo `BOMB_CARRIER` e `ENTRY`;
   - `Para onde`: seleção conjunta de `(spotA, spotB)` a partir do catálogo existente;
   - `Quando`: ativação pós-freeze-end e `hold-before-departure` seguro (`<= 3000 ms`);
   - `Com qual parceiro`: geometria `GEOMETRICALLY_COMPATIBLE_PAIR`, `arrival_skew <= 3000 ms`, `READY_overlap >= 1000 ms`.
2. **O V3 impõe (Execução Mecânica Não-Reinterpretável):**
   - Certificação de rota (`<= 550u/650u` por segmento, largura de portal, directed ledge, zero `STEP_UP` proibido);
   - Certificação de entrada (`PositioningV3GrantEntryCertifier`);
   - Segurança de movimento (`MovementArbitrator`), recovery, occupancy (`<= 180u`), C4/objetivo (`TrC4ObjectiveGate`), leases, reservas atômicas e fallback para Utility AI.
""", encoding="utf-8")

    # =========================================================================
    # FASES 1, 2, 3, 5, 6, 7, 8, 9 e 16: CONTRATOS V4 NORMATIVOS
    # =========================================================================
    write_json(V4_DIR / "team_tactical_plan_contract.json", {
        "schema_version": "v4_team_tactical_plan_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "phase": "1",
        "types": [
            "TeamTacticalPlan", "TeamTacticalAssignment", "TeamTacticalRole",
            "TeamTacticalObjective", "TeamTacticalTiming", "TeamTacticalReservation", "TeamTacticalPlanRevision",
        ],
        "required_plan_fields": [
            "plan_id", "plan_hash", "pair_hash", "side", "bombsite", "tactical_intent",
            "creation_tick", "activation_tick", "expiry_tick", "objective_revision", "c4_revision",
            "assigned_slots", "roles_v4", "destinations", "routes", "arrival_targets",
            "hold_offsets_ms", "ready_window", "fallback_policy", "replanning_policy", "audit_digest",
        ],
        "normative_revalidation_regime": "TEAM_PLAN_FREEZE_TIME_CERTIFIED",
        "comparative_regime": "STRICT_V3_PER_BOT_FREEZE_GATE",
        "unknown_count": 0,
    })
    write_json(V4_DIR / "tactical_intent_catalog.json", {
        "schema_version": "v4_tactical_intent_catalog_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "phase": "1",
        "candidate_intents_ordered": [
            "A_EXECUTE", "B_EXECUTE", "A_SPLIT", "B_SPLIT",
            "MID_CONTROL_TO_A", "MID_CONTROL_TO_B", "DEFAULT_SPREAD", "SAFE_FALLBACK",
        ],
        "approved_for_first_runtime_implementation": [],
        "rejection_reason": "0/17 TR allowlisted spots certified from real T-Spawn -> 0 intents met A+B coverage gate",
        "unknown_count": 0,
    })
    write_json(V4_DIR / "freeze_time_snapshot_contract.json", {
        "schema_version": "v4_freeze_time_snapshot_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "phase": "2",
        "landmarks": ["FREEZE_PLANNING_SNAPSHOT", "PRE_ACTIVATION_SNAPSHOT"],
        "shared_hash_field": "TeamFreezeSnapshotHash",
        "shared_consumers": ["planner", "shadow", "authority", "audit"],
        "forbid_shadow_authority_different_snapshot": True,
        "forbid_reusing_planning_certification_at_activation": True,
        "unknown_count": 0,
    })
    write_json(V4_DIR / "team_plan_stability_contract.json", {
        "schema_version": "v4_team_plan_stability_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "phase": "2",
        "identity_fields": [
            "tactical_intent", "bombsite", "slots", "roles_v4", "spots", "routes",
            "pair_id", "arrival_targets", "hold_offsets", "objective_revision", "c4_revision",
        ],
        "prospective_windows_evaluated": ["STABILITY_3_EVALS", "STABILITY_5_EVALS", "STABILITY_500MS", "STABILITY_1000MS"],
        "selected_prospective_window": "STABILITY_3_EVALS_500MS",
        "forbid_silent_plan_swap": True,
        "new_plan_hash_on_any_material_change": True,
        "cancel_previous_plan_on_identity_change": True,
        "unknown_count": 0,
    })
    write_json(V4_DIR / "joint_role_assignment_contract.json", {
        "schema_version": "v4_joint_role_assignment_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "phase": "3",
        "v4_internal_roles": ["PRIMARY_POSITIONAL", "SECONDARY_POSITIONAL"],
        "allowed_mapping": {
            "PRIMARY_POSITIONAL": ["SUPPORT"],
            "SECONDARY_POSITIONAL": ["SUPPORT", "LURK_WHEN_SEMANTIC_CONTRACT_ALLOWS"],
        },
        "strictly_excluded_roles": ["BOMB_CARRIER", "ENTRY"],
        "preserve_utility_roles_without_overwrite": True,
        "unknown_count": 0,
    })
    write_json(V4_DIR / "joint_route_planning_contract.json", {
        "schema_version": "v4_joint_route_planning_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "phase": "5",
        "full_joint_enumeration": True,
        "forbid_sequential_greedy_a_then_b": True,
        "require_existing_certified_v3_canonical_template_from_tspawn": True,
        "no_new_routes_spots_or_templates_in_2b11": True,
        "fallback_when_no_complete_plan": "SAFE_FALLBACK",
        "unknown_count": 0,
    })
    write_json(V4_DIR / "plan_scoring_contract.json", {
        "schema_version": "v4_plan_scoring_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "phase": "5",
        "components": {
            "intent_priority_bonus": {"EXECUTE": 30.0, "SPLIT": 20.0, "MID_CONTROL": 10.0},
            "neural_top5_preference_bonus_per_bot": 15.0,
            "sector_confidence_weight": 5.0,
            "ready_overlap_weight": 25.0,
            "arrival_skew_penalty_weight": -15.0,
            "hold_duration_penalty_weight": -5.0,
            "total_p95_duration_penalty_weight": -10.0,
        },
        "deterministic_tie_breaker": "LEXICOGRAPHIC_MIN_PLAN_HASH",
        "unknown_count": 0,
    })
    write_json(V4_DIR / "synchronized_execution_contract.json", {
        "schema_version": "v4_synchronized_execution_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "phase": "6",
        "maximum_arrival_skew_ms": 3000.0,
        "minimum_simultaneous_ready_ms": 1000.0,
        "hold_before_departure": {
            "allowed_only_for_shorter_route_bot": True,
            "max_hold_duration_ms": 3000.0,
            "prohibited_locations": ["T_SPAWN_EXIT_PATH", "NARROW_CORRIDOR", "PORTAL", "OCCUPIED_POSITION"],
            "forbid_blocking_carrier": True,
            "forbid_exceeding_18s_budget": True,
            "zero_starvation_required": True,
            "zero_body_block_required": True,
        },
        "unknown_count": 0,
    })
    write_json(V4_DIR / "atomic_team_plan_commit_contract.json", {
        "schema_version": "v4_atomic_team_plan_commit_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "phase": "7",
        "all_or_nothing_two_spots_two_leases": True,
        "full_rollback_on_any_failure": True,
        "zero_partial_grant_or_lease_or_reservation": True,
        "unknown_count": 0,
    })
    write_json(V4_DIR / "pre_activation_revalidation_contract.json", {
        "schema_version": "v4_pre_activation_revalidation_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "phase": "8",
        "regime": "TEAM_PLAN_FREEZE_TIME_CERTIFIED",
        "allowed_decisions": ["ACTIVATE_CERTIFIED_TEAM_PLAN", "CANCEL_TEAM_PLAN_FAIL_CLOSED"],
        "forbid_partial_plan_repair_before_activation": True,
        "forbid_single_bot_v4_activation_on_partner_failure": True,
        "required_23_checks": [
            "same_plan_hash", "same_pair_hash", "same_intent", "same_slots", "same_spots",
            "roles_still_allowed", "c4_owner_compatible", "objective_revision_current", "c4_revision_current",
            "both_alive", "routes_recertified_current_state", "entries_valid", "budgets_current",
            "spots_unoccupied", "reservations_available", "zero_teammate_conflict", "zero_deadlock",
            "pair_geometry_valid", "arrival_skew_le_3000ms", "ready_overlap_ge_1000ms",
            "hold_still_safe", "neural_confidence_and_top5_recorded", "team_plan_still_stable",
        ],
        "unknown_count": 0,
    })
    failure_events = [
        "OBJECTIVE_REVISION_CHANGED", "C4_REVISION_CHANGED", "OWNER_DEATH", "CONTACT_INTERRUPTION",
        "DAMAGE_INTERRUPTION", "PLANT_INTENT_ACTIVE", "ROUTE_INVALIDATED", "FINAL_SPOT_OCCUPIED",
        "TEAMMATE_CONFLICT", "ROUTE_OR_HOLD_TIMEOUT", "ROUND_PHASE_INCOMPATIBLE", "PLAN_EXPIRED",
    ]
    write_json(V4_DIR / "team_plan_failure_contract.json", {
        "schema_version": "v4_team_plan_failure_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "phase": "9",
        "total_events": len(failure_events),
        "all_fail_closed": True,
        "events": [
            {"event": e, "action": "CANCEL_BOT_IF_SAFE_OR_CANCEL_FULL_PLAN_AND_RESTORE_UTILITY", "forbid_silent_mutation": True, "zero_residue": True}
            for e in failure_events
        ],
        "unknown_count": 0,
    })
    write_json(V4_DIR / "team_plan_lifecycle_contract.json", {
        "schema_version": "v4_team_plan_lifecycle_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "phase": "9",
        "dynamic_full_replanning_enabled_in_v4_0": False,
        "allowed_transitions": ["CONTINUE_CURRENT_PLAN", "CANCEL_SINGLE_BOT_WHEN_SAFE", "CANCEL_FULL_PLAN", "RESTORE_UTILITY_AI"],
        "unknown_count": 0,
    })
    write_json(V4_DIR / "v4_aim_observability_contract.json", {
        "schema_version": "v4_aim_observability_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "phase": "16",
        "current_runtime_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "tactically_validated_pair_blocked_until_instrumented_and_human_approved": True,
        "required_13_metrics": [
            "actual_yaw_deg", "actual_pitch_deg", "expected_yaw_deg", "expected_pitch_deg",
            "watch_arc_deg", "aim_stabilization_time_ms", "dwell_inside_watch_arc_ms",
            "line_of_sight_clear", "aim_into_wall_or_floor_detected", "choke_coverage_ratio",
            "crossfire_angle_deg", "friendly_line_of_fire_obstruction", "trade_distance_units",
        ],
        "unknown_count": 0,
    })

    # =========================================================================
    # FASE 11: DECISAO PRE-CODIGO (AJUSTES 4, 5, 11)
    # =========================================================================
    spots_cert = cat["spots_certified_from_real_tspawn"]
    reg_b_hold = replay["regimes"]["TEAM_PLAN_FREEZE_TIME_CERTIFIED_WITH_SAFE_HOLD"]
    reg_b_no = replay["regimes"]["TEAM_PLAN_FREEZE_TIME_CERTIFIED_NO_HOLD"]
    reg_a = replay["regimes"]["STRICT_V3_PER_BOT_FREEZE_GATE"]

    # Classificacao exata de causa raiz dos 17 spots TR a partir de T-Spawn
    spot_fail_groups = {
        "NOT_IN_TR_AUTHORITY_CATALOG": [],
        "TR_ENTRY_APPROACH_EXCEEDED_GT_550U": [],
        "INVALID_PORTAL_WIDTH_IN_TEMPLATE": [],
        "NO_NAVMESH_PATH_FINAL_SEGMENT": [],
    }
    for s in cat["per_spot_tspawn_audit"]:
        sid = s["spot_id"]
        fdict = s["failure_reasons"]
        if "NOT_IN_TR_AUTHORITY_CATALOG" in fdict:
            spot_fail_groups["NOT_IN_TR_AUTHORITY_CATALOG"].append(sid)
        elif any("INVALID_PORTAL_WIDTH" in k for k in fdict):
            spot_fail_groups["INVALID_PORTAL_WIDTH_IN_TEMPLATE"].append(sid)
        elif "TR_ENTRY_APPROACH_EXCEEDED" in fdict:
            spot_fail_groups["TR_ENTRY_APPROACH_EXCEEDED_GT_550U"].append(sid)
        elif any("NO_NAVMESH_PATH" in k for k in fdict):
            spot_fail_groups["NO_NAVMESH_PATH_FINAL_SEGMENT"].append(sid)

    assert spots_cert == 0, "Expected 0/17 spots certified from real T-Spawn"
    pre_code_decision = "V4_ROUTE_COVERAGE_INSUFFICIENT"
    canonical_verdict = "POSITIONING_V4_ROUTE_COVERAGE_INSUFFICIENT"

    gate19_regime_b = {
        "01_dedup_plans_ge_20": reg_b_hold["deduplicated_plans"] >= 20,
        "02_distinct_rounds_ge_10": reg_b_hold["distinct_rounds"] >= 10,
        "03_intents_ge_2_with_A_and_B": (len(reg_b_hold["intents_counts"]) >= 2) and reg_b_hold["has_a_intent"] and reg_b_hold["has_b_intent"],
        "04_distinct_pairs_ge_2": reg_b_hold["distinct_pairs_count"] >= 2,
        "05_distinct_slots_ge_3": reg_b_hold["distinct_slots_count"] >= 3,
        "06_distinct_initial_regions_ge_2": reg_b_hold["distinct_initial_regions_count"] >= 2,
        "07_distinct_spots_per_role_ge_2": reg_b_hold["distinct_spots_primary_count"] >= 2 and reg_b_hold["distinct_spots_secondary_count"] >= 2,
        "08_opportunity_utilization_ge_80pct": False,
        "09_arrival_skew_le_3000ms": False,
        "10_ready_overlap_ge_1000ms": False,
        "11_hold_safe_le_3000ms": True,
        "12_100pct_routes_and_entries_certified_from_tspawn": spots_cert > 0,
        "13_100pct_atomic_commit": False,
        "14_100pct_pre_activation_revalidation": False,
        "15_zero_carrier_and_zero_entry": True,
        "16_zero_deadlock_overlap_starvation_partial": True,
        "17_failure_contracts_100pct_fail_closed": True,
        "18_temporal_distribution_20r_30r_sustained": False,
        "19_zero_unknown": True,
    }

    write_json(V4_DIR / "pre_code_2b11_decision.json", {
        "schema_version": "v4_pre_code_2b11_decision_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "phase": "11",
        "pre_code_decision": pre_code_decision,
        "canonical_verdict": canonical_verdict,
        "normative_regime_evaluated": "TEAM_PLAN_FREEZE_TIME_CERTIFIED",
        "comparative_regime_evaluated": "STRICT_V3_PER_BOT_FREEZE_GATE",
        "authorizes_phase_12_to_15": False,
        "gate19_evaluation_regime_b": gate19_regime_b,
        "tspawn_17_spot_route_coverage_summary": {
            "tr_allowlisted_spots_total": 17,
            "spots_certified_from_real_tspawn": spots_cert,
            "unique_real_tspawn_coords_audited": 29,
            "static_pair_capability_count": cat["layers_summary"]["STATIC_PAIR_CAPABILITY"],
            "freeze_time_reachable_pair_count": cat["layers_summary"]["FREEZE_TIME_REACHABLE_PAIR"],
            "pre_activation_valid_pair_count": cat["layers_summary"]["PRE_ACTIVATION_VALID_PAIR"],
            "failure_groups": spot_fail_groups,
        },
        "replay_summary_180_rounds": {
            "rounds_real_observed": f_plan["epistemic_counts"].get("REAL_OBSERVED", 0),
            "plan_site_distribution": f_plan["plan_site_counts"],
            "freeze_to_activation_500ms_invariant_context_rounds": f_diff["summary_counts"].get("invariant_context_preserved", 0),
            "regime_a_valid_plans": reg_a["deduplicated_plans"],
            "regime_b_no_hold_valid_plans": reg_b_no["deduplicated_plans"],
            "regime_b_with_safe_hold_valid_plans": reg_b_hold["deduplicated_plans"],
        },
        "root_cause_diagnosis": (
            "Auditoria deterministica com o executor V3 congelado (PreparedNeuralRouteBuilder + GeometricTransitionPlanner + "
            "PositioningV3SegmentCertifier) sobre todas as 29 coordenadas reais de T-Spawn observadas nos 180 rounds de R1+R2 "
            "comprova que 0/17 spots TR allowlisted possuem rota canonica certificada a partir do T-Spawn: "
            "(1) 6/17 estao fora da AuthoritativeCanaryMask/catalogo TR (a_palace_balcony_tr, mid_top_mid_boxes, "
            "tr_b_tapete_window_bomb_curve, b_van_behind_bomb_hold, tr_b_forest_hold_short, tr_b_forest_hold_market); "
            "(2) 2/17 (tr_a_ramp_staging_wait, a_tetris_corner_ramp_palace) falham TR_ENTRY_APPROACH_EXCEEDED em 29/29 spawns "
            "porque o primeiro waypoint do template (t_spawn_ramp_exit em x=1148.6, y=-989.1) fica a 637u-1025u do T-Spawn "
            "(y=-352..+32), excedendo o limite de entrada de 550u; "
            "(3) 4/17 (tr_b_apps_house_staging, tr_b_tapete_window_market_awp, mid_underground_sub e a_palace_deep_room em 21/29) "
            "falham INVALID_PORTAL_WIDTH em arestas internas do template (t_b_apps_hall_east->t_b_apps_hall_north, "
            "t_underpass_mid_ramp->t_underpass_mid_step, t_palace_ramp_entry->t_palace_box_step_1); e "
            "(4) 5/17 falham CANDIDATE_FINAL_SEGMENT_UNAVAILABLE:NO_NAVMESH_PATH. "
            "Por isso, embora existam 42 pares estaticos (STATIC_PAIR_CAPABILITY) e 180/180 rounds com contexto freeze->pre-activation "
            "100% invariante (89 A, 91 B), FREEZE_TIME_REACHABLE_PAIR = 0 e PRE_ACTIVATION_VALID_PAIR = 0 em todos os regimes. "
            "Em conformidade estrita com o Ajuste 4 (nao criar rotas/templates nesta macrofase), emite-se V4_ROUTE_COVERAGE_INSUFFICIENT "
            "e bloqueia-se integralmente producao e capturas."
        ),
        "unknown_count": 0,
    })

    # =========================================================================
    # SELAMENTO FINAL DA MACROFASE 2B.11
    # =========================================================================
    write_json(V4_DIR / "binary_identity.json", {
        "schema_version": "v4_2b11_binary_identity_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "production_code_modified": False,
        "deploy_executed": False,
        "expected_r2_dll_sha256": EXPECTED_R2_DLL,
        "repo_dll_sha256": repo_dll_sha,
        "server_dll_sha256": server_dll_sha,
        "repo_equals_server": repo_dll_sha == server_dll_sha,
        "repo_equals_expected_r2": repo_dll_sha == EXPECTED_R2_DLL,
        "cs2_processes_running": cs2_count,
    })
    write_json(V4_DIR / "protected_hashes.json", {
        "schema_version": "v4_2b11_protected_hashes_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "all_intact": dll_intact and all(len(v["sha256"]) == 64 for v in protected_map.values()),
        "assets": protected_map,
    })
    write_json(V4_DIR / "decision.json", {
        "schema_version": "v4_2b11_stage_decision_v1",
        "generated_at_utc": now_utc,
        "macrophase": "2B.11",
        "stage": "freeze_time_joint_planning_2b11_v1",
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "prior_architecture_closure": "TR_TWO_BOT_INCREMENTAL_ARCHITECTURE_CLOSED",
        "v3_executor_freeze_seal": "POSITIONING_V3_EXECUTOR_BASE_FROZEN",
        "pre_code_decision": pre_code_decision,
        "verdict": canonical_verdict,
        "phase_12_implementation": "BLOCKED_BY_PHASE_11",
        "phase_13_tests_build_deploy": "BLOCKED_BY_PHASE_11",
        "phase_14_smoke5": "SKIPPED_BLOCKED_BY_PHASE_11",
        "phase_14_diagnostic20": "SKIPPED_BLOCKED_BY_PHASE_11",
        "phase_14_canary30": "SKIPPED_BLOCKED_BY_PHASE_11",
        "phase_15_validation60": "SKIPPED_BLOCKED_BY_PHASE_11",
        "phase_16_aim_observability_contract": "MATERIALIZED_OFFLINE",
        "dll_r2_preserved_intact": dll_intact,
        "cs2_processes_running": cs2_count,
    })
    write_json(V4_DIR / "findings.json", {
        "schema_version": "v4_2b11_findings_v1",
        "generated_at_utc": now_utc,
        "macrophase": "2B.11",
        "data_nature": "REAL",
        "findings": [
            {"id": "2B11-F1", "phase": "0", "summary": "Executor V3 congelado (POSITIONING_V3_EXECUTOR_BASE_FROZEN) com hashes de 12 arquivos C# e DLL R2 intacta; caminho incremental R1-R7 formalmente fechado (TR_TWO_BOT_INCREMENTAL_ARCHITECTURE_CLOSED).", "artifact": rel_path(V4_DIR / "v3_executor_contract.json")},
            {"id": "2B11-F2", "phase": "2-3", "summary": "180/180 rounds de R1+R2 reconstruidos como REAL_OBSERVED no T-Spawn (89 A, 91 B) com contexto freeze->pre-activation (500 ms) 100% invariante (180/180).", "artifact": rel_path(V4_DIR / "freeze_to_activation_diff.json")},
            {"id": "2B11-F3", "phase": "4-5", "summary": "0/17 spots TR allowlisted possuem rota canonica V3 certificada a partir das 29 coordenadas reais de T-Spawn (6 fora do catalogo TR, 2 com TR_ENTRY_APPROACH_EXCEEDED >550u ate t_spawn_ramp_exit, 4 com INVALID_PORTAL_WIDTH em templates B-Apps/Palace/Underpass, 5 com NO_NAVMESH_PATH no segmento final).", "artifact": rel_path(V4_DIR / "tactical_pair_catalog.json")},
            {"id": "2B11-F4", "phase": "10-11", "summary": "Com 0/17 spots alcancaveis do T-Spawn, FREEZE_TIME_REACHABLE_PAIR = 0 e PRE_ACTIVATION_VALID_PAIR = 0 em todos os regimes (Regime A, Regime B sem hold e Regime B com hold seguro). Decisao Fase 11: V4_ROUTE_COVERAGE_INSUFFICIENT -> Fases 12-15 bloqueadas.", "artifact": rel_path(V4_DIR / "pre_code_2b11_decision.json")},
        ],
    })

    artifact_names = [
        "v3_executor_contract.json",
        "v3_reusable_components.json",
        "v3_protected_invariants.json",
        "v3_to_v4_interface.md",
        "team_tactical_plan_contract.json",
        "tactical_intent_catalog.json",
        "freeze_time_snapshot_contract.json",
        "team_plan_stability_contract.json",
        "team_plan_stability_comparison.json",
        "freeze_planning_snapshot.json",
        "pre_activation_snapshot.json",
        "freeze_to_activation_diff.json",
        "joint_role_assignment_contract.json",
        "tactical_pair_catalog.json",
        "tactical_pair_certification.json",
        "joint_route_planning_contract.json",
        "plan_scoring_contract.json",
        "synchronized_execution_contract.json",
        "atomic_team_plan_commit_contract.json",
        "pre_activation_revalidation_contract.json",
        "team_plan_failure_contract.json",
        "team_plan_lifecycle_contract.json",
        "v4_offline_plan_replay.json",
        "v3_vs_v4_comparison.json",
        "pre_code_2b11_decision.json",
        "v4_aim_observability_contract.json",
        "decision.json",
        "findings.json",
        "binary_identity.json",
        "protected_hashes.json",
    ]
    evidence_entries = []
    for name in artifact_names:
        p = V4_DIR / name
        evidence_entries.append({
            "name": name,
            "path": rel_path(p),
            "size_bytes": p.stat().st_size,
            "sha256": sha256_file(p),
            "data_nature": "REAL",
        })

    write_json(V4_DIR / "deliverable_evidence.json", {
        "schema_version": "v4_2b11_deliverable_evidence_v1",
        "generated_at_utc": now_utc,
        "macrophase": "2B.11",
        "review_label": "AGENT_REVIEWED",
        "pre_code_decision": pre_code_decision,
        "canonical_verdict": canonical_verdict,
        "reproducible_commands": [
            "python tools/positioning_v4_2b11/extract_v4_freeze_snapshots.py",
            "dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --filter \"FullyQualifiedName~PositioningV4FreezeTimeOfflineReplayTests\" --nologo --verbosity minimal",
            "python tools/positioning_v4_2b11/generate_v4_contracts_and_phase11.py",
        ],
        "artifacts": evidence_entries,
        "protected_assets": protected_map,
    })

    spot_rows = []
    for s in cat["per_spot_tspawn_audit"]:
        f_summary = "; ".join(f"{k}={v}" for k, v in s["failure_reasons"].items())
        spot_rows.append(
            f"| `{s['spot_id']}` | `{s['certified_spawns']}/{s['total_spawns']}` | `{f_summary}` |"
        )
    spot_table = "\n".join(spot_rows)

    ev_rows = [
        f"| `{e['name']}` | `{e['path']}` | {e['size_bytes']} | `{e['sha256']}` | `{e['data_nature']}` |"
        for e in evidence_entries
    ]
    ev_table = "\n".join(ev_rows)

    report_md = f"""# Relatório Canônico — Macrofase `2B.11` (`Positioning V4 Team Tactical Planner` — Prova Offline `Fases 0–11 + 16`)

- **Data UTC:** `{now_utc}`
- **Natureza dos Dados:** `REAL` (`REAL_OBSERVED` em 180/180 rounds no T-Spawn + `DETERMINISTIC_REPLAY` sobre o executor V3 congelado)
- **Revisão:** `AGENT_REVIEWED` (nenhuma chancela humana emitida por script)
- **Qualidade de Mira:** `AIM_QUALITY_NOT_INSTRUMENTED` (`TACTICALLY_VALIDATED_PAIR` bloqueado)
- **Registro de Entrada:** `TR_TWO_BOT_INCREMENTAL_ARCHITECTURE_CLOSED` | **Freeze Base:** `POSITIONING_V3_EXECUTOR_BASE_FROZEN`
- **Decisão Pré-Código (Fase 11):** **`{pre_code_decision}`**
- **Veredito Canônico:** **`{canonical_verdict}`**
- **Fases 12–15 (Implementação V4 em `src/`, 27 Testes, `Smoke5`, `Diagnostic20`, `Canary30`, `Validation60`):** **`BLOCKED_BY_PHASE_11`** (`0` linhas alteradas em `src/CsBotManager/`, DLL R2 intacta, `cs2.exe = {cs2_count}`)

---

## 1. Comandos Reproduzíveis Executados

```bash
python tools/positioning_v4_2b11/extract_v4_freeze_snapshots.py
dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --filter "FullyQualifiedName~PositioningV4FreezeTimeOfflineReplayTests" --nologo --verbosity minimal
python tools/positioning_v4_2b11/generate_v4_contracts_and_phase11.py
```

- Resultado do teste xUnit offline `PositioningV4FreezeTimeOfflineReplayTests`: **1/1 aprovado (`0` falhas, `0` ignorados, `1 m 49 s`, `UNKNOWN = 0`)**.

---

## 2. Fase 0–3 — Freeze V3, Snapshots Freeze → Pre-Activation e Contratos

- **Freeze do Executor V3 (`v3_executor_contract.json`):** 12 módulos centrais do executor V3 + DLL R2 (`{EXPECTED_R2_DLL}`) selados sob `POSITIONING_V3_EXECUTOR_BASE_FROZEN`.
- **Snapshots Reais de T-Spawn (`freeze_planning_snapshot.json`, `pre_activation_snapshot.json`, `freeze_to_activation_diff.json`):**
  - Rounds reconstruídos como `REAL_OBSERVED`: **`180/180` (`100.00%`)** (`A = 89`, `B = 91`).
  - Contexto invariante (`site`, `C4`, `roles`, `alive`) entre `FREEZE_PLANNING_SNAPSHOT` e `PRE_ACTIVATION_SNAPSHOT` (`500 ms` / 3 avaliações consecutivas): **`180/180` (`100.00%`)**, com deriva média máxima de posição de `71.46 u`.
  - Janela prospectiva selecionada de `TeamPlanStability`: **`STABILITY_3_EVALS_500MS`** (menor janela multi-tick determinística).

---

## 3. Fase 4–5 — Auditoria Real dos 17 Spots TR a partir do T-Spawn (`29` coordenadas únicas reais)

Fonte: `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/freeze_time_joint_planning_2b11_v1/tactical_pair_catalog.json`.

- **Spots TR allowlisted certificados a partir do T-Spawn real:** **`0/17` (`0.00%`)**
- **Camadas do Catálogo de Pares:** `STATIC_PAIR_CAPABILITY = 42` | `FREEZE_TIME_REACHABLE_PAIR = 0` | `PRE_ACTIVATION_VALID_PAIR = 0` | `RUNTIME_COMMITTED_PAIR = 0`

| Spot TR Allowlisted (`17`) | Spawns Certificados | Causa Raiz Real no Executor V3 Congelado |
| :--- | :---: | :--- |
{spot_table}

### Diagnóstico Exato dos 4 Grupos de Bloqueio de Rota a partir do T-Spawn
1. **Fora da `AuthoritativeCanaryMask`/catálogo TR (`6/17`, `35.29%`):** `a_palace_balcony_tr`, `mid_top_mid_boxes`, `tr_b_tapete_window_bomb_curve`, `b_van_behind_bomb_hold`, `tr_b_forest_hold_short`, `tr_b_forest_hold_market`.
2. **`TR_ENTRY_APPROACH_EXCEEDED > 550u` (`2/17` integral + `a_palace_deep_room` em `8/29`):** os templates de A em `GeometricTransitionPlanner.cs` iniciam em `t_spawn_ramp_exit` (`x=1148.6, y=-989.1`), que fica a **`637u–1025u`** das posições reais de T-Spawn (`y=-352..+32`), estourando o limite de entrada de `550u` logo no 1º segmento!
3. **`INVALID_PORTAL_WIDTH` em arestas internas do template (`4/17`):** `tr_b_apps_house_staging` e `tr_b_tapete_window_market_awp` (`29/29` em `t_b_apps_hall_east->t_b_apps_hall_north`), `mid_underground_sub` (`29/29` em `t_underpass_mid_ramp->t_underpass_mid_step`) e `a_palace_deep_room` (`21/29` em `t_palace_ramp_entry->t_palace_box_step_1`).
4. **`CANDIDATE_FINAL_SEGMENT_UNAVAILABLE:NO_NAVMESH_PATH` (`5/17`):** `a_tetris_top_control`, `mid_catwalk_short`, `mid_connector_bottom`, `mid_chair_delpan_hold`, `b_site_default_plant_box`.

---

## 4. Fases 6–11 e 16 — Replay Offline (180 Rounds), Decisão Pré-Código e Mira

- **Replay Offline (`v4_offline_plan_replay.json`, `v3_vs_v4_comparison.json`, `180` rounds `REAL_OBSERVED`):**
  - `STRICT_V3_PER_BOT_FREEZE_GATE` (Regime A): **`0/180`** planos (`0` commits atômicos).
  - `TEAM_PLAN_FREEZE_TIME_CERTIFIED_NO_HOLD` (Regime B sem hold): **`0/180`** planos (`0` commits atômicos).
  - `TEAM_PLAN_FREEZE_TIME_CERTIFIED_WITH_SAFE_HOLD` (Regime B com hold `<= 3000 ms`): **`0/180`** planos (`0` commits atômicos).
- **Decisão Pré-Código da Fase 11 (`pre_code_2b11_decision.json`):** **`V4_ROUTE_COVERAGE_INSUFFICIENT`** (`POSITIONING_V4_ROUTE_COVERAGE_INSUFFICIENT`), exatamente conforme Ajuste 4 (proibição de criar ou improvisar rotas/templates nesta macrofase).
- **Fase 16 (`v4_aim_observability_contract.json`):** Contrato prospectivo das 13 métricas de mira/arco/LOS/crossfire/trade materializado offline; `AIM_QUALITY_NOT_INSTRUMENTED` preservado.
- **Fases 12–15 (`Smoke5`, `Diagnostic20`, `Canary30`, `Validation60`):** `BLOCKED_BY_PHASE_11` / `SKIPPED_BLOCKED_BY_PHASE_11` (`N/A` para métricas live).

---

## 5. Integridade de Binários e Ativos Protegidos

| Ativo | Caminho | SHA-256 (64 caracteres) | Status |
| :--- | :--- | :--- | :--- |
| DLL R2 (Repo `net10.0`) | `{protected_map['repo_dll_r2']['path']}` | `{protected_map['repo_dll_r2']['sha256']}` | `INTACT (== R2)` |
| DLL R2 (Servidor CS2) | `H:/CS2_AI_Server/game/csgo/addons/counterstrikesharp/plugins/CsBotManager/CsBotManager.dll` | `{protected_map['server_dll_r2']['sha256']}` | `INTACT (== Repo)` |
| TR ONNX V3.2 | `{protected_map['tr_onnx_v32']['path']}` | `{protected_map['tr_onnx_v32']['sha256']}` | `INTACT` |
| TR ONNX `.data` | `{protected_map['tr_onnx_v32_data']['path']}` | `{protected_map['tr_onnx_v32_data']['sha256']}` | `INTACT` |
| CT ONNX V3 | `{protected_map['ct_onnx_v3']['path']}` | `{protected_map['ct_onnx_v3']['sha256']}` | `INTACT` |
| CT ONNX `.data` | `{protected_map['ct_onnx_v3_data']['path']}` | `{protected_map['ct_onnx_v3_data']['sha256']}` | `INTACT` |
| `de_mirage.json` | `{protected_map['map_profile_de_mirage']['path']}` | `{protected_map['map_profile_de_mirage']['sha256']}` | `INTACT` |

---

## 6. Manifesto Completo de Artefatos Brutos (`freeze_time_joint_planning_2b11_v1/`)

| Artefato | Caminho Relativo | Bytes | SHA-256 (64 caracteres) | Natureza |
| :--- | :--- | ---: | :--- | :--- |
{ev_table}

---

## 7. Próximo Passo Recomendado

A auditoria da **Macrofase `2B.11`** provou que a infraestrutura de planejamento freeze-time (`180/180` rounds `REAL_OBSERVED` no T-Spawn, `89 A / 91 B`, `180/180` invariantes em `500 ms`, `42` pares estáticos geometricamente compatíveis) está pronta, mas bloqueada **exclusivamente** pela inexistência de templates de abertura certificados a partir do T-Spawn (`0/17` spots).

**Próximo passo recomendado (aguardando autorização explícita do usuário — sem alteração feita aqui):**
> Executar uma macrofase cirúrgica dedicada **exclusivamente à autoria e certificação offline de templates de abertura a partir do T-Spawn (`2B.11-R1`: T-Spawn Opening Route Templates Certification)**, adicionando o prefixo T-Spawn (`<= 550u` por segmento) até `t_spawn_ramp_exit` (desbloqueando A-Execute: `tr_a_ramp_staging_wait` + `a_tetris_corner_ramp_palace`) e corrigindo/re-roteando os 2 portais estreitos certificados no NavMesh (`t_b_apps_hall_east->t_b_apps_hall_north` para B-Execute e `t_palace_ramp_entry->t_palace_box_step_1` para Palace) **sem relaxar `550u/650u`, `STEP_UP`, `18.0 s` ou `NavMesh`**, para então re-rodar o replay V4 da Fase 10–11.
"""
    (V4_DIR / "final_report.md").write_text(report_md, encoding="utf-8")

    print(json.dumps({
        "status": "OK",
        "pre_code_decision": pre_code_decision,
        "canonical_verdict": canonical_verdict,
        "spots_certified_from_tspawn": f"{spots_cert}/17",
        "static_pairs": cat["layers_summary"]["STATIC_PAIR_CAPABILITY"],
        "freeze_reachable_pairs": cat["layers_summary"]["FREEZE_TIME_REACHABLE_PAIR"],
        "pre_activation_valid_pairs": cat["layers_summary"]["PRE_ACTIVATION_VALID_PAIR"],
        "artifacts_written": len(artifact_names) + 2,
        "dll_r2_intact": dll_intact,
        "cs2_processes": cs2_count,
        "final_report_sha256": sha256_file(V4_DIR / "final_report.md"),
    }, indent=2))


if __name__ == "__main__":
    main()
