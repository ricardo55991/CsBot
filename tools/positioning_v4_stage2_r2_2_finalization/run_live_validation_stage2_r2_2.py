#!/usr/bin/env python3
"""
Validação Live Progressiva do Stage 2-R2.2 — CT Physical Package Finalization.
Estágios: Shadow5 -> Smoke5 -> Diagnostic20 -> Canary30 -> Validation60.
"""

from __future__ import annotations

import argparse
import datetime
import hashlib
import json
import os
import pathlib
import shutil
import subprocess
import sys
import time
from typing import Any, Dict, List, Optional

REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_r2_2_physical_package_finalization_v1"
SERVER_ROOT = pathlib.Path(r"H:\CS2_AI_Server\game")
CS2_EXE = SERVER_ROOT / "bin/win64/cs2.exe"
PLUGIN_DIR = SERVER_ROOT / "csgo/addons/counterstrikesharp/plugins/CsBotManager"
PLUGIN_LOGS = PLUGIN_DIR / "logs"
MATCH_FLAG = pathlib.Path(r"H:\CS2_AI_Server\debug_logs\match_completed.flag")
REPO_DLL = REPO_ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
SERVER_DLL = PLUGIN_DIR / "CsBotManager.dll"

EXTERNAL_MARKERS = ("ENEMY_VISIBLE", "DAMAGE", "ROUND_END", "DEATH", "PLUGIN_UNLOAD", "BOMB_PLANTED", "QUORUM", "FALLBACK_SURVIVORS", "DEGRADED_COVERAGE_UNSAFE")


def sha256_file(p: pathlib.Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for b in iter(lambda: f.read(1048576), b""):
            h.update(b)
    return h.hexdigest()


def count_cs2() -> int:
    r = subprocess.run(
        ["powershell", "-NoProfile", "-Command", "(Get-Process cs2 -ErrorAction SilentlyContinue | Measure-Object).Count"],
        capture_output=True, text=True, check=False,
    )
    try:
        return int(r.stdout.strip() or "0")
    except ValueError:
        return 0


def kill_cs2() -> None:
    subprocess.run(
        ["powershell", "-NoProfile", "-Command", "Get-Process cs2 -ErrorAction SilentlyContinue | Stop-Process -Force"],
        capture_output=True, text=True, check=False,
    )
    time.sleep(2.0)


def _is_external(reason: str) -> bool:
    u = reason.upper()
    if "CT_GLOBAL_DEADLINE_EXCEEDED" in u or "CLEANUP_FAILED" in u:
        return False
    return any(m in u for m in EXTERNAL_MARKERS)


def _safe_rate(num: int, den: int) -> Optional[float]:
    if den <= 0:
        return None
    return round(num / den, 4)


def evaluate_gates(stage: str, res: Dict[str, Any]) -> Dict[str, bool]:
    base_clean = (
        res["binary_match"]
        and res["cs2_after"] == 0
        and res["cleanup_failures"] == 0
        and res["trace_overflow_count"] == 0
        and res["trace_write_errors"] == 0
        and res["double_advance_violations"] == 0
        and res["profile_mismatches"] == 0
        and res["profile_reentry_after_confirm"] == 0
        and res["profile_duplicate_activation"] == 0
        and res["stale_profile_instance"] == 0
        and res["false_traversal_confirmations"] == 0
        and res["same_corridor_simultaneous_releases"] == 0
    )
    if stage == "Shadow5":
        return {
            "binary_and_clean_runtime": base_clean,
            "ge_5_ct_5v_plans": res["shadow_plans_logged"] >= 5,
            "zero_physical_commands": res["initial_5_of_5_commits"] == 0,
            "a_mid_b_present": res["a_mid_b_observed"],
            "rotation_shadow_logged": res["rotation_shadow_events"] >= 5,
            "retake_defuse_shadow_logged": res["retake_defuse_shadow_events"] >= 5,
            "zero_duplicate_destination": res["duplicate_destination_violations"] == 0,
        }
    if stage == "Smoke5":
        return {
            "binary_and_clean_runtime": base_clean,
            "ge_3_five_ct_commits": res["initial_5_of_5_commits"] >= 3,
            "zero_deadline_cancels": res["ct_global_deadline_exceeded_cancels"] == 0,
            "zero_edge_failures": res["edge_failures"] == 0,
            "zero_partial_commit": res["partial_commit_violations"] == 0,
            "zero_duplicate_destination": res["duplicate_destination_violations"] == 0,
            "cleanup_zero_residue": res["active_leases_remaining"] == 0 and res["active_reservations_remaining"] == 0,
            "tick_trace_present": res["tick_trace_lines"] > 0,
        }
    if stage == "Diagnostic20":
        return {
            "binary_and_clean_runtime": base_clean,
            "a_mid_b_present": res["a_mid_b_observed"],
            "ge_8_five_ct_commits": res["initial_5_of_5_commits"] >= 8,
            "handoff_ge_80pct": (res["controllable_handoff_rate"] is not None and res["controllable_handoff_rate"] >= 0.80),
            "ge_2_completed_rounds": res["distinct_completed_rounds"] >= 2,
            "zero_deadline_cancels": res["ct_global_deadline_exceeded_cancels"] == 0,
            "zero_partial_commit": res["partial_commit_violations"] == 0,
            "zero_duplicate_destination": res["duplicate_destination_violations"] == 0,
            "zero_knife_at_risk": res["knife_at_risk_violations"] == 0,
            "zero_residue": res["active_leases_remaining"] == 0 and res["active_reservations_remaining"] == 0,
            "tick_trace_present": res["tick_trace_lines"] > 0,
        }
    if stage == "Canary30":
        return {
            "binary_and_clean_runtime": base_clean,
            "ge_12_five_ct_commits": res["initial_5_of_5_commits"] >= 12,
            "a_mid_b_present": res["a_mid_b_observed"],
            "handoff_ge_80pct": (res["controllable_handoff_rate"] is not None and res["controllable_handoff_rate"] >= 0.80),
            "ge_4_completed_rounds": res["distinct_completed_rounds"] >= 4,
            "zero_deadline_cancels": res["ct_global_deadline_exceeded_cancels"] == 0,
            "zero_hard_block_violations": res["simultaneous_five_ct_rotations"] == 0 and res["simultaneous_site_abandonments"] == 0,
            "zero_residue": res["active_leases_remaining"] == 0 and res["active_reservations_remaining"] == 0,
            "tick_trace_present": res["tick_trace_lines"] > 0,
        }
    return {
        "binary_and_clean_runtime": base_clean,
        "ge_25_five_ct_commits": res["initial_5_of_5_commits"] >= 25,
        "ge_2_of_3_windows_ge_5": res["validation60_windows_20"]["windows_ge_5"] >= 2,
        "handoff_ge_80pct": (res["controllable_handoff_rate"] is not None and res["controllable_handoff_rate"] >= 0.80),
        "ge_8_completed_rounds": res["distinct_completed_rounds"] >= 8,
        "zero_deadline_cancels": res["ct_global_deadline_exceeded_cancels"] == 0,
        "zero_partial_commit": res["partial_commit_violations"] == 0,
        "zero_duplicate_destination": res["duplicate_destination_violations"] == 0,
        "zero_knife_at_risk": res["knife_at_risk_violations"] == 0,
        "zero_gap_and_dual_owner": res["ownership_gap_ticks_total"] == 0 and res["dual_owner_ticks_total"] == 0,
        "zero_site_abandonment": res["simultaneous_site_abandonments"] == 0,
        "zero_residue": res["active_leases_remaining"] == 0 and res["active_reservations_remaining"] == 0,
        "tick_trace_present": res["tick_trace_lines"] > 0,
    }


def run_stage(stage: str, target_rounds: int, max_wait_s: int, shadow_only: bool) -> Dict[str, Any]:
    stage_dir = OUT_DIR / f"live_{stage.lower()}"
    stage_dir.mkdir(parents=True, exist_ok=True)
    if count_cs2() > 0:
        kill_cs2()

    ev_log = PLUGIN_LOGS / "positioning_v4_ct_full_team_events.jsonl"
    sum_log = PLUGIN_LOGS / "positioning_v4_ct_full_team_summary.json"
    trace_log = PLUGIN_LOGS / "positioning_v4_ct_tick_trace.jsonl"
    for p in (ev_log, sum_log, trace_log, MATCH_FLAG):
        if p.exists():
            try:
                p.unlink()
            except Exception:
                pass

    env = os.environ.copy()
    env["CSBOT_POSITIONING_V4_CT_FULL_TEAM_ENABLED"] = "true"
    env["CSBOT_POSITIONING_V4_CT_FIVE_BOT_ENABLED"] = "true"
    env["CSBOT_POSITIONING_V4_CT_ROTATION_ENABLED"] = "true"
    env["CSBOT_POSITIONING_V4_CT_RETAKE_DEFUSE_SHADOW_ENABLED"] = "true"
    env["CSBOT_POSITIONING_V4_CT_SHADOW_ONLY_ENABLED"] = "true" if shadow_only else "false"
    env["CSBOT_MATCH_TARGET_ROUNDS"] = str(target_rounds)

    args = [
        str(CS2_EXE), "-dedicated", "-usercon", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", "10", "+bot_quota_mode", "normal",
        "+mp_ignore_round_win_conditions", "0",
        "+mp_halftime", "0", "+mp_match_end_restart", "0",
        "+mp_maxrounds", str(target_rounds),
        "+mp_roundtime", "0.85", "+mp_freezetime", "2", "+mp_round_restart_delay", "1",
        "+mp_warmup_end",
    ]

    t0 = time.time()
    try:
        proc = subprocess.Popen(args, cwd=str(SERVER_ROOT / "bin/win64"), env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        while time.time() - t0 < max_wait_s:
            time.sleep(3.0)
            if ev_log.exists():
                events = []
                for l in ev_log.read_text(encoding="utf-8", errors="replace").splitlines():
                    if l.strip():
                        try:
                            events.append(json.loads(l))
                        except Exception:
                            pass
                if shadow_only:
                    sh = [e for e in events if e.get("event_type") == "V4_CT_SHADOW_PLAN_LOGGED"]
                    if len(sh) >= target_rounds:
                        time.sleep(3.0)
                        break
                else:
                    commits = [e for e in events if e.get("event_type") == "V4_CT_PLAN_ATOMIC_COMMITTED"]
                    max_r = max((e.get("round_id", 0) for e in commits), default=0)
                    if max_r >= target_rounds and (time.time() - t0) > 45:
                        time.sleep(10.0)
                        break
            if MATCH_FLAG.exists():
                time.sleep(3.0)
                break
            if proc.poll() is not None:
                break
    finally:
        kill_cs2()

    elapsed_s = round(time.time() - t0, 2)
    cs2_after = count_cs2()

    events_list: List[Dict[str, Any]] = []
    summary_data: Dict[str, Any] = {}
    tick_trace_lines = 0

    if ev_log.exists():
        dst_ev = stage_dir / "positioning_v4_ct_full_team_events.jsonl"
        shutil.copy2(ev_log, dst_ev)
        for l in dst_ev.read_text(encoding="utf-8", errors="replace").splitlines():
            if l.strip():
                try:
                    events_list.append(json.loads(l))
                except Exception:
                    pass
    if sum_log.exists():
        dst_sum = stage_dir / "positioning_v4_ct_full_team_summary.json"
        shutil.copy2(sum_log, dst_sum)
        summary_data = json.loads(dst_sum.read_text(encoding="utf-8"))
    if trace_log.exists():
        dst_tr = stage_dir / "positioning_v4_ct_tick_trace.jsonl"
        shutil.copy2(trace_log, dst_tr)
        with dst_tr.open("r", encoding="utf-8-sig", errors="replace") as f:
            tick_trace_lines = sum(1 for l in f if l.strip())

    commits = [e for e in events_list if e.get("event_type") == "V4_CT_PLAN_ATOMIC_COMMITTED"]
    shadows = [e for e in events_list if e.get("event_type") == "V4_CT_SHADOW_PLAN_LOGGED"]
    handoffs = [e for e in events_list if e.get("event_type") == "V4_CT_TO_V3_HANDOFF_APPROVED"]
    completed = [e for e in events_list if e.get("event_type") == "V4_CT_PLAN_COMPLETED"]
    cancelled = [e for e in events_list if e.get("event_type") == "V4_CT_PLAN_CANCELLED_UTILITY_RESTORED"]
    member_removed = [e for e in events_list if e.get("event_type") == "V4_CT_MEMBER_REMOVED"]
    member_removal_failed = [e for e in events_list if e.get("event_type") == "V4_CT_MEMBER_REMOVAL_FAILED"]
    revalidated = [e for e in events_list if e.get("event_type") == "V4_CT_MEMBER_REVALIDATED"]
    rot_ev = [e for e in events_list if e.get("event_type") == "V4_CT_ROTATION_SHADOW_EVALUATED"]
    ret_ev = [e for e in events_list if e.get("event_type") == "V4_CT_RETAKE_DEFUSE_SHADOW_LOGGED"]

    degraded_rounds = {e.get("round_id", 0) for e in member_removed}
    full_5_of_5_handoffs = [e for e in handoffs if str(e.get("details", {}).get("execution_classification", "")) == "ACTIVE_FULL_TEAM_5_OF_5"]
    degraded_survivor_handoffs = [e for e in handoffs if str(e.get("details", {}).get("execution_classification", "")) == "INITIAL_FULL_TEAM_COMMIT_DEGRADED_AFTER_MEMBER_LOSS"]
    full_team_completions = [e for e in completed if str(e.get("details", {}).get("execution_classification", "")) == "ACTIVE_FULL_TEAM_5_OF_5"]
    degraded_completions = [e for e in completed if str(e.get("details", {}).get("execution_classification", "")) == "INITIAL_FULL_TEAM_COMMIT_DEGRADED_AFTER_MEMBER_LOSS"]

    deadline_cancels = sum(1 for c in cancelled if "CT_GLOBAL_DEADLINE_EXCEEDED" in str(c.get("details", {}).get("reason", "")).upper())
    bot_invalid_collective_cancels = sum(1 for c in cancelled if "CT_BOT_INVALID_OR_DEAD" in str(c.get("details", {}).get("reason", "")).upper())

    plan_events = shadows if shadow_only else commits
    a_mid_b = all(any(e.get("details", {}).get(k, 0) > 0 for e in plan_events) for k in ("count_a", "count_mid", "count_b"))
    ext_c = sum(1 for c in cancelled if _is_external(str(c.get("details", {}).get("reason", ""))))
    ctrl_opps = max(len(handoffs), len(commits) - ext_c)
    rate = _safe_rate(len(handoffs), ctrl_opps)
    degraded_opps = len(degraded_rounds)
    full_5_opps = max(len(full_5_of_5_handoffs), ctrl_opps - degraded_opps)

    w1 = sum(1 for e in commits if 1 <= e.get("round_id", 0) <= 20)
    w2 = sum(1 for e in commits if 21 <= e.get("round_id", 0) <= 40)
    w3 = sum(1 for e in commits if 41 <= e.get("round_id", 0) <= 60)

    repo_sha = sha256_file(REPO_DLL)
    srv_sha = sha256_file(SERVER_DLL)

    res: Dict[str, Any] = {
        "schema_version": "stage2_r2_2_ct_live_stage_report_v1",
        "generated_at_utc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
        "data_nature": "REAL",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "stage": stage,
        "target_rounds": target_rounds,
        "elapsed_s": elapsed_s,
        "cs2_after": cs2_after,
        "repo_dll_sha256": repo_sha,
        "server_dll_sha256": srv_sha,
        "binary_match": repo_sha == srv_sha,
        "initial_5_of_5_commits": len(commits),
        "shadow_plans_logged": len(shadows),
        "a_mid_b_observed": a_mid_b,
        "handoffs_total": len(handoffs),
        "full_5_of_5_handoff_opportunities": full_5_opps,
        "full_5_of_5_handoffs": len(full_5_of_5_handoffs),
        "full_5_of_5_handoff_rate": _safe_rate(len(full_5_of_5_handoffs), full_5_opps),
        "degraded_execution_opportunities": degraded_opps,
        "degraded_survivor_handoffs": len(degraded_survivor_handoffs),
        "degraded_survivor_handoff_rate": _safe_rate(len(degraded_survivor_handoffs), degraded_opps),
        "distinct_handoff_rounds": len({e.get("round_id", 0) for e in handoffs}),
        "plans_completed_total": len(completed),
        "full_team_completions": len(full_team_completions),
        "degraded_completions": len(degraded_completions),
        "distinct_completed_rounds": len({e.get("round_id", 0) for e in completed}),
        "member_losses": len(member_removed),
        "transient_invalid_recoveries": len(revalidated),
        "collective_cancellations": len(cancelled),
        "external_cancellations": ext_c,
        "ct_global_deadline_exceeded_cancels": deadline_cancels,
        "ct_bot_invalid_or_dead_collective_cancels": bot_invalid_collective_cancels,
        "cleanup_failures": len(member_removal_failed) + int(summary_data.get("cleanup_failures", 0)),
        "controllable_opportunities": ctrl_opps,
        "controllable_handoff_rate": rate,
        "controllable_handoff_formula": f"{len(handoffs)}/{ctrl_opps}",
        "rotation_shadow_events": len(rot_ev),
        "retake_defuse_shadow_events": len(ret_ev),
        "tick_trace_lines": tick_trace_lines,
        "trace_overflow_count": int(summary_data.get("trace_overflow_count", 0)),
        "trace_write_errors": int(summary_data.get("trace_write_errors", 0)),
        "edge_profile_activations": int(summary_data.get("edge_profile_activations", 0)),
        "direct_edge_activations": int(summary_data.get("direct_edge_activations", 0)),
        "alternative_route_activations": int(summary_data.get("alternative_route_activations", 0)),
        "forbidden_edge_rejections": int(summary_data.get("forbidden_edge_rejections", 0)),
        "local_recovery_attempts": int(summary_data.get("local_recovery_attempts", 0)),
        "local_recovery_successes": int(summary_data.get("local_recovery_successes", 0)),
        "edge_failures": int(summary_data.get("edge_failures", 0)),
        "profile_mismatches": int(summary_data.get("profile_mismatches", 0)),
        "edge_state_resets": int(summary_data.get("edge_state_resets", 0)),
        "double_advance_violations": int(summary_data.get("double_advance_violations", 0)),
        "remaining_deadline_rejections": int(summary_data.get("remaining_deadline_rejections", 0)),
        "profile_reentry_after_confirm": int(summary_data.get("profile_reentry_after_confirm", 0)),
        "profile_duplicate_activation": int(summary_data.get("profile_duplicate_activation", 0)),
        "stale_profile_instance": int(summary_data.get("stale_profile_instance", 0)),
        "spawn_departure_wave_releases": int(summary_data.get("spawn_departure_wave_releases", 0)),
        "spawn_departure_hold_ticks": int(summary_data.get("spawn_departure_hold_ticks", 0)),
        "spawn_dynamic_collisions_prevented": int(summary_data.get("spawn_dynamic_collisions_prevented", 0)),
        "false_traversal_confirmations": int(summary_data.get("false_traversal_confirmations", 0)),
        "same_corridor_simultaneous_releases": int(summary_data.get("same_corridor_simultaneous_releases", 0)),
        "exit_corridor_confirmations": int(summary_data.get("exit_corridor_confirmations", 0)),
        "backtrack_rejections": int(summary_data.get("backtrack_rejections", 0)),
        "market_entry_1557_1556_activations": int(summary_data.get("market_entry_1557_1556_activations", 0)),
        "knife_at_risk_violations": int(summary_data.get("knife_at_risk_violations", 0)),
        "duplicate_destination_violations": int(summary_data.get("duplicate_destination_violations", 0)),
        "partial_commit_violations": int(summary_data.get("partial_commit_violations", 0)),
        "simultaneous_five_ct_rotations": int(summary_data.get("simultaneous_five_ct_rotations", 0)),
        "simultaneous_site_abandonments": int(summary_data.get("simultaneous_site_abandonments", 0)),
        "ownership_gap_ticks_total": int(summary_data.get("ownership_gap_ticks_total", 0)),
        "dual_owner_ticks_total": int(summary_data.get("dual_owner_ticks_total", 0)),
        "active_leases_remaining": int(summary_data.get("active_leases_remaining", 0)),
        "active_reservations_remaining": int(summary_data.get("active_reservations_remaining", 0)),
        "validation60_windows_20": {"w1": w1, "w2": w2, "w3": w3, "windows_ge_5": sum(1 for w in (w1, w2, w3) if w >= 5)},
    }
    gates = evaluate_gates(stage, res)
    res["gates"] = gates
    res["stage_verdict"] = "PASS" if all(gates.values()) else "FAIL"

    report_p = stage_dir / f"{stage.lower()}_report.json"
    report_p.write_text(json.dumps(res, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(json.dumps({
        "stage": stage,
        "verdict": res["stage_verdict"],
        "commits_5_of_5": res["initial_5_of_5_commits"],
        "shadows": res["shadow_plans_logged"],
        "handoffs_total": res["handoffs_total"],
        "completed": res["plans_completed_total"],
        "deadline_cancels": res["ct_global_deadline_exceeded_cancels"],
        "edge_fail": res["edge_failures"],
        "exit_conf": res["exit_corridor_confirmations"],
        "mkt1557": res["market_entry_1557_1556_activations"],
        "reentries": res["profile_reentry_after_confirm"],
        "same_corr_sim": res["same_corridor_simultaneous_releases"],
        "wave_rel": res["spawn_departure_wave_releases"],
        "ctrl_rate": res["controllable_handoff_formula"],
        "cs2": cs2_after,
    }))
    return res


def main() -> int:
    p = argparse.ArgumentParser()
    p.add_argument("--stage", choices=["Shadow5", "Smoke5", "Diagnostic20", "Canary30", "Validation60"], required=True)
    args = p.parse_args()
    cfg = {
        "Shadow5": (5, 420, True),
        "Smoke5": (5, 420, False),
        "Diagnostic20": (20, 960, False),
        "Canary30": (30, 1500, False),
        "Validation60": (60, 3000, False),
    }[args.stage]
    res = run_stage(args.stage, cfg[0], cfg[1], cfg[2])
    return 0 if res["stage_verdict"] == "PASS" else 1


if __name__ == "__main__":
    sys.exit(main())
