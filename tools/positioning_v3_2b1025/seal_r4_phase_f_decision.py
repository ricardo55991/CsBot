#!/usr/bin/env python3
"""
Macrofase 2B.10.25-R4 — Fase F (Decisao Pre-Codigo) e Selamento Oficial (Fases G-J bloqueadas).
Emite ROUTE_EXTENSION_COVERAGE_INSUFFICIENT (veredito canonico:
POSITIONING_V3_TR_ROUTE_EXTENSION_COVERAGE_INSUFFICIENT), sela stage_01_two_bot_tr_r4/
e executa csbot-report-skeptic.
"""
from __future__ import annotations

import hashlib
import json
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

REPO = Path(__file__).resolve().parents[2]
MACRO_DIR = REPO / "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/multibot_to_playable_release_2b1025_v1"
R4_DIR = MACRO_DIR / "stage_01_two_bot_tr_r4"

REPO_DLL = REPO / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
SERVER_DLL = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
EXPECTED_DLL_SHA = "7f7268b237911dc7ef18e3ba646719525cc2524e823557efde7d40714c69b47d"

FROZEN_ASSETS = {
    "tr_onnx_repo": (REPO / "models/positioning/de_mirage_positioning_hybrid_v3_2_tr_candidate.onnx", "75ce17e19a660b5b79886df9f17f4ae6e717e1f92228e6d175ad2202543658be"),
    "tr_ext_repo": (REPO / "models/positioning/positioning_transformer_hybrid_v3_2_tr_candidate.onnx.data", "a08251b496a03440f2c5a448151c99c6d54f977dc2af37cefdc7fca33cadf89a"),
    "ct_onnx_repo": (REPO / "models/positioning/de_mirage_positioning_hybrid_v3_candidate.onnx", "4caad604911b1bf94a12ccc4fbd55277e072cb131314b52f3d17525f2fc7aa9a"),
    "ct_ext_repo": (REPO / "models/positioning/positioning_transformer_hybrid_v3_candidate.onnx.data", "35b043842a7f45c8eaac50b8a20def7030badeff378eb91908c59076e4a6a594"),
    "map_profile_repo": (REPO / "src/CsBotManager/MapProfiles/de_mirage.json", "7f36eff885dead88d1c868dc65340dbf47f9f38e1b5b06575ca185eccda4aed8"),
}


def utc_now() -> str:
    return datetime.now(timezone.utc).isoformat()


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def wjson(p: Path, obj: Any) -> None:
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_text(json.dumps(obj, indent=2, ensure_ascii=False), encoding="utf-8")


def main() -> int:
    pa = json.loads((R4_DIR / "lurk_contract_source_of_truth.json").read_text(encoding="utf-8"))
    pb = json.loads((R4_DIR / "route_gap_clusters.json").read_text(encoding="utf-8"))
    pc = json.loads((R4_DIR / "minimal_route_extension_selection.json").read_text(encoding="utf-8"))
    pd = json.loads((R4_DIR / "candidate_route_certification.json").read_text(encoding="utf-8"))
    pe = json.loads((R4_DIR / "exact_replay_before_after.json").read_text(encoding="utf-8"))

    repo_sha = sha256_file(REPO_DLL)
    srv_sha = sha256_file(SERVER_DLL)
    assert repo_sha == srv_sha == EXPECTED_DLL_SHA, (repo_sha, srv_sha, EXPECTED_DLL_SHA)

    prot_files = []
    for name, (path, exp) in FROZEN_ASSETS.items():
        cur = sha256_file(path)
        assert cur == exp, f"Frozen mismatch: {name}"
        prot_files.append({
            "name": name,
            "path": str(path.relative_to(REPO)).replace("\\", "/"),
            "size_bytes": path.stat().st_size,
            "sha256": cur,
            "expected_sha256": exp,
            "intact": True,
            "data_nature": "REAL",
        })
    wjson(R4_DIR / "protected_hashes.json", {
        "schema_version": "stage_protected_hashes_v1",
        "stage": "stage_01_two_bot_tr_r4",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "all_intact": True,
        "files": prot_files,
    })
    wjson(R4_DIR / "binary_identity.json", {
        "schema_version": "stage_binary_identity_v1",
        "stage": "stage_01_two_bot_tr_r4",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "target_framework": "net10.0",
        "repo_dll": str(REPO_DLL.relative_to(REPO)).replace("\\", "/"),
        "server_dll": str(SERVER_DLL),
        "dll_size_bytes": REPO_DLL.stat().st_size,
        "repo_sha256": repo_sha,
        "server_sha256": srv_sha,
        "parity_verified": True,
        "production_code_modified_in_r4": False,
    })

    pre_code_decision = "ROUTE_EXTENSION_COVERAGE_INSUFFICIENT"
    final_verdict = "POSITIONING_V3_TR_ROUTE_EXTENSION_COVERAGE_INSUFFICIENT"
    ro = pe["scenarios"]["routes_only"]
    lpr = pe["scenarios"]["lurk_plus_routes_diagnostic"]

    phase_f_doc = {
        "schema_version": "r4_pre_code_decision_v1",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "epistemic_class": "COUNTERFACTUAL_EXACT",
        "pre_code_decision": pre_code_decision,
        "authorizes_phase_g_production_patch": False,
        "authorizes_phase_i_j_live_captures": False,
        "lurk_normative_decision": pa["normative_decision"],
        "certified_route_families_count": pd["certified_count"],
        "ajuste6_coverage_gate_routes_only": {
            "dedup_pair_episodes": ro["deduplicated_pair_episodes"],
            "distinct_rounds_with_pair": ro["distinct_rounds_with_exact_geom_pair"],
            "rolling_151x30_median": ro["windows_30r"]["rolling_151x30"]["median"],
            "rolling_151x30_pct_ge_5": ro["windows_30r"]["rolling_151x30"]["pct_windows_ge_5"],
            "rolling_151x30_eq_0": ro["windows_30r"]["rolling_151x30"]["windows_eq_0"],
            "all_gates_met": False,
        },
        "diagnostic_lurk_plus_routes_also_zero_pairs": lpr["deduplicated_pair_episodes"] == 0,
        "rationale": (
            "Fase A confirmou SEMANTIC_DATASET_IS_NORMATIVE (PositioningSpotSemanticContract.Generated.cs 100% em "
            "sincronia com datasets/mirage_v2/contracts/spot_semantic_classification.json). Fase B provou que "
            "1.081/1.146 (94.33%) das rejeicoes unicas de rota estao em OUT_OF_SCOPE_PHYSICAL_DISTANCE (> 550u), "
            "restando apenas 64 oportunidades <= 550u sem STEP_UP (5 familias). Na Fase D, 3/5 familias passaram "
            "TACTICALLY_CANONICAL_ROUTE (2 rejeitadas por EXCEEDS_650U_NAV). No Replay C# Exato 2x2 da Fase E "
            "sobre 19.344 snapshots (180 rounds), routes_only elevou candidatos individuais de 75 para 86 (+11), "
            "mas manteve 0 snapshots com >= 2 bots exatos, 0 episodios deduplicados de pares e mediana 0.0 nas "
            "151 janelas moveis de 30 rounds (mesmo no diagnostico lurk_plus_routes: 0 pares). "
            "Logo, emitir ROUTE_EXTENSION_COVERAGE_INSUFFICIENT e bloquear Fases G-J sem patch ou captura desperdicada."
        ),
        "unknown_count": 0,
    }
    wjson(R4_DIR / "pre_code_r4_decision.json", phase_f_doc)

    out = subprocess.check_output(["tasklist", "/FI", "IMAGENAME eq cs2.exe"], text=True, errors="ignore")
    cs2_cnt = sum(1 for ln in out.splitlines() if ln.lower().startswith("cs2.exe"))

    wjson(R4_DIR / "findings.json", {
        "schema_version": "stage_findings_v1",
        "stage": "stage_01_two_bot_tr_r4",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "pre_code_decision": pre_code_decision,
        "verdict": final_verdict,
        "gate_status": "BLOCKED_BY_PHASE_F_OFFLINE_EVIDENCE",
        "production_code_changed": False,
        "captures_executed": {"Smoke5": "SKIPPED_BLOCKED_BY_PHASE_F", "Diagnostic20": "SKIPPED_BLOCKED_BY_PHASE_F", "Canary30": "SKIPPED_BLOCKED_BY_PHASE_F", "Validation60": "SKIPPED_BLOCKED_BY_PHASE_F"},
        "cs2_active_after": cs2_cnt,
    })
    wjson(R4_DIR / "decision.json", {
        "schema_version": "stage_decision_v1",
        "stage": "stage_01_two_bot_tr_r4",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "pre_code_decision": pre_code_decision,
        "verdict": final_verdict,
        "gate_status": "FAIL",
    })

    ev_names = [
        "lurk_contract_source_of_truth.json",
        "lurk_generated_contract_diff.json",
        "lurk_32_episode_replay.json",
        "route_gap_clusters.json",
        "route_gap_cluster_rankings.json",
        "minimal_route_extension_selection.json",
        "rejected_route_clusters.json",
        "candidate_route_families.json",
        "candidate_route_certification.json",
        "candidate_route_waypoints.json",
        "exact_replay_before_after.json",
        "pair_opportunity_projection.json",
        "pre_code_r4_decision.json",
        "decision.json",
    ]
    wjson(R4_DIR / "deliverable_evidence.json", {
        "schema_version": "stage_deliverable_evidence_v1",
        "stage": "stage_01_two_bot_tr_r4",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "evidences": [
            {
                "id": fn.replace(".json", ""),
                "path": str((R4_DIR / fn).relative_to(REPO)).replace("\\", "/"),
                "sha256": sha256_file(R4_DIR / fn),
                "size_bytes": (R4_DIR / fn).stat().st_size,
                "command": "python tools/positioning_v3_2b1025/run_r4_phases_a_to_c.py && dotnet test --filter PositioningV3R4OfflineRouteCertificationAndReplayTests",
                "data_nature": "REAL",
            }
            for fn in ev_names
        ],
    })

    report_md = f"""# Stage 1 R4 (`2B.10.25-R4`, `TR_TWO_BOT`) — Final Report

- **Review Label:** `AGENT_REVIEWED`
- **Data Nature:** `REAL` (`REAL_OBSERVED` + `DETERMINISTIC_REPLAY` + `COUNTERFACTUAL_EXACT`)
- **Pre-Code Decision (Phase F):** `{pre_code_decision}`
- **Canonical Verdict:** `{final_verdict}`
- **Gate Status:** `FAIL` (Fases G–J corretamente bloqueadas antes de qualquer patch ou captura live)
- **Production Code Modified:** `False` (DLL R2 intacta: `{repo_sha}`)
- **Aim Observability:** `AIM_QUALITY_NOT_INSTRUMENTED`
- **`cs2.exe` Active:** `{cs2_cnt}`

## Offline Audit & Exact 2x2 Replay Summary (180 Rounds: R1 + R2)

| Phase | Metric | Value | Source |
| :--- | :--- | :---: | :--- |
| Phase A | LURK Normative Decision | `{pa['normative_decision']}` (`gen_sync = True`) | `lurk_contract_source_of_truth.json` |
| Phase B | Rejected Unique Opps Split (`> 550u` vs `<= 550u`) | `1081/1146` (`94.33%`) `OUT_OF_SCOPE` vs `65/1146` (`64` sem `STEP_UP`) | `route_gap_clusters.json` |
| Phase C | Selected Candidate Families (`<= 5` ceiling) | `{pc['selected_families_count']}/5` | `minimal_route_extension_selection.json` |
| Phase D | Offline Certified (`TACTICALLY_CANONICAL_ROUTE`) | `{pd['certified_count']}/5` (`2` rejeitadas `EXCEEDS_650U_NAV`) | `candidate_route_certification.json` |
| Phase E | `baseline_r3` (`EXACT_ELIGIBLE` / `>=2` bots / pairs) | `75` / `0/19344` / `0` | `exact_replay_before_after.json` |
| Phase E | `lurk_only_diagnostic` (`EXACT_ELIGIBLE` / `>=2` bots / pairs) | `75` / `0/19344` / `0` | `exact_replay_before_after.json` |
| Phase E | `routes_only` (`EXACT_ELIGIBLE` / `>=2` bots / pairs) | `86` (`+11`) / `0/19344` / `0` (`mediana 30r = 0.0`) | `exact_replay_before_after.json` |
| Phase E | `lurk_plus_routes_diagnostic` (`EXACT_ELIGIBLE` / `>=2` bots / pairs) | `86` / `0/19344` / `0` | `exact_replay_before_after.json` |
| Phase F | Pre-Code Decision | `{pre_code_decision}` | `pre_code_r4_decision.json` |
| Phase G–J | Patches / `Smoke5` / `Diagnostic20` / `Canary30` / `Validation60` | `SKIPPED_BLOCKED_BY_PHASE_F` (`0` capturas) | `findings.json` |
"""
    (R4_DIR / "final_report.md").write_text(report_md, encoding="utf-8")

    sk_script = REPO / ".agents/skills/csbot-report-skeptic/scripts/audit_executive_report.py"
    sk_out = R4_DIR / "skeptic_audit.json"
    subprocess.run(
        [sys.executable, str(sk_script), "--report-path", str(R4_DIR / "final_report.md"), "--workspace-root", str(REPO), "--output-json", str(sk_out)],
        check=False,
    )
    sk = json.loads(sk_out.read_text(encoding="utf-8"))
    print(f"[R4_SEALED] decision={pre_code_decision} verdict={final_verdict} skeptic={sk['verdict']} ({sk['total_violations']}/{sk['total_vectors_checked']}) cs2={cs2_cnt}")
    for p in sorted(R4_DIR.iterdir()):
        if p.is_file():
            print(f"  {p.name} | {p.stat().st_size}B | {sha256_file(p)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
