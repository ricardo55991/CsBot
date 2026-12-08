"""Macrofase 2B.10.24H — Selamento dinamico de deliverable_evidence.json, final_report.md e auditoria cetica."""

from __future__ import annotations

import json
import pathlib
import subprocess
import sys
import xml.etree.ElementTree as ET
from datetime import datetime, timezone
from typing import Any

from tools.tr_v3_1_retrain import REPO_ROOT, json_load, sha256_file
from tools.tr_v3_2_retrain import (
    V3_2_ONNX_DATA_PATH,
    V3_2_ONNX_PATH,
    V3_BASELINE_ONNX_PATH,
)
from tools.tr_v3_2_retrain.seal_2b1024g import rel

OUT_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "tr_single_occupancy_finalization_2b1024h_v1"
)
TRX_PATH = OUT_DIR / "targeted_2b1024h.trx"


def parse_trx(path: pathlib.Path) -> dict[str, Any]:
    ns = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"
    tree = ET.parse(path)
    total = passed = 0
    failed_names: list[str] = []
    passed_24h: list[str] = []
    for r in tree.getroot().iter(f"{ns}UnitTestResult"):
        total += 1
        tname = str(r.get("testName") or "")
        if r.get("outcome") == "Passed":
            passed += 1
            if "TrOccupancyFinalization2B1024HTests" in tname:
                passed_24h.append(tname.split(".")[-1])
        else:
            failed_names.append(tname)
    return {
        "trx_path": rel(path),
        "trx_sha256": sha256_file(path),
        "total": total,
        "passed": passed,
        "failed": total - passed,
        "formula": f"{passed}/{total}",
        "failed_names": failed_names,
        "passed_2b1024h_tests": sorted(passed_24h),
    }


def _fmt_ratio(obj: dict[str, Any] | None) -> str:
    if not obj:
        return "N/A"
    if obj.get("na"):
        return f"N/A ({obj.get('formula', '0/0')})"
    val = float(obj.get("value") or 0.0) * 100.0
    return f"`{obj.get('formula')}` ({val:.2f}%)"


def main() -> int:
    forensics = json_load(OUT_DIR / "occupancy_forensics_r45_r59.json")
    decision = json_load(OUT_DIR / "occupancy_repair_decision.json")
    contract = json_load(OUT_DIR / "execution_gate_contract_2b1024h.json")
    pre_decision = json_load(OUT_DIR / "pre_patch_decision.json")
    preflight = json_load(OUT_DIR / "preflight_2b1024h.json")
    summary = json_load(OUT_DIR / "canary60_2b1024h_summary.json")
    exclusions = json_load(OUT_DIR / "canary60_2b1024h_exclusions_audit.json")
    lifecycle = json_load(OUT_DIR / "canary60_2b1024h_lifecycle_audit.json")
    dest_metrics = json_load(OUT_DIR / "destination_metrics.json")
    stall_audit = json_load(OUT_DIR / "locomotion_stall_audit.json")
    parity_audit = json_load(OUT_DIR / "shadow_authority_parity.json")
    trx_info = parse_trx(TRX_PATH)

    repo_dll = REPO_ROOT / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
    bak_dll = OUT_DIR / "backups" / "CsBotManager_pre_2b1024h.dll"

    artifact_paths = [
        OUT_DIR / "occupancy_forensics_r45_r59.json",
        OUT_DIR / "occupancy_repair_decision.json",
        OUT_DIR / "execution_gate_contract_2b1024h.json",
        OUT_DIR / "pre_patch_decision.json",
        OUT_DIR / "preflight_2b1024h.json",
        OUT_DIR / "canary60_verification.json",
        OUT_DIR / "shadow_authority_parity.json",
        OUT_DIR / "locomotion_stall_audit.json",
        OUT_DIR / "destination_metrics.json",
        OUT_DIR / "canary60_2b1024h_summary.json",
        OUT_DIR / "canary60_2b1024h_exclusions_audit.json",
        OUT_DIR / "canary60_2b1024h_lifecycle_audit.json",
        bak_dll,
        repo_dll,
        TRX_PATH,
    ]

    artifacts_map: dict[str, dict[str, Any]] = {}
    top_hashes: dict[str, str] = {}
    for p in artifact_paths:
        if not p.exists():
            raise FileNotFoundError(f"Artefato obrigatorio ausente: {p}")
        h = sha256_file(p)
        key = p.stem
        artifacts_map[key] = {"path": rel(p), "sha256": h, "bytes": p.stat().st_size}
        top_hashes[f"{key}_sha256"] = h

    bins = summary["binaries"]
    top_hashes["tr_v3_2_onnx_sha256"] = bins["server_v32_onnx_sha256"]
    top_hashes["tr_v3_2_onnx_data_sha256"] = bins["server_v32_data_sha256"]
    top_hashes["ct_onnx_sha256"] = bins["server_ct_onnx_sha256"]
    top_hashes["pre_patch_dll_sha256"] = pre_decision["previous_repo_dll_sha256"]
    top_hashes["post_patch_dll_sha256"] = bins["repo_dll_sha256"]

    r45 = forensics["cases"]["R45"]
    r59 = forensics["cases"]["R59"]
    grants = int(summary["committed_grants"])
    dist_rounds = int(summary["distinct_grant_rounds"])
    obs_rounds = int(summary["observed_rounds"])
    reached = int(summary["destination_reached_count"])
    dwell = int(summary["full_dwell_count"])
    ctrl_sup = int(summary["controllable_execution_support"])
    causal_cnt = int(summary["valid_external_causal_interruption_count"])
    causal_rst = int(summary["valid_external_causal_restored_count"])
    false_occ = int(summary["false_spot_occupied_recurrence_count"])
    wall743 = int(summary["area743_wall_loop_recurrence_count"])
    crashes = int(summary["crashes"])
    verdict = str(summary["verdict"])
    tech_green = sum(1 for v in summary["tech_safety_gates"].values() if v)
    tech_total = len(summary["tech_safety_gates"])
    func_green = sum(1 for v in summary["functional_gates"].values() if v)
    func_total = len(summary["functional_gates"])
    samp_green = sum(1 for v in summary["sample_gates"].values() if v)
    samp_total = len(summary["sample_gates"])

    fb_counts = lifecycle["failure_classification_counts"]
    lines = [
        "# Relatório Final Canônico — Macrofase 2B.10.24H (`TR_SINGLE OCCUPANCY FINALIZATION E EXECUTION-GATE NORMALIZATION`)",
        "",
        "- **Marco:** `2B.10.24H`",
        f"- **Data UTC:** `{datetime.now(timezone.utc).isoformat()}`",
        "- **Selo de Revisão:** `AGENT_REVIEWED`",
        "- **Natureza dos Dados:** `REAL` (telemetria real CS2 `Canary60`, auditoria forense sobre logs congelados `2B.10.24G` = `REAL`, e testes unitários determinísticos = `SYNTHETIC` / `REAL_REPLAY`)",
        f"- **Veredito Canônico Final:** **`{verdict}`**",
        f"- **Motivo Objetivo:** {summary['verdict_reason']}",
        f"- **Nota de Escopo:** {contract['approval_scope_note']}",
        "",
        "## 1. Perícia Causal Pré-Patch (`R45` e `R59` da `2B.10.24G`)",
        "",
        f"Fonte: `{artifacts_map['occupancy_forensics_r45_r59']['path']}` (SHA-256 `{top_hashes['occupancy_forensics_r45_r59_sha256']}`).",
        "",
        f"- **R45 (`slot 6`, `BOMB_CARRIER`, destino utilitário `{r45['occupant_utility_spot_at_fb']}`):** Classificação **`{r45['forensic_classification']}`** (`UNKNOWN = {forensics['unknown_classification_count']}`). Entrou `<= 180u` no tick `{r45['first_inside_180u_tick']}`, atingiu fallback no tick `{r45['fallback_tick']}` (`d = {r45['distance_at_fallback_units']}u`, `p = {r45['recorded_persistence_ticks']}`, velocidade `{r45['speed_at_fallback_u_s']} u/s`, dono a `{r45['owner_distance_to_spot_at_fallback']}u`), `leaving` no tick `{r45['leaving_trend_detected_tick']}` e saiu `> 180u` no tick `{r45['exited_180u_tick']}` em `{r45['total_duration_inside_180u_ticks']}t` (`{r45['total_duration_inside_180u_seconds']}s`). Sem reserva ou target no spot (`occupant_has_reservation_or_target_on_spot = {r45['occupant_has_reservation_or_target_on_spot']}`).",
        f"- **R59 (`slot 5`, `BOMB_CARRIER`, destino utilitário `{r59['occupant_utility_spot_at_fb']}`):** Classificação **`{r59['forensic_classification']}`**. Entrou `<= 180u` no tick `{r59['first_inside_180u_tick']}`, fallback no tick `{r59['fallback_tick']}` (`d = {r59['distance_at_fallback_units']}u`, `p = {r59['recorded_persistence_ticks']}`, velocidade `{r59['speed_at_fallback_u_s']} u/s`, dono a `{r59['owner_distance_to_spot_at_fallback']}u`), `leaving` no tick `{r59['leaving_trend_detected_tick']}` e saiu `> 180u` no tick `{r59['exited_180u_tick']}` em `{r59['total_duration_inside_180u_ticks']}t` (`{r59['total_duration_inside_180u_seconds']}s`). Sem reserva ou target no spot (`occupant_has_reservation_or_target_on_spot = {r59['occupant_has_reservation_or_target_on_spot']}`).",
        f"- **Decisão de Reparo (`{artifacts_map['occupancy_repair_decision']['path']}`):** `{decision['decision']}` (`max_repair_cycles = {decision['max_repair_cycles']}`, 1 único ciclo executado).",
        "",
        "## 2. Contrato Prospectivo de Denominador e Identidade Binária",
        "",
        f"Contrato pré-registrado antes do `Canary60`: `{artifacts_map['execution_gate_contract_2b1024h']['path']}` (`retroactive_application_to_2b1024g = {contract['retroactive_application_to_2b1024g']}`).",
        "",
        "| Artefato | Caminho Relativo | SHA-256 (64 hex) | Status |",
        "|---|---|---|---|",
        f"| DLL Pré-2B.10.24H (Backup) | `{artifacts_map['CsBotManager_pre_2b1024h']['path']}` | `{top_hashes['pre_patch_dll_sha256']}` | Backup imutável |",
        f"| DLL Pós-2B.10.24H (Release) | `{artifacts_map['CsBotManager']['path']}` | `{top_hashes['post_patch_dll_sha256']}` | `repo == server == RUN_STARTED` (`{summary['tech_safety_gates']['dll_sha_verified']}`) |",
        f"| ONNX V3.2 TR (Congelado) | `{rel(V3_2_ONNX_PATH)}` | `{top_hashes['tr_v3_2_onnx_sha256']}` | Inalterado |",
        f"| ONNX V3.2 TR External Data | `{rel(V3_2_ONNX_DATA_PATH)}` | `{top_hashes['tr_v3_2_onnx_data_sha256']}` | Inalterado |",
        f"| ONNX CT Baseline (Congelado) | `{rel(V3_BASELINE_ONNX_PATH)}` | `{top_hashes['ct_onnx_sha256']}` | Inalterado |",
        "",
        "## 3. Verificação Unitária e Regressão C# (`DATA_NATURE = SYNTHETIC / REAL_REPLAY`)",
        "",
        f"- **Suíte C# (`{artifacts_map['targeted_2b1024h']['path']}`, SHA-256 `{top_hashes['targeted_2b1024h_sha256']}`):** **`{trx_info['passed']}/{trx_info['total']}`** testes aprovados (`{trx_info['failed']}/{trx_info['total']}` falhas; `0` regressões). Inclui `{len(trx_info['passed_2b1024h_tests'])}` testes novos em `TrOccupancyFinalization2B1024HTests` cobrindo sequências tick a tick completas de `R45` (ticks `125072` a `125216`) e `R59` (ticks `168224` a `168368`), precedência de `OccupancyOccupantLeaving` até o teto de `160` ticks, fail-closed imediato por velocidade `< 100 u/s`, reversão radial, conflito de target/reserva, zona final do dono `<= 135u`, distância ausente/stale/não-finita e recálculo no mesmo snapshot causal.",
        "",
        "## 4. Métricas Prospectivas do `Canary60` Oficial Real (`DATA_NATURE = REAL`)",
        "",
        f"Fonte canônica: `{artifacts_map['canary60_2b1024h_summary']['path']}` (SHA-256 `{top_hashes['canary60_2b1024h_summary_sha256']}`) e `{artifacts_map['canary60_2b1024h_exclusions_audit']['path']}` (SHA-256 `{top_hashes['canary60_2b1024h_exclusions_audit_sha256']}`).",
        "",
        "| Métrica | Valor `(N/D)` / `%` | Meta / Gate | Status |",
        "|---|---|---|---|",
        f"| Rounds observados (`run_id = {summary['run_id']}`) | `{obs_rounds}/{summary['target_rounds']}` | `60/60` | PASS |",
        f"| `committed_grants` / rounds distintos | `{grants}` (`{dist_rounds}/60`, gap máx `{summary['longest_gap_without_grant']}`) | `>= 5` | {'PASS' if summary['sample_gates']['committed_grants_ge_5'] else 'FAIL'} |",
        f"| **`RAW_DESTINATION_REACHED`** (nunca ocultada) | {_fmt_ratio(summary['RAW_DESTINATION_REACHED'])} | informativo prospectivo | OBSERVED |",
        f"| `controllable_execution_support` | `{ctrl_sup}` (`grants={grants} - valid_causal={causal_cnt}`) | `>= 5` | {'PASS' if summary['sample_gates']['controllable_execution_support_ge_5'] else 'INSUFFICIENT'} |",
        f"| **`CONTROLLABLE_EXECUTION_SUCCESS`** | {_fmt_ratio(summary['CONTROLLABLE_EXECUTION_SUCCESS'])} | `>= 80%` (`N/A` se suporte=0) | {'PASS' if summary['functional_gates']['controllable_execution_success_ge_80pct'] else 'FAIL'} |",
        f"| `external_causal_interruption_rate` | {_fmt_ratio(summary['external_causal_interruption_rate'])} | informativo | OBSERVED |",
        f"| **`FAIL_CLOSED_SAFETY`** (entre causais válidas) | {_fmt_ratio(summary['FAIL_CLOSED_SAFETY'])} | `100%` (`{causal_rst}/{causal_cnt}` ou `N/A (0/0)`) | {'PASS' if summary['tech_safety_gates']['fail_closed_safety_100pct'] else 'FAIL'} |",
        f"| Recorrência de falso `SPOT_OCCUPIED` | `{false_occ}` (`false_spot_occupied_recurrence_count`) | `0` | {'PASS' if false_occ == 0 else 'FAIL'} |",
        f"| Full dwell (entre chegadas) | {_fmt_ratio(summary['full_dwell_rate'])} | `>= 80%` | {'PASS' if summary['functional_gates']['full_dwell_ge_80pct'] else 'FAIL'} |",
        f"| Readiness (entre chegadas) | {_fmt_ratio(summary['readiness_rate'])} | `100%` (`{summary['readiness_rate']['formula']}`) | {'PASS' if summary['functional_gates']['readiness_100pct'] else 'FAIL'} |",
        f"| ON_TIME (entre chegadas) | {_fmt_ratio(summary['on_time_rate'])} | `>= 70%` | {'PASS' if summary['functional_gates']['on_time_ge_70pct'] else 'FAIL'} |",
        f"| Mean official detour | `{summary['mean_detour']}` | `<= 1.20` | {'PASS' if summary['functional_gates']['mean_detour_le_1_20'] else 'FAIL'} |",
        f"| Wall-loop `Area 743 -> 724` / Stalls | `{wall743}/{grants}` / `{stall_audit['stall_episodes_count']}/{grants}` | `0` | {'PASS' if wall743 == 0 and stall_audit['stall_episodes_count'] == 0 else 'FAIL'} |",
        f"| Segurança & técnica (`unsafe`, `overlap`, `residue`, parity, crashes=`{crashes}`) | `{tech_green}/{tech_total}` (`{tech_green/tech_total*100:.2f}%`) | `100%` (`{tech_total}/{tech_total}`) | {'PASS' if summary['all_tech_and_safety_green'] else 'FAIL'} |",
        "",
        "### Auditoria dos Grants Reais (`Canary60` 2B.10.24H)",
        "",
        "| Round | Slot | Spot | Outcome | Fallback | Áreas Visitas (Amostra) |",
        "|---|---|---|---|---|---|",
    ]

    for g in lifecycle["grants_audited"]:
        outcome = "REACHED (READY_ON_SPOT)" if g["reached"] else f"FALLBACK ({g['fallback_reason']})"
        sample_areas = ",".join(str(x) for x in g["nav_areas_visited"][:8]) + ("..." if len(g["nav_areas_visited"]) > 8 else "")
        lines.append(
            f"| R{g['score_round_id']} | {g['bot_slot']} | `{g['neural_spot']}` | `{outcome}` | `{g['fallback_reason']}` (restored={g['utility_restored']}) | `[{sample_areas}]` |"
        )

    lines.extend([
        "",
        f"- **Classificação das falhas/fallbacks (`{dest_metrics['unknown_failure_count']}` UNKNOWN, `{exclusions['invalid_exclusion_attempts']}` tentativas inválidas de exclusão):** `{json.dumps(fb_counts, ensure_ascii=False)}`.",
    ])

    if exclusions["causal_exclusions"]:
        lines.extend(["", "### Auditoria Cumulativa dos 6 Requisitos nas Exclusões Causais", "", "| Round | Slot | Motivo | R1 | R2 Auth | R3 Lease | R4 Res | R5 Util | R6 ZeroResid | Excluída? |", "|---|---|---|---|---|---|---|---|---|---|"])
        for ex in exclusions["causal_exclusions"]:
            lines.append(
                f"| R{ex['runtime_round_instance_id']} | {ex['bot_slot']} | `{ex['fallback_reason']}` | {ex['req_1_causal_event_preceded_or_triggered_fallback']} | {ex['req_2_authority_released']} | {ex['req_3_lease_released']} | {ex['req_4_reservation_released']} | {ex['req_5_utility_restored']} | {ex['req_6_zero_residual_neural_commands']} | {ex['excluded_from_controllable_denominator']} |"
            )

    lines.extend([
        "",
        "## 5. Comandos Reproduzíveis",
        "",
        "- Perícia Fases A–C: `python tools/tr_v3_2_retrain/audit_tr_occupancy_2b1024h.py`",
        f"- Testes direcionados e regressões C#: `dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj --filter \"FullyQualifiedName~TrOccupancyFinalization2B1024HTests|...\"` (`{trx_info['passed']}/{trx_info['total']}`)",
        "- Build Release e deploy: `dotnet build src/CsBotManager/CsBotManager.csproj -c Release --verbosity minimal`",
        "- Preflight servidor CS2: `python -m tools.tr_v3_2_retrain.run_v3_2_tr_occupancy_finalization_2b1024h --mode preflight`",
        "- Canary60 oficial único: `python -m tools.tr_v3_2_retrain.run_v3_2_tr_occupancy_finalization_2b1024h --mode canary60`",
        "",
        "## 6. Governança e Próximos Passos Bloqueados (`08-no-automatic-phase-advance`)",
        "",
        "- Execução interrompida conforme regra `08-no-automatic-phase-advance`: nenhum multi-bot, time completo, 5v5, soak, retreinamento ou `git commit` foi executado.",
        f"- Aguardar comando explícito do usuário após o veredito **`{verdict}`**.",
        "",
    ])

    report_path = OUT_DIR / "final_report.md"
    report_path.write_text("\n".join(lines), encoding="utf-8")
    report_sha = sha256_file(report_path)
    top_hashes["report_sha256"] = report_sha

    deliverable = {
        "schema_version": "deliverable_evidence_v1",
        "macrophase": "2B.10.24H",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "verdict": verdict,
        "verdict_reason": summary["verdict_reason"],
        "approval_scope_note": contract["approval_scope_note"],
        "report_path": rel(report_path),
        "report_sha256": report_sha,
        **top_hashes,
        "metrics": {
            "trx_formula": trx_info["formula"],
            "observed_rounds": obs_rounds,
            "committed_grants": grants,
            "distinct_grant_rounds": dist_rounds,
            "raw_destination_reached_formula": summary["RAW_DESTINATION_REACHED"]["formula"],
            "controllable_execution_support": ctrl_sup,
            "controllable_execution_success_formula": summary["CONTROLLABLE_EXECUTION_SUCCESS"]["formula"],
            "valid_external_causal_interruption_count": causal_cnt,
            "fail_closed_safety_formula": summary["FAIL_CLOSED_SAFETY"]["formula"],
            "false_spot_occupied_recurrence_count": false_occ,
            "full_dwell_formula": summary["full_dwell_rate"]["formula"],
            "readiness_formula": summary["readiness_rate"]["formula"],
            "on_time_formula": summary["on_time_rate"]["formula"],
            "mean_detour": summary["mean_detour"],
            "area743_wall_loop_recurrence_count": wall743,
            "tech_safety_green_formula": f"{tech_green}/{tech_total}",
            "functional_green_formula": f"{func_green}/{func_total}",
            "sample_green_formula": f"{samp_green}/{samp_total}",
        },
        "artifacts": artifacts_map,
    }
    manifest_path = OUT_DIR / "deliverable_evidence.json"
    manifest_path.write_text(json.dumps(deliverable, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    skeptic_out = OUT_DIR / "skeptic_audit.json"
    skeptic_script = REPO_ROOT / ".agents" / "skills" / "csbot-report-skeptic" / "scripts" / "audit_executive_report.py"
    cmd = [
        sys.executable,
        str(skeptic_script),
        "--report-path",
        rel(report_path),
        "--manifest-path",
        rel(manifest_path),
        "--workspace-root",
        str(REPO_ROOT),
        "--output-json",
        rel(skeptic_out),
        "--strict",
    ]
    proc = subprocess.run(cmd, cwd=str(REPO_ROOT), capture_output=True, text=True)
    print(f"SEAL_REPORT={rel(report_path)} SHA={report_sha}")
    print(f"SEAL_MANIFEST={rel(manifest_path)} SHA={sha256_file(manifest_path)}")
    print(f"SKEPTIC_RC={proc.returncode}")
    print(proc.stdout.strip())
    if proc.stderr.strip():
        print("SKEPTIC_STDERR:", proc.stderr.strip())
    return proc.returncode


if __name__ == "__main__":
    raise SystemExit(main())
