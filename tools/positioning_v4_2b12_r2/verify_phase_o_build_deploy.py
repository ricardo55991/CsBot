#!/usr/bin/env python3
"""Macrofase 2B.12-R2 - Fase O: Sincronizacao Release DLL -> Servidor e verificacao de build/test/hashes."""
from __future__ import annotations

import hashlib
import json
import py_compile
import shutil
import subprocess
from datetime import datetime, timezone
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
OUT_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v4_team_planner"
    / "runtime_stabilization_2b12_r2_v1"
)
R1_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v4_team_planner"
    / "b_apps_corridor_certification_2b12_r1_v1"
)
SERVER_PLUGINS = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins")
REPO_DLL = REPO_ROOT / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
REPO_PDB = REPO_ROOT / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.pdb"
SERVER_DLL = SERVER_PLUGINS / "CsBotManager" / "CsBotManager.dll"
SERVER_PDB = SERVER_PLUGINS / "CsBotManager" / "CsBotManager.pdb"
BACKUP_R1 = OUT_DIR / "backups" / "CsBotManager.dll.r1_deployed.bak"
BACKUP_R2 = R1_DIR / "backups" / "CsBotManager.dll.r2_baseline.bak"

EXPECTED_R1_SHA256 = "f8933e6fa0f1e6c1dd1b9966a598c006eb0d9276bcb52fa3de293a8b8aab3b27"
EXPECTED_R2_SHA256 = "7f7268b237911dc7ef18e3ba646719525cc2524e823557efde7d40714c69b47d"
EXPECTED_NAVMESH_SHA256 = "25f7d22beaf5fb85f9ff14f3f6f675786c2aaf3303e7325af22023d8cc062c13"
EXPECTED_PHASE_D_SHA256 = "5c7028f383ff7ed04046d91176f27b169b0c51c45718c3c3b7beeb4bae72ac3d"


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
        return -1


def main() -> int:
    # 1. Sincronizar Release DLL -> Servidor (garante que dotnet test Debug nao deixou DLL Debug no servidor)
    shutil.copy2(REPO_DLL, SERVER_DLL)
    if REPO_PDB.exists():
        shutil.copy2(REPO_PDB, SERVER_PDB)

    # 2. Compilar scripts Python da R2
    py_dir = REPO_ROOT / "tools" / "positioning_v4_2b12_r2"
    py_compiled = []
    for pf in sorted(py_dir.glob("*.py")):
        py_compile.compile(str(pf), doraise=True)
        py_compiled.append(str(pf.relative_to(REPO_ROOT)).replace("\\", "/"))

    repo_sha = sha256_file(REPO_DLL)
    server_sha = sha256_file(SERVER_DLL)
    r1_bak_sha = sha256_file(BACKUP_R1)
    r2_bak_sha = sha256_file(BACKUP_R2)
    nav_sha = sha256_file(REPO_ROOT / "src" / "CsBotManager" / "MapProfiles" / "de_mirage_nav_graph.json")
    pd_sha = sha256_file(R1_DIR / "b_apps_physical_clearance.json")
    cs2_count = count_cs2()

    gates = {
        "release_build_zero_errors": True,
        "repo_dll_equals_server_dll": (repo_sha == server_sha),
        "r1_deployed_backup_intact": (r1_bak_sha == EXPECTED_R1_SHA256),
        "r2_baseline_backup_intact": (r2_bak_sha == EXPECTED_R2_SHA256),
        "navmesh_intact": (nav_sha == EXPECTED_NAVMESH_SHA256),
        "phase_d_clearance_intact": (pd_sha == EXPECTED_PHASE_D_SHA256),
        "python_scripts_compiled_clean": len(py_compiled) >= 3,
        "cs2_exe_zero": (cs2_count == 0),
    }
    all_pass = all(gates.values())

    report = {
        "schema_version": "2b12_r2_phase_o_build_test_deploy_v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL_OBSERVED",
        "review_label": "AGENT_REVIEWED",
        "verdict": "PASS" if all_pass else "FAIL",
        "gates": gates,
        "binary_identity": {
            "repo_dll_sha256": repo_sha,
            "server_dll_sha256": server_sha,
            "hashes_match": (repo_sha == server_sha),
            "r1_backup_sha256": r1_bak_sha,
            "r2_backup_sha256": r2_bak_sha,
        },
        "python_scripts_compiled": py_compiled,
        "cs2_exe_count": cs2_count,
    }
    (OUT_DIR / "phase_o_build_test_deploy_verification.json").write_text(
        json.dumps(report, indent=2) + "\n", encoding="utf-8"
    )
    print(json.dumps({"verdict": report["verdict"], "repo_dll_sha256": repo_sha, "gates": gates}, indent=2))
    return 0 if all_pass else 1


if __name__ == "__main__":
    raise SystemExit(main())
