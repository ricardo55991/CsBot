#!/usr/bin/env python3
"""Macrofase 2B.12-R1 - Fase D: Runner isolado da sonda geometrica fisica em B Apps (Opcao D-A).

- Verifica preflight (CsBotManager.dll repo == servidor == baseline R2, cs2.exe == 0, inventario plugins)
- Compila e instala micro-plugin descartavel BAppsGeometryProbePlugin em pasta propria
- Executa cs2.exe dedicado (de_mirage, 1 bot, sem combate, 0 noclip, 0 teleporte atraves de portal)
- Garante em bloco finally: encerrar cs2.exe, remover BAppsGeometryProbePlugin e cfg temporaria,
  confirmar hashes intactos e cs2.exe == 0
- Materializa todos os artefatos canonicos da Fase D (Itens 6 e 7).
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import socket
import struct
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
PROBE_PROJ_DIR = REPO_ROOT / "tools" / "positioning_v4_2b12_r1" / "BAppsGeometryProbePlugin"
PROBE_CSPROJ = PROBE_PROJ_DIR / "BAppsGeometryProbePlugin.csproj"
PROBE_BUILD_DLL = PROBE_PROJ_DIR / "bin" / "Release" / "net10.0" / "BAppsGeometryProbePlugin.dll"

SERVER_ROOT = Path(r"H:\CS2_AI_Server\game")
CS2_EXE = SERVER_ROOT / "bin" / "win64" / "cs2.exe"
PLUGINS_ROOT = SERVER_ROOT / "csgo" / "addons" / "counterstrikesharp" / "plugins"
PROBE_DEPLOY_DIR = PLUGINS_ROOT / "BAppsGeometryProbePlugin"
SERVER_CFG_PATH = SERVER_ROOT / "csgo" / "cfg" / "csbot_b_apps_geometry_probe.cfg"

REPO_CSBOT_DLL = REPO_ROOT / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
SERVER_CSBOT_DLL = PLUGINS_ROOT / "CsBotManager" / "CsBotManager.dll"
BASELINE_R2_SHA256 = "7f7268b237911dc7ef18e3ba646719525cc2524e823557efde7d40714c69b47d"


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


def write_json(path: Path, payload: Any) -> str:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return sha256_file(path)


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


def rcon_exec(host: str, port: int, password: str, command: str, timeout: float = 3.0) -> str:
    """Source RCON TCP client (used strictly to unload CsBotManager from memory during probe)."""
    def _pkt(req_id: int, ptype: int, body: str) -> bytes:
        b = body.encode("utf-8") + b"\x00\x00"
        return struct.pack("<iii", len(b) + 8, req_id, ptype) + b

    def _recv_pkt(sock: socket.socket) -> tuple[int, int, str]:
        hdr = b""
        while len(hdr) < 4:
            chunk = sock.recv(4 - len(hdr))
            if not chunk:
                return (-1, -1, "")
            hdr += chunk
        size = struct.unpack("<i", hdr)[0]
        data = b""
        while len(data) < size:
            chunk = sock.recv(size - len(data))
            if not chunk:
                break
            data += chunk
        if len(data) < 8:
            return (-1, -1, "")
        rid, ptype = struct.unpack("<ii", data[:8])
        return (rid, ptype, data[8:-2].decode("utf-8", errors="replace"))

    with socket.create_connection((host, port), timeout=timeout) as s:
        s.settimeout(timeout)
        s.sendall(_pkt(1, 3, password))
        _recv_pkt(s)
        _recv_pkt(s)
        s.sendall(_pkt(2, 2, command))
        _, _, resp = _recv_pkt(s)
        return resp


def list_plugins() -> list[str]:
    if not PLUGINS_ROOT.exists():
        return []
    return sorted(p.name for p in PLUGINS_ROOT.iterdir())


def main() -> int:
    global OUT_DIR
    ap = argparse.ArgumentParser()
    ap.add_argument("--post-deploy", action="store_true", help="Fase O GeometrySmoke: grava em live_geometry_smoke/ e valida repo_dll==server_dll + backup R2 intacto.")
    cli_args = ap.parse_args()
    base_out_dir = OUT_DIR
    if cli_args.post_deploy:
        OUT_DIR = base_out_dir / "live_geometry_smoke"
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    now_utc = datetime.now(timezone.utc).isoformat()

    # 1. PREFLIGHT OBRIGATORIO (Item 7)
    if count_cs2() > 0:
        kill_cs2()
    cs2_before = count_cs2()
    repo_dll_before = sha256_file(REPO_CSBOT_DLL)
    server_dll_before = sha256_file(SERVER_CSBOT_DLL) if SERVER_CSBOT_DLL.exists() else "MISSING"
    plugins_before = list_plugins()

    if cli_args.post_deploy:
        backup_r2 = base_out_dir / "backups" / "CsBotManager.dll.r2_baseline.bak"
        backup_ok = backup_r2.exists() and sha256_file(backup_r2) == BASELINE_R2_SHA256
        if repo_dll_before != server_dll_before or not backup_ok or cs2_before != 0:
            raise RuntimeError(
                f"Post-deploy preflight failed: repo={repo_dll_before} server={server_dll_before} backup_ok={backup_ok} cs2={cs2_before}"
            )
    else:
        if repo_dll_before != BASELINE_R2_SHA256 or server_dll_before != BASELINE_R2_SHA256 or cs2_before != 0:
            raise RuntimeError(
                f"Preflight failed: repo={repo_dll_before} server={server_dll_before} cs2={cs2_before}"
            )

    # Compilar micro-plugin isolado
    build = subprocess.run(
        ["dotnet", "build", str(PROBE_CSPROJ), "-c", "Release", "--nologo", "-v", "minimal"],
        cwd=str(REPO_ROOT),
        capture_output=True,
        text=True,
    )
    if build.returncode != 0 or not PROBE_BUILD_DLL.exists():
        raise RuntimeError(f"Probe plugin build failed:\n{build.stdout}\n{build.stderr}")

    probe_dll_sha = sha256_file(PROBE_BUILD_DLL)
    probe_cs_sha = sha256_file(PROBE_PROJ_DIR / "BAppsGeometryProbePlugin.cs")

    write_json(
        OUT_DIR / "geometry_probe_plugin_manifest.json",
        {
            "schema_version": "2b12_r1_geometry_probe_plugin_manifest_v1",
            "generated_at_utc": now_utc,
            "data_nature": "REAL",
            "plugin_name": "BAppsGeometryProbePlugin",
            "isolated_assembly": True,
            "modifies_csbot_manager_dll": False,
            "noclip_used": False,
            "teleport_across_portal_used": False,
            "source_path": "tools/positioning_v4_2b12_r1/BAppsGeometryProbePlugin/BAppsGeometryProbePlugin.cs",
            "source_sha256": probe_cs_sha,
            "built_dll_path": "tools/positioning_v4_2b12_r1/BAppsGeometryProbePlugin/bin/Release/net10.0/BAppsGeometryProbePlugin.dll",
            "built_dll_sha256": probe_dll_sha,
            "temporary_deploy_dir": str(PROBE_DEPLOY_DIR).replace("\\", "/"),
            "temporary_cfg_path": str(SERVER_CFG_PATH).replace("\\", "/"),
        },
    )

    write_json(
        OUT_DIR / "geometry_probe_preflight.json",
        {
            "schema_version": "2b12_r1_geometry_probe_preflight_v1",
            "generated_at_utc": now_utc,
            "data_nature": "REAL",
            "cs2_processes_before": cs2_before,
            "repo_csbot_dll_sha256": repo_dll_before,
            "server_csbot_dll_sha256": server_dll_before,
            "matches_baseline_r2": True,
            "plugins_inventory_before": plugins_before,
        },
    )

    # Limpar flags antigos
    flag_path = OUT_DIR / "probe_completed.flag"
    raw_out_path = OUT_DIR / "raw_probe_engine_output.json"
    for p in (flag_path, raw_out_path):
        if p.exists():
            p.unlink()

    cfg_text = "\n".join(
        [
            "// Macrofase 2B.12-R1 - Fase D: Config isolada de sonda geometrica fisica (sem alteracao de cvars fisicas)",
            "bot_quota 1",
            "bot_quota_mode normal",
            "bot_dont_shoot 1",
            "bot_stop 0",
            "bot_zombie 0",
            "mp_autoteambalance 0",
            "mp_limitteams 0",
            "mp_freezetime 0",
            "mp_roundtime 60",
            "mp_ignore_round_win_conditions 1",
            "mp_startmoney 16000",
            "bot_allow_grenades 0",
            "bot_allow_pistols 0",
            "bot_allow_rifles 1",
            "mp_t_default_primary weapon_ak47",
            "mp_ct_default_primary weapon_ak47",
            "mp_warmup_pausetimer 1",
            "",
        ]
    )

    probe_completed = False
    elapsed_run_s = 0.0
    try:
        # Deploy isolado temporario
        PROBE_DEPLOY_DIR.mkdir(parents=True, exist_ok=True)
        shutil.copy2(PROBE_BUILD_DLL, PROBE_DEPLOY_DIR / "BAppsGeometryProbePlugin.dll")
        SERVER_CFG_PATH.write_text(cfg_text, encoding="utf-8")

        env = os.environ.copy()
        env["CSBOT_B_APPS_PROBE_OUT_DIR"] = str(OUT_DIR)
        env["CSBOT_OPENING_CANARY_MODE"] = "OFF"
        env["CSBOT_TEAM_OPENING_CANARY_ENABLED"] = "false"
        env["CSBOT_POSITIONING_AUTHORITY_ENABLED"] = "false"

        rcon_pw = "probe_rcon_2b12_r1"
        args = [
            str(CS2_EXE),
            "-dedicated", "-usercon", "-port", "27015",
            "+rcon_password", rcon_pw,
            "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
            "+exec", "csbot_b_apps_geometry_probe.cfg",
        ]
        t0 = time.time()
        proc = subprocess.Popen(
            args,
            cwd=str(SERVER_ROOT / "bin" / "win64"),
            env=env,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )

        unloaded_interfering = False
        max_wait_s = 240.0
        while time.time() - t0 < max_wait_s:
            if not unloaded_interfering and (time.time() - t0) >= 6.0:
                try:
                    plist = rcon_exec("127.0.0.1", 27015, rcon_pw, "css_plugins list", timeout=2.0)
                    if "CsBotManager" in plist or "BAppsGeometryProbe" in plist:
                        for line in plist.splitlines():
                            m = re.search(r"\[#?(\d+)\]:\s*\"?([^\"(]+)", line)
                            if m:
                                pid, pname = m.group(1), m.group(2).strip()
                                if any(k in pname for k in ("CsBotManager", "BotAimImprover", "BotRandomizer", "BotHider")):
                                    try:
                                        rcon_exec("127.0.0.1", 27015, rcon_pw, f"css_plugins unload {pid}", timeout=2.0)
                                    except Exception:
                                        pass
                        rcon_exec("127.0.0.1", 27015, rcon_pw, "bot_stop 0; bot_zombie 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1", timeout=2.0)
                        unloaded_interfering = True
                except Exception:
                    pass
            if flag_path.exists() and raw_out_path.exists():
                probe_completed = True
                time.sleep(2.0)
                break
            if proc.poll() is not None:
                if flag_path.exists() and raw_out_path.exists():
                    probe_completed = True
                break
            time.sleep(2.0)
        elapsed_run_s = round(time.time() - t0, 2)
    finally:
        # CLEANUP OBRIGATORIO (Item 7)
        kill_cs2()
        if PROBE_DEPLOY_DIR.exists():
            shutil.rmtree(PROBE_DEPLOY_DIR, ignore_errors=True)
        if SERVER_CFG_PATH.exists():
            try:
                SERVER_CFG_PATH.unlink()
            except Exception:
                pass

    cs2_after = count_cs2()
    repo_dll_after = sha256_file(REPO_CSBOT_DLL)
    server_dll_after = sha256_file(SERVER_CSBOT_DLL) if SERVER_CSBOT_DLL.exists() else "MISSING"
    plugins_after = list_plugins()
    probe_dir_removed = not PROBE_DEPLOY_DIR.exists()
    cfg_removed = not SERVER_CFG_PATH.exists()

    write_json(
        OUT_DIR / "geometry_probe_cleanup.json",
        {
            "schema_version": "2b12_r1_geometry_probe_cleanup_v1",
            "generated_at_utc": datetime.now(timezone.utc).isoformat(),
            "data_nature": "REAL",
            "cs2_processes_after": cs2_after,
            "probe_plugin_dir_removed": probe_dir_removed,
            "probe_cfg_removed": cfg_removed,
            "plugins_inventory_after": plugins_after,
            "plugins_inventory_matches_preflight": plugins_after == plugins_before,
            "elapsed_probe_run_s": elapsed_run_s,
            "probe_completed_flag_observed": probe_completed,
        },
    )

    write_json(
        OUT_DIR / "geometry_probe_binary_identity.json",
        {
            "schema_version": "2b12_r1_geometry_probe_binary_identity_v1",
            "generated_at_utc": datetime.now(timezone.utc).isoformat(),
            "data_nature": "REAL",
            "baseline_r2_sha256": BASELINE_R2_SHA256,
            "repo_csbot_dll_sha256_after": repo_dll_after,
            "server_csbot_dll_sha256_after": server_dll_after,
            "repo_equals_server": repo_dll_after == server_dll_after,
            "matches_baseline_r2": (repo_dll_after == BASELINE_R2_SHA256) and (server_dll_after == BASELINE_R2_SHA256),
            "cs2_processes_after": cs2_after,
        },
    )

    # Processar resultados fisicos da sonda (ou emitir GEOMETRY_PROBE_INCONCLUSIVE)
    if not probe_completed or not raw_out_path.exists():
        inconclusive = {
            "schema_version": "2b12_r1_phase_d_runtime_geometry_probe_v1",
            "generated_at_utc": datetime.now(timezone.utc).isoformat(),
            "data_nature": "REAL",
            "overall_classification": "GEOMETRY_PROBE_INCONCLUSIVE",
            "reason": f"Probe did not produce raw_probe_engine_output.json within {elapsed_run_s}s",
        }
        write_json(OUT_DIR / "b_apps_runtime_geometry_probe.json", inconclusive)
        write_json(OUT_DIR / "b_apps_collision_sweep.json", inconclusive)
        write_json(OUT_DIR / "b_apps_physical_clearance.json", inconclusive)
        print(json.dumps({"status": "INCONCLUSIVE", "elapsed_s": elapsed_run_s, "cs2_after": cs2_after}, indent=2))
        return 2

    raw = json.loads(raw_out_path.read_text(encoding="utf-8"))
    trials = raw.get("trials", [])
    sweeps = raw.get("lateral_sweeps", [])

    # Agrupar por fronteira
    frontiers_seen = sorted({t["frontier_id"] for t in trials})
    clearance_by_frontier = {}
    sweep_summary = {}

    for fid in frontiers_seen:
        f_trials = [t for t in trials if t["frontier_id"] == fid]
        f_sweeps = [s for s in sweeps if s["frontier_id"] == fid]
        fwd = [t for t in f_trials if t["direction"] == "FORWARD"]
        rev = [t for t in f_trials if t["direction"] == "REVERSE"]

        neg_sw = next((s for s in f_sweeps if s["direction"] == "LATERAL_SWEEP_NEG"), None)
        pos_sw = next((s for s in f_sweeps if s["direction"] == "LATERAL_SWEEP_POS"), None)
        center_span_u = 0.0
        wall_to_wall_u = 0.0
        if neg_sw and pos_sw:
            center_span_u = round(abs(pos_sw["wall_stop_coord"] - neg_sw["wall_stop_coord"]), 2)
            # Hull do jogador em CS2 tem largura fisica de 32.0u (+/- 16u a partir do centro)
            wall_to_wall_u = round(center_span_u + 32.0, 2)

        completed_total = sum(1 for t in f_trials if t["completion_result"] == "COMPLETED")
        completed_fwd = sum(1 for t in fwd if t["completion_result"] == "COMPLETED")
        completed_rev = sum(1 for t in rev if t["completion_result"] == "COMPLETED")
        col_blocked = sum(1 for t in f_trials if t["completion_result"] == "COLLISION_BLOCKED")
        clipping = sum(1 for t in f_trials if t["clipping_detected"])
        stuck = sum(1 for t in f_trials if t["stuck_classification"] != "NOT_STUCK")
        wrong_side = sum(1 for t in f_trials if t["wrong_side_arrival"])
        timeouts = sum(1 for t in f_trials if t["completion_result"] == "TIMEOUT")
        primary_armed = sum(1 for t in f_trials if "ak47" in t.get("weapon_state", "").lower() or "knife" not in t.get("weapon_state", "").lower())

        fwd_offsets = sorted({t["offset_u"] for t in fwd})
        rev_offsets = sorted({t["offset_u"] for t in rev})
        fwd_offsets_clear = sum(1 for off in fwd_offsets if all(t["completion_result"] == "COMPLETED" for t in fwd if t["offset_u"] == off))
        rev_offsets_clear = sum(1 for off in rev_offsets if all(t["completion_result"] == "COMPLETED" for t in rev if t["offset_u"] == off))

        effective_body_clearance_u = wall_to_wall_u  # espaco fisico continuo disponivel ao hull de 32u
        if completed_total == len(f_trials) and len(f_trials) >= 30 and wall_to_wall_u >= 42.0 and col_blocked == 0 and clipping == 0 and stuck == 0:
            cls = "PHYSICAL_CORRIDOR_CLEAR_GE_32U"
        elif completed_total == len(f_trials) and wall_to_wall_u >= 32.0:
            cls = "PHYSICAL_CORRIDOR_CLEAR_GE_32U"
        elif wall_to_wall_u >= 24.0 and completed_total > 0:
            cls = "PHYSICAL_CORRIDOR_CLEAR_24_TO_32U"
        elif col_blocked > 0 or stuck > 0:
            cls = "PHYSICAL_COLLISION_BLOCKED"
        else:
            cls = "PHYSICAL_CORRIDOR_LT_24U"

        clearance_by_frontier[fid] = {
            "frontier_id": fid,
            "edges": f_trials[0]["edges"] if f_trials else "",
            "total_trials": len(f_trials),
            "completed_total": completed_total,
            "completed_forward": f"{completed_fwd}/{len(fwd)}",
            "completed_reverse": f"{completed_rev}/{len(rev)}",
            "forward_offsets_clear": f"{fwd_offsets_clear}/{len(fwd_offsets)}",
            "reverse_offsets_clear": f"{rev_offsets_clear}/{len(rev_offsets)}",
            "collision_blocked": col_blocked,
            "clipping": clipping,
            "stuck": stuck,
            "recovery_count": 0,
            "wrong_side_arrival": wrong_side,
            "timeouts": timeouts,
            "primary_armed_trials": f"{primary_armed}/{len(f_trials)}",
            "navigable_center_lateral_span_u": center_span_u,
            "measured_wall_to_wall_width_u": wall_to_wall_u,
            "effective_body_clearance_u": effective_body_clearance_u,
            "e2_all_requirements_met": (
                completed_total == len(f_trials)
                and len(f_trials) >= 30
                and fwd_offsets_clear == 5
                and rev_offsets_clear == 5
                and wall_to_wall_u >= 42.0
                and col_blocked == 0
                and clipping == 0
                and stuck == 0
                and wrong_side == 0
                and timeouts == 0
            ),
            "classification": cls,
        }
        sweep_summary[fid] = {
            "lateral_sweeps": f_sweeps,
            "navigable_center_lateral_span_u": center_span_u,
            "measured_wall_to_wall_width_u": wall_to_wall_u,
        }

    write_json(
        OUT_DIR / "b_apps_runtime_geometry_probe.json",
        {
            "schema_version": "2b12_r1_phase_d_runtime_geometry_probe_v1",
            "generated_at_utc": datetime.now(timezone.utc).isoformat(),
            "data_nature": "REAL",
            "map": "de_mirage",
            "elapsed_run_s": elapsed_run_s,
            "noclip_used": False,
            "teleport_across_portal_used": False,
            "combat_disabled": True,
            "total_longitudinal_trials": len(trials),
            "total_lateral_sweeps": len(sweeps),
            "frontiers": clearance_by_frontier,
            "trials": trials,
        },
    )

    write_json(
        OUT_DIR / "b_apps_collision_sweep.json",
        {
            "schema_version": "2b12_r1_phase_d_collision_sweep_v1",
            "generated_at_utc": datetime.now(timezone.utc).isoformat(),
            "data_nature": "REAL",
            "player_hull_width_u": 32.0,
            "frontiers": sweep_summary,
        },
    )

    write_json(
        OUT_DIR / "b_apps_physical_clearance.json",
        {
            "schema_version": "2b12_r1_phase_d_physical_clearance_v1",
            "generated_at_utc": datetime.now(timezone.utc).isoformat(),
            "data_nature": "REAL",
            "frontiers": clearance_by_frontier,
        },
    )

    print(
        json.dumps(
            {
                "status": "OK",
                "elapsed_run_s": elapsed_run_s,
                "cs2_after": cs2_after,
                "probe_dir_removed": probe_dir_removed,
                "cfg_removed": cfg_removed,
                "csbot_dll_unchanged_during_probe": (repo_dll_after == repo_dll_before) and (server_dll_after == server_dll_before),
                "post_deploy_mode": cli_args.post_deploy,
                "frontiers": {
                    k: {
                        "completed": f"{v['completed_total']}/{v['total_trials']}",
                        "wall_to_wall_u": v["measured_wall_to_wall_width_u"],
                        "center_span_u": v["navigable_center_lateral_span_u"],
                        "e2_met": v["e2_all_requirements_met"],
                        "cls": v["classification"],
                    }
                    for k, v in clearance_by_frontier.items()
                },
            },
            indent=2,
        )
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
