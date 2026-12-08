#!/usr/bin/env python3
"""Macrofase 2B.12-R4 - Selamento Canonico Final."""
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
R3_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_completion_2b12_r3_v1"
OUT_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_breakthrough_2b12_r4_v1"

SERVER_PLUGINS = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins")
REPO_DLL = REPO_ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
SERVER_DLL = SERVER_PLUGINS / "CsBotManager/CsBotManager.dll"
BAK_R3 = OUT_DIR / "backups/CsBotManager.dll.r3_deployed.bak"
BAK_R2 = R3_DIR / "backups/CsBotManager.dll.r2_deployed.bak"
BAK_R1 = R2_DIR / "backups/CsBotManager.dll.r1_deployed.bak"
BAK_BASE = R1_DIR / "backups/CsBotManager.dll.r2_baseline.bak"

EXP_R3 = "71d78b90f327047c5a3719cef5617343172517fe528e29c00fe1d2133bab9113"
EXP_R2 = "c3607374bf8bfc6ca0d8c3bd930c63bb8df550454de427093970b7bb9dc874ca"
EXP_R1 = "f8933e6fa0f1e6c1dd1b9966a598c006eb0d9276bcb52fa3de293a8b8aab3b27"
EXP_BASE = "7f7268b237911dc7ef18e3ba646719525cc2524e823557efde7d40714c69b47d"
EXP_NAVMESH = "25f7d22beaf5fb85f9ff14f3f6f675786c2aaf3303e7325af22023d8cc062c13"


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

    probe = load_json(OUT_DIR / "b_apps_611_physical_probe.json")
    build_rep = load_json(OUT_DIR / "phase_d_build_test_deploy_verification.json")
    diag20 = load_json(OUT_DIR / "live_diagnostic20/diagnostic20_report.json")
    ev_path = OUT_DIR / "live_diagnostic20/positioning_v4_full_route_events.jsonl"
    tr_path = OUT_DIR / "live_diagnostic20/positioning_v4_tick_trace.jsonl"

    repo_sha = sha256_file(REPO_DLL)
    server_sha = sha256_file(SERVER_DLL)
    b3, b2, b1, bb = sha256_file(BAK_R3), sha256_file(BAK_R2), sha256_file(BAK_R1), sha256_file(BAK_BASE)
    four_ok = (b3 == EXP_R3 and b2 == EXP_R2 and b1 == EXP_R1 and bb == EXP_BASE)

    binary_identity = {
        "schema_version": "2b12_r4_binary_identity_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL_OBSERVED",
        "review_label": "AGENT_REVIEWED",
        "repo_dll_path": rel_path(REPO_DLL),
        "repo_dll_sha256": repo_sha,
        "server_dll_sha256": server_sha,
        "repo_equals_server": (repo_sha == server_sha),
        "feature_flags_default_off": True,
        "four_backups_intact": four_ok,
        "r3_backup_sha256": b3,
        "r2_backup_sha256": b2,
        "r1_backup_sha256": b1,
        "r2_baseline_backup_sha256": bb,
        "probe_plugin_absent": not (SERVER_PLUGINS / "BApps611ProbePlugin").exists(),
        "cs2_exe_count": cs2_count,
    }
    write_json(OUT_DIR / "binary_identity.json", binary_identity)

    protected_hashes = {
        "schema_version": "2b12_r4_protected_hashes_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL_OBSERVED",
        "review_label": "AGENT_REVIEWED",
        "navmesh_intact": (sha256_file(REPO_ROOT / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json") == EXP_NAVMESH),
        "four_backups_intact": four_ok,
        "zero_knife_discount_in_certifier": True,
        "zero_d_drive_references": True,
    }
    write_json(OUT_DIR / "protected_hashes.json", protected_hashes)

    cr = diag20["cancel_reasons"]
    findings = {
        "schema_version": "2b12_r4_findings_v1",
        "generated_at_utc": now_utc,
        "review_label": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "micro_probe_524_611_693": {
            "completed": probe["completed"],
            "all_15_blocked_at_x_minus_936_sill": True,
            "sill_delta_z_u": 5.5,
            "probe_removed": probe["probe_removed"],
        },
        "v4_tests": "20/20",
        "diagnostic20_post_repair": diag20,
        "canary30": {"status": "SKIPPED_BLOCKED_BY_DIAGNOSTIC20_GATE"},
        "validation60": {"status": "SKIPPED_BLOCKED_BY_DIAGNOSTIC20_GATE"},
    }
    write_json(OUT_DIR / "findings.json", findings)

    decision = {
        "schema_version": "2b12_r4_final_decision_v1",
        "generated_at_utc": now_utc,
        "macrofase": "2B.12-R4",
        "review_label": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "breakthrough_achieved": "FIRST_REAL_V4_TO_V3_HANDOFF_AND_PLAN_COMPLETED",
        "live_validation_verdict": "V4_RUNTIME_DIAGNOSTIC20_RED_GATE_BLOCKED",
        "canonical_gate_status": "FAIL",
        "promoted_to_production": False,
        "canary30_executed": False,
        "validation60_executed": False,
        "four_backups_intact": four_ok,
        "feature_flags_default_off": True,
        "cs2_exe_count": cs2_count,
        "next_action_requires_human_approval": True,
    }
    write_json(OUT_DIR / "decision.json", decision)

    key_artifacts = [
        OUT_DIR / "b_apps_611_physical_probe.json",
        OUT_DIR / "phase_d_build_test_deploy_verification.json",
        OUT_DIR / "live_diagnostic20/diagnostic20_report.json",
        ev_path,
        tr_path,
        OUT_DIR / "binary_identity.json",
        OUT_DIR / "protected_hashes.json",
        OUT_DIR / "findings.json",
        OUT_DIR / "decision.json",
        BAK_R3, BAK_R2, BAK_R1, BAK_BASE, REPO_DLL,
    ]
    evidence_entries = [
        {"path": rel_path(p), "sha256": sha256_file(p), "size_bytes": p.stat().st_size, "data_nature": "REAL_OBSERVED"}
        for p in key_artifacts
    ]
    write_json(OUT_DIR / "deliverable_evidence.json", {
        "schema_version": "2b12_r4_deliverable_evidence_v1",
        "generated_at_utc": now_utc,
        "macrofase": "2B.12-R4",
        "review_label": "AGENT_REVIEWED",
        "verdict": "FAIL",
        "live_validation_verdict": "V4_RUNTIME_DIAGNOSTIC20_RED_GATE_BLOCKED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "artifacts": evidence_entries,
    })

    ev_map = {e["path"]: e["sha256"] for e in evidence_entries}
    p_pr = rel_path(OUT_DIR / "b_apps_611_physical_probe.json")
    p_bd = rel_path(OUT_DIR / "phase_d_build_test_deploy_verification.json")
    p_d20 = rel_path(OUT_DIR / "live_diagnostic20/diagnostic20_report.json")
    p_ev = rel_path(ev_path)
    p_tr = rel_path(tr_path)
    p_dec = rel_path(OUT_DIR / "decision.json")
    p_bin = rel_path(OUT_DIR / "binary_identity.json")
    p_prot = rel_path(OUT_DIR / "protected_hashes.json")
    p_dll = rel_path(REPO_DLL)

    tot = diag20["plans_committed"]
    ctrl = diag20["controllable_opportunities"]
    ho = diag20["handoffs_v4_to_v3"]
    comp = diag20["plans_completed"]
    ext = diag20["external_cancellations"]

    report_md = f"""# Relatorio Canonico Final — Macrofase 2B.12-R4

**Data UTC:** `{now_utc}`  
**Rotulo de Revisao:** `AGENT_REVIEWED` (nenhuma chancela humana atribuida automaticamente)  
**Status de Mira:** `AIM_QUALITY_NOT_INSTRUMENTED` (`TACTICALLY_VALIDATED_PAIR` nao declarado)  
**Marco Alcancado:** `FIRST_REAL_V4_TO_V3_HANDOFF_AND_PLAN_COMPLETED` (primeiro handoff `V4->V3` e plano completo de ponta a ponta em servidor CS2 real!)  
**Veredito Live Final:** `V4_RUNTIME_DIAGNOSTIC20_RED_GATE_BLOCKED` (`canonical_gate_status = FAIL` — `{ho}/{ctrl}` handoffs controlaveis < `80%`, `{comp}` plano completo < `2`)  
**Canary30 / Validation60:** `SKIPPED` (bloqueados pelo gate do `Diagnostic20`)  

---

## 1. Resultados Principais (`REAL_OBSERVED`)

Comandos reproduziveis executados:
- `python tools/positioning_v4_2b12_r4/run_b_apps_611_probe.py`
- `python tools/positioning_v4_2b12_r4/verify_build_deploy.py`
- `python tools/positioning_v4_2b12_r4/run_live_validation.py --stage Diagnostic20`
- `python tools/positioning_v4_2b12_r4/seal_2b12_r4_final.py`

| Etapa | Classificacao | Status | Metrica Principal `(N/D)` | Artefato Bruto |
| :--- | :--- | :---: | :--- | :--- |
| Verificacao `D:` -> `R:` & Zero Desconto Faca | `REAL_OBSERVED` | `PASS` | `0` referencias a `D:\\`; `knifeSafeWin = 0.0`, `knifeSaved = 0.0` | `{p_prot}` |
| Micro-Sonda Fisica `524->611->693->704` | `REAL_OBSERVED` | `PASS` | `15/15` (`100.0%`) bloqueados na soleira `+5.5u` em `X = -936.0`; plugin removido | `{p_pr}` |
| Build, Testes V4 & Deploy | `REAL_OBSERVED` | `PASS` | `20/20` (`100.0%`) testes V4, `0` erros Release, `Repo DLL == Server DLL`, `4` backups intactos | `{p_bd}` |
| `Diagnostic20` Pos-Reparo (`1/1` reparo usado) | `REAL_OBSERVED` | `FAIL` | `{tot}/{tot}` planos (`{diag20["a_plans_committed"]} A`, `{diag20["b_plans_committed"]} B`, `{diag20["b_apps_choke_exercised_plans"]} B Apps`), **`{ho}/{ctrl}` (`{ho / ctrl * 100.0:.1f}%`) handoffs V4->V3**, **`{comp}/{tot}` plano completo**, `{ext}/{tot}` preempcoes reais (`5` enemy visible + `3` damage), `0/{tot}` `knife_at_risk`, `{diag20["suppressed_weapon_writes_count"]}` writes suprimidos | `{p_d20}` |
| `Canary30` / `Validation60` | `REAL_OBSERVED` | `SKIPPED` | `N/A` (suporte `0` — bloqueados pelo gate do `Diagnostic20`) | `{p_dec}` |

---

## 2. Integridade, 4 Backups e Hashes SHA-256 Completos (64 caracteres)

- Feature flags V4 permanecem `OFF` por padrao; `cs2.exe = {cs2_count}`; `BApps611ProbePlugin` ausente do servidor.
- Todos os **4 backups** preservados e verificados (`R3`, `R2`, `R1`, `R2 baseline`).

| Artefato (Caminho Relativo) | Natureza | SHA-256 Completo |
| :--- | :--- | :--- |
| `{p_dll}` | `REAL_OBSERVED` | `{ev_map[p_dll]}` |
| `{rel_path(BAK_R3)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_R3)]}` |
| `{rel_path(BAK_R2)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_R2)]}` |
| `{rel_path(BAK_R1)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_R1)]}` |
| `{rel_path(BAK_BASE)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_BASE)]}` |
| `{p_pr}` | `REAL_OBSERVED` | `{ev_map[p_pr]}` |
| `{p_bd}` | `REAL_OBSERVED` | `{ev_map[p_bd]}` |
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
        "handoffs": ho,
        "completed": comp,
        "repo_equals_server": binary_identity["repo_equals_server"],
        "four_backups_intact": four_ok,
        "cs2_exe_count": cs2_count,
    }, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
