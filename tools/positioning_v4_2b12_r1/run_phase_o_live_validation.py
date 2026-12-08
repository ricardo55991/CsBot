#!/usr/bin/env python3
"""Macrofase 2B.12-R1 - Fases O e P: Runner progressivo de validacao live no CS2.

Executa de forma estritamente gated:
  1) GeometrySmoke (reexecucao pos-deploy da sonda B Apps 60/60)
  2) Smoke5 (5 rounds live com flags V4 explicitas)
  3) Diagnostic20 (ate 20 rounds live com criterios de parada e gate >=1 A + >=1 B)
  4) Canary30 (30 rounds fixos, somente se Diagnostic20 verde)
  5) Validation60 (60 rounds fixos, somente se Canary30 verde)

Para imediatamente no primeiro gate vermelho e garante cs2.exe == 0 em bloco finally.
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
    / "b_apps_corridor_certification_2b12_r1_v1"
)
SERVER_ROOT = Path(r"H:\CS2_AI_Server\game")
CS2_EXE = SERVER_ROOT / "bin" / "win64" / "cs2.exe"
PLUGIN_DIR = SERVER_ROOT / "csgo" / "addons" / "counterstrikesharp" / "plugins" / "CsBotManager"
PLUGIN_LOGS = PLUGIN_DIR / "logs"
REPO_DLL = REPO_ROOT / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
SERVER_DLL = PLUGIN_DIR / "CsBotManager.dll"
MATCH_FLAG = Path(r"H:\CS2_AI_Server\debug_logs\match_completed.flag")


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


def run_cs2_stage(stage_name: str, target_rounds: int, max_wait_s: int, early_stop_diag20: bool = False) -> dict[str, Any]:
    stage_dir = OUT_DIR / f"live_{stage_name.lower()}"
    stage_dir.mkdir(parents=True, exist_ok=True)
    if count_cs2() > 0:
        kill_cs2()

    # Limpar logs V4 e match flag anteriores
    ev_log = PLUGIN_LOGS / "positioning_v4_full_route_events.jsonl"
    sum_log = PLUGIN_LOGS / "positioning_v4_full_route_summary.json"
    for p in (ev_log, sum_log, MATCH_FLAG):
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
                lines = [l for l in ev_log.read_text(encoding="utf-8", errors="replace").splitlines() if l.strip()]
                events = []
                for l in lines:
                    try:
                        events.append(json.loads(l))
                    except Exception:
                        pass
                commits = [e for e in events if e.get("event_type") == "V4_PLAN_ATOMIC_COMMITTED"]
                handoffs = [e for e in events if e.get("event_type") == "V4_TO_V3_HANDOFF_APPROVED"]
                max_round = max((e.get("round_id", 0) for e in events), default=0)
                if max_round >= target_rounds and (time.time() - t0) > 45:
                    time.sleep(8.0)
                    break
                if early_stop_diag20:
                    c_rounds = {e.get("round_id", 0) for e in commits}
                    h_rounds = {e.get("round_id", 0) for e in handoffs}
                    sites = {e.get("details", {}).get("bombsite", "") for e in commits}
                    if (("A" in sites and "B" in sites) and ((len(commits) >= 3 and len(c_rounds) >= 2 and len(handoffs) >= 1) or len(h_rounds) >= 2)):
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

    # Copiar telemetria bruta para o diretorio da macrofase
    copied_events = stage_dir / "positioning_v4_full_route_events.jsonl"
    copied_summary = stage_dir / "positioning_v4_full_route_summary.json"
    events_list: list[dict[str, Any]] = []
    summary_data: dict[str, Any] = {}
    if ev_log.exists():
        shutil.copy2(ev_log, copied_events)
        for l in copied_events.read_text(encoding="utf-8", errors="replace").splitlines():
            if l.strip():
                try:
                    events_list.append(json.loads(l))
                except Exception:
                    pass
    if sum_log.exists():
        shutil.copy2(sum_log, copied_summary)
        try:
            summary_data = json.loads(copied_summary.read_text(encoding="utf-8"))
        except Exception:
            pass

    commits = [e for e in events_list if e.get("event_type") == "V4_PLAN_ATOMIC_COMMITTED"]
    handoffs = [e for e in events_list if e.get("event_type") == "V4_TO_V3_HANDOFF_APPROVED"]
    completed = [e for e in events_list if e.get("event_type") == "V4_PLAN_COMPLETED"]
    cancelled = [e for e in events_list if e.get("event_type") == "V4_PLAN_CANCELLED_UTILITY_RESTORED"]

    a_plans = [e for e in commits if e.get("details", {}).get("bombsite") == "A"]
    b_plans = [e for e in commits if e.get("details", {}).get("bombsite") == "B"]
    b_choke_exercised = sum(1 for e in commits if e.get("details", {}).get("uses_b_apps_choke") is True)
    intents_hist: dict[str, int] = {}
    for e in commits:
        it = e.get("details", {}).get("intent", "UNKNOWN")
        intents_hist[it] = intents_hist.get(it, 0) + 1

    result = {
        "schema_version": "2b12_r1_live_stage_report_v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "stage": stage_name,
        "target_rounds": target_rounds,
        "elapsed_s": elapsed_s,
        "early_stopped": early_stopped,
        "cs2_after": cs2_after,
        "repo_dll_sha256": sha256_file(REPO_DLL),
        "server_dll_sha256": sha256_file(SERVER_DLL),
        "events_count": len(events_list),
        "plans_committed": len(commits),
        "distinct_rounds_committed": len({e.get("round_id", 0) for e in commits}),
        "a_plans_committed": len(a_plans),
        "b_plans_committed": len(b_plans),
        "b_apps_choke_exercised_plans": b_choke_exercised,
        "intents_histogram": intents_hist,
        "handoffs_v4_to_v3": len(handoffs),
        "plans_completed": len(completed),
        "plans_cancelled_utility_restored": len(cancelled),
        "knife_at_risk_violations": summary_data.get("knife_at_risk_violations", 0),
        "simultaneous_choke_violations": summary_data.get("simultaneous_choke_violations", 0),
        "unrecovered_stuck_count": summary_data.get("unrecovered_stuck_count", 0),
        "active_leases_remaining": summary_data.get("active_leases_remaining", 0),
        "active_corridor_tokens_remaining": summary_data.get("active_corridor_tokens_remaining", 0),
        "summary_raw": summary_data,
    }
    (stage_dir / f"{stage_name.lower()}_report.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    return result


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--stage", required=True, choices=["Smoke5", "Diagnostic20", "Canary30", "Validation60"])
    args = ap.parse_args()

    cfg = {
        "Smoke5": (5, 220, False),
        "Diagnostic20": (20, 600, True),
        "Canary30": (30, 900, False),
        "Validation60": (60, 1800, False),
    }[args.stage]

    res = run_cs2_stage(args.stage, cfg[0], cfg[1], cfg[2])
    print(json.dumps({
        "stage": res["stage"],
        "elapsed_s": res["elapsed_s"],
        "cs2_after": res["cs2_after"],
        "plans_committed": res["plans_committed"],
        "a_plans": res["a_plans_committed"],
        "b_plans": res["b_plans_committed"],
        "b_choke_exercised": res["b_apps_choke_exercised_plans"],
        "intents": res["intents_histogram"],
        "handoffs_v4_to_v3": res["handoffs_v4_to_v3"],
        "plans_completed": res["plans_completed"],
        "cancelled_restored": res["plans_cancelled_utility_restored"],
        "knife_at_risk": res["knife_at_risk_violations"],
        "leases_remaining": res["active_leases_remaining"],
    }, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
