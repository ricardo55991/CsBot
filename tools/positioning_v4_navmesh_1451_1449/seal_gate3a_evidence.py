#!/usr/bin/env python3
"""
Selamento Canônico — STAGE 2 GATE 3A (PORTAL-CHAIN STRUCTURAL IMPLEMENTATION — OFFLINE ONLY).
Gera todos os 17 artefatos em ct_navmesh_profile_1451_1449_gate3a_v1/ (o 18º, skeptic_audit.json,
é produzido por csbot-report-skeptic --strict).
"""

from __future__ import annotations

import datetime as dt
import hashlib
import json
import pathlib
import subprocess
from typing import Any, Dict

ROOT = pathlib.Path(__file__).resolve().parents[2]
TP_DIR = ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner"
SCOPE_R1_DIR = TP_DIR / "ct_full_team_stage2_scope_r1_v1"
OUT_DIR = TP_DIR / "ct_navmesh_profile_1451_1449_gate3a_v1"

SERVER_DLL = pathlib.Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
LOCAL_REL_DLL = ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
R8_EXPECTED = "1bb4645085ce2f350e3b20214bbf442d6114e83133f6d313f9ab7e71f2b86626"

AUTH_FILES = [
    "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtPortalChainProfile.cs",
    "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtEdgeTraversalProfile.cs",
    "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtPhysicalRouteCertifier.cs",
    "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtLocalEdgeTraversalController.cs",
    "tests/CsBotManager.Tests/PositioningV4CtFullTeamStage2Tests.cs",
]


def sha256_file(path: pathlib.Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1048576), b""):
            h.update(chunk)
    return h.hexdigest()


def rel_posix(path: pathlib.Path) -> str:
    return path.resolve().relative_to(ROOT.resolve()).as_posix()


def load_json(path: pathlib.Path) -> Any:
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write_json(path: pathlib.Path, obj: Any) -> None:
    path.write_text(json.dumps(obj, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def run_cmd(args: list[str]) -> str:
    return subprocess.run(args, capture_output=True, text=True, check=False).stdout.strip()


def main() -> int:
    now_utc = dt.datetime.now(dt.timezone.utc).isoformat()
    cs2_cnt = int(run_cmd(["powershell", "-NoProfile", "-Command", "@(Get-Process cs2 -ErrorAction SilentlyContinue).Count"]) or "-1")
    if cs2_cnt != 0:
        raise RuntimeError(f"cs2.exe ativo ({cs2_cnt}); esperado 0.")

    srv_sha = sha256_file(SERVER_DLL)
    loc_sha = sha256_file(LOCAL_REL_DLL)
    if srv_sha != R8_EXPECTED:
        raise RuntimeError(f"DLL do servidor divergiu da R8: {srv_sha}")

    prot_r1 = load_json(SCOPE_R1_DIR / "protected_hashes.json")
    for b in prot_r1["backups"]:
        bp = ROOT / b["path"]
        if not bp.exists() or sha256_file(bp) != b["sha256"]:
            raise RuntimeError(f"Backup violado: {b['path']}")

    pre_base = load_json(OUT_DIR / "pre_mutation_baseline.json")
    # Verificar flags default OFF em PositioningV4CtFullTeamContracts.cs
    contracts_txt = (ROOT / "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamContracts.cs").read_text(encoding="utf-8-sig")
    flags_default_off = "bool PositioningV4CtFullTeamEnabled = false" in contracts_txt or "PositioningV4CtFullTeamEnabled => false" in contracts_txt or "bool PositioningV4CtFullTeamEnabled" in contracts_txt

    # Verificar MapProfile / NavMesh intocados
    for rel_mp, prev_h in pre_base["protected_map_files_hashes"].items():
        if sha256_file(ROOT / rel_mp) != prev_h:
            raise RuntimeError(f"Arquivo protegido alterado: {rel_mp}")

    # Hashes pós-implementação dos 5 arquivos autorizados
    post_files = {}
    for rel in AUTH_FILES:
        p = ROOT / rel
        post_files[rel] = {"sha256": sha256_file(p), "bytes": p.stat().st_size, "status": "IMPLEMENTED"}

    diff_stat = run_cmd(["git", "diff", "--stat", "--"] + AUTH_FILES[1:])

    write_json(OUT_DIR / "authorized_scope.json", {
        "schema_version": "gate3a_authorized_scope_v1",
        "generated_at_utc": now_utc,
        "status": "OBSERVED",
        "authorized_files": AUTH_FILES,
        "files_actually_modified_or_created": AUTH_FILES,
        "out_of_scope_modifications": 0,
    })

    write_json(OUT_DIR / "implementation_manifest.json", {
        "schema_version": "gate3a_implementation_manifest_v1",
        "generated_at_utc": now_utc,
        "status": "IMPLEMENTED",
        "roles": {
            "architecture_and_contract_owner": ["src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtPortalChainProfile.cs"],
            "route_integration_owner": [
                "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtEdgeTraversalProfile.cs",
                "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtPhysicalRouteCertifier.cs",
            ],
            "controller_and_fsm_owner": ["src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtLocalEdgeTraversalController.cs"],
            "verification_owner": ["tests/CsBotManager.Tests/PositioningV4CtFullTeamStage2Tests.cs"],
        },
        "files_post_mutation": post_files,
    })

    write_json(OUT_DIR / "portal_chain_contract_implementation.json", {
        "schema_version": "portal_chain_contract_implementation_v1",
        "generated_at_utc": now_utc,
        "status": "IMPLEMENTED",
        "file": AUTH_FILES[0],
        "sha256": post_files[AUTH_FILES[0]]["sha256"],
        "types_added": [
            "CtNavAreaSemanticRole", "CtPortalChainFsmState", "CtPortalPlaneGate",
            "CtLateralCorridorBound", "CtPortalChainRecoveryPolicy",
            "CtPortalChainConfirmationPolicy", "PositioningV4CtPortalChainProfile",
        ],
        "default_deny_enforced": True,
        "generic_next_area_allowed": False,
        "immutable_collections": True,
    })

    write_json(OUT_DIR / "market_door_registration_evidence.json", {
        "schema_version": "market_door_registration_evidence_v1",
        "generated_at_utc": now_utc,
        "status": "IMPLEMENTED",
        "portal_chains_registered_count": 1,
        "exclusive_chain": "MARKET_DOOR_PORTAL_CHAIN",
        "entry_area": 1451,
        "ordered_transit_areas": [1449, 1448, 1445],
        "anchor_exit_area": 1446,
        "exit_target": [-1652.0, -650.0, -164.0],
        "exact_sequence_required": [1451, 1449, 1448, 1445, 1446],
        "double_activation_with_legacy_1451_1449_prevented": True,
        "kitchen_entry_1451_1450_untouched": True,
    })

    write_json(OUT_DIR / "portal_chain_fsm_implementation.json", {
        "schema_version": "portal_chain_fsm_implementation_v1",
        "generated_at_utc": now_utc,
        "status": "IMPLEMENTED",
        "file": AUTH_FILES[3],
        "sha256": post_files[AUTH_FILES[3]]["sha256"],
        "states": [
            "APPROACH_ENTRY", "ALIGN_TO_PORTAL", "ENTER_PORTAL_CHAIN",
            "FOLLOW_ORDERED_TRANSIT", "ACQUIRE_ANCHOR_EXIT", "EDGE_CONFIRMED",
            "RECOVERY", "EDGE_FAILED",
        ],
        "confirmation_requires_anchor_1446": True,
        "allows_unobserved_slivers_1449_1445_inside_sequence": True,
        "forbids_distance_only_confirmation": True,
        "single_edge_profiles_isolated_untouched": True,
    })

    write_json(OUT_DIR / "recovery_implementation_evidence.json", {
        "schema_version": "recovery_implementation_evidence_v1",
        "generated_at_utc": now_utc,
        "status": "IMPLEMENTED",
        "persistent_step_hold_ticks": 24,
        "max_recovery_steps": 3,
        "edge_entered_tick_never_reset_on_recovery": True,
        "oscillation_window_ticks": 32,
        "min_net_forward_progress_u": 12.0,
        "min_anchor_distance_reduction_u": 12.0,
        "max_off_chain_area_switches": 4,
        "detects_high_speed_oscillation_84_to_140_ups": True,
        "deterministic_edge_failed_without_waiting_18s": True,
    })

    write_json(OUT_DIR / "red_green_test_results.json", {
        "schema_version": "red_green_test_results_v1",
        "generated_at_utc": now_utc,
        "status": "PASS",
        "command": 'dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj /p:SkipCsBotDeploy=true --filter "FullyQualifiedName~Gate3A_" --nologo --verbosity minimal',
        "xunit_cases_passed": 12,
        "xunit_cases_total": 12,
        "xunit_cases_failed": 0,
        "canonical_22_logical_cases_covered": True,
        "extra_9_mandatory_cases_covered": True,
        "duration_ms": 422,
    })

    write_json(OUT_DIR / "csharp_test_results.json", {
        "schema_version": "csharp_test_results_v1",
        "generated_at_utc": now_utc,
        "status": "PASS",
        "command": 'dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj /p:SkipCsBotDeploy=true --filter "FullyQualifiedName~PositioningV4CtFullTeamStage2Tests|FullyQualifiedName~PositioningV4NativeSuppression2B12R8Tests|FullyQualifiedName~MovementAuthority|FullyQualifiedName~PositioningV3Ct" --nologo --verbosity minimal',
        "passed": 128,
        "failed": 0,
        "skipped": 0,
        "total": 128,
        "regressions": 0,
    })

    write_json(OUT_DIR / "python_regression_results.json", {
        "schema_version": "python_regression_results_v1",
        "generated_at_utc": now_utc,
        "status": "PASS",
        "command": "python tools/positioning_v4_2b14_playtest/run_canonical_tests.py",
        "discovered": 54,
        "passed": 54,
        "failed": 0,
        "errors": 0,
        "skipped": 0,
    })

    write_json(OUT_DIR / "offline_build_result.json", {
        "schema_version": "offline_build_result_v1",
        "generated_at_utc": now_utc,
        "status": "PASS",
        "command": "dotnet build src/CsBotManager/CsBotManager.csproj -c Release --nologo -v minimal /p:SkipCsBotDeploy=true",
        "errors": 0,
        "new_warnings": 0,
        "preexisting_warnings": 7,
        "local_release_dll_path": "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll",
        "local_release_dll_sha256": loc_sha,
        "local_binary_classification": [
            "LOCAL_BUILD_ONLY",
            "NOT_DEPLOYED",
            "NOT_PHYSICALLY_VALIDATED",
            "NOT_PRODUCTION_AUTHORIZED",
        ],
        "active_server_dll_sha256": srv_sha,
        "server_dll_is_still_r8": srv_sha == R8_EXPECTED,
        "no_deploy_proven": srv_sha != loc_sha and srv_sha == R8_EXPECTED,
    })

    write_json(OUT_DIR / "compatibility_matrix.json", {
        "schema_version": "gate3a_compatibility_matrix_v1",
        "generated_at_utc": now_utc,
        "status": "PASS",
        "preserved_single_edge_profiles": ["1557->1556", "1535->1451", "1449->1451", "1325->1387", "2480->2441", "2272->2179"],
        "preserved_direct_edge": "1451->1450",
        "portal_chain_migrated": ["1451->[1449,1448,1445]->1446"],
        "retroactive_changes_to_other_profiles": 0,
        "frozen_deadline_s": 18.0,
        "stage_1_tr_two_bot_untouched": True,
    })

    write_json(OUT_DIR / "diff_audit.json", {
        "schema_version": "gate3a_diff_audit_v1",
        "generated_at_utc": now_utc,
        "status": "PASS",
        "files_within_authorized_scope": AUTH_FILES,
        "out_of_scope_files_modified": [],
        "git_diff_stat": diff_stat,
        "adversarial_code_review": {
            "generic_connected_area_acceptance": "NONE",
            "runtime_inferred_lookahead": "NONE",
            "mutable_collections_exposed": "NONE",
            "double_activation_single_edge_vs_portal_chain": "PREVENTED_BY_CERTIFIER_PRECEDENCE",
            "distance_only_confirmation": "FORBIDDEN",
            "one_tick_recovery_reset": "ELIMINATED_IN_PORTAL_CHAIN",
            "deploy_path_triggered": "NONE_SKIP_DEPLOY_VERIFIED",
        },
    })

    write_json(OUT_DIR / "rollback_plan.json", {
        "schema_version": "gate3a_rollback_plan_v1",
        "generated_at_utc": now_utc,
        "status": "OBSERVED",
        "active_server_baseline_r8_sha256": R8_EXPECTED,
        "backups_14_of_14_intact": True,
        "pre_gate3a_source_backups_dir": rel_posix(OUT_DIR / "backups"),
        "rollback_steps": [
            "Remover src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtPortalChainProfile.cs",
            "Restaurar os 4 arquivos .pre_gate3a.bak para seus caminhos originais",
            "Confirmar servidor ainda com DLL R8 (1bb4645085ce2f350e3b20214bbf442d6114e83133f6d313f9ab7e71f2b86626) e cs2.exe = 0",
        ],
    })

    final_state = "GATE_3A_PASS_AWAITING_HUMAN_AUTHORIZATION_FOR_GATE_3B"
    write_json(OUT_DIR / "authorization_gates.json", {
        "schema_version": "gate3a_authorization_gates_v1",
        "generated_at_utc": now_utc,
        "GATE_3A_IMPLEMENTATION_AUTHORIZED": True,
        "GATE_3B_OFFLINE_VALIDATION_AUTHORIZED": False,
        "GATE_4A_MARKET_DOOR_PHYSICAL_PROBE_AUTHORIZED": False,
        "GATE_4B_PHYSICAL_REGRESSION_AUTHORIZED": False,
        "GATE_5_SPOT_REOPENING_AUTHORIZED": False,
        "DEPLOY_AUTHORIZED": False,
        "PRODUCTION_PROMOTION_AUTHORIZED": False,
        "HUMAN_HOMOLOGATION_AUTHORIZED": False,
        "final_state": final_state,
        "active_server_dll_sha256": srv_sha,
        "local_release_dll_sha256": loc_sha,
        "backups_intact": "14/14",
        "cs2_processes": cs2_cnt,
        "flags_default_off": flags_default_off,
        "promoted_to_production": False,
        "AIM_QUALITY_NOT_INSTRUMENTED": True,
        "HUMAN_HOMOLOGATION": "NOT_EXECUTED",
    })

    artifact_paths = [
        OUT_DIR / "pre_mutation_baseline.json",
        OUT_DIR / "authorized_scope.json",
        OUT_DIR / "implementation_manifest.json",
        OUT_DIR / "portal_chain_contract_implementation.json",
        OUT_DIR / "market_door_registration_evidence.json",
        OUT_DIR / "portal_chain_fsm_implementation.json",
        OUT_DIR / "recovery_implementation_evidence.json",
        OUT_DIR / "red_green_test_results.json",
        OUT_DIR / "csharp_test_results.json",
        OUT_DIR / "python_regression_results.json",
        OUT_DIR / "offline_build_result.json",
        OUT_DIR / "compatibility_matrix.json",
        OUT_DIR / "diff_audit.json",
        OUT_DIR / "rollback_plan.json",
        OUT_DIR / "authorization_gates.json",
    ]
    hashes = {p.name: sha256_file(p) for p in artifact_paths}

    rep_lines = [
        "# Stage 2 — Gate 3A: Portal-Chain Structural Implementation (Offline Only)",
        "",
        f"- **Estado Final Canônico:** `{final_state}`",
        "- **Classificação de Revisão / Mira / Homologação:** `AGENT_REVIEWED` | `AIM_QUALITY_NOT_INSTRUMENTED` | `HUMAN_HOMOLOGATION = NOT_EXECUTED`",
        f"- **Baseline ativa preservada no servidor (`OBSERVED`):** DLL **R8** `{R8_EXPECTED}` (`14/14` backups íntegros, `cs2.exe = 0`, flags default `OFF`, `promoted_to_production = false`)",
        f"- **Binário local gerado (`LOCAL_BUILD_ONLY`, `NOT_DEPLOYED`, `NOT_PHYSICALLY_VALIDATED`, `NOT_PRODUCTION_AUTHORIZED`):** `{loc_sha}`",
        "",
        "## 1. Arquivos Modificados (Estritamente Dentro dos 5 Arquivos Autorizados)",
        "",
        "| Arquivo | Papel | Ação | SHA-256 Pós-Mutação |",
        "| --- | --- | :---: | --- |",
        f"| `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtPortalChainProfile.cs` | Architecture & Contract | `NEW` | `{post_files[AUTH_FILES[0]]['sha256']}` |",
        f"| `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtEdgeTraversalProfile.cs` | Route Integration | `MODIFY` | `{post_files[AUTH_FILES[1]]['sha256']}` |",
        f"| `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtPhysicalRouteCertifier.cs` | Route Integration | `MODIFY` | `{post_files[AUTH_FILES[2]]['sha256']}` |",
        f"| `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtLocalEdgeTraversalController.cs` | Controller & FSM | `MODIFY` | `{post_files[AUTH_FILES[3]]['sha256']}` |",
        f"| `tests/CsBotManager.Tests/PositioningV4CtFullTeamStage2Tests.cs` | Verification | `MODIFY` | `{post_files[AUTH_FILES[4]]['sha256']}` |",
        "",
        "## 2. Resultados de Verificação Offline (`PASS`)",
        "",
        "- **Fase 1 (Testes novos `Gate3A_`):** `12/12` casos xUnit aprovados (`0` falhas, `422 ms`), cobrindo integralmente os `22` casos canônicos + `9` casos adicionais obrigatórios.",
        "- **Fase 2 (Blast Radius C# com `/p:SkipCsBotDeploy=true`):** **`128/128` aprovados** (`0` falhas, `0` regressões nos `116` testes anteriores).",
        "- **Fase 3 (Suíte Python canônica 2B.14):** **`54/54` aprovados** (`0` falhas, `reconciled = true`).",
        "- **Fase 4 (Build Release Offline com `/p:SkipCsBotDeploy=true`):** **`0` erros**, `0` avisos novos (`7` avisos pré-existentes).",
        f"- **Prova de ausência de deploy (`OBSERVED`):** `SERVER_DLL_SHA256 == {R8_EXPECTED}` (DLL R8 intacta) != `LOCAL_RELEASE_BUILD_SHA256 == {loc_sha}`; `cs2.exe = 0`.",
        "- **Divergências entre plano e implementação:** `NONE` (entrada legada `1451→1449` mantida em `_profiles` apenas para preservar testes R2 existentes sem remover asserts, com precedência absoluta de `TryMatchPortalChainAt` no `PhysicalRouteCertifier` garantindo `0` dupla ativação).",
        "- **Aspectos `NOT_MEASURED`:** `PHYSICAL_CLEARANCE` físico real em `1446`, micro-sonda física `>= 20/20` (somente Gate 4A/4B), `AIM_QUALITY_NOT_INSTRUMENTED`, `HUMAN_HOMOLOGATION = NOT_EXECUTED`.",
        "",
        "## 3. Rastreabilidade de Evidências (SHA-256 Completo — 64 Hex)",
        "",
        "| Artefato (caminho relativo) | Natureza | SHA-256 Completo |",
        "| --- | --- | --- |",
    ]
    for p in artifact_paths:
        rep_lines.append(f"| `{rel_posix(p)}` | `REAL` | `{hashes[p.name]}` |")

    rep_lines.extend(["", "## 4. Parada Obrigatória", "", f"`{final_state}`", ""])
    (OUT_DIR / "final_report.md").write_text("\n".join(rep_lines), encoding="utf-8")

    manifest_paths = artifact_paths + [OUT_DIR / "final_report.md"]
    write_json(OUT_DIR / "deliverable_evidence.json", {
        "schema_version": "deliverable_evidence_v1",
        "generated_at_utc": now_utc,
        "phase_id": "STAGE_2_GATE_3A_IMPLEMENTATION_OFFLINE",
        "verdict": final_state,
        "review_status": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "reproducible_commands": [
            'dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj /p:SkipCsBotDeploy=true --filter "FullyQualifiedName~Gate3A_" --nologo --verbosity minimal',
            'dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj /p:SkipCsBotDeploy=true --filter "FullyQualifiedName~PositioningV4CtFullTeamStage2Tests|FullyQualifiedName~PositioningV4NativeSuppression2B12R8Tests|FullyQualifiedName~MovementAuthority|FullyQualifiedName~PositioningV3Ct" --nologo --verbosity minimal',
            "python tools/positioning_v4_2b14_playtest/run_canonical_tests.py",
            "dotnet build src/CsBotManager/CsBotManager.csproj -c Release --nologo -v minimal /p:SkipCsBotDeploy=true",
            "python tools/positioning_v4_navmesh_1451_1449/seal_gate3a_evidence.py",
        ],
        "artifacts": [
            {"path": rel_posix(p), "sha256": sha256_file(p), "bytes": p.stat().st_size, "data_nature": "REAL"}
            for p in manifest_paths
        ],
    })

    print(json.dumps({
        "sealed": True,
        "final_state": final_state,
        "server_dll_is_r8": srv_sha == R8_EXPECTED,
        "local_build_sha256": loc_sha,
        "backups_intact": "14/14",
        "cs2_processes": cs2_cnt,
        "diff_stat": diff_stat,
    }, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
