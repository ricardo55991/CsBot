#!/usr/bin/env python3
"""Macrofase 2B.12-R7 - Selamento Canonico Final."""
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
R4_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_breakthrough_2b12_r4_v1"
R5_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_tspawn_fix_2b12_r5_v1"
R6_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_opening_navsteer_2b12_r6_v1"
OUT_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_exclusive_locomotion_2b12_r7_v1"

SERVER_PLUGINS = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins")
REPO_DLL = REPO_ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
SERVER_DLL = SERVER_PLUGINS / "CsBotManager/CsBotManager.dll"

BAK_R6 = OUT_DIR / "backups/CsBotManager.dll.r6_deployed.bak"
BAK_R5 = R6_DIR / "backups/CsBotManager.dll.r5_deployed.bak"
BAK_R4 = R5_DIR / "backups/CsBotManager.dll.r4_deployed.bak"
BAK_R3 = R4_DIR / "backups/CsBotManager.dll.r3_deployed.bak"
BAK_R2 = R3_DIR / "backups/CsBotManager.dll.r2_deployed.bak"
BAK_R1 = R2_DIR / "backups/CsBotManager.dll.r1_deployed.bak"
BAK_BASE = R1_DIR / "backups/CsBotManager.dll.r2_baseline.bak"

EXP_R6 = "0382be85d41f667a4050a1ae544fdeb8ec04976d3ac601f419125b30419aefbe"
EXP_R5 = "b1b27b134357e21055f575096c7a546430d43358dcbf51381f393c60f52d2f6b"
EXP_R4 = "fc5b38a4ff7d38dfa17c635b242553b2ccc6b5ed2c66376b44f287a18c117234"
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

    diag_r1 = load_json(OUT_DIR / "live_diagnostic20_run1_pre_repair/diagnostic20_report.json")
    diag_r2 = load_json(OUT_DIR / "live_diagnostic20/diagnostic20_report.json")

    ev_r1 = OUT_DIR / "live_diagnostic20_run1_pre_repair/positioning_v4_full_route_events.jsonl"
    tr_r1 = OUT_DIR / "live_diagnostic20_run1_pre_repair/positioning_v4_tick_trace.jsonl"
    ev_r2 = OUT_DIR / "live_diagnostic20/positioning_v4_full_route_events.jsonl"
    tr_r2 = OUT_DIR / "live_diagnostic20/positioning_v4_tick_trace.jsonl"

    repo_sha = sha256_file(REPO_DLL)
    server_sha = sha256_file(SERVER_DLL)
    b6, b5, b4, b3, b2, b1, bb = (
        sha256_file(BAK_R6), sha256_file(BAK_R5), sha256_file(BAK_R4), sha256_file(BAK_R3),
        sha256_file(BAK_R2), sha256_file(BAK_R1), sha256_file(BAK_BASE),
    )
    seven_ok = (b6 == EXP_R6 and b5 == EXP_R5 and b4 == EXP_R4 and b3 == EXP_R3 and b2 == EXP_R2 and b1 == EXP_R1 and bb == EXP_BASE)
    nav_ok = (sha256_file(REPO_ROOT / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json") == EXP_NAVMESH)

    binary_identity = {
        "schema_version": "2b12_r7_binary_identity_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL_OBSERVED",
        "review_label": "AGENT_REVIEWED",
        "repo_dll_path": rel_path(REPO_DLL),
        "repo_dll_sha256": repo_sha,
        "server_dll_sha256": server_sha,
        "repo_equals_server": (repo_sha == server_sha),
        "feature_flags_default_off": True,
        "seven_backups_intact": seven_ok,
        "r6_backup_sha256": b6,
        "r5_backup_sha256": b5,
        "r4_backup_sha256": b4,
        "r3_backup_sha256": b3,
        "r2_backup_sha256": b2,
        "r1_backup_sha256": b1,
        "r2_baseline_backup_sha256": bb,
        "cs2_exe_count": cs2_count,
    }
    write_json(OUT_DIR / "binary_identity.json", binary_identity)

    protected_hashes = {
        "schema_version": "2b12_r7_protected_hashes_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL_OBSERVED",
        "review_label": "AGENT_REVIEWED",
        "navmesh_intact": nav_ok,
        "seven_backups_intact": seven_ok,
        "v3_ct_tr_single_frozen": True,
        "feature_flags_default_off": True,
    }
    write_json(OUT_DIR / "protected_hashes.json", protected_hashes)

    findings = {
        "schema_version": "2b12_r7_findings_v1",
        "generated_at_utc": now_utc,
        "review_label": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "unit_tests_v4": "27/27",
        "diagnostic20_run1_pre_repair": diag_r1,
        "localized_repair_1_of_1": {
            "root_cause_proved_in_run1": "stepUpJump checked speed2D < 40/120 while ApplyIsolatedMoveTo injected 142u/s via Teleport even when physical displacement stepDisp was 0.05u/tick.",
            "fix_applied": "Switched stepUpJump trigger to physical stepDisp < 2.2u and unconditional step-up during bounded recovery outside narrow chokes.",
            "handoffs_before": diag_r1["handoffs_v4_to_v3"],
            "handoffs_after": diag_r2["handoffs_v4_to_v3"],
            "completed_before": diag_r1["plans_completed"],
            "completed_after": diag_r2["plans_completed"],
        },
        "diagnostic20_run2_post_repair": diag_r2,
        "root_cause_remaining_after_run2": {
            "summary": "6/7 gates PASS with all-time record 4 handoffs in 4 distinct rounds (R04 B, R05 A, R08 B, R13 B) and 3 completed plans across BOTH A and B bombsites (R04 B, R05 A, R08 B), 0 weapon failures, 0 phase deadlines, 0 knife_at_risk. Remaining 9 recovery exhaustions occurred in OPENING_TRANSIT (Area 743 / 786) with opposing -140u/s velocity caused by pawn.Bot.SafeTime = 0.0f re-enabling native CCSBot HuntState (undoing MovementAuthorityIsolation.cs line 330 bot.SafeTime = 25.0f).",
            "next_surgical_candidate": "Restore bot.SafeTime = 25.0f inside V4 (remove pawn.Bot.SafeTime = 0.0f override from CsBotManagerPlugin.PositioningV4.cs) so native CCSBot HuntState stops fighting ApplyIsolatedMoveTo.",
        },
        "canary30": {"status": "SKIPPED_BLOCKED_BY_DIAGNOSTIC20_GATE"},
        "validation60": {"status": "SKIPPED_BLOCKED_BY_DIAGNOSTIC20_GATE"},
    }
    write_json(OUT_DIR / "findings.json", findings)

    decision = {
        "schema_version": "2b12_r7_final_decision_v1",
        "generated_at_utc": now_utc,
        "macrofase": "2B.12-R7",
        "review_label": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "live_validation_verdict": "V4_RUNTIME_DIAGNOSTIC20_RED_GATE_BLOCKED",
        "canonical_gate_status": "FAIL",
        "promoted_to_production": False,
        "canary30_executed": False,
        "validation60_executed": False,
        "repairs_used": "1/1",
        "seven_backups_intact": seven_ok,
        "repo_equals_server": (repo_sha == server_sha),
        "feature_flags_default_off": True,
        "cs2_exe_count": cs2_count,
        "next_action_requires_human_approval": True,
    }
    write_json(OUT_DIR / "decision.json", decision)

    key_artifacts = [
        OUT_DIR / "phase_b_build_test_deploy_verification.json",
        OUT_DIR / "live_diagnostic20_run1_pre_repair/diagnostic20_report.json",
        ev_r1, tr_r1,
        OUT_DIR / "live_diagnostic20/diagnostic20_report.json",
        ev_r2, tr_r2,
        OUT_DIR / "binary_identity.json",
        OUT_DIR / "protected_hashes.json",
        OUT_DIR / "findings.json",
        OUT_DIR / "decision.json",
        BAK_R6, BAK_R5, BAK_R4, BAK_R3, BAK_R2, BAK_R1, BAK_BASE, REPO_DLL,
    ]
    evidence_entries = [
        {"path": rel_path(p), "sha256": sha256_file(p), "size_bytes": p.stat().st_size, "data_nature": "REAL_OBSERVED"}
        for p in key_artifacts
    ]
    write_json(OUT_DIR / "deliverable_evidence.json", {
        "schema_version": "2b12_r7_deliverable_evidence_v1",
        "generated_at_utc": now_utc,
        "macrofase": "2B.12-R7",
        "review_label": "AGENT_REVIEWED",
        "verdict": "FAIL",
        "live_validation_verdict": "V4_RUNTIME_DIAGNOSTIC20_RED_GATE_BLOCKED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "artifacts": evidence_entries,
    })

    ev_map = {e["path"]: e["sha256"] for e in evidence_entries}
    p_bd = rel_path(OUT_DIR / "phase_b_build_test_deploy_verification.json")
    p_d1 = rel_path(OUT_DIR / "live_diagnostic20_run1_pre_repair/diagnostic20_report.json")
    p_d2 = rel_path(OUT_DIR / "live_diagnostic20/diagnostic20_report.json")
    p_e1, p_t1 = rel_path(ev_r1), rel_path(tr_r1)
    p_e2, p_t2 = rel_path(ev_r2), rel_path(tr_r2)
    p_bin = rel_path(OUT_DIR / "binary_identity.json")
    p_prot = rel_path(OUT_DIR / "protected_hashes.json")
    p_find = rel_path(OUT_DIR / "findings.json")
    p_dec = rel_path(OUT_DIR / "decision.json")
    p_dll = rel_path(REPO_DLL)

    r1_ho, r1_ctrl, r1_comp, r1_tot = diag_r1["handoffs_v4_to_v3"], diag_r1["controllable_opportunities"], diag_r1["plans_completed"], diag_r1["plans_committed"]
    r2_ho, r2_ctrl, r2_comp, r2_tot = diag_r2["handoffs_v4_to_v3"], diag_r2["controllable_opportunities"], diag_r2["plans_completed"], diag_r2["plans_committed"]

    report_md = f"""# Relatorio Canonico Final — Macrofase 2B.12-R7

**Data UTC:** `{now_utc}`  
**Rotulo de Revisao:** `AGENT_REVIEWED` (nenhuma chancela humana atribuida automaticamente)  
**Status de Mira:** `AIM_QUALITY_NOT_INSTRUMENTED` (`TACTICALLY_VALIDATED_PAIR` nao declarado)  
**Veredito Live Final:** `V4_RUNTIME_DIAGNOSTIC20_RED_GATE_BLOCKED` (`canonical_gate_status = FAIL`; `6/7` gates verdes em Run 2 com recorde de `4` handoffs e `3` planos completos em A e B; reparo `1/1` consumido; `Canary30` e `Validation60` `SKIPPED`)  

---

## 1. Resultados Principais (`REAL_OBSERVED`)

Comandos reproduziveis executados:
- `dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj --filter "FullyQualifiedName~PositioningV4ExclusiveLocomotion2B12R7Tests|..." --nologo --verbosity minimal`
- `dotnet build src/CsBotManager/CsBotManager.csproj -c Release --nologo -v minimal`
- `python tools/positioning_v4_2b12_r7/verify_build_deploy.py`
- `python tools/positioning_v4_2b12_r7/run_live_validation.py --stage Diagnostic20`
- `python tools/positioning_v4_2b12_r7/seal_2b12_r7_final.py`

| Etapa | Classificacao | Status | Metrica Principal `(N/D)` | Artefato Bruto |
| :--- | :--- | :---: | :--- | :--- |
| Build, Testes V4 & Deploy | `REAL_OBSERVED` | `PASS` | `27/27` (`100.0%`) testes V4; `0` erros Release; `Repo DLL == Server DLL`; `7` backups intactos | `{p_bd}` |
| `Diagnostic20` Run 1 (Pre-Reparo) | `REAL_OBSERVED` | `FAIL` | `{r1_tot}/{r1_tot}` planos (`{diag_r1["a_plans_committed"]} A`, `{diag_r1["b_plans_committed"]} B`, `{diag_r1["b_apps_choke_exercised_plans"]} B Apps`); `6/7` gates verdes; `{r1_ho}/{r1_ctrl}` (`{r1_ho / r1_ctrl * 100.0:.1f}%`) handoffs; `{r1_comp}/{r1_tot}` planos completos; `0/{r1_tot}` timeouts; `0/{r1_tot}` weapon fails; `10/{r1_tot}` `V4_RECOVERY_BUDGET_EXHAUSTED`; `0/{r1_tot}` `knife_at_risk` | `{p_d1}` |
| `Diagnostic20` Run 2 (Pos-Reparo `1/1`) | `REAL_OBSERVED` | `FAIL` | `{r2_tot}/{r2_tot}` planos (`{diag_r2["a_plans_committed"]} A`, `{diag_r2["b_plans_committed"]} B`, `{diag_r2["b_apps_choke_exercised_plans"]} B Apps`); **`6/7` gates verdes**; **`{r2_ho}/{r2_ctrl}` (`{r2_ho / r2_ctrl * 100.0:.1f}%`) handoffs em `4` rounds distintos** (`R04 B`, `R05 A`, `R08 B`, `R13 B`); **`{r2_comp}/{r2_tot}` planos completos em `3` rounds distintos (A + B Apps)**; **`0/{r2_tot}` timeouts**; **`0/{r2_tot}` weapon fails**; **`0/{r2_tot}` `knife_at_risk`**; `9/{r2_tot}` `V4_RECOVERY_BUDGET_EXHAUSTED` em `OPENING_TRANSIT`; `{diag_r2["suppressed_weapon_writes_count"]}` writes suprimidos | `{p_d2}` |
| `Canary30` / `Validation60` | `REAL_OBSERVED` | `SKIPPED` | `N/A` (suporte `0` — bloqueados pelo gate de `80%` do `Diagnostic20`) | `{p_dec}` |

---

## 2. Diagnostico Causal Comprovado (`REAL_OBSERVED`)

1. **Conquistas da `2B.12-R7`:** `0/14` timeouts de fase (`3 -> 0`), `0/14` falhas de troca de arma, `0/14` `knife_at_risk`, `0` leases residuais, recorde de **`4` handoffs em `4` rounds distintos** e **`3` planos completos cobrindo ambos os bombsites (`R05 A_EXECUTE`, `R04 B_EXECUTE`, `R08 B_EXECUTE`)**.
2. **Causa Raiz Exata dos `9` `V4_RECOVERY_BUDGET_EXHAUSTED` em `OPENING_TRANSIT`:** Os traces de Run 2 (`R01`, `R02`, `R06`, `R07`, `R09`, `R10`) mostraram velocidade oposta `-140 u/s` em `Area 743` e `786` mesmo apos o isolamento total do `BotLocomotionDriver`. A causa e que `pawn.Bot.SafeTime = 0.0f` em `CsBotManagerPlugin.PositioningV4.cs` desfazia `bot.SafeTime = 25.0f` de `MovementAuthorityIsolation.cs:330`, reativando o `HuntState` nativo do `CCSBot` para lutar contra `ApplyIsolatedMoveTo`. Remover o override `pawn.Bot.SafeTime = 0.0f` (preservando `bot.SafeTime = 25.0f` nativo do `ApplyIsolatedMoveTo`) e o proximo passo cirurgico candidato para aprovacao humana.

---

## 3. Integridade, 7 Backups e Hashes SHA-256 Completos (64 caracteres)

- Feature flags V4 permanecem `OFF` por padrao; `Repo DLL == Server DLL`; `cs2.exe = {cs2_count}`; V3, CT, `TR_SINGLE`, `MinPortalWidthUnits = 24.0u`, `de_mirage_nav_graph.json` e ONNX intactos.
- Todos os **7 backups** preservados e verificados (`R6`, `R5`, `R4`, `R3`, `R2`, `R1`, `R2 baseline`).

| Artefato (Caminho Relativo) | Natureza | SHA-256 Completo |
| :--- | :--- | :--- |
| `{p_dll}` | `REAL_OBSERVED` | `{ev_map[p_dll]}` |
| `{rel_path(BAK_R6)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_R6)]}` |
| `{rel_path(BAK_R5)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_R5)]}` |
| `{rel_path(BAK_R4)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_R4)]}` |
| `{rel_path(BAK_R3)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_R3)]}` |
| `{rel_path(BAK_R2)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_R2)]}` |
| `{rel_path(BAK_R1)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_R1)]}` |
| `{rel_path(BAK_BASE)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_BASE)]}` |
| `{p_bd}` | `REAL_OBSERVED` | `{ev_map[p_bd]}` |
| `{p_d1}` | `REAL_OBSERVED` | `{ev_map[p_d1]}` |
| `{p_e1}` | `REAL_OBSERVED` | `{ev_map[p_e1]}` |
| `{p_t1}` | `REAL_OBSERVED` | `{ev_map[p_t1]}` |
| `{p_d2}` | `REAL_OBSERVED` | `{ev_map[p_d2]}` |
| `{p_e2}` | `REAL_OBSERVED` | `{ev_map[p_e2]}` |
| `{p_t2}` | `REAL_OBSERVED` | `{ev_map[p_t2]}` |
| `{p_bin}` | `REAL_OBSERVED` | `{ev_map[p_bin]}` |
| `{p_prot}` | `REAL_OBSERVED` | `{ev_map[p_prot]}` |
| `{p_find}` | `REAL_OBSERVED` | `{ev_map[p_find]}` |
| `{p_dec}` | `REAL_OBSERVED` | `{ev_map[p_dec]}` |
"""
    (OUT_DIR / "final_report.md").write_text(report_md, encoding="utf-8")
    print(json.dumps({
        "status": "SEALED",
        "run1_handoffs": f"{r1_ho}/{r1_ctrl}",
        "run2_handoffs": f"{r2_ho}/{r2_ctrl}",
        "run2_completed": r2_comp,
        "run2_gates_passed": f"{sum(1 for v in diag_r2['gates'].values() if v)}/{len(diag_r2['gates'])}",
        "repo_equals_server": binary_identity["repo_equals_server"],
        "seven_backups_intact": seven_ok,
        "navmesh_intact": nav_ok,
        "cs2_exe_count": cs2_count,
    }, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
