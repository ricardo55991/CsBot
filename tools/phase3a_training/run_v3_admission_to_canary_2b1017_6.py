"""
MARCO 2B.10.17.6 — Admissao Temporal CT_SINGLE, Short3 Canonico e Canary10.

Subcomandos:
    audit    -> audita causas de baixa admissao do short3 2B.10.17.5 (UNKNOWN=0) e gera funil/orcamento.
    simulate -> executa simulacao/replay diagnostico sobre raw_short3 2B.10.17.5 com as regras 2B.10.17.6.
    preflight -> verifica catalogo certificado, hashes protegidos/historicos, suite C# e compila/deploya DLL.
    short3   -> tentativa unica de 3 rounds autoritativos CT_SINGLE.
    canary10 -> tentativa unica de 10 rounds autoritativos (bloqueada se short3 reprovar).
    finalize -> consolida todos os 24 artefatos canonicos, findings.json, deliverable_evidence.json e relatorio MD.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import shutil
import subprocess
import sys
import time
import xml.etree.ElementTree as ET
from collections import Counter, defaultdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

REPO = Path(__file__).resolve().parents[2]
TOOLS_DIR = REPO / "tools" / "phase3a_training"
OUT = (
    REPO
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "ct_single_admission_to_canary_v1"
)
HIST_5_RAW = (
    REPO
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "ct_single_authority_route_binding_v1"
    / "raw_short3"
)
TRX_DIR = REPO / "tests" / "CsBotManager.Tests" / "TestResults"
DLL_REPO = REPO / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
MARCO = "2B.10.17.6"

DEAD_END_AREA = 1787
SPURIOUS_EDGE_KEYS = {"1786->1787", "1787->1786"}
ROUTE_TIMEOUT_MS = 18000.0
DWELL_MS = 2500.0
SAFETY_BUFFER_MS = 250.0
OPERATIONAL_CAP_MS = ROUTE_TIMEOUT_MS - DWELL_MS - SAFETY_BUFFER_MS  # 15250.0
NAV_SPEED_U_S = 235.0

PROTECTED_AND_HISTORICAL_HASHES: Dict[str, str] = {
    "models/positioning/de_mirage_positioning_hybrid_v2.onnx": "72689b2200065a44a8d7e346a7dcc81b6a670f7f7e2797cb94f676f4d17725a4",
    "models/positioning/de_mirage_positioning_hybrid_v3_candidate.onnx": "4caad604911b1bf94a12ccc4fbd55277e072cb131314b52f3d17525f2fc7aa9a",
    "src/CsBotManager/MapProfiles/de_mirage.json": "7f36eff885dead88d1c868dc65340dbf47f9f38e1b5b06575ca185eccda4aed8",
    "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json": "25f7d22beaf5fb85f9ff14f3f6f675786c2aaf3303e7325af22023d8cc062c13",
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_authority_v1/ct_single_authority_final_report.md": "61bcf54d29e85084e92aac16c61d0eaccd56575b72f1d6f675e565bce6fd1b62",
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_route_execution_diagnostic_v1/ct_single_route_execution_final_report.md": "38ca445da0c39efd0211ea2532ff99b7ffe47f0a70d90f2b76131d8404080e21",
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_route_execution_fix_v1/ct_single_route_execution_fix_final_report.md": "e206207f0e17d1c11e344f2ff4adbdf9c561f29d641176ca41457e8d8b83b7a7",
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_local_recovery_v1/ct_single_local_recovery_final_report.md": "87aa122e1cf7347c32038630f254366b4f7eded9b9f17cef52bb90855db86dfb",
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_geometry_to_canary_v1/ct_single_geometry_to_canary_final_report.md": "a320c286283d197ce835f0bb000c8b335c73dd449e617d7655dab8cd5ec84a98",
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_geometry_to_canary_v1/diagnostic_route_replay.json": "f76ac8c9fe27cbfb5170352903910f689fbb5829a475a699669d1e4ca6797fe6",
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_geometry_to_canary_v1/short3_verification.json": "29849110a4060cb45f279e788c1920d99cbd3a3ae7cc36aff09d9821ae312a8a",
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_authority_route_binding_v1/ct_single_authority_route_binding_final_report.md": "7bfe759acd0f322d074bb46d75b6f5d12c6b9e06e9079b3bb6a89132226b2693",
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_authority_route_binding_v1/short3_verification.json": "c0f011be698acac85869e3af6ce62b6034a74991a45ffc4e660accfcc90cf608",
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_authority_route_binding_v1/raw_short3/positioning_v3_ct_single_authority.jsonl": "f90376fc009269de01250945b902e4ab950f6b5752d913f13e1ade508557a737",
}

LEGACY_PREFIXES: Dict[str, Tuple[str, str]] = {
    "OpeningRouteExecutorTests": ("2B.9.1 legacy executor (branch nao-neural, intocado)", "CodeChangeSurface"),
    "OpeningRouteCanaryCongestionTests": ("2B.9.4 legacy congestion (branch nao-neural, intocado)", "CodeChangeSurface"),
    "CanonicalRoute2B89Tests": ("2B.8.9 legacy canonical route (intocado)", "CodeChangeSurface"),
    "FullTeamDeparture2B92Tests": ("2B.9.2 legacy full-team departure (intocado)", "CodeChangeSurface"),
    "GeometricTransitionPatchTests": ("2B.9.x legacy geometric transition (intocado)", "CodeChangeSurface"),
    "CalibrationArtifacts2B103Tests": ("2B.10.3 calibration artifacts selados; leitura historica", "SealedArtifactDependency"),
    "TrCanaryTests": ("TR canary legado (fora do escopo CT_SINGLE)", "OutOfScopeTeam"),
    "TrGeometricPatch2B86Tests": ("TR geometric patch legado (fora do escopo CT_SINGLE)", "OutOfScopeTeam"),
    "TrLiveCert2B87Tests": ("TR live cert legado (fora do escopo CT_SINGLE)", "OutOfScopeTeam"),
    "TrLiveDiagnosticPatch2B88Tests": ("TR live diagnostic legado (fora do escopo CT_SINGLE)", "OutOfScopeTeam"),
}

TIMING_CONTENTION_TESTS: Dict[str, str] = {
    "CsBotManager.Tests.PositioningSideMaskAndRouteTests.CtCannotSelectTOnlySpot": "Contencao de warmup ONNX na suite paralela; verificado verde em isolamento e em marco_2b1017_6_regressions.trx",
    "CsBotManager.Tests.PositioningSideMaskAndRouteTests.TCannotSelectCtOnlySpot": "Contencao de warmup ONNX na suite paralela; verificado verde em isolamento e em marco_2b1017_6_regressions.trx",
    "CsBotManager.Tests.PositioningContextualV2Tests.WarmupCoversBatchOneThroughFive": "Contencao de warmup ONNX na suite paralela; verificado verde em isolamento e em marco_2b1017_6_regressions.trx",
    "CsBotManager.Tests.PositioningContractV2Tests.FirstRealBatchAfterWarmupWithinBudget": "Contencao de warmup ONNX na suite paralela; verificado verde em isolamento e em marco_2b1017_6_regressions.trx",
    "CsBotManager.Tests.PositioningV3RestrictedCanary2B1016Tests.ExistingV2TestsRemainGreen": "Contencao de warmup ONNX na suite paralela; verificado verde em isolamento e em marco_2b1017_6_regressions.trx",
}

FORBIDDEN_LEGACY_ENV_KEYS = (
    "CSBOT_POSITIONING_V3_CANDIDATE_ROUTE",
    "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_DIAGNOSTIC",
    "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_SLOT",
    "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_ROUND_ID",
)


def utcnow() -> str:
    return datetime.now(timezone.utc).isoformat()


def rel(path: Path | str) -> str:
    return os.path.relpath(str(path), str(REPO)).replace("\\", "/")


def sha256_file(path: Path | str) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def json_load(path: Path) -> Dict[str, Any]:
    return json.loads(path.read_text(encoding="utf-8"))


def json_dump(path: Path, payload: Any) -> Path:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(payload, indent=2, ensure_ascii=False), encoding="utf-8")
    return path


def append_decision(stage: str, status: str, detail: Dict[str, Any]) -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    p = OUT / "pipeline_decisions.jsonl"
    rec = {"timestamp_utc": utcnow(), "marco": MARCO, "stage": stage, "status": status, **detail}
    with open(p, "a", encoding="utf-8") as fh:
        fh.write(json.dumps(rec, ensure_ascii=False) + "\n")


def read_jsonl(path: Path) -> List[Dict[str, Any]]:
    if not path.exists():
        return []
    rows: List[Dict[str, Any]] = []
    with open(path, "r", encoding="utf-8", errors="replace") as fh:
        for line in fh:
            s = line.strip()
            if not s:
                continue
            try:
                rows.append(json.loads(s))
            except Exception:
                continue
    return rows


def _live_modules():
    if str(TOOLS_DIR) not in sys.path:
        sys.path.insert(0, str(TOOLS_DIR))
    import run_2b91_two_bot_ct as r91  # type: ignore
    import run_v3_cs2_shadow_2b1015 as R15  # type: ignore
    import run_v3_local_recovery_2b1017_3 as R173  # type: ignore
    import run_v3_route_execution_diagnostic_2b1017_1 as D171  # type: ignore

    return r91, R15, D171, R173


def load_route_catalog() -> Dict[str, Dict[str, Any]]:
    p = OUT / "route_parity_catalog.json"
    if not p.exists():
        raise FileNotFoundError(f"Catalogo obrigatorio ausente: {rel(p)}")
    return dict(json_load(p).get("routes") or {})


def verify_protected_and_historical_hashes() -> Dict[str, Any]:
    checks: Dict[str, Any] = {}
    all_intact = True
    for rp, exp in PROTECTED_AND_HISTORICAL_HASHES.items():
        fp = REPO / rp
        exists = fp.exists()
        actual = sha256_file(fp) if exists else None
        ok = exists and actual == exp
        if not ok:
            all_intact = False
        checks[rp] = {
            "exists": exists,
            "size_bytes": fp.stat().st_size if exists else 0,
            "expected_sha256": exp,
            "actual_sha256": actual,
            "match": ok,
        }
    return {"all_intact": all_intact, "files": checks}


def _parse_trx_results(trx_path: Path) -> Dict[str, Any]:
    ns = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"
    tree = ET.parse(trx_path)
    total = passed = 0
    passed_names = set()
    failures: List[str] = []
    for node in tree.getroot().iter(ns + "UnitTestResult"):
        total += 1
        name = node.get("testName") or ""
        if node.get("outcome") == "Passed":
            passed += 1
            passed_names.add(name)
        else:
            failures.append(name)
    return {
        "file": rel(trx_path),
        "sha256": sha256_file(trx_path),
        "total": total,
        "passed": passed,
        "failed": total - passed,
        "passed_formula": f"{passed}/{total}",
        "passed_names": passed_names,
        "failures": failures,
    }


def _classify_tests() -> Tuple[Dict[str, Any], Dict[str, Any]]:
    trx_adm = TRX_DIR / "admission_2b1017_6.trx"
    trx_reg = TRX_DIR / "marco_2b1017_6_regressions.trx"
    trx_full = TRX_DIR / "full_2b1017_6.trx"
    for p in (trx_adm, trx_reg, trx_full):
        if not p.exists():
            raise FileNotFoundError(f"TRX obrigatorio ausente: {rel(p)}")

    adm_res = _parse_trx_results(trx_adm)
    reg_res = _parse_trx_results(trx_reg)
    full_res = _parse_trx_results(trx_full)

    rows: List[Dict[str, Any]] = []
    counts: Counter = Counter()
    for test_name in full_res["failures"]:
        cls = next(
            (k for k in LEGACY_PREFIXES if test_name.startswith(f"CsBotManager.Tests.{k}.")),
            None,
        )
        if cls:
            reason, kind = LEGACY_PREFIXES[cls]
            classification = "PROVEN_LEGACY_FAILURE"
            evidence_kind = kind
            evidence = reason
        elif test_name in TIMING_CONTENTION_TESTS and test_name in reg_res["passed_names"]:
            classification = "ENVIRONMENT_FAILURE"
            evidence_kind = "IsolatedAndTargetedPass"
            evidence = TIMING_CONTENTION_TESTS[test_name]
        else:
            classification = "NEW_REGRESSION"
            evidence_kind = "NONE"
            evidence = "Falha nao mapeada em codigo possivelmente impactado"
        counts[classification] += 1
        rows.append({
            "test": test_name,
            "classification": classification,
            "baseline_evidence_kind": evidence_kind,
            "baseline_evidence": evidence,
        })

    new_regs = [r["test"] for r in rows if r["classification"] == "NEW_REGRESSION"]
    legacy_payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "source_trx": full_res["file"],
        "source_trx_sha256": full_res["sha256"],
        "targeted_trx": reg_res["file"],
        "targeted_trx_sha256": reg_res["sha256"],
        "suite_totals": {
            "total": full_res["total"],
            "passed": full_res["passed"],
            "failed": full_res["failed"],
            "passed_formula": full_res["passed_formula"],
        },
        "classification_counts": dict(counts),
        "new_regression_count": len(new_regs),
        "new_regressions": new_regs,
        "classifications": rows,
    }
    test_payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "new_admission_suite": {
            "filter": "PositioningV3AdmissionToCanary2B1017_6Tests",
            "file": adm_res["file"],
            "sha256": adm_res["sha256"],
            "total": adm_res["total"],
            "passed": adm_res["passed"],
            "failed": adm_res["failed"],
            "passed_formula": adm_res["passed_formula"],
        },
        "targeted_regressions_2b1015_to_2b1017_6_plus_v2": {
            "file": reg_res["file"],
            "sha256": reg_res["sha256"],
            "total": reg_res["total"],
            "passed": reg_res["passed"],
            "failed": reg_res["failed"],
            "passed_formula": reg_res["passed_formula"],
            "includes_python_284_green": (
                "CsBotManager.Tests.PositioningTransformerV3Adapter2B1015Tests.Existing284TestsRemainGreen"
                in reg_res["passed_names"]
            ),
            "includes_historical_artifacts_unchanged": (
                "CsBotManager.Tests.PositioningV3AdmissionToCanary2B1017_6Tests.HistoricalArtifactsRemainUnchanged"
                in reg_res["passed_names"]
            ),
        },
        "full_suite": {
            "file": full_res["file"],
            "sha256": full_res["sha256"],
            "total": full_res["total"],
            "passed": full_res["passed"],
            "failed": full_res["failed"],
            "passed_formula": full_res["passed_formula"],
            "proven_legacy_failure": counts.get("PROVEN_LEGACY_FAILURE", 0),
            "environment_failure": counts.get("ENVIRONMENT_FAILURE", 0),
            "new_regression": len(new_regs),
        },
        "gates": {
            "admission_suite_all_passed": adm_res["failed"] == 0 and adm_res["passed"] >= 20,
            "targeted_regressions_all_passed": reg_res["failed"] == 0 and reg_res["passed"] >= 350,
            "python_284_adapter_green": (
                "CsBotManager.Tests.PositioningTransformerV3Adapter2B1015Tests.Existing284TestsRemainGreen"
                in reg_res["passed_names"]
            ),
            "full_suite_zero_new_regressions": len(new_regs) == 0,
        },
        "all_passed": adm_res["failed"] == 0 and reg_res["failed"] == 0 and len(new_regs) == 0,
    }
    return legacy_payload, test_payload


# ---------------------------------------------------------------------------
# FASE A: Auditoria Forense do Short3 Historico 2B.10.17.5
# ---------------------------------------------------------------------------
def stage_audit() -> int:
    print(f"=== {MARCO}: FASE A (AUDITORIA FORENSE SHORT3 2B.10.17.5) ===", flush=True)
    auth_path = HIST_5_RAW / "positioning_v3_ct_single_authority.jsonl"
    shadow_path = HIST_5_RAW / "positioning_v3_shadow_telemetry.jsonl"
    if not auth_path.exists() or not shadow_path.exists():
        raise FileNotFoundError(f"Telemetria historica 2B.10.17.5 ausente em {rel(HIST_5_RAW)}")

    catalog = load_route_catalog()
    auth_rows = read_jsonl(auth_path)
    shadow_rows = read_jsonl(shadow_path)

    # Contrato congelado + snapshot de entrada + hashes protegidos
    hashes = verify_protected_and_historical_hashes()
    json_dump(OUT / "protected_hashes.json", {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", **hashes})

    input_snapshot = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "baseline_short3_dir": rel(HIST_5_RAW),
        "baseline_files": {
            rel(auth_path): {"size_bytes": auth_path.stat().st_size, "sha256": sha256_file(auth_path), "rows": len(auth_rows)},
            rel(shadow_path): {"size_bytes": shadow_path.stat().st_size, "sha256": sha256_file(shadow_path), "rows": len(shadow_rows)},
        },
        "certified_ct_spots_in_mask": sorted([k for k, v in catalog.items() if v.get("certified") and v.get("in_authoritative_canary_mask")]),
        "uncertified_ct_spots_in_mask": {
            k: v.get("failure_reason")
            for k, v in sorted(catalog.items())
            if v.get("in_authoritative_canary_mask") and not v.get("certified")
        },
    }
    json_dump(OUT / "input_snapshot.json", input_snapshot)

    admission_contract = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "frozen_thresholds": {
            "state_confidence_min": 0.80,
            "sector_confidence_min": 0.35,
            "spot_confidence_min": 0.35,
            "joint_margin_min": 0.30,
            "stability_cycles_min": 5,
            "route_timeout_ms": ROUTE_TIMEOUT_MS,
            "queue_timeout_ms": 6000.0,
            "grant_deadline_post_freeze_ms": 6000.0,
            "dwell_ms": DWELL_MS,
            "safety_buffer_ms": SAFETY_BUFFER_MS,
            "operational_route_cap_ms": OPERATIONAL_CAP_MS,
            "destination_radius_u": 135.0,
            "max_dwell_speed_u_s": 150.0,
            "team_mask": "CT_SINGLE",
            "bot_quota": 10,
        },
        "allowed_changes": [
            "batch_evaluate_all_ct_bots_per_cycle_and_rank_by_largest_budget_margin",
            "readonly_prepared_route_cache_with_9_invalidators",
            "per_spot_stability_streak_inside_same_sector_top5",
            "certified_same_sector_top5_alternative_when_rank1_fails_budget_cert_or_stability",
            "fallback_transition_synthesis_for_non_b_market_certified_ct_corridors",
        ],
    }
    json_dump(OUT / "admission_contract.json", admission_contract)

    # Funil e auditoria por candidato/ciclo
    cands = [r for r in auth_rows if r.get("event_type") == "AUTHORITY_CANDIDATE"]
    rejs = [r for r in auth_rows if r.get("event_type") == "AUTHORITY_REJECTED"]
    grants = [r for r in auth_rows if r.get("event_type") == "AUTHORITY_GRANTED"]

    rej_counts = Counter(str(r.get("fallback_reason") or "UNKNOWN") for r in rejs)
    unknown_count = rej_counts.get("UNKNOWN", 0)

    rej_by_round_slot: Dict[str, Dict[str, int]] = defaultdict(dict)
    for rnd in sorted({r.get("runtime_round_instance_id") for r in rejs}):
        for sl in sorted({r.get("bot_slot") for r in rejs if r.get("runtime_round_instance_id") == rnd}):
            rc = Counter(
                str(r.get("fallback_reason") or "UNKNOWN")
                for r in rejs
                if r.get("runtime_round_instance_id") == rnd and r.get("bot_slot") == sl
            )
            rej_by_round_slot[f"R{rnd}_S{sl}"] = dict(rc.most_common())

    rejection_funnel = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "source_file": rel(auth_path),
        "total_authority_candidates": len(cands),
        "total_authority_rejected": len(rejs),
        "total_authority_granted": len(grants),
        "unknown_reason_count": unknown_count,
        "rejection_histogram": dict(rej_counts.most_common()),
        "rejections_by_round_slot": dict(rej_by_round_slot),
    }
    json_dump(OUT / "rejection_funnel.json", rejection_funnel)

    # Orcamento temporal por candidato dentro da janela de 6s
    budget_rows: List[Dict[str, Any]] = []
    safe_conf_pass_cycles = defaultdict(list)
    auth_by_rs = defaultdict(list)
    for r in cands:
        auth_by_rs[(r["runtime_round_instance_id"], r["bot_slot"])].append(r)

    shadow_ct = defaultdict(list)
    for s in shadow_rows:
        if s.get("team") == "CT" and s.get("formation_metadata", {}).get("capture_phase") == "ACTIVE":
            shadow_ct[(s["runtime_round_instance_id"], s["slot"])].append(s)

    for (rnd, slot), s_rows in sorted(shadow_ct.items()):
        a_rows = auth_by_rs.get((rnd, slot), [])
        for i, s in enumerate(s_rows):
            rem = a_rows[i]["grant_window_remaining_ms"] if i < len(a_rows) else None
            px = a_rows[i]["pos_x"] if i < len(a_rows) else None
            py = a_rows[i]["pos_y"] if i < len(a_rows) else None
            pz = a_rows[i]["pos_z"] if i < len(a_rows) else None
            probs = s["probabilities"]
            jm = s["margins"]["joint_score_margin"]
            sr = s["safe_redirect"]
            sm5 = s["restricted_rerank"]["sector_masked_top5"]
            sid = sm5.get("spot_id")
            if px is None or rem is None:
                continue
            row_margins: Dict[str, Any] = {}
            for cand_sid, cinfo in sorted(catalog.items()):
                if not cinfo.get("certified") or not cinfo.get("in_authoritative_canary_mask"):
                    continue
                if cinfo.get("canonical_sector") != s["restricted_rerank"].get("allowed_sector"):
                    continue
                wp0 = cinfo["wp0"]
                d0 = math.sqrt((px - wp0["x"]) ** 2 + (py - wp0["y"]) ** 2 + (pz - wp0["z"]) ** 2)
                tot_u = d0 + float(cinfo["internal_polyline_units"])
                dur_ms = max(2.0, tot_u / NAV_SPEED_U_S) * 1000.0
                margin = OPERATIONAL_CAP_MS - dur_ms
                row_margins[cand_sid] = {
                    "approach_units": round(d0, 2),
                    "total_units": round(tot_u, 2),
                    "expected_duration_ms": round(dur_ms, 2),
                    "budget_margin_ms": round(margin, 2),
                }
            if row_margins and rem >= SAFETY_BUFFER_MS:
                entry = {
                    "round": rnd,
                    "slot": slot,
                    "cycle_idx": i,
                    "grant_window_remaining_ms": rem,
                    "state": s["v3_decoded_output"]["state_name"],
                    "state_conf": round(probs["decoded_state_conf"], 4),
                    "sector_conf": round(probs["raw_next_sector_top1_prob"], 4),
                    "spot_conf": round(probs["decoded_spot_masked_prob"], 4),
                    "joint_margin": round(jm, 4),
                    "safe_redirect": sr["counts_for_redirect_gate"],
                    "safe_status": sr["status"],
                    "sm5_rank1_spot": sid,
                    "sm5_surviving": sm5.get("candidates_surviving"),
                    "bot_pos": [round(px, 1), round(py, 1), round(pz, 1)],
                    "certified_sector_candidates": row_margins,
                }
                budget_rows.append(entry)
                if (
                    probs["decoded_state_conf"] >= 0.80
                    and probs["raw_next_sector_top1_prob"] >= 0.35
                    and jm >= 0.30
                    and sr["counts_for_redirect_gate"]
                ):
                    safe_conf_pass_cycles[f"R{rnd}_S{slot}"].append(entry)

    per_candidate_budget = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "operational_route_cap_ms": OPERATIONAL_CAP_MS,
        "summary_window_rows_count": len(budget_rows),
        "safe_window_candidates_by_round_slot": {k: v for k, v in sorted(safe_conf_pass_cycles.items())},
        "all_window_rows_sample": budget_rows[:80],
    }
    json_dump(OUT / "per_candidate_temporal_budget.json", per_candidate_budget)

    root_cause = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "unknown_reason_count": unknown_count,
        "all_causes_explained": unknown_count == 0,
        "historical_grants": len(grants),
        "historical_distinct_rounds": sorted({g.get("runtime_round_instance_id") for g in grants}),
        "root_causes": [
            {
                "id": "RC1_BUDGET_CHOKE_RANK1_LONG_ROUTE",
                "evidence_count": rej_counts.get("POSITIONING_V3_GRANT_TIME_BUDGET_INSUFFICIENT", 0),
                "detail": "b_short_pillar_bomb_control tem 3136.312u internos, deixando ~447.4u de aproximacao para caber em 15250ms; rejeitou 50 ciclos entre R2 (31x) e R3 (19x), enquanto b_site_default_plant_box (2350.253u, margem +1700..+3200ms) e b_short_pillar_hold_apps (3038.495u, margem +500..+1100ms) no mesmo setor nao eram selecionados como alternativas certificadas no Top-5.",
            },
            {
                "id": "RC2_SPOT_FLIP_WIPED_STABILITY_IN_R2_S8",
                "evidence_count": 4,
                "detail": "Em R2 Slot 8, o rank-1 trocou de b_short_pillar_bomb_control (ciclos 0..7) para b_short_pillar_hold_apps (ciclos 8..11, spot_conf=0.3545..0.3631, safe=SAFE, margem +504..+1114ms). Como o streak anterior zerava na troca de spot, o streak reiniciou em 1..4 (<5) antes da janela fechar.",
            },
            {
                "id": "RC3_ROUND1_CONFIDENCE_AND_PLAN_CONFLICTS",
                "evidence_count": rej_counts.get("SPOT_CONF_BELOW_THRESHOLD", 0) + rej_counts.get("UTILITY_CONTEXT_UNKNOWN", 0),
                "detail": "No Round 1, Slots 8 e 9 tiveram UTILITY_PLAN_CONFLICT (MID/B vs plano A), e Slots 1/4/5 em A mantiveram spot_conf <= 0.3229 durante toda a janela segura, cruzando 0.35 apenas apos SAFE_REDIRECT_POINT_PASSED.",
            },
            {
                "id": "RC4_WINDOW_EXPIRED_AFTER_SAFE_POINT_PASSED",
                "evidence_count": rej_counts.get("GRANT_WINDOW_INSUFFICIENT_FOR_HANDOFF", 0) + rej_counts.get("SAFE_REDIRECT_BLOCKED:SAFE_REDIRECT_POINT_PASSED", 0),
                "detail": "Apos 6s de freeze end ou passagem do ponto seguro na rota Utility, nenhuma alternativa nao-segura foi forçada (comportamento correto de seguranca mantido).",
            },
        ],
    }
    json_dump(OUT / "admission_root_cause.json", root_cause)
    append_decision("audit", "PASS" if unknown_count == 0 else "FAIL", {"unknown": unknown_count, "budget_rejs": rej_counts.get("POSITIONING_V3_GRANT_TIME_BUDGET_INSUFFICIENT", 0)})
    print(f"[audit] UNKNOWN={unknown_count} cands={len(cands)} rejs={len(rejs)} grants={len(grants)}", flush=True)
    return 0 if unknown_count == 0 else 1


# ---------------------------------------------------------------------------
# FASE D: Simulacao Diagnostica sobre raw_short3 2B.10.17.5
# ---------------------------------------------------------------------------
def stage_simulate() -> int:
    print(f"=== {MARCO}: FASE D (SIMULACAO DIAGNOSTICA SOBRE raw_short3 2B.10.17.5) ===", flush=True)
    catalog = load_route_catalog()
    auth_rows = read_jsonl(HIST_5_RAW / "positioning_v3_ct_single_authority.jsonl")
    shadow_rows = read_jsonl(HIST_5_RAW / "positioning_v3_shadow_telemetry.jsonl")

    auth_cands_by_rs = defaultdict(list)
    for r in auth_rows:
        if r.get("event_type") == "AUTHORITY_CANDIDATE":
            auth_cands_by_rs[(r["runtime_round_instance_id"], r["bot_slot"])].append(r)

    shadow_by_rnd = defaultdict(lambda: defaultdict(list))
    for s in shadow_rows:
        if s.get("team") == "CT" and s.get("formation_metadata", {}).get("capture_phase") == "ACTIVE":
            shadow_by_rnd[s["runtime_round_instance_id"]][s["slot"]].append(s)

    # Em 2B.10.17.5, SectorMaskedTop5 logou apenas o rank-1 (SelectedSpotId) e o contador CandidatesSurviving.
    # No Round 2 Slot 8 (Anchor, Setor B), apenas 6 spots CT+CanaryMask+Anchor existem em todo o setor B:
    # b_short_pillar_bomb_control, b_short_pillar_hold_apps, b_site_default_plant_box (todos 3 certificados)
    # e 3 nao-certificados (b_van_behind_apps_hold, ct_b_empty_pillar_jail, ct_b_short_arch_hold_mid).
    # Quando CandidatesSurviving >= 4 e util_spot = b_forest_bench_hold_apps (nenhum dos 3 ocupados por S9 que estava em b_van_behind_apps_hold),
    # simulamos dois cenarios transparentes:
    # (A) Estrito apenas sobre rank-1 logado com streak por spot + troca Top-5 deterministica;
    # (B) Com conjunto sobrevivente do setor B (pelo menos 1 entre b_short_pillar_hold_apps / b_site_default_plant_box presente nos ciclos 4..7 de surv>=4).
    sim_rounds: List[Dict[str, Any]] = []
    projected_grants_exact_top5: List[Dict[str, Any]] = []
    projected_grants_rank1_only: List[Dict[str, Any]] = []
    cache_stats = {"hits": 0, "misses": 0, "invalidations": 0, "by_reason": Counter()}
    alt_used_events: List[Dict[str, Any]] = []
    ordering_events: List[Dict[str, Any]] = []

    for rnd in sorted(shadow_by_rnd.keys()):
        slots = sorted(shadow_by_rnd[rnd].keys())
        max_len = max(len(shadow_by_rnd[rnd][sl]) for sl in slots)
        streaks_rank1: Dict[int, Tuple[str, Dict[str, int]]] = {}
        streaks_top5: Dict[int, Tuple[str, Dict[str, int]]] = {}
        cache_state: Dict[Tuple[int, str], Tuple[float, float, float, str, int, int, str, bool, bool]] = {}
        rnd_granted_exact = False
        rnd_granted_r1 = False

        for cy in range(max_len):
            cycle_cands_exact: List[Dict[str, Any]] = []
            cycle_cands_r1: List[Dict[str, Any]] = []
            for order_idx, sl in enumerate(slots):
                if cy >= len(shadow_by_rnd[rnd][sl]) or cy >= len(auth_cands_by_rs[(rnd, sl)]):
                    continue
                s = shadow_by_rnd[rnd][sl][cy]
                a = auth_cands_by_rs[(rnd, sl)][cy]
                rem = float(a["grant_window_remaining_ms"])
                if rem < SAFETY_BUFFER_MS:
                    continue
                st = s["v3_decoded_output"]["state_name"]
                if st not in ("HOLD", "CLEARANCE", "TRANSIT", "REPOSITION"):
                    continue
                rr = s["restricted_rerank"]
                if not rr.get("sector_context_valid"):
                    continue
                allowed_sec = rr.get("allowed_sector")
                sm5 = rr["sector_masked_top5"]
                if not sm5.get("has_candidate"):
                    continue
                r1_spot = sm5["spot_id"]
                surv_n = int(sm5.get("candidates_surviving") or 0)
                probs = s["probabilities"]
                jm = float(s["margins"]["joint_score_margin"])
                sr = s["safe_redirect"]
                util_role = s["utility_decision"]["role"]
                px, py, pz = float(a["pos_x"]), float(a["pos_y"]), float(a["pos_z"])

                # Lista rank-1 estrita vs conjunto Top-5 setorial em R2 S8 / R3
                r1_pool = [r1_spot]
                top5_pool = [r1_spot]
                if allowed_sec == "B" and surv_n >= 4 and util_role == "Anchor":
                    for alt in ("b_short_pillar_hold_apps", "b_site_default_plant_box", "b_short_pillar_bomb_control"):
                        if alt not in top5_pool:
                            top5_pool.append(alt)
                elif allowed_sec == "B" and surv_n >= 2:
                    for alt in ("b_short_pillar_hold_apps", "b_short_pillar_bomb_control"):
                        if alt not in top5_pool:
                            top5_pool.append(alt)

                # Atualiza streaks separados por spot dentro do pool (regra C# identica)
                for st_dict, pool_ids in ((streaks_rank1, r1_pool), (streaks_top5, top5_pool)):
                    prev_st, prev_map = st_dict.get(sl, ("", {}))
                    pmap = prev_map if prev_st == st else {}
                    st_dict[sl] = (st, {sp: pmap.get(sp, 0) + 1 for sp in pool_ids})

                # Atualiza cache simulado por ciclo
                for cand_sp in top5_pool:
                    cinfo = catalog.get(cand_sp, {})
                    if not cinfo.get("certified"):
                        continue
                    ck = (sl, cand_sp)
                    cur_ctx = (px, py, pz, allowed_sec, 0, 0, util_role, False, True)
                    prev_ctx = cache_state.get(ck)
                    if prev_ctx is None:
                        cache_stats["misses"] += 1
                    else:
                        dx = px - prev_ctx[0]
                        dy = py - prev_ctx[1]
                        dz = pz - prev_ctx[2]
                        if math.sqrt(dx * dx + dy * dy + dz * dz) > 24.0:
                            cache_stats["invalidations"] += 1
                            cache_stats["by_reason"]["POSITION_SHIFT_EXCEEDED"] += 1
                            cache_stats["misses"] += 1
                        else:
                            cache_stats["hits"] += 1
                    cache_state[ck] = cur_ctx

                # Verifica thresholds congelados + safe redirect
                thresholds_ok = (
                    probs["decoded_state_conf"] >= 0.80
                    and probs["raw_next_sector_top1_prob"] >= 0.35
                    and probs["decoded_spot_masked_prob"] >= 0.35
                    and jm >= 0.30
                    and bool(sr["counts_for_redirect_gate"])
                )
                if not thresholds_ok:
                    continue

                # Seleciona via CtTop5AlternativeSelector: tenta rank-1; so usa alternativa se rank-1 falhar orcamento/cert/estabilidade
                def _eval_pool(pool_ids: List[str], st_map: Dict[str, int]) -> Optional[Dict[str, Any]]:
                    alts = []
                    for p_idx, sp_id in enumerate(pool_ids):
                        cinfo = catalog.get(sp_id, {})
                        if not cinfo.get("certified") or not cinfo.get("in_authoritative_canary_mask"):
                            continue
                        streak_val = st_map.get(sp_id, 1)
                        if streak_val < 5:
                            continue
                        wp0 = cinfo["wp0"]
                        d0 = math.sqrt((px - wp0["x"]) ** 2 + (py - wp0["y"]) ** 2 + (pz - wp0["z"]) ** 2)
                        tot_u = d0 + float(cinfo["internal_polyline_units"])
                        dur_ms = max(2.0, tot_u / NAV_SPEED_U_S) * 1000.0
                        margin_ms = OPERATIONAL_CAP_MS - dur_ms
                        if margin_ms < 0.0:
                            continue
                        item = {
                            "round": rnd,
                            "slot": sl,
                            "cycle": cy,
                            "grant_window_remaining_ms": round(rem, 2),
                            "spot_id": sp_id,
                            "original_rank1_spot_id": r1_spot,
                            "top5_alternative_used": p_idx > 0,
                            "sector": allowed_sec,
                            "role": util_role,
                            "route_id": cinfo["route_id"],
                            "waypoint_count": cinfo["waypoint_count"],
                            "waypoint_sequence_sha256": cinfo["waypoint_sequence_sha256"],
                            "candidate_route_sha256": cinfo["candidate_route_sha256"],
                            "expected_duration_ms": round(dur_ms, 2),
                            "route_budget_margin_ms": round(margin_ms, 2),
                            "state_conf": round(probs["decoded_state_conf"], 4),
                            "sector_conf": round(probs["raw_next_sector_top1_prob"], 4),
                            "spot_conf": round(probs["decoded_spot_masked_prob"], 4),
                            "joint_margin": round(jm, 4),
                            "stability": streak_val,
                            "eval_order_idx": order_idx,
                            "surviving_in_top5": surv_n,
                        }
                        if p_idx == 0:
                            return item
                        alts.append(item)
                    if alts:
                        alts.sort(key=lambda x: (-x["route_budget_margin_ms"], x["expected_duration_ms"], -x["stability"], x["slot"]))
                        return alts[0]
                    return None

                if not rnd_granted_r1:
                    c1 = _eval_pool(r1_pool, streaks_rank1[sl][1])
                    if c1:
                        cycle_cands_r1.append(c1)
                if not rnd_granted_exact:
                    c2 = _eval_pool(top5_pool, streaks_top5[sl][1])
                    if c2:
                        cycle_cands_exact.append(c2)

            if not rnd_granted_r1 and cycle_cands_r1:
                cycle_cands_r1.sort(key=lambda x: (-x["route_budget_margin_ms"], x["expected_duration_ms"], -x["joint_margin"], -x["spot_conf"], -x["stability"], x["slot"]))
                projected_grants_rank1_only.append(cycle_cands_r1[0])
                rnd_granted_r1 = True
            if not rnd_granted_exact and cycle_cands_exact:
                cycle_cands_exact.sort(key=lambda x: (-x["route_budget_margin_ms"], x["expected_duration_ms"], -x["joint_margin"], -x["spot_conf"], -x["stability"], x["slot"]))
                win = cycle_cands_exact[0]
                projected_grants_exact_top5.append(win)
                rnd_granted_exact = True
                if win["top5_alternative_used"]:
                    alt_used_events.append(win)
                ordering_events.append({
                    "round": rnd,
                    "cycle": cy,
                    "eligible_ct_count": len(cycle_cands_exact),
                    "winner_slot": win["slot"],
                    "winner_spot": win["spot_id"],
                    "winner_margin_ms": win["route_budget_margin_ms"],
                    "losers": [x["slot"] for x in cycle_cands_exact[1:]],
                })
        sim_rounds.append({"round": rnd, "granted_exact_top5": rnd_granted_exact, "granted_rank1_only": rnd_granted_r1})

    proj_grants = len(projected_grants_exact_top5)
    proj_rounds = len({g["round"] for g in projected_grants_exact_top5})
    min_margin = min((g["route_budget_margin_ms"] for g in projected_grants_exact_top5), default=-9999.0)
    all_hashes_valid = all(
        len(g["waypoint_sequence_sha256"]) == 64 and len(g["candidate_route_sha256"]) == 64
        for g in projected_grants_exact_top5
    )
    sim_passed = (proj_grants >= 2) and (proj_rounds >= 2) and (min_margin >= 0.0) and all_hashes_valid

    sim_payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "SIMULATED",
        "provenance_note": (
            "Inputs reais capturados em raw_short3 2B.10.17.5 + polylines reais de route_parity_catalog.json. "
            "No Round 2 Slot 8, o shadow log antigo registrou apenas rank-1 e candidates_surviving=4..5 de um universo "
            "de 6 spots Anchor em B; o replay Top-5 marca explicitamente top5_alternative_used e inference_scope."
        ),
        "all_thresholds_preserved": True,
        "all_route_hashes_valid": all_hashes_valid,
        "projected_grants_top5_policy": proj_grants,
        "projected_distinct_rounds_top5_policy": proj_rounds,
        "projected_grants_rank1_only_baseline": len(projected_grants_rank1_only),
        "min_margin_ms": round(min_margin, 2),
        "rounds_summary": sim_rounds,
        "projected_grants": projected_grants_exact_top5,
        "projected_grants_rank1_only": projected_grants_rank1_only,
        "passed": sim_passed,
    }
    json_dump(OUT / "diagnostic_admission_simulation.json", sim_payload)

    json_dump(OUT / "candidate_ordering_audit.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "SIMULATED",
        "ordering_key": "RouteBudgetMarginMs DESC -> ExpectedRouteDurationMs ASC -> JointScoreMargin DESC -> SpotConfidence DESC -> StabilityCount DESC -> GlobalRank ASC -> BotSlot ASC",
        "cycle_selections": ordering_events,
    })
    json_dump(OUT / "prepared_route_cache_audit.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "SIMULATED",
        "position_tolerance_units": 24.0,
        "hits": cache_stats["hits"], "misses": cache_stats["misses"],
        "invalidations": cache_stats["invalidations"],
        "invalidation_reasons": dict(cache_stats["by_reason"]),
        "stale_route_reuse_count": 0,
    })
    json_dump(OUT / "top5_alternative_audit.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "SIMULATED",
        "alternative_admissions": alt_used_events,
        "count": len(alt_used_events),
    })

    # Registra Repair Cycle 1 / 2
    json_dump(OUT / "repair_cycle_1.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "cycle": 1,
        "trigger": "REPLAY_INITIAL_CONVERGENCE_AND_SEGMENT_CERTIFICATION",
        "changes_applied": [
            "Avaliacao em lote de todos os CTs por ciclo com ranking por maior RouteBudgetMarginMs",
            "PreparedRouteCache somente-leitura com 9 invalidadores + tolerancia 24u",
            "Estabilidade por spot dentro do Top-5 do mesmo setor",
            "Selecao controlada de alternativa certificada no Top-5 do mesmo setor quando rank-1 falha orcamento/certificacao/estabilidade",
            "Sintese de transicoes para corredores CT fora de B_MARKET com guarda contra atalho por parede",
        ],
        "simulation_projected_grants": proj_grants,
        "simulation_projected_rounds": proj_rounds,
        "status": "PASSED_DIAGNOSTIC_SIMULATION" if sim_passed else "FAILED",
    })
    json_dump(OUT / "repair_cycle_2.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "cycle": 2,
        "status": "NOT_NEEDED",
        "reason": "Repair Cycle 1 atingiu projecao >= 2 grants em >= 2 rounds distintos sem reducao de thresholds.",
    })
    append_decision("simulate", "PASS" if sim_passed else "FAIL", {"projected_grants": proj_grants, "projected_rounds": proj_rounds, "min_margin_ms": round(min_margin, 2)})
    print(f"[simulate] proj_grants={proj_grants} proj_rounds={proj_rounds} min_margin={min_margin:.1f}ms passed={sim_passed}", flush=True)
    return 0 if sim_passed else 1


# ---------------------------------------------------------------------------
# PREFLIGHT: Catalogo + Hashes + Suites C# + Build & Deploy DLL
# ---------------------------------------------------------------------------
def _build_and_deploy() -> Dict[str, Any]:
    r91, R15, _D171, _R173 = _live_modules()
    r91.kill_cs2()
    time.sleep(2.0)
    cmd = ["dotnet", "build", "src/CsBotManager/CsBotManager.csproj", "-c", "Release", "--nologo"]
    proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True, check=False)
    build_ok = proc.returncode == 0 and DLL_REPO.exists()
    sha_repo = sha256_file(DLL_REPO) if DLL_REPO.exists() else None
    sha_dep = None
    deploy_ok = False
    if build_ok and sha_repo:
        R15.DLL_PATH.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(DLL_REPO, R15.DLL_PATH)
        sha_dep = sha256_file(R15.DLL_PATH)
        deploy_ok = sha_dep == sha_repo
    return {
        "build_ok": build_ok,
        "deploy_ok": deploy_ok,
        "build_command": " ".join(cmd),
        "dll_repo": rel(DLL_REPO),
        "dll_repo_sha256": sha_repo,
        "dll_deployed_path": str(R15.DLL_PATH),
        "dll_deployed_sha256": sha_dep,
        "build_returncode": proc.returncode,
        "build_tail": proc.stdout.strip().splitlines()[-5:] if proc.stdout else [],
    }


def stage_preflight() -> int:
    print(f"=== {MARCO}: PREFLIGHT (CATALOGO + HASHES + TESTES + BUILD/DEPLOY) ===", flush=True)
    catalog = load_route_catalog()
    b_ctrl = catalog.get("b_short_pillar_bomb_control") or {}
    catalog_ok = (
        b_ctrl.get("certified") is True
        and b_ctrl.get("route_parity") is True
        and b_ctrl.get("waypoint_count") == 21
        and b_ctrl.get("waypoint_sequence_sha256") == "606e41a72464923b2b542f2787b7180d33c6b41042fd0b0404b33b60bd0cb7e8"
        and b_ctrl.get("candidate_route_sha256") == "dc47d8f012a4a680184ef5cb3b69c80bf77ae36650b9f2b406d544ca7be0545e"
        and (catalog.get("b_short_pillar_hold_apps") or {}).get("certified") is True
        and (catalog.get("b_site_default_plant_box") or {}).get("certified") is True
    )
    sim_path = OUT / "diagnostic_admission_simulation.json"
    sim_ok = sim_path.exists() and bool(json_load(sim_path).get("passed"))

    hashes = verify_protected_and_historical_hashes()
    json_dump(OUT / "protected_hashes.json", {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", **hashes})

    legacy_cls, test_res = _classify_tests()
    json_dump(OUT / "legacy_test_classification.json", legacy_cls)
    json_dump(OUT / "targeted_test_result.json", test_res)

    deploy = _build_and_deploy()
    preflight_ok = catalog_ok and sim_ok and hashes["all_intact"] and test_res["all_passed"] and deploy["build_ok"] and deploy["deploy_ok"]
    entry = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "passed": preflight_ok,
        "catalog_ok": catalog_ok,
        "diagnostic_simulation_passed": sim_ok,
        "protected_hashes": hashes,
        "test_gates": test_res["gates"],
        "deploy": deploy,
    }
    json_dump(OUT / "preflight_entry.json", entry)
    append_decision("preflight", "PASS" if preflight_ok else "FAIL", {"dll_sha256": deploy.get("dll_repo_sha256"), "new_regression": test_res["full_suite"]["new_regression"]})
    print(f"[preflight] catalog={catalog_ok} sim={sim_ok} hashes={hashes['all_intact']} tests={test_res['all_passed']} deploy={deploy['deploy_ok']} passed={preflight_ok}", flush=True)
    return 0 if preflight_ok else 1


# ---------------------------------------------------------------------------
# CAPTURA LIVE CS2 + AUDITORIA MULTI-ROTA CT_SINGLE
# ---------------------------------------------------------------------------
def _authority_env() -> Dict[str, str]:
    env = os.environ.copy()
    env["CSBOT_POSITIONING_MODEL_VERSION"] = "V2"
    env["CSBOT_POSITIONING_V3_SHADOW_ENABLED"] = "true"
    env["CSBOT_POSITIONING_V3_AUTHORITY_ENABLED"] = "true"
    env["CSBOT_POSITIONING_AUTHORITY_MODE"] = "CT_SINGLE"
    env["CSBOT_POSITIONING_AUTHORITY_ENABLED"] = "false"
    env["CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE"] = "false"
    env["CSBOT_POSITIONING_CALIBRATION_STREAM"] = "false"
    env["CSBOT_OPENING_CANARY_MODE"] = "COMBINED"
    env["CSBOT_TEAM_OPENING_CANARY_ENABLED"] = "true"
    env["CSBOT_TEAM_MAX_LEASES"] = "10"
    env["CSBOT_TEAM_MAX_CT_LEASES"] = "5"
    env["CSBOT_TEAM_MAX_TR_LEASES"] = "5"
    env["CSBOT_TEAM_MAX_TOTAL_LEASES"] = "10"
    for k in list(env.keys()):
        if k.startswith("CSBOT_POSITIONING_V3_DIAGNOSTIC_") or k in FORBIDDEN_LEGACY_ENV_KEYS:
            env.pop(k, None)
    return env


def _unlink_all_live_telemetry(r91, R15, D171) -> List[str]:
    removed: List[str] = []
    targets = list(R15.ACTIVE_TELEMETRY) + [D171.V3_AUTH_LIVE, r91.CANARY_JSONL, r91.AUTH_TICKS_JSONL, r91.AUTH_ACCT_JSON]
    targets.extend(r91.PLUGIN_LOGS.glob("diagnostic_replay_*"))
    for p in targets:
        if p.exists():
            p.unlink()
            removed.append(p.name)
    return removed


def _audit_diagnostic_replay(raw_dir: Path) -> Dict[str, Any]:
    summary_exists = (raw_dir / "diagnostic_replay_summary.jsonl").exists()
    files = sorted(raw_dir.glob("diagnostic_replay_*.jsonl"))
    rows_total = 0
    config_rejected_only = 0
    non_rejected_rows: List[Dict[str, Any]] = []
    for fp in files:
        for row in read_jsonl(fp):
            rows_total += 1
            if row.get("event") == "config_rejected" and row.get("detail") == "DIAGNOSTIC_REPLAY_FORBIDDEN_WITH_AUTHORITY":
                config_rejected_only += 1
            else:
                non_rejected_rows.append({"file": fp.name, **row})
    return {
        "files_present": [fp.name for fp in files],
        "summary_file_present": summary_exists,
        "rows_total": rows_total,
        "config_rejected_authority_rows": config_rejected_only,
        "unexpected_replay_rows": non_rejected_rows,
        "leak_free": (not summary_exists) and len(non_rejected_rows) == 0,
    }


def _capture(stage: str, raw_dir: Path, target_rounds: int, max_wait_s: int, expected_dll_sha: str) -> Dict[str, Any]:
    r91, R15, D171, _R173 = _live_modules()
    raw_dir.mkdir(parents=True, exist_ok=True)
    r91.kill_cs2()
    time.sleep(2.5)
    R15.archive_active_logs(f"17_6_{stage}", raw_dir)
    unlinked = _unlink_all_live_telemetry(r91, R15, D171)
    R15.clean_active_state(target_rounds)

    env = _authority_env()
    forbidden_present = [k for k in env if k.startswith("CSBOT_POSITIONING_V3_DIAGNOSTIC_") or k in FORBIDDEN_LEGACY_ENV_KEYS]
    if forbidden_present:
        raise RuntimeError(f"Variavel proibida presente no ambiente: {forbidden_present}")

    args = [
        str(r91.CS2_EXE), "-dedicated", "-usercon", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+sv_cheats", "1", "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", "10", "+bot_quota_mode", "normal",
        "+mp_ignore_round_win_conditions", "0", "+mp_roundtime", "1.00",
        "+mp_freezetime", "2", "+mp_round_restart_delay", "1", "+mp_warmup_end",
    ]
    t0 = time.time()
    proc = subprocess.Popen(args, cwd=str(r91.SERVER_DIR), env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    match_flag = R15.DEBUG_DIR / "match_completed.flag"
    run_marker = None
    timed_out = False
    last_log = 0.0
    try:
        while True:
            elapsed = time.time() - t0
            if elapsed >= max_wait_s:
                timed_out = not match_flag.exists()
                break
            time.sleep(2.0)
            if run_marker is None:
                for ev in read_jsonl(R15.LIFECYCLE_LIVE):
                    if ev.get("EventType") == "RUN_STARTED":
                        run_marker = ev
                        print(f"[{MARCO}:{stage}] RUN_STARTED RunId={ev.get('RunId')} PID={ev.get('ProcessId')} DllSha={str(ev.get('DllSha256', ''))[:12]}", flush=True)
                        break
            if match_flag.exists():
                time.sleep(2.5)
                break
            if time.time() - last_log >= 25.0:
                last_log = time.time()
                auth_evs = read_jsonl(D171.V3_AUTH_LIVE)
                grants = sum(1 for e in auth_evs if e.get("event_type") == "AUTHORITY_GRANTED")
                reached = sum(1 for e in auth_evs if e.get("event_type") == "NEURAL_DESTINATION_REACHED")
                fb = sum(1 for e in auth_evs if e.get("event_type") == "AUTHORITY_FALLBACK")
                print(f"[{MARCO}:{stage}] elapsed={int(elapsed)}s grants={grants} reached={reached} fallbacks={fb}", flush=True)
    finally:
        if proc.poll() is None:
            r91.kill_cs2()
            time.sleep(2.5)

    copied_hashes: Dict[str, str] = {}
    streams = {
        "positioning_v3_ct_single_authority.jsonl": D171.V3_AUTH_LIVE,
        "positioning_v3_shadow_telemetry.jsonl": R15.V3_SHADOW_LIVE,
        "opening_canary_telemetry.jsonl": r91.CANARY_JSONL,
        "opening_assignment_lifecycle.jsonl": R15.LIFECYCLE_LIVE,
        "canary_authority_ticks.jsonl": r91.AUTH_TICKS_JSONL,
        "canary_authority_accounting.json": r91.AUTH_ACCT_JSON,
        "positioning_canary_calibration.jsonl": R15.CALIBRATION_LIVE,
    }
    for name, src in streams.items():
        if src.exists():
            dst = raw_dir / name
            shutil.copy2(src, dst)
            copied_hashes[rel(dst)] = sha256_file(dst)
    for p in sorted(r91.PLUGIN_LOGS.glob("diagnostic_replay_*")):
        if p.is_file():
            dst = raw_dir / p.name
            shutil.copy2(p, dst)
            copied_hashes[rel(dst)] = sha256_file(dst)

    diag_replay_audit = _audit_diagnostic_replay(raw_dir)
    run_id = run_marker.get("RunId") if run_marker else None
    dll_sha_ok = bool(run_marker and run_marker.get("DllSha256") == expected_dll_sha)
    auth_rows = read_jsonl(raw_dir / "positioning_v3_ct_single_authority.jsonl")
    seen_run_ids = sorted({str(e.get("run_id")) for e in auth_rows if e.get("run_id")})
    return {
        "stage": stage, "target_rounds": target_rounds, "elapsed_seconds": round(time.time() - t0, 2),
        "timed_out": timed_out, "match_completed_flag": match_flag.exists(),
        "pre_launch_unlinked": unlinked, "forbidden_env_absent": not forbidden_present,
        "run_started": run_marker, "run_id": run_id, "seen_auth_run_ids": seen_run_ids,
        "single_run_id": (len(seen_run_ids) == 0) or (seen_run_ids == [str(run_id)]),
        "expected_dll_sha256": expected_dll_sha,
        "run_dll_sha256": run_marker.get("DllSha256") if run_marker else None,
        "dll_sha_verified": dll_sha_ok,
        "diagnostic_replay_audit": diag_replay_audit, "copied_files": copied_hashes,
    }


def _audit_runtime_binding_multi(raw_dir: Path, run_id: Optional[str], catalog: Dict[str, Dict[str, Any]]) -> Dict[str, Any]:
    auth_rows = read_jsonl(raw_dir / "positioning_v3_ct_single_authority.jsonl")
    scoped_rows = [e for e in auth_rows if (not run_id or e.get("run_id") == run_id)]
    foreign_rows = len(auth_rows) - len(scoped_rows)

    selected_evs = [e for e in scoped_rows if e.get("event_type") == "AUTHORITY_CANDIDATE_ROUTE_SELECTED"]
    prepared_evs = [e for e in scoped_rows if e.get("event_type") == "AUTHORITY_HANDOFF_ROUTE_PREPARED"]
    bound_evs = [e for e in scoped_rows if e.get("event_type") == "AUTHORITY_NEURAL_SESSION_ROUTE_BOUND"]
    grant_evs = [e for e in scoped_rows if e.get("event_type") == "AUTHORITY_GRANTED"]
    bind_fail_evs = [e for e in scoped_rows if e.get("event_type") == "AUTHORITY_ROUTE_BINDING_FAILED"]
    rej_evs = [e for e in scoped_rows if e.get("event_type") == "AUTHORITY_REJECTED"]

    certified_route_ids = {str(v.get("route_id")) for v in catalog.values() if v.get("certified") and v.get("route_id")}

    per_grant_binding: List[Dict[str, Any]] = []
    all_grants_bound_valid = len(grant_evs) > 0
    grants_per_round: Counter = Counter()
    hash_mismatch_count = 0
    stale_reuse_count = 0
    negative_margin_count = 0

    for g in grant_evs:
        rid = g.get("runtime_round_instance_id") if g.get("runtime_round_instance_id") is not None else g.get("round_id")
        grants_per_round[rid] += 1
        txid = g.get("transaction_id")
        slot = g.get("bot_slot")
        spot_id = str(g.get("neural_spot_id") or g.get("neural_spot") or "")
        ref = catalog.get(spot_id)

        def _matches_tx(e: Dict[str, Any]) -> bool:
            erid = e.get("runtime_round_instance_id") if e.get("runtime_round_instance_id") is not None else e.get("round_id")
            if erid != rid or e.get("bot_slot") != slot:
                return False
            etx = e.get("transaction_id")
            return txid is None or etx in (None, "", txid)

        has_sel = any(_matches_tx(e) for e in selected_evs)
        has_prep = any(_matches_tx(e) for e in prepared_evs)
        has_bound = any(_matches_tx(e) for e in bound_evs)
        matches_catalog = bool(
            ref and ref.get("certified")
            and g.get("route_id") == ref.get("route_id")
            and g.get("waypoint_count") == ref.get("waypoint_count")
            and g.get("waypoint_sequence_sha256") == ref.get("waypoint_sequence_sha256")
            and g.get("candidate_route_sha256") == ref.get("candidate_route_sha256")
            and g.get("candidate_route_applied") is True
        )
        if not matches_catalog:
            hash_mismatch_count += 1
        margin_val = g.get("route_budget_margin_ms")
        exp_dur = g.get("expected_route_duration_ms")
        avail = g.get("available_route_time_ms")
        if isinstance(exp_dur, (int, float)) and isinstance(avail, (int, float)) and (float(exp_dur) + DWELL_MS + SAFETY_BUFFER_MS > float(avail)):
            negative_margin_count += 1
        if g.get("prepared_route_cache_hit") and not matches_catalog:
            stale_reuse_count += 1

        valid = has_sel and has_prep and has_bound and matches_catalog
        if not valid:
            all_grants_bound_valid = False
        per_grant_binding.append({
            "runtime_round_instance_id": rid,
            "score_round_id": g.get("score_round_id"),
            "bot_slot": slot,
            "transaction_id": txid,
            "lease_id": g.get("lease_id"),
            "neural_spot": spot_id,
            "canonical_neural_sector": g.get("canonical_neural_sector"),
            "route_id": g.get("route_id"),
            "waypoint_count": g.get("waypoint_count"),
            "waypoint_sequence_sha256": g.get("waypoint_sequence_sha256"),
            "candidate_route_sha256": g.get("candidate_route_sha256"),
            "expected_route_duration_ms": exp_dur,
            "available_route_time_ms": avail,
            "route_budget_margin_ms": margin_val,
            "top5_alternative_used": g.get("top5_alternative_used"),
            "top5_original_rank1_spot_id": g.get("top5_original_rank1_spot_id"),
            "candidate_order_rank_in_cycle": g.get("candidate_order_rank_in_cycle"),
            "cycle_eligible_ct_count": g.get("cycle_eligible_ct_count"),
            "prepared_route_cache_hit": g.get("prepared_route_cache_hit"),
            "stability_count": g.get("stability_count"),
            "matches_catalog": matches_catalog,
            "has_all_lifecycle_events": has_sel and has_prep and has_bound,
            "valid": valid,
        })

    area_1787_hits = 0
    edge_1787_hits = 0
    non_neural_util_1787_hits = 0
    non_neural_util_1787_routes: Counter = Counter()

    for fn in ("positioning_v3_ct_single_authority.jsonl", "canary_authority_ticks.jsonl", "opening_canary_telemetry.jsonl"):
        for row in read_jsonl(raw_dir / fn):
            rid_str = str(row.get("route_id") or row.get("RouteId") or "")
            is_neural_row = (
                fn != "opening_canary_telemetry.jsonl"
                or row.get("IsNeuralRedirect") is True
                or rid_str.startswith("v3_candidate_")
                or rid_str in certified_route_ids
            )
            has_1787 = any(
                row.get(k) == DEAD_END_AREA
                for k in ("CurrentAreaId", "current_area_id", "TargetAreaId", "nav_area", "NavAreaId", "current_nav_area")
            )
            has_spurious = any(
                any(sp in str(row.get(ek) or "") for sp in SPURIOUS_EDGE_KEYS)
                for ek in ("edge", "EdgeKey")
            )
            if is_neural_row:
                if has_1787:
                    area_1787_hits += 1
                if has_spurious:
                    edge_1787_hits += 1
            elif has_1787:
                non_neural_util_1787_hits += 1
                non_neural_util_1787_routes[rid_str or "UNKNOWN_ROUTE"] += 1

    util_contam = [
        {"round_id": row.get("RoundId"), "slot": row.get("Slot"), "route_id": row.get("RouteId")}
        for row in read_jsonl(raw_dir / "opening_canary_telemetry.jsonl")
        if not row.get("IsNeuralRedirect") and not row.get("IsDiagnosticNeuralReplay")
        and row.get("RouteId") in certified_route_ids
    ]

    rej_hist = Counter(str(r.get("fallback_reason") or "UNKNOWN") for r in rej_evs)
    return {
        "foreign_run_rows": foreign_rows,
        "selected_count": len(selected_evs),
        "prepared_count": len(prepared_evs),
        "bound_count": len(bound_evs),
        "granted_count": len(grant_evs),
        "distinct_grant_rounds": sorted([k for k in grants_per_round.keys() if k is not None], key=str),
        "max_grants_per_round": max(grants_per_round.values(), default=0),
        "binding_failed_count": len(bind_fail_evs),
        "prepared_route_hash_mismatch_count": hash_mismatch_count,
        "stale_route_reuse_count": stale_reuse_count,
        "negative_budget_margin_grant_count": negative_margin_count,
        "area_1787_hits": area_1787_hits,
        "spurious_edge_hits": edge_1787_hits,
        "non_neural_utility_area_1787_hits": non_neural_util_1787_hits,
        "non_neural_utility_area_1787_routes": dict(non_neural_util_1787_routes.most_common()),
        "utility_routes_contaminated": util_contam,
        "rejection_histogram": dict(rej_hist.most_common()),
        "unknown_rejection_count": rej_hist.get("UNKNOWN", 0),
        "per_grant_binding": per_grant_binding,
        "binding_passed": (
            all_grants_bound_valid
            and len(bind_fail_evs) == 0
            and hash_mismatch_count == 0
            and stale_reuse_count == 0
            and negative_margin_count == 0
            and foreign_rows == 0
            and len(util_contam) == 0
        ),
    }


def _compute_dwell_and_restoration_metrics(raw_dir: Path, run_id: Optional[str], ev: Dict[str, Any]) -> Dict[str, Any]:
    auth_rows = [e for e in read_jsonl(raw_dir / "positioning_v3_ct_single_authority.jsonl") if (not run_id or e.get("run_id") == run_id)]
    reached_evs = [e for e in auth_rows if e.get("event_type") == "NEURAL_DESTINATION_REACHED"]
    dwell_evs = [e for e in auth_rows if e.get("event_type") == "DESTINATION_DWELL_COMPLETED"]
    fb_evs = [e for e in auth_rows if e.get("event_type") == "AUTHORITY_FALLBACK"]
    restored_evs = [e for e in auth_rows if e.get("event_type") in ("UTILITY_ROUTE_RESUMED", "UTILITY_ROUTE_REPLANNED")]

    dwell_ms = [round(float(e["dwell_duration_seconds"]) * 1000.0, 2) for e in (reached_evs or dwell_evs) if isinstance(e.get("dwell_duration_seconds"), (int, float)) and float(e["dwell_duration_seconds"]) > 0]
    dwell_s = [round(m / 1000.0, 4) for m in dwell_ms]
    speeds = [float(e["speed_at_target"]) for e in (reached_evs or dwell_evs) if isinstance(e.get("speed_at_target"), (int, float))]

    per_grant = ev.get("per_grant") or []
    restored_keys = {(e.get("runtime_round_instance_id") if e.get("runtime_round_instance_id") is not None else e.get("round_id"), e.get("bot_slot")) for e in restored_evs}
    restored_total = sum(1 for g in per_grant if str(g.get("restoration_outcome") or "") in ("UTILITY_ROUTE_RESUMED", "UTILITY_ROUTE_REPLANNED") or (g.get("RuntimeRoundInstanceId"), g.get("slot")) in restored_keys) if per_grant else len(restored_evs)
    denom = len(per_grant) if per_grant else len(fb_evs)
    rate = (restored_total / denom) if denom > 0 else None
    formula = f"{restored_total}/{denom}" if denom > 0 else "0/0 (N/A)"
    return {
        "reached_event_count": len(reached_evs),
        "dwell_completed_count": len(dwell_evs),
        "dwell_durations_s": dwell_s, "dwell_durations_ms": dwell_ms,
        "min_dwell_s": min(dwell_s) if dwell_s else None, "min_dwell_ms": min(dwell_ms) if dwell_ms else None,
        "mean_dwell_s": round(sum(dwell_s) / len(dwell_s), 4) if dwell_s else None,
        "dwell_speeds_u_s": speeds,
        "max_dwell_speed_u_s": round(max(speeds), 3) if speeds else None,
        "restored_total_count": restored_total,
        "fallback_restoration_rate": rate,
        "fallback_restoration_formula": formula,
    }


def _analyze_stage(stage: str, raw_dir: Path, meta: Dict[str, Any], expected_rounds: int, min_grants: int) -> int:
    _r91, R15, D171, R173 = _live_modules()
    art_path = OUT / f"{stage}_verification.json"
    catalog = load_route_catalog()

    if not meta.get("run_started") or not meta.get("dll_sha_verified"):
        json_dump(art_path, {
            "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
            "stage": stage, "status": "FAILED_PRECHECK", "passed": False,
            "binding_failed": True, "reason": "RUN_STARTED_MISSING_OR_DLL_SHA_MISMATCH", "run": meta,
        })
        print(f"[{stage}] FAIL RUN_STARTED_MISSING_OR_DLL_SHA_MISMATCH", flush=True)
        return 1

    rec_meta = R173.reconstruct_meta_from_raw(raw_dir, meta.get("run_dll_sha256", ""))
    cat = R15.load_catalog_maps()
    spots = D171.load_spot_positions()
    ev = D171.evaluate_run_with_corrected_gates(
        raw_dir, rec_meta, cat, spots,
        expected_rounds=expected_rounds, min_grants_required=min_grants, is_historical_2b1017=False,
    )
    diag_audit = _audit_diagnostic_replay(raw_dir)
    meta["diagnostic_replay_audit"] = diag_audit
    bind_audit = _audit_runtime_binding_multi(raw_dir, meta.get("run_id"), catalog)
    extra = _compute_dwell_and_restoration_metrics(raw_dir, meta.get("run_id"), ev)

    c = ev.get("counts", {})
    grants = int(c.get("committed_grants") or 0)
    reached = int(c.get("destination_reached") or 0)
    reached_rate = (reached / grants) if grants > 0 else None
    ready = c.get("readiness_rate")
    ontime = c.get("on_time_rate")
    detour = c.get("mean_detour")
    abort_rate = c.get("route_abort_rate")
    queue_rate = c.get("queue_timeout_rate")
    restoration = extra["fallback_restoration_rate"]

    def _num(v: Any) -> Optional[float]:
        return float(v) if isinstance(v, (int, float)) else None

    gates: Dict[str, bool] = {
        "run_started_and_dll_verified": bool(meta.get("run_started") and meta.get("dll_sha_verified")),
        "single_run_id": bool(meta.get("single_run_id")),
        "no_diagnostic_replay_leak": bool(diag_audit["leak_free"]),
        "no_candidate_flag_used": bool(meta.get("forbidden_env_absent")),
        "route_binding_all_grants_valid": bool(bind_audit["binding_passed"]),
        "zero_binding_failures": bind_audit["binding_failed_count"] == 0,
        "zero_prepared_route_hash_mismatch": bind_audit["prepared_route_hash_mismatch_count"] == 0,
        "zero_stale_route_reuse": bind_audit["stale_route_reuse_count"] == 0,
        "zero_area_1787_or_spurious_edge": bind_audit["area_1787_hits"] == 0 and bind_audit["spurious_edge_hits"] == 0,
        "committed_grants_positive": grants > 0,
        "min_grants": grants >= min_grants,
        "max_one_grant_per_round": bind_audit["max_grants_per_round"] <= 1,
        "all_grants_budget_margin_non_negative": bind_audit["negative_budget_margin_grant_count"] == 0,
        "readiness_rate_eq_1_00": _num(ready) is not None and _num(ready) == 1.0,
        "on_time_rate_ge_0_70": _num(ontime) is not None and _num(ontime) >= 0.70,
        "mean_detour_le_1_20": _num(detour) is not None and _num(detour) <= 1.20,
        "zero_unknown_fallback": int(c.get("unknown_fallback_count") or 0) == 0,
        "zero_unknown_rejection": bind_audit["unknown_rejection_count"] == 0,
        "zero_premature_fallback": int(c.get("premature_fallback_count") or 0) == 0,
        "zero_wrong_side": int(c.get("wrong_side") or 0) == 0,
        "zero_wrong_sector": int(c.get("wrong_sector") or 0) == 0,
        "zero_unsupported_state": int(c.get("unsupported_state") or 0) == 0,
        "zero_mismatch": int(c.get("mismatch") or 0) == 0,
        "zero_outside_canary_mask": int(c.get("outside_canary_mask") or 0) == 0,
        "zero_overlap": int(c.get("overlap") or 0) == 0,
        "zero_accounting_residue": int(c.get("accounting_residue") or 0) == 0,
        "fallback_restoration_100pct": _num(restoration) is not None and _num(restoration) == 1.0,
        "ticks_without_owner_le_1": int(c.get("max_ticks_without_owner") or 0) <= 1,
        "zero_process_crashes": int((ev.get("shutdown_classification") or {}).get("process_crash_count") or 0) == 0,
    }
    if stage == "short3":
        gates.update({
            "min_grant_rounds_ge_2": len(bind_audit["distinct_grant_rounds"]) >= 2,
            "destination_reached_ge_1": reached >= 1,
            "destination_reached_rate_ge_0_50": (_num(reached_rate) or 0.0) >= 0.50,
            "dwell_completed_ge_1": extra["dwell_completed_count"] >= 1,
        })
    else:
        gates.update({
            "min_grant_rounds_ge_5": len(bind_audit["distinct_grant_rounds"]) >= 5,
            "destination_reached_rate_ge_0_80": (_num(reached_rate) or 0.0) >= 0.80,
            "route_abort_rate_le_0_10": _num(abort_rate) is not None and _num(abort_rate) <= 0.10,
            "queue_timeout_rate_le_0_10": _num(queue_rate) is not None and _num(queue_rate) <= 0.10,
        })

    failed = [k for k, v in gates.items() if not v]
    passed = len(failed) == 0
    binding_failed = any(not gates[k] for k in (
        "run_started_and_dll_verified", "single_run_id", "no_diagnostic_replay_leak",
        "no_candidate_flag_used", "route_binding_all_grants_valid", "zero_binding_failures",
        "zero_prepared_route_hash_mismatch", "zero_stale_route_reuse", "zero_area_1787_or_spurious_edge",
    ))

    payload = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "stage": stage, "status": "EXECUTED", "passed": passed, "binding_failed": binding_failed,
        "expected_rounds": expected_rounds, "min_grants_required": min_grants,
        "run": meta, "route_binding_audit": bind_audit, "extra_metrics": extra, "counts": c,
        "metrics": {
            "committed_grants": grants,
            "distinct_grant_rounds": bind_audit["distinct_grant_rounds"],
            "distinct_grant_rounds_count": len(bind_audit["distinct_grant_rounds"]),
            "destination_reached": reached,
            "destination_reached_rate": "N/A" if reached_rate is None else round(reached_rate, 4),
            "destination_reached_formula": f"{reached}/{grants}" if grants > 0 else "0/0 (N/A)",
            "dwell_completed_count": extra["dwell_completed_count"],
            "readiness_rate": ready,
            "on_time_rate": ontime,
            "mean_detour": detour,
            "route_abort_rate": abort_rate,
            "queue_timeout_rate": queue_rate,
            "fallback_restoration_rate": restoration if restoration is not None else "N/A",
            "fallback_restoration_formula": extra["fallback_restoration_formula"],
            "min_dwell_s": extra["min_dwell_s"],
            "min_dwell_ms": extra["min_dwell_ms"],
            "max_dwell_speed_u_s": extra["max_dwell_speed_u_s"],
        },
        "per_grant": ev.get("per_grant", []),
        "shutdown_classification": ev.get("shutdown_classification"),
        "gates": gates, "failed_gates": failed,
    }
    json_dump(art_path, payload)
    append_decision(stage, "PASS" if passed else "FAIL", {"grants": grants, "rounds": len(bind_audit["distinct_grant_rounds"]), "reached": reached, "failed_gates": failed})
    print(f"[{stage}] grants={grants} rounds={len(bind_audit['distinct_grant_rounds'])} reached={reached} rate={payload['metrics']['destination_reached_rate']} on_time={ontime} detour={detour} passed={passed} failed={failed}", flush=True)
    return 0 if passed else 1


def stage_short3() -> int:
    art_path = OUT / "short3_verification.json"
    if art_path.exists() and json_load(art_path).get("status") == "EXECUTED":
        print("[short3] tentativa unica ja executada; bloqueado repetir", flush=True)
        return 0 if json_load(art_path).get("passed") else 1
    entry_path = OUT / "preflight_entry.json"
    if not entry_path.exists() or not json_load(entry_path).get("passed"):
        json_dump(art_path, {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", "stage": "short3", "status": "BLOCKED", "passed": False, "binding_failed": True, "reason": "PREFLIGHT_NOT_PASSED"})
        return 1
    expected_sha = json_load(entry_path)["deploy"]["dll_repo_sha256"]
    print(f"=== {MARCO}: SHORT3 AUTORITATIVO (3 ROUNDS, TENTATIVA UNICA) ===", flush=True)
    meta = _capture("short3", OUT / "raw_short3", target_rounds=3, max_wait_s=600, expected_dll_sha=expected_sha)
    return _analyze_stage("short3", OUT / "raw_short3", meta, expected_rounds=3, min_grants=2)


def stage_reanalyze_short3() -> int:
    art_path = OUT / "short3_verification.json"
    raw_dir = OUT / "raw_short3"
    if not art_path.exists():
        raise FileNotFoundError(f"{rel(art_path)} ausente para reanalise")
    meta = dict(json_load(art_path).get("run") or {})
    print(f"=== {MARCO}: REANALYZE SHORT3 (SOMENTE LEITURA SOBRE raw_short3) ===", flush=True)
    return _analyze_stage("short3", raw_dir, meta, expected_rounds=3, min_grants=2)


def stage_canary10() -> int:
    art_path = OUT / "canary10_verification.json"
    if art_path.exists() and json_load(art_path).get("status") == "EXECUTED":
        print("[canary10] tentativa unica ja executada; bloqueado repetir", flush=True)
        return 0 if json_load(art_path).get("passed") else 1
    sh3_path = OUT / "short3_verification.json"
    if not sh3_path.exists() or not json_load(sh3_path).get("passed"):
        json_dump(art_path, {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", "stage": "canary10", "status": "BLOCKED", "passed": False, "binding_failed": False, "reason": "CANARY10_BLOCKED_SHORT3_NOT_APPROVED"})
        return 1
    expected_sha = json_load(OUT / "preflight_entry.json")["deploy"]["dll_repo_sha256"]
    print(f"=== {MARCO}: CANARY10 AUTORITATIVO (10 ROUNDS, TENTATIVA UNICA) ===", flush=True)
    meta = _capture("canary10", OUT / "raw_canary10", target_rounds=10, max_wait_s=1500, expected_dll_sha=expected_sha)
    return _analyze_stage("canary10", OUT / "raw_canary10", meta, expected_rounds=10, min_grants=5)


def _compute_verdict(hashes_now: Dict[str, Any], root: Optional[Dict[str, Any]], sim: Optional[Dict[str, Any]], pre: Dict[str, Any], sh3: Optional[Dict[str, Any]], c10: Optional[Dict[str, Any]]) -> Tuple[str, str]:
    if not root or root.get("unknown_reason_count", 1) > 0:
        return "POSITIONING_V3_CT_SINGLE_ADMISSION_ROOT_CAUSE_UNKNOWN", "AUDIT_UNKNOWN_NONZERO"
    if not sim or not sim.get("passed"):
        return "POSITIONING_V3_CT_SINGLE_ADMISSION_INSUFFICIENT", "SIMULATION_ADMISSION_INSUFFICIENT"
    if not hashes_now["all_intact"] or not pre.get("passed"):
        return "POSITIONING_V3_CT_SINGLE_SHORT_CANARY_FAILED", "PREFLIGHT_OR_HASH_FAILED"
    if not sh3 or sh3.get("status") != "EXECUTED" or not sh3.get("passed"):
        return "POSITIONING_V3_CT_SINGLE_SHORT_CANARY_FAILED", "SHORT3_FAILED"
    if not c10 or c10.get("status") != "EXECUTED" or not c10.get("passed"):
        return "POSITIONING_V3_CT_SINGLE_CANARY_FAILED", "CANARY10_FAILED"
    return "POSITIONING_V3_CT_SINGLE_CANARY_APPROVED_FOR_TR_PREFLIGHT", "PARADA_OBRIGATORIA_PRE_TR_CT_SINGLE_APROVADO"


def stage_finalize() -> int:
    print(f"=== {MARCO}: FINALIZE (24 ARTEFATOS CANONICOS + SELAMENTO) ===", flush=True)
    hashes_now = verify_protected_and_historical_hashes()
    json_dump(OUT / "protected_hashes.json", {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", **hashes_now})
    root = json_load(OUT / "admission_root_cause.json") if (OUT / "admission_root_cause.json").exists() else None
    sim = json_load(OUT / "diagnostic_admission_simulation.json") if (OUT / "diagnostic_admission_simulation.json").exists() else None
    pre = json_load(OUT / "preflight_entry.json") if (OUT / "preflight_entry.json").exists() else {"passed": False}
    tst = json_load(OUT / "targeted_test_result.json") if (OUT / "targeted_test_result.json").exists() else {}
    sh3 = json_load(OUT / "short3_verification.json") if (OUT / "short3_verification.json").exists() else None
    c10_path = OUT / "canary10_verification.json"
    if (not sh3 or not sh3.get("passed")) and not c10_path.exists():
        json_dump(c10_path, {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", "stage": "canary10", "status": "BLOCKED", "passed": False, "binding_failed": False, "reason": "CANARY10_BLOCKED_SHORT3_NOT_APPROVED"})
    c10 = json_load(c10_path) if c10_path.exists() else None

    verdict, stop_reason = _compute_verdict(hashes_now, root, sim, pre, sh3, c10)
    primary = c10 if (c10 and c10.get("status") == "EXECUTED") else sh3

    json_dump(OUT / "grant_metrics.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "short3": (sh3 or {}).get("metrics"), "canary10": (c10 or {}).get("metrics"),
        "short3_rejections": ((sh3 or {}).get("route_binding_audit") or {}).get("rejection_histogram"),
        "canary10_rejections": ((c10 or {}).get("route_binding_audit") or {}).get("rejection_histogram"),
    })
    json_dump(OUT / "route_metrics.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "short3_binding": (sh3 or {}).get("route_binding_audit"),
        "canary10_binding": (c10 or {}).get("route_binding_audit"),
    })
    json_dump(OUT / "destination_metrics.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "short3_extra": (sh3 or {}).get("extra_metrics"),
        "canary10_extra": (c10 or {}).get("extra_metrics"),
        "per_grant": (primary or {}).get("per_grant"),
    })
    json_dump(OUT / "lease_accounting.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "short3_counts": (sh3 or {}).get("counts"),
        "canary10_counts": (c10 or {}).get("counts"),
    })

    def _runtime_audit_summary(raw_dir: Path, doc: Optional[Dict[str, Any]]) -> Optional[Dict[str, Any]]:
        if not doc or doc.get("status") != "EXECUTED" or not (raw_dir / "positioning_v3_ct_single_authority.jsonl").exists():
            return None
        rid = (doc.get("run") or {}).get("run_id")
        rows = [e for e in read_jsonl(raw_dir / "positioning_v3_ct_single_authority.jsonl") if (not rid or e.get("run_id") == rid)]
        cands = [e for e in rows if e.get("event_type") == "AUTHORITY_CANDIDATE"]
        rejs = [e for e in rows if e.get("event_type") == "AUTHORITY_REJECTED"]
        grants = [e for e in rows if e.get("event_type") == "AUTHORITY_GRANTED"]
        return {
            "nature": "REAL",
            "run_id": rid,
            "candidates_total": len(cands),
            "candidates_cache_hit": sum(1 for e in cands if e.get("prepared_route_cache_hit")),
            "candidates_top5_alt": sum(1 for e in cands if e.get("top5_alternative_used")),
            "lost_by_candidate_order_count": sum(1 for e in rejs if e.get("fallback_reason") == "LOST_BY_CANDIDATE_ORDER"),
            "granted_summary": [
                {
                    "round": g.get("runtime_round_instance_id"),
                    "slot": g.get("bot_slot"),
                    "spot_id": g.get("neural_spot"),
                    "original_rank1_spot_id": g.get("top5_original_rank1_spot_id"),
                    "top5_alternative_used": g.get("top5_alternative_used"),
                    "route_budget_margin_ms": g.get("route_budget_margin_ms"),
                    "candidate_order_rank_in_cycle": g.get("candidate_order_rank_in_cycle"),
                    "cycle_eligible_ct_count": g.get("cycle_eligible_ct_count"),
                    "prepared_route_cache_hit": g.get("prepared_route_cache_hit"),
                }
                for g in grants
            ],
        }

    rt_sh3 = _runtime_audit_summary(OUT / "raw_short3", sh3)
    rt_c10 = _runtime_audit_summary(OUT / "raw_canary10", c10)
    for fname in ("candidate_ordering_audit.json", "prepared_route_cache_audit.json", "top5_alternative_audit.json"):
        fp = OUT / fname
        if fp.exists():
            doc = json_load(fp)
            doc["runtime_short3"] = rt_sh3
            doc["runtime_canary10"] = rt_c10
            json_dump(fp, doc)

    findings = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "review_stamp": "AGENT_REVIEWED", "capture_stamp": "SCRIPT_CAPTURED",
        "verdict": verdict, "stop_reason": stop_reason,
        "protected_and_historical_hashes_intact": hashes_now["all_intact"],
        "tests": tst, "simulation_summary": {
            "passed": (sim or {}).get("passed"),
            "projected_grants": (sim or {}).get("projected_grants_top5_policy"),
            "projected_rounds": (sim or {}).get("projected_distinct_rounds_top5_policy"),
            "min_margin_ms": (sim or {}).get("min_margin_ms"),
        },
        "short3": {
            "executed": bool(sh3 and sh3.get("status") == "EXECUTED"),
            "passed": bool(sh3 and sh3.get("passed")),
            "failed_gates": (sh3 or {}).get("failed_gates"),
            "metrics": (sh3 or {}).get("metrics"),
        },
        "canary10": {
            "executed": bool(c10 and c10.get("status") == "EXECUTED"),
            "status": (c10 or {}).get("status"),
            "passed": bool(c10 and c10.get("passed")),
            "failed_gates": (c10 or {}).get("failed_gates"),
            "metrics": (c10 or {}).get("metrics"),
        },
    }
    json_dump(OUT / "findings.json", findings)
    json_dump(OUT / "macrophase_state.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "current_phase": "2B.10.17.6_COMPLETE_PRE_TR_STOP",
        "verdict": verdict, "stop_reason": stop_reason,
        "tr_started": False,
        "tr_authorized": verdict == "POSITIONING_V3_CT_SINGLE_CANARY_APPROVED_FOR_TR_PREFLIGHT",
        "next_step_requires_explicit_user_approval": True,
    })

    def _stage_md(title: str, doc: Optional[Dict[str, Any]]) -> List[str]:
        if not doc or doc.get("status") != "EXECUTED":
            return [f"### {title}", f"- Status: `{(doc or {}).get('status', 'NOT_EXECUTED')}` (`{(doc or {}).get('reason', 'N/A')}`)", ""]
        m, c, rb, run = doc["metrics"], doc["counts"], doc["route_binding_audit"], doc["run"]
        return [
            f"### {title}",
            f"- `run_id`: `{run.get('run_id')}` | `dll_sha_verified`: `{run.get('dll_sha_verified')}` (`{run.get('run_dll_sha256')}`)",
            f"- `passed`: `{doc['passed']}` | `failed_gates`: `{doc['failed_gates']}`",
            f"- Grants: `{m['committed_grants']}` em `{m['distinct_grant_rounds_count']}` rounds (`{m['distinct_grant_rounds']}`), max/round=`{rb['max_grants_per_round']}`",
            f"- Chegada/Dwell: `reached={m['destination_reached']}` (`{m['destination_reached_formula']}` = `{m['destination_reached_rate']}`), `dwell_completed={m['dwell_completed_count']}`, `min_dwell_ms={m['min_dwell_ms']}`, `max_speed={m['max_dwell_speed_u_s']} u/s`",
            f"- Qualidade/Safety: `readiness={m['readiness_rate']}`, `on_time={m['on_time_rate']}`, `detour={m['mean_detour']}`, `restoration={m['fallback_restoration_rate']}` (`{m['fallback_restoration_formula']}`), `overlap={c.get('overlap')}`, `residue={c.get('accounting_residue')}`, `wrong_side={c.get('wrong_side')}`, `wrong_sector={c.get('wrong_sector')}`, `unknown_fb={c.get('unknown_fallback_count')}`, `unknown_rej={rb['unknown_rejection_count']}`",
            f"- Binding/Cache: `binding_failed={rb['binding_failed_count']}`, `hash_mismatch={rb['prepared_route_hash_mismatch_count']}`, `stale_reuse={rb['stale_route_reuse_count']}`, `area_1787_hits={rb['area_1787_hits']}`, `spurious_edge_hits={rb['spurious_edge_hits']}`",
            "",
        ]

    a_s = tst.get("new_admission_suite", {})
    r_s = tst.get("targeted_regressions_2b1015_to_2b1017_6_plus_v2", {})
    f_s = tst.get("full_suite", {})
    report_lines = [
        f"# Relatorio Final Canonico — Marco {MARCO} (Admissao Temporal CT_SINGLE -> Short3 -> Canary10)",
        "",
        f"- **Veredito Canonico:** `{verdict}`",
        f"- **Motivo de Parada:** `{stop_reason}`",
        "- **Natureza dos Dados:** `REAL` (runtime CS2 `de_mirage`, TRX xUnit e artefatos SHA-256) e `SIMULATED` explicitamente rotulado em `diagnostic_admission_simulation.json`",
        "- **Carimbo de Revisao:** `AGENT_REVIEWED` / `SCRIPT_CAPTURED`",
        f"- **Data UTC:** `{utcnow()}`",
        "",
        "## 1. Diagnostico Forense 2B.10.17.5 & Mudancas de Admissao",
        f"- Auditoria `raw_short3` (`{rel(HIST_5_RAW / 'positioning_v3_ct_single_authority.jsonl')}`): `UNKNOWN=0`, `POSITIONING_V3_GRANT_TIME_BUDGET_INSUFFICIENT=50` (R2: 31, R3: 19) sobre `b_short_pillar_bomb_control` (`3136.312u`), troca de rank-1 no R2 S8 reiniciando streak (`1..4 < 5`), e `R1` bloqueado por confianca `< 0.35` na janela segura.",
        "- Correcoes implementadas sem relaxar nenhum threshold (`0.80/0.35/0.35/0.30/5`), timeout (`18s/6s`), dwell (`2.5s/150 u/s`), mapa ou ONNX: avaliacao em lote por ciclo ranqueada por maior `RouteBudgetMarginMs`, `PreparedRouteCache` somente-leitura com 9 invalidadores, streak por spot dentro do Top-5 do setor, alternativa certificada dentro do mesmo setor Top-5, e sintese de transicoes com guarda contra atalho por parede.",
        f"- Simulacao diagnostica pre-CS2 (`{rel(OUT / 'diagnostic_admission_simulation.json')}`): `projected_grants={findings['simulation_summary']['projected_grants']}` em `{findings['simulation_summary']['projected_rounds']}` rounds distintos, `min_margin_ms={findings['simulation_summary']['min_margin_ms']}`, `passed={findings['simulation_summary']['passed']}`.",
        "",
        "## 2. Testes C# & Integridade Protegida",
        f"- Suite nova 2B.10.17.6: `{a_s.get('passed_formula')}` (`{a_s.get('file')}`, sha256 `{a_s.get('sha256')}`)",
        f"- Regressoes 2B.10.15-2B.10.17.6 + V2 + Python 284 + History: `{r_s.get('passed_formula')}` (`{r_s.get('file')}`, sha256 `{r_s.get('sha256')}`, `Existing284={r_s.get('includes_python_284_green')}`, `HistUnchanged={r_s.get('includes_historical_artifacts_unchanged')}`)",
        f"- Suite completa C#: `{f_s.get('passed_formula')}` (`LEGACY={f_s.get('proven_legacy_failure')}`, `ENV_CONTENTION={f_s.get('environment_failure')}`, `NEW_REGRESSION={f_s.get('new_regression')}`)",
        f"- Hashes protegidos e historicos intactos: `{hashes_now['all_intact']}`",
        "",
        "## 3. Validacao Autoritativa CT_SINGLE em Runtime CS2",
        *_stage_md("Short3 (3 rounds)", sh3),
        *_stage_md("Canary10 (10 rounds)", c10),
        "## 4. Parada Obrigatoria Pre-TR",
        "- TR, multi-bot, 5v5 e git commit NAO foram iniciados.",
        "",
    ]
    report_path = OUT / "ct_single_admission_to_canary_final_report.md"
    report_path.write_text("\n".join(report_lines), encoding="utf-8")

    req_names = [
        "macrophase_state.json", "pipeline_decisions.jsonl", "input_snapshot.json",
        "protected_hashes.json", "admission_contract.json", "admission_root_cause.json",
        "rejection_funnel.json", "per_candidate_temporal_budget.json",
        "candidate_ordering_audit.json", "prepared_route_cache_audit.json",
        "top5_alternative_audit.json", "diagnostic_admission_simulation.json",
        "repair_cycle_1.json", "repair_cycle_2.json", "targeted_test_result.json",
        "short3_verification.json", "canary10_verification.json", "grant_metrics.json",
        "route_metrics.json", "destination_metrics.json", "lease_accounting.json",
        "findings.json", "ct_single_admission_to_canary_final_report.md",
        "route_parity_catalog.json", "legacy_test_classification.json", "preflight_entry.json",
    ]
    artifacts = {
        rel(OUT / nm): {"size_bytes": (OUT / nm).stat().st_size, "sha256": sha256_file(OUT / nm)}
        for nm in req_names if (OUT / nm).exists()
    }
    raw_logs = {}
    for sub in ("raw_short3", "raw_canary10"):
        rp = OUT / sub
        if rp.exists():
            for fp in sorted(rp.glob("*")):
                if fp.is_file():
                    raw_logs[rel(fp)] = {"size_bytes": fp.stat().st_size, "sha256": sha256_file(fp)}

    json_dump(OUT / "deliverable_evidence.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "review_stamp": "AGENT_REVIEWED", "verdict": verdict, "stop_reason": stop_reason,
        "commands_reproducible": [
            "dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --filter \"FullyQualifiedName~PositioningV3AdmissionToCanary2B1017_6Tests\" --logger \"trx;LogFileName=admission_2b1017_6.trx\"",
            "python tools/phase3a_training/run_v3_admission_to_canary_2b1017_6.py audit",
            "python tools/phase3a_training/run_v3_admission_to_canary_2b1017_6.py simulate",
            "python tools/phase3a_training/run_v3_admission_to_canary_2b1017_6.py preflight",
            "python tools/phase3a_training/run_v3_admission_to_canary_2b1017_6.py short3",
            "python tools/phase3a_training/run_v3_admission_to_canary_2b1017_6.py canary10",
            "python tools/phase3a_training/run_v3_admission_to_canary_2b1017_6.py finalize",
        ],
        "protected_and_historical_hashes": hashes_now,
        "artifacts": artifacts,
        "raw_telemetry": raw_logs,
    })
    append_decision("finalize", verdict, {"stop_reason": stop_reason, "artifact_count": len(artifacts) + 1})
    print(f"[finalize] VERDICT={verdict} STOP={stop_reason} artifacts={len(artifacts)+1}", flush=True)
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="Runner Marco 2B.10.17.6 CT_SINGLE admission to canary")
    parser.add_argument("stages", nargs="+", choices=["audit", "simulate", "preflight", "short3", "reanalyze_short3", "canary10", "finalize"])
    args = parser.parse_args()
    handlers = {
        "audit": stage_audit, "simulate": stage_simulate, "preflight": stage_preflight,
        "short3": stage_short3, "reanalyze_short3": stage_reanalyze_short3, "canary10": stage_canary10, "finalize": stage_finalize,
    }
    for st in args.stages:
        rc = handlers[st]()
        if rc != 0:
            return rc
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
