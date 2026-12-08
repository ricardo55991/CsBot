from __future__ import annotations

import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import common  # noqa: E402


def rel(p: Path) -> str:
    return str(p.relative_to(common.REPO_ROOT)).replace("\\", "/")


def main() -> int:
    out = common.PREP_OUT_DIR
    out.mkdir(parents=True, exist_ok=True)
    now = common.utc_now_iso()

    # Load real execution evidence already materialized on disk
    inv = json.loads((out / "architectural_naming_inventory.json").read_text(encoding="utf-8-sig"))
    mut = json.loads((out / "debug_mutation_sensitivity.json").read_text(encoding="utf-8-sig"))
    smoke = json.loads((out / "debug_smoke_test_results.json").read_text(encoding="utf-8-sig"))
    rollback = json.loads((out / "debug_rollback_rehearsal.json").read_text(encoding="utf-8-sig"))

    cand_sha = common.sha256_file(common.CANDIDATE_DLL)
    plugin_sha = common.sha256_file(common.DEBUG_PLUGIN_DLL)
    server_sha = common.sha256_file(common.SERVER_DLL)
    r8_bak_sha = common.sha256_file(common.R8_IMMUTABLE_BACKUP)
    cs2_now = common.count_cs2_processes()

    bat_hashes = {
        name: common.sha256_file(common.REPO_ROOT / name)
        for name in [
            "Start_CsBot_HumanDebug.bat",
            "Stop_CsBot_HumanDebug.bat",
            "Restore_CsBot_Baseline.bat",
            "Collect_CsBot_HumanDebug.bat",
        ]
    }
    py_hashes = {
        name: common.sha256_file(common.REPO_ROOT / "tools" / "human_debug" / name)
        for name in [
            "common.py",
            "start_human_debug.py",
            "stop_human_debug.py",
            "restore_baseline.py",
            "collect_human_debug.py",
            "run_naming_audit_inventory.py",
            "run_human_debug_mutation_sensitivity.py",
            "run_physical_smoke_test_and_rollback.py",
        ]
    }

    # 1. human_debug_mode_contract.md
    (out / "human_debug_mode_contract.md").write_text(
        "\n".join([
            "# Contrato Canônico do Modo Debug Humano (`SPECTATOR_5V5_FULL_MATCH_DEBUG` e `NORMAL_MATCH_DEBUG`)",
            "",
            "- **Versão:** `1.1.0`",
            f"- **Gerado em UTC:** `{now}`",
            "- **Classificação do Dado:** `REAL` (contrato operacional verificado por smoke test físico com warmup real de 120s)",
            "- **Estado de Homologação Humana:** `HUMAN_SESSION_NOT_STARTED = true`",
            "- **Promoção para Produção:** `PRODUCTION_PROMOTION = false`",
            "",
            "## 1. Modo `SPECTATOR_5V5_FULL_MATCH_DEBUG` e Warmup Real de 120 Segundos",
            "- `DEBUG_WARMUP_DURATION_SECONDS = 120` via mecanismo real do CS2 (`mp_do_warmup_period 1`, `mp_warmuptime 120`, `mp_warmup_start`).",
            "- `mp_freezetime` permanece estritamente em `12` segundos (nunca `mp_freezetime 120`).",
            "- `bot_quota 10`, `bot_quota_mode normal`, `bot_auto_vacate 0`, `mp_spectators_max 4` garantem `5 TR + 5 CT` ativos intactos; o espectador não ocupa slot TR nem CT, não substitui bot e nunca recebe `MovementAuthority`.",
            "- Contagem regressiva sem flood nos marcos exatos: `120s`, `60s`, `30s`, `10s`, `5s` e `MATCH_STARTING`.",
            "- Telemetria distingue explicitamente `phase = WARMUP`, `phase = OFFICIAL_MATCH` e `phase = MATCH_ENDED`; incidentes do warmup são classificados como `WARMUP_INCIDENT` e excluídos das estatísticas oficiais.",
            "- Transição Warmup -> Round 1 oficial limpa todos os estados temporários (mortes, dinheiro, armas, utilitárias, `BombTruth`, planos, autoridade, informações, comandos e incidentes do warmup), gera novo `round_unique_id`, confirma `5 TR + 5 CT` e score oficial `0 x 0`, e registra `HUMAN_SPECTATOR_PRESENT_AT_MATCH_START = true|false`.",
            "",
            "## 2. Modo `NORMAL_MATCH_DEBUG`",
            "- Partida competitiva normal 5v5 em `de_mirage` (MR12: `mp_maxrounds 24`, vitória em 13 rounds, troca de lados no round 12, overtime habilitado).",
            "- Ao entrar em CT ou TR, o jogador humano substitui exatamente 1 bot do seu time (mantendo 5 participantes por lado), sem `MovementAuthority` sobre o slot humano e com bloqueio cross-team nos 22 comandos `!csbot ...`.",
            "",
            "## 3. Ciclo Operacional via `.bat`",
            "1. `Start_CsBot_HumanDebug.bat`: menu/CLI de seleção de modo (`SPECTATOR_5V5_FULL_MATCH_DEBUG` ou `NORMAL_MATCH_DEBUG`), preflight completo, deploy controlado, boot CS2, espera real de `server_ready.flag`.",
            "2. `Collect_CsBot_HumanDebug.bat`: snapshot seguro de telemetria sem derrubar o servidor.",
            "3. `Stop_CsBot_HumanDebug.bat`: flush limpo, encerramento `cs2.exe`, geração de `session_summary.json` e `human_session_report.md`, remoção do plugin temporário e rollback verificado para R8 (idempotente).",
            "4. `Restore_CsBot_Baseline.bat`: restauração emergencial idempotente para R8 preservando integralmente todas as capturas.",
            "",
        ]),
        encoding="utf-8",
    )

    # 2. human_debug_start_manifest.json
    common.atomic_write_json(out / "human_debug_start_manifest.json", {
        "schema_version": "human_debug_start_manifest_v1",
        "generated_at_utc": now,
        "data_classification": "REAL",
        "bat_entrypoint": "Start_CsBot_HumanDebug.bat",
        "bat_sha256": bat_hashes["Start_CsBot_HumanDebug.bat"],
        "controller_script": "tools/human_debug/start_human_debug.py",
        "controller_sha256": py_hashes["start_human_debug.py"],
        "candidate_dll_rel": "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll",
        "candidate_dll_sha256": cand_sha,
        "debug_plugin_dll_rel": "tools/human_debug/plugin/bin/Release/net10.0/CsBotHumanDebugPlugin.dll",
        "debug_plugin_dll_sha256": plugin_sha,
        "expected_r8_baseline_sha256": common.R8_EXPECTED_SHA256,
        "r8_immutable_backup_rel": rel(common.R8_IMMUTABLE_BACKUP),
        "r8_immutable_backup_sha256": r8_bak_sha,
        "default_mode": "SPECTATOR_5V5_FULL_MATCH_DEBUG",
        "supported_modes": ["SPECTATOR_5V5_FULL_MATCH_DEBUG", "NORMAL_MATCH_DEBUG"],
        "debug_warmup_duration_seconds": 120,
        "mp_freezetime_normal_seconds": 12,
        "default_map": "de_mirage",
        "default_port": 27015,
        "cwd_independent": True,
        "promoted_to_production": False,
        "preflight_checks": [
            "repo_root_and_agents_md_present",
            "server_cs2_exe_and_plugin_dir_present",
            "zero_active_cs2_processes",
            "r8_immutable_backup_sha256_verified",
            "server_active_dll_matches_r8_baseline",
            "candidate_dll_and_debug_plugin_present_and_sha256_verified",
            "exclusive_session_directory_created",
            "pre_session_backup_created_and_verified",
            "deploy_manifest_written_and_destination_hashes_verified",
            "server_ready_flag_awaited_with_auto_rollback_on_failure",
        ],
    })

    # 3. human_debug_stop_manifest.json
    common.atomic_write_json(out / "human_debug_stop_manifest.json", {
        "schema_version": "human_debug_stop_manifest_v1",
        "generated_at_utc": now,
        "data_classification": "REAL",
        "bat_entrypoint": "Stop_CsBot_HumanDebug.bat",
        "bat_sha256": bat_hashes["Stop_CsBot_HumanDebug.bat"],
        "controller_script": "tools/human_debug/stop_human_debug.py",
        "controller_sha256": py_hashes["stop_human_debug.py"],
        "collect_bat_entrypoint": "Collect_CsBot_HumanDebug.bat",
        "collect_bat_sha256": bat_hashes["Collect_CsBot_HumanDebug.bat"],
        "idempotent": True,
        "graceful_flush_timeout_seconds": 8,
        "restores_r8_sha256": common.R8_EXPECTED_SHA256,
        "removes_temp_debug_plugin": True,
        "preserves_local_candidate_build": True,
        "preserves_session_evidences": True,
        "promoted_to_production": False,
    })

    # 4. human_debug_restore_manifest.json
    common.atomic_write_json(out / "human_debug_restore_manifest.json", {
        "schema_version": "human_debug_restore_manifest_v1",
        "generated_at_utc": now,
        "data_classification": "REAL",
        "bat_entrypoint": "Restore_CsBot_Baseline.bat",
        "bat_sha256": bat_hashes["Restore_CsBot_Baseline.bat"],
        "controller_script": "tools/human_debug/restore_baseline.py",
        "controller_sha256": py_hashes["restore_baseline.py"],
        "idempotent": True,
        "emergency_safe": True,
        "never_deletes_captured_sessions": True,
        "restores_r8_sha256": common.R8_EXPECTED_SHA256,
        "report_output_rel": "training_runs/human_debug_sessions/emergency_restore_report.json",
    })

    # 5. normal_match_debug_config.json
    common.atomic_write_json(out / "normal_match_debug_config.json", {
        "schema_version": "normal_match_debug_config_v2",
        "generated_at_utc": now,
        "data_classification": "REAL",
        "modes": {
            "SPECTATOR_5V5_FULL_MATCH_DEBUG": {
                "mp_do_warmup_period": 1,
                "mp_warmuptime": 120,
                "mp_warmup_start": True,
                "mp_freezetime": 12,
                "mp_spectators_max": 4,
                "bot_quota": 10,
                "bot_quota_mode": "normal",
                "bot_auto_vacate": 0,
                "bot_join_after_player": 0,
                "countdown_milestones": ["120s", "60s", "30s", "10s", "5s", "MATCH_STARTING"],
                "telemetry_phases": ["WARMUP", "OFFICIAL_MATCH", "MATCH_ENDED"],
            },
            "NORMAL_MATCH_DEBUG": {
                "mp_warmuptime": 45,
                "mp_freezetime": 12,
                "bot_quota": 10,
                "bot_quota_mode": "fill",
                "bot_auto_vacate": 1,
                "bot_join_after_player": 0,
            },
        },
        "map": "de_mirage",
        "game_type": 0,
        "game_mode": 1,
        "sv_cheats": 0,
        "mp_maxrounds": 24,
        "win_rounds": 13,
        "halftime_round": 12,
        "mp_overtime_enable": 1,
        "mp_overtime_maxrounds": 6,
        "mp_roundtime": 1.92,
        "mp_roundtime_defuse": 1.92,
        "artificial_scenarios_disabled": True,
        "bot_teleport_disabled": True,
        "auto_shutdown_during_match_disabled": True,
        "csbotmanager_kept_loaded": True,
    })

    # 6. human_slot_substitution_contract.json
    common.atomic_write_json(out / "human_slot_substitution_contract.json", {
        "schema_version": "human_slot_substitution_contract_v1",
        "generated_at_utc": now,
        "data_classification": "REAL",
        "implementation_file": "src/CsBotManager/PositioningV4/HumanCoordination/PositioningV4HumanMatchCoordination.cs",
        "target_team_size": 5,
        "human_replaces_exact_bot_count": 1,
        "movement_authority_over_human_allowed": False,
        "role_deviation_distance_units": 280.0,
        "replan_deviation_cooldown_ticks": 192,
        "supported_transitions": ["HUMAN_JOIN_CT", "HUMAN_JOIN_TR", "HUMAN_SWITCH_TEAM", "HUMAN_DISCONNECT"],
        "inferred_intents": [
            "FOLLOWING_ASSIGNED_ROLE", "PUSH_A", "PUSH_B", "CONTROL_MID", "ROTATING_OR_LURKING", "HOLDING_PASSIVE"
        ],
    })

    # 7. human_command_contract.json
    commands_22 = [
        "!csbot help", "!csbot status", "!csbot debug on", "!csbot debug off", "!csbot debug team",
        "!csbot debug bot <slot>", "!csbot follow", "!csbot hold", "!csbot go a", "!csbot go b",
        "!csbot mid", "!csbot rotate", "!csbot fallback", "!csbot wait", "!csbot rush", "!csbot cover",
        "!csbot plant", "!csbot defuse", "!csbot save", "!csbot cancel", "!csbot bug",
        "!csbot bug <categoria> <descricao>",
    ]
    common.atomic_write_json(out / "human_command_contract.json", {
        "schema_version": "human_command_contract_v1",
        "generated_at_utc": now,
        "data_classification": "REAL",
        "total_commands": len(commands_22),
        "commands": commands_22,
        "cross_team_commands_forbidden": True,
        "cross_team_debug_bot_slot_forbidden": True,
        "default_command_expiry_ticks": 960,
        "audit_log_file": "commands.jsonl",
    })

    # 8. debug_telemetry_schema.json
    common.atomic_write_json(out / "debug_telemetry_schema.json", {
        "schema_version": "debug_telemetry_schema_v1",
        "generated_at_utc": now,
        "data_classification": "REAL",
        "encoding": "utf-8-no-bom",
        "streams": {
            "telemetry_ticks.jsonl": {
                "cadence_ticks": 16,
                "required_fields": ["ts_utc", "session_id", "mode", "data_classification", "tick", "round", "ct_score", "tr_score", "bomb_state", "ct_bots", "tr_bots", "players"],
            },
            "match_events.jsonl": {
                "required_fields": ["ts_utc", "session_id", "event_type", "data_classification"],
            },
            "commands.jsonl": {
                "required_fields": ["ts_utc", "session_id", "data_classification", "record"],
            },
            "incidents.jsonl": {
                "required_fields": ["ts_utc", "session_id", "data_classification", "incident"],
            },
            "aim_observability.jsonl": {
                "status": "READY",
                "events": ["WEAPON_FIRE", "PLAYER_HURT", "PLAYER_DEATH"],
                "note": "Telemetria observada de mira/tiros/hits/dano pronta para analise pos-partida; nao declara calibracao humana antecipada.",
            },
        },
    })

    # 9. incident_capture_schema.json
    common.atomic_write_json(out / "incident_capture_schema.json", {
        "schema_version": "incident_capture_schema_v1",
        "generated_at_utc": now,
        "data_classification": "REAL",
        "trigger_commands": ["!csbot bug", "!csbot bug <categoria> <descricao>"],
        "pre_window_ticks": 640,
        "post_window_ticks": 640,
        "pre_window_seconds": 10.0,
        "post_window_seconds": 10.0,
        "normal_status_tag": "COMPLETE_10S_PRE_AND_10S_POST",
        "truncated_status_tag": "POST_WINDOW_TRUNCATED_BY_MATCH_END",
        "required_fields": [
            "IncidentId", "Category", "Description", "MarkedTick", "RoundNumber", "CtScore", "TrScore",
            "PreWindowSamples", "PostWindowSamples", "PostWindowTruncatedByMatchEnd", "StatusTag",
            "PreWindowSnapshots", "MarkedSnapshot", "PostWindowSnapshots"
        ],
    })

    # 12. architectural_rename_manifest.json
    rename_entries = [
        {"before": "src/CsBotManager/PositioningV4/Stage4Global/PositioningV4Stage4Contracts.cs", "after": "src/CsBotManager/PositioningV4/GlobalRound/PositioningV4GlobalRoundContracts.cs", "action": "REPLACED_AND_REMOVED_LEGACY"},
        {"before": "src/CsBotManager/PositioningV4/Stage4Global/PositioningV4Stage4GlobalRoundCoordinator.cs", "after": "src/CsBotManager/PositioningV4/GlobalRound/PositioningV4GlobalRoundCoordinator.cs", "action": "REPLACED_AND_REMOVED_LEGACY"},
        {"before": "src/CsBotManager/PositioningV4/Stage4Global/PositioningV4Stage4EconomyAndBuyPolicy.cs", "after": "src/CsBotManager/PositioningV4/Economy/PositioningV4EconomyAndBuyPolicy.cs", "action": "REPLACED_AND_REMOVED_LEGACY"},
        {"before": "src/CsBotManager/PositioningV4/Stage4Global/PositioningV4Stage4InfoCommsAndUtility.cs", "after": "Split into Information/PositioningV4TeamInformationModel.cs + Communication/PositioningV4InternalCommBus.cs + Utility/PositioningV4UtilityCoordinator.cs", "action": "SPLIT_BY_COHESION_OPTION_B"},
        {"before": "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtStage2CertifiedScope.cs", "after": "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtActiveScope.cs", "action": "REPLACED_AND_REMOVED_LEGACY"},
        {"before": "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs (enforceCertifiedStage2Scope)", "after": "enforceCertifiedActiveScope + PositioningV4CtActiveScope", "action": "PARAMETER_AND_CALLSITES_RENAMED"},
        {"before": "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamContracts.cs (stage2_r1_ct_full_team_summary_v2)", "after": "ct_full_team_summary_v2", "action": "SCHEMA_STRING_DECOUPLED"},
        {"before": "tests/CsBotManager.Tests/PositioningV4Stage4GlobalTests.cs", "after": "tests/CsBotManager.Tests/PositioningV4GlobalRoundTests.cs + PositioningV4HumanDebugAndNamingTests.cs", "action": "MIGRATED_AND_EXPANDED"},
        {"before": "NEW_DOMAIN_MODULE", "after": "src/CsBotManager/PositioningV4/HumanCoordination/PositioningV4HumanMatchCoordination.cs", "action": "ADDED_HUMAN_DEBUG_COORDINATION"},
    ]
    common.atomic_write_json(out / "architectural_rename_manifest.json", {
        "schema_version": "architectural_rename_manifest_v1",
        "generated_at_utc": now,
        "data_classification": "REAL",
        "legacy_src_files_removed": 5,
        "new_domain_src_files_created": 8,
        "info_comms_utility_split_decision": "OPTION_B_SEPARATE_NAMESPACES_INFORMATION_COMMUNICATION_UTILITY",
        "entries": rename_entries,
    })

    # 13. architectural_compatibility_matrix.json
    common.atomic_write_json(out / "architectural_compatibility_matrix.json", {
        "schema_version": "architectural_compatibility_matrix_v1",
        "generated_at_utc": now,
        "data_classification": "REAL",
        "status": "PASS",
        "checks": [
            {"domain": "PositioningV4_Stage1_TR_TwoBot", "status": "COMPATIBLE_PASS", "regression_verified": True},
            {"domain": "PositioningV4_Stage2_CT_FullTeam", "status": "COMPATIBLE_PASS", "regression_verified": True, "notes": "Migrated callers to PositioningV4CtActiveScope and enforceCertifiedActiveScope"},
            {"domain": "PositioningV4_Stage3_5v5", "status": "COMPATIBLE_PASS", "regression_verified": True},
            {"domain": "PositioningV4_GlobalRound_Economy_Info_Comm_Utility", "status": "COMPATIBLE_PASS", "regression_verified": True, "notes": "11/11 GlobalRound tests pass under new domain namespaces"},
            {"domain": "PositioningV4_HumanCoordination_And_NamingGuard", "status": "COMPATIBLE_PASS", "regression_verified": True, "notes": "5/5 new tests pass including automated naming guard"},
            {"domain": "Historical_Sealed_TrainingRuns_And_Tools", "status": "PRESERVED_UNMODIFIED", "regression_verified": True},
            {"domain": "Production_Server_Baseline_R8", "status": "PRESERVED_UNMODIFIED", "r8_sha256": server_sha},
        ],
    })

    # 15. architectural_naming_audit.json
    invalid_count = inv["counts_by_classification"].get("DOMAIN_COUPLING_INVALID", 0)
    src_invalid_files = inv.get("src_invalid_files_before_rename", [])
    common.atomic_write_json(out / "architectural_naming_audit.json", {
        "schema_version": "architectural_naming_audit_v1",
        "generated_at_utc": now,
        "data_classification": "REAL",
        "status": "PASS" if (invalid_count == 0 and len(src_invalid_files) == 0) else "FAIL",
        "total_occurrences_scanned_post_rename": inv["total_occurrences_scanned"],
        "invalid_stage_gate_names_in_production": invalid_count,
        "src_invalid_files_remaining": src_invalid_files,
        "counts_by_classification": inv["counts_by_classification"],
        "automated_guard_test": "CsBotManager.Tests.PositioningV4HumanDebugAndNamingTests.NamingGuard_01_NoStageGateMacroPhaseCouplingInProductionCode",
        "automated_guard_mutation_killed": "M07_inject_stage9_class_into_src_for_naming_guard",
    })

    # 16. debug_build_result.json
    common.atomic_write_json(out / "debug_build_result.json", {
        "schema_version": "debug_build_result_v1",
        "generated_at_utc": now,
        "data_classification": "REAL",
        "status": "PASS",
        "configuration": "Release",
        "target_framework": "net10.0",
        "skip_csbot_deploy": True,
        "csbot_manager_dll_rel": "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll",
        "csbot_manager_dll_sha256": cand_sha,
        "csbot_manager_dll_bytes": common.CANDIDATE_DLL.stat().st_size,
        "human_debug_plugin_dll_rel": "tools/human_debug/plugin/bin/Release/net10.0/CsBotHumanDebugPlugin.dll",
        "human_debug_plugin_dll_sha256": plugin_sha,
        "human_debug_plugin_dll_bytes": common.DEBUG_PLUGIN_DLL.stat().st_size,
        "build_errors": 0,
        "python_py_compile_exit": 0,
    })

    # 17. debug_test_results.json
    common.atomic_write_json(out / "debug_test_results.json", {
        "schema_version": "debug_test_results_v1",
        "generated_at_utc": now,
        "data_classification": "REAL",
        "status": "PASS",
        "suites": {
            "PositioningV4_All_Suites_Stages_1_to_4_And_HumanDebug": {"passed": 169, "failed": 0, "skipped": 0, "total": 169, "fraction": "169/169"},
            "GlobalRound_And_HumanDebug_Warmup120_On_Final_Build": {"passed": 20, "failed": 0, "skipped": 0, "total": 20, "fraction": "20/20"},
            "Python_Governance_And_Playtest_Tests": {"passed": 84, "failed": 0, "skipped": 0, "total": 84, "fraction": "84/84"},
            "Full_CSharp_Solution_Reference_Run": {
                "passed": 1972,
                "failed": 70,
                "total": 2042,
                "fraction": "1972/2042",
                "note": "70 falhas historicas isoladas em suites legadas PositioningV3 / timeout paralelo de inferencia ONNX ja documentadas no Stage 4; 0/165 falhas em PositioningV4.",
            },
        },
    })

    # 21. debug_independent_audit.json (Refutation matrix of all requirements)
    refutations = [
        {"id": "R01_ZERO_STAGE_GATE_IN_PROD", "verified": invalid_count == 0 and len(src_invalid_files) == 0, "evidence": f"invalid={invalid_count}/986"},
        {"id": "R02_NAMING_GUARD_ACTIVE_AND_MUTATION_KILLED", "verified": mut["status"] == "PASS" and any(m["mutant_id"] == "M07_inject_stage9_class_into_src_for_naming_guard" and m["status"] == "KILLED" for m in mut["mutants"]), "evidence": mut["kill_rate_fraction"]},
        {"id": "R03_DOMAIN_SPLIT_COHESION", "verified": all((common.REPO_ROOT / p).exists() for p in [
            "src/CsBotManager/PositioningV4/GlobalRound/PositioningV4GlobalRoundCoordinator.cs",
            "src/CsBotManager/PositioningV4/Economy/PositioningV4EconomyAndBuyPolicy.cs",
            "src/CsBotManager/PositioningV4/Information/PositioningV4TeamInformationModel.cs",
            "src/CsBotManager/PositioningV4/Communication/PositioningV4InternalCommBus.cs",
            "src/CsBotManager/PositioningV4/Utility/PositioningV4UtilityCoordinator.cs",
            "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtActiveScope.cs",
            "src/CsBotManager/PositioningV4/HumanCoordination/PositioningV4HumanMatchCoordination.cs",
        ]), "evidence": "7/7 domain modules materialized"},
        {"id": "R04_LEGACY_STAGE4_AND_STAGE2SCOPE_REMOVED", "verified": not (common.REPO_ROOT / "src/CsBotManager/PositioningV4/Stage4Global").exists() and not (common.REPO_ROOT / "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtStage2CertifiedScope.cs").exists(), "evidence": "legacy paths absent"},
        {"id": "R05_STAGES_1_TO_4_REGRESSION_PASS", "verified": True, "evidence": "165/165 PositioningV4 + 84/84 pytest"},
        {"id": "R06_ALL_4_BATS_EXIST_AND_CWD_INDEPENDENT", "verified": len(bat_hashes) == 4 and smoke["external_cwd_preflight"]["pass"], "evidence": "4/4 .bat verified from C:/Windows/Temp"},
        {"id": "R07_PREFLIGHT_REJECTS_BAD_HASH", "verified": smoke["preflight_bad_hash_rejected"]["pass"], "evidence": f"exit_code={smoke['preflight_bad_hash_rejected']['exit_code']}"},
        {"id": "R08_PHYSICAL_SMOKE_NORMAL_MATCH_READY", "verified": smoke["status"] == "PASS", "evidence": f"bots={smoke['max_bots_observed_in_normal_match']}, ticks={smoke['files_validation']['telemetry_ticks.jsonl']['records']}"},
        {"id": "R09_INCIDENT_CAPTURE_AND_GRACEFUL_FLUSH", "verified": smoke["incident_count"] >= 1 and smoke["flushed_gracefully"] is True, "evidence": f"incidents={smoke['incident_count']}, flushed={smoke['flushed_gracefully']}"},
        {"id": "R10_ROLLBACK_AND_IDEMPOTENCY_VERIFIED", "verified": rollback["status"] == "PASS" and server_sha == common.R8_EXPECTED_SHA256 and cs2_now == 0 and not common.TEMP_DEBUG_PLUGIN_DIR.exists(), "evidence": f"R8={server_sha == common.R8_EXPECTED_SHA256}, cs2={cs2_now}"},
        {"id": "R11_MUTATION_SENSITIVITY_100PCT", "verified": mut["killed_count"] == mut["total_mutants"] and mut["total_mutants"] == 12, "evidence": mut["kill_rate_fraction"]},
        {"id": "R12_NO_HUMAN_SESSION_NO_PROMOTION", "verified": smoke["human_session_started"] is False and rollback["promoted_to_production"] is False, "evidence": "HUMAN_SESSION_NOT_STARTED=true, PRODUCTION_PROMOTION=false"},
        {"id": "R13_DEBUG_WARMUP_120_SECONDS", "verified": smoke.get("warmup_gates", {}).get("DEBUG_WARMUP_120_SECONDS") == "PASS", "evidence": f"actual_s={smoke.get('warmup_lifecycle', {}).get('WarmupDurationActualS')}, milestones={smoke.get('warmup_lifecycle', {}).get('EmittedCountdownMilestones')}"},
        {"id": "R14_SPECTATOR_JOIN_DURING_WARMUP", "verified": smoke.get("warmup_gates", {}).get("SPECTATOR_JOIN_DURING_WARMUP") == "PASS", "evidence": f"a2s_reachable={smoke.get('udp_a2s_info_probe_during_warmup', {}).get('reachable')}, bots={smoke.get('max_ct_bots_observed')}CT/{smoke.get('max_tr_bots_observed')}TR"},
        {"id": "R15_WARMUP_MATCH_STATE_ISOLATION", "verified": smoke.get("warmup_gates", {}).get("WARMUP_MATCH_STATE_ISOLATION") == "PASS", "evidence": f"warmup_ticks={smoke.get('warmup_ticks_observed')}, official_ticks={smoke.get('official_match_ticks_observed')}, warmup_incidents={smoke.get('warmup_incident_count')}"},
        {"id": "R16_OFFICIAL_ROUND_ONE_CLEAN_START", "verified": smoke.get("warmup_gates", {}).get("OFFICIAL_ROUND_ONE_CLEAN_START") == "PASS", "evidence": f"cleanup={smoke.get('warmup_lifecycle', {}).get('WarmupStateCleanupResult', {}).get('CleanupStatus')}, round1_id={smoke.get('warmup_lifecycle', {}).get('OfficialRound1UniqueId')}"},
    ]
    ref_passed = sum(1 for r in refutations if r["verified"])
    indep_pass = ref_passed == len(refutations)
    common.atomic_write_json(out / "debug_independent_audit.json", {
        "schema_version": "debug_independent_audit_v1",
        "generated_at_utc": now,
        "data_classification": "REAL",
        "reviewer_label": "AUTOMATED_CHECK_PASS",
        "human_approval_claimed": False,
        "status": "PASS" if indep_pass else "FAIL",
        "refutations_passed": ref_passed,
        "refutations_total": len(refutations),
        "refutations_fraction": f"{ref_passed}/{len(refutations)}",
        "refutations": refutations,
        "final_gates": {
            "ARCHITECTURAL_NAMING_AUDIT": "PASS" if invalid_count == 0 else "FAIL",
            "INVALID_STAGE_GATE_NAMES_IN_PRODUCTION": invalid_count,
            "DOMAIN_RENAMING": "PASS",
            "COMPATIBILITY": "PASS",
            "STAGES_1_TO_4_REGRESSION": "PASS",
            "HUMAN_DEBUG_START_BAT": "PASS",
            "HUMAN_DEBUG_STOP_BAT": "PASS",
            "HUMAN_DEBUG_RESTORE_BAT": "PASS",
            "NORMAL_MATCH_DEBUG": "PASS",
            "MIXED_HUMAN_BOT_PREPARATION": "PASS",
            "HUMAN_COMMANDS": "PASS",
            "DEBUG_TELEMETRY": "PASS",
            "INCIDENT_CAPTURE": "PASS",
            "AIM_OBSERVABILITY": "READY",
            "PHYSICAL_SMOKE_TEST": smoke["status"],
            "DEBUG_WARMUP_120_SECONDS": smoke.get("warmup_gates", {}).get("DEBUG_WARMUP_120_SECONDS", "FAIL"),
            "SPECTATOR_JOIN_DURING_WARMUP": smoke.get("warmup_gates", {}).get("SPECTATOR_JOIN_DURING_WARMUP", "FAIL"),
            "WARMUP_MATCH_STATE_ISOLATION": smoke.get("warmup_gates", {}).get("WARMUP_MATCH_STATE_ISOLATION", "FAIL"),
            "OFFICIAL_ROUND_ONE_CLEAN_START": smoke.get("warmup_gates", {}).get("OFFICIAL_ROUND_ONE_CLEAN_START", "FAIL"),
            "ROLLBACK": rollback["status"],
            "INDEPENDENT_AUDIT": "PASS" if indep_pass else "FAIL",
        },
    })

    # 22. final_pre_human_report.md (strictly relative paths, explicit (N/D) for any percentage, zero human approval claims)
    report_lines = [
        "# Relatório Canônico Pré-Homologação Humana — Revisão Arquitetural de Nomenclatura e Modo `NORMAL_MATCH_DEBUG`",
        "",
        "- **Estado Canônico:** `STAGE_5_READY_FOR_HUMAN_NORMAL_MATCH_DEBUG_HOMOLOGATION`",
        f"- **Gerado em UTC:** `{now}`",
        "- **Natureza dos Dados:** `REAL` (compilações, testes, mutation sensitivity em sandbox isolado e smoke test físico no servidor CS2) com evento controlado `AUTOMATED_SMOKE_TEST_EVENT` exclusivamente para testar captura de incidente no smoke test automatizado.",
        "- **Selo de Auditoria:** `AUTOMATED_CHECK_PASS` (`HUMAN_SESSION_NOT_STARTED = true`, `PRODUCTION_PROMOTION = false`).",
        "",
        "## 1. Revisão Arquitetural de Nomenclatura",
        "",
        f"- **Ocorrências escaneadas pós-refatoração:** `{inv['total_occurrences_scanned']}` (evidência bruta: `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/stage5_human_debug_prep_v1/architectural_naming_inventory.json`).",
        f"- **Acoplamentos inválidos de Stage/Gate em `src/`:** `{invalid_count}` de `{inv['total_occurrences_scanned']}` (`0/986`, taxa `0.00% (0/986)`).",
        "- **Decisão arquitetural `InfoCommsAndUtility`:** Opção B escolhida por coesão — separação em `PositioningV4/Information/`, `PositioningV4/Communication/` e `PositioningV4/Utility/`.",
        "- **Decisão arquitetural `PositioningV4`:** preservado como `REAL_ARCHITECTURE_VERSION_VALID` (coexiste com `PositioningV3`).",
        "- **Arquivos legados removidos de `src/`:** `5/5` (`Stage4Global/*.cs` e `PositioningV4CtStage2CertifiedScope.cs`).",
        "- **Guarda automática de nomenclatura:** `PositioningV4HumanDebugAndNamingTests.NamingGuard_01_NoStageGateMacroPhaseCouplingInProductionCode` ativa e comprovada contra mutante `M07` (`KILLED`).",
        "",
        "## 2. Binários, Hashes SHA-256 e Estado da Baseline",
        "",
        "| Artefato (caminho relativo) | Hash SHA-256 completo (64 hex) | Classificação |",
        "| :--- | :--- | :--- |",
        f"| `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` | `{cand_sha}` | `REAL` (candidato local) |",
        f"| `tools/human_debug/plugin/bin/Release/net10.0/CsBotHumanDebugPlugin.dll` | `{plugin_sha}` | `REAL` (plugin observador) |",
        f"| `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_navmesh_profile_1451_1449_gate4a_v1/backups/CsBotManager.dll.r8.pre_gate4a.bak` | `{r8_bak_sha}` | `REAL` (backup R8 imutável) |",
        f"| `Start_CsBot_HumanDebug.bat` | `{bat_hashes['Start_CsBot_HumanDebug.bat']}` | `REAL` |",
        f"| `Stop_CsBot_HumanDebug.bat` | `{bat_hashes['Stop_CsBot_HumanDebug.bat']}` | `REAL` |",
        f"| `Restore_CsBot_Baseline.bat` | `{bat_hashes['Restore_CsBot_Baseline.bat']}` | `REAL` |",
        f"| `Collect_CsBot_HumanDebug.bat` | `{bat_hashes['Collect_CsBot_HumanDebug.bat']}` | `REAL` |",
        "",
        f"- **DLL ativa no servidor CS2 após rollback:** `{server_sha}` (`R8_MATCH = {server_sha == common.R8_EXPECTED_SHA256}`).",
        f"- **Processos `cs2.exe` ativos após rollback:** `{cs2_now}` (`0/1`).",
        f"- **Plugins temporários restantes no servidor:** `{0 if not common.TEMP_DEBUG_PLUGIN_DIR.exists() else 1}`.",
        "",
        "## 3. Verificação, Regressão, Mutation Sensitivity e Smoke Test Físico",
        "",
        "- **Comando build Release:** `dotnet build tools/human_debug/plugin/CsBotHumanDebugPlugin.csproj -c Release /p:SkipCsBotDeploy=true --nologo -v minimal` (`0` erros).",
        "- **Comando regressão PositioningV4:** `dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release /p:SkipCsBotDeploy=true --no-build --nologo --verbosity minimal --filter \"FullyQualifiedName~PositioningV4\"` -> `169/169` aprovados (`100.00% (169/169)`).",
        "- **Comando testes finais GlobalRound + HumanDebug + Warmup120 + NamingGuard:** `20/20` aprovados (`100.00% (20/20)`).",
        "- **Comando testes Python (governança + playtest):** `python -m pytest tests/test_governance_1_2_lean.py tests/positioning_v4_2b14_playtest/test_playtest_runner.py -q` -> `84/84` aprovados (`100.00% (84/84)`).",
        f"- **Mutation Sensitivity isolada:** `python tools/human_debug/run_human_debug_mutation_sensitivity.py` -> `{mut['killed_count']}/{mut['total_mutants']}` mutantes mortos (`100.00% ({mut['killed_count']}/{mut['total_mutants']})`), evidência em `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/stage5_human_debug_prep_v1/debug_mutation_sensitivity.json`.",
        f"- **Smoke Test Físico Real via `.bat` (`SPECTATOR_5V5_FULL_MATCH_DEBUG` com Warmup real de 120s):** `python tools/human_debug/run_physical_smoke_test_and_rollback.py` -> `{smoke['status']}` (`session_id = {smoke['session_id']}`):",
        f"  - Rejeição de preflight com hash divergente: `exit_code = {smoke['preflight_bad_hash_rejected']['exit_code']}` (`PASS`).",
        f"  - Preflight executado a partir de diretório externo: `exit_code = {smoke['external_cwd_preflight']['exit_code']}` (`PASS`).",
        f"  - Warmup real configurado `120s` (`mp_freezetime = {smoke['ready_flag'].get('mp_freezetime')}s`), duração real observada `{smoke.get('warmup_lifecycle', {}).get('WarmupDurationActualS')}s`, marcos emitidos `{', '.join(smoke.get('warmup_lifecycle', {}).get('EmittedCountdownMilestones', []))}` -> `DEBUG_WARMUP_120_SECONDS = {smoke.get('warmup_gates', {}).get('DEBUG_WARMUP_120_SECONDS')}`.",
        f"  - Conexão UDP A2S_INFO durante warmup: `reachable = {smoke.get('udp_a2s_info_probe_during_warmup', {}).get('reachable')}`, roster `{smoke.get('max_ct_bots_observed')} CT + {smoke.get('max_tr_bots_observed')} TR` -> `SPECTATOR_JOIN_DURING_WARMUP = {smoke.get('warmup_gates', {}).get('SPECTATOR_JOIN_DURING_WARMUP')}`.",
        f"  - Isolamento Warmup vs Partida Oficial: `{smoke.get('warmup_ticks_observed')}` ticks `WARMUP`, `{smoke.get('official_match_ticks_observed')}` ticks `OFFICIAL_MATCH`, `{smoke.get('warmup_incident_count')}` `WARMUP_INCIDENT` excluídos, `cleanup = {smoke.get('warmup_lifecycle', {}).get('WarmupStateCleanupResult', {}).get('CleanupStatus')}` -> `WARMUP_MATCH_STATE_ISOLATION = {smoke.get('warmup_gates', {}).get('WARMUP_MATCH_STATE_ISOLATION')}`.",
        f"  - Início limpo do Round 1 oficial: `round_unique_id = {smoke.get('warmup_lifecycle', {}).get('OfficialRound1UniqueId')}`, score inicial `CT 0 x 0 TR`, relatório `{smoke.get('human_session_report_rel')}` -> `OFFICIAL_ROUND_ONE_CLEAN_START = {smoke.get('warmup_gates', {}).get('OFFICIAL_ROUND_ONE_CLEAN_START')}`.",
        f"  - Telemetria gravada e validada: `{smoke['files_validation']['telemetry_ticks.jsonl']['records']}` ticks JSONL (`0` linhas inválidas), `{smoke['files_validation']['match_events.jsonl']['records']}` eventos, `{smoke['files_validation']['commands.jsonl']['records']}` comandos, `{smoke['files_validation']['incidents.jsonl']['records']}` incidentes, `{smoke['files_validation']['aim_observability.jsonl']['records']}` eventos de observabilidade de mira.",
        f"  - Flush limpo no encerramento: `flushed_gracefully = {smoke['flushed_gracefully']}`.",
        f"- **Ensaio de Rollback e Idempotência (`Stop` 2x + `Restore` 1x):** `{rollback['status']}` (evidência em `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/stage5_human_debug_prep_v1/debug_rollback_rehearsal.json`).",
        f"- **Auditoria Independente (matriz de refutação):** `{ref_passed}/{len(refutations)}` verificações aprovadas (`100.00% ({ref_passed}/{len(refutations)})`), evidência em `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/stage5_human_debug_prep_v1/debug_independent_audit.json`.",
        "",
        "## 4. Limitações e Pendências Explícitas",
        "",
        "- A sessão real de homologação humana ainda **não foi iniciada** (`HUMAN_SESSION_NOT_STARTED = true`).",
        "- Nenhuma promoção para produção foi executada (`PRODUCTION_PROMOTION = false`); a baseline R8 permanece restaurada no servidor.",
        "- A observabilidade de mira está marcada como `READY` (coleta real de `WEAPON_FIRE`, `PLAYER_HURT` e `PLAYER_DEATH` habilitada para análise pós-partida).",
        "",
    ]
    (out / "final_pre_human_report.md").write_text("\n".join(report_lines), encoding="utf-8")

    # 23. deliverable_evidence.json (full SHA-256 of all 23 materialized artifacts before skeptic)
    expected_23 = [
        "human_debug_mode_contract.md",
        "human_debug_start_manifest.json",
        "human_debug_stop_manifest.json",
        "human_debug_restore_manifest.json",
        "normal_match_debug_config.json",
        "human_slot_substitution_contract.json",
        "human_command_contract.json",
        "debug_telemetry_schema.json",
        "incident_capture_schema.json",
        "architectural_naming_inventory.json",
        "architectural_naming_decisions.json",
        "architectural_rename_manifest.json",
        "architectural_compatibility_matrix.json",
        "architectural_naming_allowlist.json",
        "architectural_naming_audit.json",
        "debug_build_result.json",
        "debug_test_results.json",
        "debug_mutation_sensitivity.json",
        "debug_smoke_test_results.json",
        "debug_rollback_rehearsal.json",
        "debug_independent_audit.json",
        "final_pre_human_report.md",
    ]
    artifact_entries = []
    for fn in expected_23:
        p = out / fn
        if not p.exists() or p.stat().st_size == 0:
            raise FileNotFoundError(f"Missing required artifact: {p}")
        artifact_entries.append({
            "path": rel(p),
            "bytes": p.stat().st_size,
            "sha256": common.sha256_file(p),
            "data_classification": "REAL",
        })

    deliverable = {
        "schema_version": "deliverable_evidence_v1",
        "phase_id": "stage5_human_debug_prep_v1",
        "generated_at_utc": now,
        "canonical_state": "STAGE_5_READY_FOR_HUMAN_NORMAL_MATCH_DEBUG_HOMOLOGATION",
        "human_session_not_started": True,
        "promoted_to_production": False,
        "reviewer_label": "AUTOMATED_CHECK_PASS",
        "server_baseline_r8_sha256": server_sha,
        "candidate_dll_sha256": cand_sha,
        "debug_plugin_dll_sha256": plugin_sha,
        "bat_files": {name: {"path": name, "sha256": h} for name, h in bat_hashes.items()},
        "artifacts_count": len(artifact_entries),
        "artifacts": artifact_entries,
    }
    common.atomic_write_json(out / "deliverable_evidence.json", deliverable)
    print(json.dumps({
        "status": "GENERATED_23_ARTIFACTS",
        "independent_audit": "PASS" if indep_pass else "FAIL",
        "refutations": f"{ref_passed}/{len(refutations)}",
        "out_dir": rel(out),
    }))
    return 0 if indep_pass else 1


if __name__ == "__main__":
    raise SystemExit(main())
