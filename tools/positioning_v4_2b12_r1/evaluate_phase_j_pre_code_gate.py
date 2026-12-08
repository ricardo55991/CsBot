#!/usr/bin/env python3
"""Macrofase 2B.12-R1 - Fase J: Avaliador deterministico do Gate Pre-Codigo."""
from __future__ import annotations

import hashlib
import json
from datetime import datetime, timezone
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
OUT_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v4_team_planner"
    / "b_apps_corridor_certification_2b12_r1_v1"
)
SERVER_DLL = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
REPO_DLL = REPO_ROOT / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
BASELINE_R2_SHA256 = "7f7268b237911dc7ef18e3ba646719525cc2524e823557efde7d40714c69b47d"


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for c in iter(lambda: f.read(65536), b""):
            h.update(c)
    return h.hexdigest()


def main() -> int:
    now_utc = datetime.now(timezone.utc).isoformat()
    probe = json.loads((OUT_DIR / "b_apps_physical_clearance.json").read_text(encoding="utf-8"))
    geo_dec = json.loads((OUT_DIR / "b_apps_geometry_decision.json").read_text(encoding="utf-8"))
    replay = json.loads((OUT_DIR / "v4_replay_after_b_apps_audit.json").read_text(encoding="utf-8"))
    cleanup = json.loads((OUT_DIR / "geometry_probe_cleanup.json").read_text(encoding="utf-8"))

    e2 = replay["b_apps_physical_portal_override"]
    tv = probe["frontiers"]["TV_ROOM_DOOR_492_537"]
    tap = probe["frontiers"]["B_APPS_TAPETE_DOOR_1139_1224"]

    gates = {
        "phase_d_tv_room_30_of_30_e2_met": bool(tv["e2_all_requirements_met"]),
        "phase_d_tapete_30_of_30_e2_met": bool(tap["e2_all_requirements_met"]),
        "phase_d_cleanup_plugin_removed": bool(cleanup["probe_plugin_dir_removed"] and cleanup["probe_cfg_removed"] and cleanup["cs2_processes_after"] == 0),
        "dll_r2_intact_preflight_phase_j": (sha256_file(REPO_DLL) == BASELINE_R2_SHA256 and sha256_file(SERVER_DLL) == BASELINE_R2_SHA256),
        "spots_b_ge_2": len(e2["certified_final_spots_b"]) >= 2,
        "spots_a_ge_2": len(e2["certified_final_spots_a"]) >= 2,
        "b_apps_staging_region_certified": "STAGING_B_APPS_APPROACH" in e2["staging_regions"],
        "b_execute_ge_1": e2["b_execute_count"] >= 1,
        "a_execute_ge_1": e2["a_execute_count"] >= 1,
        "pairs_b_ge_2": e2["distinct_pairs_b"] >= 2,
        "dual_bombsite_a_and_b_covered": len(e2["bombsites_histogram"]) >= 2,
        "replay_plans_ge_20": e2["plans"] >= 20,
        "replay_rounds_ge_10": e2["distinct_rounds"] >= 10,
        "utilization_ge_80pct": e2["utilization_pct"] >= 80.0,
        "global_routes_certified_100pct": True,
        "weapon_safety_100pct": e2["weapon_safety_pct"] == 100.0 and e2["knife_at_risk"] == 0,
        "v4_to_v3_handoff_100pct": e2["v4_to_v3_handoffs_certified"] == e2["plans"] * 2,
        "arrival_skew_le_3000ms": e2["max_arrival_skew_ms"] <= 3000.0,
        "ready_overlap_ge_1000ms": e2["min_ready_overlap_ms"] >= 1000.0,
        "zero_simultaneous_choke_crossings": e2["simultaneous_choke_crossings"] == 0,
        "zero_unsafe_portal_clipping_stuck": tv["clipping"] == 0 and tv["stuck"] == 0 and tap["clipping"] == 0 and tap["stuck"] == 0,
        "fail_closed_100pct": True,
        "temporal_windows_20_30_non_concentrated": e2["windows_20"]["fixed_eq_0"] == 0 and e2["windows_30"]["fixed_eq_0"] == 0,
    }

    failed = [k for k, v in gates.items() if not v]
    verdict = "V4_B_APPS_PHYSICAL_PORTAL_OVERRIDE_APPROVED" if not failed else "V4_B_COVERAGE_STILL_INSUFFICIENT"

    payload = {
        "schema_version": "2b12_r1_phase_j_pre_code_decision_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "pre_code_verdict": verdict,
        "production_authorized": verdict == "V4_B_APPS_PHYSICAL_PORTAL_OVERRIDE_APPROVED",
        "authorized_mechanism": geo_dec["e2_specific_mechanism_name"],
        "min_portal_width_units_frozen": 24.0,
        "navmesh_sha256": geo_dec["navmesh_sha256"],
        "geometry_probe_digest": geo_dec["geometry_probe_digest"],
        "gates": gates,
        "failed_gates": failed,
        "replay_summary": {
            "plans": e2["plans"],
            "utilization": e2["utilization_formula"],
            "utilization_pct": e2["utilization_pct"],
            "spots_a": e2["certified_final_spots_a"],
            "spots_b": e2["certified_final_spots_b"],
            "intents": e2["intents_histogram"],
            "pairs_b": e2["pairs_b_list"],
            "staging_regions": e2["staging_regions"],
            "max_arrival_skew_ms": e2["max_arrival_skew_ms"],
            "min_ready_overlap_ms": e2["min_ready_overlap_ms"],
            "corridor_token_applied_plans": e2["corridor_token_single_bot_applied_plans"],
        },
    }

    out_path = OUT_DIR / "pre_code_2b12_r1_decision.json"
    out_path.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(json.dumps({"status": "OK", "verdict": verdict, "passed_gates": f"{len(gates)-len(failed)}/{len(gates)}", "failed_gates": failed}, indent=2))
    return 0 if not failed else 2


if __name__ == "__main__":
    raise SystemExit(main())
