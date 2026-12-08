#!/usr/bin/env python3
"""
Stage 4 — Physical Sessions Runner (CS2 de_mirage):
  1) UTIL: Macrofase L — 12 real physical utility projectile throws on CS2 Source 2 physics
  2) MR60: Macrofase M — 60 consecutive valid bot-only 5v5 rounds (6 blocks x 10 rounds)
Restores R8 and removes temporary plugin in finally after each session.
"""
from __future__ import annotations

import datetime as dt
import hashlib
import json
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path
from typing import Any, Dict

REPO = Path(__file__).resolve().parents[2]
OUT_DIR = REPO / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/stage4_global_coordination_v1"
PROBE_PROJ = REPO / "tools/positioning_v4_stage4_global/stage4_probe_plugin/Stage4GlobalProbePlugin.csproj"
PROBE_DLL = REPO / "tools/positioning_v4_stage4_global/stage4_probe_plugin/bin/Release/net10.0/Stage4GlobalProbePlugin.dll"
LOCAL_DLL = REPO / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
R8_BAK = REPO / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_navmesh_profile_1451_1449_gate4a_v1/backups/CsBotManager.dll.r8.pre_gate4a.bak"

SERVER_ROOT = Path(r"H:\CS2_AI_Server\game")
CS2_EXE = SERVER_ROOT / "bin/win64/cs2.exe"
PLUGINS_ROOT = SERVER_ROOT / "csgo/addons/counterstrikesharp/plugins"
SERVER_DLL = PLUGINS_ROOT / "CsBotManager/CsBotManager.dll"
PROBE_DEPLOY_DIR = PLUGINS_ROOT / "Stage4GlobalProbePlugin"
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
    jsonl_file = OUT_DIR / ("utility_physical_12.jsonl" if mode == "UTILITY_PHYSICAL_12" else "multi_round_60.jsonl")
    for f in (flag_file, jsonl_file):
        if f.exists():
            f.unlink()

    shutil.copy2(LOCAL_DLL, SERVER_DLL)
    assert sha256(SERVER_DLL) == cand_sha, "Deployed candidate hash mismatch"

    if PROBE_DEPLOY_DIR.exists():
        shutil.rmtree(PROBE_DEPLOY_DIR)
    PROBE_DEPLOY_DIR.mkdir(parents=True, exist_ok=True)
    shutil.copy2(PROBE_DLL, PROBE_DEPLOY_DIR / "Stage4GlobalProbePlugin.dll")
    shutil.copy2(LOCAL_DLL, PROBE_DEPLOY_DIR / "CsBotManager.dll")
    (PROBE_DEPLOY_DIR / "MapProfiles").mkdir(exist_ok=True)
    shutil.copy2(PLUGINS_ROOT / "CsBotManager/MapProfiles/de_mirage_nav_graph.json", PROBE_DEPLOY_DIR / "MapProfiles/de_mirage_nav_graph.json")

    env = os.environ.copy()
    env["CSBOT_STAGE4_PROBE_ACTIVE"] = "true"
    env["CSBOT_STAGE4_KILL_SWITCH"] = "false"
    env["CSBOT_STAGE4_MODE"] = mode
    env["CSBOT_STAGE4_SESSION_ID"] = session_id
    env["CSBOT_STAGE4_BUILD_SHA"] = cand_sha
    env["CSBOT_STAGE4_OUTDIR"] = str(OUT_DIR)
    env["CSBOT_POSITIONING_V4_CT_FULL_TEAM_ENABLED"] = "false"
    env["CSBOT_POSITIONING_V4_CT_FIVE_BOT_ENABLED"] = "false"

    quota = "2" if mode == "UTILITY_PHYSICAL_12" else "10"
    args = [
        str(CS2_EXE), "-dedicated", "-usercon", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", quota, "+bot_quota_mode", "normal", "+bot_join_team", "any",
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
        "total": len(rows),
        "passed": passed,
        "elapsed_s": elapsed,
        "r8_restored": r8_restored,
        "server_sha_after": srv_after,
        "cs2_after": cs2_after,
        "probe_removed": probe_removed,
        "done_flag": flag_file.read_text(encoding="utf-8").strip() if flag_file.exists() else "TIMEOUT",
    }


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    cand_sha = sha256(LOCAL_DLL)

    b = subprocess.run(["dotnet", "build", str(PROBE_PROJ), "-c", "Release", "--nologo", "-v", "minimal"], capture_output=True, text=True, check=False)
    if b.returncode != 0:
        print(b.stdout, b.stderr)
        return 1

    which = sys.argv[1] if len(sys.argv) > 1 else "UTIL"
    if which == "UTIL":
        res = run_one_session("UTILITY_PHYSICAL_12", "s4_util_r2", 180, cand_sha)
        (OUT_DIR / "stage4_util_session_summary.json").write_text(json.dumps(res, indent=2) + "\n", encoding="utf-8")
        print(json.dumps(res))
        return 0 if (res["passed"] == 12 and res["total"] == 12 and res["r8_restored"]) else 1

    res = run_one_session("MULTI_ROUND_60", "s4_mr60_r2", 900, cand_sha)
    (OUT_DIR / "stage4_mr60_session_summary.json").write_text(json.dumps(res, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(res))
    return 0 if (res["passed"] == 60 and res["total"] == 60 and res["r8_restored"]) else 1


if __name__ == "__main__":
    raise SystemExit(main())
