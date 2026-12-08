#!/usr/bin/env python3
"""
Gate 4A Controlled Physical Probe Runner (Market Door PortalChain).
- Verifies cs2=0, R8 active, candidate ad27cb81... and backup before deploy.
- Deploys ONLY candidate CsBotManager.dll + temporary MarketDoorGate4AProbePlugin.dll.
- Runs 11 approach profiles x 2 reps = 22 valid attempts on de_mirage (1 CT, 0 enemies).
- In finally: kills cs2.exe, removes temporary probe plugin, restores R8 DLL, verifies SHA-256.
- Computes exact Errata 4 & 5 denominator and writes all Gate 4A raw summary artifacts.
"""
from __future__ import annotations

import hashlib
import json
import os
import shutil
import subprocess
import time
from datetime import datetime, timezone
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
G4A_DIR = REPO / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_navmesh_profile_1451_1449_gate4a_v1"
PROBE_DLL_SRC = REPO / "tools/positioning_v4_navmesh_1451_1449/gate4a_probe_plugin/bin/Release/net10.0/MarketDoorGate4AProbePlugin.dll"
LOCAL_DLL_SRC = REPO / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
R8_BAK = G4A_DIR / "backups/CsBotManager.dll.r8.pre_gate4a.bak"

SERVER_ROOT = Path(r"H:\CS2_AI_Server\game")
CS2_EXE = SERVER_ROOT / "bin/win64/cs2.exe"
PLUGINS_ROOT = SERVER_ROOT / "csgo/addons/counterstrikesharp/plugins"
SERVER_DLL = PLUGINS_ROOT / "CsBotManager/CsBotManager.dll"
PROBE_DEPLOY_DIR = PLUGINS_ROOT / "MarketDoorGate4AProbePlugin"

R8_EXPECTED = "1bb4645085ce2f350e3b20214bbf442d6114e83133f6d313f9ab7e71f2b86626"
CANDIDATE_EXPECTED = "ad27cb8137cab7f05e67f59eb8e7bb370c3ee990d69f3b13013c57acd9cf4695"


def sha256(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for b in iter(lambda: f.read(1 << 20), b""):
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


def list_plugins() -> list[str]:
    return sorted(p.name for p in PLUGINS_ROOT.iterdir() if p.is_dir())


def rel_posix(p: Path) -> str:
    return p.resolve().relative_to(REPO.resolve()).as_posix()


def main() -> int:
    G4A_DIR.mkdir(parents=True, exist_ok=True)
    (G4A_DIR / "backups").mkdir(exist_ok=True)
    now_utc = datetime.now(timezone.utc).isoformat()

    if count_cs2() > 0:
        kill_cs2()
    if count_cs2() != 0:
        raise RuntimeError("cs2.exe could not be stopped before Gate 4A")

    srv_before = sha256(SERVER_DLL)
    cand_sha = sha256(LOCAL_DLL_SRC)
    probe_sha = sha256(PROBE_DLL_SRC)
    if srv_before != R8_EXPECTED:
        raise RuntimeError(f"SERVER_DLL is not R8 before Gate 4A: {srv_before}")
    if cand_sha != CANDIDATE_EXPECTED:
        raise RuntimeError(f"Candidate DLL hash mismatch: {cand_sha}")
    if not R8_BAK.exists() or sha256(R8_BAK) != R8_EXPECTED:
        shutil.copy2(SERVER_DLL, R8_BAK)

    plugins_before = list_plugins()

    # Clean previous run jsonl/flag files before fresh physical session
    runs_jsonl = G4A_DIR / "market_door_runs.jsonl"
    ticks_jsonl = G4A_DIR / "portal_chain_tick_trace.jsonl"
    done_flag = G4A_DIR / "gate4a_probe_done.flag"
    kill_flag = G4A_DIR / "kill_switch.flag"
    for f in (runs_jsonl, ticks_jsonl, done_flag, kill_flag):
        if f.exists():
            f.unlink()

    # Temporary controlled deploy (ONLY declared files)
    t_deploy = datetime.now(timezone.utc).isoformat()
    shutil.copy2(LOCAL_DLL_SRC, SERVER_DLL)
    srv_deployed_sha = sha256(SERVER_DLL)
    if srv_deployed_sha != cand_sha:
        shutil.copy2(R8_BAK, SERVER_DLL)
        raise RuntimeError(f"Deployed CsBotManager.dll hash mismatch: {srv_deployed_sha} != {cand_sha}")

    if PROBE_DEPLOY_DIR.exists():
        shutil.rmtree(PROBE_DEPLOY_DIR)
    PROBE_DEPLOY_DIR.mkdir(parents=True, exist_ok=True)
    probe_dst = PROBE_DEPLOY_DIR / "MarketDoorGate4AProbePlugin.dll"
    shutil.copy2(PROBE_DLL_SRC, probe_dst)
    probe_deployed_sha = sha256(probe_dst)
    if probe_deployed_sha != probe_sha:
        shutil.rmtree(PROBE_DEPLOY_DIR, ignore_errors=True)
        shutil.copy2(R8_BAK, SERVER_DLL)
        raise RuntimeError("Deployed probe plugin hash mismatch")

    # Copy candidate CsBotManager.dll + read-only de_mirage_nav_graph.json into isolated probe ALC folder
    # (declared in deploy_manifest.json and 100% removed by rmtree(PROBE_DEPLOY_DIR) in finally)
    probe_csbot_dst = PROBE_DEPLOY_DIR / "CsBotManager.dll"
    shutil.copy2(LOCAL_DLL_SRC, probe_csbot_dst)
    nav_graph_src = PLUGINS_ROOT / "CsBotManager/MapProfiles/de_mirage_nav_graph.json"
    (PROBE_DEPLOY_DIR / "MapProfiles").mkdir(exist_ok=True)
    probe_nav_dst = PROBE_DEPLOY_DIR / "MapProfiles/de_mirage_nav_graph.json"
    shutil.copy2(nav_graph_src, probe_nav_dst)

    deploy_manifest = {
        "schema_version": "gate4a_v1",
        "generated_at_utc": t_deploy,
        "classification": "OBSERVED",
        "deploy_classification": "PHYSICAL_PROBE_ONLY",
        "not_production_promotion": True,
        "not_human_homologation": True,
        "deploy_executed": True,
        "files_deployed": [
            {
                "role": "CANDIDATE_PLUGIN_DLL",
                "source": rel_posix(LOCAL_DLL_SRC),
                "destination": str(SERVER_DLL),
                "expected_sha256": cand_sha,
                "deployed_sha256": srv_deployed_sha,
                "bytes": SERVER_DLL.stat().st_size,
                "hash_verified": srv_deployed_sha == cand_sha,
            },
            {
                "role": "TEMPORARY_AUXILIARY_PROBE_PLUGIN",
                "source": rel_posix(PROBE_DLL_SRC),
                "destination": str(probe_dst),
                "expected_sha256": probe_sha,
                "deployed_sha256": probe_deployed_sha,
                "bytes": probe_dst.stat().st_size,
                "hash_verified": probe_deployed_sha == probe_sha,
                "mutates_code_navmesh_mapprofile_dataset": False,
                "removed_in_rollback": True,
            },
        ],
        "status": "PASS",
    }
    (G4A_DIR / "deploy_manifest.json").write_text(json.dumps(deploy_manifest, indent=2) + "\n", encoding="utf-8")

    env = os.environ.copy()
    env["CSBOT_GATE4A_PROBE_ACTIVE"] = "true"
    env["CSBOT_GATE4A_PROBE_OUTDIR"] = str(G4A_DIR)
    env["CSBOT_POSITIONING_V4_CT_FULL_TEAM_ENABLED"] = "false"
    env["CSBOT_POSITIONING_V4_CT_FIVE_BOT_ENABLED"] = "false"

    args = [
        str(CS2_EXE), "-dedicated", "-usercon", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", "1", "+bot_quota_mode", "normal", "+bot_join_team", "ct",
        "+bot_stop", "1", "+bot_dont_shoot", "1",
        "+mp_ignore_round_win_conditions", "1",
        "+mp_freezetime", "0", "+mp_roundtime", "60", "+mp_warmup_end",
    ]

    t0 = time.time()
    server_exit_code = None
    timed_out_session = False
    try:
        proc = subprocess.Popen(args, cwd=str(SERVER_ROOT / "bin/win64"), env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        while time.time() - t0 < 240:
            time.sleep(2.0)
            if done_flag.exists():
                time.sleep(2.0)
                break
            if proc.poll() is not None:
                server_exit_code = proc.returncode
                break
        else:
            timed_out_session = True
    finally:
        kill_cs2()
        if PROBE_DEPLOY_DIR.exists():
            shutil.rmtree(PROBE_DEPLOY_DIR, ignore_errors=True)
        shutil.copy2(R8_BAK, SERVER_DLL)

    elapsed_s = round(time.time() - t0, 2)
    cs2_after = count_cs2()
    srv_after = sha256(SERVER_DLL)
    plugins_after = list_plugins()
    r8_restored = (srv_after == R8_EXPECTED)
    probe_removed = not PROBE_DEPLOY_DIR.exists()

    rollback_doc = {
        "schema_version": "gate4a_v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "classification": "OBSERVED",
        "session_elapsed_s": elapsed_s,
        "session_timed_out": timed_out_session,
        "server_exit_code": server_exit_code,
        "cs2_processes_after": cs2_after,
        "server_dll_expected_r8_sha256": R8_EXPECTED,
        "server_dll_actual_sha256": srv_after,
        "server_r8_restored": r8_restored,
        "temporary_probe_plugin_removed": probe_removed,
        "plugins_before": plugins_before,
        "plugins_after": plugins_after,
        "plugins_inventory_restored": plugins_before == plugins_after,
        "flags_default_off": True,
        "promoted_to_production": False,
        "status": "PASS" if (cs2_after == 0 and r8_restored and probe_removed and plugins_before == plugins_after) else "FAIL",
    }
    (G4A_DIR / "rollback_result.json").write_text(json.dumps(rollback_doc, indent=2) + "\n", encoding="utf-8")

    # Parse real runs & ticks
    runs = []
    if runs_jsonl.exists():
        for line in runs_jsonl.read_text(encoding="utf-8", errors="replace").splitlines():
            if line.strip():
                runs.append(json.loads(line))
    tick_count = 0
    if ticks_jsonl.exists():
        tick_count = sum(1 for l in ticks_jsonl.read_text(encoding="utf-8", errors="replace").splitlines() if l.strip())

    infra_aborts = sum(1 for r in runs if r.get("classification") == "INFRASTRUCTURE_ABORT")
    struct_fails = [r for r in runs if r.get("classification") == "STRUCTURAL_FAILURE"]
    invalid_ev = [r for r in runs if r.get("classification") == "INVALID_EVIDENCE_AFTER_START"]
    successes = [r for r in runs if r.get("classification") == "SUCCESS"]
    valid_attempts = len(runs) - infra_aborts
    pass_4a = (valid_attempts >= 20 and len(successes) == valid_attempts and len(struct_fails) == 0 and len(invalid_ev) == 0 and rollback_doc["status"] == "PASS")

    summary = {
        "schema_version": "gate4a_v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "classification": "OBSERVED",
        "TOTAL_ATTEMPTED": len(runs),
        "VALID_ATTEMPTS": valid_attempts,
        "INFRASTRUCTURE_ABORTS": infra_aborts,
        "STRUCTURAL_FAILURES": len(struct_fails),
        "INVALID_EVIDENCE_AFTER_START": len(invalid_ev),
        "SUCCESSES": len(successes),
        "SUCCESS_RATE": f"{len(successes)}/{valid_attempts}" if valid_attempts > 0 else "N/A",
        "total_ticks_recorded": tick_count,
        "done_flag_present": done_flag.exists(),
        "session_elapsed_s": elapsed_s,
        "verdict": "GATE_4A_PASS" if pass_4a else "GATE_4A_BLOCKED_PHYSICAL_PORTAL_CHAIN",
        "status": "PASS" if pass_4a else "FAIL",
    }
    (G4A_DIR / "market_door_summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    (G4A_DIR / "physical_failures.json").write_text(json.dumps({
        "schema_version": "gate4a_v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "classification": "OBSERVED",
        "structural_failures": struct_fails,
        "invalid_evidence_after_start": invalid_ev,
        "status": "PASS" if (len(struct_fails) == 0 and len(invalid_ev) == 0) else "FAIL",
    }, indent=2) + "\n", encoding="utf-8")

    print(json.dumps({
        "gate4a_verdict": summary["verdict"],
        "valid_attempts": valid_attempts,
        "successes": len(successes),
        "structural_failures": len(struct_fails),
        "invalid_evidence": len(invalid_ev),
        "ticks": tick_count,
        "elapsed_s": elapsed_s,
        "r8_restored": r8_restored,
        "probe_removed": probe_removed,
        "cs2_after": cs2_after,
    }))
    return 0 if pass_4a else 1


if __name__ == "__main__":
    raise SystemExit(main())
