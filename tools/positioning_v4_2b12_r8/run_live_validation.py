#!/usr/bin/env python3
"""Macrofase 2B.12-R8: Runner live progressivo (Diagnostic20 / Canary30 / Validation60) com auditoria de colisao V3."""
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
OUT_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/native_ccsbot_suppression_2b12_r8_v1"
SERVER_ROOT = Path(r"H:\CS2_AI_Server\game")
CS2_EXE = SERVER_ROOT / "bin/win64/cs2.exe"
PLUGIN_DIR = SERVER_ROOT / "csgo/addons/counterstrikesharp/plugins/CsBotManager"
PLUGIN_LOGS = PLUGIN_DIR / "logs"
REPO_DLL = REPO_ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
SERVER_DLL = PLUGIN_DIR / "CsBotManager.dll"
MATCH_FLAG = Path(r"H:\CS2_AI_Server\debug_logs\match_completed.flag")

EXTERNAL_MARKERS = ("ENEMY_VISIBLE", "CONTACT", "DAMAGE", "BOT_DEATH", "C4_REVISION", "OBJECTIVE_REVISION", "ROUND_END")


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
            text=True, timeout=10,
        ).strip()
        return int(out) if out else 0
    except Exception:
        return 0


def kill_cs2() -> None:
    subprocess.run(
        ["powershell", "-NoProfile", "-Command", "Get-Process -Name cs2 -ErrorAction SilentlyContinue | Stop-Process -Force"],
        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=15,
    )
    time.sleep(2)


def _is_external(reason: str) -> bool:
    return any(x in reason for x in EXTERNAL_MARKERS)


def audit_v3_collisions(cat_log: Path, cat_start_offset: int, events_list: list[dict[str, Any]]) -> dict[str, int]:
    v4_windows: dict[int, tuple[set[int], int, int]] = {}
    for e in events_list:
        r = e.get("round_id", 0)
        et = e.get("event_type", "")
        if et == "V4_PLAN_ATOMIC_COMMITTED":
            d = e.get("details", {})
            v4_windows[r] = ({d.get("slot_a", -1), d.get("slot_b", -1)}, e.get("tick", 0), e.get("tick", 0) + 2500)
        elif et in ("V4_PLAN_COMPLETED", "V4_PLAN_CANCELLED_UTILITY_RESTORED") and r in v4_windows:
            slots, t0, _ = v4_windows[r]
            v4_windows[r] = (slots, t0, e.get("tick", t0))

    v3_collision_ticks = 0
    hunt_state_ticks = 0
    if cat_log.exists() and v4_windows:
        with cat_log.open("rb") as f:
            f.seek(min(cat_start_offset, cat_log.stat().st_size))
            for raw in f:
                try:
                    o = json.loads(raw.decode("utf-8", errors="replace"))
                except Exception:
                    continue
                r = o.get("round_id", 0)
                if r not in v4_windows:
                    continue
                slots, t0, t1 = v4_windows[r]
                tk = o.get("tick", -1)
                if o.get("bot_slot") in slots and t0 <= tk <= t1:
                    v3_collision_ticks += 1
                    if o.get("native_state") == "Hunt":
                        hunt_state_ticks += 1
    return {"v3_collision_ticks_on_v4_slots": v3_collision_ticks, "hunt_state_ticks_on_v4_slots": hunt_state_ticks}


def evaluate_stage_gates(stage_name: str, res: dict[str, Any], events_list: list[dict[str, Any]]) -> dict[str, bool]:
    base_clean = (
        res["cs2_after"] == 0
        and res["repo_dll_sha256"] == res["server_dll_sha256"]
        and res["knife_at_risk_violations"] == 0
        and res["simultaneous_choke_violations"] == 0
        and res["active_leases_remaining"] == 0
        and res["v3_collision_ticks_on_v4_slots"] == 0
    )
    rate = res["controllable_handoff_rate"]
    rate_ge_80 = (rate is not None and rate >= 0.80)

    if stage_name == "Diagnostic20":
        return {
            "a_execute_observed": res["a_plans_committed"] >= 1,
            "b_execute_observed": res["b_plans_committed"] >= 1,
            "b_apps_choke_exercised": res["b_apps_choke_exercised_plans"] >= 1,
            "handoffs_ge_2_distinct_rounds": res["distinct_handoff_rounds"] >= 2,
            "controllable_handoff_rate_ge_80pct": rate_ge_80,
            "completed_plans_ge_2_distinct_rounds": res["distinct_completed_rounds"] >= 2,
            "zero_v3_hijack_and_residue": base_clean,
        }
    if stage_name == "Canary30":
        return {
            "coordinated_rounds_ge_5": res["plans_committed"] >= 5,
            "a_and_b_and_b_apps_observed": (res["a_plans_committed"] >= 1 and res["b_plans_committed"] >= 1 and res["b_apps_choke_exercised_plans"] >= 1),
            "controllable_handoff_rate_ge_80pct": rate_ge_80,
            "completed_plans_ge_2_distinct_rounds": res["distinct_completed_rounds"] >= 2,
            "zero_v3_hijack_and_residue": base_clean,
        }
    commits = [e for e in events_list if e.get("event_type") == "V4_PLAN_ATOMIC_COMMITTED"]
    w1 = sum(1 for e in commits if 1 <= e.get("round_id", 0) <= 20)
    w2 = sum(1 for e in commits if 21 <= e.get("round_id", 0) <= 40)
    w3 = sum(1 for e in commits if 41 <= e.get("round_id", 0) <= 60)
    windows_ge_3 = sum(1 for w in (w1, w2, w3) if w >= 3)
    res["validation60_windows_20"] = {"w1_1_20": w1, "w2_21_40": w2, "w3_41_60": w3, "windows_ge_3": windows_ge_3}
    return {
        "coordinated_rounds_ge_10": res["plans_committed"] >= 10,
        "a_and_b_and_b_apps_observed": (res["a_plans_committed"] >= 1 and res["b_plans_committed"] >= 1 and res["b_apps_choke_exercised_plans"] >= 1),
        "at_least_2_of_3_windows_ge_3": windows_ge_3 >= 2,
        "controllable_handoff_rate_ge_80pct": rate_ge_80,
        "completed_plans_ge_4_distinct_rounds": res["distinct_completed_rounds"] >= 4,
        "zero_v3_hijack_and_residue": base_clean,
    }


def run_stage(stage_name: str, target_rounds: int, max_wait_s: int, allow_diag20_early_stop: bool) -> dict[str, Any]:
    stage_dir = OUT_DIR / f"live_{stage_name.lower()}"
    stage_dir.mkdir(parents=True, exist_ok=True)
    if count_cs2() > 0:
        kill_cs2()

    ev_log = PLUGIN_LOGS / "positioning_v4_full_route_events.jsonl"
    sum_log = PLUGIN_LOGS / "positioning_v4_full_route_summary.json"
    trace_log = PLUGIN_LOGS / "positioning_v4_tick_trace.jsonl"
    cat_log = PLUGIN_LOGS / "canary_authority_ticks.jsonl"
    cat_start_offset = cat_log.stat().st_size if cat_log.exists() else 0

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
        str(CS2_EXE), "-dedicated", "-usercon", "-port", "27015",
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
                commits = [e for e in events if e.get("event_type") == "V4_PLAN_ATOMIC_COMMITTED"]
                handoffs = [e for e in events if e.get("event_type") == "V4_TO_V3_HANDOFF_APPROVED"]
                completed = [e for e in events if e.get("event_type") == "V4_PLAN_COMPLETED"]
                cancelled = [e for e in events if e.get("event_type") == "V4_PLAN_CANCELLED_UTILITY_RESTORED"]
                max_round = max((e.get("round_id", 0) for e in events), default=0)
                if max_round >= target_rounds and (time.time() - t0) > 60:
                    time.sleep(10.0)
                    break
                if allow_diag20_early_stop:
                    sites = {e.get("details", {}).get("bombsite", "") for e in commits}
                    b_choke = sum(1 for e in commits if e.get("details", {}).get("uses_b_apps_choke") is True)
                    h_rounds = {e.get("round_id", 0) for e in handoffs}
                    c_rounds = {e.get("round_id", 0) for e in completed}
                    ext_c = sum(1 for c in cancelled if _is_external(c.get("details", {}).get("reason", "")))
                    ctrl_opps = max(0, len(commits) - ext_c)
                    rate_ok = ctrl_opps >= 4 and (len(handoffs) / ctrl_opps) >= 0.80
                    if ("A" in sites and "B" in sites and b_choke >= 1 and len(h_rounds) >= 2 and len(c_rounds) >= 2 and len(commits) >= 8 and rate_ok):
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

    events_list, summary_data = [], {}
    trace_count = 0
    if ev_log.exists():
        dst_ev = stage_dir / "positioning_v4_full_route_events.jsonl"
        shutil.copy2(ev_log, dst_ev)
        events_list = [json.loads(l) for l in dst_ev.read_text(encoding="utf-8", errors="replace").splitlines() if l.strip()]
    if sum_log.exists():
        dst_sum = stage_dir / "positioning_v4_full_route_summary.json"
        shutil.copy2(sum_log, dst_sum)
        summary_data = json.loads(dst_sum.read_text(encoding="utf-8"))
    if trace_log.exists():
        dst_tr = stage_dir / "positioning_v4_tick_trace.jsonl"
        shutil.copy2(trace_log, dst_tr)
        trace_count = sum(1 for l in dst_tr.read_text(encoding="utf-8", errors="replace").splitlines() if l.strip())

    col_audit = audit_v3_collisions(cat_log, cat_start_offset, events_list)

    commits = [e for e in events_list if e.get("event_type") == "V4_PLAN_ATOMIC_COMMITTED"]
    handoffs = [e for e in events_list if e.get("event_type") == "V4_TO_V3_HANDOFF_APPROVED"]
    completed = [e for e in events_list if e.get("event_type") == "V4_PLAN_COMPLETED"]
    cancelled = [e for e in events_list if e.get("event_type") == "V4_PLAN_CANCELLED_UTILITY_RESTORED"]

    cancel_reasons: dict[str, int] = {}
    for c in cancelled:
        r = c.get("details", {}).get("reason", "UNKNOWN")
        cancel_reasons[r] = cancel_reasons.get(r, 0) + 1

    handoff_plan_ids = {e.get("details", {}).get("plan_id", "") for e in handoffs}
    external_cancels = sum(v for k, v in cancel_reasons.items() if _is_external(k))
    external_cancels_before_handoff = sum(
        1 for c in cancelled
        if _is_external(c.get("details", {}).get("reason", ""))
        and c.get("details", {}).get("plan_id", "") not in handoff_plan_ids
    )
    controllable_opps = max(len(handoffs), len(commits) - external_cancels_before_handoff)
    handoff_rate = round(len(handoffs) / controllable_opps, 4) if controllable_opps > 0 else None

    result: dict[str, Any] = {
        "schema_version": "2b12_r8_live_stage_report_v1",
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
        "a_plans_committed": sum(1 for e in commits if e.get("details", {}).get("bombsite") == "A"),
        "b_plans_committed": sum(1 for e in commits if e.get("details", {}).get("bombsite") == "B"),
        "b_apps_choke_exercised_plans": sum(1 for e in commits if e.get("details", {}).get("uses_b_apps_choke") is True),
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
        "active_leases_remaining": summary_data.get("active_leases_remaining", 0),
        "tick_trace_records": trace_count,
        "v3_collision_ticks_on_v4_slots": col_audit["v3_collision_ticks_on_v4_slots"],
        "hunt_state_ticks_on_v4_slots": col_audit["hunt_state_ticks_on_v4_slots"],
    }
    gates = evaluate_stage_gates(stage_name, result, events_list)
    result["gates"] = gates
    result["stage_verdict"] = "PASS" if all(gates.values()) else "FAIL"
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
        "stage_verdict": res["stage_verdict"],
        "elapsed_s": res["elapsed_s"],
        "early_stopped": res["early_stopped"],
        "cs2_after": res["cs2_after"],
        "plans_committed": res["plans_committed"],
        "a_plans": res["a_plans_committed"],
        "b_plans": res["b_plans_committed"],
        "b_choke": res["b_apps_choke_exercised_plans"],
        "handoffs_v4_to_v3": res["handoffs_v4_to_v3"],
        "distinct_handoff_rounds": res["distinct_handoff_rounds"],
        "plans_completed": res["plans_completed"],
        "distinct_completed_rounds": res["distinct_completed_rounds"],
        "controllable_opps": res["controllable_opportunities"],
        "controllable_handoff_rate": res["controllable_handoff_rate"],
        "cancel_reasons": res["cancel_reasons"],
        "v3_collision_ticks": res["v3_collision_ticks_on_v4_slots"],
        "hunt_state_ticks": res["hunt_state_ticks_on_v4_slots"],
        "suppressed_weapon_writes": res["suppressed_weapon_writes_count"],
        "knife_at_risk": res["knife_at_risk_violations"],
        "tick_trace_records": res["tick_trace_records"],
        "leases_remaining": res["active_leases_remaining"],
        "gates": res["gates"],
    }, indent=2))
    return 0 if res["stage_verdict"] == "PASS" else 1


if __name__ == "__main__":
    raise SystemExit(main())
