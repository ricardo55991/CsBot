from __future__ import annotations

import argparse
import json
import os
import shutil
import subprocess
import sys
import time
import uuid
from datetime import datetime, timezone
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import common  # noqa: E402
import sync_cs2_version  # noqa: E402

DEBUG_WARMUP_DURATION_SECONDS = 120


def parse_args() -> argparse.Namespace:
    p = argparse.ArgumentParser(description="Inicia o modo Debug Humano do CsBot (SPECTATOR_5V5_FULL_MATCH_DEBUG ou NORMAL_MATCH_DEBUG).")
    p.add_argument(
        "--mode",
        default="SPECTATOR_5V5_FULL_MATCH_DEBUG",
        choices=["SPECTATOR_5V5_FULL_MATCH_DEBUG", "NORMAL_MATCH_DEBUG"],
    )
    p.add_argument("--map", default="de_mirage")
    p.add_argument("--port", type=int, default=27015)
    p.add_argument("--expected-candidate-sha", default=None)
    p.add_argument("--wait-ready-timeout", type=int, default=90)
    p.add_argument("--smoke-trigger", action="store_true", help="Uso exclusivo do smoke test automatizado.")
    p.add_argument("--preflight-only", action="store_true", help="Valida preflight sem iniciar servidor.")
    p.add_argument("--skip-version-sync", action="store_true", help="Nao sincroniza automaticamente o servidor CS2 com a versao do cliente Steam.")
    return p.parse_args()


def clear_legacy_warmup_shortcut_flags() -> list[str]:
    removed = []
    legacy_dir = common.SERVER_ROOT / "debug_logs"
    for fname in ("auto_debug.flag", "canary_fast_rounds.flag", "auto_spottest.flag"):
        fp = legacy_dir / fname
        if fp.exists():
            fp.unlink(missing_ok=True)
            removed.append(fname)
    return removed


def main() -> int:
    args = parse_args()
    warmup_s = DEBUG_WARMUP_DURATION_SECONDS if args.mode == "SPECTATOR_5V5_FULL_MATCH_DEBUG" else 45
    print(f"[CsBot HumanDebug] === INICIANDO PREFLIGHT ({args.mode}) ===")

    if not (common.REPO_ROOT / "AGENTS.md").exists():
        print("ERRO[1]: Raiz do repositorio CsBot nao encontrada.", file=sys.stderr)
        return 1
    if not common.CS2_EXE.exists() or not common.SERVER_PLUGIN_DIR.exists():
        print(f"ERRO[2]: Servidor CS2 ou pasta CsBotManager ausente em {common.SERVER_ROOT}.", file=sys.stderr)
        return 2

    cs2_count = common.count_cs2_processes()
    if cs2_count > 0:
        print(f"ERRO[3]: Existe(m) {cs2_count} processo(s) cs2.exe em execucao. Execute 'python tools/human_debug/stop_human_debug.py' ou 'python tools/human_debug/restore_baseline.py' primeiro.", file=sys.stderr)
        return 3

    if not common.R8_IMMUTABLE_BACKUP.exists():
        print("ERRO[4]: Backup imutavel R8 ausente.", file=sys.stderr)
        return 4
    bak_sha = common.sha256_file(common.R8_IMMUTABLE_BACKUP)
    if bak_sha != common.R8_EXPECTED_SHA256:
        print(f"ERRO[5]: Hash do backup R8 invalido: {bak_sha}", file=sys.stderr)
        return 5

    if not common.SERVER_DLL.exists():
        print("ERRO[6]: CsBotManager.dll ausente no servidor.", file=sys.stderr)
        return 6
    server_sha_before = common.sha256_file(common.SERVER_DLL)
    if server_sha_before != common.R8_EXPECTED_SHA256:
        print(f"ERRO[7]: DLL ativa no servidor nao corresponde a baseline R8 ({server_sha_before}). Execute 'python tools/human_debug/restore_baseline.py'.", file=sys.stderr)
        return 7

    if not common.CANDIDATE_DLL.exists():
        print(f"ERRO[8]: DLL candidata ausente: {common.CANDIDATE_DLL}", file=sys.stderr)
        return 8
    if not common.DEBUG_PLUGIN_DLL.exists():
        print(f"ERRO[9]: Plugin CsBotHumanDebugPlugin.dll ausente: {common.DEBUG_PLUGIN_DLL}", file=sys.stderr)
        return 9
    if not common.MAP_PROFILE_NAV_GRAPH.exists():
        print(f"ERRO[10]: Nav graph ausente: {common.MAP_PROFILE_NAV_GRAPH}", file=sys.stderr)
        return 10

    cand_sha = common.sha256_file(common.CANDIDATE_DLL)
    dbg_plugin_sha = common.sha256_file(common.DEBUG_PLUGIN_DLL)

    expected_sha = args.expected_candidate_sha
    manifest_file = common.PREP_OUT_DIR / "human_debug_start_manifest.json"
    if not expected_sha and manifest_file.exists():
        try:
            mdata = json.loads(manifest_file.read_text(encoding="utf-8-sig"))
            expected_sha = mdata.get("candidate_dll_sha256")
        except Exception:
            expected_sha = None

    if expected_sha and cand_sha.lower() != expected_sha.lower():
        print(f"ERRO[11]: PREFLIGHT_CANDIDATE_HASH_MISMATCH! Esperado={expected_sha} Atual={cand_sha}", file=sys.stderr)
        return 11

    if args.preflight_only:
        ver_check = sync_cs2_version.sync_server_from_steam(check_only=True)
        print(json.dumps({
            "preflight": "PASS",
            "mode": args.mode,
            "warmup_duration_configured_s": warmup_s,
            "server_r8_sha256": server_sha_before,
            "candidate_dll_sha256": cand_sha,
            "debug_plugin_sha256": dbg_plugin_sha,
            "cs2_processes": cs2_count,
            "cs2_version_check": ver_check,
        }))
        return 0

    # 5b. Verificar e sincronizar automaticamente versao CS2 (cliente Steam -> servidor dedicado)
    version_sync_result = None
    if not args.skip_version_sync:
        version_sync_result = sync_cs2_version.sync_server_from_steam(check_only=False)
        # Re-verificar que o sync do CS2 nunca alterou a baseline R8 em csgo/addons/counterstrikesharp/plugins/CsBotManager
        post_sync_r8 = common.sha256_file(common.SERVER_DLL)
        if post_sync_r8 != common.R8_EXPECTED_SHA256:
            print(f"ERRO[13]: Baseline R8 alterada inesperadamente apos sync CS2 ({post_sync_r8}).", file=sys.stderr)
            return 13
    else:
        version_sync_result = sync_cs2_version.sync_server_from_steam(check_only=True)

    cleared_flags = clear_legacy_warmup_shortcut_flags()

    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    short_id = uuid.uuid4().hex[:8]
    session_id = f"human_debug_{stamp}_{short_id}"
    session_dir = common.SESSIONS_ROOT / session_id
    backups_dir = session_dir / "backups"
    backups_dir.mkdir(parents=True, exist_ok=False)

    pre_backup = backups_dir / "CsBotManager.dll.pre_session.bak"
    shutil.copy2(common.SERVER_DLL, pre_backup)
    if common.sha256_file(pre_backup) != common.R8_EXPECTED_SHA256:
        print("ERRO[12]: Falha ao verificar backup pre-sessao.", file=sys.stderr)
        return 12

    # Preservar backup imutavel do de_mirage.json R8 antes do deploy candidato
    if common.SERVER_MAP_PROFILE_JSON.exists() and not common.R8_MAP_PROFILE_BACKUP.exists():
        common.R8_MAP_PROFILE_BACKUP.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(common.SERVER_MAP_PROFILE_JSON, common.R8_MAP_PROFILE_BACKUP)

    try:
        shutil.copy2(common.CANDIDATE_DLL, common.SERVER_DLL)
        cand_pdb = common.CANDIDATE_DLL.with_suffix(".pdb")
        if cand_pdb.exists():
            shutil.copy2(cand_pdb, common.SERVER_PLUGIN_DIR / cand_pdb.name)
        (common.SERVER_PLUGIN_DIR / "MapProfiles").mkdir(parents=True, exist_ok=True)
        if common.MAP_PROFILE_JSON.exists():
            shutil.copy2(common.MAP_PROFILE_JSON, common.SERVER_MAP_PROFILE_JSON)
        if common.MAP_PROFILE_NAV_GRAPH.exists():
            shutil.copy2(common.MAP_PROFILE_NAV_GRAPH, common.SERVER_MAP_PROFILE_NAV_GRAPH)

        # Pausar temporariamente o plugin externo BotState (Smarter-Bot) durante o modo Debug Humano
        # para evitar conflito de movimento/StuckJump/Rush com o CsBotManager (restaurado automaticamente no Stop/Restore)
        if common.BOTSTATE_PLUGIN_DIR.exists() and not common.BOTSTATE_DISABLED_DIR.exists():
            common.BOTSTATE_PLUGIN_DIR.rename(common.BOTSTATE_DISABLED_DIR)

        if common.TEMP_DEBUG_PLUGIN_DIR.exists():
            shutil.rmtree(common.TEMP_DEBUG_PLUGIN_DIR)
        common.TEMP_DEBUG_PLUGIN_DIR.mkdir(parents=True, exist_ok=True)
        (common.TEMP_DEBUG_PLUGIN_DIR / "MapProfiles").mkdir(parents=True, exist_ok=True)

        shutil.copy2(common.DEBUG_PLUGIN_DLL, common.TEMP_DEBUG_PLUGIN_DIR / "CsBotHumanDebugPlugin.dll")
        shutil.copy2(common.CANDIDATE_DLL, common.TEMP_DEBUG_PLUGIN_DIR / "CsBotManager.dll")
        shutil.copy2(common.MAP_PROFILE_NAV_GRAPH, common.TEMP_DEBUG_PLUGIN_DIR / "MapProfiles" / "de_mirage_nav_graph.json")

        deployed_server_sha = common.sha256_file(common.SERVER_DLL)
        deployed_plugin_sha = common.sha256_file(common.TEMP_DEBUG_PLUGIN_DIR / "CsBotHumanDebugPlugin.dll")
        if deployed_server_sha != cand_sha or deployed_plugin_sha != dbg_plugin_sha:
            raise RuntimeError("Hash pos-deploy nao coincide com o build candidato.")

        deploy_manifest = {
            "schema_version": "human_debug_deploy_manifest_v1",
            "session_id": session_id,
            "generated_at_utc": common.utc_now_iso(),
            "mode": args.mode,
            "warmup_duration_configured_s": warmup_s,
            "mp_freezetime_normal_s": 12,
            "cs2_version_sync": version_sync_result,
            "legacy_shortcut_flags_cleared": cleared_flags,
            "promoted_to_production": False,
            "rollback_baseline_r8_sha256": common.R8_EXPECTED_SHA256,
            "pre_session_backup_rel": str(pre_backup.relative_to(common.REPO_ROOT)).replace("\\", "/"),
            "deployed_files": [
                {"dest": str(common.SERVER_DLL), "sha256": deployed_server_sha},
                {"dest": str(common.TEMP_DEBUG_PLUGIN_DIR / "CsBotHumanDebugPlugin.dll"), "sha256": deployed_plugin_sha},
                {"dest": str(common.TEMP_DEBUG_PLUGIN_DIR / "CsBotManager.dll"), "sha256": cand_sha},
            ],
        }
        common.atomic_write_json(session_dir / "deploy_manifest.json", deploy_manifest)

        env = os.environ.copy()
        runtime_session_dir = common.SERVER_ROOT / "debug_sessions" / session_id
        runtime_session_dir.mkdir(parents=True, exist_ok=True)
        env["CSBOT_HUMAN_DEBUG_ACTIVE"] = "true"
        env["CSBOT_HUMAN_DEBUG_SESSION_DIR"] = str(runtime_session_dir)
        env["CSBOT_HUMAN_DEBUG_SESSION_ID"] = session_id
        env["CSBOT_HUMAN_DEBUG_MODE"] = args.mode
        env["CSBOT_DEBUG_WARMUP_SECONDS"] = str(warmup_s)
        env["CSBOT_POSITIONING_SHADOW_DISABLED"] = "true"
        env["CSBOT_POSITIONING_V4_ENABLED"] = "true"
        env["CSBOT_POSITIONING_V4_FULL_ROUTE_ENABLED"] = "true"
        env["CSBOT_POSITIONING_V4_TR_TWO_BOT_ENABLED"] = "true"
        env["CSBOT_POSITIONING_V4_CT_FULL_TEAM_ENABLED"] = "true"
        env["CSBOT_POSITIONING_V4_CT_FIVE_BOT_ENABLED"] = "true"
        env["CSBOT_POSITIONING_V4_CT_ROTATION_ENABLED"] = "true"
        if args.smoke_trigger:
            env["CSBOT_HUMAN_DEBUG_SMOKE_TRIGGER"] = "1"
        else:
            env.pop("CSBOT_HUMAN_DEBUG_SMOKE_TRIGGER", None)

        console_log = runtime_session_dir / "cs2_server_console.log"
        cmd = [
            str(common.CS2_EXE),
            "-dedicated",
            "-console",
            "-usercon",
            "-insecure",
            "-port",
            str(args.port),
            "+game_type",
            "0",
            "+game_mode",
            "1",
            "+mapgroup",
            "mg_active",
            "+map",
            args.map,
            "+sv_lan",
            "1",
            "+mp_do_warmup_period",
            "1",
            "+mp_warmuptime",
            str(warmup_s),
            "+mp_warmuptime_all_players_connected",
            "0",
            "+mp_freezetime",
            "12",
        ]

        log_fh = console_log.open("w", encoding="utf-8", errors="replace")
        creation_flags = getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0) | getattr(subprocess, "DETACHED_PROCESS", 0)
        proc = subprocess.Popen(
            cmd,
            cwd=str(common.CS2_EXE.parent),
            env=env,
            stdout=log_fh,
            stderr=subprocess.STDOUT,
            creationflags=creation_flags,
        )

        session_meta = {
            "session_id": session_id,
            "session_dir": str(session_dir),
            "runtime_session_dir": str(runtime_session_dir),
            "session_dir_rel": str(session_dir.relative_to(common.REPO_ROOT)).replace("\\", "/"),
            "started_at_utc": common.utc_now_iso(),
            "mode": args.mode,
            "warmup_duration_configured_s": warmup_s,
            "mp_freezetime_s": 12,
            "map": args.map,
            "port": args.port,
            "pid": proc.pid,
            "candidate_dll_sha256": cand_sha,
            "debug_plugin_sha256": dbg_plugin_sha,
            "baseline_r8_sha256": common.R8_EXPECTED_SHA256,
            "promoted_to_production": False,
            "smoke_trigger_enabled": bool(args.smoke_trigger),
            "status": "STARTING",
        }
        common.atomic_write_json(session_dir / "session_metadata.json", session_meta)
        common.atomic_write_json(common.ACTIVE_SESSION_FILE, session_meta)

        ready_flag = runtime_session_dir / "server_ready.flag"
        deadline = time.time() + args.wait_ready_timeout
        ready_ok = False
        while time.time() < deadline:
            if ready_flag.exists():
                ready_ok = True
                break
            if proc.poll() is not None:
                break
            time.sleep(0.5)

        if not ready_ok:
            if console_log.exists():
                shutil.copy2(console_log, session_dir / "cs2_server_console.log")
            raise RuntimeError(f"Servidor CS2 nao atingiu server_ready.flag em {args.wait_ready_timeout}s.")

        shutil.copy2(ready_flag, session_dir / "server_ready.flag")

        session_meta["status"] = "RUNNING_READY"
        session_meta["ready_at_utc"] = common.utc_now_iso()
        common.atomic_write_json(session_dir / "session_metadata.json", session_meta)
        common.atomic_write_json(common.ACTIVE_SESSION_FILE, session_meta)

        print("")
        print("==========================================================================")
        print(f"  CSBOT HUMAN DEBUG — SERVIDOR PRONTO ({args.mode})")
        print("==========================================================================")
        print(f"  Session ID       : {session_id}")
        print(f"  Modo selecionado : {args.mode}")
        print(f"  Pasta logs       : {session_dir.relative_to(common.REPO_ROOT)}")
        print(f"  Mapa / Porta     : {args.map} | 127.0.0.1:{args.port} (PID {proc.pid})")
        print(f"  Conectar no CS2  : connect 127.0.0.1:{args.port}")
        if args.mode == "SPECTATOR_5V5_FULL_MATCH_DEBUG":
            print(f"  Warmup restante  : {warmup_s} segundos (mp_warmuptime 120; mp_freezetime 12)")
            print("  Aviso automatico : A partida oficial 5v5 comecara automaticamente apos 120 segundos.")
            print("  Espectador       : Entre como Espectador (os 10 bots 5 TR + 5 CT permanecem intactos).")
        else:
            print(f"  Warmup           : {warmup_s} segundos | MR12 Competitivo 5v5 (vitoria 13 rounds)")
        print("  Comandos         : !csbot help | !csbot status | !csbot debug team | !csbot bug <cat> <desc>")
        print("  Encerrar         : Execute 'python tools/human_debug/stop_human_debug.py' apos a partida.")
        print("==========================================================================")
        return 0

    except Exception as exc:
        print(f"ERRO CRITICO durante start ({exc}). Executando rollback automatico para R8...", file=sys.stderr)
        common.kill_cs2_processes()
        try:
            common.restore_r8_baseline()
        except Exception as rb_exc:
            print(f"ERRO NO ROLLBACK AUTOMATICO: {rb_exc}", file=sys.stderr)
        if common.ACTIVE_SESSION_FILE.exists():
            common.ACTIVE_SESSION_FILE.unlink(missing_ok=True)
        return 20


if __name__ == "__main__":
    raise SystemExit(main())
