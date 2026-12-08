#!/usr/bin/env python3
"""Macrofase 2B.12-R2 - Fases P, Q e R: Runner live progressivo com auditoria tick-a-tick (21 campos).

Estagios:
  - Diagnostic20: ate 20 rounds (nao encerra antes de observar >=1 A, >=1 B, >=1 B Apps e >=2 handoffs em rounds distintos, ou 20 rounds)
  - Canary30: 30 rounds fixos (somente se Diagnostic20 verde)
  - Validation60: 60 rounds fixos (somente se Canary30 verde)
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import time
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parents[2]
OUT_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v4_team_planner"
    / "runtime_stabilization_2b12_r2_v1"
)
SERVER_ROOT = Path(r"H:\CS2_AI_Server\game")
CS2_EXE = SERVER_ROOT / "bin" / "win64" / "cs2.exe"
PLUGIN_DIR = SERVER_ROOT / "csgo" / "addons" / "counterstrikesharp" / "plugins" / "CsBotManager"
PLUGIN_LOGS = PLUGIN_DIR / "logs"
REPO_DLL = REPO_ROOT / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
SERVER_DLL = PLUGIN_DIR / "CsBotManager.dll"
MATCH_FLAG = Path(r"H:\CS2_AI_Server\debug_logs\match_completed.flag")

REQUIRED_21_TRACE_FIELDS = [
    "active_weapon",
    "active_weapon_handle",
    "requested_weapon",
    "weapon_writer",
    "weapon_command",
    "NextPrimaryAttackTick",
    "deploy_ready",
    "weapon_ready_stability_ticks",
    "current_position",
    "velocity",
    "current_nav_area",
    "current_portal",
    "waypoint_index",
    "topological_progress_reason",
    "stuck_classification",
    "recovery_attempt",
    "recovery_node",
    "phase",
    "phase_deadline",
    "movement_authority_owner",
    "weapon_authority_owner",
]


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for c in iter(lambda: f.read(65536), b""):
            h.update(c)
    return h.hexdigest()


def count_cs2() -> int:
    try:
        out = subprocess.check_output(
            ["powershell", "-NoProfile", "-Command", "(Get-Process -Name cs2 -ErrorAction SilentlyContinue).Count"],
            text=True,
            timeout=10,
        ).strip()
        return int(out) if out else 0
    except Exception:
        return 0


def kill_cs2() -> None:
    subprocess.run(
        ["powershell", "-NoProfile", "-Command", "Get-Process -Name cs2 -ErrorAction SilentlyContinue | Stop-Process -Force"],
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
        timeout=15,
    )
    time.sleep(2)


def run_stage(stage_name: str, target_rounds: int, max_wait_s: int, allow_diag20_early_stop: bool) -> dict[str, Any]:
    stage_dir = OUT_DIR / f"live_{stage_name.lower()}"
    stage_dir.mkdir(parents=True, exist_ok=True)
    if count_cs2() > 0:
        kill_cs2()

    ev_log = PLUGIN_LOGS / "positioning_v4_full_route_events.jsonl"
    sum_log = PLUGIN_LOGS / "positioning_v4_full_route_summary.json"
    trace_log = PLUGIN_LOGS / "positioning_v4_tick_trace.jsonl"
    for p in (ev_log, sum_log, trace_log, MATCH_FLAG):
        if p.exists():
            try:
                p.unlink()
            except Exception:
                pass

    env = os.environ.copy()
    env["CSBOT_POSITIONING_V4_ENABLED"] = "true"
    env["CSBOT_POSITIONING_V4_FULL_ROUTE_ENABLED"] = "true"
    env["CSBOT_POSITIONING_V4_TR_TWO_BOT_ENABLED"] = "true"
    env["CSBOT_OPENING_CANARY_MODE"] = "COMBINED"
    env["CSBOT_TEAM_OPENING_CANARY_ENABLED"] = "true"
    env["CSBOT_POSITIONING_AUTHORITY_ENABLED"] = "true"
    env["CSBOT_POSITIONING_AUTHORITY_MODE"] = "COMBINED"
    env["CSBOT_MATCH_TARGET_ROUNDS"] = str(target_rounds)

    args = [
        str(CS2_EXE),
        "-dedicated", "-usercon", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", "10", "+bot_quota_mode", "normal",
        "+mp_ignore_round_win_conditions", "0",
        "+mp_halftime", "0",
        "+mp_match_end_restart", "0",
        "+mp_maxrounds", str(target_rounds),
        "+mp_roundtime", "0.85", "+mp_freezetime", "2", "+mp_round_restart_delay", "1",
        "+mp_warmup_end",
    ]

    t0 = time.time()
    early_stopped = False
    try:
        proc = subprocess.Popen(
            args,
            cwd=str(SERVER_ROOT / "bin" / "win64"),
            env=env,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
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
                commits = [e for e in events if e.get("event_type") == "V4_PLAN_ATOMIC_COMMITTED"]
                handoffs = [e for e in events if e.get("event_type") == "V4_TO_V3_HANDOFF_APPROVED"]
                completed = [e for e in events if e.get("event_type") == "V4_PLAN_COMPLETED"]
                max_round = max((e.get("round_id", 0) for e in events), default=0)
                if max_round >= target_rounds and (time.time() - t0) > 60:
                    time.sleep(10.0)
                    break
                if allow_diag20_early_stop:
                    sites = {e.get("details", {}).get("bombsite", "") for e in commits}
                    b_choke = sum(1 for e in commits if e.get("details", {}).get("uses_b_apps_choke") is True)
                    h_rounds = {e.get("round_id", 0) for e in handoffs}
                    c_rounds = {e.get("round_id", 0) for e in completed}
                    if ("A" in sites and "B" in sites and b_choke >= 1 and len(h_rounds) >= 2 and len(c_rounds) >= 2 and len(commits) >= 6):
                        early_stopped = True
                        time.sleep(5.0)
                        break
            if MATCH_FLAG.exists():
                time.sleep(2.0)
                break
            if proc.poll() is not None:
                break
    finally:
        kill_cs2()

    elapsed_s = round(time.time() - t0, 2)
    cs2_after = count_cs2()

    events_list: list[dict[str, Any]] = []
    summary_data: dict[str, Any] = {}
    trace_count = 0
    trace_fields_ok = False
    topo_progress_count = 0
    primary_ready_staging_ok = True
    grenade_in_staging_count = 0
    knife_in_staging_count = 0

    if ev_log.exists():
        dst_ev = stage_dir / "positioning_v4_full_route_events.jsonl"
        shutil.copy2(ev_log, dst_ev)
        for l in dst_ev.read_text(encoding="utf-8", errors="replace").splitlines():
            if l.strip():
                try:
                    events_list.append(json.loads(l))
                except Exception:
                    pass
    if sum_log.exists():
        dst_sum = stage_dir / "positioning_v4_full_route_summary.json"
        shutil.copy2(sum_log, dst_sum)
        try:
            summary_data = json.loads(dst_sum.read_text(encoding="utf-8"))
        except Exception:
            pass
    if trace_log.exists():
        dst_tr = stage_dir / "positioning_v4_tick_trace.jsonl"
        shutil.copy2(trace_log, dst_tr)
        for l in dst_tr.read_text(encoding="utf-8", errors="replace").splitlines():
            if not l.strip():
                continue
            try:
                tr = json.loads(l)
            except Exception:
                continue
            trace_count += 1
            if trace_count == 1:
                trace_fields_ok = all(k in tr for k in REQUIRED_21_TRACE_FIELDS)
            if tr.get("topological_progress_reason") not in (None, "", "HOLD_CURRENT", "NONE"):
                topo_progress_count += 1
            ph = str(tr.get("phase", ""))
            wp = str(tr.get("active_weapon", "")).lower()
            if ph in ("STAGING_APPROACH", "STAGING_READY", "FINAL_APPROACH_V3"):
                if "knife" in wp or "bayonet" in wp:
                    knife_in_staging_count += 1
                if any(g in wp for g in ("grenade", "flashbang", "molotov", "decoy", "c4")):
                    grenade_in_staging_count += 1

    commits = [e for e in events_list if e.get("event_type") == "V4_PLAN_ATOMIC_COMMITTED"]
    handoffs = [e for e in events_list if e.get("event_type") == "V4_TO_V3_HANDOFF_APPROVED"]
    completed = [e for e in events_list if e.get("event_type") == "V4_PLAN_COMPLETED"]
    cancelled = [e for e in events_list if e.get("event_type") == "V4_PLAN_CANCELLED_UTILITY_RESTORED"]

    cancel_reasons: dict[str, int] = {}
    for c in cancelled:
        r = c.get("details", {}).get("reason", "UNKNOWN")
        cancel_reasons[r] = cancel_reasons.get(r, 0) + 1

    a_plans = sum(1 for e in commits if e.get("details", {}).get("bombsite") == "A")
    b_plans = sum(1 for e in commits if e.get("details", {}).get("bombsite") == "B")
    b_choke = sum(1 for e in commits if e.get("details", {}).get("uses_b_apps_choke") is True)
    external_cancels = sum(
        v for k, v in cancel_reasons.items()
        if any(x in k for x in ("ENEMY_VISIBLE", "CONTACT", "DAMAGE", "BOT_DEATH", "C4_REVISION", "OBJECTIVE_REVISION", "ROUND_END"))
    )
    controllable_opps = max(0, len(commits) - external_cancels)
    handoff_rate = round(len(handoffs) / controllable_opps, 4) if controllable_opps > 0 else None

    result = {
        "schema_version": "2b12_r2_live_stage_report_v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL_OBSERVED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "stage": stage_name,
        "target_rounds": target_rounds,
        "elapsed_s": elapsed_s,
        "early_stopped": early_stopped,
        "cs2_after": cs2_after,
        "repo_dll_sha256": sha256_file(REPO_DLL),
        "server_dll_sha256": sha256_file(SERVER_DLL),
        "plans_committed": len(commits),
        "distinct_rounds_committed": len({e.get("round_id", 0) for e in commits}),
        "a_plans_committed": a_plans,
        "b_plans_committed": b_plans,
        "b_apps_choke_exercised_plans": b_choke,
        "handoffs_v4_to_v3": len(handoffs),
        "distinct_handoff_rounds": len({e.get("round_id", 0) for e in handoffs}),
        "plans_completed": len(completed),
        "distinct_completed_rounds": len({e.get("round_id", 0) for e in completed}),
        "plans_cancelled_utility_restored": len(cancelled),
        "cancel_reasons": cancel_reasons,
        "external_cancellations": external_cancels,
        "controllable_opportunities": controllable_opps,
        "controllable_handoff_rate": handoff_rate,
        "knife_at_risk_violations": summary_data.get("knife_at_risk_violations", 0),
        "simultaneous_choke_violations": summary_data.get("simultaneous_choke_violations", 0),
        "suppressed_weapon_writes_count": summary_data.get("suppressed_weapon_writes_count", 0),
        "unrecovered_stuck_count": summary_data.get("unrecovered_stuck_count", 0),
        "active_leases_remaining": summary_data.get("active_leases_remaining", 0),
        "active_corridor_tokens_remaining": summary_data.get("active_corridor_tokens_remaining", 0),
        "tick_trace_audit": {
            "records_count": trace_count,
            "all_21_required_fields_present": trace_fields_ok,
            "topological_progress_events": topo_progress_count,
            "knife_in_staging_trace_count": knife_in_staging_count,
            "grenade_in_staging_trace_count": grenade_in_staging_count,
        },
        "summary_raw": summary_data,
    }
    (stage_dir / f"{stage_name.lower()}_report.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    return result


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--stage", required=True, choices=["Diagnostic20", "Canary30", "Validation60"])
    args = ap.parse_args()

    cfg = {
        "Diagnostic20": (20, 900, True),
        "Canary30": (30, 1200, False),
        "Validation60": (60, 2400, False),
    }[args.stage]

    res = run_stage(args.stage, cfg[0], cfg[1], cfg[2])
    print(json.dumps({
        "stage": res["stage"],
        "elapsed_s": res["elapsed_s"],
        "cs2_after": res["cs2_after"],
        "plans_committed": res["plans_committed"],
        "a_plans": res["a_plans_committed"],
        "b_plans": res["b_plans_committed"],
        "b_choke": res["b_apps_choke_exercised_plans"],
        "handoffs_v4_to_v3": res["handoffs_v4_to_v3"],
        "plans_completed": res["plans_completed"],
        "controllable_opps": res["controllable_opportunities"],
        "controllable_handoff_rate": res["controllable_handoff_rate"],
        "cancel_reasons": res["cancel_reasons"],
        "suppressed_weapon_writes": res["suppressed_weapon_writes_count"],
        "knife_at_risk": res["knife_at_risk_violations"],
        "tick_trace_records": res["tick_trace_audit"]["records_count"],
        "all_21_fields": res["tick_trace_audit"]["all_21_required_fields_present"],
        "topo_progress_events": res["tick_trace_audit"]["topological_progress_events"],
        "leases_remaining": res["active_leases_remaining"],
    }, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
