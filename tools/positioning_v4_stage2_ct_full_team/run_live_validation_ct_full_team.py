#!/usr/bin/env python3
"""
Validação Live Progressiva do Stage 2 — Positioning V4 CT Full-Team Five-Bot Architecture.
Estágios: Shadow5 -> Smoke5 -> Diagnostic20 -> Canary30 -> Validation60.
Flags CT habilitadas exclusivamente no processo filho cs2.exe; cs2.exe = 0 ao final de cada estágio.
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
from typing import Any, Dict, List

REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_five_bot_stage2_v1"
SERVER_ROOT = pathlib.Path(r"H:\CS2_AI_Server\game")
CS2_EXE = SERVER_ROOT / "bin/win64/cs2.exe"
PLUGIN_DIR = SERVER_ROOT / "csgo/addons/counterstrikesharp/plugins/CsBotManager"
PLUGIN_LOGS = PLUGIN_DIR / "logs"
MATCH_FLAG = pathlib.Path(r"H:\CS2_AI_Server\debug_logs\match_completed.flag")
REPO_DLL = REPO_ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
SERVER_DLL = PLUGIN_DIR / "CsBotManager.dll"

EXTERNAL_MARKERS = ("ENEMY_VISIBLE", "DAMAGE", "ROUND_END", "DEATH", "INVALID", "PLUGIN_UNLOAD")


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
    return any(m in reason.upper() for m in EXTERNAL_MARKERS)


def evaluate_gates(stage: str, res: Dict[str, Any]) -> Dict[str, bool]:
    if stage == "Shadow5":
        return {
            "ge_5_ct_5v_plans": res["shadow_plans_logged"] >= 5,
            "zero_physical_commands": res["plans_committed"] == 0,
            "a_mid_b_present": res["a_mid_b_observed"],
            "rotation_shadow_logged": res["rotation_shadow_events"] >= 5,
            "retake_defuse_shadow_logged": res["retake_defuse_shadow_events"] >= 5,
            "zero_duplicate_destination": res["duplicate_destination_violations"] == 0,
            "cs2_zero": res["cs2_after"] == 0,
        }
    if stage == "Smoke5":
        return {
            "ge_3_five_ct_commits": res["plans_committed"] >= 3,
            "zero_partial_commit": res["partial_commit_violations"] == 0,
            "zero_duplicate_destination": res["duplicate_destination_violations"] == 0,
            "cleanup_zero_residue": res["active_leases_remaining"] == 0 and res["active_reservations_remaining"] == 0,
            "cs2_zero": res["cs2_after"] == 0,
        }
    if stage == "Diagnostic20":
        return {
            "a_mid_b_present": res["a_mid_b_observed"],
            "ge_8_five_ct_commits": res["plans_committed"] >= 8,
            "handoff_ge_80pct": res["controllable_handoff_rate"] >= 0.80,
            "ge_2_completed_rounds": res["distinct_completed_rounds"] >= 2,
            "zero_partial_commit": res["partial_commit_violations"] == 0,
            "zero_duplicate_destination": res["duplicate_destination_violations"] == 0,
            "zero_knife_at_risk": res["knife_at_risk_violations"] == 0,
            "zero_residue": res["active_leases_remaining"] == 0 and res["active_reservations_remaining"] == 0,
        }
    if stage == "Canary30":
        return {
            "ge_12_five_ct_commits": res["plans_committed"] >= 12,
            "a_mid_b_present": res["a_mid_b_observed"],
            "handoff_ge_80pct": res["controllable_handoff_rate"] >= 0.80,
            "ge_4_completed_rounds": res["distinct_completed_rounds"] >= 4,
            "zero_hard_block_violations": res["simultaneous_five_ct_rotations"] == 0 and res["simultaneous_site_abandonments"] == 0,
            "zero_residue": res["active_leases_remaining"] == 0 and res["active_reservations_remaining"] == 0,
        }
    # Validation60
    return {
        "ge_25_five_ct_commits": res["plans_committed"] >= 25,
        "ge_2_of_3_windows_ge_5": res["validation60_windows_20"]["windows_ge_5"] >= 2,
        "handoff_ge_80pct": res["controllable_handoff_rate"] >= 0.80,
        "ge_8_completed_rounds": res["distinct_completed_rounds"] >= 8,
        "zero_partial_commit": res["partial_commit_violations"] == 0,
        "zero_duplicate_destination": res["duplicate_destination_violations"] == 0,
        "zero_knife_at_risk": res["knife_at_risk_violations"] == 0,
        "zero_gap_and_dual_owner": res["ownership_gap_ticks_total"] == 0 and res["dual_owner_ticks_total"] == 0,
        "zero_site_abandonment": res["simultaneous_site_abandonments"] == 0,
        "zero_residue": res["active_leases_remaining"] == 0 and res["active_reservations_remaining"] == 0,
        "cs2_zero": res["cs2_after"] == 0,
    }


def run_stage(stage: str, target_rounds: int, max_wait_s: int, shadow_only: bool) -> Dict[str, Any]:
    stage_dir = OUT_DIR / f"live_{stage.lower()}"
    stage_dir.mkdir(parents=True, exist_ok=True)
    if count_cs2() > 0:
        kill_cs2()

    ev_log = PLUGIN_LOGS / "positioning_v4_ct_full_team_events.jsonl"
    sum_log = PLUGIN_LOGS / "positioning_v4_ct_full_team_summary.json"
    for p in (ev_log, sum_log, MATCH_FLAG):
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
                        time.sleep(8.0)
                        break
                    if stage == "Diagnostic20":
                        handoffs = [e for e in events if e.get("event_type") == "V4_CT_TO_V3_HANDOFF_APPROVED"]
                        completed = [e for e in events if e.get("event_type") == "V4_CT_PLAN_COMPLETED"]
                        if len(commits) >= 10 and len(handoffs) >= 5 and len({e.get("round_id", 0) for e in completed}) >= 2:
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

    events_list: List[Dict[str, Any]] = []
    summary_data: Dict[str, Any] = {}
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

    commits = [e for e in events_list if e.get("event_type") == "V4_CT_PLAN_ATOMIC_COMMITTED"]
    shadows = [e for e in events_list if e.get("event_type") == "V4_CT_SHADOW_PLAN_LOGGED"]
    handoffs = [e for e in events_list if e.get("event_type") == "V4_CT_TO_V3_HANDOFF_APPROVED"]
    completed = [e for e in events_list if e.get("event_type") == "V4_CT_PLAN_COMPLETED"]
    cancelled = [e for e in events_list if e.get("event_type") == "V4_CT_PLAN_CANCELLED_UTILITY_RESTORED"]
    rot_ev = [e for e in events_list if e.get("event_type") == "V4_CT_ROTATION_SHADOW_EVALUATED"]
    ret_ev = [e for e in events_list if e.get("event_type") == "V4_CT_RETAKE_DEFUSE_SHADOW_LOGGED"]

    plan_events = shadows if shadow_only else commits
    a_mid_b = all(
        any(e.get("details", {}).get(k, 0) > 0 for e in plan_events)
        for k in ("count_a", "count_mid", "count_b")
    )
    ext_c = sum(1 for c in cancelled if _is_external(str(c.get("details", {}).get("reason", ""))))
    ctrl_opps = max(len(handoffs), len(commits) - ext_c)
    rate = round(len(handoffs) / ctrl_opps, 4) if ctrl_opps > 0 else 0.0

    w1 = sum(1 for e in commits if 1 <= e.get("round_id", 0) <= 20)
    w2 = sum(1 for e in commits if 21 <= e.get("round_id", 0) <= 40)
    w3 = sum(1 for e in commits if 41 <= e.get("round_id", 0) <= 60)

    res: Dict[str, Any] = {
        "schema_version": "stage2_ct_live_stage_report_v1",
        "generated_at_utc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
        "data_nature": "REAL",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "stage": stage,
        "target_rounds": target_rounds,
        "elapsed_s": elapsed_s,
        "cs2_after": cs2_after,
        "repo_dll_sha256": sha256_file(REPO_DLL),
        "server_dll_sha256": sha256_file(SERVER_DLL),
        "plans_committed": len(commits),
        "shadow_plans_logged": len(shadows),
        "a_mid_b_observed": a_mid_b,
        "handoffs_v4_to_v3": len(handoffs),
        "distinct_handoff_rounds": len({e.get("round_id", 0) for e in handoffs}),
        "plans_completed": len(completed),
        "distinct_completed_rounds": len({e.get("round_id", 0) for e in completed}),
        "plans_cancelled": len(cancelled),
        "external_cancellations": ext_c,
        "controllable_opportunities": ctrl_opps,
        "controllable_handoff_rate": rate,
        "rotation_shadow_events": len(rot_ev),
        "retake_defuse_shadow_events": len(ret_ev),
        "knife_at_risk_violations": summary_data.get("knife_at_risk_violations", 0),
        "duplicate_destination_violations": summary_data.get("duplicate_destination_violations", 0),
        "partial_commit_violations": summary_data.get("partial_commit_violations", 0),
        "simultaneous_five_ct_rotations": summary_data.get("simultaneous_five_ct_rotations", 0),
        "simultaneous_site_abandonments": summary_data.get("simultaneous_site_abandonments", 0),
        "ownership_gap_ticks_total": summary_data.get("ownership_gap_ticks_total", 0),
        "dual_owner_ticks_total": summary_data.get("dual_owner_ticks_total", 0),
        "active_leases_remaining": summary_data.get("active_leases_remaining", 0),
        "active_reservations_remaining": summary_data.get("active_reservations_remaining", 0),
        "validation60_windows_20": {"w1": w1, "w2": w2, "w3": w3, "windows_ge_5": sum(1 for w in (w1, w2, w3) if w >= 5)},
    }
    gates = evaluate_gates(stage, res)
    res["gates"] = gates
    res["stage_verdict"] = "PASS" if all(gates.values()) else "FAIL"

    report_p = stage_dir / f"{stage.lower()}_report.json"
    report_p.write_text(json.dumps(res, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(json.dumps({"stage": stage, "verdict": res["stage_verdict"], "commits": res["plans_committed"], "shadows": res["shadow_plans_logged"], "handoffs": res["handoffs_v4_to_v3"], "completed": res["plans_completed"], "cs2": cs2_after}))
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
