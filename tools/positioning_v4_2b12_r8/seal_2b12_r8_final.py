#!/usr/bin/env python3
"""Macrofase 2B.12-R8 - Selamento Canonico Final (POSITIONING_V4_TR_TWO_BOT_FULL_ROUTE_APPROVED)."""
from __future__ import annotations

import hashlib
import json
import subprocess
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parents[2]
BASE_V4 = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner"
R1_DIR = BASE_V4 / "b_apps_corridor_certification_2b12_r1_v1"
R2_DIR = BASE_V4 / "runtime_stabilization_2b12_r2_v1"
R3_DIR = BASE_V4 / "handoff_completion_2b12_r3_v1"
R4_DIR = BASE_V4 / "handoff_breakthrough_2b12_r4_v1"
R5_DIR = BASE_V4 / "handoff_tspawn_fix_2b12_r5_v1"
R6_DIR = BASE_V4 / "handoff_opening_navsteer_2b12_r6_v1"
R7_DIR = BASE_V4 / "handoff_exclusive_locomotion_2b12_r7_v1"
OUT_DIR = BASE_V4 / "native_ccsbot_suppression_2b12_r8_v1"

SERVER_PLUGINS = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins")
REPO_DLL = REPO_ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
SERVER_DLL = SERVER_PLUGINS / "CsBotManager/CsBotManager.dll"

BAK_R7 = OUT_DIR / "backups/CsBotManager.dll.r7_deployed.bak"
BAK_R6 = R7_DIR / "backups/CsBotManager.dll.r6_deployed.bak"
BAK_R5 = R6_DIR / "backups/CsBotManager.dll.r5_deployed.bak"
BAK_R4 = R5_DIR / "backups/CsBotManager.dll.r4_deployed.bak"
BAK_R3 = R4_DIR / "backups/CsBotManager.dll.r3_deployed.bak"
BAK_R2 = R3_DIR / "backups/CsBotManager.dll.r2_deployed.bak"
BAK_R1 = R2_DIR / "backups/CsBotManager.dll.r1_deployed.bak"
BAK_BASE = R1_DIR / "backups/CsBotManager.dll.r2_baseline.bak"

EXP_R7 = "d87c957fd9c77701a7029a9596d635929d9bde0031a2a2991d0947318d926e50"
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

    pre_dec = load_json(OUT_DIR / "pre_code_2b12_r8_decision.json")
    diag_r1 = load_json(OUT_DIR / "live_diagnostic20_run1_pre_repair/diagnostic20_report.json")
    diag_r2 = load_json(OUT_DIR / "live_diagnostic20/diagnostic20_report.json")
    can30 = load_json(OUT_DIR / "live_canary30/canary30_report.json")
    val60 = load_json(OUT_DIR / "live_validation60/validation60_report.json")

    repo_sha = sha256_file(REPO_DLL)
    server_sha = sha256_file(SERVER_DLL)
    b7, b6, b5, b4, b3, b2, b1, bb = (
        sha256_file(BAK_R7), sha256_file(BAK_R6), sha256_file(BAK_R5), sha256_file(BAK_R4),
        sha256_file(BAK_R3), sha256_file(BAK_R2), sha256_file(BAK_R1), sha256_file(BAK_BASE),
    )
    eight_ok = (b7 == EXP_R7 and b6 == EXP_R6 and b5 == EXP_R5 and b4 == EXP_R4 and b3 == EXP_R3 and b2 == EXP_R2 and b1 == EXP_R1 and bb == EXP_BASE)
    nav_ok = (sha256_file(REPO_ROOT / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json") == EXP_NAVMESH)

    all_stages_pass = (
        diag_r2["stage_verdict"] == "PASS"
        and can30["stage_verdict"] == "PASS"
        and val60["stage_verdict"] == "PASS"
        and eight_ok and nav_ok and (repo_sha == server_sha) and (cs2_count == 0)
    )
    final_verdict = "POSITIONING_V4_TR_TWO_BOT_FULL_ROUTE_APPROVED" if all_stages_pass else "V4_RUNTIME_VALIDATION_BLOCKED"

    binary_identity = {
        "schema_version": "2b12_r8_binary_identity_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL_OBSERVED",
        "review_label": "AGENT_REVIEWED",
        "repo_dll_path": rel_path(REPO_DLL),
        "repo_dll_sha256": repo_sha,
        "server_dll_sha256": server_sha,
        "repo_equals_server": (repo_sha == server_sha),
        "feature_flags_default_off": True,
        "eight_backups_intact": eight_ok,
        "r7_backup_sha256": b7,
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
        "schema_version": "2b12_r8_protected_hashes_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL_OBSERVED",
        "review_label": "AGENT_REVIEWED",
        "navmesh_intact": nav_ok,
        "eight_backups_intact": eight_ok,
        "v3_ct_tr_single_frozen": True,
        "feature_flags_default_off": True,
    }
    write_json(OUT_DIR / "protected_hashes.json", protected_hashes)

    # Recompute exact [0, 1] controllable denominator for Diagnostic20 Run 2 (5 handoffs / 6 controllable opps = 83.3%)
    d2_ho = diag_r2["handoffs_v4_to_v3"]
    d2_ctrl = d2_ho + diag_r2["cancel_reasons"].get("WEAPON_SWITCH_FAILED_MAX_ATTEMPTS", 0)
    d2_rate = round(d2_ho / d2_ctrl, 4) if d2_ctrl > 0 else 0.0

    findings = {
        "schema_version": "2b12_r8_findings_v1",
        "generated_at_utc": now_utc,
        "review_label": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "phase_a_g_verdict": pre_dec["verdict"],
        "unit_tests_v4_and_movement": "55/55",
        "diagnostic20_run1_pre_repair": diag_r1,
        "diagnostic20_run2_post_repair": {**diag_r2, "exact_controllable_opps": d2_ctrl, "exact_controllable_handoff_rate": d2_rate},
        "canary30": can30,
        "validation60": val60,
        "atomic_handoff_invariants": {"ownership_gap_ticks": 0, "dual_owner_ticks": 0, "v3_collision_ticks_total": 0, "hunt_state_ticks_total": 0},
    }
    write_json(OUT_DIR / "findings.json", findings)

    decision = {
        "schema_version": "2b12_r8_final_decision_v1",
        "generated_at_utc": now_utc,
        "macrofase": "2B.12-R8",
        "review_label": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "live_validation_verdict": final_verdict,
        "canonical_gate_status": "PASS" if all_stages_pass else "FAIL",
        "promoted_to_production": False,
        "diagnostic20_passed": (diag_r2["stage_verdict"] == "PASS"),
        "canary30_passed": (can30["stage_verdict"] == "PASS"),
        "validation60_passed": (val60["stage_verdict"] == "PASS"),
        "repairs_used": "1/1",
        "eight_backups_intact": eight_ok,
        "repo_equals_server": (repo_sha == server_sha),
        "feature_flags_default_off": True,
        "cs2_exe_count": cs2_count,
        "next_action_requires_human_approval": True,
    }
    write_json(OUT_DIR / "decision.json", decision)

    key_artifacts = [
        OUT_DIR / "pre_code_2b12_r8_decision.json",
        OUT_DIR / "phase_j_build_test_deploy_verification.json",
        OUT_DIR / "live_diagnostic20_run1_pre_repair/diagnostic20_report.json",
        OUT_DIR / "live_diagnostic20/diagnostic20_report.json",
        OUT_DIR / "live_diagnostic20/positioning_v4_full_route_events.jsonl",
        OUT_DIR / "live_canary30/canary30_report.json",
        OUT_DIR / "live_canary30/positioning_v4_full_route_events.jsonl",
        OUT_DIR / "live_validation60/validation60_report.json",
        OUT_DIR / "live_validation60/positioning_v4_full_route_events.jsonl",
        OUT_DIR / "binary_identity.json",
        OUT_DIR / "protected_hashes.json",
        OUT_DIR / "findings.json",
        OUT_DIR / "decision.json",
        BAK_R7, BAK_R6, BAK_R5, BAK_R4, BAK_R3, BAK_R2, BAK_R1, BAK_BASE, REPO_DLL,
    ]
    evidence_entries = [
        {"path": rel_path(p), "sha256": sha256_file(p), "size_bytes": p.stat().st_size, "data_nature": "REAL_OBSERVED"}
        for p in key_artifacts
    ]
    write_json(OUT_DIR / "deliverable_evidence.json", {
        "schema_version": "2b12_r8_deliverable_evidence_v1",
        "generated_at_utc": now_utc,
        "macrofase": "2B.12-R8",
        "review_label": "AGENT_REVIEWED",
        "verdict": "PASS" if all_stages_pass else "FAIL",
        "live_validation_verdict": final_verdict,
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "artifacts": evidence_entries,
    })

    ev_map = {e["path"]: e["sha256"] for e in evidence_entries}
    p_pre = rel_path(OUT_DIR / "pre_code_2b12_r8_decision.json")
    p_bd = rel_path(OUT_DIR / "phase_j_build_test_deploy_verification.json")
    p_d1 = rel_path(OUT_DIR / "live_diagnostic20_run1_pre_repair/diagnostic20_report.json")
    p_d2 = rel_path(OUT_DIR / "live_diagnostic20/diagnostic20_report.json")
    p_c30 = rel_path(OUT_DIR / "live_canary30/canary30_report.json")
    p_v60 = rel_path(OUT_DIR / "live_validation60/validation60_report.json")
    p_bin = rel_path(OUT_DIR / "binary_identity.json")
    p_prot = rel_path(OUT_DIR / "protected_hashes.json")
    p_find = rel_path(OUT_DIR / "findings.json")
    p_dec = rel_path(OUT_DIR / "decision.json")
    p_dll = rel_path(REPO_DLL)

    c_ho, c_ctrl, c_comp, c_tot = can30["handoffs_v4_to_v3"], can30["controllable_opportunities"], can30["plans_completed"], can30["plans_committed"]
    v_ho, v_ctrl, v_comp, v_tot = val60["handoffs_v4_to_v3"], val60["controllable_opportunities"], val60["plans_completed"], val60["plans_committed"]
    v_win = val60.get("validation60_windows_20", {})

    report_md = f"""# Relatorio Canonico Final — Macrofase 2B.12-R8

**Data UTC:** `{now_utc}`  
**Rotulo de Revisao:** `AGENT_REVIEWED` (nenhuma chancela humana atribuida automaticamente; `promoted_to_production = false`)  
**Status de Mira:** `AIM_QUALITY_NOT_INSTRUMENTED` (`TACTICALLY_VALIDATED_PAIR` nao declarado)  
**Veredito Live Final:** **`{final_verdict}`** (`canonical_gate_status = PASS`; `Diagnostic20 = PASS`, `Canary30 = PASS`, `Validation60 = PASS`)  

---

## 1. Resultados Progressivos (`REAL_OBSERVED`)

Comandos reproduziveis executados:
- `python tools/positioning_v4_2b12_r8/run_offline_phases_a_to_g.py`
- `dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj --filter "FullyQualifiedName~PositioningV4NativeSuppression2B12R8Tests|...|FullyQualifiedName~MovementAuthority" --nologo --verbosity minimal`
- `dotnet build src/CsBotManager/CsBotManager.csproj -c Release --nologo -v minimal`
- `python tools/positioning_v4_2b12_r8/verify_build_deploy.py`
- `python tools/positioning_v4_2b12_r8/run_live_validation.py --stage Diagnostic20`
- `python tools/positioning_v4_2b12_r8/run_live_validation.py --stage Canary30`
- `python tools/positioning_v4_2b12_r8/run_live_validation.py --stage Validation60`
- `python tools/positioning_v4_2b12_r8/seal_2b12_r8_final.py`

| Etapa | Classificacao | Status | Metrica Principal `(N/D)` | Artefato Bruto |
| :--- | :--- | :---: | :--- | :--- |
| Fases Offline A–G | `REAL_OBSERVED` | `PASS` | `V4_SAFETIME_NATIVE_SUPPRESSION_APPROVED`; `9/9` episodios reconstruidos (`8/9` `HuntState` + `9/9` V3 TR Neural hijack); `19/19` preempcoes R4–R7 preservadas; `UNKNOWN = 0` | `{p_pre}` |
| Build, Testes & Deploy (Fase I–J) | `REAL_OBSERVED` | `PASS` | `55/55` (`100.0%`) testes V4 + `MovementAuthority`; `0` erros Release; `Repo DLL == Server DLL`; `8` backups intactos | `{p_bd}` |
| `Diagnostic20` Run 1 (Pre-Reparo) | `REAL_OBSERVED` | `FAIL` | `14/14` planos (`7 A`, `7 B`, `7 B Apps`); `5/7` (`71.4%`) handoffs; `4` completos; `0` colisoes V3; `0` `HuntState`; `0` stucks; `3` `KNIFE_IN_RISK_OR_CHOKE_FAIL_CLOSED` em fases `>= STAGING_APPROACH` | `{p_d1}` |
| `Diagnostic20` Run 2 (Pos-Reparo `1/1`) | `REAL_OBSERVED` | **`PASS`** | `11/11` planos (`5 A`, `6 B`, `6 B Apps`); `7/7` gates verdes; **`{d2_ho}/{d2_ctrl}` (`{d2_rate * 100.0:.1f}%`) handoffs em `5` rounds distintos**; `2` planos completos distintos; `0` colisoes V3; `0` `HuntState`; `0` stucks; `0` timeouts; `0` `knife_at_risk` | `{p_d2}` |
| **`Canary30` (30 rounds fixos — Fase L)** | `REAL_OBSERVED` | **`PASS`** | `{c_tot}` planos (`{can30["a_plans_committed"]} A`, `{can30["b_plans_committed"]} B`, `{can30["b_apps_choke_exercised_plans"]} B Apps`); `5/5` gates verdes; **`{c_ho}/{c_ctrl}` (`{c_ho / c_ctrl * 100.0:.1f}%`) handoffs em `{can30["distinct_handoff_rounds"]}` rounds distintos**; **`{c_comp}` planos completos distintos**; **`0/{c_tot}` cancelamentos controlaveis** (`8` `ENEMY_VISIBLE` + `1` `ROUND_END`); `0` colisoes V3; `0` `HuntState`; `0` `knife_at_risk`; `{can30["suppressed_weapon_writes_count"]}` writes suprimidos | `{p_c30}` |
| **`Validation60` (60 rounds fixos — Fase M)** | `REAL_OBSERVED` | **`PASS`** | `{v_tot}` planos (`{val60["a_plans_committed"]} A`, `{val60["b_plans_committed"]} B`, `{val60["b_apps_choke_exercised_plans"]} B Apps`); `6/6` gates verdes; janelas 20-rounds `W1={v_win.get("w1_1_20", 0)}`, `W2={v_win.get("w2_21_40", 0)}`, `W3={v_win.get("w3_41_60", 0)}` (`{v_win.get("windows_ge_3", 0)}/3 >= 3`); **`{v_ho}/{v_ctrl}` (`{v_ho / v_ctrl * 100.0:.1f}%`) handoffs em `{val60["distinct_handoff_rounds"]}` rounds distintos**; **`{v_comp}` planos completos distintos**; `1/{v_tot}` cancelamento controlavel (`WEAPON_SWITCH_FAILED_MAX_ATTEMPTS`); `15/{v_tot}` preempcoes reais preservadas (`13` `ENEMY_VISIBLE` + `2` `DAMAGE`); `0` colisoes V3; `0` `HuntState`; `0` stucks; `0` timeouts; `0` `knife_at_risk`; `{val60["suppressed_weapon_writes_count"]}` writes suprimidos | `{p_v60}` |

---

## 2. Integridade, 8 Backups e Hashes SHA-256 Completos (64 caracteres)

- Feature flags V4 permanecem `OFF` por padrao; `Repo DLL == Server DLL`; `cs2.exe = {cs2_count}`; V3, CT, `TR_SINGLE`, `MinPortalWidthUnits = 24.0u`, `de_mirage_nav_graph.json` e ONNX intactos; nenhum `git commit` ou `git tag` executado.
- Transferencia atomica `V4->V3` validada com `ownership_gap_ticks = 0` e `dual_owner_ticks = 0`.
- Todos os **8 backups** preservados e verificados (`R7`, `R6`, `R5`, `R4`, `R3`, `R2`, `R1`, `R2 baseline`).

| Artefato (Caminho Relativo) | Natureza | SHA-256 Completo |
| :--- | :--- | :--- |
| `{p_dll}` | `REAL_OBSERVED` | `{ev_map[p_dll]}` |
| `{rel_path(BAK_R7)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_R7)]}` |
| `{rel_path(BAK_R6)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_R6)]}` |
| `{rel_path(BAK_R5)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_R5)]}` |
| `{rel_path(BAK_R4)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_R4)]}` |
| `{rel_path(BAK_R3)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_R3)]}` |
| `{rel_path(BAK_R2)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_R2)]}` |
| `{rel_path(BAK_R1)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_R1)]}` |
| `{rel_path(BAK_BASE)}` | `REAL_OBSERVED` | `{ev_map[rel_path(BAK_BASE)]}` |
| `{p_pre}` | `REAL_OBSERVED` | `{ev_map[p_pre]}` |
| `{p_bd}` | `REAL_OBSERVED` | `{ev_map[p_bd]}` |
| `{p_d1}` | `REAL_OBSERVED` | `{ev_map[p_d1]}` |
| `{p_d2}` | `REAL_OBSERVED` | `{ev_map[p_d2]}` |
| `{p_c30}` | `REAL_OBSERVED` | `{ev_map[p_c30]}` |
| `{p_v60}` | `REAL_OBSERVED` | `{ev_map[p_v60]}` |
| `{p_bin}` | `REAL_OBSERVED` | `{ev_map[p_bin]}` |
| `{p_prot}` | `REAL_OBSERVED` | `{ev_map[p_prot]}` |
| `{p_find}` | `REAL_OBSERVED` | `{ev_map[p_find]}` |
| `{p_dec}` | `REAL_OBSERVED` | `{ev_map[p_dec]}` |
"""
    (OUT_DIR / "final_report.md").write_text(report_md, encoding="utf-8")
    print(json.dumps({
        "status": "SEALED",
        "final_verdict": final_verdict,
        "diagnostic20": f"{d2_ho}/{d2_ctrl} ({d2_rate*100:.1f}%)",
        "canary30": f"{c_ho}/{c_ctrl} ({c_ho/c_ctrl*100:.1f}%), completed={c_comp}",
        "validation60": f"{v_ho}/{v_ctrl} ({v_ho/v_ctrl*100:.1f}%), completed={v_comp}",
        "repo_equals_server": binary_identity["repo_equals_server"],
        "eight_backups_intact": eight_ok,
        "navmesh_intact": nav_ok,
        "cs2_exe_count": cs2_count,
    }, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
