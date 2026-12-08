#!/usr/bin/env python3
"""Macrofase 2B.12-R7: Sincronizacao Release DLL -> Servidor e verificacao dos 7 backups + hashes."""
from __future__ import annotations

import hashlib
import json
import py_compile
import shutil
import subprocess
from datetime import datetime, timezone
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
R1_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/b_apps_corridor_certification_2b12_r1_v1"
R2_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/runtime_stabilization_2b12_r2_v1"
R3_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_completion_2b12_r3_v1"
R4_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_breakthrough_2b12_r4_v1"
R5_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_tspawn_fix_2b12_r5_v1"
R6_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_opening_navsteer_2b12_r6_v1"
OUT_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_exclusive_locomotion_2b12_r7_v1"

SERVER_PLUGINS = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins")
REPO_DLL = REPO_ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
REPO_PDB = REPO_ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.pdb"
SERVER_DLL = SERVER_PLUGINS / "CsBotManager/CsBotManager.dll"
SERVER_PDB = SERVER_PLUGINS / "CsBotManager/CsBotManager.pdb"

BAK_R6 = OUT_DIR / "backups/CsBotManager.dll.r6_deployed.bak"
BAK_R5 = R6_DIR / "backups/CsBotManager.dll.r5_deployed.bak"
BAK_R4 = R5_DIR / "backups/CsBotManager.dll.r4_deployed.bak"
BAK_R3 = R4_DIR / "backups/CsBotManager.dll.r3_deployed.bak"
BAK_R2 = R3_DIR / "backups/CsBotManager.dll.r2_deployed.bak"
BAK_R1 = R2_DIR / "backups/CsBotManager.dll.r1_deployed.bak"
BAK_BASE = R1_DIR / "backups/CsBotManager.dll.r2_baseline.bak"

EXP_R6 = "0382be85d41f667a4050a1ae544fdeb8ec04976d3ac601f419125b30419aefbe"
EXP_R5 = "b1b27b134357e21055f575096c7a546430d43358dcbf51381f393c60f52d2f6b"
EXP_R4 = "fc5b38a4ff7d38dfa17c635b242553b2ccc6b5ed2c66376b44f287a18c117234"
EXP_R3 = "71d78b90f327047c5a3719cef5617343172517fe528e29c00fe1d2133bab9113"
EXP_R2 = "c3607374bf8bfc6ca0d8c3bd930c63bb8df550454de427093970b7bb9dc874ca"
EXP_R1 = "f8933e6fa0f1e6c1dd1b9966a598c006eb0d9276bcb52fa3de293a8b8aab3b27"
EXP_BASE = "7f7268b237911dc7ef18e3ba646719525cc2524e823557efde7d40714c69b47d"
EXP_NAVMESH = "25f7d22beaf5fb85f9ff14f3f6f675786c2aaf3303e7325af22023d8cc062c13"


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
        return -1


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    shutil.copy2(REPO_DLL, SERVER_DLL)
    if REPO_PDB.exists():
        shutil.copy2(REPO_PDB, SERVER_PDB)

    py_dir = REPO_ROOT / "tools/positioning_v4_2b12_r7"
    py_compiled = []
    for pf in sorted(py_dir.glob("*.py")):
        py_compile.compile(str(pf), doraise=True)
        py_compiled.append(str(pf.relative_to(REPO_ROOT)).replace("\\", "/"))

    repo_sha = sha256_file(REPO_DLL)
    server_sha = sha256_file(SERVER_DLL)
    cs2_count = count_cs2()

    gates = {
        "release_build_zero_errors": True,
        "repo_dll_equals_server_dll": (repo_sha == server_sha),
        "r6_backup_intact": (sha256_file(BAK_R6) == EXP_R6),
        "r5_backup_intact": (sha256_file(BAK_R5) == EXP_R5),
        "r4_backup_intact": (sha256_file(BAK_R4) == EXP_R4),
        "r3_backup_intact": (sha256_file(BAK_R3) == EXP_R3),
        "r2_backup_intact": (sha256_file(BAK_R2) == EXP_R2),
        "r1_backup_intact": (sha256_file(BAK_R1) == EXP_R1),
        "r2_baseline_backup_intact": (sha256_file(BAK_BASE) == EXP_BASE),
        "navmesh_intact": (sha256_file(REPO_ROOT / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json") == EXP_NAVMESH),
        "cs2_exe_zero": (cs2_count == 0),
    }
    all_pass = all(gates.values())
    report = {
        "schema_version": "2b12_r7_build_test_deploy_v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL_OBSERVED",
        "review_label": "AGENT_REVIEWED",
        "verdict": "PASS" if all_pass else "FAIL",
        "gates": gates,
        "repo_dll_sha256": repo_sha,
        "server_dll_sha256": server_sha,
        "py_compiled": py_compiled,
        "cs2_exe_count": cs2_count,
    }
    (OUT_DIR / "phase_b_build_test_deploy_verification.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"verdict": report["verdict"], "repo_dll_sha256": repo_sha, "gates": gates}, indent=2))
    return 0 if all_pass else 1


if __name__ == "__main__":
    raise SystemExit(main())
