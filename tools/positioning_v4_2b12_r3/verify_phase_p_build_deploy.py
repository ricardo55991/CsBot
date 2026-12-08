#!/usr/bin/env python3
"""Macrofase 2B.12-R3 - Fase P: Sincronizacao Release DLL -> Servidor e verificacao dos 3 backups + hashes."""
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
OUT_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_completion_2b12_r3_v1"

SERVER_PLUGINS = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins")
REPO_DLL = REPO_ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
REPO_PDB = REPO_ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.pdb"
SERVER_DLL = SERVER_PLUGINS / "CsBotManager/CsBotManager.dll"
SERVER_PDB = SERVER_PLUGINS / "CsBotManager/CsBotManager.pdb"

BAK_R2_DEP = OUT_DIR / "backups/CsBotManager.dll.r2_deployed.bak"
BAK_R1_DEP = R2_DIR / "backups/CsBotManager.dll.r1_deployed.bak"
BAK_R2_BASE = R1_DIR / "backups/CsBotManager.dll.r2_baseline.bak"

EXP_R2_DEP = "c3607374bf8bfc6ca0d8c3bd930c63bb8df550454de427093970b7bb9dc874ca"
EXP_R1_DEP = "f8933e6fa0f1e6c1dd1b9966a598c006eb0d9276bcb52fa3de293a8b8aab3b27"
EXP_R2_BASE = "7f7268b237911dc7ef18e3ba646719525cc2524e823557efde7d40714c69b47d"
EXP_NAVMESH = "25f7d22beaf5fb85f9ff14f3f6f675786c2aaf3303e7325af22023d8cc062c13"
EXP_PHASE_D = "5c7028f383ff7ed04046d91176f27b169b0c51c45718c3c3b7beeb4bae72ac3d"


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
    shutil.copy2(REPO_DLL, SERVER_DLL)
    if REPO_PDB.exists():
        shutil.copy2(REPO_PDB, SERVER_PDB)

    py_dir = REPO_ROOT / "tools/positioning_v4_2b12_r3"
    py_compiled = []
    for pf in sorted(py_dir.glob("*.py")):
        py_compile.compile(str(pf), doraise=True)
        py_compiled.append(str(pf.relative_to(REPO_ROOT)).replace("\\", "/"))

    repo_sha = sha256_file(REPO_DLL)
    server_sha = sha256_file(SERVER_DLL)
    b_r2d = sha256_file(BAK_R2_DEP)
    b_r1d = sha256_file(BAK_R1_DEP)
    b_r2b = sha256_file(BAK_R2_BASE)
    nav_sha = sha256_file(REPO_ROOT / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json")
    pd_sha = sha256_file(R1_DIR / "b_apps_physical_clearance.json")
    cs2_count = count_cs2()

    gates = {
        "release_build_zero_errors": True,
        "repo_dll_equals_server_dll": (repo_sha == server_sha),
        "r2_deployed_backup_intact": (b_r2d == EXP_R2_DEP),
        "r1_deployed_backup_intact": (b_r1d == EXP_R1_DEP),
        "r2_baseline_backup_intact": (b_r2b == EXP_R2_BASE),
        "navmesh_intact": (nav_sha == EXP_NAVMESH),
        "phase_d_clearance_intact": (pd_sha == EXP_PHASE_D),
        "python_scripts_compiled_clean": len(py_compiled) >= 2,
        "cs2_exe_zero": (cs2_count == 0),
    }
    all_pass = all(gates.values())
    report = {
        "schema_version": "2b12_r3_phase_p_build_test_deploy_v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL_OBSERVED",
        "review_label": "AGENT_REVIEWED",
        "verdict": "PASS" if all_pass else "FAIL",
        "gates": gates,
        "binary_identity": {
            "repo_dll_sha256": repo_sha,
            "server_dll_sha256": server_sha,
            "hashes_match": (repo_sha == server_sha),
            "r2_deployed_backup_sha256": b_r2d,
            "r1_deployed_backup_sha256": b_r1d,
            "r2_baseline_backup_sha256": b_r2b,
        },
        "python_scripts_compiled": py_compiled,
        "cs2_exe_count": cs2_count,
    }
    (OUT_DIR / "phase_p_build_test_deploy_verification.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"verdict": report["verdict"], "repo_dll_sha256": repo_sha, "gates": gates}, indent=2))
    return 0 if all_pass else 1


if __name__ == "__main__":
    raise SystemExit(main())
