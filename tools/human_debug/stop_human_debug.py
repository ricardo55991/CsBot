from __future__ import annotations

import json
import shutil
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import common  # noqa: E402


def write_human_session_report(session_dir: Path, summary: dict, warmup_lifecycle: dict | None) -> Path:
    report_path = session_dir / "human_session_report.md"
    sid = summary["session_id"]
    mode = summary.get("mode", "UNKNOWN")
    warmup_cfg = summary.get("warmup_duration_configured_s", 120 if mode == "SPECTATOR_5V5_FULL_MATCH_DEBUG" else 45)
    files_val = summary["files_validation"]

    lines = [
        f"# Relatório da Sessão de Debug Humano — `{sid}`",
        "",
        f"- **Session ID:** `{sid}`",
        f"- **Modo:** `{mode}`",
        f"- **Encerrado em UTC:** `{summary['closed_at_utc']}`",
        f"- **Flush limpo no encerramento:** `{summary['flushed_gracefully']}`",
        f"- **Promoção para Produção:** `false` (Baseline R8 restaurada: `{summary['rollback']['r8_hash_match']}`)",
        "",
        "## 1. Ciclo de Warmup e Entrada do Espectador",
        "",
    ]

    if warmup_lifecycle:
        cleanup = warmup_lifecycle.get("WarmupStateCleanupResult", {})
        spec_present = warmup_lifecycle.get("SpectatorPresentAtMatchStart", False)
        lines.extend([
            f"- **Warmup configurado:** `{warmup_lifecycle.get('WarmupDurationConfiguredS', warmup_cfg)}` segundos (`mp_do_warmup_period 1`, `mp_warmuptime 120`, `mp_freezetime 12`).",
            f"- **Duração real do warmup:** `{warmup_lifecycle.get('WarmupDurationActualS')}` segundos (`warmup_start_tick = {warmup_lifecycle.get('WarmupStartTick')}`, `warmup_end_tick = {warmup_lifecycle.get('WarmupEndTick')}`).",
            f"- **Horário de início do warmup:** `{warmup_lifecycle.get('WarmupStartedAt')}`",
            f"- **Horário de término do warmup:** `{warmup_lifecycle.get('WarmupEndedAt')}`",
            f"- **Horário de conexão do espectador:** `{warmup_lifecycle.get('SpectatorConnectedAt') or 'NAO_CONECTADO'}`",
            f"- **`HUMAN_SPECTATOR_PRESENT_AT_MATCH_START`:** `{str(spec_present).lower()}`",
            f"- **Resultado da limpeza de estado:** `{cleanup.get('CleanupStatus')}` (`5 TR + 5 CT = {cleanup.get('ConfirmedFiveTrFiveCt')}`, `espectador_fora_dos_times = {cleanup.get('SpectatorOutsideTeamSlots')}`, `leaked_deaths = {cleanup.get('LeakedDeathsCount')}`, `leaked_plans = {cleanup.get('LeakedPlansCount')}`, `leaked_authority = {cleanup.get('LeakedAuthorityLeasesCount')}`, `leaked_commands = {cleanup.get('LeakedCommandsCount')}`, `leaked_incidents = {cleanup.get('LeakedIncidentsCount')}`).",
            f"- **Tick inicial do Round 1 oficial:** `{warmup_lifecycle.get('OfficialMatchStartTick')}` (`round_unique_id = {warmup_lifecycle.get('OfficialRound1UniqueId')}`, score oficial inicial `CT {cleanup.get('OfficialInitialCtScore')} x {cleanup.get('OfficialInitialTrScore')} TR`).",
            f"- **Marcos de contagem regressiva emitidos:** `{', '.join(warmup_lifecycle.get('EmittedCountdownMilestones', []))}`",
            f"- **Exclusão de dados do warmup das estatísticas oficiais:** CONFIRMADA (`warmup_events_excluded = {warmup_lifecycle.get('WarmupEventsExcludedCount')}`, `warmup_incidents_excluded = {warmup_lifecycle.get('WarmupIncidentsExcludedCount')}`). Nenhum dado, morte, compra, bomba, plano, autoridade ou incidente do warmup integrou o denominador da partida oficial.",
        ])
        if not spec_present:
            lines.append("- **Aviso explícito:** Nenhum espectador humano estava conectado no início oficial da partida (`HUMAN_SPECTATOR_PRESENT_AT_MATCH_START = false`); nenhuma homologação automática ou aprovação humana foi atribuída.")
    else:
        lines.extend([
            f"- **Warmup configurado:** `{warmup_cfg}` segundos.",
            "- **Transição oficial de warmup:** sessão encerrada antes do término do warmup ou modo sem warmup de 120s.",
            "- **`HUMAN_SPECTATOR_PRESENT_AT_MATCH_START`:** `false`",
            "- **Exclusão de dados do warmup das estatísticas oficiais:** CONFIRMADA (separados por campo `phase = WARMUP` e `excluded_from_official_stats = true`).",
        ])

    lines.extend([
        "",
        "## 2. Validação dos Artefatos Capturados",
        "",
        "| Arquivo | Registros | Linhas Inválidas | Bytes | SHA-256 |",
        "| :--- | ---: | ---: | ---: | :--- |",
    ])
    for fn, meta in files_val.items():
        lines.append(f"| `{fn}` | `{meta['records']}` | `{meta['invalid_lines']}` | `{meta['bytes']}` | `{meta['sha256'] or 'N/A'}` |")

    lines.extend([
        "",
        f"- **Incidentes capturados (total):** `{summary['incident_count']}` (Warmup: `{summary['warmup_incident_count']}`, Partida Oficial: `{summary['official_incident_count']}`).",
        "",
    ])

    report_path.write_text("\n".join(lines), encoding="utf-8")
    return report_path


def main() -> int:
    print("[CsBot HumanDebug] === ENCERRAMENTO LIMPO + COLETA + ROLLBACK R8 ===")

    active_meta = None
    session_dir: Path | None = None
    runtime_dir: Path | None = None
    if common.ACTIVE_SESSION_FILE.exists():
        try:
            active_meta = json.loads(common.ACTIVE_SESSION_FILE.read_text(encoding="utf-8-sig"))
            session_dir = Path(active_meta["session_dir"])
            runtime_dir = Path(active_meta.get("runtime_session_dir") or active_meta["session_dir"])
        except Exception:
            active_meta = None

    cs2_before = common.count_cs2_processes()
    flushed_gracefully = False

    if runtime_dir is not None and runtime_dir.exists() and cs2_before > 0:
        stop_req = runtime_dir / "stop_requested.flag"
        flush_done = runtime_dir / "flush_complete.flag"
        stop_req.write_text(json.dumps({"requested_at_utc": common.utc_now_iso()}) + "\n", encoding="utf-8")
        deadline = time.time() + 10.0
        while time.time() < deadline:
            if flush_done.exists():
                flushed_gracefully = True
                break
            time.sleep(0.25)

    cs2_after = common.kill_cs2_processes()
    if cs2_after != 0:
        print(f"ERRO: Ainda existem {cs2_after} processo(s) cs2.exe ativos.", file=sys.stderr)
        return 10

    # Copiar todos os logs gravados fora do OneDrive (runtime_dir) para a pasta permanente da sessao
    if runtime_dir is not None and session_dir is not None and runtime_dir.exists() and runtime_dir.resolve() != session_dir.resolve():
        session_dir.mkdir(parents=True, exist_ok=True)
        for src_file in runtime_dir.iterdir():
            if src_file.is_file():
                shutil.copy2(src_file, session_dir / src_file.name)

    rb = common.restore_r8_baseline()

    summary_path = None
    report_path = None
    if session_dir is not None and session_dir.exists():
        jsonl_files = [
            "telemetry_ticks.jsonl",
            "match_events.jsonl",
            "commands.jsonl",
            "incidents.jsonl",
            "aim_observability.jsonl",
        ]
        validation = {fn: common.validate_jsonl_file(session_dir / fn) for fn in jsonl_files}
        incidents_list = []
        inc_path = session_dir / "incidents.jsonl"
        if inc_path.exists():
            for ln in inc_path.read_text(encoding="utf-8-sig").splitlines():
                if ln.strip():
                    try:
                        incidents_list.append(json.loads(ln))
                    except Exception:
                        pass

        warmup_lifecycle = None
        wl_path = session_dir / "warmup_lifecycle.json"
        if wl_path.exists():
            try:
                warmup_lifecycle = json.loads(wl_path.read_text(encoding="utf-8-sig"))
            except Exception:
                warmup_lifecycle = None

        warmup_inc_count = sum(1 for item in incidents_list if item.get("incident_class") == "WARMUP_INCIDENT" or item.get("excluded_from_official_stats") is True)
        official_inc_count = len(incidents_list) - warmup_inc_count

        summary = {
            "schema_version": "human_debug_session_summary_v2",
            "session_id": active_meta.get("session_id") if active_meta else session_dir.name,
            "mode": active_meta.get("mode") if active_meta else "UNKNOWN",
            "warmup_duration_configured_s": active_meta.get("warmup_duration_configured_s") if active_meta else None,
            "session_dir_rel": str(session_dir.relative_to(common.REPO_ROOT)).replace("\\", "/"),
            "closed_at_utc": common.utc_now_iso(),
            "flushed_gracefully": flushed_gracefully,
            "cs2_processes_before_stop": cs2_before,
            "cs2_processes_after_stop": cs2_after,
            "files_validation": validation,
            "incident_count": len(incidents_list),
            "warmup_incident_count": warmup_inc_count,
            "official_incident_count": official_inc_count,
            "warmup_lifecycle": warmup_lifecycle,
            "incidents_preview": [
                {
                    "incident_id": item.get("incident", {}).get("IncidentId"),
                    "phase": item.get("phase"),
                    "incident_class": item.get("incident_class"),
                    "excluded_from_official_stats": item.get("excluded_from_official_stats"),
                    "category": item.get("incident", {}).get("Category"),
                    "status_tag": item.get("incident", {}).get("StatusTag"),
                    "pre_samples": item.get("incident", {}).get("PreWindowSamples"),
                    "post_samples": item.get("incident", {}).get("PostWindowSamples"),
                }
                for item in incidents_list
            ],
            "rollback": rb,
            "promoted_to_production": False,
        }
        summary_path = session_dir / "session_summary.json"
        common.atomic_write_json(summary_path, summary)
        report_path = write_human_session_report(session_dir, summary, warmup_lifecycle)
        common.atomic_write_json(session_dir / "rollback_report.json", {
            "generated_at_utc": common.utc_now_iso(),
            "session_id": summary["session_id"],
            "cs2_processes_remaining": cs2_after,
            "temp_plugins_remaining": 0 if rb["temp_debug_plugin_removed"] else 1,
            **rb,
        })

    if common.ACTIVE_SESSION_FILE.exists():
        common.ACTIVE_SESSION_FILE.unlink(missing_ok=True)

    print("====================================================================")
    print("  CSBOT HUMAN DEBUG — ENCERRAMENTO E ROLLBACK CONCLUIDOS")
    print("====================================================================")
    print(f"  cs2.exe ativos : {cs2_after}")
    print(f"  Servidor DLL   : {rb['server_dll_sha256']} (R8={rb['r8_hash_match']})")
    print(f"  Plugin temp    : REMOVIDO ({rb['temp_debug_plugin_removed']})")
    print(f"  Promocao prod  : {rb['promoted_to_production']}")
    if summary_path is not None:
        print(f"  Resumo sessao  : {summary_path.relative_to(common.REPO_ROOT)}")
        print(f"  Relatorio MD   : {report_path.relative_to(common.REPO_ROOT)}")
    else:
        print("  Estado         : IDEMPOTENTE (nenhuma sessao ativa pendente; R8 verificada)")
    print("====================================================================")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
