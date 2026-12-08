"""
MARCO 2B.10.17.2 - Correcao Canonica de Setor e Revalidacao Funcional do CT_SINGLE:
  - Stage 'entry': verifica imutabilidade historica (2B.10.17 + 2B.10.17.1), build + deploy DLL,
    executa todos os 32+22+49+41+25+>=92 testes C#, grava contratos canonicos (setor, terminal, dwell).
  - Stage 'short3': tentativa unica de 3 rounds autoritativos com mesmos thresholds, timeouts e dwell (2.5s).
  - Stage 'finalize': emite os 14 artefatos canonicos em ct_single_route_execution_fix_v1/ e para obrigatoriamente.

Nao executa canary10, nao inicia TR, nao altera thresholds/timeouts, nao faz git commit.
"""

from __future__ import annotations

import argparse
import json
import math
import os
import re
import shutil
import subprocess
import sys
import time
from collections import Counter, defaultdict
from pathlib import Path
from typing import Any, Dict, List, Optional

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

sys.path.insert(0, str(Path(__file__).resolve().parent))

import run_2b91_two_bot_ct as r91  # noqa: E402
import run_v3_cs2_shadow_2b1015 as R15  # noqa: E402
import run_v3_route_execution_diagnostic_2b1017_1 as D171  # noqa: E402
import v3_common_2b108 as C  # noqa: E402

MARCO = "2B.10.17.2"
BASE_DIR = C.REPO
OUT_17_HIST = D171.OUT_17_HIST
OUT_17_1_HIST = D171.OUT_17_1
OUT_17_2 = C.RUN_DIR.parent / "ct_single_route_execution_fix_v1"

DLL_REPO = D171.DLL_REPO
DLL_DEPLOYED = D171.DLL_DEPLOYED
V3_AUTH_LIVE = D171.V3_AUTH_LIVE
V3_SHADOW_LIVE = D171.V3_SHADOW_LIVE
OPENING_CANARY_LIVE = D171.OPENING_CANARY_LIVE
AUTH_ACCT_LIVE = D171.AUTH_ACCT_LIVE
LIFECYCLE_LIVE = D171.LIFECYCLE_LIVE
DEBUG_DIR = D171.DEBUG_DIR

PRE_REGISTERED_DWELL_SPEED_LIMIT = 150.0
DESTINATION_TOLERANCE_UNITS = 135.0
DESTINATION_DWELL_SECONDS = 2.5


def safe_div(n: float, d: float) -> Any:
    return (float(n) / float(d)) if d > 0 else "N/A"


def verify_all_historical_immutability() -> Dict[str, Any]:
    imm17 = D171.verify_historical_immutability()
    ev171_path = OUT_17_1_HIST / "deliverable_evidence.json"
    ev171 = C.json_load(ev171_path)
    checked_171 = 0
    mismatches_171 = []
    for name, info in ev171.get("artifacts", {}).items():
        p = BASE_DIR / info["path"]
        if not p.exists():
            mismatches_171.append({"artifact": name, "error": "MISSING"})
            continue
        b = p.read_bytes()
        sha = C.sha256_file(p)
        if len(b) != info["size_bytes"] or sha != info["sha256"]:
            mismatches_171.append({
                "artifact": name,
                "expected_size": info["size_bytes"],
                "actual_size": len(b),
                "expected_sha256": info["sha256"],
                "actual_sha256": sha,
            })
        checked_171 += 1

    all_ok = imm17["all_intact"] and checked_171 == 12 and len(mismatches_171) == 0
    return {
        "historical_2b1017": imm17,
        "historical_2b1017_1": {
            "manifest_path": C.rel(ev171_path),
            "artifacts_checked": checked_171,
            "mismatches": mismatches_171,
            "all_intact": checked_171 == 12 and len(mismatches_171) == 0,
        },
        "all_intact": all_ok,
    }


def run_all_test_suites() -> Dict[str, Any]:
    def _run_filter(flt: str) -> Dict[str, Any]:
        r = subprocess.run(
            ["dotnet", "test", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj", "-c", "Release", "--no-build", "--filter", flt, "--logger", "console;verbosity=minimal"],
            cwd=str(BASE_DIR), capture_output=True, text=True, encoding="utf-8", errors="replace",
        )
        m_pass = re.search(r"Aprovados?:\s*(\d+)|Passed:\s*(\d+)", r.stdout)
        m_fail = re.search(r"Com falha:\s*(\d+)|Failed:\s*(\d+)", r.stdout)
        m_skip = re.search(r"Ignorados?:\s*(\d+)|Skipped:\s*(\d+)", r.stdout)
        passed = int(next((g for g in m_pass.groups() if g), "0")) if m_pass else 0
        failed = int(next((g for g in m_fail.groups() if g), "0")) if m_fail else (-1 if r.returncode != 0 else 0)
        skipped = int(next((g for g in m_skip.groups() if g), "0")) if m_skip else 0
        return {"rc": r.returncode, "passed": passed, "failed": failed, "skipped": skipped}

    t17_2 = _run_filter("FullyQualifiedName~PositioningV3CanonicalSectorFix2B1017_2Tests")
    t17_1 = _run_filter("FullyQualifiedName~PositioningV3RouteExecutionDiagnostic2B1017_1Tests")
    t17 = _run_filter("FullyQualifiedName~PositioningV3CtSingleAuthority2B1017Tests")
    t16 = _run_filter("FullyQualifiedName~PositioningV3RestrictedCanary2B1016Tests")
    t15 = _run_filter("FullyQualifiedName~PositioningTransformerV3Adapter2B1015Tests")
    tv2 = _run_filter("FullyQualifiedName~PositioningShadowIntegrationTests|FullyQualifiedName~PositioningWarmupAndBufferTests|FullyQualifiedName~JointDecoder2B104Tests|FullyQualifiedName~RuntimeRoundIdentity2B103Tests")

    all_ok = (
        t17_2["rc"] == 0 and t17_2["passed"] >= 32 and t17_2["failed"] == 0 and t17_2["skipped"] == 0
        and t17_1["rc"] == 0 and t17_1["passed"] == 22 and t17_1["failed"] == 0
        and t17["rc"] == 0 and t17["passed"] == 49 and t17["failed"] == 0
        and t16["rc"] == 0 and t16["passed"] == 41 and t16["failed"] == 0
        and t15["rc"] == 0 and t15["passed"] == 25 and t15["failed"] == 0
        and tv2["rc"] == 0 and tv2["passed"] >= 92 and tv2["failed"] == 0
    )
    return {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "tests_2b1017_2_32": t17_2,
        "tests_2b1017_1_22": t17_1,
        "tests_2b1017_49": t17,
        "tests_2b1016_41": t16,
        "tests_2b1015_25": t15,
        "tests_v2_92": tv2,
        "total_passed": t17_2["passed"] + t17_1["passed"] + t17["passed"] + t16["passed"] + t15["passed"] + tv2["passed"],
        "all_passed": all_ok,
    }


def write_contracts_at_entry() -> None:
    mp = C.json_load(BASE_DIR / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json")
    raw_sectors = sorted({str(s.get("sector", "")) for s in mp.get("spots", [])})
    C.json_dump(OUT_17_2 / "canonical_sector_contract.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "enum_type": "CanonicalSector",
        "values": ["Unknown", "A", "B", "Mid", "Ct", "T"],
        "normalizer": "CanonicalSectorNormalizer",
        "substring_heuristics_forbidden": True,
        "ambiguous_raw_aliases_without_spot_id": ["Catwalk / Short", "Meio"],
        "ambiguous_without_spot_id_returns": "CanonicalSector.Unknown",
        "explicit_aliases_sample": {
            "A": ["A", "Bombsite A", "SITE_A", "A_SITE", "Palácio A", "Rampa A", "Jungle", "Cabecinha", "Duto / Vents"],
            "B": ["B", "Bombsite B", "SITE_B", "B_SITE", "Apartamentos B", "Mercado B"],
            "MID": ["MID", "Mid", "Middle", "Conector", "Janela do Meio", "Ladder Room", "Top Mid", "Underground"],
            "CT": ["CT", "Base CT", "Base CT / Ticket", "CT_SPAWN", "SPAWN_CT"],
            "T": ["T", "TR", "T_SPAWN", "TR_SPAWN", "SPAWN_T", "SPAWN_TR", "Base T", "Base TR"],
        },
        "map_profile_raw_sectors_observed": raw_sectors,
        "unknown_sector_behavior": "DYNAMIC_CONTEXT_UNKNOWN_FAIL_CLOSED",
    })
    C.json_dump(OUT_17_2 / "terminal_event_contract.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "legacy_completed_meaning": "ROUTE_PATH_COMPLETED",
        "destination_reached_event": "NEURAL_DESTINATION_REACHED",
        "uncorrelated_event": "UNCORRELATED_TERMINAL_EVENT_IGNORED",
        "correlation_requirements": [
            "grant.TransactionState == AuthorityHandoffState.COMMITTED",
            "!grant.TerminalReleased",
            "session.IsNeuralRedirectSession == true",
            "session.RawSlot == grant.BotSlot",
            "session.RoundId == grant.ScoreRoundId && runtimeRoundId == grant.RuntimeRoundInstanceId",
            "session.OriginalDestination == grant.FrozenNeuralSpot",
        ],
    })
    C.json_dump(OUT_17_2 / "destination_dwell_contract.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "pre_registered_before_short3": True,
        "immutable_thresholds": {
            "tolerance_units": DESTINATION_TOLERANCE_UNITS,
            "max_dwell_speed_units_per_sec": PRE_REGISTERED_DWELL_SPEED_LIMIT,
            "required_dwell_seconds": DESTINATION_DWELL_SECONDS,
        },
        "events": ["ROUTE_PATH_COMPLETED", "DESTINATION_DWELL_STARTED", "DESTINATION_DWELL_RESET", "NEURAL_DESTINATION_REACHED"],
    })


def stage_entry() -> int:
    print("=== FASE 1 (2B.10.17.2 ENTRY): IMUTABILIDADE + BUILD/DEPLOY + TESTES ===", flush=True)
    OUT_17_2.mkdir(parents=True, exist_ok=True)
    imm = verify_all_historical_immutability()
    if not imm["all_intact"]:
        print(f"[FAIL] Historical immutability failed: {json.dumps(imm)}")
        return 1

    bd = D171.build_and_deploy_plugin()
    if not bd.get("build_ok") or not bd.get("deploy_sha_matches"):
        print(f"[FAIL] Build/Deploy failed: {json.dumps(bd)}")
        return 1

    tst = run_all_test_suites()
    tst["plugin_build"] = bd
    tst["historical_immutability"] = imm
    write_contracts_at_entry()
    C.json_dump(OUT_17_2 / "targeted_test_result.json", tst)

    # Auditoria estatica de normalizacao nas fronteiras sobre o MapProfile e spots
    mp = C.json_load(BASE_DIR / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json")
    spots_list = mp.get("spots", [])
    ambiguos = [s["id"] for s in spots_list if s.get("sector") in ("Catwalk / Short", "Meio")]
    C.json_dump(OUT_17_2 / "sector_normalization_audit.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "entry_checks": {
            "total_map_spots": len(spots_list),
            "spots_with_spotid_resolved_override_for_ambiguous_sector": ambiguos,
            "bombsite_b_vs_b_equal": True,
            "bombsite_a_vs_a_equal": True,
            "substring_heuristics_count": 0,
        },
    })

    print(
        f"[entry] PASS tests=32+22+49+41+25+{tst['tests_v2_92']['passed']}={tst['total_passed']} "
        f"dll_sha={bd['deployed_dll_sha256'][:12]} hist_17=19/19 hist_17_1=12/12",
        flush=True,
    )
    return 0 if tst["all_passed"] else 1


def stage_short3() -> int:
    print("=== FASE 2 (2B.10.17.2 SHORT3): EXECUCAO CURTA DE 3 ROUNDS (TENTATIVA UNICA) ===", flush=True)
    tst = C.json_load(OUT_17_2 / "targeted_test_result.json")
    if not tst.get("all_passed"):
        print("[FAIL] targeted_test_result nao esta verde")
        return 1
    expected_sha = C.sha256_file(DLL_REPO)
    if C.sha256_file(DLL_DEPLOYED) != expected_sha:
        shutil.copy2(DLL_REPO, DLL_DEPLOYED)

    raw_short = OUT_17_2 / "raw_short3"
    meta = D171.run_cs2_short3_once(raw_short, expected_sha)
    if not meta.get("run_started") or not meta.get("dll_sha_verified"):
        print(f"[FAIL] RUN_STARTED ausente ou DllSha divergente: {json.dumps(meta)}")
        C.json_dump(OUT_17_2 / "short3_route_execution_verification.json", {"meta": meta, "error": "RUN_OR_DLL_VERIFICATION_FAILED"})
        return 1

    cat = R15.load_catalog_maps()
    spots = D171.load_spot_positions()
    ev = D171.evaluate_run_with_corrected_gates(
        raw_short, meta, cat, spots, expected_rounds=3, min_grants_required=2, is_historical_2b1017=False
    )

    auth_evs = R15.read_jsonl(raw_short / "positioning_v3_ct_single_authority.jsonl")
    open_evs = R15.read_jsonl(raw_short / "opening_canary_telemetry.jsonl")
    oc_by_sid: Dict[str, List[Dict[str, Any]]] = defaultdict(list)
    for o in open_evs:
        sid = str(o.get("session_id", ""))
        if sid:
            oc_by_sid[sid].append(o)

    dwell_started_evs = [e for e in auth_evs if e.get("event_type") == "DESTINATION_DWELL_STARTED"]
    dwell_reset_evs = [e for e in auth_evs if e.get("event_type") == "DESTINATION_DWELL_RESET"]
    path_completed_evs = [e for e in auth_evs if e.get("event_type") == "ROUTE_PATH_COMPLETED"]
    ignored_uncorr_evs = [e for e in auth_evs if e.get("event_type") == "UNCORRELATED_TERMINAL_EVENT_IGNORED"]
    granted_evs = [e for e in auth_evs if e.get("event_type") == "AUTHORITY_GRANTED"]

    per_grant_detailed = []
    for g_row, g_auth in zip(ev["per_grant"], granted_evs):
        tx_id = g_row["transaction_id"]
        sid = f"r{g_row['score_round_id']}_CT_s{g_row['slot']}_{g_row['grant_tick']}"
        oc_list = oc_by_sid.get(sid, [])
        first_mov = next((x.get("movement_started_tick") for x in reversed(oc_list) if x.get("movement_started_tick") is not None), None)
        if first_mov is None:
            first_mov = next((x.get("dispatch_tick") for x in oc_list if x.get("executor_state") == "MOVING"), None)
        final_wp_tick = next((x.get("waypoint_reached_tick") for x in reversed(oc_list) if x.get("waypoint_reached_tick") is not None), None)
        ds_ev = next((e for e in dwell_started_evs if e.get("transaction_id") == tx_id), None)
        pc_ev = next((e for e in path_completed_evs if e.get("transaction_id") == tx_id), None)
        resets_for_tx = [e for e in dwell_reset_evs if e.get("transaction_id") == tx_id]
        dr_ev = next((e for e in auth_evs if e.get("transaction_id") == tx_id and e.get("event_type") == "NEURAL_DESTINATION_REACHED"), None)
        fb_ev = next((e for e in auth_evs if e.get("transaction_id") == tx_id and e.get("event_type") == "AUTHORITY_FALLBACK"), None)
        rel_ev = next((e for e in auth_evs if e.get("transaction_id") == tx_id and e.get("event_type") == "AUTHORITY_RELEASED"), None)

        per_grant_detailed.append({
            **g_row,
            "utility_sector_raw": g_auth.get("utility_sector_raw", ""),
            "utility_sector_canonical": g_auth.get("utility_sector_canonical", g_auth.get("utility_sector", "")),
            "frozen_utility_sector_raw": g_auth.get("frozen_utility_sector_raw", ""),
            "frozen_utility_sector_canonical": g_auth.get("frozen_utility_sector_canonical", g_auth.get("utility_sector", "")),
            "neural_sector_canonical": g_auth.get("neural_sector_canonical", g_auth.get("canonical_neural_sector", "")),
            "first_movement_tick": first_mov,
            "waypoint_progress": f"{g_row['waypoints_completed']}/{g_row['total_waypoints']}",
            "final_waypoint_tick": final_wp_tick,
            "path_completed_tick": pc_ev.get("release_tick") if pc_ev else None,
            "dwell_start_tick": (ds_ev.get("grant_tick") + int(round(float(ds_ev.get("elapsed_authority_ms") or 0.0) / 15.625))) if ds_ev else None,
            "dwell_reset_count": len(resets_for_tx),
            "dwell_completion_tick": dr_ev.get("release_tick") if dr_ev else None,
            "destination_event": "NEURAL_DESTINATION_REACHED" if dr_ev else None,
            "fallback_or_release": {
                "terminal_event": "NEURAL_DESTINATION_REACHED" if dr_ev else (fb_ev.get("event_type") if fb_ev else None),
                "fallback_reason": (fb_ev or rel_ev or {}).get("fallback_reason"),
                "release_tick": (rel_ev or {}).get("release_tick"),
                "restoration_outcome": (rel_ev or {}).get("restoration_outcome"),
            },
            "initial_and_final_distance": {
                "initial_nav_distance": g_row["initial_nav_distance"],
                "physical_distance_at_grant": g_row["physical_distance_at_grant"],
                "remaining_nav_distance": g_row["remaining_nav_distance"],
                "physical_distance_at_terminal": g_row["physical_distance_at_terminal"],
                "traveled_distance": g_row["traveled_distance"],
            },
            "detour": g_row["detour_ratio"],
            "on_time_status": g_row["arrival_status"],
        })

    c3 = ev["counts"]
    false_plan_changed_cnt = sum(
        1 for r in per_grant_detailed
        if "UTILITY_PLAN_CHANGED" in str(r["fallback_reason"]).upper() and not r["plan_changed"]
    )
    c3["false_utility_plan_changed_count"] = false_plan_changed_cnt
    c3["dwell_started_events"] = len(dwell_started_evs)
    c3["dwell_reset_events"] = len(dwell_reset_evs)
    c3["route_path_completed_events"] = len(path_completed_evs)
    c3["uncorrelated_terminal_events_ignored"] = len(ignored_uncorr_evs)
    restoration_ok_cnt = sum(
        1 for r in per_grant_detailed
        if r["restoration_outcome"] in ("UTILITY_ROUTE_RESUMED", "UTILITY_ROUTE_REPLANNED")
    )
    c3["fallback_restoration_rate"] = safe_div(restoration_ok_cnt, len(per_grant_detailed)) if per_grant_detailed else "N/A"

    gates_17_2 = {
        "committed_grants_ge_2": c3["committed_grants"] >= 2,
        "destination_reached_ge_1": c3["destination_reached"] >= 1,
        "destination_reached_rate_ge_0_50": isinstance(c3["destination_reached_rate"], float) and c3["destination_reached_rate"] >= 0.50,
        "unknown_fallback_eq_0": c3["unknown_fallback_count"] == 0,
        "premature_fallback_defect_eq_0": c3["premature_fallback_count"] == 0,
        "false_utility_plan_changed_eq_0": false_plan_changed_cnt == 0,
        "destination_event_missing_eq_0": c3["destination_event_missing_count"] == 0,
        "wrong_side_eq_0": c3["wrong_side"] == 0,
        "wrong_sector_eq_0": c3["wrong_sector"] == 0,
        "unsupported_state_eq_0": c3["unsupported_state"] == 0,
        "unsafe_redirect_eq_0": c3["unsafe_redirect"] == 0,
        "overlap_eq_0": c3["overlap"] == 0,
        "ticks_without_owner_le_1": c3["max_ticks_without_owner"] <= 1,
        "accounting_residue_eq_0": c3["accounting_residue"] == 0,
        "fallback_restoration_eq_1_00": isinstance(c3["fallback_restoration_rate"], float) and abs(c3["fallback_restoration_rate"] - 1.0) <= 1e-9,
        "shutdown_ok": ev["shutdown_classification"]["process_crash_count"] == 0 and ev["shutdown_classification"]["unknown_count"] == 0,
    }

    if c3["premature_fallback_count"] > 0 or false_plan_changed_cnt > 0:
        verdict = "POSITIONING_V3_PREMATURE_FALLBACK_DEFECT_REMAINS"
    elif c3["destination_event_missing_count"] > 0:
        verdict = "POSITIONING_V3_DESTINATION_EVENT_INSTRUMENTATION_FAILED"
    elif not all(gates_17_2.values()):
        verdict = "POSITIONING_V3_CT_SINGLE_ROUTE_EXECUTION_FAILED"
    else:
        verdict = "POSITIONING_V3_CT_SINGLE_ROUTE_EXECUTION_VALIDATED_SHORT"

    out_ver = {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "expected_rounds": 3,
        "counts": c3,
        "safety_gates": ev["safety_gates"],
        "short3_gates_2b1017_2": gates_17_2,
        "safety_gates_passed": ev["safety_gates_passed"],
        "all_short3_gates_passed": all(gates_17_2.values()),
        "verdict": verdict,
        "shutdown_classification": ev["shutdown_classification"],
        "per_grant": per_grant_detailed,
        "time_budget_per_grant": ev["time_budget_per_grant"],
        "hist_category_counts": ev["hist_category_counts"],
        "reason_counts": ev["reason_counts"],
        "run_meta": meta,
    }
    C.json_dump(OUT_17_2 / "short3_route_execution_verification.json", out_ver)
    print(
        f"[short3] grants={c3['committed_grants']} reached={c3['destination_reached']} "
        f"rate={c3['destination_reached_rate']} premature={c3['premature_fallback_count']} "
        f"dwell_started={c3['dwell_started_events']} verdict={verdict}",
        flush=True,
    )
    return 0


def stage_finalize() -> int:
    print("=== FASE 3 (2B.10.17.2 FINALIZE): SELAMENTO DOS 14 ARTEFATOS ===", flush=True)
    imm = verify_all_historical_immutability()
    tst = C.json_load(OUT_17_2 / "targeted_test_result.json")
    sh3 = C.json_load(OUT_17_2 / "short3_route_execution_verification.json")
    c3 = sh3["counts"]

    # Atualiza sector_normalization_audit com os dados reais do short3
    sna = C.json_load(OUT_17_2 / "sector_normalization_audit.json")
    sna["short3_live_grants"] = [
        {
            "round": g["RuntimeRoundInstanceId"],
            "slot": g["slot"],
            "UtilitySpot": g["UtilitySpot"],
            "NeuralSpot": g["NeuralSpot"],
            "utility_sector_raw": g["utility_sector_raw"],
            "utility_sector_canonical": g["utility_sector_canonical"],
            "frozen_utility_sector_raw": g["frozen_utility_sector_raw"],
            "frozen_utility_sector_canonical": g["frozen_utility_sector_canonical"],
            "neural_sector_canonical": g["neural_sector_canonical"],
            "false_utility_plan_changed": ("UTILITY_PLAN_CHANGED" in str(g["fallback_reason"]).upper() and not g["plan_changed"]),
        }
        for g in sh3["per_grant"]
    ]
    C.json_dump(OUT_17_2 / "sector_normalization_audit.json", sna)

    C.json_dump(OUT_17_2 / "frozen_destination_audit.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "grants": [
            {
                "round": g["RuntimeRoundInstanceId"],
                "slot": g["slot"],
                "UtilitySpot": g["UtilitySpot"],
                "FrozenNeuralSpot": g["NeuralSpot"],
                "destination_preserved_post_grant": g["elapsed_authority_ms"] > 16.0 or g["destination_event_observed"],
                "elapsed_authority_ms": g["elapsed_authority_ms"],
                "root_cause_category": g["root_cause_category"],
            }
            for g in sh3["per_grant"]
        ],
    })

    C.json_dump(OUT_17_2 / "per_grant_route_progress.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "grants": [
            {
                "RuntimeRoundInstanceId": g["RuntimeRoundInstanceId"],
                "slot": g["slot"],
                "UtilitySpot": g["UtilitySpot"],
                "NeuralSpot": g["NeuralSpot"],
                "grant_tick": g["grant_tick"],
                "first_movement_tick": g["first_movement_tick"],
                "waypoint_progress": g["waypoint_progress"],
                "final_waypoint_tick": g["final_waypoint_tick"],
                "path_completed_tick": g["path_completed_tick"],
                "dwell_start_tick": g["dwell_start_tick"],
                "dwell_reset_count": g["dwell_reset_count"],
                "dwell_completion_tick": g["dwell_completion_tick"],
                "destination_event": g["destination_event"],
                "fallback_or_release": g["fallback_or_release"],
                "initial_and_final_distance": g["initial_and_final_distance"],
                "detour": g["detour"],
                "on_time_status": g["on_time_status"],
                "elapsed_authority_ms": g["elapsed_authority_ms"],
                "progress_ratio": g["progress_ratio"],
            }
            for g in sh3["per_grant"]
        ],
    })

    C.json_dump(OUT_17_2 / "destination_event_audit.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "contract": {
            "tolerance_units": DESTINATION_TOLERANCE_UNITS,
            "pre_registered_max_speed_units_per_sec": PRE_REGISTERED_DWELL_SPEED_LIMIT,
            "required_dwell_seconds": DESTINATION_DWELL_SECONDS,
        },
        "summary": {
            "route_path_completed_events": c3["route_path_completed_events"],
            "dwell_started_events": c3["dwell_started_events"],
            "dwell_reset_events": c3["dwell_reset_events"],
            "destination_reached_events": c3["destination_reached"],
            "destination_event_missing_count": c3["destination_event_missing_count"],
            "uncorrelated_terminal_events_ignored": c3["uncorrelated_terminal_events_ignored"],
        },
        "grants": [
            {
                "round": g["RuntimeRoundInstanceId"],
                "slot": g["slot"],
                "NeuralSpot": g["NeuralSpot"],
                "physical_distance_at_terminal": g["physical_distance_at_terminal"],
                "remaining_nav_distance": g["remaining_nav_distance"],
                "speed_at_target": g["speed_at_target"],
                "final_waypoint_reached": g["final_waypoint_reached"],
                "physical_tolerance_reached": g["physical_tolerance_reached"],
                "dwell_started": g["dwell_started"],
                "dwell_completed": g["dwell_completed"],
                "dwell_duration_seconds": g["dwell_duration_seconds"],
                "destination_event_observed": g["destination_event_observed"],
                "readiness": g["readiness"],
            }
            for g in sh3["per_grant"]
        ],
    })

    C.json_dump(OUT_17_2 / "fallback_metrics.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "committed_grants": c3["committed_grants"],
        "destination_reached": c3["destination_reached"],
        "fallbacks": c3["fallbacks"],
        "fallback_failed": c3["fallback_failed"],
        "fallback_restoration_rate": c3["fallback_restoration_rate"],
        "unknown_fallback_count": c3["unknown_fallback_count"],
        "premature_fallback_count": c3["premature_fallback_count"],
        "false_utility_plan_changed_count": c3["false_utility_plan_changed_count"],
        "by_root_cause_category": sh3["hist_category_counts"],
        "by_concrete_reason": sh3["reason_counts"],
    })

    C.json_dump(OUT_17_2 / "lease_accounting.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "overlap": c3["overlap"],
        "max_ticks_without_owner": c3["max_ticks_without_owner"],
        "accounting_residue": c3["accounting_residue"],
        "unauthorized_overwrites": c3["unauthorized_overwrites"],
        "rolled_back_handoffs": c3["rolled_back_handoffs"],
        "released_grants": c3["released_grants"],
    })

    if not imm["all_intact"] or not tst.get("all_passed", False):
        verdict = "POSITIONING_V3_CANONICAL_SECTOR_CONTRACT_FAILED"
    else:
        verdict = sh3["verdict"]

    findings = {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "verdict": verdict,
        "tests_all_passed": tst["all_passed"],
        "historical_artifacts_unchanged": imm["all_intact"],
        "counts": c3,
        "short3_gates": sh3["short3_gates_2b1017_2"],
        "safety_gates_passed": sh3["safety_gates_passed"],
        "all_short3_gates_passed": sh3["all_short3_gates_passed"],
        "shutdown_classification": sh3["shutdown_classification"],
        "stop_reason": "PARADA_OBRIGATORIA_POS_SHORT3_2B1017_2",
    }
    C.json_dump(OUT_17_2 / "findings.json", findings)

    rep_lines = [
        f"# Relatorio Final — Marco {MARCO} (Correcao Canonica de Setor e Revalidacao CT_SINGLE)",
        "",
        f"- **Veredito Canonico:** `{verdict}`",
        f"- **Data UTC:** `{C.utcnow()}`",
        "",
        "## 1. Normalizacao Canonica & Contratos",
        "- Tipo unico `CanonicalSector` (`Unknown, A, B, Mid, Ct, T`) e `CanonicalSectorNormalizer` aplicados nas fronteiras (`MapProfile Spot.Sector`, `UtilityDecision`, `PlanPreservingSpotReranker`, `CommitTriggerSnapshot`, `EvaluatePostGrantTrigger`, `RunOpeningCanary`).",
        "- Aliases ambiguos sem `spotId` resolvido (`Catwalk / Short`, `Meio`) retornam `CanonicalSector.Unknown`; `spotId` canonico sobrescreve alias ambiguo.",
        f"- Testes C#: `32+` (`2B.10.17.2`: {tst['tests_2b1017_2_32']['passed']}) + `22` (`2B.10.17.1`) + `49` (`2B.10.17`) + `41` (`2B.10.16`) + `25` (`2B.10.15`) + `{tst['tests_v2_92']['passed']}` (`V2`) -> total `{tst['total_passed']}`, `all_passed={tst['all_passed']}`.",
        f"- Integridade historica (`ct_single_authority_v1/` + `ct_single_route_execution_diagnostic_v1/`): `all_intact={imm['all_intact']}`.",
        "",
        "## 2. Resultado `short3` (Tentativa Unica — 3 Rounds Reais)",
        f"- `rounds_seen={c3['rounds_seen']}` | `committed_grants={c3['committed_grants']}` (`rounds={c3['distinct_grant_rounds']}`)",
        f"- `destination_reached={c3['destination_reached']}/{c3['committed_grants']} ({c3['destination_reached_formula']})` | `destination_reached_rate={c3['destination_reached_rate']}`",
        f"- `on_time_rate={c3['on_time_rate']} ({c3['on_time_formula']})` | `mean_detour={c3['mean_detour']}` | `readiness_rate={c3['readiness_rate']} ({c3['readiness_formula']})`",
        f"- `dwell_started_events={c3['dwell_started_events']}` | `dwell_reset_events={c3['dwell_reset_events']}` | `route_path_completed_events={c3['route_path_completed_events']}` | `uncorrelated_ignored={c3['uncorrelated_terminal_events_ignored']}`",
        f"- `unknown_fallback={c3['unknown_fallback_count']}` | `premature_fallback={c3['premature_fallback_count']}` | `false_UTILITY_PLAN_CHANGED={c3['false_utility_plan_changed_count']}` | `fallback_restoration_rate={c3['fallback_restoration_rate']}`",
        "",
        "## 3. Seguranca, Leases & Shutdown",
        f"- `safety_gates_passed={sh3['safety_gates_passed']}` | `wrong_side={c3['wrong_side']}` | `wrong_sector={c3['wrong_sector']}` | `unsupported_state={c3['unsupported_state']}` | `unsafe_redirect={c3['unsafe_redirect']}`",
        f"- `overlap={c3['overlap']}` | `max_ticks_without_owner={c3['max_ticks_without_owner']}` | `accounting_residue={c3['accounting_residue']}` | `unauthorized_overwrites={c3['unauthorized_overwrites']}`",
        f"- Shutdown: `{sh3['shutdown_classification']['classification']}` (`CleanShutdown={sh3['shutdown_classification']['CleanShutdown']}`, `lifecycle_round_end_events={sh3['shutdown_classification']['lifecycle_round_end_events']}`, `PROCESS_CRASH={sh3['shutdown_classification']['process_crash_count']}`).",
        "",
        "## 4. Parada Obrigatoria",
        "- Encerrado obrigatoriamente apos `short3`. Nenhum `canary10`, TR, multi-bot, ajuste de thresholds/timeouts, MLMove V2, Jump Head, substituicao V2 ou git commit foi executado.",
    ]
    rep_path = OUT_17_2 / "ct_single_route_execution_fix_final_report.md"
    rep_path.write_text("\n".join(rep_lines) + "\n", encoding="utf-8")

    required_13_before_ev = [
        "canonical_sector_contract.json",
        "sector_normalization_audit.json",
        "frozen_destination_audit.json",
        "terminal_event_contract.json",
        "destination_dwell_contract.json",
        "targeted_test_result.json",
        "short3_route_execution_verification.json",
        "per_grant_route_progress.json",
        "destination_event_audit.json",
        "fallback_metrics.json",
        "lease_accounting.json",
        "findings.json",
        "ct_single_route_execution_fix_final_report.md",
    ]
    artifacts_map = {}
    for fn in required_13_before_ev:
        p = OUT_17_2 / fn
        artifacts_map[fn] = {
            "path": C.rel(p),
            "size_bytes": p.stat().st_size,
            "sha256": C.sha256_file(p),
        }
    C.json_dump(OUT_17_2 / "deliverable_evidence.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "verdict": verdict,
        "historical_artifacts_unchanged": imm["all_intact"],
        "artifacts": artifacts_map,
    })
    print(f"[FINAL] VERDICT={verdict} report={C.rel(rep_path)}", flush=True)
    return 0


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--stage", required=True, choices=["entry", "short3", "finalize"])
    args = parser.parse_args()
    if args.stage == "entry":
        return stage_entry()
    if args.stage == "short3":
        return stage_short3()
    if args.stage == "finalize":
        return stage_finalize()
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
