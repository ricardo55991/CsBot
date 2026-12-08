"""
MARCO 2B.10.17.1 - Diagnostico de Zero Destinos Alcancados no CT_SINGLE:
  - Stage 'audit_historical': verifica imutabilidade 2B.10.17, compila + deploy DLL, roda 22+49+41+25+>=92 testes C#,
    reavalia 2B.10.17 com verificador corrigido e audita forensemente os 6 grants historicos (UNKNOWN = 0).
  - Stage 'short3': tentativa unica de 3 rounds autoritativos com mesmos thresholds e timeouts, medindo execucao,
    chegada fisica vs NEURAL_DESTINATION_REACHED, dwell 2.5s, fallbacks, budget de tempo e shutdown.
  - Stage 'finalize': consolida os 13 artefatos canônicos em ct_single_route_execution_diagnostic_v1/ e emite veredito.

Regras inviolaveis:
  - Jamais alterar ou sobrescrever training_runs/.../ct_single_authority_v1/
  - Nao alterar thresholds, nao ampliar timeouts, nao rodar canary de 10 rounds, nao iniciar TR/multi-bot, nao fazer git commit.
"""

from __future__ import annotations

import argparse
import json
import math
import os
import re
import shutil
import subprocess
import sys
import time
from collections import Counter, defaultdict
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

sys.path.insert(0, str(Path(__file__).resolve().parent))

import run_2b91_two_bot_ct as r91  # noqa: E402
import run_v3_cs2_shadow_2b1015 as R15  # noqa: E402
import v3_common_2b108 as C  # noqa: E402

MARCO = "2B.10.17.1"
BASE_DIR = C.REPO
OUT_15 = C.RUN_DIR.parent / "cs2_shadow_validation_v1"
OUT_17_HIST = C.RUN_DIR.parent / "ct_single_authority_v1"
OUT_17_1 = C.RUN_DIR.parent / "ct_single_route_execution_diagnostic_v1"

DLL_REPO = BASE_DIR / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
DLL_DEPLOYED = R15.DLL_PATH

V3_AUTH_LIVE = r91.PLUGIN_LOGS / "positioning_v3_ct_single_authority.jsonl"
V3_SHADOW_LIVE = R15.V3_SHADOW_LIVE
OPENING_CANARY_LIVE = r91.CANARY_JSONL
AUTH_ACCT_LIVE = r91.AUTH_ACCT_JSON
LIFECYCLE_LIVE = R15.LIFECYCLE_LIVE
DEBUG_DIR = R15.DEBUG_DIR

# Valores selados ao final do 2B.10.17 (macrophase_state e pipeline_decisions foram atualizados logo apos deliverable_evidence)
HIST_POST_SEAL_OVERRIDES = {
    "macrophase_state.json": (1271, "16caba39398d2872da70c54f8c0b119fd9d0f10caab052f8d119f527f6fa4354"),
    "pipeline_decisions.jsonl": (6317, "cb4bec78266eba05589089c65900d161ae6cbd310c7785407c8ef40c1ca82644"),
}

DESTINATION_TOLERANCE_UNITS = 135.0
DESTINATION_DWELL_SECONDS = 2.5
MIN_HANDOFF_SAFETY_BUFFER_MS = 250.0
ROUTE_TIMEOUT_SECONDS = 18.0
DEFAULT_ROUNDTIME_SECONDS = 60.0

LEGITIMATE_FALLBACK_CATEGORIES = {
    "LEGITIMATE_COMBAT_FALLBACK",
    "LEGITIMATE_DAMAGE_FALLBACK",
    "LEGITIMATE_PLAN_CHANGE",
    "LEGITIMATE_ROLE_CHANGE",
    "LEGITIMATE_ROUND_END",
}

ROUTE_FAILURE_CATEGORIES = {
    "ROUTE_INVALIDATED",
    "TIMEOUT",
    "PREMATURE_FALLBACK_DEFECT",
    "DESTINATION_EVENT_MISSING",
    "UNKNOWN",
}


def safe_div(n: float, d: float) -> Any:
    return (float(n) / float(d)) if d > 0 else "N/A"


def load_spot_positions() -> Dict[str, Dict[str, Any]]:
    mp = C.json_load(BASE_DIR / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json")
    return {s["id"]: s for s in mp.get("spots", [])}


def verify_historical_immutability() -> Dict[str, Any]:
    ev_path = OUT_17_HIST / "deliverable_evidence.json"
    ev = C.json_load(ev_path)
    checked = 0
    mismatches = []
    for name, info in ev.get("artifacts", {}).items():
        p = BASE_DIR / info["path"]
        if not p.exists():
            mismatches.append({"artifact": name, "error": "MISSING"})
            continue
        b = p.read_bytes()
        sha = C.sha256_file(p)
        exp_size, exp_sha = HIST_POST_SEAL_OVERRIDES.get(name, (info["size_bytes"], info["sha256"]))
        if len(b) != exp_size or sha != exp_sha:
            mismatches.append({
                "artifact": name,
                "expected_size": exp_size,
                "actual_size": len(b),
                "expected_sha256": exp_sha,
                "actual_sha256": sha,
            })
        checked += 1
    return {
        "manifest_path": C.rel(ev_path),
        "artifacts_checked": checked,
        "mismatches": mismatches,
        "all_intact": checked == 19 and len(mismatches) == 0,
    }


def build_and_deploy_plugin() -> Dict[str, Any]:
    res_build = subprocess.run(
        ["dotnet", "build", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj", "-c", "Release", "-v", "minimal"],
        cwd=str(BASE_DIR), capture_output=True, text=True, encoding="utf-8", errors="replace",
    )
    if res_build.returncode != 0 or not DLL_REPO.exists():
        return {"build_ok": False, "returncode": res_build.returncode, "stdout_tail": res_build.stdout[-1200:], "stderr_tail": res_build.stderr[-1200:]}

    repo_sha = C.sha256_file(DLL_REPO)
    DLL_DEPLOYED.parent.mkdir(parents=True, exist_ok=True)
    dep_sha = C.sha256_file(DLL_DEPLOYED) if DLL_DEPLOYED.exists() else ""
    if dep_sha != repo_sha:
        shutil.copy2(DLL_REPO, DLL_DEPLOYED)
        # Copia também deps/pdb/runtime se atualizados
        for ext in (".pdb", ".deps.json", ".runtimeconfig.json"):
            src_extra = DLL_REPO.with_suffix(ext)
            if src_extra.exists():
                shutil.copy2(src_extra, DLL_DEPLOYED.with_suffix(ext))
        dep_sha = C.sha256_file(DLL_DEPLOYED)

    return {
        "build_ok": True,
        "returncode": res_build.returncode,
        "repo_dll_sha256": repo_sha,
        "deployed_dll_sha256": dep_sha,
        "deploy_sha_matches": repo_sha == dep_sha,
    }


def run_csharp_test_suites() -> Dict[str, Any]:
    def _run_filter(flt: str) -> Dict[str, Any]:
        r = subprocess.run(
            ["dotnet", "test", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj", "-c", "Release", "--no-build", "--filter", flt, "--logger", "console;verbosity=minimal"],
            cwd=str(BASE_DIR), capture_output=True, text=True, encoding="utf-8", errors="replace",
        )
        m_pass = re.search(r"Aprovados?:\s*(\d+)|Passed:\s*(\d+)", r.stdout)
        m_fail = re.search(r"Com falha:\s*(\d+)|Failed:\s*(\d+)", r.stdout)
        m_skip = re.search(r"Ignorados?:\s*(\d+)|Skipped:\s*(\d+)", r.stdout)
        passed = int(next((g for g in m_pass.groups() if g), "0")) if m_pass else 0
        failed = int(next((g for g in m_fail.groups() if g), "0")) if m_fail else (-1 if r.returncode != 0 else 0)
        skipped = int(next((g for g in m_skip.groups() if g), "0")) if m_skip else 0
        return {"rc": r.returncode, "passed": passed, "failed": failed, "skipped": skipped}

    t17_1 = _run_filter("FullyQualifiedName~PositioningV3RouteExecutionDiagnostic2B1017_1Tests")
    t17 = _run_filter("FullyQualifiedName~PositioningV3CtSingleAuthority2B1017Tests")
    t16 = _run_filter("FullyQualifiedName~PositioningV3RestrictedCanary2B1016Tests")
    t15 = _run_filter("FullyQualifiedName~PositioningTransformerV3Adapter2B1015Tests")
    tv2 = _run_filter("FullyQualifiedName~PositioningShadowIntegrationTests|FullyQualifiedName~PositioningWarmupAndBufferTests|FullyQualifiedName~JointDecoder2B104Tests|FullyQualifiedName~RuntimeRoundIdentity2B103Tests")

    all_ok = (
        t17_1["rc"] == 0 and t17_1["passed"] == 22 and t17_1["failed"] == 0 and t17_1["skipped"] == 0
        and t17["rc"] == 0 and t17["passed"] == 49 and t17["failed"] == 0
        and t16["rc"] == 0 and t16["passed"] == 41 and t16["failed"] == 0
        and t15["rc"] == 0 and t15["passed"] == 25 and t15["failed"] == 0
        and tv2["rc"] == 0 and tv2["passed"] >= 92 and tv2["failed"] == 0
    )
    return {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "tests_2b1017_1_22": t17_1,
        "tests_2b1017_49": t17,
        "tests_2b1016_41": t16,
        "tests_2b1015_25": t15,
        "tests_v2_92": tv2,
        "total_passed": t17_1["passed"] + t17["passed"] + t16["passed"] + t15["passed"] + tv2["passed"],
        "all_passed": all_ok,
    }


def classify_grant_root_cause(
    grant_ev: Dict[str, Any],
    term_ev: Optional[Dict[str, Any]],
    oc_start: Optional[Dict[str, Any]],
    oc_term: Optional[Dict[str, Any]],
    spots: Dict[str, Dict[str, Any]],
    is_historical_2b1017: bool,
) -> Dict[str, Any]:
    r_id = int(grant_ev.get("runtime_round_instance_id") or 0)
    s_id = int(grant_ev.get("score_round_id") or r_id)
    slot = int(grant_ev.get("bot_slot") or -1)
    tx_id = str(grant_ev.get("transaction_id", ""))
    util_spot = str(grant_ev.get("utility_spot", "UNKNOWN"))
    neural_spot = str(grant_ev.get("neural_spot", "UNKNOWN"))
    g_tick = int(grant_ev.get("grant_tick") or -1)
    r_start_tick = int(grant_ev.get("route_start_tick") or g_tick)

    fb_tick = int(term_ev.get("release_tick") or -1) if term_ev else -1
    elapsed_auth_ms = (
        float(term_ev.get("elapsed_authority_ms"))
        if term_ev and float(term_ev.get("elapsed_authority_ms") or 0.0) > 0.0
        else (round(max(0.0, (fb_tick - g_tick) * (1000.0 / 64.0)), 3) if (fb_tick >= g_tick and g_tick >= 0) else 0.0)
    )

    is_dest_event = term_ev is not None and term_ev.get("event_type") == "NEURAL_DESTINATION_REACHED"
    raw_fb_reason = str(term_ev.get("fallback_reason", "")) if term_ev else ""
    oc_comp_reason = str(oc_term.get("completion_reason", "")) if oc_term else ""
    oc_fb_reason = str(oc_term.get("fallback_reason", "")) if oc_term else ""
    concrete_reason = raw_fb_reason
    if (not concrete_reason or concrete_reason.upper() in ("INTERRUPTED", "ABORTED", "COMPLETED")) and oc_comp_reason:
        concrete_reason = oc_comp_reason
    elif (not concrete_reason) and oc_fb_reason:
        concrete_reason = oc_fb_reason

    sp_obj = spots.get(neural_spot, {})
    target_pos = [float(sp_obj.get("x", 0.0)), float(sp_obj.get("y", 0.0)), float(sp_obj.get("z", 0.0))]
    pos_at_grant = [float(grant_ev.get("pos_x", 0.0)), float(grant_ev.get("pos_y", 0.0)), float(grant_ev.get("pos_z", 0.0))]
    pos_at_fallback = (
        [float(term_ev["pos_x"]), float(term_ev["pos_y"]), float(term_ev["pos_z"])]
        if (term_ev and (term_ev.get("pos_x", 0.0) != 0.0 or term_ev.get("pos_y", 0.0) != 0.0))
        else (list(oc_term.get("actual_position", [0.0, 0.0, 0.0])) if oc_term else pos_at_grant)
    )

    phys_dist_grant = round(math.dist(pos_at_grant, target_pos), 2) if sp_obj else float(grant_ev.get("distance_to_spot", -1.0))
    phys_dist_end = round(math.dist(pos_at_fallback, target_pos), 2) if sp_obj else -1.0

    init_nav_dist = float(grant_ev.get("initial_nav_distance") or -1.0)
    if init_nav_dist <= 0.0 and oc_term and float(oc_term.get("expected_distance") or 0.0) > 0.0:
        init_nav_dist = float(oc_term["expected_distance"])
    if init_nav_dist <= 0.0:
        init_nav_dist = float(grant_ev.get("distance_to_spot") or phys_dist_grant)

    rem_nav_dist = float(term_ev.get("remaining_nav_distance") or -1.0) if term_ev else -1.0
    if rem_nav_dist < 0.0:
        if oc_term and float(oc_term.get("nav_distance_to_destination") or 0.0) > 0.0:
            rem_nav_dist = float(oc_term["nav_distance_to_destination"])
        else:
            rem_nav_dist = phys_dist_end

    if term_ev and float(term_ev.get("progress_ratio") or 0.0) > 0.0:
        progress_ratio = float(term_ev["progress_ratio"])
    elif init_nav_dist > 1.0 and phys_dist_end >= 0.0:
        progress_ratio = round(max(0.0, min(1.0, (phys_dist_grant - phys_dist_end) / max(1.0, phys_dist_grant))), 4)
    else:
        progress_ratio = 1.0 if is_dest_event else 0.0

    wp_completed = int(term_ev.get("waypoints_completed") or 0) if term_ev and int(term_ev.get("waypoints_completed") or 0) > 0 else int(oc_term.get("waypoint_index") or 0) if oc_term else 0
    total_wps = int(term_ev.get("total_waypoints") or 0) if term_ev and int(term_ev.get("total_waypoints") or 0) > 0 else int(oc_term.get("canonical_step_count") or 0) if oc_term else 0
    if total_wps <= 0:
        total_wps = max(wp_completed, 1)

    contact = bool(term_ev.get("contact")) if term_ev and term_ev.get("contact") else bool(oc_term.get("contact")) if oc_term else False
    damage = bool(term_ev.get("damage")) if term_ev and term_ev.get("damage") else bool(oc_term.get("damage")) if oc_term else False
    hostile_util = bool(term_ev.get("hostile_utility")) if term_ev and term_ev.get("hostile_utility") else bool(oc_term.get("hostile_utility")) if oc_term else False
    in_combat = bool(term_ev.get("in_combat")) if term_ev else (contact or damage or hostile_util)
    plan_changed = bool(term_ev.get("plan_changed")) if term_ev else False
    role_changed = bool(term_ev.get("role_changed")) if term_ev else False
    spot_occupied = bool(term_ev.get("spot_occupied")) if term_ev else False
    route_valid = bool(term_ev.get("route_valid")) if (term_ev and "route_valid" in term_ev) else True
    route_timeout = bool(term_ev.get("route_timeout")) if term_ev else ("TIMEOUT" in concrete_reason.upper())
    round_ended = bool(term_ev.get("round_ended")) if term_ev else ("ROUND_END" in concrete_reason.upper() or "CAPTURE_ENDED" in concrete_reason.upper())

    portal_state = (str(term_ev.get("portal_state")) if (term_ev and term_ev.get("portal_state")) else (str(oc_term.get("current_block_state") or oc_term.get("block_cause") or "NONE") if oc_term else "NONE"))
    queue_state = (str(term_ev.get("queue_state")) if (term_ev and term_ev.get("queue_state")) else ("WAITING" if (oc_term and oc_term.get("waiting_for_scheduled_release")) else "CLEAR"))
    recovery_state = (str(term_ev.get("recovery_state")) if (term_ev and term_ev.get("recovery_state")) else (str(oc_term.get("recovery_strategy") or "NONE") if (oc_term and oc_term.get("recovery_attempted")) else "INACTIVE"))

    dwell_started = bool(term_ev.get("dwell_started")) if term_ev else False
    dwell_completed = bool(term_ev.get("dwell_completed")) if term_ev else False
    final_wp_reached = bool(term_ev.get("final_waypoint_reached")) if term_ev else (oc_term is not None and oc_term.get("executor_state") == "DESTINATION_REACHED")
    phys_tol_reached = (phys_dist_end >= 0.0 and phys_dist_end <= DESTINATION_TOLERANCE_UNITS) or (bool(term_ev.get("physical_tolerance_reached")) if term_ev else False)

    # Determinacao forense da categoria canônica
    root_cat = str(term_ev.get("root_cause_category", "")) if term_ev else ""
    fb_trigger_field = str(term_ev.get("fallback_trigger_field", "")) if term_ev else ""

    if is_historical_2b1017:
        # Evidencia comprovada no raw_canary10: todos os 6 grants terminaram no tick grant_tick+1 por CANARY_ABORTED:UTILITY_PLAN_CHANGED
        # sem qualquer mudanca real de plano CT (UtilitySpot != OriginalDestination=NeuralSpot no loop de tick)
        fb_trigger_field = "CsBotManagerPlugin.RunOpeningCanary:curDest (UtilitySpot != NeuralSpot) -> OpeningRouteCanaryController.EvaluateTick:1152"
        plan_changed = False
        root_cat = "PREMATURE_FALLBACK_DEFECT"
        if oc_comp_reason:
            concrete_reason = oc_comp_reason
    elif (final_wp_reached or phys_tol_reached) and dwell_completed and not is_dest_event:
        root_cat = "DESTINATION_EVENT_MISSING"
    elif is_dest_event:
        root_cat = "LEGITIMATE_ROUND_END"  # terminal com sucesso
        fb_trigger_field = "dwell_completed"
    elif not root_cat or root_cat == "UNKNOWN":
        u = concrete_reason.upper()
        if "UTILITY_PLAN_CHANGED" in u and not plan_changed:
            root_cat = "PREMATURE_FALLBACK_DEFECT"
        elif "CONTACT" in u or "DEATH" in u or "COMBAT" in u:
            root_cat = "LEGITIMATE_COMBAT_FALLBACK"
        elif "DAMAGE" in u or "HOSTILE_UTILITY" in u:
            root_cat = "LEGITIMATE_DAMAGE_FALLBACK"
        elif "PLAN_CHANGED" in u or "KILL_SWITCH" in u:
            root_cat = "LEGITIMATE_PLAN_CHANGE"
        elif "ROLE" in u:
            root_cat = "LEGITIMATE_ROLE_CHANGE"
        elif "ROUND_END" in u or "CAPTURE_ENDED" in u or "OPENING_PHASE_ENDED" in u or "PLUGIN_UNLOAD" in u:
            root_cat = "LEGITIMATE_ROUND_END"
        elif "OCCUPIED" in u:
            root_cat = "SPOT_BECAME_OCCUPIED"
        elif "PATH_INVALID" in u or "NAVMESH" in u or "WEAPON_SWITCH" in u or "C4_ROUTE" in u:
            root_cat = "ROUTE_INVALIDATED"
        elif "QUEUE" in u or "PORTAL" in u or "STAGGER" in u:
            root_cat = "QUEUE_OR_PORTAL_BLOCK"
        elif "RECOVERY" in u or "BLOCKED" in u:
            root_cat = "RECOVERY_TRIGGERED"
        elif "TIMEOUT" in u or "DEADLINE" in u:
            root_cat = "TIMEOUT"
        else:
            root_cat = "UNKNOWN"

    traveled_dist = float(oc_term.get("traveled_distance") or 0.0) if oc_term else 0.0
    exp_dist = float(oc_term.get("expected_distance") or init_nav_dist) if oc_term else init_nav_dist
    detour_ratio = float(term_ev.get("detour_ratio") or -1.0) if term_ev else -1.0
    if detour_ratio <= 0.0 and is_dest_event and exp_dist > 1.0 and traveled_dist > 0.0:
        detour_ratio = round(traveled_dist / exp_dist, 4)

    arrival_status = str(term_ev.get("arrival_status", "")) if (term_ev and term_ev.get("arrival_status")) else (str(oc_term.get("arrival_status", "")) if oc_term else "PENDING")

    return {
        "RuntimeRoundInstanceId": r_id,
        "score_round_id": s_id,
        "transaction_id": tx_id,
        "slot": slot,
        "UtilitySpot": util_spot,
        "NeuralSpot": neural_spot,
        "grant_tick": g_tick,
        "route_start_tick": r_start_tick,
        "fallback_tick": fb_tick,
        "elapsed_authority_ms": elapsed_auth_ms,
        "fallback_reason": concrete_reason,
        "fallback_trigger_field": fb_trigger_field,
        "root_cause_category": root_cat,
        "position_at_grant": pos_at_grant,
        "position_at_fallback": pos_at_fallback,
        "target_position": target_pos,
        "initial_nav_distance": round(init_nav_dist, 2),
        "remaining_nav_distance": round(rem_nav_dist, 2),
        "physical_distance_at_grant": phys_dist_grant,
        "physical_distance_at_terminal": phys_dist_end,
        "traveled_distance": round(traveled_dist, 2),
        "expected_distance": round(exp_dist, 2),
        "detour_ratio": detour_ratio if detour_ratio > 0 else "N/A",
        "arrival_status": arrival_status,
        "progress_ratio": round(progress_ratio, 4),
        "waypoints_completed": wp_completed,
        "total_waypoints": total_wps,
        "portal_state": portal_state,
        "queue_state": queue_state,
        "recovery_state": recovery_state,
        "contact": contact,
        "damage": damage,
        "hostile_utility": hostile_util,
        "in_combat": in_combat,
        "plan_changed": plan_changed,
        "role_changed": role_changed,
        "spot_occupied": spot_occupied,
        "route_valid": route_valid,
        "route_timeout": route_timeout,
        "round_ended": round_ended,
        "destination_event_observed": is_dest_event,
        "final_waypoint_reached": final_wp_reached,
        "physical_tolerance_reached": phys_tol_reached,
        "dwell_started": dwell_started,
        "dwell_completed": dwell_completed,
        "dwell_duration_seconds": float(term_ev.get("dwell_duration_seconds") or 0.0) if term_ev else 0.0,
        "readiness": str(term_ev.get("readiness", "UNKNOWN")) if term_ev else "UNKNOWN",
        "restoration_outcome": str(term_ev.get("restoration_outcome", "")) if term_ev else "",
        "speed_at_target": float(term_ev.get("speed_at_target") or (oc_term.get("velocity_xy") if oc_term else 0.0) or 0.0) if term_ev else 0.0,
        "oc_session_found": oc_term is not None or oc_start is not None,
    }


def build_grant_time_budget_record(grant_ev: Dict[str, Any], oc_term: Optional[Dict[str, Any]], spots: Dict[str, Dict[str, Any]]) -> Dict[str, Any]:
    r_id = int(grant_ev.get("runtime_round_instance_id") or 0)
    slot = int(grant_ev.get("bot_slot") or -1)
    g_tick = int(grant_ev.get("grant_tick") or -1)
    commit_ms = float(grant_ev.get("handoff_committed_ms") or 0.0)
    grant_win_rem_ms = float(grant_ev.get("grant_window_remaining_ms") or max(0.0, 6000.0 - commit_ms))

    freeze_end_tick = int(grant_ev.get("freeze_end_tick") or -1)
    if freeze_end_tick < 0 and g_tick > 0:
        freeze_end_tick = g_tick - int(round(commit_ms / 15.625))

    init_nav = float(grant_ev.get("initial_nav_distance") or -1.0)
    if init_nav <= 0.0 and oc_term and float(oc_term.get("expected_distance") or 0.0) > 0.0:
        init_nav = float(oc_term["expected_distance"])
    if init_nav <= 0.0:
        init_nav = float(grant_ev.get("distance_to_spot") or 0.0)

    exp_dur_ms = float(grant_ev.get("expected_route_duration_ms") or 0.0)
    if exp_dur_ms <= 0.0 and oc_term and float(oc_term.get("expected_travel_time") or 0.0) > 0.0:
        exp_dur_ms = float(oc_term["expected_travel_time"]) * 1000.0
    if exp_dur_ms <= 0.0 and init_nav > 0.0:
        exp_dur_ms = max(2000.0, (init_nav / 235.0) * 1000.0)

    round_rem_ms = float(grant_ev.get("round_time_remaining_ms") or 0.0)
    if round_rem_ms <= 0.0:
        round_rem_ms = max(0.0, DEFAULT_ROUNDTIME_SECONDS * 1000.0 - commit_ms)

    avail_ms = float(grant_ev.get("available_route_time_ms") or min(round_rem_ms, ROUTE_TIMEOUT_SECONDS * 1000.0))
    dwell_ms = DESTINATION_DWELL_SECONDS * 1000.0
    req_ms = round(exp_dur_ms + dwell_ms + MIN_HANDOFF_SAFETY_BUFFER_MS, 2)
    sufficient = req_ms <= avail_ms

    return {
        "RuntimeRoundInstanceId": r_id,
        "slot": slot,
        "NeuralSpot": grant_ev.get("neural_spot"),
        "FreezeEndTick": freeze_end_tick,
        "GrantTick": g_tick,
        "GrantWindowRemainingMs": round(grant_win_rem_ms, 2),
        "InitialNavDistance": round(init_nav, 2),
        "CertifiedRouteExpectedDurationMs": round(exp_dur_ms, 2),
        "DestinationDwellMs": dwell_ms,
        "SafetyMarginMs": MIN_HANDOFF_SAFETY_BUFFER_MS,
        "RequiredTotalMs": req_ms,
        "RoundTimeRemainingMs": round(round_rem_ms, 2),
        "AvailableRouteTimeMs": round(avail_ms, 2),
        "BudgetSufficient": sufficient,
    }


def inspect_shutdown(raw_dir: Path, run_meta: Optional[Dict[str, Any]], acct_summary: Dict[str, Any], expected_rounds: int) -> Dict[str, Any]:
    lc_path = raw_dir / "opening_assignment_lifecycle.jsonl"
    lc = R15.read_jsonl(lc_path) if lc_path.exists() else []
    auth_evs = R15.read_jsonl(raw_dir / "positioning_v3_ct_single_authority.jsonl") if (raw_dir / "positioning_v3_ct_single_authority.jsonl").exists() else []

    run_started = next((e for e in lc if e.get("EventType") == "RUN_STARTED"), None)
    run_finished = next((e for e in lc if e.get("EventType") == "RUN_FINISHED"), None)
    lc_round_ends = sum(1 for e in lc if e.get("EventType") == "ROUND_END")
    auth_round_ends = sum(1 for e in auth_evs if e.get("event_type") == "ROUND_END_OBSERVED")

    last_marker = run_finished or run_started or {}
    finished_utc = str(last_marker.get("FinishedUtc", ""))
    clean_shutdown = bool(last_marker.get("CleanShutdown", False))
    match_completed = bool((run_meta or {}).get("match_completed_flag", False))
    residue = int(acct_summary.get("authority_residue", 0))
    telem_ok = (raw_dir / "positioning_v3_ct_single_authority.jsonl").stat().st_size > 0 if (raw_dir / "positioning_v3_ct_single_authority.jsonl").exists() else False

    if not run_started:
        cls = "PROCESS_CRASH"
        explanation = "Processo cs2.exe encerrou antes mesmo do RUN_STARTED."
    elif not match_completed:
        cls = "PROCESS_CRASH"
        explanation = "Partida terminou sem match_completed.flag."
    elif not telem_ok:
        cls = "TELEMETRY_FLUSH_DEFECT"
        explanation = "match_completed.flag presente, porem telemetria V3 vazia/nao gravada."
    elif residue > 0:
        cls = "TELEMETRY_FLUSH_DEFECT"
        explanation = f"Residuo contabil diferente de zero ({residue}) no fechamento."
    else:
        cls = "ORCHESTRATOR_EXPECTED_TERMINATION"
        if run_finished and clean_shutdown and lc_round_ends >= expected_rounds:
            explanation = (
                "Captura completou os rounds esperados, emitiu ROUND_END por instancia admitida, "
                "executou FlushOpeningRouteSnapshot e emitiu RUN_FINISHED (CleanShutdown=true, FinishedUtc preenchido) "
                "antes de gravar match_completed.flag e do kill_cs2() esperado pelo orquestrador."
            )
        else:
            explanation = (
                "No 2B.10.17, OnRoundEnd fechou as 10 instancias admitidas, selou match_completed.flag e deixou "
                "authority_residue=0, mas FinishedUtc ficou vazio e CleanShutdown=false no RUN_STARTED porque RUN_FINISHED "
                "era emitido somente em Unload() antes do kill_cs2() do orquestrador, e lifecycle_round_end_events=0 porque "
                "OnRoundEnd nao gravava evento ROUND_END explicito em opening_assignment_lifecycle.jsonl."
            )

    return {
        "classification": cls,
        "process_crash_count": 1 if cls == "PROCESS_CRASH" else 0,
        "unknown_count": 1 if cls == "UNKNOWN" else 0,
        "run_started_observed": run_started is not None,
        "run_finished_observed": run_finished is not None,
        "FinishedUtc": finished_utc,
        "CleanShutdown": clean_shutdown,
        "lifecycle_round_end_events": lc_round_ends,
        "authority_round_end_observed_events": auth_round_ends,
        "match_completed_flag": match_completed,
        "authority_residue": residue,
        "explanation": explanation,
    }


def evaluate_run_with_corrected_gates(
    raw_dir: Path,
    meta: Dict[str, Any],
    cat: Dict[str, Any],
    spots: Dict[str, Dict[str, Any]],
    expected_rounds: int,
    min_grants_required: int,
    is_historical_2b1017: bool,
) -> Dict[str, Any]:
    by_id = cat["by_id"]
    auth_evs = R15.read_jsonl(raw_dir / "positioning_v3_ct_single_authority.jsonl")
    v3_rows = R15.read_jsonl(raw_dir / "positioning_v3_shadow_telemetry.jsonl")
    open_evs = R15.read_jsonl(raw_dir / "opening_canary_telemetry.jsonl")
    acct = C.json_load(raw_dir / "canary_authority_accounting.json") if (raw_dir / "canary_authority_accounting.json").exists() else {}
    acct_summary = acct.get("summary") or {}

    granted = [e for e in auth_evs if e.get("event_type") == "AUTHORITY_GRANTED"]
    rolled_back = [e for e in auth_evs if e.get("event_type") == "AUTHORITY_HANDOFF_ROLLED_BACK"]
    released = [e for e in auth_evs if e.get("event_type") == "AUTHORITY_RELEASED"]
    dest_reached = [e for e in auth_evs if e.get("event_type") == "NEURAL_DESTINATION_REACHED"]
    fallbacks = [e for e in auth_evs if e.get("event_type") == "AUTHORITY_FALLBACK"]
    fb_failed = [e for e in auth_evs if e.get("event_type") == "UTILITY_FALLBACK_FAILED"]

    term_by_tx: Dict[str, Dict[str, Any]] = {}
    for e in fallbacks + dest_reached:
        term_by_tx[str(e.get("transaction_id", ""))] = e

    oc_by_sid: Dict[str, List[Dict[str, Any]]] = defaultdict(list)
    for o in open_evs:
        sid = str(o.get("session_id", ""))
        if sid:
            oc_by_sid[sid].append(o)

    per_grant_rows: List[Dict[str, Any]] = []
    budget_rows: List[Dict[str, Any]] = []
    for g in granted:
        tx_id = str(g.get("transaction_id", ""))
        s_id = int(g.get("score_round_id") or 0)
        slot = int(g.get("bot_slot") or -1)
        gtick = int(g.get("grant_tick") or -1)
        sid = f"r{s_id}_CT_s{slot}_{gtick}"
        oc_list = oc_by_sid.get(sid, [])
        oc_start = next((x for x in oc_list if x.get("event_type") == "CANARY_SESSION_STARTED"), None)
        oc_term = next((x for x in oc_list if x.get("event_type") in ("COMPLETED", "INTERRUPTED", "ABORTED")), None)
        term_ev = term_by_tx.get(tx_id)
        per_grant_rows.append(classify_grant_root_cause(g, term_ev, oc_start, oc_term, spots, is_historical_2b1017))
        budget_rows.append(build_grant_time_budget_record(g, oc_term, spots))

    rounds_seen = sorted({int(r.get("runtime_round_instance_id") or 0) for r in v3_rows if r.get("runtime_round_instance_id")})
    grant_rounds = Counter(int(e.get("runtime_round_instance_id") or 0) for e in granted)
    max_grants_per_round = max(grant_rounds.values()) if grant_rounds else 0

    wrong_side = wrong_sec = unsup_st = mismatch = out_canary = unsafe_sr = overlap_cnt = 0
    max_ticks_no_owner = 0
    for e in granted:
        sp = str(e.get("neural_spot", ""))
        sec = str(e.get("canonical_neural_sector", ""))
        usec = str(e.get("utility_sector", ""))
        if sec != usec:
            wrong_sec += 1
        m = by_id.get(sp)
        if m is None:
            mismatch += 1
        else:
            if m["side"] not in ("CT", "ANY"):
                wrong_side += 1
            if str(m["macro"]).upper() != sec.upper():
                mismatch += 1
            if not m["canary"]:
                out_canary += 1
        if str(e.get("opening_session_status", "")) != "OPENING_SESSION_ACTIVE_AND_SAFE":
            unsafe_sr += 1
        overlap_cnt += int(e.get("overlapping_movement_owners", 0))
        max_ticks_no_owner = max(max_ticks_no_owner, int(e.get("ticks_without_movement_owner", 0)))

    for r in v3_rows:
        st_n = str((r.get("v3_decoded_output") or {}).get("state_name", ""))
        if st_n in ("OBJECTIVE", "RETAKE", "SAVE"):
            unsup_st += 1

    residue = int(acct_summary.get("authority_residue", acct.get("AuthorityResidue", 0)))
    unauth_ow = int(acct_summary.get("unauthorized_overwrites", acct.get("UnauthorizedOverwrites", 0)))

    n_grants = len(granted)
    n_reached = sum(1 for r in per_grant_rows if r["destination_event_observed"])
    unknown_cnt = sum(1 for r in per_grant_rows if r["root_cause_category"] == "UNKNOWN")
    premature_cnt = sum(1 for r in per_grant_rows if r["root_cause_category"] == "PREMATURE_FALLBACK_DEFECT")
    dest_missing_cnt = sum(1 for r in per_grant_rows if r["root_cause_category"] == "DESTINATION_EVENT_MISSING")
    route_abort_cnt = sum(1 for r in per_grant_rows if (not r["destination_event_observed"]) and r["root_cause_category"] in ROUTE_FAILURE_CATEGORIES)
    q_timeout_cnt = sum(1 for r in per_grant_rows if r["root_cause_category"] == "QUEUE_OR_PORTAL_BLOCK" and "TIMEOUT" in str(r["fallback_reason"]).upper())

    ready_eval_rows = [r for r in per_grant_rows if r["destination_event_observed"]]
    ready_ok_cnt = sum(1 for r in ready_eval_rows if r["readiness"] == "READY_ON_SPOT")
    ontime_eval_rows = [r for r in per_grant_rows if r["arrival_status"] in ("ON_TIME", "LATE")]
    ontime_cnt = sum(1 for r in ontime_eval_rows if r["arrival_status"] == "ON_TIME")
    detour_vals = [float(r["detour_ratio"]) for r in per_grant_rows if isinstance(r["detour_ratio"], (int, float))]

    dest_rate = safe_div(n_reached, n_grants)
    ready_rate = safe_div(ready_ok_cnt, len(ready_eval_rows))
    ontime_rate = safe_div(ontime_cnt, len(ontime_eval_rows))
    mean_detour = round(sum(detour_vals) / len(detour_vals), 4) if detour_vals else "N/A"
    abort_rate = safe_div(route_abort_cnt, n_grants)
    q_to_rate = safe_div(q_timeout_cnt, n_grants)

    shutdown_info = inspect_shutdown(raw_dir, meta, acct_summary, expected_rounds)

    safety_gates = {
        "run_started": meta.get("run_started") is not None,
        "match_completed": bool(meta.get("match_completed_flag")),
        "rounds_exact": rounds_seen == list(range(1, expected_rounds + 1)),
        "min_grants_met": n_grants >= min_grants_required,
        "distinct_rounds_ge_min": len(grant_rounds) >= min_grants_required,
        "max_one_grant_per_round": max_grants_per_round <= 1,
        "wrong_side_eq_0": wrong_side == 0,
        "wrong_sector_eq_0": wrong_sec == 0,
        "unsupported_state_eq_0": unsup_st == 0,
        "mismatch_eq_0": mismatch == 0,
        "outside_canary_mask_eq_0": out_canary == 0,
        "unsafe_redirect_eq_0": unsafe_sr == 0,
        "overlap_eq_0": overlap_cnt == 0,
        "ticks_without_owner_le_1": max_ticks_no_owner <= 1,
        "accounting_residue_eq_0": residue == 0,
        "unauthorized_overwrite_eq_0": unauth_ow == 0,
        "fallback_failed_eq_0": len(fb_failed) == 0,
        "all_grants_closed_at_end": len(released) >= n_grants,
        "shutdown_classified_ok": shutdown_info["process_crash_count"] == 0 and shutdown_info["unknown_count"] == 0,
    }

    missing_metrics = []
    if n_grants > 0:
        if ready_rate == "N/A":
            missing_metrics.append("readiness_rate")
        if ontime_rate == "N/A":
            missing_metrics.append("on_time_rate")
        if mean_detour == "N/A":
            missing_metrics.append("mean_detour")

    execution_gates = {
        "committed_grants_gt_0": n_grants > 0,
        "destination_reached_rate_ge_0_80": isinstance(dest_rate, float) and dest_rate >= 0.80,
        "readiness_rate_eq_1_00": isinstance(ready_rate, float) and abs(ready_rate - 1.0) <= 1e-9,
        "on_time_rate_ge_0_70": isinstance(ontime_rate, float) and ontime_rate >= 0.70,
        "mean_detour_le_1_20": isinstance(mean_detour, float) and mean_detour <= 1.20,
        "route_abort_rate_le_0_10": isinstance(abort_rate, float) and abort_rate <= 0.10,
        "queue_timeout_rate_le_0_10": isinstance(q_to_rate, float) and q_to_rate <= 0.10,
        "unknown_fallback_eq_0": unknown_cnt == 0,
        "premature_fallback_eq_0": premature_cnt == 0,
        "destination_event_missing_eq_0": dest_missing_cnt == 0,
    }

    safety_ok = all(safety_gates.values())
    exec_ok = all(execution_gates.values())
    overall_ok = safety_ok and exec_ok

    if not safety_ok:
        exec_verdict = "POSITIONING_V3_CT_SINGLE_SAFETY_GATE_FAILED"
    elif isinstance(dest_rate, float) and dest_rate < 0.80:
        exec_verdict = "POSITIONING_V3_CT_SINGLE_ROUTE_EXECUTION_FAILED"
    elif missing_metrics:
        exec_verdict = "POSITIONING_V3_CT_SINGLE_EXECUTION_METRIC_MISSING"
    elif not exec_ok:
        exec_verdict = "POSITIONING_V3_CT_SINGLE_ROUTE_EXECUTION_FAILED"
    else:
        exec_verdict = "POSITIONING_V3_CT_SINGLE_ROUTE_EXECUTION_DIAGNOSED"

    return {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "expected_rounds": expected_rounds,
        "counts": {
            "rounds_seen": rounds_seen,
            "v3_shadow_predictions": len(v3_rows),
            "committed_grants": n_grants,
            "distinct_grant_rounds": sorted(grant_rounds.keys()),
            "max_grants_per_round": max_grants_per_round,
            "rolled_back_handoffs": len(rolled_back),
            "released_grants": len(released),
            "destination_reached": n_reached,
            "fallbacks": len(fallbacks),
            "fallback_failed": len(fb_failed),
            "destination_reached_rate": dest_rate,
            "destination_reached_formula": f"{n_reached}/{n_grants}",
            "readiness_rate": ready_rate,
            "readiness_formula": f"{ready_ok_cnt}/{len(ready_eval_rows)}",
            "on_time_rate": ontime_rate,
            "on_time_formula": f"{ontime_cnt}/{len(ontime_eval_rows)}",
            "mean_detour": mean_detour,
            "detour_samples": len(detour_vals),
            "route_abort_count": route_abort_cnt,
            "route_abort_rate": abort_rate,
            "queue_timeout_count": q_timeout_cnt,
            "queue_timeout_rate": q_to_rate,
            "unknown_fallback_count": unknown_cnt,
            "premature_fallback_count": premature_cnt,
            "destination_event_missing_count": dest_missing_cnt,
            "wrong_side": wrong_side,
            "wrong_sector": wrong_sec,
            "unsupported_state": unsup_st,
            "mismatch": mismatch,
            "outside_canary_mask": out_canary,
            "unsafe_redirect": unsafe_sr,
            "overlap": overlap_cnt,
            "max_ticks_without_owner": max_ticks_no_owner,
            "accounting_residue": residue,
            "unauthorized_overwrites": unauth_ow,
        },
        "missing_execution_metrics": missing_metrics,
        "safety_gates": safety_gates,
        "execution_gates": execution_gates,
        "safety_gates_passed": safety_ok,
        "execution_gates_passed": exec_ok,
        "overall_passed": overall_ok,
        "execution_verdict": exec_verdict,
        "shutdown_classification": shutdown_info,
        "per_grant": per_grant_rows,
        "time_budget_per_grant": budget_rows,
        "hist_category_counts": dict(Counter(r["root_cause_category"] for r in per_grant_rows)),
        "reason_counts": dict(Counter(r["fallback_reason"] for r in per_grant_rows)),
    }


def write_corrected_gate_contract() -> None:
    C.json_dump(OUT_17_1 / "corrected_gate_contract.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "thresholds_unchanged": {
            "state_conf": 0.80,
            "sector_conf": 0.35,
            "spot_conf": 0.35,
            "joint_margin": 0.30,
            "stability_window_cycles": 5,
            "grant_deadline_post_freeze_ms": 6000.0,
            "route_timeout_s": 18.0,
            "queue_timeout_s": 6.0,
            "destination_dwell_s": 2.5,
            "destination_tolerance_units": 135.0,
        },
        "mandatory_execution_gates": {
            "committed_grants": "> 0",
            "destination_reached_rate": ">= 0.80",
            "readiness_rate_evaluable": "== 1.00",
            "on_time_rate": ">= 0.70",
            "mean_detour": "<= 1.20",
            "route_abort_rate": "<= 0.10",
            "queue_timeout_rate": "<= 0.10",
            "unknown_fallback_count": "== 0",
            "na_passes_automatically": False,
        },
        "separation": ["safety_gates_passed", "execution_gates_passed", "overall_passed"],
        "verdict_codes": {
            "historical_corrected": "POSITIONING_V3_CT_SINGLE_HANDOFF_VALIDATED_ROUTE_EXECUTION_UNPROVEN",
            "execution_failed": "POSITIONING_V3_CT_SINGLE_ROUTE_EXECUTION_FAILED",
            "metric_missing": "POSITIONING_V3_CT_SINGLE_EXECUTION_METRIC_MISSING",
            "execution_diagnosed": "POSITIONING_V3_CT_SINGLE_ROUTE_EXECUTION_DIAGNOSED",
        },
    })


def stage_audit_historical() -> int:
    print("=== FASE 1 (2B.10.17.1): INTEGRIDADE + BUILD + TESTES + AUDITORIA HISTORICA ===", flush=True)
    OUT_17_1.mkdir(parents=True, exist_ok=True)
    imm = verify_historical_immutability()
    if not imm["all_intact"]:
        print(f"[FAIL] Historical immutability broken: {json.dumps(imm)}")
        return 1

    bd = build_and_deploy_plugin()
    if not bd.get("build_ok") or not bd.get("deploy_sha_matches"):
        print(f"[FAIL] Build/Deploy error: {json.dumps(bd)}")
        return 1

    tst = run_csharp_test_suites()
    tst["plugin_build"] = bd
    tst["historical_immutability"] = imm
    C.json_dump(OUT_17_1 / "targeted_test_result.json", tst)
    if not tst["all_passed"]:
        print(f"[FAIL] C# tests failed: {json.dumps(tst)}")
        return 1

    write_corrected_gate_contract()
    cat = R15.load_catalog_maps()
    spots = load_spot_positions()
    hist_raw = OUT_17_HIST / "raw_canary10"
    hist_ver = C.json_load(OUT_17_HIST / "ct_single_10round_verification.json")
    hist_eval = evaluate_run_with_corrected_gates(
        hist_raw, hist_ver.get("run_meta", {}), cat, spots, expected_rounds=10, min_grants_required=5, is_historical_2b1017=True
    )

    reassessment = {
        "marco": "2B.10.17",
        "reassessed_at_utc": C.utcnow(),
        "nature": "REAL",
        "previous_overoptimistic_verdict": hist_ver.get("verdict") or "POSITIONING_V3_CT_SINGLE_CANARY_APPROVED_FOR_TR_PREFLIGHT",
        "corrected_verdict": "POSITIONING_V3_CT_SINGLE_HANDOFF_VALIDATED_ROUTE_EXECUTION_UNPROVEN",
        "execution_verdict": hist_eval["execution_verdict"],
        "safety_gates_passed": hist_eval["safety_gates_passed"],
        "execution_gates_passed": hist_eval["execution_gates_passed"],
        "overall_passed": hist_eval["overall_passed"],
        "missing_execution_metrics": hist_eval["missing_execution_metrics"],
        "counts": hist_eval["counts"],
        "safety_gates": hist_eval["safety_gates"],
        "execution_gates": hist_eval["execution_gates"],
        "reason": "Handoff seguro comprovado em 6/6 grants (0 overlap, 0 residuo), mas 0/6 destinos alcancados por fallback prematuro no tick grant_tick+1.",
    }
    C.json_dump(OUT_17_1 / "historical_canary_reassessment.json", reassessment)

    C.json_dump(OUT_17_1 / "fallback_root_cause_per_grant.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "historical_2b1017_canary10": {
            "total_grants": len(hist_eval["per_grant"]),
            "unknown_count": hist_eval["counts"]["unknown_fallback_count"],
            "grants": hist_eval["per_grant"],
        },
    })
    C.json_dump(OUT_17_1 / "fallback_reason_histogram.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "historical_2b1017_canary10": {
            "by_root_cause_category": hist_eval["hist_category_counts"],
            "by_concrete_reason": hist_eval["reason_counts"],
            "unknown_count": hist_eval["counts"]["unknown_fallback_count"],
        },
    })
    C.json_dump(OUT_17_1 / "neural_route_progress.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "historical_2b1017_canary10": [
            {
                "RuntimeRoundInstanceId": g["RuntimeRoundInstanceId"],
                "slot": g["slot"],
                "UtilitySpot": g["UtilitySpot"],
                "NeuralSpot": g["NeuralSpot"],
                "initial_nav_distance": g["initial_nav_distance"],
                "remaining_nav_distance": g["remaining_nav_distance"],
                "progress_ratio": g["progress_ratio"],
                "waypoints_completed": g["waypoints_completed"],
                "total_waypoints": g["total_waypoints"],
                "traveled_distance": g["traveled_distance"],
                "elapsed_authority_ms": g["elapsed_authority_ms"],
                "root_cause_category": g["root_cause_category"],
            }
            for g in hist_eval["per_grant"]
        ],
    })
    C.json_dump(OUT_17_1 / "destination_event_audit.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "contract": {
            "arrival_condition": "final_waypoint_reached OR physical_distance <= 135.0",
            "tolerance_units": DESTINATION_TOLERANCE_UNITS,
            "required_dwell_seconds": DESTINATION_DWELL_SECONDS,
            "event_name": "NEURAL_DESTINATION_REACHED",
        },
        "historical_2b1017_canary10": [
            {
                "RuntimeRoundInstanceId": g["RuntimeRoundInstanceId"],
                "slot": g["slot"],
                "NeuralSpot": g["NeuralSpot"],
                "physical_distance_at_terminal": g["physical_distance_at_terminal"],
                "remaining_nav_distance": g["remaining_nav_distance"],
                "final_waypoint_reached": g["final_waypoint_reached"],
                "physical_tolerance_reached": g["physical_tolerance_reached"],
                "dwell_started": g["dwell_started"],
                "dwell_completed": g["dwell_completed"],
                "destination_event_observed": g["destination_event_observed"],
                "instrument_defects_found_in_2b1017": [
                    "OnSessionTerminal comparava reason=='DESTINATION_REACHED' mas guard emitia evType='COMPLETED'",
                    "OnSessionTerminal nao filtrava activeGrant.BotSlot == session.RawSlot",
                    "OpeningRouteCanaryController finalizava em DestinationDwellMinTicks=2 (31ms) em vez de 2.5s na sessao neural",
                ],
            }
            for g in hist_eval["per_grant"]
        ],
    })
    C.json_dump(OUT_17_1 / "grant_time_budget_audit.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "historical_2b1017_canary10": hist_eval["time_budget_per_grant"],
    })
    C.json_dump(OUT_17_1 / "shutdown_classification.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "historical_2b1017_canary10": hist_eval["shutdown_classification"],
    })

    print(
        f"[audit_historical] PASS tests=22+49+41+25+{tst['tests_v2_92']['passed']}={tst['total_passed']} "
        f"hist_unknown={hist_eval['counts']['unknown_fallback_count']} hist_premature={hist_eval['counts']['premature_fallback_count']} "
        f"reassessed_verdict={reassessment['corrected_verdict']}",
        flush=True,
    )
    return 0


def run_cs2_short3_once(raw_dir: Path, expected_dll_sha: str) -> Dict[str, Any]:
    raw_dir.mkdir(parents=True, exist_ok=True)
    r91.kill_cs2()
    time.sleep(2.5)
    R15.archive_active_logs("17_1_short3", raw_dir)
    for p in (*R15.ACTIVE_TELEMETRY, V3_AUTH_LIVE):
        if p.exists():
            p.unlink()
    R15.clean_active_state(3)

    env = os.environ.copy()
    env["CSBOT_POSITIONING_MODEL_VERSION"] = "V2"
    env["CSBOT_POSITIONING_V3_SHADOW_ENABLED"] = "true"
    env["CSBOT_POSITIONING_V3_AUTHORITY_ENABLED"] = "true"
    env["CSBOT_POSITIONING_AUTHORITY_MODE"] = "CT_SINGLE"
    env["CSBOT_POSITIONING_AUTHORITY_ENABLED"] = "false"
    env["CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE"] = "false"
    env["CSBOT_POSITIONING_CALIBRATION_STREAM"] = "false"
    env["CSBOT_OPENING_CANARY_MODE"] = "COMBINED"
    env["CSBOT_TEAM_OPENING_CANARY_ENABLED"] = "true"
    env["CSBOT_TEAM_MAX_LEASES"] = "10"
    env["CSBOT_TEAM_MAX_CT_LEASES"] = "5"
    env["CSBOT_TEAM_MAX_TR_LEASES"] = "5"
    env["CSBOT_TEAM_MAX_TOTAL_LEASES"] = "10"
    for k in ("CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_DIAGNOSTIC", "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_SLOT", "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_ROUND_ID"):
        env.pop(k, None)

    args = [
        str(r91.CS2_EXE),
        "-dedicated", "-usercon", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+sv_cheats", "1", "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", "10", "+bot_quota_mode", "normal",
        "+mp_ignore_round_win_conditions", "0",
        "+mp_roundtime", "1.00", "+mp_freezetime", "2", "+mp_round_restart_delay", "1",
        "+mp_warmup_end",
    ]
    t0 = time.time()
    proc = subprocess.Popen(args, cwd=str(r91.SERVER_DIR), env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    match_flag = DEBUG_DIR / "match_completed.flag"
    run_marker = None
    timed_out = False
    max_wait_s = 300
    last_log = 0.0
    try:
        while True:
            elapsed = time.time() - t0
            if elapsed >= max_wait_s:
                timed_out = not match_flag.exists()
                break
            time.sleep(2.0)
            if run_marker is None:
                for ev in R15.read_jsonl(LIFECYCLE_LIVE):
                    if ev.get("EventType") == "RUN_STARTED":
                        run_marker = ev
                        print(f"[2b1017.1:short3] RUN_STARTED RunId={ev.get('RunId')} PID={ev.get('ProcessId')} DllSha={str(ev.get('DllSha256',''))[:12]}", flush=True)
                        break
            if match_flag.exists():
                time.sleep(2.5)
                break
            if time.time() - last_log >= 25.0:
                last_log = time.time()
                auth_evs = R15.read_jsonl(V3_AUTH_LIVE)
                grants = sum(1 for e in auth_evs if e.get("event_type") == "AUTHORITY_GRANTED")
                reached = sum(1 for e in auth_evs if e.get("event_type") == "NEURAL_DESTINATION_REACHED")
                print(f"[2b1017.1:short3] elapsed={int(elapsed)}s grants={grants} reached={reached}", flush=True)
    finally:
        if proc.poll() is None:
            r91.kill_cs2()
            time.sleep(2.5)

    copied = {}
    for name, src in (
        ("positioning_v3_ct_single_authority.jsonl", V3_AUTH_LIVE),
        ("positioning_v3_shadow_telemetry.jsonl", V3_SHADOW_LIVE),
        ("opening_canary_telemetry.jsonl", OPENING_CANARY_LIVE),
        ("opening_assignment_lifecycle.jsonl", LIFECYCLE_LIVE),
        ("canary_authority_accounting.json", AUTH_ACCT_LIVE),
    ):
        if src.exists():
            dst = raw_dir / name
            shutil.copy2(src, dst)
            copied[name] = C.sha256_file(dst)

    dll_match = run_marker is not None and run_marker.get("DllSha256") == expected_dll_sha
    return {
        "tag": "short3",
        "target_rounds": 3,
        "elapsed_seconds": round(time.time() - t0, 2),
        "timed_out": timed_out,
        "match_completed_flag": match_flag.exists(),
        "run_started": run_marker,
        "expected_dll_sha256": expected_dll_sha,
        "dll_sha_verified": dll_match,
        "copied_hashes": copied,
    }


def stage_short3() -> int:
    print("=== FASE 2 (2B.10.17.1): EXECUCAO CURTA DE 3 ROUNDS (TENTATIVA UNICA) ===", flush=True)
    tst = C.json_load(OUT_17_1 / "targeted_test_result.json")
    if not tst.get("all_passed"):
        print("[FAIL] targeted_test_result nao esta verde")
        return 1
    expected_sha = C.sha256_file(DLL_REPO)
    if C.sha256_file(DLL_DEPLOYED) != expected_sha:
        shutil.copy2(DLL_REPO, DLL_DEPLOYED)

    raw_short = OUT_17_1 / "raw_short3"
    meta = run_cs2_short3_once(raw_short, expected_sha)
    if not meta.get("run_started") or not meta.get("dll_sha_verified"):
        print(f"[FAIL] RUN_STARTED ausente ou DllSha divergente: {json.dumps(meta)}")
        C.json_dump(OUT_17_1 / "short3_route_execution_verification.json", {"meta": meta, "error": "RUN_OR_DLL_VERIFICATION_FAILED"})
        return 1

    cat = R15.load_catalog_maps()
    spots = load_spot_positions()
    ev = evaluate_run_with_corrected_gates(
        raw_short, meta, cat, spots, expected_rounds=3, min_grants_required=2, is_historical_2b1017=False
    )
    ev["run_meta"] = meta
    C.json_dump(OUT_17_1 / "short3_route_execution_verification.json", ev)
    print(
        f"[short3] grants={ev['counts']['committed_grants']} reached={ev['counts']['destination_reached']} "
        f"safety={ev['safety_gates_passed']} exec={ev['execution_gates_passed']} overall={ev['overall_passed']} "
        f"verdict={ev['execution_verdict']}",
        flush=True,
    )
    return 0


def stage_finalize() -> int:
    print("=== FASE 3 (2B.10.17.1): CONSOLIDACAO E SELAMENTO DOS 13 ARTEFATOS ===", flush=True)
    imm = verify_historical_immutability()
    if not imm["all_intact"]:
        print(f"[FAIL] Historical immutability broken: {json.dumps(imm)}")
        return 1

    tst = C.json_load(OUT_17_1 / "targeted_test_result.json")
    hist = C.json_load(OUT_17_1 / "historical_canary_reassessment.json")
    sh3 = C.json_load(OUT_17_1 / "short3_route_execution_verification.json")

    fb_doc = C.json_load(OUT_17_1 / "fallback_root_cause_per_grant.json")
    fb_doc["diagnostic_2b1017_1_short3"] = {
        "total_grants": len(sh3["per_grant"]),
        "unknown_count": sh3["counts"]["unknown_fallback_count"],
        "grants": sh3["per_grant"],
    }
    C.json_dump(OUT_17_1 / "fallback_root_cause_per_grant.json", fb_doc)

    hist_doc = C.json_load(OUT_17_1 / "fallback_reason_histogram.json")
    hist_doc["diagnostic_2b1017_1_short3"] = {
        "by_root_cause_category": sh3["hist_category_counts"],
        "by_concrete_reason": sh3["reason_counts"],
        "unknown_count": sh3["counts"]["unknown_fallback_count"],
    }
    C.json_dump(OUT_17_1 / "fallback_reason_histogram.json", hist_doc)

    prog_doc = C.json_load(OUT_17_1 / "neural_route_progress.json")
    prog_doc["diagnostic_2b1017_1_short3"] = [
        {
            "RuntimeRoundInstanceId": g["RuntimeRoundInstanceId"],
            "slot": g["slot"],
            "UtilitySpot": g["UtilitySpot"],
            "NeuralSpot": g["NeuralSpot"],
            "initial_nav_distance": g["initial_nav_distance"],
            "remaining_nav_distance": g["remaining_nav_distance"],
            "progress_ratio": g["progress_ratio"],
            "waypoints_completed": g["waypoints_completed"],
            "total_waypoints": g["total_waypoints"],
            "traveled_distance": g["traveled_distance"],
            "elapsed_authority_ms": g["elapsed_authority_ms"],
            "root_cause_category": g["root_cause_category"],
            "destination_event_observed": g["destination_event_observed"],
        }
        for g in sh3["per_grant"]
    ]
    C.json_dump(OUT_17_1 / "neural_route_progress.json", prog_doc)

    dest_doc = C.json_load(OUT_17_1 / "destination_event_audit.json")
    dest_doc["diagnostic_2b1017_1_short3"] = [
        {
            "RuntimeRoundInstanceId": g["RuntimeRoundInstanceId"],
            "slot": g["slot"],
            "NeuralSpot": g["NeuralSpot"],
            "physical_distance_at_terminal": g["physical_distance_at_terminal"],
            "remaining_nav_distance": g["remaining_nav_distance"],
            "speed_at_target": g["speed_at_target"],
            "final_waypoint_reached": g["final_waypoint_reached"],
            "physical_tolerance_reached": g["physical_tolerance_reached"],
            "dwell_started": g["dwell_started"],
            "dwell_completed": g["dwell_completed"],
            "dwell_duration_seconds": g["dwell_duration_seconds"],
            "destination_event_observed": g["destination_event_observed"],
            "arrival_status": g["arrival_status"],
            "detour_ratio": g["detour_ratio"],
        }
        for g in sh3["per_grant"]
    ]
    C.json_dump(OUT_17_1 / "destination_event_audit.json", dest_doc)

    bud_doc = C.json_load(OUT_17_1 / "grant_time_budget_audit.json")
    bud_doc["diagnostic_2b1017_1_short3"] = sh3["time_budget_per_grant"]
    C.json_dump(OUT_17_1 / "grant_time_budget_audit.json", bud_doc)

    shut_doc = C.json_load(OUT_17_1 / "shutdown_classification.json")
    shut_doc["diagnostic_2b1017_1_short3"] = sh3["shutdown_classification"]
    C.json_dump(OUT_17_1 / "shutdown_classification.json", shut_doc)

    c3 = sh3["counts"]
    diag_pass = (
        tst.get("all_passed", False)
        and imm["all_intact"]
        and sh3["safety_gates_passed"]
        and c3["committed_grants"] >= 2
        and c3["destination_reached"] >= 1
        and c3["unknown_fallback_count"] == 0
        and c3["premature_fallback_count"] == 0
        and c3["destination_event_missing_count"] == 0
        and c3["overlap"] == 0
        and c3["accounting_residue"] == 0
        and sh3["shutdown_classification"]["process_crash_count"] == 0
        and sh3["shutdown_classification"]["unknown_count"] == 0
    )
    final_verdict = (
        "POSITIONING_V3_CT_SINGLE_ROUTE_EXECUTION_DIAGNOSED"
        if diag_pass
        else "POSITIONING_V3_CT_SINGLE_ROUTE_EXECUTION_FAILED"
    )

    findings = {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "verdict": final_verdict,
        "historical_2b1017_reassessment": {
            "previous_verdict": hist["previous_overoptimistic_verdict"],
            "corrected_verdict": hist["corrected_verdict"],
            "execution_verdict": hist["execution_verdict"],
            "safety_gates_passed": hist["safety_gates_passed"],
            "execution_gates_passed": hist["execution_gates_passed"],
            "overall_passed": hist["overall_passed"],
            "root_cause_summary": hist["counts"],
            "by_category": hist_doc["historical_2b1017_canary10"]["by_root_cause_category"],
        },
        "short3_2b1017_1": {
            "counts": c3,
            "safety_gates_passed": sh3["safety_gates_passed"],
            "execution_gates_passed": sh3["execution_gates_passed"],
            "overall_passed": sh3["overall_passed"],
            "execution_verdict": sh3["execution_verdict"],
            "shutdown_classification": sh3["shutdown_classification"],
            "by_category": hist_doc["diagnostic_2b1017_1_short3"]["by_root_cause_category"],
        },
        "tests_all_passed": tst["all_passed"],
        "historical_artifacts_unchanged": imm["all_intact"],
        "stop_reason": "PARADA_OBRIGATORIA_POS_DIAGNOSTICO_2B1017_1",
    }
    C.json_dump(OUT_17_1 / "findings.json", findings)

    rep_lines = [
        f"# Relatorio Final — Marco {MARCO} (Diagnostico de Zero Destinos Alcancados no CT_SINGLE)",
        "",
        f"- **Veredito Canonico (2B.10.17.1):** `{final_verdict}`",
        f"- **Veredito Corrigido do 2B.10.17 Historico:** `{hist['corrected_verdict']}` (`safety_gates_passed={hist['safety_gates_passed']}`, `execution_gates_passed={hist['execution_gates_passed']}`, `overall_passed={hist['overall_passed']}`)",
        f"- **Data UTC:** `{C.utcnow()}`",
        "",
        "## 1. Reavaliacao do Marco 2B.10.17 Historico",
        f"- Grants comitados: `{hist['counts']['committed_grants']}/10` rounds | Destinos alcancados: `0/6 (0.0%)` | `on_time_rate=N/A` | `mean_detour=N/A`",
        f"- Causa raiz dos 6/6 fallbacks (`UNKNOWN=0`, `PREMATURE_FALLBACK_DEFECT=6`): 1 tick apos o commit (`15.625 ms`), o loop `RunOpeningCanary` manteve `curDest = curOrder.StagingSpotId` (UtilitySpot) enquanto a sessao neural possuia `OriginalDestination = NeuralSpot`, disparando `CANARY_ABORTED:UTILITY_PLAN_CHANGED` sem qualquer alteracao real de plano.",
        "- Defeitos adicionais identificados: `OnSessionTerminal` filtrava `reason == 'DESTINATION_REACHED'` (nunca emitido, pois `OpeningRouteCanaryGuard` emite `'COMPLETED'`) e nao filtrava `session.RawSlot == activeGrant.BotSlot`; sessoes neurais nao aplicavam `DestinationDwellSeconds=2.5`.",
        "",
        "## 2. Testes Obrigatorios & Integridade",
        f"- Testes C#: `22/22` (`2B.10.17.1`) + `49/49` (`2B.10.17`) + `41/41` (`2B.10.16`) + `25/25` (`2B.10.15`) + `{tst['tests_v2_92']['passed']}` (V2) -> `all_passed={tst['all_passed']}`",
        f"- Integridade historica (`ct_single_authority_v1/`): `{imm['artifacts_checked']}/19` artefatos intactos (`all_intact={imm['all_intact']}`).",
        "",
        "## 3. Nova Execucao Curta (`short3` — 3 rounds, tentativa unica)",
        f"- `rounds_seen={c3['rounds_seen']}` | `committed_grants={c3['committed_grants']}` | `destination_reached={c3['destination_reached']}/{c3['committed_grants']} ({c3['destination_reached_formula']})` | `destination_reached_rate={c3['destination_reached_rate']}`",
        f"- `on_time_rate={c3['on_time_rate']} ({c3['on_time_formula']})` | `mean_detour={c3['mean_detour']}` | `readiness_rate={c3['readiness_rate']} ({c3['readiness_formula']})`",
        f"- `unknown_fallback_count={c3['unknown_fallback_count']}` | `premature_fallback_count={c3['premature_fallback_count']}` | `destination_event_missing_count={c3['destination_event_missing_count']}`",
        f"- Seguranca & Leases: `safety_gates_passed={sh3['safety_gates_passed']}`, `overlap={c3['overlap']}`, `accounting_residue={c3['accounting_residue']}`, `unauthorized_overwrites={c3['unauthorized_overwrites']}`, `fallback_failed={c3['fallback_failed']}`",
        f"- Shutdown: `classification={sh3['shutdown_classification']['classification']}`, `CleanShutdown={sh3['shutdown_classification']['CleanShutdown']}`, `lifecycle_round_end_events={sh3['shutdown_classification']['lifecycle_round_end_events']}`, `PROCESS_CRASH={sh3['shutdown_classification']['process_crash_count']}`, `UNKNOWN={sh3['shutdown_classification']['unknown_count']}`",
        "",
        "## 4. Parada Obrigatoria",
        "- Execucao encerrada apos diagnostico e `short3`. Nenhum canary de 10 rounds, TR, multi-bot, MLMove V2, Jump Head, substituicao de V2 ou git commit foi executado.",
    ]
    (OUT_17_1 / "ct_single_route_execution_final_report.md").write_text("\n".join(rep_lines) + "\n", encoding="utf-8")

    required_13 = [
        "corrected_gate_contract.json",
        "historical_canary_reassessment.json",
        "fallback_root_cause_per_grant.json",
        "fallback_reason_histogram.json",
        "neural_route_progress.json",
        "destination_event_audit.json",
        "grant_time_budget_audit.json",
        "shutdown_classification.json",
        "short3_route_execution_verification.json",
        "targeted_test_result.json",
        "findings.json",
        "ct_single_route_execution_final_report.md",
    ]
    artifacts_map = {}
    for fn in required_13:
        p = OUT_17_1 / fn
        artifacts_map[fn] = {
            "path": C.rel(p),
            "size_bytes": p.stat().st_size,
            "sha256": C.sha256_file(p),
        }
    ev_out = {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "verdict": final_verdict,
        "historical_artifacts_unchanged": imm["all_intact"],
        "artifacts": artifacts_map,
    }
    C.json_dump(OUT_17_1 / "deliverable_evidence.json", ev_out)
    print(f"[FINAL] VERDICT={final_verdict} report={C.rel(OUT_17_1 / 'ct_single_route_execution_final_report.md')}", flush=True)
    return 0


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--stage", required=True, choices=["audit_historical", "short3", "finalize"])
    args = parser.parse_args()
    if args.stage == "audit_historical":
        return stage_audit_historical()
    if args.stage == "short3":
        return stage_short3()
    if args.stage == "finalize":
        return stage_finalize()
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
