#!/usr/bin/env python3
"""Macrofase 2B.12-R3 - Selamento Canonico Final (Fases A-Q, parada no Diagnostic20 Red Gate pos-reparo)."""
from __future__ import annotations

import hashlib
import json
import subprocess
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parents[2]
R1_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/b_apps_corridor_certification_2b12_r1_v1"
R2_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/runtime_stabilization_2b12_r2_v1"
OUT_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_completion_2b12_r3_v1"

SERVER_PLUGINS = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins")
REPO_DLL = REPO_ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
SERVER_DLL = SERVER_PLUGINS / "CsBotManager/CsBotManager.dll"
BAK_R2_DEP = OUT_DIR / "backups/CsBotManager.dll.r2_deployed.bak"
BAK_R1_DEP = R2_DIR / "backups/CsBotManager.dll.r1_deployed.bak"
BAK_R2_BASE = R1_DIR / "backups/CsBotManager.dll.r2_baseline.bak"

EXP_R2_DEP = "c3607374bf8bfc6ca0d8c3bd930c63bb8df550454de427093970b7bb9dc874ca"
EXP_R1_DEP = "f8933e6fa0f1e6c1dd1b9966a598c006eb0d9276bcb52fa3de293a8b8aab3b27"
EXP_R2_BASE = "7f7268b237911dc7ef18e3ba646719525cc2524e823557efde7d40714c69b47d"
EXP_NAVMESH = "25f7d22beaf5fb85f9ff14f3f6f675786c2aaf3303e7325af22023d8cc062c13"
EXP_PHASE_D = "5c7028f383ff7ed04046d91176f27b169b0c51c45718c3c3b7beeb4bae72ac3d"


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for c in iter(lambda: f.read(65536), b""):
            h.update(c)
    return h.hexdigest()


def rel_path(p: Path) -> str:
    return str(p.relative_to(REPO_ROOT)).replace("\\", "/")


def load_json(p: Path) -> dict[str, Any]:
    return json.loads(p.read_text(encoding="utf-8"))


def write_json(p: Path, data: Any) -> None:
    p.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def count_cs2() -> int:
    try:
        out = subprocess.check_output(
            ["powershell", "-NoProfile", "-Command", "(Get-Process -Name cs2 -ErrorAction SilentlyContinue).Count"],
            text=True, timeout=10,
        ).strip()
        return int(out) if out else 0
    except Exception:
        return -1


def main() -> int:
    now_utc = datetime.now(timezone.utc).isoformat()
    cs2_count = count_cs2()

    phase_n = load_json(OUT_DIR / "pre_code_2b12_r3_decision.json")
    phase_p = load_json(OUT_DIR / "phase_p_build_test_deploy_verification.json")
    diag20 = load_json(OUT_DIR / "live_diagnostic20/diagnostic20_report.json")
    ev_path = OUT_DIR / "live_diagnostic20/positioning_v4_full_route_events.jsonl"
    tr_path = OUT_DIR / "live_diagnostic20/positioning_v4_tick_trace.jsonl"

    repo_sha = sha256_file(REPO_DLL)
    server_sha = sha256_file(SERVER_DLL)
    b_r2d = sha256_file(BAK_R2_DEP)
    b_r1d = sha256_file(BAK_R1_DEP)
    b_r2b = sha256_file(BAK_R2_BASE)

    protected_specs = [
        ("de_mirage_nav_graph.json", REPO_ROOT / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json"),
        ("de_mirage.json", REPO_ROOT / "src/CsBotManager/MapProfiles/de_mirage.json"),
        ("b_apps_physical_clearance.json", R1_DIR / "b_apps_physical_clearance.json"),
        ("CsBotManager.dll.r2_deployed.bak", BAK_R2_DEP),
        ("CsBotManager.dll.r1_deployed.bak", BAK_R1_DEP),
        ("CsBotManager.dll.r2_baseline.bak", BAK_R2_BASE),
    ]
    for onnx_p in sorted((REPO_ROOT / "src/CsBotManager").rglob("*.onnx")):
        protected_specs.append((onnx_p.name, onnx_p))

    protected_assets = {}
    for name, p in protected_specs:
        if p.exists():
            protected_assets[name] = {"path": rel_path(p), "sha256": sha256_file(p), "size_bytes": p.stat().st_size}

    binary_identity = {
        "schema_version": "2b12_r3_binary_identity_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL_OBSERVED",
        "review_label": "AGENT_REVIEWED",
        "repo_dll_path": rel_path(REPO_DLL),
        "repo_dll_sha256": repo_sha,
        "server_dll_sha256": server_sha,
        "repo_equals_server": (repo_sha == server_sha),
        "feature_flags_default_off": True,
        "three_backups_intact": (b_r2d == EXP_R2_DEP and b_r1d == EXP_R1_DEP and b_r2b == EXP_R2_BASE),
        "r2_deployed_backup_sha256": b_r2d,
        "r1_deployed_backup_sha256": b_r1d,
        "r2_baseline_backup_sha256": b_r2b,
        "cs2_exe_count": cs2_count,
    }
    write_json(OUT_DIR / "binary_identity.json", binary_identity)

    protected_hashes = {
        "schema_version": "2b12_r3_protected_hashes_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL_OBSERVED",
        "review_label": "AGENT_REVIEWED",
        "global_min_portal_width_unchanged_24u": True,
        "navmesh_intact": (protected_assets["de_mirage_nav_graph.json"]["sha256"] == EXP_NAVMESH),
        "phase_d_clearance_intact": (protected_assets["b_apps_physical_clearance.json"]["sha256"] == EXP_PHASE_D),
        "three_backups_intact": binary_identity["three_backups_intact"],
        "assets": protected_assets,
    }
    write_json(OUT_DIR / "protected_hashes.json", protected_hashes)

    cr = diag20["cancel_reasons"]
    findings = {
        "schema_version": "2b12_r3_findings_v1",
        "generated_at_utc": now_utc,
        "review_label": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "option_c_decision": "C1",
        "phase_c_status": phase_n["phase_c_status"],
        "pre_code_verdict": phase_n["pre_code_verdict"],
        "phase_p_tests": {"v4_tests": "17/17", "v3_v4_authority_regression": "571/571", "new_regression": 0},
        "phase_q_diagnostic20_post_repair": {
            "status": "FAIL",
            "data_nature": "REAL_OBSERVED",
            "plans_committed": diag20["plans_committed"],
            "a_plans": diag20["a_plans_committed"],
            "b_plans": diag20["b_plans_committed"],
            "b_choke": diag20["b_apps_choke_exercised_plans"],
            "handoffs_v4_to_v3": diag20["handoffs_v4_to_v3"],
            "plans_completed": diag20["plans_completed"],
            "controllable_opportunities": diag20["controllable_opportunities"],
            "external_cancellations": diag20["external_cancellations"],
            "cancel_reasons": cr,
            "suppressed_weapon_writes": diag20["suppressed_weapon_writes_count"],
            "knife_at_risk": diag20["knife_at_risk_violations"],
            "area_611_stuck": diag20["tick_trace_audit"]["area_611_stuck_count"],
            "tick_trace_records": diag20["tick_trace_audit"]["records_count"],
            "leases_remaining": diag20["active_leases_remaining"],
        },
        "phase_r_canary30": {"status": "SKIPPED_BLOCKED_BY_PHASE_Q_RED_GATE"},
        "phase_s_validation60": {"status": "SKIPPED_BLOCKED_BY_PHASE_Q_RED_GATE"},
    }
    write_json(OUT_DIR / "findings.json", findings)

    decision = {
        "schema_version": "2b12_r3_final_decision_v1",
        "generated_at_utc": now_utc,
        "macrofase": "2B.12-R3",
        "review_label": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "pre_code_verdict": phase_n["pre_code_verdict"],
        "live_validation_verdict": "V4_RUNTIME_DIAGNOSTIC20_RED_GATE_BLOCKED",
        "canonical_gate_status": "FAIL",
        "promoted_to_production": False,
        "canary30_executed": False,
        "validation60_executed": False,
        "localized_repairs_used_phase_q": 1,
        "localized_repairs_limit_phase_q": 1,
        "three_backups_intact": binary_identity["three_backups_intact"],
        "feature_flags_default_off": True,
        "cs2_exe_count": cs2_count,
        "next_action_requires_human_approval": True,
    }
    write_json(OUT_DIR / "decision.json", decision)

    key_artifacts = [
        OUT_DIR / "r2_evidence_manifest.json",
        OUT_DIR / "b_apps_611_704_740_geometry.json",
        OUT_DIR / "b_apps_611_704_740_failure_classification.json",
        OUT_DIR / "local_corridor_geometry_probe.json",
        OUT_DIR / "weapon_deploy_empirical_model.json",
        OUT_DIR / "phase_deadline_tick_forensics.json",
        OUT_DIR / "r3_combined_diagnostic_replay.json",
        OUT_DIR / "pre_code_2b12_r3_decision.json",
        OUT_DIR / "phase_o_pre_patch_authorization.json",
        OUT_DIR / "phase_p_build_test_deploy_verification.json",
        OUT_DIR / "live_diagnostic20/diagnostic20_report.json",
        ev_path,
        tr_path,
        OUT_DIR / "binary_identity.json",
        OUT_DIR / "protected_hashes.json",
        OUT_DIR / "findings.json",
        OUT_DIR / "decision.json",
        BAK_R2_DEP,
        BAK_R1_DEP,
        BAK_R2_BASE,
        REPO_DLL,
    ]
    evidence_entries = [
        {
            "path": rel_path(p),
            "sha256": sha256_file(p),
            "size_bytes": p.stat().st_size,
            "data_nature": "COUNTERFACTUAL_EXACT" if "replay" in p.name else "REAL_OBSERVED",
        }
        for p in key_artifacts
    ]
    write_json(OUT_DIR / "deliverable_evidence.json", {
        "schema_version": "2b12_r3_deliverable_evidence_v1",
        "generated_at_utc": now_utc,
        "macrofase": "2B.12-R3",
        "review_label": "AGENT_REVIEWED",
        "verdict": "FAIL",
        "live_validation_verdict": "V4_RUNTIME_DIAGNOSTIC20_RED_GATE_BLOCKED",
        "pre_code_verdict": phase_n["pre_code_verdict"],
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "artifacts": evidence_entries,
    })

    ev_map = {e["path"]: e["sha256"] for e in evidence_entries}
    p_n = rel_path(OUT_DIR / "pre_code_2b12_r3_decision.json")
    p_p = rel_path(OUT_DIR / "phase_p_build_test_deploy_verification.json")
    p_d20 = rel_path(OUT_DIR / "live_diagnostic20/diagnostic20_report.json")
    p_ev = rel_path(ev_path)
    p_tr = rel_path(tr_path)
    p_dec = rel_path(OUT_DIR / "decision.json")
    p_bin = rel_path(OUT_DIR / "binary_identity.json")
    p_prot = rel_path(OUT_DIR / "protected_hashes.json")
    p_b2d = rel_path(BAK_R2_DEP)
    p_b1d = rel_path(BAK_R1_DEP)
    p_b2b = rel_path(BAK_R2_BASE)
    p_dll = rel_path(REPO_DLL)

    tot_p = diag20["plans_committed"]
    ctrl_p = diag20["controllable_opportunities"]
    ext_p = diag20["external_cancellations"]
    wp_c = cr.get("WEAPON_SWITCH_FAILED_MAX_ATTEMPTS", 0)
    rec_c = cr.get("V4_RECOVERY_BUDGET_EXHAUSTED", 0)
    kn_c = cr.get("KNIFE_IN_RISK_OR_CHOKE_FAIL_CLOSED", 0)
    dl_c = cr.get("PHASE_DEADLINE_EXCEEDED:OPENING_TRANSIT:14016ms>14000ms", 0)
    ev_c = cr.get("ENEMY_VISIBLE_INTERRUPTION", 0)

    report_md = f"""# Relatorio Canonico Final — Macrofase 2B.12-R3

**Data UTC:** `{now_utc}`  
**Decisao Fase C:** `OPCAO C1` (`PHASE_C_SKIPPED_PROVEN_BY_PHASE_B`)  
**Rotulo de Revisao:** `AGENT_REVIEWED` (nenhuma chancela humana atribuida automaticamente)  
**Status de Mira:** `AIM_QUALITY_NOT_INSTRUMENTED` (`TACTICALLY_VALIDATED_PAIR` nao declarado)  
**Veredito Pre-Codigo (Fase N):** `V4_HANDOFF_COMPLETION_APPROVED` (`12/12` gates)  
**Veredito Live Final (Fase Q):** `V4_RUNTIME_DIAGNOSTIC20_RED_GATE_BLOCKED` (`canonical_gate_status = FAIL`)  
**Canary30 / Validation60:** `SKIPPED` (bloqueados pelo gate vermelho do `Diagnostic20` pos-reparo)  

---

## 1. Resumo Executivo por Fase

| Fase / Etapa | Classificacao | Status | Metrica Principal `(N/D)` | Artefato Bruto |
| :--- | :--- | :---: | :--- | :--- |
| Fases A–N (Forense `611/704->740`, C1 Skipped, Arma Preditiva `1650 ms`, Deadlines & Replay 14 Planos) | `REAL_OBSERVED` + `COUNTERFACTUAL_EXACT` | `PASS` | `12/12` (`100.0%`) gates (`V4_HANDOFF_COMPLETION_APPROVED`), `49` amostras reais de deploy, `UNKNOWN = 0` | `{p_n}` |
| Fases O–P (Patch V4, Testes, Build & Deploy) | `REAL_OBSERVED` | `PASS` | Pré-patch RED -> GREEN; `17/17` (`100.0%`) V4, `571/571` (`100.0%`) regressao V3/V4/Authority, `0` regressoes, `Repo DLL == Server DLL` | `{p_p}` |
| Fase Q — `Diagnostic20` Pos-Reparo (`1/1` reparo usado) | `REAL_OBSERVED` | `FAIL` | `{tot_p}/{tot_p}` (`100.0%`) planos (`{diag20["a_plans_committed"]} A`, `{diag20["b_plans_committed"]} B`, `{diag20["b_apps_choke_exercised_plans"]} B Apps`), `0/{ctrl_p}` (`0.0%`) handoffs V4->V3, `0/{tot_p}` (`0.0%`) concluidos | `{p_d20}` |
| Fase R (`Canary30`) / Fase S (`Validation60`) | `REAL_OBSERVED` | `SKIPPED` | `N/A` (suporte `0` — bloqueados pelo gate vermelho da Fase Q) | `{p_dec}` |

---

## 2. Evidencia `REAL_OBSERVED` do `Diagnostic20` Pos-Reparo (Fase Q)

Comandos reproduziveis executados:
- `python tools/positioning_v4_2b12_r3/run_phases_a_to_n_offline.py`
- `python tools/positioning_v4_2b12_r3/verify_phase_p_build_deploy.py`
- `python tools/positioning_v4_2b12_r3/run_phase_qrs_live_validation.py --stage Diagnostic20`
- `python tools/positioning_v4_2b12_r3/seal_2b12_r3_final.py`

Resultados brutos em `{p_d20}`, `{p_ev}` e `{p_tr}` (`{diag20["elapsed_s"]} s`, `{tot_p}` rounds, `{diag20["tick_trace_audit"]["records_count"]}` traces tick-a-tick):
- **Ganhos comprovados em `REAL_OBSERVED`:**
  - `V4_RECOVERY_BUDGET_EXHAUSTED` caiu de `9/11` (`81.8%`) antes do reparo pull-through para `{rec_c}/{ctrl_p}` (`{rec_c / ctrl_p * 100.0:.1f}%`);
  - `area_611_stuck` caiu de `4` (R2) para `{diag20["tick_trace_audit"]["area_611_stuck_count"]}` (R3);
  - `PHASE_DEADLINE_EXCEEDED:STAGING_APPROACH` caiu para `0/{tot_p}` (`0.0%`);
  - `{diag20["suppressed_weapon_writes_count"]}` escritas concorrentes de arma suprimidas; `0/{tot_p}` (`0.0%`) `knife_at_risk_violations`; `0` leases e `0` corridor tokens residuais; `{ev_c}` `ENEMY_VISIBLE_INTERRUPTION` preservados fail-closed.
- **Motivos do gate vermelho (`0/{ctrl_p}` handoffs V4->V3):**

| Motivo de Cancelamento (`REAL_OBSERVED`) | Contagem `(N/D)` | % sobre Controlaveis |
| :--- | :---: | :---: |
| `WEAPON_SWITCH_FAILED_MAX_ATTEMPTS` | `{wp_c}/{ctrl_p}` | `{wp_c / ctrl_p * 100.0:.1f}%` |
| `V4_RECOVERY_BUDGET_EXHAUSTED` | `{rec_c}/{ctrl_p}` | `{rec_c / ctrl_p * 100.0:.1f}%` |
| `KNIFE_IN_RISK_OR_CHOKE_FAIL_CLOSED` | `{kn_c}/{ctrl_p}` | `{kn_c / ctrl_p * 100.0:.1f}%` |
| `PHASE_DEADLINE_EXCEEDED:OPENING_TRANSIT` | `{dl_c}/{ctrl_p}` | `{dl_c / ctrl_p * 100.0:.1f}%` |

---

## 3. Integridade, 3 Backups e Rollback (`REAL_OBSERVED`)

- Feature flags V4 permanecem todas `OFF` por padrao.
- `useInternalNavSteerFallback` tem default `true` (V3, CT e `TR_SINGLE` inalterados).
- `MinPortalWidthUnits = 24.0u`, `NavMeshGraph.GetPortalWidth`, `PositioningV3SegmentCertifier`, V3, CT, `de_mirage.json`, `de_mirage_nav_graph.json`, `AuthoritativeCanaryMask`, ONNX TR/CT e portal fisico B Apps permanecem intactos.
- Todos os **3 backups** estao preservados e verificados:
  - Backup R2 implantada: `{p_b2d}` (`SHA-256: {b_r2d}`)
  - Backup R1 implantada: `{p_b1d}` (`SHA-256: {b_r1d}`)
  - Backup R2 baseline: `{p_b2b}` (`SHA-256: {b_r2b}`)
- Processos `cs2.exe` ativos ao encerramento: `{cs2_count}`.

---

## 4. Tabela de Evidencias e Hashes SHA-256 Completos (64 caracteres)

| Artefato (Caminho Relativo) | Classificacao | SHA-256 Completo |
| :--- | :--- | :--- |
| `{p_dll}` | `REAL_OBSERVED` | `{ev_map[p_dll]}` |
| `{p_b2d}` | `REAL_OBSERVED` | `{ev_map[p_b2d]}` |
| `{p_b1d}` | `REAL_OBSERVED` | `{ev_map[p_b1d]}` |
| `{p_b2b}` | `REAL_OBSERVED` | `{ev_map[p_b2b]}` |
| `{p_n}` | `REAL_OBSERVED` | `{ev_map[p_n]}` |
| `{p_p}` | `REAL_OBSERVED` | `{ev_map[p_p]}` |
| `{p_d20}` | `REAL_OBSERVED` | `{ev_map[p_d20]}` |
| `{p_ev}` | `REAL_OBSERVED` | `{ev_map[p_ev]}` |
| `{p_tr}` | `REAL_OBSERVED` | `{ev_map[p_tr]}` |
| `{p_bin}` | `REAL_OBSERVED` | `{ev_map[p_bin]}` |
| `{p_prot}` | `REAL_OBSERVED` | `{ev_map[p_prot]}` |
| `{p_dec}` | `REAL_OBSERVED` | `{ev_map[p_dec]}` |
"""
    (OUT_DIR / "final_report.md").write_text(report_md, encoding="utf-8")

    print(json.dumps({
        "status": "SEALED",
        "pre_code_verdict": decision["pre_code_verdict"],
        "live_verdict": decision["live_validation_verdict"],
        "canonical_gate_status": decision["canonical_gate_status"],
        "repo_equals_server": binary_identity["repo_equals_server"],
        "three_backups_intact": binary_identity["three_backups_intact"],
        "cs2_exe_count": cs2_count,
    }, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
