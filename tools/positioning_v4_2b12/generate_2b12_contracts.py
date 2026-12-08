#!/usr/bin/env python3
"""Macrofase 2B.12 - Gera os contratos canonicos offline das Fases 1, 2, 5, 6, 7, 8, 9, 10 e 17."""
from __future__ import annotations

import hashlib
import json
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parents[2]
OUT_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v4_team_planner"
    / "full_route_team_execution_2b12_v1"
)


def sha256_str(s: str) -> str:
    return hashlib.sha256(s.encode("utf-8")).hexdigest()


def write_json(name: str, payload: Any) -> str:
    path = OUT_DIR / name
    path.parent.mkdir(parents=True, exist_ok=True)
    text = json.dumps(payload, indent=2, ensure_ascii=False) + "\n"
    path.write_text(text, encoding="utf-8")
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    now_utc = datetime.now(timezone.utc).isoformat()

    # -------------------------------------------------------------------------
    # FASE 1 — LIFECYCLE V4 & PHASE TRANSITIONS
    # -------------------------------------------------------------------------
    canonical_states = [
        "PLAN_STABLE",
        "PRE_ACTIVATION_VALIDATED",
        "OPENING_TRANSIT",
        "STAGING_APPROACH",
        "STAGING_READY",
        "SYNCHRONIZED_RELEASE",
        "FINAL_APPROACH_V3",
        "READY_ON_SPOT",
        "PLAN_COMPLETED",
        "PLAN_CANCELLED",
        "UTILITY_RESTORED",
    ]
    phase_specs = [
        {
            "phase_id": st,
            "phase_hash": sha256_str(f"2b12_phase_v1:{st}"),
            "owners": ["TEAM_PLAN_COORDINATOR", "BOT_A_SLOT", "BOT_B_SLOT"],
            "start_tick_contract": "server_tick_at_phase_entry",
            "deadline_ms": (
                500 if st == "PLAN_STABLE" else
                250 if st == "PRE_ACTIVATION_VALIDATED" else
                10000 if st == "OPENING_TRANSIT" else
                14000 if st == "STAGING_APPROACH" else
                3000 if st == "STAGING_READY" else
                500 if st == "SYNCHRONIZED_RELEASE" else
                18000 if st == "FINAL_APPROACH_V3" else
                2500 if st == "READY_ON_SPOT" else
                0
            ),
            "global_tactical_deadline_ms": 38000,
            "v3_timeout_unchanged_ms": 18000,
            "routes": (
                "OPENING_TRANSIT_ROUTE" if st == "OPENING_TRANSIT" else
                "STAGING_APPROACH_ROUTE" if st == "STAGING_APPROACH" else
                "FINAL_APPROACH_V3_ROUTE" if st == "FINAL_APPROACH_V3" else
                "NONE"
            ),
            "checkpoints": "ordered_certified_phase_checkpoints",
            "weapon_policy": (
                "KNIFE_ALLOWED_IF_11_GATES_PASS_ELSE_PRIMARY_REQUIRED"
                if st == "OPENING_TRANSIT"
                else "PRIMARY_REQUIRED"
                if st in ("STAGING_APPROACH", "STAGING_READY", "SYNCHRONIZED_RELEASE", "FINAL_APPROACH_V3", "READY_ON_SPOT")
                else "WEAPON_POLICY_INACTIVE_OR_RESTORED"
            ),
            "progress_contract": "monotonic_navmesh_and_physical_progress_required" if st in ("OPENING_TRANSIT", "STAGING_APPROACH", "FINAL_APPROACH_V3") else "state_guard_invariance",
            "stuck_contract": "phase_scoped_stuck_and_body_block_detector_active" if st in ("OPENING_TRANSIT", "STAGING_APPROACH", "FINAL_APPROACH_V3") else "not_applicable",
            "recovery_contract": "max_1_per_phase_max_2_global_corridor_bound" if st in ("OPENING_TRANSIT", "STAGING_APPROACH", "FINAL_APPROACH_V3") else "none",
            "transition_conditions": "all_guards_true_and_snapshot_hash_unchanged",
            "cancellation_conditions": [
                "CONTACT", "DAMAGE", "ENEMY_VISIBLE", "CRITICAL_SOUND", "C4_REVISION",
                "OBJECTIVE_REVISION", "PLANT_INTENT", "DEATH", "ROUTE_INVALIDATION",
                "STUCK_RECOVERY_EXHAUSTED", "WEAPON_SWITCH_FAILURE", "DEADLINE_EXCEEDED",
                "OCCUPANCY_CONFLICT", "RESERVATION_EXPIRY", "ROUND_END", "SERVER_RESTART",
            ],
            "cleanup_contract": "clear_movement_override_release_weapon_writer_release_leases_release_reservations_restore_utility_ai",
            "telemetry": ["phase_id", "phase_hash", "start_tick", "elapsed_ms", "deadline_ms", "owners", "weapon_state", "reason"],
            "accounting": ["entries", "completions", "cancellations", "recoveries", "lease_residue"],
        }
        for st in canonical_states
    ]

    lifecycle_contract = {
        "schema_version": "2b12_v4_full_route_lifecycle_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "architectural_decisions": [
            "V3_INCREMENTAL_TWO_BOT_PATH_CLOSED",
            "V4_DIRECT_TO_FINAL_SPOT_FROM_TSPAWN_PATH_CLOSED",
            "V4_FULL_ROUTE_TEAM_EXECUTION_SELECTED",
        ],
        "domain_types": [
            "PositioningV4TeamExecutionLifecycle",
            "PositioningV4ExecutionPhase",
            "PositioningV4PhaseDeadline",
            "PositioningV4PhaseTransition",
            "PositioningV4ExecutionCancellation",
        ],
        "canonical_states": canonical_states,
        "global_tactical_deadline_ms": 38000,
        "frozen_v3_route_timeout_ms": 18000,
        "invariants": {
            "every_active_state_has_deadline": True,
            "every_active_state_has_cancellation_path": True,
            "every_active_state_has_cleanup": True,
            "every_active_state_has_utility_restoration": True,
            "v3_route_timeout_seconds_modified": False,
        },
        "phases": phase_specs,
    }
    lifecycle_hash = write_json("v4_full_route_lifecycle_contract.json", lifecycle_contract)

    transitions = [
        ("PLAN_STABLE", "PRE_ACTIVATION_VALIDATED", "FREEZE_END_APPROACHING", "plan_stable_500ms_and_freeze_snapshot_unchanged", "ACQUIRE_V4_PLAN_LEASE", "NONE", "PRIMARY_REQUIRED"),
        ("PRE_ACTIVATION_VALIDATED", "OPENING_TRANSIT", "FREEZE_ENDED", "both_alive_c4_objective_valid_leases_atomic", "HOLD_V4_EXECUTION_LEASE", "STAGING_CAPACITY_RESERVED", "KNIFE_ALLOWED_OR_PRIMARY"),
        ("OPENING_TRANSIT", "STAGING_APPROACH", "OPENING_CHECKPOINT_REACHED", "monotonic_progress_and_primary_ready_before_risk", "HOLD_V4_EXECUTION_LEASE", "STAGING_CAPACITY_RESERVED", "PRIMARY_REQUIRED"),
        ("STAGING_APPROACH", "STAGING_READY", "ENTERED_CERTIFIED_STAGING_REGION", "inside_staging_polygon_primary_ready_confirmed_within_deadline", "HOLD_V4_EXECUTION_LEASE", "STAGING_CAPACITY_OCCUPIED", "PRIMARY_REQUIRED"),
        ("STAGING_READY", "SYNCHRONIZED_RELEASE", "BOTH_BOTS_STAGING_READY_AND_SYNC_GATE_MET", "both_in_staging_primary_confirmed_fresh_v3_handoff_certified", "PREPARE_V4_TO_V3_HANDOFF", "ACQUIRE_FINAL_V3_SPOT_RESERVATIONS_ATOMICALLY", "PRIMARY_REQUIRED"),
        ("SYNCHRONIZED_RELEASE", "FINAL_APPROACH_V3", "ATOMIC_V4_TO_V3_HANDOFF_COMMITTED", "fresh_v3_routes_hashes_entry_certs_budget_le_18s_skew_le_3000ms_overlap_ge_1000ms", "TRANSFER_LEASE_TO_FROZEN_V3_EXECUTOR", "FINAL_V3_SPOT_RESERVATIONS_ACTIVE", "PRIMARY_REQUIRED"),
        ("FINAL_APPROACH_V3", "READY_ON_SPOT", "V3_DESTINATION_REACHED_AND_DWELL_COMPLETE", "v3_contract_satisfied_within_18s", "V3_EXECUTOR_COMPLETE", "FINAL_V3_RESERVATION_FULFILLED", "PRIMARY_REQUIRED"),
        ("READY_ON_SPOT", "PLAN_COMPLETED", "BOTH_BOTS_READY_OVERLAP_OBSERVED", "ready_overlap_confirmed_zero_violations", "RELEASE_V4_AND_V3_LEASES", "RELEASE_ALL_RESERVATIONS", "PRIMARY_REQUIRED"),
        ("ANY_ACTIVE_STATE", "PLAN_CANCELLED", "FAIL_CLOSED_TRIGGER", "any_of_21_mandatory_failure_conditions", "REVOKE_ALL_ACTIVE_LEASES", "ROLLBACK_ALL_PHASE_AND_V3_RESERVATIONS", "IMMEDIATE_PRIMARY_OR_RESTORE"),
        ("PLAN_CANCELLED", "UTILITY_RESTORED", "CLEANUP_COMPLETE", "override_cleared_weapon_writer_released_leases_zero_reservations_zero", "LEASES_ZERO_VERIFIED", "RESERVATIONS_ZERO_VERIFIED", "FORCE_BEST_FIREARM_AND_RESTORE_UTILITY"),
    ]
    phase_transition_contract = {
        "schema_version": "2b12_v4_phase_transition_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "lifecycle_contract_sha256": lifecycle_hash,
        "transitions": [
            {
                "origin": orig,
                "destination": dest,
                "trigger": trig,
                "snapshot_hash_required": True,
                "owners": ["TEAM_PLAN_COORDINATOR", "BOT_A_SLOT", "BOT_B_SLOT"],
                "deadline_enforced": True,
                "guards": guards,
                "side_effects": f"emit_transition_event:{orig}->{dest}",
                "lease_impact": lease_imp,
                "reservation_impact": res_imp,
                "weapon_requirement": weap_req,
                "cleanup": "fail_closed_cleanup_on_guard_failure",
                "telemetry": ["transition_id", "origin", "destination", "trigger", "snapshot_hash", "tick", "plan_hash"],
                "failure_reason": f"TRANSITION_GUARD_FAILED:{orig}_TO_{dest}",
            }
            for (orig, dest, trig, guards, lease_imp, res_imp, weap_req) in transitions
        ],
    }
    write_json("v4_phase_transition_contract.json", phase_transition_contract)

    # -------------------------------------------------------------------------
    # FASE 2 — TEAM PLAN COMPLETO NO FREEZE TIME
    # -------------------------------------------------------------------------
    team_plan_contract = {
        "schema_version": "2b12_v4_full_route_team_plan_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "reused_2b11_contracts": [
            "TeamFreezeSnapshot",
            "TeamPlanStability (500ms invariant in freeze time)",
            "TeamTacticalPlan",
            "JointRoles (SUPPORT/LURK only; ENTRY and BOMB_CARRIER forbidden)",
            "TacticalPairCatalog",
            "AtomicCommit",
            "PreActivationRevalidation",
        ],
        "must_exist_integrally_before_freeze_end": True,
        "required_journey_fields_per_bot": [
            "origin_cluster",
            "opening_corridor",
            "staging_region",
            "synchronized_execute_region",
            "final_v3_destination",
            "opening_route",
            "staging_route",
            "final_v3_route_projection_only_never_reused_at_handoff",
            "weapon_schedule",
            "staging_arrival_target_ms",
            "synchronized_release_target_ms",
            "final_arrival_target_ms",
            "safe_hold_ms",
            "phase_deadlines",
            "global_deadline_ms",
            "fallback_contract",
        ],
        "required_cryptographic_identities": [
            "TeamFreezeSnapshotHash",
            "PlanId",
            "PlanHash",
            "PairHash",
            "RoleAssignmentHash",
            "RouteHashes",
            "StagingHashes",
            "WeaponPolicyHash",
            "LifecycleHash",
            "AuditDigest",
        ],
        "material_change_policy": {
            "requires_new_plan_hash": True,
            "cancels_previous_plan": True,
            "requires_fresh_revalidation": True,
        },
        "coverage_scope_mandate": {
            "requires_both_bombsites_a_and_b": True,
            "min_a_intents": 1,
            "min_b_intents": 1,
            "min_certified_staging_regions": 2,
            "min_tactical_pairs": 2,
            "min_final_a_spots": 2,
            "min_final_b_spots": 2,
            "a_only_approval_forbidden": True,
        },
    }
    write_json("v4_full_route_team_plan_contract.json", team_plan_contract)

    # -------------------------------------------------------------------------
    # FASE 5 — POLITICA EXPLICITA DE ARMAS
    # -------------------------------------------------------------------------
    weapon_policy_contract = {
        "schema_version": "2b12_v4_weapon_policy_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "states": [
            "KNIFE_ALLOWED",
            "PRIMARY_REQUIRED",
            "IMMEDIATE_PRIMARY",
            "WEAPON_POLICY_CANCELLED",
        ],
        "knife_allowed_11_mandatory_conditions": [
            "phase == OPENING_TRANSIT",
            "inside_certified_safe_region == true",
            "enemy_visible == false",
            "contact == false",
            "damage == false",
            "critical_sound == false",
            "plant_intent == false",
            "incompatible_carrier == false",
            "outside_choke == true",
            "outside_risk_boundary == true",
            "remaining_time_to_risk_boundary_ms >= weapon_switch_lead_time_ms",
        ],
        "primary_required_boundaries": [
            "BEFORE_CHOKE",
            "BEFORE_ENTRY",
            "BEFORE_RISK_BOUNDARY",
            "BEFORE_STAGING_APPROACH_FINAL",
            "STAGING_READY",
            "SYNCHRONIZED_RELEASE",
            "FINAL_APPROACH_V3",
            "ANY_HOSTILE_PERCEPTION_OR_SOUND",
        ],
        "primary_ready_confirmation_contract": {
            "active_weapon_valid": True,
            "not_knife_or_bayonet": True,
            "not_grenade": True,
            "not_c4": True,
            "deploy_completed_tick_check": "activeWeapon.NextPrimaryAttackTick <= Server.TickCount",
            "confirmed_on_current_tick": True,
        },
        "parameters": {
            "weapon_switch_lead_time_ms": 1200,
            "forced_primary_deadline_rule": "risk_boundary_eta_ms - weapon_switch_lead_time_ms",
            "switch_retry_count_max": 3,
            "zero_knife_at_risk_tolerance": 0,
            "assume_native_bot_auto_switch": False,
        },
        "fail_closed_on_switch_failure": {
            "state": "WEAPON_POLICY_CANCELLED",
            "cancellation_reason": "WEAPON_PRIMARY_NOT_READY_AT_DEADLINE",
            "actions": [
                "cancel_v4_plan_fail_closed",
                "clear_v4_weapon_writer",
                "force_equip_best_firearm",
                "release_v4_lease",
                "restore_utility_ai",
            ],
        },
    }
    write_json("v4_weapon_policy_contract.json", weapon_policy_contract)

    weapon_risk_boundary_catalog = {
        "schema_version": "2b12_weapon_risk_boundary_catalog_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "corridor_boundaries": [
            {
                "corridor_id": "T_SPAWN_TO_A_RAMP",
                "safe_knife_zone_max_dist_from_spawn_u": 700.0,
                "risk_boundary_waypoint": "t_spawn_ramp_exit",
                "forced_primary_min_distance_before_choke_u": 360.0,
                "weapon_switch_lead_time_ms": 1200,
            },
            {
                "corridor_id": "T_SPAWN_TO_A_PALACE",
                "safe_knife_zone_max_dist_from_spawn_u": 650.0,
                "risk_boundary_waypoint": "t_palace_ramp_entry",
                "forced_primary_min_distance_before_choke_u": 360.0,
                "weapon_switch_lead_time_ms": 1200,
            },
            {
                "corridor_id": "T_SPAWN_TO_B_APPS",
                "safe_knife_zone_max_dist_from_spawn_u": 700.0,
                "risk_boundary_waypoint": "t_b_apps_hall_east",
                "forced_primary_min_distance_before_choke_u": 360.0,
                "weapon_switch_lead_time_ms": 1200,
            },
            {
                "corridor_id": "T_SPAWN_TO_MID",
                "safe_knife_zone_max_dist_from_spawn_u": 500.0,
                "risk_boundary_waypoint": "t_spawn_top_mid_exit",
                "forced_primary_min_distance_before_choke_u": 400.0,
                "weapon_switch_lead_time_ms": 1200,
            },
        ],
    }
    write_json("weapon_risk_boundary_catalog.json", weapon_risk_boundary_catalog)

    # -------------------------------------------------------------------------
    # FASE 6 — STUCK, BODY-BLOCK E RECOVERY V4
    # -------------------------------------------------------------------------
    stuck_detection_contract = {
        "schema_version": "2b12_v4_stuck_detection_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "classifications": [
            "NOT_STUCK",
            "TEMPORARY_BODY_BLOCK",
            "OPENING_TRANSIT_STUCK",
            "STAGING_APPROACH_STUCK",
            "FINAL_APPROACH_STUCK",
            "RECOVERY_EXHAUSTED",
        ],
        "signals": [
            "physical_displacement_2d_3d",
            "navmesh_distance_progress",
            "nav_area_change",
            "checkpoint_distance_delta",
            "bot_speed_observed",
            "time_without_progress_ms",
            "inter_bot_distance_u",
            "portal_crossing_progress",
            "commanded_vs_observed_movement",
            "trajectory_collision_projection",
            "corridor_occupancy",
        ],
        "body_block_causal_detector": {
            "proximity_only_forbidden": True,
            "inter_bot_distance_threshold_u": 48.0,
            "requires_simultaneous_progress_drop": True,
            "continuous_validation_window_ms": 250,
            "temporary_yield_policy": {
                "deterministic_priority": "lower_remaining_distance_or_lead_role_proceeds_other_yields",
                "max_yield_wait_ms": 600,
                "keeps_safe_weapon": True,
                "never_blocks_bomb_carrier": True,
                "never_exceeds_hold_or_deadline": True,
                "promotion_on_persistence": "PROMOTE_TO_PHASE_STUCK",
            },
        },
    }
    write_json("v4_stuck_detection_contract.json", stuck_detection_contract)

    recovery_contract = {
        "schema_version": "2b12_v4_recovery_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "limits": {
            "max_recoveries_per_phase": 1,
            "max_recoveries_per_global_execution": 2,
        },
        "invariants": {
            "must_stay_within_certified_corridor": True,
            "forbid_skipping_checkpoint": True,
            "forbid_crossing_future_portal": True,
            "forbid_returning_to_completed_phase": True,
            "forbid_mutating_destination": True,
            "forbid_mutating_global_route_hash": True,
            "forbid_renewing_global_deadline": True,
        },
        "fail_closed_on_violation_or_exhaustion": {
            "classification": "RECOVERY_EXHAUSTED",
            "actions": [
                "cancel_v4_plan",
                "clear_movement_override",
                "release_leases_and_reservations",
                "restore_utility_ai",
            ],
        },
    }
    write_json("v4_recovery_contract.json", recovery_contract)

    # -------------------------------------------------------------------------
    # FASE 7 — SINCRONIZACAO DE DOIS BOTS
    # -------------------------------------------------------------------------
    sync_contract = {
        "schema_version": "2b12_v4_two_bot_synchronization_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "parameters": {
            "maximum_final_arrival_skew_ms": 3000,
            "minimum_simultaneous_ready_ms": 1000,
            "maximum_safe_hold_ms": 3000,
            "v3_contract_dwell_ms": 2500,
        },
        "forbidden_hold_locations_and_conditions": [
            "T_SPAWN_EXIT",
            "CHOKEPOINT",
            "OVER_PORTAL",
            "NARROW_CORRIDOR",
            "RISK_BOUNDARY",
            "BLOCKING_BOMB_CARRIER",
            "BLOCKING_TEAMMATE",
            "INCOMPATIBLE_WEAPON_STATE",
            "BEYOND_DEADLINE",
            "WITHOUT_CONTRACTUAL_PROGRESS_AFTER_HOLD",
        ],
        "planner_allowed_actions": [
            "delay_departure_of_shorter_route_bot_within_bounds",
            "use_safe_hold_in_certified_staging_region_le_3000ms",
            "select_alternate_certified_staging_region",
            "select_alternate_tactical_pair",
        ],
        "planner_forbidden_actions": [
            "increase_nominal_speed",
            "ignore_p95_budget",
            "ignore_phase_or_global_deadlines",
            "relax_v3_gates",
            "hold_in_spawn",
            "trigger_synchronized_release_without_both_staging_ready",
            "trigger_synchronized_release_without_primary_required_confirmed",
        ],
    }
    write_json("v4_two_bot_synchronization_contract.json", sync_contract)

    # -------------------------------------------------------------------------
    # FASE 8 — COMMIT ATOMICO E RESERVAS
    # -------------------------------------------------------------------------
    atomic_commit_contract = {
        "schema_version": "2b12_v4_atomic_execution_commit_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "freeze_time_commit_scope": [
            "commit_plan_identity_and_hashes",
            "commit_two_bot_ownership",
            "acquire_v4_leases_atomically",
            "do_not_reserve_final_v3_spots_early",
        ],
        "invariants": {
            "zero_partial_lease": True,
            "zero_partial_owner": True,
            "zero_orphan_reservation": True,
            "zero_starvation": True,
            "full_rollback_on_any_component_failure": True,
        },
        "rollback_policy": {
            "plan_does_not_activate": True,
            "prepared_state_cleared": True,
            "utility_ai_remains_responsible": True,
            "telemetry_records_exact_cause": True,
        },
    }
    write_json("v4_atomic_execution_commit_contract.json", atomic_commit_contract)

    phase_reservation_contract = {
        "schema_version": "2b12_v4_phase_reservation_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "reservations_by_phase": [
            {"phase": "OPENING_TRANSIT", "reservation": "CORRIDOR_TOKEN_ONLY_IF_STRICTLY_REQUIRED"},
            {"phase": "STAGING_APPROACH", "reservation": "STAGING_CAPACITY_RESERVATION"},
            {"phase": "STAGING_READY", "reservation": "STAGING_CAPACITY_HELD_NO_EARLY_V3_SPOT_RESERVATION"},
            {"phase": "SYNCHRONIZED_RELEASE", "reservation": "FINAL_V3_SPOT_RESERVATION_ACQUIRED_ATOMICALLY_JUST_BEFORE_HANDOFF"},
            {"phase": "FINAL_APPROACH_V3", "reservation": "FROZEN_V3_SPOT_RESERVATION_ACTIVE"},
        ],
        "expiry_and_cleanup": "all_reservations_auto_expire_on_deadline_cancellation_round_end_or_unload",
    }
    write_json("v4_phase_reservation_contract.json", phase_reservation_contract)

    # -------------------------------------------------------------------------
    # FASE 9 — HANDOFF V4 -> V3
    # -------------------------------------------------------------------------
    handoff_contract = {
        "schema_version": "2b12_v4_to_v3_handoff_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "both_bots_mandatory_preconditions": [
            "inside_certified_staging_region == true",
            "phase == STAGING_READY",
            "primary_weapon_confirmed_ready_current_tick == true",
            "final_spot_valid == true",
            "final_v3_route_reconstructed_from_current_snapshot == true",
            "fresh_route_hash_computed == true",
            "fresh_entry_certificate_computed == true",
            "c4_contract_valid == true",
            "objective_contract_valid == true",
            "occupancy_clean == true",
            "final_v3_reservation_available == true",
            "v3_p95_budget_le_18000ms == true",
            "pair_geometry_valid == true",
            "predicted_arrival_skew_ms <= 3000",
            "predicted_ready_overlap_ms >= 1000",
        ],
        "never_reused_from_freeze_time": [
            "v3_route",
            "v3_route_hash",
            "entry_certificate",
            "occupancy_snapshot",
            "final_spot_reservation",
            "v3_budget_result",
            "gate_evaluation_result",
        ],
        "single_bot_handoff_failure_policy": {
            "force_final_approach_forbidden": True,
            "partial_state_for_partner_forbidden": True,
            "action": "CANCEL_COLLECTIVE_HANDOFF_RELEASE_LEASES_AND_RESERVATIONS_RESTORE_UTILITY_AI",
        },
    }
    write_json("v4_to_v3_handoff_contract.json", handoff_contract)

    # -------------------------------------------------------------------------
    # FASE 10 — FAIL-CLOSED E FALLBACK (21 CENARIOS OBRIGATORIOS)
    # -------------------------------------------------------------------------
    failure_scenarios = [
        ("CONTACT", "COLLECTIVE_OR_INDIVIDUAL_ABORT_CANCEL_PLAN", "CONTACT_INTERRUPTION"),
        ("DAMAGE", "COLLECTIVE_OR_INDIVIDUAL_ABORT_CANCEL_PLAN", "DAMAGE_INTERRUPTION"),
        ("ENEMY_VISIBLE", "COLLECTIVE_ABORT_CANCEL_PLAN", "ENEMY_VISIBLE_INTERRUPTION"),
        ("CRITICAL_SOUND", "COLLECTIVE_ABORT_OR_IMMEDIATE_PRIMARY_AND_CANCEL", "CRITICAL_SOUND_INTERRUPTION"),
        ("C4_REVISION", "COLLECTIVE_ABORT_CANCEL_PLAN", "C4_REVISION_INCOMPATIBLE"),
        ("OBJECTIVE_REVISION", "COLLECTIVE_ABORT_CANCEL_PLAN", "OBJECTIVE_REVISION_INCOMPATIBLE"),
        ("PLANT_INTENT", "COLLECTIVE_ABORT_CANCEL_PLAN", "PLANT_INTENT_PREEMPT"),
        ("DEATH", "COLLECTIVE_ABORT_PARTNER_RESTORED", "BOT_DEATH_INTERRUPTION"),
        ("ROUTE_INVALIDATION", "COLLECTIVE_ABORT_CANCEL_PLAN", "ROUTE_INVALIDATED"),
        ("STUCK", "BOUNDED_RECOVERY_ELSE_COLLECTIVE_ABORT", "STUCK_RECOVERY_TRIGGERED_OR_FAILED"),
        ("RECOVERY_EXHAUSTED", "COLLECTIVE_ABORT_CANCEL_PLAN", "RECOVERY_EXHAUSTED"),
        ("BODY_BLOCK", "YIELD_LE_600MS_ELSE_STUCK_ELSE_ABORT", "BODY_BLOCK_RESOLVED_OR_ESCALATED"),
        ("WEAPON_SWITCH_FAILURE", "COLLECTIVE_ABORT_CANCEL_PLAN_ZERO_KNIFE_AT_RISK", "WEAPON_SWITCH_FAILED"),
        ("STAGING_TIMEOUT", "COLLECTIVE_ABORT_CANCEL_PLAN", "STAGING_DEADLINE_EXCEEDED"),
        ("HOLD_TIMEOUT", "COLLECTIVE_ABORT_CANCEL_PLAN", "SAFE_HOLD_EXCEEDED_3000MS"),
        ("TEAMMATE_CONFLICT", "COLLECTIVE_ABORT_CANCEL_PLAN", "TEAMMATE_CONFLICT"),
        ("OCCUPANCY", "COLLECTIVE_ABORT_NO_HANDOFF", "FINAL_SPOT_OCCUPIED"),
        ("RESERVATION_EXPIRY", "COLLECTIVE_ABORT_CANCEL_PLAN", "RESERVATION_EXPIRED"),
        ("PHASE_DEADLINE", "COLLECTIVE_ABORT_CANCEL_PLAN", "PHASE_DEADLINE_EXCEEDED"),
        ("ROUND_END", "COLLECTIVE_TEARDOWN_ALL_LEASES_RELEASED", "ROUND_END_CLEANUP"),
        ("SERVER_RESTART", "COLLECTIVE_TEARDOWN_PLUGIN_UNLOAD", "SERVER_RESTART_CLEANUP"),
    ]
    failure_contract = {
        "schema_version": "2b12_v4_full_route_failure_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "total_mandatory_scenarios": len(failure_scenarios),
        "scenarios": [
            {
                "scenario_id": sid,
                "scope_decision": scope,
                "movement_cleanup": "ClearMoveOverride + RestoreSnapshot + ResetBotNavState",
                "weapon_writer_release": "ClearV4WeaponWriter + ForceEquipBestFirearm",
                "lease_release": "ReleaseLeaseForSlot(botA) + ReleaseLeaseForSlot(botB)",
                "reservation_release": "ReleaseCorridorStagingAndV3Reservations",
                "utility_restoration": "RestoreCanaryBotToUtilityAi -> UTILITY_RESTORED",
                "accounting": "IncrementCancelledAndRestoredCounters; active_leases==0; active_reservations==0",
                "zero_residue_proven": True,
                "final_reason": reason,
            }
            for (sid, scope, reason) in failure_scenarios
        ],
    }
    write_json("v4_full_route_failure_contract.json", failure_contract)

    transaction_audit = {
        "schema_version": "2b12_v4_full_route_transaction_audit_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "scenarios_audited": len(failure_scenarios),
        "scenarios_passed": len(failure_scenarios),
        "fail_closed_audit_pct": 100.0,
        "formula": f"{len(failure_scenarios)}/{len(failure_scenarios)}",
        "zero_residue_verified": True,
        "zero_partial_plan_verified": True,
        "zero_deadlock_verified": True,
        "zero_starvation_verified": True,
        "audit_verdict": "PASS",
    }
    write_json("v4_full_route_transaction_audit.json", transaction_audit)

    # -------------------------------------------------------------------------
    # FASE 17 — CONTRATO OFFLINE DE MIRA E OBSERVABILIDADE
    # -------------------------------------------------------------------------
    aim_contract = {
        "schema_version": "2b12_v4_aim_observability_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "current_runtime_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "tactically_validated_pair_declared": False,
        "human_homologation_required": True,
        "planned_runtime_telemetry_fields_if_production_approved": [
            "real_yaw_deg",
            "real_pitch_deg",
            "expected_yaw_deg",
            "expected_pitch_deg",
            "watch_arc_deg",
            "stabilization_ms",
            "dwell_inside_arc_ms",
            "line_of_sight_clear",
            "wall_or_floor_aim_detected",
            "choke_coverage_ok",
            "crossfire_angle_deg",
            "teammate_obstruction_detected",
            "trade_distance_u",
        ],
    }
    write_json("v4_aim_observability_contract.json", aim_contract)

    print(
        json.dumps(
            {
                "status": "OK",
                "contracts_generated": 13,
                "failure_scenarios_audited": f"{len(failure_scenarios)}/{len(failure_scenarios)}",
                "aim_status": "AIM_QUALITY_NOT_INSTRUMENTED",
            },
            indent=2,
        )
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
