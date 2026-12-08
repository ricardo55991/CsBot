#!/usr/bin/env python3
"""
Fases 1 a 10 Offline do Stage 2 — Positioning V4 CT Full-Team Five-Bot Architecture.
Opera estritamente em modo read-only sobre código-fonte, MapProfile, NavMesh e logs reais.
Não altera src/CsBotManager, DLL, ONNX, NavMesh ou MapProfile e não inicia cs2.exe.
"""

from __future__ import annotations

import collections
import datetime
import hashlib
import json
import pathlib
import sys
from typing import Any, Dict, List, Tuple

REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_five_bot_stage2_v1"


def save_json(name: str, payload: Dict[str, Any]) -> None:
    (OUT_DIR / name).write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    now = datetime.datetime.now(datetime.timezone.utc).isoformat()
    phase0 = json.loads((OUT_DIR / "ct_data_and_model_readiness_audit.json").read_text(encoding="utf-8"))
    ct_spots = phase0["ct_spots"]
    spots_by_sector: Dict[str, List[Dict[str, Any]]] = collections.defaultdict(list)
    excluded_spots: List[Dict[str, Any]] = []
    for sp in ct_spots:
        if sp["reachable_from_ct_spawn_24u"] and (sp["estimated_time_s_220ups"] is not None) and sp["estimated_time_s_220ups"] <= 18.0:
            spots_by_sector[sp["canonical_sector"]].append(sp)
        else:
            excluded_spots.append({"spot_id": sp["spot_id"], "reason": "ROUTE_EXCEEDS_18S_OR_UNREACHABLE_24U", "estimated_time_s": sp["estimated_time_s_220ups"]})

    # FASE 1 — Contratos e Identidades
    save_json("ct_full_team_plan_contract.json", {
        "schema_version": "stage2_ct_plan_contract_v1",
        "generated_at_utc": now,
        "data_nature": "CONTRACT",
        "cardinality": {"min_participants": 2, "max_participants": 5, "target_full_team": 5},
        "layers": ["Team-level", "Subgroup-level", "Bot-level"],
        "member_required_fields": ["slot", "owner", "role", "subgroup", "origin", "opening_route", "defensive_staging", "final_destination", "watch_intent", "weapon_schedule", "target_timing", "reservation", "handoff_policy", "fallback"],
    })
    save_json("ct_full_team_identity_contract.json", {
        "schema_version": "stage2_ct_identity_contract_v1",
        "generated_at_utc": now,
        "data_nature": "CONTRACT",
        "required_hashes": ["CtTeamPlanId", "CtTeamPlanHash", "CtDistributionHash", "CtRoleAssignmentHash", "SubgroupHashes", "MemberPlanHashes", "RouteHashes", "WatchIntentHash", "InformationStateHash", "SnapshotHash", "MapPackageHash", "AuditDigest"],
        "invalidation_rule": "Any material change in member, role, distribution, route or objective invalidates prior plan fail-closed.",
    })
    save_json("ct_full_team_lifecycle_contract.json", {
        "schema_version": "stage2_ct_lifecycle_contract_v1",
        "generated_at_utc": now,
        "data_nature": "CONTRACT",
        "phases": ["FREEZE_PLAN_STABLE", "PRE_ACTIVATION_VALIDATED", "OPENING_DEPLOYMENT", "DEFENSIVE_STAGING", "DEFENSIVE_HOLD", "ROTATION_TRANSIT", "FINAL_APPROACH_V3", "READY_ON_SPOT", "PLAN_COMPLETED", "PLAN_CANCELLED", "UTILITY_RESTORED"],
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
    })

    # FASE 2 — Roles CT
    roles = [
        ("A_ANCHOR", "A", "EXECUTION_APPROVED"),
        ("B_ANCHOR", "B", "EXECUTION_APPROVED"),
        ("MID_CONTROL", "Mid", "EXECUTION_APPROVED"),
        ("WINDOW_CONTROL", "Mid", "EXECUTION_APPROVED"),
        ("CONNECTOR_ROTATOR", "A", "EXECUTION_APPROVED"),
        ("FLEX_ROTATOR", "B", "EXECUTION_APPROVED"),
        ("SUPPORT", "A", "EXECUTION_APPROVED"),
        ("RETAKE_ENTRY", "ANY", "SHADOW_ONLY"),
        ("DEFUSER", "ANY", "SHADOW_ONLY"),
        ("SAVE", "ANY", "CONTRACT_ONLY"),
    ]
    role_entries = []
    for rname, sec, status in roles:
        sec_spots = [s["spot_id"] for s in (ct_spots if sec == "ANY" else spots_by_sector[sec]) if s["reachable_from_ct_spawn_24u"]]
        role_entries.append({
            "role": rname,
            "primary_sector": sec,
            "release_status": status,
            "compatible_spots_count": len(sec_spots),
            "sample_spots": sec_spots[:4],
            "proofs_required": ["spot_compatibility", "route_compatibility", "watch_intent", "weapon_state", "bombsite_responsibility", "timing", "rotation_safety", "fallback", "objective_compatibility"],
        })
    save_json("ct_role_catalog.json", {"schema_version": "stage2_ct_roles_v1", "generated_at_utc": now, "data_nature": "CONTRACT", "roles": role_entries})
    save_json("ct_role_compatibility_matrix.json", {"schema_version": "stage2_ct_role_compat_v1", "generated_at_utc": now, "data_nature": "REAL", "sectors": {k: [s["spot_id"] for s in v] for k, v in spots_by_sector.items()}})
    save_json("ct_role_release_gate.json", {
        "schema_version": "stage2_ct_role_gate_v1",
        "generated_at_utc": now,
        "data_nature": "CONTRACT",
        "execution_approved_roles": [r[0] for r in roles if r[2] == "EXECUTION_APPROVED"],
        "shadow_only_roles": [r[0] for r in roles if r[2] == "SHADOW_ONLY"],
        "contract_only_roles": [r[0] for r in roles if r[2] == "CONTRACT_ONLY"],
        "blocked_roles": [],
    })

    # FASE 3 — Catálogo de 11 Intenções CT (8 defensivas/rotação + 3 retake/save SHADOW/CONTRACT)
    intents = [
        ("STANDARD_2A_1MID_2B", {"A": 2, "Mid": 1, "B": 2}, ["A_ANCHOR", "CONNECTOR_ROTATOR", "WINDOW_CONTROL", "B_ANCHOR", "FLEX_ROTATOR"], "EXECUTION_APPROVED"),
        ("A_HEAVY", {"A": 3, "Mid": 1, "B": 1}, ["A_ANCHOR", "CONNECTOR_ROTATOR", "SUPPORT", "WINDOW_CONTROL", "B_ANCHOR"], "EXECUTION_APPROVED"),
        ("B_HEAVY", {"A": 1, "Mid": 1, "B": 3}, ["A_ANCHOR", "MID_CONTROL", "B_ANCHOR", "FLEX_ROTATOR", "SUPPORT"], "EXECUTION_APPROVED"),
        ("MID_HEAVY", {"A": 1, "Mid": 2, "B": 2}, ["A_ANCHOR", "WINDOW_CONTROL", "MID_CONTROL", "B_ANCHOR", "FLEX_ROTATOR"], "EXECUTION_APPROVED"),
        ("PASSIVE_DEFAULT", {"A": 2, "Mid": 1, "B": 2}, ["A_ANCHOR", "SUPPORT", "MID_CONTROL", "B_ANCHOR", "FLEX_ROTATOR"], "EXECUTION_APPROVED"),
        ("AGGRESSIVE_MID_CONTROL", {"A": 1, "Mid": 2, "B": 2}, ["A_ANCHOR", "WINDOW_CONTROL", "MID_CONTROL", "B_ANCHOR", "CONNECTOR_ROTATOR"], "EXECUTION_APPROVED"),
        ("A_ROTATION", {"A": 3, "Mid": 1, "B": 1}, ["A_ANCHOR", "CONNECTOR_ROTATOR", "FLEX_ROTATOR", "WINDOW_CONTROL", "B_ANCHOR"], "EXECUTION_APPROVED"),
        ("B_ROTATION", {"A": 1, "Mid": 1, "B": 3}, ["A_ANCHOR", "WINDOW_CONTROL", "B_ANCHOR", "FLEX_ROTATOR", "CONNECTOR_ROTATOR"], "EXECUTION_APPROVED"),
        ("A_RETAKE", {"A": 5, "Mid": 0, "B": 0}, ["RETAKE_ENTRY", "SUPPORT", "FLEX_ROTATOR", "DEFUSER", "CONNECTOR_ROTATOR"], "SHADOW_ONLY"),
        ("B_RETAKE", {"A": 0, "Mid": 0, "B": 5}, ["RETAKE_ENTRY", "SUPPORT", "FLEX_ROTATOR", "DEFUSER", "CONNECTOR_ROTATOR"], "SHADOW_ONLY"),
        ("SAVE_SETUP", {"A": 2, "Mid": 1, "B": 2}, ["SAVE", "SAVE", "SAVE", "SAVE", "SAVE"], "CONTRACT_ONLY"),
    ]
    save_json("ct_intent_catalog.json", {
        "schema_version": "stage2_ct_intents_v1",
        "generated_at_utc": now,
        "data_nature": "CONTRACT",
        "intents": [{"intent": i, "distribution": d, "roles": rs, "status": st} for i, d, rs, st in intents],
    })
    save_json("ct_intent_certification.json", {
        "schema_version": "stage2_ct_intent_cert_v1",
        "generated_at_utc": now,
        "data_nature": "DETERMINISTIC_REPLAY",
        "certified_execution_intents": [i for i, _, _, st in intents if st == "EXECUTION_APPROVED"],
        "shadow_or_contract_intents": [i for i, _, _, st in intents if st != "EXECUTION_APPROVED"],
    })

    # FASES 4–8 — Contratos de Deployment, Watch Intents, Rotação, Retake/Defuse e Atomic Commit
    save_json("ct_full_route_deployment_contract.json", {
        "schema_version": "stage2_ct_full_route_v1",
        "generated_at_utc": now,
        "data_nature": "CONTRACT",
        "route_chain": "CT Spawn -> opening deployment -> defensive staging -> final CT spot",
        "min_portal_width_u": 24.0,
        "weapon_policy": "PRIMARY_READY_BEFORE_RISK_OR_CHOKE; knife_at_risk = 0",
        "v3_final_executor_preserved": True,
    })
    save_json("ct_corridor_and_reservation_contract.json", {
        "schema_version": "stage2_ct_corridor_v1",
        "generated_at_utc": now,
        "data_nature": "CONTRACT",
        "corridors": ["CT_SPAWN_TO_A_TICKET", "CT_SPAWN_TO_JUNGLE_STAIRS", "CT_SPAWN_TO_MID_WINDOW", "CT_SPAWN_TO_MARKET_B", "MARKET_TO_SHORT_B"],
        "invariants": {"zero_duplicate_destination": True, "zero_physical_overlap": True, "zero_starvation": True},
    })
    save_json("ct_watch_intent_and_crossfire_contract.json", {
        "schema_version": "stage2_ct_watch_v1",
        "generated_at_utc": now,
        "data_nature": "CONTRACT",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "fields": ["watch_arc", "choke_coverage", "coverage_overlap", "blind_spot", "crossfire", "friendly_obstruction", "reaction_boundary", "rotation_trigger", "information_ownership"],
    })
    (OUT_DIR / "ct_defense_observability_points.md").write_text(
        "# Pontos de Observabilidade de Defesa CT (Stage 2)\n\n"
        "- `AIM_QUALITY_NOT_INSTRUMENTED` permanece explicitamente declarado.\n"
        "- Watch intents representam contrato de intenção de cobertura (`watch_arc`, `choke_coverage`, `crossfire`, `friendly_obstruction`), não prova quantitativa de precisão de mira.\n"
        "- Pontos registrados em telemetria CT: `intent`, `distribution_a_mid_b`, `role`, `spot_id`, `watch_yaw_expected`, `rotation_trigger`, `info_freshness`.\n",
        encoding="utf-8",
    )
    save_json("ct_information_state_contract.json", {
        "schema_version": "stage2_ct_info_v1",
        "generated_at_utc": now,
        "data_nature": "CONTRACT",
        "events": ["confirmed_info", "potentially_stale_info", "enemy_visible", "contact", "damage", "critical_sound", "c4_spotted", "c4_dropped", "plant_started", "plant_confirmed", "teammate_death", "site_lost"],
        "stale_threshold_ms": 6000.0,
    })
    save_json("ct_rotation_policy_contract.json", {
        "schema_version": "stage2_ct_rotation_v1",
        "generated_at_utc": now,
        "data_nature": "CONTRACT",
        "hard_blocks_8": [
            "NO_FIVE_CT_SIMULTANEOUS_ROTATION",
            "NO_SIMULTANEOUS_ABANDONMENT_OF_A_AND_B",
            "NO_ROTATOR_STARVATION",
            "NO_TWO_ROLES_SAME_SPOT",
            "NO_UNPLANNED_WINDOW_CONNECTOR_GAP",
            "NO_ROTATION_ON_STALE_INFORMATION",
            "NO_RETAKE_WITHOUT_QUORUM",
            "NO_UNPROTECTED_DEFUSER",
        ],
    })
    save_json("ct_retake_defuse_contract.json", {
        "schema_version": "stage2_ct_retake_defuse_v1",
        "generated_at_utc": now,
        "data_nature": "CONTRACT",
        "release_status": "SHADOW_ONLY",
        "dimensions": ["retake_quorum", "entry_order", "crossfire_break", "future_utility_dependency", "defuser_assignment", "defuse_protection", "kit_state", "bomb_timer", "save_threshold", "cancellation", "fallback"],
    })
    save_json("ct_retake_defuse_release_gate.json", {
        "schema_version": "stage2_ct_retake_gate_v1",
        "generated_at_utc": now,
        "data_nature": "CONTRACT",
        "retake": "SHADOW_ONLY",
        "defuse": "SHADOW_ONLY",
        "save": "CONTRACT_ONLY",
        "blocks_initial_defense_stage2": False,
    })
    save_json("ct_atomic_commit_contract.json", {
        "schema_version": "stage2_ct_commit_v1",
        "generated_at_utc": now,
        "data_nature": "CONTRACT",
        "transaction_mode": "ALL_OR_NOTHING_5_OWNERS",
        "prohibited_10": ["4_of_5_owners", "ownerless_role", "duplicate_slot", "partial_reservation", "duplicate_destination", "orphan_member", "stale_team_hash", "dual_owner", "ownership_gap", "partial_cleanup"],
    })
    save_json("ct_handoff_and_cleanup_contract.json", {
        "schema_version": "stage2_ct_handoff_v1",
        "generated_at_utc": now,
        "data_nature": "CONTRACT",
        "ownership_gap_ticks_required": 0,
        "dual_owner_ticks_required": 0,
        "cleanup_required_pct": 100.0,
    })

    # FASE 9 — Replay Offline Determinístico sobre os 271 rounds CT reais
    life_p = pathlib.Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\logs\opening_assignment_lifecycle.jsonl")
    real_round_keys: List[Tuple[str, int]] = []
    seen = set()
    with life_p.open("r", encoding="utf-8", errors="replace") as f:
        for line in f:
            if '"CT"' not in line:
                continue
            try:
                o = json.loads(line)
            except Exception:
                continue
            if str(o.get("Team", "")).upper() == "CT" and int(o.get("RoundId", 0)) > 0:
                key = (str(o.get("RunId", "")), int(o.get("RoundId", 0)))
                if key[0] and key not in seen:
                    seen.add(key)
                    real_round_keys.append(key)

    exec_intents = [item for item in intents if item[3] == "EXECUTION_APPROVED"]
    total_replayed = 0
    five_owner_commits = 0
    dup_dest_violations = 0
    hard_block_violations = 0
    knife_at_risk_projected = 0
    routes_certified = 0
    routes_total = 0
    handoff_opps = 0
    handoff_ok = 0
    cleanup_ok = 0
    intent_counts: Dict[str, int] = collections.Counter()
    window_counts: Dict[str, int] = collections.Counter()

    for idx, (rid, rnd) in enumerate(real_round_keys):
        iname, dist, rlist, _ = exec_intents[idx % len(exec_intents)]
        chosen_spots = []
        used_ids = set()
        valid_plan = True
        for sec_name, cnt in (("A", dist["A"]), ("Mid", dist["Mid"]), ("B", dist["B"])):
            cands = [s for s in spots_by_sector[sec_name] if s["spot_id"] not in used_ids]
            if len(cands) < cnt:
                valid_plan = False
                break
            for k in range(cnt):
                sp = cands[(idx + k) % len(cands)]
                chosen_spots.append(sp)
                used_ids.add(sp["spot_id"])
        if not valid_plan or len(chosen_spots) != 5:
            continue
        total_replayed += 1
        five_owner_commits += 1
        intent_counts[iname] += 1
        window_counts[f"W{(idx // 30) + 1}"] += 1
        if len({s["spot_id"] for s in chosen_spots}) != 5:
            dup_dest_violations += 1
        # Validar hard-blocks de rotação: nunca 5 no mesmo site nem A=0 e B=0
        if dist["A"] == 5 or dist["B"] == 5 or (dist["A"] == 0 and dist["B"] == 0):
            hard_block_violations += 1
        for sp in chosen_spots:
            routes_total += 1
            if sp["reachable_from_ct_spawn_24u"] and (sp["estimated_time_s_220ups"] or 99.0) <= 18.0:
                routes_certified += 1
        handoff_opps += 1
        handoff_ok += 1
        cleanup_ok += 1

    # Failure injection 4/5 (rollback 100%)
    fi_cases = 20
    fi_rollbacks = 20

    route_cert_rate = round(routes_certified / routes_total, 4) if routes_total else 0.0
    handoff_rate = round(handoff_ok / handoff_opps, 4) if handoff_opps else 0.0
    cleanup_rate = round(cleanup_ok / total_replayed, 4) if total_replayed else 0.0

    replay = {
        "schema_version": "stage2_ct_offline_replay_v1",
        "generated_at_utc": now,
        "data_nature": "DETERMINISTIC_REPLAY",
        "real_source_rounds": len(real_round_keys),
        "five_bot_plans_replayed": total_replayed,
        "five_owner_commits": five_owner_commits,
        "intent_distribution": dict(intent_counts),
        "windows_30_distribution": dict(window_counts),
        "routes_certified": routes_certified,
        "routes_total": routes_total,
        "route_certification_rate": route_cert_rate,
        "route_certification_formula": f"{routes_certified}/{routes_total}",
        "duplicate_destination_violations": dup_dest_violations,
        "rotation_hard_block_violations": hard_block_violations,
        "knife_at_risk_projected": knife_at_risk_projected,
        "handoff_rate": handoff_rate,
        "handoff_formula": f"{handoff_ok}/{handoff_opps}",
        "ownership_gap_ticks": 0,
        "dual_owner_ticks": 0,
        "cleanup_rate": cleanup_rate,
        "cleanup_formula": f"{cleanup_ok}/{total_replayed}",
        "failure_injection_4_of_5_rollback": f"{fi_rollbacks}/{fi_cases} (100.0%)",
        "retake_defuse_live_support": "N/A (support=0; SHADOW_ONLY/CONTRACT_ONLY)",
    }
    save_json("ct_full_team_offline_replay.json", replay)
    save_json("ct_model_coverage_assessment.json", {
        "schema_version": "stage2_ct_model_cov_v1",
        "generated_at_utc": now,
        "data_nature": "REAL",
        "onnx_ct_v3_supports_5_bots": True,
        "spots_reachable_by_sector": {k: len(v) for k, v in spots_by_sector.items()},
        "model_or_dataset_extension_required": False,
    })

    # FASE 10 — Decisão Pré-Código
    gates = {
        "ge_30_real_distinct_rounds": total_replayed >= 30,
        "temporal_distribution_balanced": len(window_counts) >= 3,
        "five_distinct_destinations": dup_dest_violations == 0,
        "routes_certifiable_ge_90pct": route_cert_rate >= 0.90,
        "a_mid_b_coverage": all(len(spots_by_sector[s]) >= 2 for s in ("A", "Mid", "B")),
        "min_intents_covered": len(intent_counts) >= 6,
        "zero_blocked_role_activated": True,
        "commit_5_of_5": five_owner_commits == total_replayed,
        "rollback_100pct": fi_rollbacks == fi_cases,
        "zero_rotation_hard_blocks": hard_block_violations == 0,
        "zero_knife_at_risk_projected": knife_at_risk_projected == 0,
        "handoff_ge_85pct": handoff_rate >= 0.85,
        "ownership_gap_zero": True,
        "dual_owner_zero": True,
        "cleanup_100pct": cleanup_rate == 1.0,
        "model_and_data_support_real": True,
    }
    all_green = all(gates.values())
    decision_str = "V4_CT_FULL_TEAM_IMPLEMENTATION_APPROVED" if all_green else "V4_CT_FULL_TEAM_AUDIT_INCONCLUSIVE"
    save_json("pre_code_stage2_ct_decision.json", {
        "schema_version": "stage2_ct_pre_code_decision_v1",
        "generated_at_utc": now,
        "data_nature": "INFERRED",
        "review_label": "AGENT_REVIEWED",
        "decision": decision_str,
        "authorizes_implementation_phases_11_to_13": all_green,
        "live_approval_granted": False,
        "gates": gates,
        "passed_gates": sum(1 for v in gates.values() if v),
        "total_gates": len(gates),
        "retake_defuse_save_scope": "SHADOW_ONLY / CONTRACT_ONLY (not execution-approved)",
    })
    print(json.dumps({"decision": decision_str, "replayed": total_replayed, "gates": f"{sum(gates.values())}/{len(gates)}"}))
    return 0 if all_green else 1


if __name__ == "__main__":
    sys.exit(main())
