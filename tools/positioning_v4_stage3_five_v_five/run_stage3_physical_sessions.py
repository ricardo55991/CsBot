#!/usr/bin/env python3
"""
Stage 3 — Physical Sessions Runner (CS2 de_mirage):
  1) Session 1: TR_BASELINE_5V0 (5 TR bots simultaneous, 10 rounds: 5 Execute A + 5 Execute B) -> Macrofase B physical certification
  2) Session 2: FIVE_V_FIVE_30_ROUNDS (5 TR x 5 CT = 10 bots simultaneous, 30 consecutive rounds: 10 Exec A + 10 Exec B + 10 mixed)
- Before & after each session: verifies cs2=0, R8 baseline, copies candidate + temporary probe, restores R8 & removes temporary plugin in finally.
"""
from __future__ import annotations

import datetime as dt
import hashlib
import json
import os
import shutil
import subprocess
import time
from pathlib import Path
from typing import Any, Dict

REPO = Path(__file__).resolve().parents[2]
OUT_DIR = REPO / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/stage3_bot_only_5v5_v1"
PROBE_PROJ = REPO / "tools/positioning_v4_stage3_five_v_five/stage3_probe_plugin/Stage3FiveVFiveProbePlugin.csproj"
PROBE_DLL = REPO / "tools/positioning_v4_stage3_five_v_five/stage3_probe_plugin/bin/Release/net10.0/Stage3FiveVFiveProbePlugin.dll"
LOCAL_DLL = REPO / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
R8_BAK = REPO / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_navmesh_profile_1451_1449_gate4a_v1/backups/CsBotManager.dll.r8.pre_gate4a.bak"

SERVER_ROOT = Path(r"H:\CS2_AI_Server\game")
CS2_EXE = SERVER_ROOT / "bin/win64/cs2.exe"
PLUGINS_ROOT = SERVER_ROOT / "csgo/addons/counterstrikesharp/plugins"
SERVER_DLL = PLUGINS_ROOT / "CsBotManager/CsBotManager.dll"
PROBE_DEPLOY_DIR = PLUGINS_ROOT / "Stage3FiveVFiveProbePlugin"
R8_EXPECTED = "1bb4645085ce2f350e3b20214bbf442d6114e83133f6d313f9ab7e71f2b86626"


def sha256(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for b in iter(lambda: f.read(1 << 20), b""):
            h.update(b)
    return h.hexdigest()


def count_cs2() -> int:
    r = subprocess.run(["powershell", "-NoProfile", "-Command", "(Get-Process cs2 -ErrorAction SilentlyContinue | Measure-Object).Count"], capture_output=True, text=True, check=False)
    return int(r.stdout.strip() or "0")


def kill_cs2() -> None:
    subprocess.run(["powershell", "-NoProfile", "-Command", "Get-Process cs2 -ErrorAction SilentlyContinue | Stop-Process -Force"], capture_output=True, text=True, check=False)
    time.sleep(2.0)


def run_one_session(mode: str, session_id: str, timeout_s: int, cand_sha: str) -> Dict[str, Any]:
    if count_cs2() > 0:
        kill_cs2()
    assert sha256(SERVER_DLL) == R8_EXPECTED, f"Server DLL not R8 before {mode}"

    flag_file = OUT_DIR / f"{mode.lower()}_done.flag"
    jsonl_file = OUT_DIR / ("tr_baseline_5v0_rounds.jsonl" if mode == "TR_BASELINE_5V0" else "five_v_five_30_rounds.jsonl")
    events_file = OUT_DIR / f"{mode.lower()}_events.jsonl"
    for f in (flag_file, jsonl_file, events_file):
        if f.exists():
            f.unlink()

    shutil.copy2(LOCAL_DLL, SERVER_DLL)
    assert sha256(SERVER_DLL) == cand_sha, "Deployed candidate hash mismatch"

    if PROBE_DEPLOY_DIR.exists():
        shutil.rmtree(PROBE_DEPLOY_DIR)
    PROBE_DEPLOY_DIR.mkdir(parents=True, exist_ok=True)
    shutil.copy2(PROBE_DLL, PROBE_DEPLOY_DIR / "Stage3FiveVFiveProbePlugin.dll")
    shutil.copy2(LOCAL_DLL, PROBE_DEPLOY_DIR / "CsBotManager.dll")
    (PROBE_DEPLOY_DIR / "MapProfiles").mkdir(exist_ok=True)
    shutil.copy2(PLUGINS_ROOT / "CsBotManager/MapProfiles/de_mirage_nav_graph.json", PROBE_DEPLOY_DIR / "MapProfiles/de_mirage_nav_graph.json")

    env = os.environ.copy()
    env["CSBOT_STAGE3_PROBE_ACTIVE"] = "true"
    env["CSBOT_STAGE3_KILL_SWITCH"] = "false"
    env["CSBOT_STAGE3_MODE"] = mode
    env["CSBOT_STAGE3_SESSION_ID"] = session_id
    env["CSBOT_STAGE3_BUILD_SHA"] = cand_sha
    env["CSBOT_STAGE3_OUTDIR"] = str(OUT_DIR)
    env["CSBOT_POSITIONING_V4_CT_FULL_TEAM_ENABLED"] = "false"
    env["CSBOT_POSITIONING_V4_CT_FIVE_BOT_ENABLED"] = "false"

    quota = "5" if mode == "TR_BASELINE_5V0" else "10"
    join_team = "t" if mode == "TR_BASELINE_5V0" else "any"
    args = [
        str(CS2_EXE), "-dedicated", "-usercon", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", quota, "+bot_quota_mode", "normal", "+bot_join_team", join_team,
        "+bot_stop", "1", "+bot_dont_shoot", "1",
        "+mp_ignore_round_win_conditions", "1",
        "+mp_freezetime", "0", "+mp_roundtime", "60", "+mp_warmuptime", "600",
    ]

    t0 = time.time()
    try:
        proc = subprocess.Popen(args, cwd=str(SERVER_ROOT / "bin/win64"), env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        while time.time() - t0 < timeout_s:
            time.sleep(2.0)
            if flag_file.exists():
                time.sleep(2.0)
                break
            if proc.poll() is not None:
                break
    finally:
        kill_cs2()
        if PROBE_DEPLOY_DIR.exists():
            shutil.rmtree(PROBE_DEPLOY_DIR, ignore_errors=True)
        shutil.copy2(R8_BAK, SERVER_DLL)

    elapsed = round(time.time() - t0, 2)
    srv_after = sha256(SERVER_DLL)
    cs2_after = count_cs2()
    probe_removed = not PROBE_DEPLOY_DIR.exists()
    r8_restored = (srv_after == R8_EXPECTED and cs2_after == 0 and probe_removed)

    rows = [json.loads(x) for x in jsonl_file.read_text(encoding="utf-8").splitlines() if x.strip()] if jsonl_file.exists() else []
    passed = sum(1 for r in rows if r.get("classification") == "SUCCESS")
    return {
        "mode": mode,
        "session_id": session_id,
        "build_sha256": cand_sha,
        "rounds_total": len(rows),
        "rounds_passed": passed,
        "elapsed_s": elapsed,
        "r8_restored": r8_restored,
        "server_sha_after": srv_after,
        "cs2_after": cs2_after,
        "probe_removed": probe_removed,
        "done_flag": flag_file.read_text(encoding="utf-8").strip() if flag_file.exists() else "TIMEOUT",
    }


def main() -> int:
    import sys
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    cand_sha = sha256(LOCAL_DLL)

    b = subprocess.run(["dotnet", "build", str(PROBE_PROJ), "-c", "Release", "--nologo", "-v", "minimal"], capture_output=True, text=True, check=False)
    if b.returncode != 0:
        print(b.stdout, b.stderr)
        return 1

    which = sys.argv[1] if len(sys.argv) > 1 else "ALL"
    summary: Dict[str, Any] = {"candidate_sha256": cand_sha, "generated_at_utc": dt.datetime.now(dt.timezone.utc).isoformat()}

    if which in ("ALL", "TR"):
        summary["tr_baseline_5v0"] = run_one_session("TR_BASELINE_5V0", "s3_tr5_r1", 220, cand_sha)
    if which in ("ALL", "5V5"):
        summary["five_v_five_30_rounds"] = run_one_session("FIVE_V_FIVE_30_ROUNDS", "s3_5v5_r1", 520, cand_sha)

    (OUT_DIR / "stage3_physical_sessions_summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(summary))

    ok = True
    if "tr_baseline_5v0" in summary:
        tr = summary["tr_baseline_5v0"]
        ok = ok and tr["rounds_passed"] == 10 and tr["rounds_total"] == 10 and tr["r8_restored"]
    if "five_v_five_30_rounds" in summary:
        f5 = summary["five_v_five_30_rounds"]
        ok = ok and f5["rounds_passed"] == 30 and f5["rounds_total"] == 30 and f5["r8_restored"]
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
