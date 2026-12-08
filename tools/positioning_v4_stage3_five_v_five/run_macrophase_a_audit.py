#!/usr/bin/env python3
"""
Stage 3 — Macrofase A: Auditoria de Baseline CT Stage 2, Matriz de Pre-Requisitos TR Full-Team
e Selamento dos Artefatos de Entrada em stage3_bot_only_5v5_v1/.
"""
from __future__ import annotations

import datetime as dt
import hashlib
import json
import subprocess
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
TP_DIR = REPO / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner"
S2_MASTER = TP_DIR / "stage2_master_v1"
OUT_DIR = TP_DIR / "stage3_bot_only_5v5_v1"

SERVER_DLL = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
LOCAL_DLL = REPO / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
MP_PATH = REPO / "src/CsBotManager/MapProfiles/de_mirage.json"
NAV_PATH = REPO / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json"

R8_EXPECTED = "1bb4645085ce2f350e3b20214bbf442d6114e83133f6d313f9ab7e71f2b86626"
S2_CAND_EXPECTED = "af037ebcc7764e561b63dc1b15db12e4e907ba44d01092b4ba2b6ac514a23e7c"


def sha256(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for b in iter(lambda: f.read(1 << 20), b""):
            h.update(b)
    return h.hexdigest()


def write_json(p: Path, obj: object) -> None:
    p.write_text(json.dumps(obj, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def count_cs2() -> int:
    r = subprocess.run(["powershell", "-NoProfile", "-Command", "(Get-Process cs2 -ErrorAction SilentlyContinue | Measure-Object).Count"], capture_output=True, text=True, check=False)
    return int(r.stdout.strip() or "0")


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    now = dt.datetime.now(dt.timezone.utc).isoformat()

    cs2_n = count_cs2()
    srv_sha = sha256(SERVER_DLL)
    cand_sha = sha256(LOCAL_DLL)
    mp_sha = sha256(MP_PATH)
    nav_sha = sha256(NAV_PATH)
    assert cs2_n == 0, f"cs2 active: {cs2_n}"
    assert srv_sha == R8_EXPECTED, f"Server not R8: {srv_sha}"
    assert cand_sha == S2_CAND_EXPECTED, f"Stage 2 candidate mismatch: {cand_sha}"

    s2_matrix = json.loads((S2_MASTER / "stage2_final_certification_matrix.json").read_text(encoding="utf-8"))
    assert s2_matrix["verdict"] == "STAGE_2_CT_FULL_TEAM_CERTIFIED"

    entry_baseline = {
        "schema_version": "stage3_entry_baseline_v1",
        "generated_at_utc": now,
        "status_classification": "OBSERVED",
        "stage_2_ct_full_team_certified": True,
        "stage_3_status": "IN_PROGRESS",
        "stage_4_status": "NOT_STARTED",
        "stage_5_status": "NOT_STARTED",
        "stage_6_status": "NOT_STARTED",
        "stage_2_candidate_dll_sha256": cand_sha,
        "server_baseline_version": "R8",
        "server_dll_sha256": srv_sha,
        "de_mirage_map_profile_sha256": mp_sha,
        "de_mirage_nav_graph_sha256": nav_sha,
        "cs2_processes_at_entry": cs2_n,
        "governance": {
            "production_promotion": False,
            "aim_quality": "NOT_INSTRUMENTED",
            "human_homologation": "NOT_EXECUTED",
            "stage_3_physical_validation": "NOT_EXECUTED",
        },
    }
    write_json(OUT_DIR / "stage3_entry_baseline.json", entry_baseline)

    auth_matrix = {
        "schema_version": "stage3_authorization_matrix_v1",
        "generated_at_utc": now,
        "authorized_true": [
            "STAGE_3_AUTONOMOUS_COMPLETION_AUTHORIZED",
            "STAGE_3_BASELINE_AUDIT_AUTHORIZED",
            "TR_FULL_TEAM_PREREQUISITE_AUDIT_AUTHORIZED",
            "TR_FULL_TEAM_PREREQUISITE_COMPLETION_AUTHORIZED",
            "TR_FULL_TEAM_OFFLINE_CERTIFICATION_AUTHORIZED",
            "TR_FULL_TEAM_PHYSICAL_CERTIFICATION_AUTHORIZED",
            "STAGE_2_CANDIDATE_BASELINE_CONSOLIDATION_AUTHORIZED",
            "TEMPORARY_CANDIDATE_DLL_DEPLOY_AUTHORIZED",
            "TEMPORARY_PROBE_PLUGIN_CREATION_AUTHORIZED",
            "TEMPORARY_PROBE_PLUGIN_BUILD_AUTHORIZED",
            "TEMPORARY_PROBE_PLUGIN_DEPLOY_AUTHORIZED",
            "TEMPORARY_SERVER_START_AUTHORIZED",
            "BOT_ONLY_5V5_PHYSICAL_RUNS_AUTHORIZED",
            "PHYSICAL_TELEMETRY_COLLECTION_AUTHORIZED",
            "AUTOMATIC_R8_ROLLBACK_AUTHORIZED",
            "STAGE_3_OFFLINE_IMPLEMENTATION_AUTHORIZED",
            "STAGE_3_TEST_IMPLEMENTATION_AUTHORIZED",
            "STAGE_3_LOCAL_REMEDIATION_AUTHORIZED",
            "STAGE_3_PHYSICAL_REMEDIATION_AUTHORIZED",
            "ISOLATED_MUTATION_SANDBOX_AUTHORIZED",
            "ISOLATED_ROLLBACK_REHEARSAL_AUTHORIZED",
            "INDEPENDENT_AUDIT_AUTHORIZED",
            "SKEPTIC_STRICT_AUTHORIZED",
            "TR_COORDINATION_CODE_MUTATION_AUTHORIZED",
            "CT_COORDINATION_CODE_MUTATION_AUTHORIZED",
            "FIVE_V_FIVE_INTEGRATION_CODE_MUTATION_AUTHORIZED",
            "ROUND_EVENT_COORDINATION_MUTATION_AUTHORIZED",
            "PLANT_POSTPLANT_RETAKE_MUTATION_AUTHORIZED",
        ],
        "prohibited_false": [
            "PRODUCTION_PROMOTION_AUTHORIZED",
            "MIXED_HUMAN_BOT_COORDINATION_AUTHORIZED",
            "HUMAN_HOMOLOGATION_AUTHORIZED",
            "STAGE_4_AUTHORIZED",
            "STAGE_5_AUTHORIZED",
            "STAGE_6_AUTHORIZED",
        ],
        "max_autonomous_remediation_cycles_per_gate": 3,
    }
    write_json(OUT_DIR / "stage3_authorization_matrix.json", auth_matrix)

    contract_freeze = {
        "schema_version": "stage3_contract_freeze_v1",
        "generated_at_utc": now,
        "frozen_invariants": [
            "NAVMESH_IMMUTABLE (25f7d22beaf5fb85f9ff14f3f6f675786c2aaf3303e7325af22023d8cc062c13)",
            "SV_STEPSIZE_IMMUTABLE (18.0u)",
            "NO_UNAUTHORIZED_SPECIAL_MOVEMENT (jump, crouch-jump, vault, boost, noclip, post-RUN_STARTED teleport)",
            "PORTAL_CHAIN_ARCHITECTURE_PRESERVED (1451->1449->1448->1445->1446; legacy 1451->1449 superseded)",
            "CT_GLOBAL_DEADLINE_18_0S_FROZEN",
            "CT_BASELINE_STANDARD_2A_1MID_2B_FROZEN",
            "CT_FIVE_CERTIFIED_SPOTS_STAGE2_PRESERVED",
            "MOVEMENT_AUTHORITY_EXCLUSIVE_SINGLE_WRITER_PER_SLOT",
            "DENOMINATOR_INTEGRITY_NO_FAILURE_DISCARD_NO_BUILD_MIXING",
            "AIM_QUALITY_NOT_INSTRUMENTED",
            "NO_PRODUCTION_PROMOTION_NO_HUMAN_HOMOLOGATION_NO_STAGE_4",
        ],
    }
    write_json(OUT_DIR / "stage3_contract_freeze.json", contract_freeze)

    dep_graph = {
        "schema_version": "stage3_dependency_graph_v1",
        "generated_at_utc": now,
        "macrophases": [
            {"id": "A", "name": "Baseline CT & TR Prerequisite Audit", "depends_on": []},
            {"id": "B", "name": "TR Full-Team Baseline Implementation & Offline/Physical Certification", "depends_on": ["A"]},
            {"id": "C", "name": "5v5 TR x CT Integration Architecture (10 slots)", "depends_on": ["B"]},
            {"id": "D", "name": "10-Bot Instrumentation, Offline Tests, Mutation Sensitivity & Rollback Rehearsal", "depends_on": ["C"]},
            {"id": "E_L", "name": "Controlled Contact, Execute A/B vs CT, Plant/Post-Plant, Trade, Member Loss, Rotations, Retake A/B", "depends_on": ["D"]},
            {"id": "M", "name": "Multi-Round 5v5 Physical Stability (>= 30 valid rounds on CS2)", "depends_on": ["E_L"]},
            {"id": "FINAL", "name": "Independent Audit (26 Refutations), Master Artifacts & Skeptic --strict (0/12)", "depends_on": ["M"]},
        ],
    }
    write_json(OUT_DIR / "stage3_dependency_graph.json", dep_graph)

    ct_matrix = {
        "schema_version": "stage3_ct_baseline_matrix_v1",
        "generated_at_utc": now,
        "status_classification": "OBSERVED",
        "stage_2_verdict": s2_matrix["verdict"],
        "stage_2_refutations": f"{s2_matrix['refutations_passed']}/{s2_matrix['refutations_total']}",
        "requirements": [
            {"item": "CT_FIVE_ACTIVE_SPOTS_2A_1MID_2B", "status": "CERTIFIED", "evidence": "PositioningV4CtStage2CertifiedScope (5 spots: a_triple_box_hold, ct_retake_a_ticket_hold_ramp, mid_connector_top_hold_underpass, ct_b_site_market_crossfire_1868, ct_retake_b_kitchen_entry)"},
            {"item": "MARKET_DOOR_PORTAL_CHAIN_PHYSICAL", "status": "CERTIFIED", "evidence": "Gate 4A 22/22 PASS, Gate 4B 175/175 PASS"},
            {"item": "SECOND_B_SPOT_1868_AND_PAIR_B", "status": "CERTIFIED", "evidence": "Macrofase E 20/20 solo + 20/20 pair B PASS"},
            {"item": "CT_FULL_TEAM_PHYSICAL_10_ROUNDS", "status": "CERTIFIED", "evidence": "10/10 rounds, 50/50 handoffs, P95=11.1094s, max=14.0625s, blocking=0"},
            {"item": "MOVEMENT_AUTHORITY_AND_RESET", "status": "CERTIFIED", "evidence": "80/80 PositioningV4CtFullTeamStage2Tests + 116/116 PositioningV4 blast radius"},
        ],
    }
    write_json(OUT_DIR / "stage3_ct_baseline_matrix.json", ct_matrix)

    tr_matrix = {
        "schema_version": "stage3_tr_prerequisite_matrix_v1",
        "generated_at_utc": now,
        "status_classification": "OBSERVED",
        "audit_conclusion": "INCOMPLETE_REQUIRES_MACROPHASE_B_COMPLETION",
        "requirements": [
            {"item": "TR_SINGLE_AND_TWO_BOT_STAGE1", "status": "CERTIFIED", "evidence": "PositioningV4TeamPlannerAndCoordinator.cs (SUPPORT/LURK 2-bot baseline R8)"},
            {"item": "TR_THREE_BOT_SUPPORT", "status": "ABSENT", "evidence": "Stage 1 planner hardcoded SlotA/SlotB only"},
            {"item": "TR_FIVE_BOT_FULL_TEAM_PLANNER", "status": "ABSENT", "evidence": "No 5-bot TR planner or coordinator exists yet"},
            {"item": "TR_ROLES_ENTRY1_ENTRY2_SUPPORT_LURK_CARRIER", "status": "ABSENT", "evidence": "ENTRY and BOMB_CARRIER explicitly excluded in Stage 1 PositioningV4TeamPlanner line 116"},
            {"item": "TR_EXECUTE_A_BASELINE_5_BOTS", "status": "ABSENT", "evidence": "Needs implementation and offline+physical certification in Macrofase B"},
            {"item": "TR_EXECUTE_B_BASELINE_5_BOTS", "status": "ABSENT", "evidence": "Needs implementation and offline+physical certification in Macrofase B"},
            {"item": "TR_FIVE_BOT_SPAWN_EGRESS_AND_SPACING", "status": "ABSENT", "evidence": "Needs 5-bot spawn scheduler & egress validation in Macrofase B"},
            {"item": "TR_PLANT_AND_POST_PLANT_BASELINE", "status": "ABSENT", "evidence": "Needs bomb carrier ownership, plant target validation, drop/pickup and post-plant assignments"},
            {"item": "TR_MEMBER_LOSS_5_ROLES_AND_RESET", "status": "ABSENT", "evidence": "Needs member loss replanning for all 5 TR roles and round cleanup"},
        ],
    }
    write_json(OUT_DIR / "stage3_tr_prerequisite_matrix.json", tr_matrix)

    contract_md = "\n".join([
        "# Stage 3 — Master Execution Contract (`STAGE_3_BOT_ONLY_5V5_TR_CT_CERTIFIED`)",
        "",
        f"- **Generated UTC:** `{now}`",
        f"- **Entry Baseline:** `STAGE_2_CT_FULL_TEAM_CERTIFIED = true`, `CAND_SHA256 = {cand_sha}`, `SERVER_R8 = {srv_sha}`, `cs2 = {cs2_n}`",
        "- **TR Prerequisite Audit:** `INCOMPLETE_REQUIRES_MACROPHASE_B_COMPLETION` (Stage 1 TR covers 2 bots `SUPPORT`/`LURK` only; `TR_FULL_TEAM` 5-bot baseline will be completed and certified in Macrofase B before 5v5 integration).",
        "- **Frozen Contracts:** NavMesh, `sv_stepsize=18.0u`, PortalChain `1451->1446`, CT deadline `18.0s`, `STANDARD_2A_1MID_2B`, 5 CT spots, exclusive `MovementAuthority`, zero failure discard, `AIM_QUALITY=NOT_INSTRUMENTED`, `PRODUCTION_PROMOTION=false`, `HUMAN_HOMOLOGATION=NOT_EXECUTED`, `STAGE_4=NOT_STARTED`.",
        "",
    ])
    (OUT_DIR / "stage3_master_execution_contract.md").write_text(contract_md, encoding="utf-8")

    print(json.dumps({
        "macrophase_a": "PASS",
        "ct_baseline": "CERTIFIED",
        "tr_prerequisite": "INCOMPLETE_REQUIRES_MACROPHASE_B",
        "artifacts_created": 7,
    }))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
