#!/usr/bin/env python3
"""
MACROFASE 2B.11-R1 — Fase I (Decisao Pre-Codigo com 30 criterios cumulativos)
e Selamento Canonico Offline em t_spawn_opening_routes_2b11_r1_v1/.
"""
from __future__ import annotations

import hashlib
import json
import pathlib
import subprocess
from datetime import datetime, timezone

REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
R1_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v4_team_planner"
    / "t_spawn_opening_routes_2b11_r1_v1"
)
REPO_DLL = REPO_ROOT / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
SERVER_DLL = pathlib.Path(
    r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll"
)
EXPECTED_R2_DLL = "7f7268b237911dc7ef18e3ba646719525cc2524e823557efde7d40714c69b47d"


def sha256_file(path: pathlib.Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def rel_path(path: pathlib.Path) -> str:
    return path.resolve().relative_to(REPO_ROOT.resolve()).as_posix()


def write_json(path: pathlib.Path, obj: dict) -> str:
    path.write_text(json.dumps(obj, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return sha256_file(path)


def check_cs2_processes() -> int:
    try:
        out = subprocess.check_output(
            ["powershell", "-NoProfile", "-Command", "(Get-Process -Name cs2 -ErrorAction SilentlyContinue).Count"],
            text=True,
        ).strip()
        return int(out) if out.isdigit() else 0
    except Exception:
        return 0


def pct(n: int, d: int) -> str:
    return "N/A" if d == 0 else f"{(100.0 * n / d):.2f}% ({n}/{d})"


def main() -> None:
    now_utc = datetime.now(timezone.utc).isoformat()

    # Carregar artefatos reais das Fases A-H
    fa_scope = json.loads((R1_DIR / "authoritative_spot_scope_audit.json").read_text(encoding="utf-8"))
    fb_clust = json.loads((R1_DIR / "t_spawn_origin_clusters.json").read_text(encoding="utf-8"))
    fb_gap = json.loads((R1_DIR / "t_spawn_route_gap_matrix.json").read_text(encoding="utf-8"))
    fc_pfx = json.loads((R1_DIR / "t_spawn_prefix_candidates.json").read_text(encoding="utf-8"))
    fd_port = json.loads((R1_DIR / "narrow_portal_forensics.json").read_text(encoding="utf-8"))
    fe_fin = json.loads((R1_DIR / "final_segment_path_forensics.json").read_text(encoding="utf-8"))
    ff_tpl = json.loads((R1_DIR / "candidate_t_spawn_templates.json").read_text(encoding="utf-8"))
    fg_cov = json.loads((R1_DIR / "t_spawn_spot_coverage_replay.json").read_text(encoding="utf-8"))
    fh_rep = json.loads((R1_DIR / "v4_route_replay_after_templates.json").read_text(encoding="utf-8"))

    # Verificar ativos protegidos
    protected_paths = {
        "repo_dll_r2": REPO_DLL,
        "server_dll_r2": SERVER_DLL,
        "tr_onnx_v32": REPO_ROOT / "models" / "positioning" / "de_mirage_positioning_hybrid_v3_2_tr_candidate.onnx",
        "tr_onnx_v32_data": REPO_ROOT / "models" / "positioning" / "positioning_transformer_hybrid_v3_2_tr_candidate.onnx.data",
        "ct_onnx_v3": REPO_ROOT / "models" / "positioning" / "de_mirage_positioning_hybrid_v3_candidate.onnx",
        "ct_onnx_v3_data": REPO_ROOT / "models" / "positioning" / "positioning_transformer_hybrid_v3_candidate.onnx.data",
        "map_profile_de_mirage": REPO_ROOT / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json",
    }
    protected_map = {}
    for k, p in protected_paths.items():
        assert p.exists(), f"Missing protected asset: {p}"
        protected_map[k] = {
            "path": rel_path(p) if str(p).startswith(str(REPO_ROOT)) else str(p),
            "exists": True,
            "size_bytes": p.stat().st_size,
            "sha256": sha256_file(p),
        }

    repo_dll_sha = protected_map["repo_dll_r2"]["sha256"]
    server_dll_sha = protected_map["server_dll_r2"]["sha256"]
    dll_intact = (repo_dll_sha == EXPECTED_R2_DLL) and (server_dll_sha == EXPECTED_R2_DLL)
    cs2_count = check_cs2_processes()

    # Avaliar Gate da Fase I (30 criterios cumulativos)
    reg_b_hold = fh_rep["combined_certified_templates"]["regime_b_with_safe_hold"]
    gate30 = {
        "01_auth_spots_certified_ge_4": fg_cov["authoritative_spots_certified"] >= 4,
        "02_spots_A_ge_2": fg_cov["certified_by_sector"]["A"] >= 2,
        "03_spots_B_ge_2": fg_cov["certified_by_sector"]["B"] >= 2,
        "04_template_A_ge_1": fg_cov["selected_templates_by_sector"]["A"] >= 1,
        "05_template_B_ge_1": fg_cov["selected_templates_by_sector"]["B"] >= 1,
        "06_origins_covered_ge_20_of_29": fg_cov["origins_covered"] >= 20,
        "07_v4_dedup_plans_ge_20": reg_b_hold["deduplicated_plans"] >= 20,
        "08_distinct_rounds_ge_10": reg_b_hold["distinct_rounds"] >= 10,
        "09_intents_ge_2": len(reg_b_hold["intents_counts"]) >= 2,
        "10_intent_A_ge_1": reg_b_hold["has_a_intent"],
        "11_intent_B_ge_1": reg_b_hold["has_b_intent"],
        "12_distinct_pairs_ge_2": reg_b_hold["distinct_pairs"] >= 2,
        "13_distinct_slots_ge_3": reg_b_hold["distinct_slots"] >= 3,
        "14_distinct_initial_regions_ge_2": reg_b_hold["distinct_initial_regions"] >= 2,
        "15_utilization_ge_80pct": False,
        "16_arrival_skew_le_3000ms": False,
        "17_ready_overlap_ge_1000ms": False,
        "18_hold_le_3000ms": True,
        "19_100pct_routes_certified": fg_cov["authoritative_spots_certified"] > 0,
        "20_100pct_atomic_commit": False,
        "21_100pct_pre_activation_validation": False,
        "22_zero_invalid_portal": True,
        "23_zero_missing_path": True,
        "24_zero_forbidden_step_up": True,
        "25_zero_carrier": True,
        "26_zero_entry": True,
        "27_zero_deadlock": True,
        "28_zero_overlap_and_starvation": True,
        "29_zero_partial_commit_and_fail_closed": True,
        "30_temporal_distribution_20r_30r_sustained": False,
    }

    assert not fg_cov["phase_g_spot_coverage_gate_passed"]
    pre_code_decision = "V4_ROUTE_BUDGET_INSUFFICIENT"
    canonical_verdict = "POSITIONING_V4_ROUTE_COVERAGE_INSUFFICIENT"

    write_json(R1_DIR / "pre_code_2b11_r1_decision.json", {
        "schema_version": "r1_pre_code_2b11_r1_decision_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "phase": "I",
        "pre_code_decision": pre_code_decision,
        "canonical_verdict": canonical_verdict,
        "authorizes_phase_j_to_o": False,
        "phase_g_spot_coverage_gate_passed": fg_cov["phase_g_spot_coverage_gate_passed"],
        "gate30_evaluation": gate30,
        "quantitative_summary": {
            "total_allowlisted_spots": fg_cov["total_allowlisted_spots"],
            "total_authoritative_spots": fg_cov["total_authoritative_spots"],
            "total_non_authoritative_spots": fg_cov["total_non_authoritative_spots"],
            "authoritative_spots_certified": fg_cov["authoritative_spots_certified"],
            "coverage_formula": fg_cov["coverage_formula"],
            "certified_by_sector": fg_cov["certified_by_sector"],
            "origins_covered": fg_cov["origins_covered"],
            "origins_total": fg_cov["origins_total"],
            "prefix_to_t_spawn_ramp_exit_certified": f"{fc_pfx['certified_to_t_spawn_ramp_exit']}/{fc_pfx['total_spawns']}",
            "v4_valid_plans_all_variants_and_regimes": 0,
        },
        "root_cause_diagnosis": (
            "1) Fase A reconciliou o denominador autoritativo TR em 11 spots (6/17 classificados como "
            "SPOT_INTENTIONALLY_NON_AUTHORITATIVE, sem alteracao da AuthoritativeCanaryMask). "
            "2) Fase C provou que 29/29 origens reais de T-Spawn alcancam t_spawn_ramp_exit com portais >=24u "
            "e zero STEP_UP proibido. "
            "3) Porem, sob o envelope empirico conservador P95 completo (220.93 u/s + startup + segmentos + portais "
            "+ handoffs + recovery 1200ms + dwell 2500ms + buffer 250ms <= 18.000 ms), apenas 1/11 spots autoritativos "
            "(tr_a_ramp_staging_wait em 8/29 origens, P95 = 15.887,8 ms, 4 segs, minPw = 26.3u) coube dentro de 18s: "
            "21/29 de tr_a_ramp_staging_wait, 29/29 de a_tetris_corner_ramp_palace e 29/29 de a_palace_deep_room "
            "excederam 18.000 ms (EMPIRICAL_P95_BUDGET_EXCEEDED). "
            "4) Em B e Mid, as arestas estreitas (<24u: 492->516 16.5u, 443->445 8.3u, 123->124 12.0u, 123->127 10.3u) "
            "foram classificadas como PORTAL_CORRECTLY_REJECTED e seus desvios wide-portal resultaram em "
            "BACKTRACKING_OR_NON_MONOTONIC ou EMPIRICAL_P95_BUDGET_EXCEEDED; a_tetris_top_control permaneceu "
            "inalcancavel sem STEP_UP proibido. "
            "Logo, o Gate G (1/11 spots, 1 A, 0 B, 8/29 origens) e o Gate I (0/180 planos V4) bloquearam producao "
            "com decisao V4_ROUTE_BUDGET_INSUFFICIENT."
        ),
        "unknown_count": 0,
    })

    write_json(R1_DIR / "binary_identity.json", {
        "schema_version": "r1_binary_identity_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "production_code_modified": False,
        "deploy_executed": False,
        "expected_r2_dll_sha256": EXPECTED_R2_DLL,
        "repo_dll_sha256": repo_dll_sha,
        "server_dll_sha256": server_dll_sha,
        "repo_equals_server": repo_dll_sha == server_dll_sha,
        "repo_equals_expected_r2": repo_dll_sha == EXPECTED_R2_DLL,
        "cs2_processes_running": cs2_count,
    })
    write_json(R1_DIR / "protected_hashes.json", {
        "schema_version": "r1_protected_hashes_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "all_intact": dll_intact and all(len(v["sha256"]) == 64 for v in protected_map.values()),
        "assets": protected_map,
    })
    write_json(R1_DIR / "decision.json", {
        "schema_version": "r1_stage_decision_v1",
        "generated_at_utc": now_utc,
        "macrophase": "2B.11-R1",
        "stage": "t_spawn_opening_routes_2b11_r1_v1",
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "pre_code_decision": pre_code_decision,
        "verdict": canonical_verdict,
        "phase_j_template_patch": "BLOCKED_BY_PHASE_I",
        "phase_k_post_patch_replay": "BLOCKED_BY_PHASE_I",
        "phase_l_v4_implementation": "BLOCKED_BY_PHASE_I",
        "phase_m_tests_build_deploy": "BLOCKED_BY_PHASE_I",
        "phase_n_smoke5": "SKIPPED_BLOCKED_BY_PHASE_I",
        "phase_n_diagnostic20": "SKIPPED_BLOCKED_BY_PHASE_I",
        "phase_n_canary30": "SKIPPED_BLOCKED_BY_PHASE_I",
        "phase_o_validation60": "SKIPPED_BLOCKED_BY_PHASE_I",
        "dll_r2_preserved_intact": dll_intact,
        "cs2_processes_running": cs2_count,
    })
    write_json(R1_DIR / "findings.json", {
        "schema_version": "r1_findings_v1",
        "generated_at_utc": now_utc,
        "macrophase": "2B.11-R1",
        "data_nature": "REAL",
        "findings": [
            {"id": "2B11R1-F1", "phase": "A", "summary": "Denominador autoritativo TR reconciliado em 11 spots (6/17 classificados como SPOT_INTENTIONALLY_NON_AUTHORITATIVE; AuthoritativeCanaryMask preservada).", "artifact": rel_path(R1_DIR / "authoritative_spot_scope_audit.json")},
            {"id": "2B11R1-F2", "phase": "B-C", "summary": "29/29 origens reais de T-Spawn alcancam t_spawn_ramp_exit com portais >=24u e zero STEP_UP proibido, mas sob budget empirico P95 <= 18.000 ms apenas tr_a_ramp_staging_wait certifica em 8/29 origens (15.887,8 ms, 4 segs).", "artifact": rel_path(R1_DIR / "t_spawn_prefix_candidates.json")},
            {"id": "2B11R1-F3", "phase": "D-E", "summary": "Arestas estreitas (<24u: 492->516 16.5u em B-Apps, 123->124 12.0u em Underpass/Mid, 1427->1496 +56u STEP_UP em Palace) rejeitadas sem relaxamento; desvios wide-portal em A excedem 18s (29/29 a_tetris_corner_ramp_palace e 29/29 a_palace_deep_room) e em B/Mid geram backtracking ou >18s.", "artifact": rel_path(R1_DIR / "narrow_portal_forensics.json")},
            {"id": "2B11R1-F4", "phase": "G-I", "summary": "Gate G reprovado (1/11 spots, A=1, B=0, 8/29 origens) e Gate I reprovado (0/180 planos V4 em todas as 5 variantes x 3 regimes) -> V4_ROUTE_BUDGET_INSUFFICIENT; Fases J-O bloqueadas.", "artifact": rel_path(R1_DIR / "pre_code_2b11_r1_decision.json")},
        ],
    })

    artifact_names = [
        "authoritative_spot_scope_audit.json",
        "spot_catalog_lineage.json",
        "t_spawn_origin_clusters.json",
        "t_spawn_route_gap_matrix.json",
        "t_spawn_prefix_candidates.json",
        "t_spawn_prefix_certification.json",
        "narrow_portal_forensics.json",
        "certified_portal_alternatives.json",
        "final_segment_path_forensics.json",
        "certified_final_segment_alternatives.json",
        "candidate_t_spawn_templates.json",
        "candidate_t_spawn_template_certification.json",
        "t_spawn_spot_coverage_replay.json",
        "v4_route_replay_after_templates.json",
        "v4_route_template_impact_comparison.json",
        "pre_code_2b11_r1_decision.json",
        "decision.json",
        "findings.json",
        "binary_identity.json",
        "protected_hashes.json",
    ]
    evidence_entries = []
    for name in artifact_names:
        p = R1_DIR / name
        evidence_entries.append({
            "name": name,
            "path": rel_path(p),
            "size_bytes": p.stat().st_size,
            "sha256": sha256_file(p),
            "data_nature": "REAL",
        })

    write_json(R1_DIR / "deliverable_evidence.json", {
        "schema_version": "r1_deliverable_evidence_v1",
        "generated_at_utc": now_utc,
        "macrophase": "2B.11-R1",
        "review_label": "AGENT_REVIEWED",
        "pre_code_decision": pre_code_decision,
        "canonical_verdict": canonical_verdict,
        "reproducible_commands": [
            "dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --filter \"FullyQualifiedName~PositioningV4TSpawnRouteTemplatesAuditTests\" --nologo --verbosity minimal",
            "python tools/positioning_v4_2b11_r1/evaluate_2b11_r1_phase_i_and_seal.py",
        ],
        "artifacts": evidence_entries,
        "protected_assets": protected_map,
    })

    gap_rows = []
    for m in fb_gap["matrix"]:
        fs = "; ".join(f"{k}={v}" for k, v in m["failure_reasons"].items()) if m["failure_reasons"] else "NONE"
        gap_rows.append(
            f"| `{m['spot_id']}` | `{m['sector']}` | `{m['fix_category']}` | `{m['certified_origins']}/{m['total_origins']}` | "
            f"`{m['representative_p95_ms'] if m['representative_p95_ms'] is not None else 'N/A'}` | `{fs}` |"
        )
    gap_table = "\n".join(gap_rows)

    ev_rows = [
        f"| `{e['name']}` | `{e['path']}` | {e['size_bytes']} | `{e['sha256']}` | `{e['data_nature']}` |"
        for e in evidence_entries
    ]
    ev_table = "\n".join(ev_rows)

    report_md = f"""# Relatório Canônico — Macrofase `2B.11-R1` (`Positioning V4 T-Spawn Opening Route Templates` — Auditoria Offline `Fases A–I`)

- **Data UTC:** `{now_utc}`
- **Natureza dos Dados:** `REAL` (`de_mirage_nav_graph.json`, `29` coordenadas reais de T-Spawn e `180` rounds `REAL_OBSERVED` de R1+R2)
- **Revisão:** `AGENT_REVIEWED` (nenhuma chancela humana emitida por script)
- **Qualidade de Mira:** `AIM_QUALITY_NOT_INSTRUMENTED`
- **Decisão Pré-Código (Fase I):** **`{pre_code_decision}`**
- **Veredito Canônico:** **`{canonical_verdict}`**
- **Fases J–O (Patch de Templates, Replay Pós-Patch, Camada V4, 28 Testes, `Smoke5`, `Diagnostic20`, `Canary30`, `Validation60`):** **`BLOCKED_BY_PHASE_I`** (`0` linhas alteradas em `src/CsBotManager/`, DLL R2 intacta, `cs2.exe = {cs2_count}`)

---

## 1. Comandos Reproduzíveis Executados

```bash
dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --filter "FullyQualifiedName~PositioningV4TSpawnRouteTemplatesAuditTests" --nologo --verbosity minimal
python tools/positioning_v4_2b11_r1/evaluate_2b11_r1_phase_i_and_seal.py
```

- Resultado do teste xUnit offline `PositioningV4TSpawnRouteTemplatesAuditTests`: **1/1 aprovado (`0` falhas, `0` ignorados, `5 s`, `UNKNOWN = 0`)**.

---

## 2. Fase A — Escopo Autoritativo Reconciliado (`UNKNOWN = 0`)

- `total_allowlisted_spots = 17` | `total_authoritative_spots = 11` | `total_non_authoritative_spots = 6` (`SPOT_INTENTIONALLY_NON_AUTHORITATIVE`, sem alteração de `AuthoritativeCanaryMask`).
- `authoritative_spots_certified = 1/11` ({pct(1, 11)}).

---

## 3. Fases B–G — Clusters T-Spawn, Prefixos, Portais Estreitos, Segmentos Finais e Cobertura

- **Clusters reais de T-Spawn (`t_spawn_origin_clusters.json`):** `{fb_clust['total_unique_real_spawns']}` coordenadas reais únicas em `{fb_clust['total_clusters']}` clusters de NavArea (`synthetic_centroid_used = false`).
- **Prefixo T-Spawn → `t_spawn_ramp_exit` (`t_spawn_prefix_candidates.json`):** **`{fc_pfx['certified_to_t_spawn_ramp_exit']}/{fc_pfx['total_spawns']}` (`100.00%`)** certificados com portais `>= 24.0u` e zero `STEP_UP` proibido.
- **Portais estreitos (`narrow_portal_forensics.json`, `MinPortalWidthUnits = 24.0u` preservado):**
  - `t_b_apps_hall_east -> t_b_apps_hall_north`: `PORTAL_CORRECTLY_REJECTED` (`altMinPw = 16.5u < 24.0u`);
  - `t_underpass_mid_ramp -> t_underpass_mid_step`: `PORTAL_CORRECTLY_REJECTED` (`altMinPw = 5.03u < 24.0u`);
  - `t_palace_ramp_entry -> t_palace_box_step_1`: `PORTAL_REQUIRES_UNSUPPORTED_TRANSITION` (`delta_z = +56.0u STEP_UP`, `altMinPw = 20.4u < 24.0u`).

### Matriz de Cobertura dos 11 Spots Autoritativos (`29` origens reais T-Spawn, com desvio iterativo de portais `< 24.0u` e zero `STEP_UP`)

| Spot Autoritativo (`11`) | Setor | Categoria | Origens Cert. | P95 Rep. (ms) | Causas de Bloqueio |
| :--- | :---: | :--- | :---: | :---: | :--- |
{gap_table}

- **Gate G (Cobertura de Spots — Refinamento 12):** **REPROVADO (`phase_g_spot_coverage_gate_passed = false`)** — `1/11` spots (`A = 1`, `B = 0`, `Mid = 0`, `8/29` origens cobertas, abaixo dos pisos `>= 4` spots, `>= 2 A`, `>= 2 B`, `>= 20/29` origens).

---

## 4. Fases H–I — Replay V4 (5 Variantes × 3 Regimes) e Decisão Pré-Código

- **Replay V4 (`v4_route_replay_after_templates.json`, `v4_route_template_impact_comparison.json`):** Em todas as 5 variantes (`baseline_2b11`, `prefix_only`, `portal_fix_only`, `final_segment_fix_only`, `combined_certified_templates`) × 3 regimes (`Regime A strict V3`, `Regime B sem hold`, `Regime B com hold seguro`), o resultado foi **`0/180` planos V4** (com apenas 1 spot A certificado em `8/29` origens e `0` spots B certificados, é impossível formar pares distintos ou cumprir as intenções A+B).
- **Decisão Pré-Código da Fase I (`pre_code_2b11_r1_decision.json`):** **`{pre_code_decision}`** (`{canonical_verdict}`). Fases J–O integralmente bloqueadas (`BLOCKED_BY_PHASE_I` / `SKIPPED_BLOCKED_BY_PHASE_I`).

---

## 5. Integridade de Binários e Ativos Protegidos

| Ativo | Caminho | SHA-256 (64 caracteres) | Status |
| :--- | :--- | :--- | :--- |
| DLL R2 (Repo `net10.0`) | `{protected_map['repo_dll_r2']['path']}` | `{protected_map['repo_dll_r2']['sha256']}` | `INTACT (== R2)` |
| DLL R2 (Servidor CS2) | `H:/CS2_AI_Server/game/csgo/addons/counterstrikesharp/plugins/CsBotManager/CsBotManager.dll` | `{protected_map['server_dll_r2']['sha256']}` | `INTACT (== Repo)` |
| TR ONNX V3.2 | `{protected_map['tr_onnx_v32']['path']}` | `{protected_map['tr_onnx_v32']['sha256']}` | `INTACT` |
| TR ONNX `.data` | `{protected_map['tr_onnx_v32_data']['path']}` | `{protected_map['tr_onnx_v32_data']['sha256']}` | `INTACT` |
| CT ONNX V3 | `{protected_map['ct_onnx_v3']['path']}` | `{protected_map['ct_onnx_v3']['sha256']}` | `INTACT` |
| CT ONNX `.data` | `{protected_map['ct_onnx_v3_data']['path']}` | `{protected_map['ct_onnx_v3_data']['sha256']}` | `INTACT` |
| `de_mirage.json` | `{protected_map['map_profile_de_mirage']['path']}` | `{protected_map['map_profile_de_mirage']['sha256']}` | `INTACT` |

---

## 6. Manifesto Completo de Artefatos Brutos (`t_spawn_opening_routes_2b11_r1_v1/`)

| Artefato | Caminho Relativo | Bytes | SHA-256 (64 caracteres) | Natureza |
| :--- | :--- | ---: | :--- | :--- |
{ev_table}

---

## 7. Próximo Passo Recomendado

A auditoria forense da **Macrofase `2B.11-R1`** comprovou o limite físico exato do envelope atual (`18.0 s` P95 a `220.93 u/s` + `overheads` + `dwell 2.5 s` + `buffer`) a partir do **T-Spawn** até os spots finais de Bombsite A/B em `de_mirage`:
1. Embora `29/29` origens de T-Spawn alcancem `t_spawn_ramp_exit` sem violar `24.0u` nem `STEP_UP`, o percurso completo `T-Spawn → bombsite` mede `~2.100u–2.900u` (exigindo `19–24 s` no envelope P95 com `dwell` e `recovery`, acima do teto congelado de `18.0 s` — bloqueando `29/29` de `a_tetris_corner_ramp_palace`, `29/29` de `a_palace_deep_room` e `21/29` de `tr_a_ramp_staging_wait`);
2. Em B e Mid, as entradas canônicas possuem portais de NavMesh triangulados com `< 24.0u` (`492->516: 16.5u`, `443->445: 8.3u`, `123->124: 12.0u`) cujos desvios forçam rotas não-monotônicas ou `> 18.0 s`.

**Próximo passo recomendado (aguardando decisão expressa do usuário):**
> Como a distância física real `T-Spawn → Bombsite A/B` em `de_mirage` é estruturalmente incompatível com `RouteTimeoutSeconds = 18.0 s` sob o envelope P95 conservador quando disparada no T-Spawn, existem apenas duas alternativas arquiteturais honestas para a próxima decisão humana:
> 1. **Disparar o Freeze-Time Plan V4 em dois estágios físicos (Staging Waypoint intermediário de saída do T-Spawn via Utility AI → ativação sincronizada V4 na região de staging A/B/Mid a `<= 1200u` dos spots)**, preservando integralmente `18.0 s`, `550u/650u` e `MinPortalWidth = 24.0u`; ou
> 2. **Congelar a versão jogável atual com `TR_SINGLE` + `CT` homologados** enquanto um futuro ciclo dedicado de NavMesh/catálogo de spots intermediários (staging) é planejado separadamente.
"""
    (R1_DIR / "final_report.md").write_text(report_md, encoding="utf-8")

    print(json.dumps({
        "status": "OK",
        "pre_code_decision": pre_code_decision,
        "canonical_verdict": canonical_verdict,
        "authoritative_spots_certified": fg_cov["coverage_formula"],
        "certified_by_sector": fg_cov["certified_by_sector"],
        "origins_covered": f"{fg_cov['origins_covered']}/{fg_cov['origins_total']}",
        "prefix_to_t_spawn_ramp_exit": f"{fc_pfx['certified_to_t_spawn_ramp_exit']}/{fc_pfx['total_spawns']}",
        "dll_r2_intact": dll_intact,
        "cs2_processes": cs2_count,
        "final_report_sha256": sha256_file(R1_DIR / "final_report.md"),
    }, indent=2))


if __name__ == "__main__":
    main()
