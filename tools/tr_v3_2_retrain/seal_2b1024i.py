"""Macrofase 2B.10.24I — Selamento dinamico, final_report.md, deliverable_evidence.json e auditoria cetica."""

from __future__ import annotations

import json
import pathlib
import subprocess
import sys
from datetime import datetime, timezone
from typing import Any

from tools.tr_v3_1_retrain import REPO_ROOT, json_load, sha256_file
from tools.tr_v3_2_retrain.seal_2b1024g import rel

MARCO = "2B.10.24I"
OUT_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "tr_single_adaptive_validation_2b1024i_v1"
)


def _fmt_ratio(obj: dict[str, Any] | None) -> str:
    if not obj:
        return "N/A"
    if obj.get("na"):
        return f"N/A (`{obj.get('formula', '0/0')}`)"
    val = float(obj.get("value") or 0.0) * 100.0
    return f"`{obj.get('formula')}` ({val:.2f}%)"


def _fmt_wilson(w: dict[str, Any] | None) -> str:
    if not w or w.get("na"):
        return "N/A"
    return f"[{float(w['low']) * 100.0:.2f}%, {float(w['high']) * 100.0:.2f}%] (`{w['k']}/{w['n']}`)"


def main() -> int:
    phase_a = json_load(OUT_DIR / "phase_a_integrity.json")
    contract = json_load(OUT_DIR / "execution_gate_contract_2b1024i.json")
    preflight = json_load(OUT_DIR / "preflight_2b1024i.json")

    initial_summary_p = OUT_DIR / "initial_capture_summary.json"
    phase_c_p = OUT_DIR / "phase_c_decision.json"
    final_summary_p = OUT_DIR / "final_capture_summary.json"
    abort_p = OUT_DIR / "phase_b_abort_inconclusive.json"

    candidate_artifacts = [
        OUT_DIR / "phase_a_integrity.json",
        OUT_DIR / "execution_gate_contract_2b1024i.json",
        OUT_DIR / "preflight_2b1024i.json",
        initial_summary_p,
        OUT_DIR / "initial_verification.json",
        OUT_DIR / "initial_parity.json",
        OUT_DIR / "initial_stalls.json",
        OUT_DIR / "initial_destination_metrics.json",
        OUT_DIR / "initial_exclusions_audit.json",
        phase_c_p,
        OUT_DIR / "phase_d_root_cause_forensics.json",
        OUT_DIR / "pre_patch_decision.json",
        OUT_DIR / "backups" / "CsBotManager_pre_2b1024i.dll",
        OUT_DIR / "preflight_repaired_2b1024i.json",
        final_summary_p,
        OUT_DIR / "final_verification.json",
        OUT_DIR / "final_parity.json",
        OUT_DIR / "final_stalls.json",
        OUT_DIR / "final_destination_metrics.json",
        OUT_DIR / "final_exclusions_audit.json",
        abort_p,
    ]
    trx_dir = REPO_ROOT / "tests" / "CsBotManager.Tests" / "TestResults"
    for trx_name in ("phase_a_2b1024i_regressions.trx", "phase_e_pre_patch_repro.trx", "phase_f_full_suite.trx"):
        tp = trx_dir / trx_name
        if tp.exists():
            candidate_artifacts.append(tp)

    repo_dll = REPO_ROOT / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
    candidate_artifacts.append(repo_dll)

    present_artifacts = [p for p in candidate_artifacts if p.exists()]
    artifacts_map: dict[str, dict[str, Any]] = {}
    top_hashes: dict[str, str] = {}
    for p in present_artifacts:
        h = sha256_file(p)
        key = p.stem
        artifacts_map[key] = {"path": rel(p), "sha256": h, "bytes": p.stat().st_size}
        top_hashes[f"{key}_sha256"] = h

    bins = phase_a["binaries"]
    top_hashes["tr_v3_2_onnx_sha256"] = bins["server_v32_onnx_sha256"]
    top_hashes["tr_v3_2_onnx_data_sha256"] = bins["server_v32_data_sha256"]
    top_hashes["ct_onnx_sha256"] = bins["server_ct_onnx_sha256"]

    active_summary = (
        json_load(final_summary_p)
        if final_summary_p.exists()
        else (json_load(initial_summary_p) if initial_summary_p.exists() else None)
    )
    verdict = (
        json_load(abort_p).get("verdict")
        if abort_p.exists() and active_summary is None
        else (active_summary or {}).get("verdict", "POSITIONING_V3_TR_EXECUTION_AUDIT_INCONCLUSIVE")
    )

    report_p = OUT_DIR / "final_report.md"
    deliv_p = OUT_DIR / "deliverable_evidence.json"

    rcon_chk = preflight.get("rcon_cvar_verification") or {}
    rcon_stages_summary = {
        k: {
            "matched": (v or {}).get("all_matched"),
            "observed": (v or {}).get("observed"),
        }
        for k, v in (rcon_chk.get("stages") or {}).items()
    }
    cfg_int = preflight.get("server_cfg_integrity") or {}

    lines: list[str] = [
        "# Relatório Canônico — Macrofase 2B.10.24I (TR_SINGLE Adaptive Validation, Root-Cause & Conditional Repair)",
        "",
        f"- **Data UTC:** `{datetime.now(timezone.utc).isoformat()}`",
        f"- **Veredito Canônico:** `{verdict}`",
        "- **Natureza do Dado:** `REAL` (telemetria autoritativa e shadow do servidor CS2 local)",
        "- **Rótulo de Revisão:** `AGENT_REVIEWED`",
        "- **Escopo:** `TR_SINGLE` (`ONNX TR V3.2`, `CT Utility-only`). Multi-bot e 5v5 não iniciados.",
        "",
        "## 1. Integridade e Preflight CVARs (Fase A + Preflight 3 Marcos)",
        "",
        f"- **Fase A Passed:** `{phase_a['passed']}` (`NEW_REGRESSION = {phase_a['new_regression']}`)",
        f"- **Regressões C#:** `{phase_a['regressions']['csharp']['passed_formula']}` ([phase_a_2b1024i_regressions.trx](file:///{rel(trx_dir / 'phase_a_2b1024i_regressions.trx')}))",
        f"- **Regressões Python:** `{phase_a['regressions']['python']['passed_formula']}`",
        f"- **2B.10.24H Intacta:** `{phase_a['phase_2b1024h_intact']['intact']}`",
        f"- **Configs padrão do servidor intactas:** `{cfg_int.get('server_cfgs_untouched')}` | **Config dedicado (`csbot_adaptive_2b1024i.cfg`) SHA-256:** `{cfg_int.get('adaptive_cfg_sha256')}`",
        f"- **Preflight Passed:** `{preflight['passed']}` (`RunId = {(preflight.get('run_started') or {}).get('RunId')}`)",
        f"- **CVARs Comprovados via RCON (3 marcos):** `{json.dumps(rcon_stages_summary or rcon_chk.get('observed', {}), ensure_ascii=False)}`",
        f"- **CVARs Divergentes:** `{json.dumps(preflight.get('divergent_cvars', {}), ensure_ascii=False)}`",
        "",
    ]

    if abort_p.exists() and not initial_summary_p.exists():
        ab = json_load(abort_p)
        lines.extend([
            "## 2. Interrupção Obrigatória Antes da Captura Oficial (CVAR Sobrescrito)",
            "",
            f"- **Motivo:** `{ab.get('reason')}`",
            f"- **Veredito Canônico:** `{ab.get('verdict')}`",
            "- **Origem da Sobrescrita na Config do Servidor CS2:** `game/csgo/cfg/gamemode_competitive.cfg` -> `gamemode_competitive_server.cfg` / `server.cfg` -> `exec ai_competitive.cfg` (`mp_maxrounds 30`, `mp_match_can_clinch 1`, `mp_halftime 1`, `mp_overtime_enable 1`) executados após `+map de_mirage`.",
            f"- **Lock Oficial Preservado (não criado):** `{not (OUT_DIR / 'adaptive_initial_2b1024i_attempt.lock').exists()}`",
            "",
        ])

    if initial_summary_p.exists():
        ini = json_load(initial_summary_p)
        lines.extend([
            "## 2. Captura Adaptativa Inicial (Fase B & Fase C)",
            "",
            f"- **RunId:** `{ini['run_id']}` | **Stop Reason:** `{ini['stop_reason']}` | **Rounds Observados:** `{ini['observed_rounds']}`",
            f"- **Committed Grants:** `{ini['committed_grants']}` em `{ini['distinct_grant_rounds']}` rounds distintos",
            f"- **Controllable Execution Support:** `{ini['controllable_execution_support']}` (`Valid External Causal = {ini['valid_external_causal_interruption_count']}`)",
            f"- **RAW_DESTINATION_REACHED:** {_fmt_ratio(ini['RAW_DESTINATION_REACHED'])}",
            f"- **CONTROLLABLE_EXECUTION_SUCCESS:** {_fmt_ratio(ini['CONTROLLABLE_EXECUTION_SUCCESS'])} | **Wilson 95%:** {_fmt_wilson(ini.get('controllable_success_wilson_95'))}",
            f"- **FAIL_CLOSED_SAFETY:** {_fmt_ratio(ini['FAIL_CLOSED_SAFETY'])}",
            f"- **External Causal Interruption Rate:** {_fmt_ratio(ini['external_causal_interruption_rate'])}",
            f"- **Decision Case (Fase C):** `{ini['decision_case']}` -> `{ini['verdict']}`",
            "",
        ])

    if active_summary is not None:
        lines.extend([
            "## 3. Métricas Finais Consolidadas, Wilson 95% e Gates",
            "",
            f"- **Stage Final Avaliado:** `{active_summary['stage']}` | **RunId:** `{active_summary['run_id']}` | **Stop Reason:** `{active_summary['stop_reason']}`",
            f"- **Rounds:** `{active_summary['observed_rounds']}` | **Grants:** `{active_summary['committed_grants']}` | **Controllable Support:** `{active_summary['controllable_execution_support']}`",
            f"- **CONTROLLABLE_EXECUTION_SUCCESS:** {_fmt_ratio(active_summary['CONTROLLABLE_EXECUTION_SUCCESS'])} | **Wilson 95%:** {_fmt_wilson(active_summary.get('controllable_success_wilson_95'))}",
            f"- **RAW_DESTINATION_REACHED:** {_fmt_ratio(active_summary['RAW_DESTINATION_REACHED'])}",
            f"- **FAIL_CLOSED_SAFETY:** {_fmt_ratio(active_summary['FAIL_CLOSED_SAFETY'])}",
            f"- **Full Dwell:** {_fmt_ratio(active_summary['full_dwell_rate'])} | **Readiness:** {_fmt_ratio(active_summary['readiness_rate'])} | **ON_TIME:** {_fmt_ratio(active_summary['on_time_rate'])} | **Mean Detour:** `{active_summary['mean_detour']}`",
            f"- **False Transient Occupancy:** `{active_summary['false_spot_occupied_recurrence_count']}` | **Wall-Loop:** `{active_summary['area743_wall_loop_recurrence_count']}` | **Stalls:** `{active_summary['stalls']}` | **Crashes:** `{active_summary['crashes']}`",
            "",
            "### 3.1 Métricas por Spot",
            "",
            "| Spot | Grants | Valid Excl. | Ctrl Support | Reached | Ctrl Success |",
            "| :--- | :---: | :---: | :---: | :---: | :---: |",
        ])
        for sp, sv in (active_summary.get("per_spot_metrics") or {}).items():
            lines.append(f"| `{sp}` | `{sv['grants']}` | `{sv['valid_causal_exclusions']}` | `{sv['controllable_support']}` | `{sv['reached']}` | {_fmt_ratio(sv['controllable_success'])} |")

        lines.extend([
            "",
            "### 3.2 Métricas por Rota",
            "",
            "| Route Hash | Route ID | Spot | Grants | Ctrl Support | Reached | Ctrl Success |",
            "| :--- | :--- | :--- | :---: | :---: | :---: | :---: |",
        ])
        for rh, rv in (active_summary.get("per_route_metrics") or {}).items():
            lines.append(f"| `{rh}` | `{rv['route_id']}` | `{rv['spot']}` | `{rv['grants']}` | `{rv['controllable_support']}` | `{rv['reached']}` | {_fmt_ratio(rv['controllable_success'])} |")

        lines.extend([
            "",
            "### 3.3 Métricas por Classe de Falha",
            "",
            "| Fallback Reason | Ocorrências | No Denominador Ctrl | Excluídas (Valid Causal) | Rounds |",
            "| :--- | :---: | :---: | :---: | :--- |",
        ])
        for fr, fv in (active_summary.get("per_failure_metrics") or {}).items():
            lines.append(f"| `{fr}` | `{fv['count']}` | `{fv['in_controllable_denominator']}` | `{fv['excluded_valid_causal']}` | `{fv['rounds']}` |")
        lines.append("")

    lines.extend([
        "## 4. Artefatos e Hashes SHA-256 Completos",
        "",
        "| Artefato | Caminho Relativo | SHA-256 Completo (64 chars) |",
        "| :--- | :--- | :--- |",
    ])
    for key, info in artifacts_map.items():
        lines.append(f"| `{key}` | `{info['path']}` | `{info['sha256']}` |")
    lines.extend([
        f"| `ONNX_TR_V3_2` | `{rel(REPO_ROOT / 'models' / 'positioning' / 'de_mirage_positioning_hybrid_v3_2_tr_candidate.onnx')}` | `{bins['server_v32_onnx_sha256']}` |",
        f"| `ONNX_TR_V3_2_DATA` | `{rel(REPO_ROOT / 'models' / 'positioning' / 'positioning_transformer_hybrid_v3_2_tr_candidate.onnx.data')}` | `{bins['server_v32_data_sha256']}` |",
        f"| `ONNX_CT_BASELINE` | `{rel(REPO_ROOT / 'models' / 'positioning' / 'de_mirage_positioning_hybrid_v3_candidate.onnx')}` | `{bins['server_ct_onnx_sha256']}` |",
        "",
    ])

    report_p.write_text("\n".join(lines) + "\n", encoding="utf-8")
    deliv_doc = {
        "schema_version": "deliverable_evidence_v1",
        "macrophase": MARCO,
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "verdict": verdict,
        "report_path": rel(report_p),
        "report_sha256": sha256_file(report_p),
        **top_hashes,
        "summary_metrics": active_summary or {},
        "artifacts": artifacts_map,
    }
    deliv_p.write_text(json.dumps(deliv_doc, indent=2), encoding="utf-8")

    skeptic_out = OUT_DIR / "skeptic_audit.json"
    sk_cmd = [
        sys.executable,
        str(REPO_ROOT / ".agents" / "skills" / "csbot-report-skeptic" / "scripts" / "audit_executive_report.py"),
        "--report",
        rel(report_p),
        "--evidence",
        rel(deliv_p),
        "--out",
        rel(skeptic_out),
    ]
    sk_proc = subprocess.run(sk_cmd, cwd=str(REPO_ROOT), capture_output=True, text=True, check=False)
    print(
        f"[{MARCO}][SEAL] verdict={verdict} skeptic_rc={sk_proc.returncode} report={rel(report_p)}",
        flush=True,
    )
    if sk_proc.returncode != 0:
        print(sk_proc.stdout, flush=True)
        print(sk_proc.stderr, flush=True)
    return 0 if sk_proc.returncode == 0 else 1


if __name__ == "__main__":
    raise SystemExit(main())
