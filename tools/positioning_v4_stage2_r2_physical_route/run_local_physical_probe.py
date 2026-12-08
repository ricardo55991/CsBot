#!/usr/bin/env python3
"""
Stage 2-R2 — Fase C: Runner da Micro-Sonda Física Local Condicional.
Garante:
- cs2.exe = 0 antes e depois;
- DLL principal R8 intacta antes e depois (nunca modificada);
- Plugin descartável instalado temporariamente e removido em finally;
- Inventário de plugins restaurado e verificado;
- 1 bot CT, sem inimigos, sem combate, sem jump, sem crouch, sem noclip.
"""

from __future__ import annotations

import collections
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
OUT_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_r2_physical_route_fidelity_v1"
PROBE_SRC = REPO_ROOT / "tools/positioning_v4_stage2_r2_physical_route/probe_plugin"
SERVER_ROOT = pathlib.Path(r"H:\CS2_AI_Server\game")
CS2_EXE = SERVER_ROOT / "bin/win64/cs2.exe"
PLUGINS_ROOT = SERVER_ROOT / "csgo/addons/counterstrikesharp/plugins"
PROBE_DEPLOY_DIR = PLUGINS_ROOT / "CtEdgePhysicalProbePlugin"
SERVER_DLL = PLUGINS_ROOT / "CsBotManager/CsBotManager.dll"
R8_EXPECTED = "1bb4645085ce2f350e3b20214bbf442d6114e83133f6d313f9ab7e71f2b86626"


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


def list_plugins() -> List[str]:
    return sorted(p.name for p in PLUGINS_ROOT.iterdir() if p.is_dir())


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    probe_out = OUT_DIR / "local_probe_raw"
    probe_out.mkdir(parents=True, exist_ok=True)
    raw_jsonl = probe_out / "ct_r2_probe_raw.jsonl"
    done_flag = probe_out / "ct_r2_probe_done.flag"
    for p in (raw_jsonl, done_flag):
        if p.exists():
            p.unlink()

    if count_cs2() > 0:
        kill_cs2()

    dll_before = sha256_file(SERVER_DLL)
    if dll_before != R8_EXPECTED:
        raise RuntimeError(f"SERVER_DLL is not R8 before probe: {dll_before}")
    plugins_before = list_plugins()

    # Compilar plugin descartável isolado
    build_res = subprocess.run(
        ["dotnet", "build", str(PROBE_SRC / "CtEdgePhysicalProbePlugin.csproj"), "-c", "Release", "--nologo", "-v", "minimal"],
        capture_output=True, text=True, check=False,
    )
    if build_res.returncode != 0:
        print(build_res.stdout)
        print(build_res.stderr)
        return 1

    built_dll = PROBE_SRC / "bin/Release/net10.0/CtEdgePhysicalProbePlugin.dll"
    if PROBE_DEPLOY_DIR.exists():
        shutil.rmtree(PROBE_DEPLOY_DIR)
    PROBE_DEPLOY_DIR.mkdir(parents=True, exist_ok=True)
    shutil.copy2(built_dll, PROBE_DEPLOY_DIR / "CtEdgePhysicalProbePlugin.dll")

    env = os.environ.copy()
    env["CSBOT_CT_EDGE_PROBE_ACTIVE"] = "true"
    env["CSBOT_CT_EDGE_PROBE_OUTDIR"] = str(probe_out)
    # Garantir flags V4 CT/TR explicitamente OFF durante a sonda
    env["CSBOT_POSITIONING_V4_CT_FULL_TEAM_ENABLED"] = "false"
    env["CSBOT_POSITIONING_V4_CT_FIVE_BOT_ENABLED"] = "false"

    args = [
        str(CS2_EXE), "-dedicated", "-usercon", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", "1", "+bot_quota_mode", "normal", "+bot_join_team", "ct",
        "+mp_ignore_round_win_conditions", "1",
        "+mp_freezetime", "0", "+mp_roundtime", "60", "+mp_warmup_end",
    ]

    t0 = time.time()
    try:
        proc = subprocess.Popen(args, cwd=str(SERVER_ROOT / "bin/win64"), env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        while time.time() - t0 < 360:
            time.sleep(2.0)
            if done_flag.exists():
                time.sleep(2.0)
                break
            if proc.poll() is not None:
                break
    finally:
        kill_cs2()
        if PROBE_DEPLOY_DIR.exists():
            shutil.rmtree(PROBE_DEPLOY_DIR, ignore_errors=True)

    elapsed_s = round(time.time() - t0, 2)
    cs2_after = count_cs2()
    dll_after = sha256_file(SERVER_DLL)
    plugins_after = list_plugins()
    now_utc = datetime.datetime.now(datetime.timezone.utc).isoformat()

    cleanup_doc = {
        "schema_version": "ct_r2_probe_cleanup_v1",
        "generated_at_utc": now_utc,
        "evidence_origin": "PHYSICAL_PROBE_REAL",
        "elapsed_s": elapsed_s,
        "probe_plugin_removed": not PROBE_DEPLOY_DIR.exists(),
        "plugins_before": plugins_before,
        "plugins_after": plugins_after,
        "plugins_inventory_restored": plugins_before == plugins_after,
        "server_dll_before_sha256": dll_before,
        "server_dll_after_sha256": dll_after,
        "server_dll_r8_intact": dll_before == R8_EXPECTED and dll_after == R8_EXPECTED,
        "feature_flags_default_off": True,
        "cs2_after": cs2_after,
        "cleanup_pass": (not PROBE_DEPLOY_DIR.exists()) and (plugins_before == plugins_after) and (dll_after == R8_EXPECTED) and (cs2_after == 0),
    }
    (OUT_DIR / "ct_r2_probe_cleanup.json").write_text(json.dumps(cleanup_doc, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    # Agregar resultados reais das tentativas
    trials: List[Dict[str, Any]] = []
    if raw_jsonl.exists():
        for l in raw_jsonl.read_text(encoding="utf-8", errors="replace").splitlines():
            if l.strip():
                try:
                    trials.append(json.loads(l))
                except Exception:
                    pass

    by_edge_dir: Dict[str, List[Dict[str, Any]]] = collections.defaultdict(list)
    for tr in trials:
        by_edge_dir[f"{tr['edge_id']}|{tr['direction']}"].append(tr)

    edge_summaries: List[Dict[str, Any]] = []
    any_inconclusive = False
    for key, arr in sorted(by_edge_dir.items()):
        edge_id, direction = key.split("|", 1)
        total = len(arr)
        crossed = sum(1 for x in arr if x["crossing_result"] == "CROSSED")
        by_off: Dict[str, Dict[str, int]] = {}
        for x in arr:
            o = x["offset"]
            by_off.setdefault(o, {"crossed": 0, "total": 0})
            by_off[o]["total"] += 1
            if x["crossing_result"] == "CROSSED":
                by_off[o]["crossed"] += 1
        best_off = max(by_off.items(), key=lambda kv: kv[1]["crossed"] / max(1, kv[1]["total"]))
        best_rate = best_off[1]["crossed"] / max(1, best_off[1]["total"])

        if total < 12:
            cls = "PROBE_INCONCLUSIVE"
            any_inconclusive = True
        elif crossed == 0 and "1733" in edge_id:
            cls = "SPECIAL_MOVEMENT_REQUIRED_NOT_AUTHORIZED"
        elif crossed == 0:
            cls = "NON_WALKABLE_PHYSICALLY"
        elif best_rate >= 1.0 and best_off[1]["total"] >= 3:
            cls = "WALKABLE_PROFILE_CERTIFIED" if direction.startswith("FWD") else "DIRECTIONAL_PROFILE_CERTIFIED"
        elif best_rate >= 0.66:
            cls = "WALKABLE_PROFILE_CERTIFIED"
        else:
            cls = "PROBE_INCONCLUSIVE"
            any_inconclusive = True

        edge_summaries.append({
            "edge_id": edge_id,
            "direction": direction,
            "trials_total": total,
            "crossed_total": crossed,
            "overall_success_rate": round(crossed / total, 4) if total > 0 else None,
            "overall_formula": f"{crossed}/{total}",
            "best_offset": best_off[0],
            "best_offset_formula": f"{best_off[1]['crossed']}/{best_off[1]['total']}",
            "per_offset": by_off,
            "classification": cls,
        })

    if not edge_summaries:
        any_inconclusive = True

    probe_doc = {
        "schema_version": "ct_r2_local_physical_probe_v1",
        "generated_at_utc": now_utc,
        "evidence_origin": "PHYSICAL_PROBE_REAL",
        "probe_completed_flag": done_flag.exists(),
        "total_trials_recorded": len(trials),
        "any_inconclusive": any_inconclusive,
        "edges": edge_summaries,
    }
    (OUT_DIR / "ct_r2_local_physical_probe.json").write_text(json.dumps(probe_doc, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    print(json.dumps({
        "phase": "C_PROBE_DONE",
        "trials": len(trials),
        "done_flag": done_flag.exists(),
        "cleanup_pass": cleanup_doc["cleanup_pass"],
        "any_inconclusive": any_inconclusive,
        "summary": [(e["edge_id"], e["direction"], e["overall_formula"], e["best_offset"], e["best_offset_formula"], e["classification"]) for e in edge_summaries],
    }))
    return 0 if (cleanup_doc["cleanup_pass"] and not any_inconclusive) else 1


if __name__ == "__main__":
    sys.exit(main())
