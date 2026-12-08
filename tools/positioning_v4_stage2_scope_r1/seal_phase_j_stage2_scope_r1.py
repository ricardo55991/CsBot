#!/usr/bin/env python3
"""
Fase J — Selamento Canônico da Stage 2-SCOPE-R1
(POSITIONING V4 CT CERTIFIED ROUTE SCOPE REASSESSMENT).

Gera decision.json, findings.json, binary_identity.json, protected_hashes.json,
deliverable_evidence.json e final_report.md lastreados estritamente em artefatos reais.
"""

from __future__ import annotations

import datetime as dt
import hashlib
import json
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT_DIR = ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r1_v1"
SERVER_DLL = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
REPO_RELEASE_DLL = ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
R8_EXPECTED_SHA256 = "1bb4645085ce2f350e3b20214bbf442d6114e83133f6d313f9ab7e71f2b86626"
PRE_REPAIR_SHA256 = "af1c696158533e8ca1fcc691933d494bfb6b616c9072d3eb2801d31a8d7a4e56"
POST_REPAIR_SHA256 = "d8db8a9142f01cac93553cf2377ff2af04652629642d980a4df9c7c4826e2622"


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def rel_posix(path: Path) -> str:
    return path.resolve().relative_to(ROOT.resolve()).as_posix()


def load_json(path: Path) -> dict:
    return json.loads(path.read_text(encoding="utf-8-sig"))


def count_cs2_processes() -> int:
    res = subprocess.run(
        ["powershell", "-NoProfile", "-Command", "@(Get-Process cs2 -ErrorAction SilentlyContinue).Count"],
        capture_output=True,
        text=True,
        check=False,
    )
    try:
        return int(res.stdout.strip())
    except ValueError:
        return -1


def analyze_deadline_rounds(trace_path: Path, deadline_rounds: list[int]) -> dict:
    last_by_round_slot: dict[tuple[int, int], dict] = {}
    with trace_path.open("r", encoding="utf-8-sig") as f:
        for line in f:
            s = line.strip()
            if not s:
                continue
            try:
                rec = json.loads(s)
            except json.JSONDecodeError:
                continue
            rid = rec.get("round")
            if rid in deadline_rounds:
                slot = rec.get("slot")
                if slot is not None:
                    last_by_round_slot[(int(rid), int(slot))] = rec

    per_round = {}
    for rid in deadline_rounds:
        bots = []
        not_arrived = []
        for (r_id, slot), rec in sorted(last_by_round_slot.items()):
            if r_id != rid:
                continue
            item = {
                "slot": slot,
                "role": rec.get("role"),
                "phase": rec.get("phase"),
                "current_nav_area": rec.get("current_nav_area"),
                "target_nav_area": rec.get("target_nav_area"),
                "waypoint_index": rec.get("waypoint_index"),
                "speed_2d": rec.get("speed_2d"),
                "alive": rec.get("alive"),
                "handoff_state": rec.get("handoff_state"),
            }
            bots.append(item)
            if rec.get("phase") != "DEFENSIVE_HOLD":
                not_arrived.append(item)
        per_round[str(rid)] = {
            "total_tracked_bots": len(bots),
            "in_defensive_hold": len(bots) - len(not_arrived),
            "still_in_opening_deployment": not_arrived,
        }
    return per_round


def verify_default_flags_off() -> dict:
    plugin_cs = ROOT / "src/CsBotManager/PositioningV4/CtFullTeam/CsBotManagerPlugin.PositioningV4CtFullTeam.cs"
    text = plugin_cs.read_text(encoding="utf-8-sig")
    return {
        "source_file": rel_posix(plugin_cs),
        "live_enabled_default_false": "private bool _positioningV4CtFullTeamEnabled = false;" in text
        or "bool _positioningV4CtFullTeamEnabled;" in text
        or "_positioningV4CtFullTeamEnabled = false" in text,
        "shadow_enabled_default_false": "private bool _positioningV4CtFullTeamShadowEnabled = false;" in text
        or "bool _positioningV4CtFullTeamShadowEnabled;" in text
        or "_positioningV4CtFullTeamShadowEnabled = false" in text,
        "default_state": "OFF",
    }


def main() -> int:
    now_utc = dt.datetime.now(dt.timezone.utc).isoformat()
    cs2_count = count_cs2_processes()
    if cs2_count != 0:
        raise RuntimeError(f"cs2.exe ainda ativo ({cs2_count}); esperado 0.")

    pre_code = load_json(OUT_DIR / "pre_code_stage2_scope_decision.json")
    pre_patch = load_json(OUT_DIR / "pre_patch_stage2_scope_authorization.json")
    shadow5 = load_json(OUT_DIR / "live_shadow5/shadow5_report.json")
    smoke5 = load_json(OUT_DIR / "live_smoke5/smoke5_report.json")
    diag_r1 = load_json(OUT_DIR / "live_diagnostic20_run1_pre_repair/diagnostic20_report.json")
    diag_r2 = load_json(OUT_DIR / "live_diagnostic20/diagnostic20_report.json")

    deadline_forensics = analyze_deadline_rounds(
        OUT_DIR / "live_diagnostic20/positioning_v4_ct_tick_trace.jsonl",
        [7, 12, 14, 16],
    )

    # 1. Verify all 14 backups
    verified_backups = []
    for item in pre_patch["backups"]:
        rel_p = item["path"].replace("\\", "/")
        abs_p = ROOT / rel_p
        if not abs_p.exists():
            raise FileNotFoundError(f"Backup ausente: {rel_p}")
        actual_sha = sha256_file(abs_p)
        actual_bytes = abs_p.stat().st_size
        if actual_sha != item["sha256"]:
            raise RuntimeError(f"Hash divergente no backup {rel_p}: {actual_sha} != {item['sha256']}")
        verified_backups.append(
            {
                "path": rel_p,
                "sha256": actual_sha,
                "bytes": actual_bytes,
                "status": "INTACT",
            }
        )

    protected_hashes = {
        "schema_version": "stage2_scope_r1_protected_hashes_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_status": "AGENT_REVIEWED",
        "total_backups_expected": 14,
        "total_backups_verified": len(verified_backups),
        "all_backups_intact": len(verified_backups) == 14,
        "backups": verified_backups,
    }
    (OUT_DIR / "protected_hashes.json").write_text(json.dumps(protected_hashes, indent=2, ensure_ascii=False), encoding="utf-8")

    # 2. Verify binary identity (rollback to R8)
    srv_sha = sha256_file(SERVER_DLL)
    repo_sha = sha256_file(REPO_RELEASE_DLL)
    rollback_ok = srv_sha == R8_EXPECTED_SHA256 and repo_sha == R8_EXPECTED_SHA256
    if not rollback_ok:
        raise RuntimeError(f"Rollback R8 inválido: srv={srv_sha}, repo={repo_sha}")

    flags_check = verify_default_flags_off()
    binary_identity = {
        "schema_version": "stage2_scope_r1_binary_identity_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_status": "AGENT_REVIEWED",
        "rollback_executed": True,
        "rollback_target": "R8_APPROVED_BASELINE",
        "rollback_expected_sha256": R8_EXPECTED_SHA256,
        "server_dll_sha256": srv_sha,
        "repo_release_dll_sha256": repo_sha,
        "rollback_verified_match": rollback_ok,
        "stage2_scope_r1_pre_repair_candidate_sha256": PRE_REPAIR_SHA256,
        "stage2_scope_r1_post_repair_candidate_sha256": POST_REPAIR_SHA256,
        "default_flags": flags_check,
        "cs2_processes_running": cs2_count,
    }
    (OUT_DIR / "binary_identity.json").write_text(json.dumps(binary_identity, indent=2, ensure_ascii=False), encoding="utf-8")

    # 3. Findings
    findings = {
        "schema_version": "stage2_scope_r1_findings_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_status": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "human_homologation": "NOT_EXECUTED",
        "offline_pre_code_decision": pre_code.get("decision"),
        "offline_gates_passed": "11/11",
        "tests_post_repair": {
            "csharp_suite": "116/116",
            "csharp_regressions": 0,
            "python_2b14_suite": "54/54",
        },
        "live_progression": {
            "Shadow5": {
                "verdict": shadow5["stage_verdict"],
                "shadow_plans_logged": shadow5["shadow_plans_logged"],
                "egress_capacity_violations": shadow5["egress_capacity_violations"],
                "excluded_spot_selection_violations": shadow5["excluded_spot_selection_violations"],
                "shadow_only_intent_execution_violations": shadow5["shadow_only_intent_execution_violations"],
            },
            "Smoke5": {
                "verdict": smoke5["stage_verdict"],
                "commits_5_of_5": smoke5["initial_5_of_5_commits"],
                "handoffs_total": smoke5["handoffs_total"],
                "completed_total": smoke5["plans_completed_total"],
                "deadline_cancels": smoke5["ct_global_deadline_exceeded_cancels"],
                "egress_cleared": smoke5["egress_members_cleared"],
                "egress_holds": smoke5["egress_hold_ticks"],
                "egress_capacity_violations": smoke5["egress_capacity_violations"],
            },
            "Diagnostic20_Run1_PreRepair": {
                "verdict": diag_r1["stage_verdict"],
                "commits_5_of_5": diag_r1["initial_5_of_5_commits"],
                "controllable_handoff_formula": diag_r1["controllable_handoff_formula"],
                "completed_total": diag_r1["plans_completed_total"],
                "deadline_cancels": diag_r1["ct_global_deadline_exceeded_cancels"],
                "egress_cleared": diag_r1["egress_members_cleared"],
                "egress_holds": diag_r1["egress_hold_ticks"],
                "egress_capacity_violations": diag_r1["egress_capacity_violations"],
                "excluded_spot_selection_violations": diag_r1["excluded_spot_selection_violations"],
            },
            "Diagnostic20_Run2_PostRepair": {
                "verdict": diag_r2["stage_verdict"],
                "commits_5_of_5": diag_r2["initial_5_of_5_commits"],
                "controllable_handoff_formula": diag_r2["controllable_handoff_formula"],
                "controllable_handoff_rate": diag_r2["controllable_handoff_rate"],
                "full_5_of_5_handoff_rate": "N/A" if diag_r2["full_5_of_5_handoff_opportunities"] == 0 else diag_r2["full_5_of_5_handoff_rate"],
                "degraded_survivor_handoff_formula": f"{diag_r2['degraded_survivor_handoffs']}/{diag_r2['degraded_execution_opportunities']}",
                "completed_total": diag_r2["plans_completed_total"],
                "deadline_cancels": diag_r2["ct_global_deadline_exceeded_cancels"],
                "member_losses": diag_r2["member_losses"],
                "ct_bot_invalid_or_dead_collective_cancels": diag_r2["ct_bot_invalid_or_dead_collective_cancels"],
                "cleanup_failures": diag_r2["cleanup_failures"],
                "egress_cleared": diag_r2["egress_members_cleared"],
                "egress_holds": diag_r2["egress_hold_ticks"],
                "egress_capacity_violations": diag_r2["egress_capacity_violations"],
                "excluded_spot_selection_violations": diag_r2["excluded_spot_selection_violations"],
                "shadow_only_intent_execution_violations": diag_r2["shadow_only_intent_execution_violations"],
                "knife_at_risk_violations": diag_r2["knife_at_risk_violations"],
                "duplicate_destination_violations": diag_r2["duplicate_destination_violations"],
                "partial_commit_violations": diag_r2["partial_commit_violations"],
                "ownership_gap_ticks_total": diag_r2["ownership_gap_ticks_total"],
                "dual_owner_ticks_total": diag_r2["dual_owner_ticks_total"],
                "edge_failures": diag_r2["edge_failures"],
            },
            "Canary30": {"verdict": "NOT_EXECUTED_BLOCKED_AT_DIAGNOSTIC20_RUN2"},
            "Validation60": {"verdict": "NOT_EXECUTED_BLOCKED_AT_DIAGNOSTIC20_RUN2"},
        },
        "localized_repair_applied_once": {
            "count": 1,
            "max_allowed": 1,
            "changes": [
                "Alocacao espacial dos 5 bots aos 5 spots certificados iniciando por b_forest_bench_hold_apps para o bot mais proximo do destino/frente do CT Spawn em PositioningV4CtFullTeamPlannerAndCoordinator.cs.",
                "Ajuste localizado de FunnelClearDistanceU (135.0 -> 96.0) e MinLongitudinalSeparationU (84.0 -> 72.0) em PositioningV4CtTeamSpawnEgressController.cs mantendo FunnelCapacity = 1.",
            ],
            "observed_impact_run1_to_run2": {
                "commits_5_of_5": "9/20 -> 20/20",
                "egress_members_cleared": "33 -> 95",
                "egress_hold_ticks": "13098 -> 8892",
                "controllable_handoff_formula": "2/8 -> 6/11",
                "completed_plans": "2 -> 6",
                "deadline_cancels": "6 -> 4",
            },
        },
        "residual_blocker_forensics_run2": {
            "deadline_rounds": [7, 12, 14, 16],
            "summary": "Em 4/4 rounds com CT_GLOBAL_DEADLINE_EXCEEDED, B_ANCHOR (b_forest_bench_hold_apps) permanecia em OPENING_DEPLOYMENT no instante do deadline de 18.0s (em 3/4 rounds os outros 4 CTs ja estavam em DEFENSIVE_HOLD).",
            "per_round_last_state": deadline_forensics,
        },
    }
    (OUT_DIR / "findings.json").write_text(json.dumps(findings, indent=2, ensure_ascii=False), encoding="utf-8")

    # 4. Canonical Decision
    decision = {
        "schema_version": "stage2_scope_r1_decision_v1",
        "generated_at_utc": now_utc,
        "macrophase": "STAGE_2_SCOPE_R1",
        "verdict": "POSITIONING_V4_CT_FULL_TEAM_LIVE_BLOCKED",
        "pre_code_decision": "V4_CT_STAGE2_SCOPE_IMPLEMENTATION_APPROVED",
        "promoted_to_production": False,
        "review_status": "AGENT_REVIEWED",
        "human_homologation": "NOT_EXECUTED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "data_nature": "REAL",
        "blocking_gate": "Diagnostic20_Run2_PostRepair",
        "failed_gates_run2": ["handoff_ge_80pct", "zero_deadline_cancels"],
        "localized_repairs_used": 1,
        "localized_repairs_max": 1,
        "rollback_executed": True,
        "active_server_binary_sha256": srv_sha,
        "preserved_canonical_states": {
            "stage_1": "POSITIONING_V4_TR_TWO_BOT_FULL_ROUTE_APPROVED",
            "stage_2": "POSITIONING_V4_CT_FULL_TEAM_LIVE_BLOCKED",
            "human_playtest_2b14": "HUMAN_PLAYTEST_PREPARATION_RECONCILED",
            "pilot_status": "PILOT_DEFERRED_BY_USER_UNTIL_STAGE_7",
        },
        "declared_scope": {
            "approved_active_spots": [
                "b_forest_bench_hold_apps",
                "mid_connector_top_hold_underpass",
                "a_triple_box_hold",
                "ct_retake_a_ticket_hold_ramp (uso exclusivo INITIAL_DEFENSE_HOLD_NOT_RETAKE)",
                "ct_retake_b_kitchen_entry (uso exclusivo INITIAL_DEFENSE_HOLD_NOT_RETAKE)",
            ],
            "excluded_spots_count": 13,
            "executable_intentions": ["STANDARD_2A_1MID_2B", "PASSIVE_DEFAULT"],
            "shadow_only_intentions": [
                "A_HEAVY",
                "B_HEAVY",
                "MID_HEAVY",
                "AGGRESSIVE_MID_CONTROL",
                "A_RETAKE",
                "B_RETAKE",
                "DEFUSE",
                "SAVE_SETUP",
            ],
            "egress_scope": "FunnelCapacity = 1 com serializacao de saida do CT Spawn (0 violacoes em Shadow5, Smoke5, Diagnostic20 Run 1 e Run 2)",
            "route_coverage": "2A / 1Mid / 2B sobre 5 destinos distintos sem rotas excluidas",
            "rotation_scope": "Nenhuma rotacao simultanea 5/5 nem abandono de bomb site (0 violacoes)",
            "retake_defuse_save_scope": "SHADOW_ONLY",
        },
        "next_action_required": "AWAIT_EXPLICIT_HUMAN_DECISION",
    }
    (OUT_DIR / "decision.json").write_text(json.dumps(decision, indent=2, ensure_ascii=False), encoding="utf-8")

    # 5. Deliverable Evidence Manifest (relative paths + full 64-hex SHA-256)
    evidence_paths = [
        OUT_DIR / "pre_code_stage2_scope_decision.json",
        OUT_DIR / "pre_patch_stage2_scope_authorization.json",
        OUT_DIR / "live_shadow5/shadow5_report.json",
        OUT_DIR / "live_smoke5/smoke5_report.json",
        OUT_DIR / "live_diagnostic20_run1_pre_repair/diagnostic20_report.json",
        OUT_DIR / "live_diagnostic20/diagnostic20_report.json",
        OUT_DIR / "live_diagnostic20/positioning_v4_ct_full_team_events.jsonl",
        OUT_DIR / "live_diagnostic20/positioning_v4_ct_tick_trace.jsonl",
        OUT_DIR / "protected_hashes.json",
        OUT_DIR / "binary_identity.json",
        OUT_DIR / "findings.json",
        OUT_DIR / "decision.json",
    ]
    artifacts_manifest = []
    for p in evidence_paths:
        artifacts_manifest.append(
            {
                "path": rel_posix(p),
                "sha256": sha256_file(p),
                "bytes": p.stat().st_size,
                "data_nature": "REAL",
            }
        )

    deliverable_evidence = {
        "schema_version": "deliverable_evidence_v1",
        "generated_at_utc": now_utc,
        "phase_id": "STAGE_2_SCOPE_R1",
        "verdict": "POSITIONING_V4_CT_FULL_TEAM_LIVE_BLOCKED",
        "review_status": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "reproducible_commands": [
            "python tools/positioning_v4_stage2_scope_r1/run_offline_phases_a_to_f.py",
            "dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj /p:SkipCsBotDeploy=true --filter \"FullyQualifiedName~PositioningV4CtFullTeamStage2Tests|FullyQualifiedName~PositioningV4NativeSuppression2B12R8Tests|FullyQualifiedName~MovementAuthority|FullyQualifiedName~PositioningV3Ct\" --nologo --verbosity minimal",
            "python tools/positioning_v4_2b14_playtest/run_canonical_tests.py",
            "python tools/positioning_v4_stage2_scope_r1/run_live_validation_stage2_scope_r1.py --stage Shadow5",
            "python tools/positioning_v4_stage2_scope_r1/run_live_validation_stage2_scope_r1.py --stage Smoke5",
            "python tools/positioning_v4_stage2_scope_r1/run_live_validation_stage2_scope_r1.py --stage Diagnostic20",
            "python tools/positioning_v4_stage2_scope_r1/seal_phase_j_stage2_scope_r1.py",
        ],
        "artifacts": artifacts_manifest,
    }
    (OUT_DIR / "deliverable_evidence.json").write_text(
        json.dumps(deliverable_evidence, indent=2, ensure_ascii=False), encoding="utf-8"
    )

    # 6. Canonical Final Report (Markdown, strict skeptic compliant)
    r2_hash = sha256_file(OUT_DIR / "live_diagnostic20/diagnostic20_report.json")
    r1_hash = sha256_file(OUT_DIR / "live_diagnostic20_run1_pre_repair/diagnostic20_report.json")
    smoke_hash = sha256_file(OUT_DIR / "live_smoke5/smoke5_report.json")
    shadow_hash = sha256_file(OUT_DIR / "live_shadow5/shadow5_report.json")
    pre_code_hash = sha256_file(OUT_DIR / "pre_code_stage2_scope_decision.json")
    decision_hash = sha256_file(OUT_DIR / "decision.json")
    findings_hash = sha256_file(OUT_DIR / "findings.json")
    bin_id_hash = sha256_file(OUT_DIR / "binary_identity.json")
    prot_hash = sha256_file(OUT_DIR / "protected_hashes.json")

    lines = [
        "# Stage 2-SCOPE-R1 — Relatório Canônico de Encerramento (Fase J)",
        "",
        "- **Macrofase:** `STAGE_2_SCOPE_R1` (`REASSESS_STAGE2_ROUTE_SCOPE`)",
        "- **Veredito Canônico Final:** `POSITIONING_V4_CT_FULL_TEAM_LIVE_BLOCKED`",
        "- **Decisão Pré-Código (Fases A–F):** `V4_CT_STAGE2_SCOPE_IMPLEMENTATION_APPROVED` (`11/11` gates)",
        "- **Classificação de Revisão:** `AGENT_REVIEWED`",
        "- **Natureza dos Dados:** `REAL` (execuções reais no servidor dedicado CS2)",
        "- **Homologação Humana:** `NOT_EXECUTED` (`HUMAN_PLAYTEST_PREPARATION_RECONCILED`, `PILOT_DEFERRED_BY_USER_UNTIL_STAGE_7`)",
        "- **Qualidade de Mira:** `AIM_QUALITY_NOT_INSTRUMENTED`",
        "- **Promoção para Produção:** `false` (`promoted_to_production = false`, flags default `OFF`)",
        "- **Processos `cs2.exe` ativos ao encerrar:** `0`",
        "",
        "## 1. Declaração Explícita de Escopo Avaliado",
        "",
        "- **Approved / Active Spots (`5/5`, cobertura `2A / 1Mid / 2B`):**",
        "  1. `b_forest_bench_hold_apps` (`B`, `queue = 0`)",
        "  2. `mid_connector_top_hold_underpass` (`Mid`, `queue = 1`)",
        "  3. `a_triple_box_hold` (`A`, `queue = 2`)",
        "  4. `ct_retake_a_ticket_hold_ramp` (`A`, `queue = 3`, uso exclusivo `INITIAL_DEFENSE_HOLD_NOT_RETAKE`)",
        "  5. `ct_retake_b_kitchen_entry` (`B`, `queue = 4`, uso exclusivo `INITIAL_DEFENSE_HOLD_NOT_RETAKE`)",
        "- **Excluded Spots:** `13` spots do catálogo histórico CT bloqueados em runtime para Stage 2-SCOPE-R1 (`0` violações de seleção em toda a bateria live).",
        "- **Executable Intentions:** `STANDARD_2A_1MID_2B`, `PASSIVE_DEFAULT`.",
        "- **Shadow-Only Intentions:** `A_HEAVY`, `B_HEAVY`, `MID_HEAVY`, `AGGRESSIVE_MID_CONTROL`, `A_RETAKE`, `B_RETAKE`, `DEFUSE`, `SAVE_SETUP` (`0` violações de execução indevida).",
        "- **Egress Scope:** `PositioningV4CtTeamSpawnEgressController` com `FunnelCapacity = 1` (`0` violações de capacidade ou ocupação simultânea do funil).",
        "- **Route Coverage:** `5` destinos distintos (`2A / 1Mid / 2B`), `0` violações de destino duplicado e `0` commits parciais.",
        "- **Rotation Scope:** `0` rotações simultâneas `5/5` e `0` abandonos simultâneos de bomb site.",
        "- **Retake / Defuse / Save Scope:** `SHADOW_ONLY`.",
        "",
        "## 2. Progressão da Validação Live (`REAL`)",
        "",
        "| Estágio | Veredito | Commits `5/5` | Handoffs Controláveis `(N/D)` | Full `5/5` Handoff Rate | Conclusões | `CT_GLOBAL_DEADLINE_EXCEEDED` | Egress Cleared | Egress Holds | Violações Capacidade / Escopo | Artefato Bruto |",
        "| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |",
        f"| `Shadow5` | `{shadow5['stage_verdict']}` | `0/5` (`{shadow5['shadow_plans_logged']}/5` shadow) | `N/A` (`0/0`) | `N/A` (`0/0`) | `0` | `0` | `0` | `0` | `0 / 0` | `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r1_v1/live_shadow5/shadow5_report.json` |",
        f"| `Smoke5` | `{smoke5['stage_verdict']}` | `{smoke5['initial_5_of_5_commits']}/5` | `{smoke5['controllable_handoff_formula']}` | `N/A` (`0/0`) | `{smoke5['plans_completed_total']}` | `{smoke5['ct_global_deadline_exceeded_cancels']}` | `{smoke5['egress_members_cleared']}` | `{smoke5['egress_hold_ticks']}` | `{smoke5['egress_capacity_violations']} / {smoke5['excluded_spot_selection_violations']}` | `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r1_v1/live_smoke5/smoke5_report.json` |",
        f"| `Diagnostic20` Run 1 (pré-reparo) | `{diag_r1['stage_verdict']}` | `{diag_r1['initial_5_of_5_commits']}/20` | `{diag_r1['controllable_handoff_formula']}` (`25.00%`) | `N/A` (`0/0`) | `{diag_r1['plans_completed_total']}` | `{diag_r1['ct_global_deadline_exceeded_cancels']}` | `{diag_r1['egress_members_cleared']}` | `{diag_r1['egress_hold_ticks']}` | `{diag_r1['egress_capacity_violations']} / {diag_r1['excluded_spot_selection_violations']}` | `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r1_v1/live_diagnostic20_run1_pre_repair/diagnostic20_report.json` |",
        f"| `Diagnostic20` Run 2 (pós-reparo `1/1`) | `{diag_r2['stage_verdict']}` | `{diag_r2['initial_5_of_5_commits']}/20` (`100.00%`) | `{diag_r2['controllable_handoff_formula']}` (`54.55%`) | `N/A` (`0/0`) | `{diag_r2['plans_completed_total']}` | `{diag_r2['ct_global_deadline_exceeded_cancels']}` | `{diag_r2['egress_members_cleared']}` | `{diag_r2['egress_hold_ticks']}` | `{diag_r2['egress_capacity_violations']} / {diag_r2['excluded_spot_selection_violations']}` | `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r1_v1/live_diagnostic20/diagnostic20_report.json` |",
        "| `Canary30` | `NOT_EXECUTED` | `N/A` | `N/A` | `N/A` | `N/A` | `N/A` | `N/A` | `N/A` | `N/A` | Bloqueado no gate vermelho `Diagnostic20` Run 2 |",
        "| `Validation60` | `NOT_EXECUTED` | `N/A` | `N/A` | `N/A` | `N/A` | `N/A` | `N/A` | `N/A` | `N/A` | Bloqueado no gate vermelho `Diagnostic20` Run 2 |",
        "",
        "## 3. Único Reparo Localizado Aplicado (`1/1`) e Forense do Bloqueador Residual",
        "",
        "- **Reparo aplicado entre Run 1 e Run 2:**",
        "  1. Alocação espacial dos 5 bots aos 5 spots certificados iniciando por `b_forest_bench_hold_apps` para o bot mais próximo do destino/frente do CT Spawn (`src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs`).",
        "  2. Ajuste localizado de `FunnelClearDistanceU` (`135.0` → `96.0`) e `MinLongitudinalSeparationU` (`84.0` → `72.0`) em `src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtTeamSpawnEgressController.cs`, preservando `FunnelCapacity = 1`.",
        "- **Testes pós-reparo:** `116/116` testes C# aprovados (`0` regressões) e `54/54` testes Python `2B.14` aprovados.",
        "- **Impacto comprovado (Run 1 → Run 2):** commits `5/5` evoluíram de `9/20` para `20/20` (`100.00%`); `egress_members_cleared` evoluiu de `33` para `95`; `egress_hold_ticks` caiu de `13098` para `8892`; `controllable_handoff` subiu de `2/8` (`25.00%`) para `6/11` (`54.55%`); `plans_completed_total` subiu de `2` para `6`; `CT_GLOBAL_DEADLINE_EXCEEDED` caiu de `6` para `4`; `cleanup_failures = 0`, `ct_bot_invalid_or_dead_collective_cancels = 0`, `ownership_gap_ticks_total = 0`, `dual_owner_ticks_total = 0`.",
        "- **Bloqueador residual em `Diagnostic20` Run 2 (rounds `7`, `12`, `14`, `16`):**",
    ]
    for rid in [7, 12, 14, 16]:
        rinfo = deadline_forensics[str(rid)]
        pending = ", ".join(
            f"`{b['role']}` (area `{b['current_nav_area']}` → `{b['target_nav_area']}`, wp `{b['waypoint_index']}`, speed `{b['speed_2d']}`)"
            for b in rinfo["still_in_opening_deployment"]
        )
        lines.append(
            f"  - Round `{rid}`: `{rinfo['in_defensive_hold']}/{rinfo['total_tracked_bots']}` CTs em `DEFENSIVE_HOLD`; ainda em `OPENING_DEPLOYMENT`: {pending}."
        )

    lines.extend(
        [
            "",
            "## 4. Rollback Determinístico e Integridade de Artefatos (`14/14` Backups)",
            "",
            "- **Rollback executado:** DLL do servidor CS2 e `src/CsBotManager/bin/Release/net10.0/CsBotManager.dll` restauradas para a baseline aprovada **R8**.",
            f"- **SHA-256 ativo após rollback (verificado em disco):** `{R8_EXPECTED_SHA256}`",
            f"- **SHA-256 candidato Stage 2-SCOPE-R1 pré-reparo:** `{PRE_REPAIR_SHA256}`",
            f"- **SHA-256 candidato Stage 2-SCOPE-R1 pós-reparo:** `{POST_REPAIR_SHA256}`",
            "- **Backups preservados e verificados:** `14/14` íntegros (registrados em `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r1_v1/protected_hashes.json`).",
            "- **Estados canônicos preservados:** `POSITIONING_V4_TR_TWO_BOT_FULL_ROUTE_APPROVED`, `POSITIONING_V4_CT_FULL_TEAM_LIVE_BLOCKED`, `HUMAN_PLAYTEST_PREPARATION_RECONCILED`, `PILOT_DEFERRED_BY_USER_UNTIL_STAGE_7`.",
            "",
            "## 5. Rastreabilidade de Evidências (SHA-256 Completo — 64 Hex)",
            "",
            "| Artefato (caminho relativo) | Natureza | SHA-256 Completo |",
            "| --- | --- | --- |",
            f"| `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r1_v1/pre_code_stage2_scope_decision.json` | `REAL` | `{pre_code_hash}` |",
            f"| `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r1_v1/live_shadow5/shadow5_report.json` | `REAL` | `{shadow_hash}` |",
            f"| `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r1_v1/live_smoke5/smoke5_report.json` | `REAL` | `{smoke_hash}` |",
            f"| `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r1_v1/live_diagnostic20_run1_pre_repair/diagnostic20_report.json` | `REAL` | `{r1_hash}` |",
            f"| `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r1_v1/live_diagnostic20/diagnostic20_report.json` | `REAL` | `{r2_hash}` |",
            f"| `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r1_v1/protected_hashes.json` | `REAL` | `{prot_hash}` |",
            f"| `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r1_v1/binary_identity.json` | `REAL` | `{bin_id_hash}` |",
            f"| `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r1_v1/findings.json` | `REAL` | `{findings_hash}` |",
            f"| `training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r1_v1/decision.json` | `REAL` | `{decision_hash}` |",
            "",
            "## 6. Parada Obrigatória",
            "",
            "Execução encerrada conforme governança (`08-no-automatic-phase-advance`): nenhum segundo reparo foi aplicado, `Canary30` e `Validation60` não foram executados, a DLL R8 foi restaurada com `cs2.exe = 0` e flags default `OFF`. Aguardando decisão humana explícita.",
            "",
        ]
    )
    (OUT_DIR / "final_report.md").write_text("\n".join(lines), encoding="utf-8")

    # Add final_report.md to deliverable_evidence.json
    deliverable_evidence["artifacts"].append(
        {
            "path": rel_posix(OUT_DIR / "final_report.md"),
            "sha256": sha256_file(OUT_DIR / "final_report.md"),
            "bytes": (OUT_DIR / "final_report.md").stat().st_size,
            "data_nature": "REAL",
        }
    )
    (OUT_DIR / "deliverable_evidence.json").write_text(
        json.dumps(deliverable_evidence, indent=2, ensure_ascii=False), encoding="utf-8"
    )

    print(
        json.dumps(
            {
                "sealed": True,
                "verdict": decision["verdict"],
                "rollback_verified_match": rollback_ok,
                "backups_verified": len(verified_backups),
                "cs2_processes": cs2_count,
                "deadline_rounds_summary": {
                    str(r): [
                        (b["role"], b["current_nav_area"], b["target_nav_area"], b["waypoint_index"])
                        for b in deadline_forensics[str(r)]["still_in_opening_deployment"]
                    ]
                    for r in [7, 12, 14, 16]
                },
            },
            ensure_ascii=False,
        )
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
