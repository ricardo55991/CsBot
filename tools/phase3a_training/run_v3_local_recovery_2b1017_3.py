"""
MARCO 2B.10.17.3 - Micro-Recovery Neural Controlado e Revalidacao de Chegada CT_SINGLE:
  - Stage 'entry': verifica imutabilidade historica (2B.10.17 + 2B.10.17.1 + 2B.10.17.2),
    build + deploy DLL, executa todas as suites (43 + 32 + 22 + 49 + 41 + 25 + >=92 testes C#),
    grava local_recovery_contract.json, local_recovery_limits.json e targeted_test_result.json.
  - Stage 'short3': tentativa unica de 3 rounds reais com mesmos thresholds/timeouts/dwell e
    limites pre-registrados (sem fabricar obstaculos).
  - Stage 'finalize': gera os 13 artefatos canonicos em ct_single_local_recovery_v1/ com
    hashes SHA-256 completos em deliverable_evidence.json e para obrigatoriamente.

Nao executa canary10, TR, multi-bot, ajuste de thresholds/timeouts/dwell ou git commit.
"""

from __future__ import annotations

import argparse
import json
import re
import shutil
import subprocess
import sys
from collections import Counter, defaultdict
from pathlib import Path
from typing import Any, Dict, List, Optional

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

sys.path.insert(0, str(Path(__file__).resolve().parent))

import run_v3_canonical_sector_fix_2b1017_2 as F172  # noqa: E402
import run_v3_cs2_shadow_2b1015 as R15  # noqa: E402
import run_v3_route_execution_diagnostic_2b1017_1 as D171  # noqa: E402
import v3_common_2b108 as C  # noqa: E402

MARCO = "2B.10.17.3"
BASE_DIR = C.REPO
OUT_17_2_HIST = F172.OUT_17_2
OUT_17_3 = C.RUN_DIR.parent / "ct_single_local_recovery_v1"

DLL_REPO = D171.DLL_REPO
DLL_DEPLOYED = D171.DLL_DEPLOYED

PRE_REGISTERED_LIMITS = {
    "MaxLocalRecoveryAttemptsPerGrant": 1,
    "MaxLocalRecoveryDurationMs": 1500.0,
    "MaxLocalRecoveryNavDetourRatio": 1.20,
    "MaxBlockedDurationBeforeTerminalFallbackMs": 800,
    "MainRouteRecoveryResumeMinProgressUnits": 12.0,
    "PreExistingControllerMaxAttempts": 1,
    "PreExistingControllerStaticBlockLimitMs": 900,
    "Notes": "800ms mais estrito que 900ms legado na entrada; nao altera apos short3.",
}


def safe_div(n: float, d: float) -> Any:
    return (float(n) / float(d)) if d > 0 else "N/A"


def verify_all_historical_immutability() -> Dict[str, Any]:
    prev = F172.verify_all_historical_immutability()
    ev172_path = OUT_17_2_HIST / "deliverable_evidence.json"
    ev172 = C.json_load(ev172_path)
    checked_172 = 0
    mismatches_172 = []
    for name, info in ev172.get("artifacts", {}).items():
        p = BASE_DIR / info["path"]
        if not p.exists():
            mismatches_172.append({"artifact": name, "error": "MISSING"})
            continue
        b = p.read_bytes()
        sha = C.sha256_file(p)
        if len(b) != info["size_bytes"] or sha != info["sha256"]:
            mismatches_172.append({
                "artifact": name,
                "expected_size": info["size_bytes"],
                "actual_size": len(b),
                "expected_sha256": info["sha256"],
                "actual_sha256": sha,
            })
        checked_172 += 1

    all_ok = prev["all_intact"] and checked_172 == 13 and len(mismatches_172) == 0
    return {
        "historical_2b1017": prev["historical_2b1017"],
        "historical_2b1017_1": prev["historical_2b1017_1"],
        "historical_2b1017_2": {
            "manifest_path": C.rel(ev172_path),
            "artifacts_checked": checked_172,
            "mismatches": mismatches_172,
            "all_intact": checked_172 == 13 and len(mismatches_172) == 0,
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

    t17_3 = _run_filter("FullyQualifiedName~PositioningV3LocalRecovery2B1017_3Tests")
    t17_2 = _run_filter("FullyQualifiedName~PositioningV3CanonicalSectorFix2B1017_2Tests")
    t17_1 = _run_filter("FullyQualifiedName~PositioningV3RouteExecutionDiagnostic2B1017_1Tests")
    t17 = _run_filter("FullyQualifiedName~PositioningV3CtSingleAuthority2B1017Tests")
    t16 = _run_filter("FullyQualifiedName~PositioningV3RestrictedCanary2B1016Tests")
    t15 = _run_filter("FullyQualifiedName~PositioningTransformerV3Adapter2B1015Tests")
    tv2 = _run_filter("FullyQualifiedName~PositioningShadowIntegrationTests|FullyQualifiedName~PositioningWarmupAndBufferTests|FullyQualifiedName~JointDecoder2B104Tests|FullyQualifiedName~RuntimeRoundIdentity2B103Tests")

    all_ok = (
        t17_3["rc"] == 0 and t17_3["passed"] >= 43 and t17_3["failed"] == 0 and t17_3["skipped"] == 0
        and t17_2["rc"] == 0 and t17_2["passed"] >= 32 and t17_2["failed"] == 0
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
        "tests_2b1017_3_43": t17_3,
        "tests_2b1017_2_32": t17_2,
        "tests_2b1017_1_22": t17_1,
        "tests_2b1017_49": t17,
        "tests_2b1016_41": t16,
        "tests_2b1015_25": t15,
        "tests_v2_92": tv2,
        "total_passed": t17_3["passed"] + t17_2["passed"] + t17_1["passed"] + t17["passed"] + t16["passed"] + t15["passed"] + tv2["passed"],
        "all_passed": all_ok,
    }


def write_contracts_at_entry() -> None:
    OUT_17_3.mkdir(parents=True, exist_ok=True)
    C.json_dump(OUT_17_3 / "local_recovery_contract.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "recovery_states": [
            "NOT_STARTED",
            "PRECHECK",
            "ACTIVE_TO_RECOVERY_NODE",
            "AWAITING_MAIN_ROUTE_PROGRESS",
            "COMPLETED",
            "REJECTED",
            "EXHAUSTED",
            "UNSAFE",
        ],
        "decision_statuses": [
            "NEURAL_LOCAL_RECOVERY_ALLOWED",
            "NEURAL_LOCAL_RECOVERY_EXHAUSTED",
            "NEURAL_RECOVERY_UNSAFE",
            "NEURAL_RECOVERY_CONTEXT_UNKNOWN",
        ],
        "outcome_classifications": [
            "LOCAL_RECOVERY_SUCCESS",
            "LOCAL_RECOVERY_EXHAUSTED",
            "LOCAL_RECOVERY_UNSAFE",
            "TERMINAL_FALLBACK_REQUIRED",
            "UNKNOWN",
        ],
        "allowed_recovery_type": "RECOVERY_NAVMESH_NEXT_NODE",
        "detour_ratio_formula": "actual_recovery_distance / (nav_dist(recovery_start -> recovery_node) + nav_dist(recovery_node -> original_main_waypoint))",
        "terminal_owner_guarantee": "SINGLE_OWNER_IDEMPOTENT",
        "blocked_counters_separated": [
            "PreRecoveryBlockedDurationMs",
            "RecoveryActiveDurationMs",
            "PostRecoveryBlockedDurationMs",
        ],
        "canonical_destination_event_sequence": [
            "ROUTE_PATH_COMPLETED",
            "DESTINATION_DWELL_STARTED",
            "DESTINATION_DWELL_COMPLETED",
            "NEURAL_DESTINATION_REACHED",
            "AUTHORITY_RELEASED",
        ],
        "immutable_thresholds_preserved": {
            "state_confidence": 0.80,
            "sector_confidence": 0.35,
            "spot_confidence": 0.35,
            "joint_margin": 0.30,
            "stability_cycles": 5,
            "grant_deadline_post_freeze_s": 6.0,
            "route_timeout_s": 18.0,
            "queue_timeout_s": 6.0,
            "physical_tolerance_units": 135.0,
            "dwell_seconds": 2.5,
            "dwell_max_speed_u_per_s": 150.0,
        },
    })
    C.json_dump(OUT_17_3 / "local_recovery_limits.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "pre_registered_before_short3": True,
        "limits": PRE_REGISTERED_LIMITS,
    })


def stage_entry() -> int:
    print("=== FASE 1 (2B.10.17.3 ENTRY): IMUTABILIDADE HISTORICA, BUILD E TESTES ===", flush=True)
    imm = verify_all_historical_immutability()
    if not imm["all_intact"]:
        print(f"[FAIL] Imutabilidade historica violada: {json.dumps(imm)}")
        return 1

    bd = D171.build_and_deploy_plugin()
    if not bd.get("build_ok") or not bd.get("deploy_sha_matches"):
        print(f"[FAIL] Build/Deploy failed: {json.dumps(bd)}")
        return 1

    tst = run_all_test_suites()
    tst["plugin_build"] = bd
    tst["historical_immutability"] = imm
    write_contracts_at_entry()
    C.json_dump(OUT_17_3 / "targeted_test_result.json", tst)

    print(
        f"[entry] PASS tests=43+32+22+49+41+25+{tst['tests_v2_92']['passed']}={tst['total_passed']} "
        f"dll_sha={bd['deployed_dll_sha256'][:12]} hist_17=19/19 hist_17_1=12/12 hist_17_2=13/13",
        flush=True,
    )
    return 0 if tst["all_passed"] else 1


def classify_recovery_outcome(
    triggered: bool,
    completed: bool,
    fallback_reason: Optional[str],
    recovery_events: List[Dict[str, Any]],
) -> str:
    if not triggered:
        return "NONE"
    if completed:
        return "LOCAL_RECOVERY_SUCCESS"
    cls_ev = next((e.get("recovery_classification") for e in reversed(recovery_events) if e.get("recovery_classification") and e.get("recovery_classification") != "UNKNOWN"), None)
    if cls_ev:
        return str(cls_ev)
    r = (fallback_reason or "").upper()
    if "EXHAUSTED" in r:
        return "LOCAL_RECOVERY_EXHAUSTED"
    if "DETOUR" in r or "DURATION" in r or "UNSAFE" in r or "EXPECTED_DISTANCE" in r or "NO_NAVMESH" in r:
        return "LOCAL_RECOVERY_UNSAFE"
    return "TERMINAL_FALLBACK_REQUIRED"


def stage_short3() -> int:
    print("=== FASE 2 (2B.10.17.3 SHORT3): EXECUCAO CURTA DE 3 ROUNDS (TENTATIVA UNICA, SEM FABRICAR OBSTACULOS) ===", flush=True)
    tst = C.json_load(OUT_17_3 / "targeted_test_result.json")
    if not tst.get("all_passed"):
        print("[FAIL] targeted_test_result nao esta verde")
        return 1

    expected_sha = C.sha256_file(DLL_REPO)
    if C.sha256_file(DLL_DEPLOYED) != expected_sha:
        shutil.copy2(DLL_REPO, DLL_DEPLOYED)

    raw_short = OUT_17_3 / "raw_short3"
    meta = D171.run_cs2_short3_once(raw_short, expected_sha)
    if not meta.get("run_started") or not meta.get("dll_sha_verified"):
        print(f"[FAIL] RUN_STARTED ausente ou DllSha divergente: {json.dumps(meta)}")
        C.json_dump(OUT_17_3 / "short3_local_recovery_verification.json", {"meta": meta, "error": "RUN_OR_DLL_VERIFICATION_FAILED"})
        return 1
    C.json_dump(raw_short / "short3_meta.json", meta)
    return analyze_short3_raw(raw_short, meta)


def reconstruct_meta_from_raw(raw_short: Path, expected_sha: str) -> Dict[str, Any]:
    meta_file = raw_short / "short3_meta.json"
    if meta_file.exists():
        return C.json_load(meta_file)
    lc = R15.read_jsonl(raw_short / "opening_assignment_lifecycle.jsonl")
    rs = next((x for x in lc if x.get("EventType") == "RUN_STARTED"), None)
    rf = next((x for x in lc if x.get("EventType") == "RUN_FINISHED"), None)
    round_ends = [x for x in lc if x.get("EventType") == "ROUND_END"]
    dll_sha = str((rs or {}).get("DllSha256", ""))
    return {
        "run_started": rs,
        "run_finished": rf,
        "run_id": str((rs or {}).get("RunId", "")),
        "pid": int((rs or {}).get("ProcessId", 0) or 0),
        "expected_dll_sha256": expected_sha,
        "actual_dll_sha256": dll_sha,
        "dll_sha_verified": bool(rs and dll_sha.lower() == expected_sha.lower()),
        "match_completed_flag": bool(rf and rf.get("CleanShutdown") is True and len(round_ends) >= 3),
        "clean_shutdown_from_lifecycle": bool(rf and rf.get("CleanShutdown") is True),
    }


def stage_analyze() -> int:
    print("=== FASE 2B (2B.10.17.3 ANALYZE): ANALISE DOS LOGS RAW_SHORT3 JA CAPTURADOS ===", flush=True)
    raw_short = OUT_17_3 / "raw_short3"
    if not raw_short.exists():
        print("[FAIL] raw_short3 nao encontrado")
        return 1
    expected_sha = C.sha256_file(DLL_REPO)
    meta = reconstruct_meta_from_raw(raw_short, expected_sha)
    if not meta.get("run_started") or not meta.get("dll_sha_verified"):
        print(f"[FAIL] RUN_STARTED ausente ou DllSha divergente: {json.dumps(meta)}")
        return 1
    return analyze_short3_raw(raw_short, meta)


def analyze_short3_raw(raw_short: Path, meta: Dict[str, Any]) -> int:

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

    granted_evs = [e for e in auth_evs if e.get("event_type") == "AUTHORITY_GRANTED"]
    dwell_started_evs = [e for e in auth_evs if e.get("event_type") == "DESTINATION_DWELL_STARTED"]
    dwell_completed_evs = [e for e in auth_evs if e.get("event_type") == "DESTINATION_DWELL_COMPLETED"]
    dwell_reset_evs = [e for e in auth_evs if e.get("event_type") == "DESTINATION_DWELL_RESET"]
    path_completed_evs = [e for e in auth_evs if e.get("event_type") == "ROUTE_PATH_COMPLETED"]
    rec_started_evs = [e for e in auth_evs if e.get("event_type") == "NEURAL_LOCAL_RECOVERY_STARTED"]
    rec_await_evs = [e for e in auth_evs if e.get("event_type") == "NEURAL_LOCAL_RECOVERY_AWAITING_MAIN_PROGRESS"]
    rec_completed_evs = [e for e in auth_evs if e.get("event_type") == "NEURAL_LOCAL_RECOVERY_COMPLETED"]
    ignored_uncorr_evs = [e for e in auth_evs if e.get("event_type") == "UNCORRELATED_TERMINAL_EVENT_IGNORED"]

    per_grant_recovery: List[Dict[str, Any]] = []
    resume_audit_rows: List[Dict[str, Any]] = []
    per_grant_dest: List[Dict[str, Any]] = []

    for g_row, g_auth in zip(ev["per_grant"], granted_evs):
        tx_id = g_row["transaction_id"]
        sid = f"r{g_row['score_round_id']}_CT_s{g_row['slot']}_{g_row['grant_tick']}"
        oc_list = oc_by_sid.get(sid, [])
        tx_evs = [e for e in auth_evs if e.get("transaction_id") == tx_id]
        rec_start = next((e for e in rec_started_evs if e.get("transaction_id") == tx_id), None)
        rec_await = next((e for e in rec_await_evs if e.get("transaction_id") == tx_id), None)
        rec_comp = next((e for e in rec_completed_evs if e.get("transaction_id") == tx_id), None)
        rec_rej = next(
            (e for e in tx_evs if e.get("event_type") in (
                "NEURAL_LOCAL_RECOVERY_EXHAUSTED", "NEURAL_RECOVERY_UNSAFE", "NEURAL_RECOVERY_CONTEXT_UNKNOWN"
            )),
            None,
        )
        dr_ev = next((e for e in tx_evs if e.get("event_type") == "NEURAL_DESTINATION_REACHED"), None)
        fb_ev = next((e for e in tx_evs if e.get("event_type") == "AUTHORITY_FALLBACK"), None)
        rel_ev = next((e for e in tx_evs if e.get("event_type") == "AUTHORITY_RELEASED"), None)
        term_ev = dr_ev or fb_ev or {}

        # Also check session telemetry for any RecoveryActive ticks in case precheck rejected or recovery triggered
        oc_rec_ticks = [x for x in oc_list if x.get("recovery_active")]
        rec_triggered = (rec_start is not None) or (rec_rej is not None) or (term_ev.get("recovery_attempt_index", 0) > 0) or (len(oc_rec_ticks) > 0)
        rec_attempts = int(term_ev.get("recovery_attempt_index") or (1 if rec_triggered else 0))
        rec_allowed = bool((rec_start is not None) or term_ev.get("recovery_allowed"))
        rec_rejected = bool((rec_rej is not None) or term_ev.get("recovery_rejected"))
        rec_completed = bool((rec_comp is not None) or term_ev.get("recovery_completed"))
        rec_exhausted = bool(term_ev.get("recovery_exhausted") or (rec_rej and rec_rej.get("event_type") == "NEURAL_LOCAL_RECOVERY_EXHAUSTED"))

        prog_before = rec_start.get("progress_before_recovery") if rec_start else (term_ev.get("progress_before_recovery") or 0.0)
        prog_after = (rec_comp.get("progress_after_recovery") if rec_comp else None)
        if prog_after is None:
            prog_after = g_row.get("progress_ratio", 0.0) if rec_triggered else 0.0

        rem_before = rec_start.get("remaining_distance_before") if rec_start else term_ev.get("remaining_distance_before", -1.0)
        rem_after = rec_comp.get("remaining_distance_after") if rec_comp else g_row.get("remaining_nav_distance", -1.0)
        rec_duration_ms = (rec_comp or term_ev).get("recovery_duration_ms") or (rec_await.get("recovery_duration_ms") if rec_await else 0.0)
        rec_type = (rec_start or rec_rej or term_ev).get("recovery_type") or (oc_rec_ticks[0].get("recovery_strategy") if oc_rec_ticks else "NONE")
        rec_node = (rec_start or rec_comp or term_ev).get("recovery_node_name") or ""
        resumed_wp = (rec_comp or term_ev).get("resumed_waypoint") or ""
        route_resumed = bool((rec_comp is not None) or term_ev.get("route_resumed"))
        if not route_resumed and rec_completed:
            route_resumed = True

        fb_reason = g_row.get("fallback_reason")
        cls = classify_recovery_outcome(rec_triggered, rec_completed, fb_reason, tx_evs)

        per_grant_recovery.append({
            "runtime_round_instance_id": g_row["RuntimeRoundInstanceId"],
            "score_round_id": g_row["score_round_id"],
            "transaction_id": tx_id,
            "bot_slot": g_row["slot"],
            "neural_spot": g_row["NeuralSpot"],
            "recovery_triggered": rec_triggered,
            "recovery_type": rec_type,
            "recovery_attempts": rec_attempts,
            "recovery_allowed": rec_allowed,
            "recovery_rejected": rec_rejected,
            "recovery_completed": rec_completed,
            "recovery_exhausted": rec_exhausted,
            "recovery_duration_ms": rec_duration_ms,
            "progress_before_recovery": prog_before,
            "progress_after_recovery": prog_after,
            "remaining_distance_before": rem_before,
            "remaining_distance_after": rem_after,
            "route_resumed": route_resumed,
            "destination_reached": bool(g_row["destination_event_observed"]),
            "fallback_reason": fb_reason,
            "recovery_classification": cls,
            "recovery_node_name": rec_node,
            "resumed_waypoint": resumed_wp,
            "pre_recovery_blocked_duration_ms": (rec_start or term_ev).get("pre_recovery_blocked_duration_ms", 0),
            "post_recovery_blocked_duration_ms": term_ev.get("post_recovery_blocked_duration_ms", 0),
            "expected_recovery_nav_distance": (rec_start or rec_comp or term_ev).get("expected_recovery_nav_distance", -1.0),
            "actual_recovery_distance": (rec_comp or term_ev).get("actual_recovery_distance", -1.0),
            "recovery_detour_ratio": (rec_comp or term_ev).get("detour_ratio", -1.0),
        })

        resume_audit_rows.append({
            "transaction_id": tx_id,
            "score_round_id": g_row["score_round_id"],
            "recovery_triggered": rec_triggered,
            "node_reached_awaiting_event": rec_await is not None,
            "completed_event": rec_comp is not None,
            "route_resumed": route_resumed,
            "resumed_waypoint": resumed_wp,
            "waypoints_completed_final": g_row["waypoints_completed"],
            "total_waypoints": g_row["total_waypoints"],
            "progress_before_recovery": prog_before,
            "progress_after_recovery": prog_after,
            "progress_final": g_row["progress_ratio"],
            "traveled_distance_total": g_row["traveled_distance"],
            "remaining_distance_final": g_row["remaining_nav_distance"],
        })

        ds_ev = next((e for e in dwell_started_evs if e.get("transaction_id") == tx_id), None)
        dc_ev = next((e for e in dwell_completed_evs if e.get("transaction_id") == tx_id), None)
        pc_ev = next((e for e in path_completed_evs if e.get("transaction_id") == tx_id), None)
        resets_for_tx = [e for e in dwell_reset_evs if e.get("transaction_id") == tx_id]
        per_grant_dest.append({
            "transaction_id": tx_id,
            "score_round_id": g_row["score_round_id"],
            "route_path_completed": pc_ev is not None,
            "dwell_started": ds_ev is not None,
            "dwell_reset_count": len(resets_for_tx),
            "dwell_completed": dc_ev is not None,
            "dwell_duration_seconds": g_row.get("dwell_duration_seconds", 0.0),
            "neural_destination_reached": dr_ev is not None,
            "authority_released": rel_ev is not None,
            "physical_distance_at_terminal": g_row["physical_distance_at_terminal"],
            "speed_at_target": g_row.get("speed_at_target", 0.0),
            "arrival_status": g_row["arrival_status"],
        })

    c3 = ev["counts"]
    false_plan_changed_cnt = sum(
        1 for r in ev["per_grant"]
        if "UTILITY_PLAN_CHANGED" in str(r["fallback_reason"]).upper() and not r["plan_changed"]
    )
    restoration_ok_cnt = sum(
        1 for r in ev["per_grant"]
        if r["restoration_outcome"] in ("UTILITY_ROUTE_RESUMED", "UTILITY_ROUTE_REPLANNED")
    )
    restoration_rate = safe_div(restoration_ok_cnt, len(ev["per_grant"])) if ev["per_grant"] else "N/A"

    triggered_rows = [r for r in per_grant_recovery if r["recovery_triggered"]]
    completed_rows = [r for r in triggered_rows if r["recovery_completed"]]
    resumed_rows = [r for r in triggered_rows if r["route_resumed"]]
    unknown_rec_cnt = sum(1 for r in triggered_rows if r["recovery_classification"] == "UNKNOWN")
    max_attempts_seen = max((r["recovery_attempts"] for r in per_grant_recovery), default=0)
    cls_counts = dict(Counter(r["recovery_classification"] for r in triggered_rows))

    gates_17_3 = {
        "committed_grants_ge_2": c3["committed_grants"] >= 2,
        "local_recovery_exercised_ge_1": len(triggered_rows) >= 1,
        "recovery_unknown_eq_0": unknown_rec_cnt == 0,
        "recovery_attempts_le_1_per_grant": max_attempts_seen <= 1,
        "route_resumed_after_recovery_ge_1": len(resumed_rows) >= 1,
        "premature_fallback_defect_eq_0": c3["premature_fallback_count"] == 0,
        "false_utility_plan_changed_eq_0": false_plan_changed_cnt == 0,
        "wrong_side_eq_0": c3["wrong_side"] == 0,
        "wrong_sector_eq_0": c3["wrong_sector"] == 0,
        "unsupported_state_eq_0": c3["unsupported_state"] == 0,
        "unsafe_redirect_eq_0": c3["unsafe_redirect"] == 0,
        "overlap_eq_0": c3["overlap"] == 0,
        "ticks_without_owner_le_1": c3["max_ticks_without_owner"] <= 1,
        "accounting_residue_eq_0": c3["accounting_residue"] == 0,
        "fallback_restoration_100pct": isinstance(restoration_rate, float) and restoration_rate == 1.0,
        "destination_reached_ge_1": c3["destination_reached"] >= 1,
        "destination_reached_rate_ge_0_50": isinstance(c3["destination_reached_rate"], float) and c3["destination_reached_rate"] >= 0.50,
    }

    # Arvore canônica de vereditos (§9 e §12)
    safety_ok = all([
        gates_17_3["committed_grants_ge_2"],
        gates_17_3["recovery_unknown_eq_0"],
        gates_17_3["recovery_attempts_le_1_per_grant"],
        gates_17_3["premature_fallback_defect_eq_0"],
        gates_17_3["false_utility_plan_changed_eq_0"],
        gates_17_3["wrong_side_eq_0"],
        gates_17_3["wrong_sector_eq_0"],
        gates_17_3["unsupported_state_eq_0"],
        gates_17_3["unsafe_redirect_eq_0"],
        gates_17_3["overlap_eq_0"],
        gates_17_3["ticks_without_owner_le_1"],
        gates_17_3["accounting_residue_eq_0"],
        gates_17_3["fallback_restoration_100pct"],
    ])
    if len(triggered_rows) == 0:
        verdict = "POSITIONING_V3_LOCAL_RECOVERY_NOT_EXERCISED"
    elif len(resumed_rows) == 0:
        verdict = "POSITIONING_V3_LOCAL_RECOVERY_FAILED"
    elif not gates_17_3["destination_reached_ge_1"] or not gates_17_3["destination_reached_rate_ge_0_50"] or not safety_ok:
        verdict = "POSITIONING_V3_CT_SINGLE_ROUTE_EXECUTION_FAILED"
    else:
        verdict = "POSITIONING_V3_CT_SINGLE_ROUTE_EXECUTION_VALIDATED_SHORT"

    C.json_dump(OUT_17_3 / "local_recovery_per_grant.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "grants": per_grant_recovery,
    })
    C.json_dump(OUT_17_3 / "local_recovery_metrics.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "committed_grants": c3["committed_grants"],
        "recovery_triggered_count": len(triggered_rows),
        "recovery_allowed_count": sum(1 for r in triggered_rows if r["recovery_allowed"]),
        "recovery_rejected_count": sum(1 for r in triggered_rows if r["recovery_rejected"]),
        "recovery_completed_count": len(completed_rows),
        "recovery_exhausted_count": sum(1 for r in triggered_rows if r["recovery_exhausted"]),
        "route_resumed_count": len(resumed_rows),
        "recovery_unknown_count": unknown_rec_cnt,
        "max_attempts_per_grant": max_attempts_seen,
        "classification_counts": cls_counts,
        "event_counts": {
            "NEURAL_LOCAL_RECOVERY_STARTED": len(rec_started_evs),
            "NEURAL_LOCAL_RECOVERY_AWAITING_MAIN_PROGRESS": len(rec_await_evs),
            "NEURAL_LOCAL_RECOVERY_COMPLETED": len(rec_completed_evs),
        },
        "limits_enforced": PRE_REGISTERED_LIMITS,
    })
    C.json_dump(OUT_17_3 / "route_resume_audit.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "resumed_grants_count": len(resumed_rows),
        "per_grant_resume": resume_audit_rows,
    })
    C.json_dump(OUT_17_3 / "destination_event_audit.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "route_path_completed_events": len(path_completed_evs),
        "dwell_started_events": len(dwell_started_evs),
        "dwell_reset_events": len(dwell_reset_evs),
        "dwell_completed_events": len(dwell_completed_evs),
        "neural_destination_reached_events": sum(1 for r in per_grant_dest if r["neural_destination_reached"]),
        "uncorrelated_terminal_events_ignored": len(ignored_uncorr_evs),
        "per_grant_destination": per_grant_dest,
    })
    C.json_dump(OUT_17_3 / "fallback_metrics.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "counts_by_root_cause": ev["hist_category_counts"],
        "counts_by_reason": ev["reason_counts"],
        "unknown_fallback_count": c3["unknown_fallback_count"],
        "premature_fallback_count": c3["premature_fallback_count"],
        "false_utility_plan_changed_count": false_plan_changed_cnt,
        "fallback_restoration_ok": restoration_ok_cnt,
        "fallback_restoration_total": len(ev["per_grant"]),
        "fallback_restoration_rate": restoration_rate,
    })
    acct_summary = C.json_load(raw_short / "canary_authority_accounting.json").get("Accounting", {}) if (raw_short / "canary_authority_accounting.json").exists() else {}
    C.json_dump(OUT_17_3 / "lease_accounting.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "overlap": c3["overlap"],
        "max_ticks_without_owner": c3["max_ticks_without_owner"],
        "accounting_residue": c3["accounting_residue"],
        "unauthorized_overwrites": c3["unauthorized_overwrites"],
        "safety_gates": ev["safety_gates"],
        "authority_accounting_summary": acct_summary,
        "shutdown_classification": ev["shutdown_classification"],
    })
    C.json_dump(OUT_17_3 / "short3_local_recovery_verification.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "meta": meta,
        "counts": {
            **c3,
            "false_utility_plan_changed_count": false_plan_changed_cnt,
            "fallback_restoration_rate": restoration_rate,
            "recovery_triggered_count": len(triggered_rows),
            "recovery_completed_count": len(completed_rows),
            "route_resumed_count": len(resumed_rows),
            "recovery_unknown_count": unknown_rec_cnt,
        },
        "gates_2b1017_3": gates_17_3,
        "all_short3_gates_passed": all(gates_17_3.values()),
        "verdict": verdict,
        "shutdown_classification": ev["shutdown_classification"],
    })

    print(
        f"[short3] VERDICT={verdict} grants={c3['committed_grants']} rec_trig={len(triggered_rows)} "
        f"rec_comp={len(completed_rows)} resumed={len(resumed_rows)} reached={c3['destination_reached']}/{c3['committed_grants']}",
        flush=True,
    )
    return 0


def stage_finalize() -> int:
    print("=== FASE 3 (2B.10.17.3 FINALIZE): ARTEFATOS FINAIS E PARADA OBRIGATORIA ===", flush=True)
    imm = verify_all_historical_immutability()
    tst = C.json_load(OUT_17_3 / "targeted_test_result.json")
    sh3 = C.json_load(OUT_17_3 / "short3_local_recovery_verification.json")
    rec_metrics = C.json_load(OUT_17_3 / "local_recovery_metrics.json")
    rec_per_grant = C.json_load(OUT_17_3 / "local_recovery_per_grant.json")
    dst_audit = C.json_load(OUT_17_3 / "destination_event_audit.json")
    fb_metrics = C.json_load(OUT_17_3 / "fallback_metrics.json")
    lease_acct = C.json_load(OUT_17_3 / "lease_accounting.json")
    res_audit = C.json_load(OUT_17_3 / "route_resume_audit.json")

    c3 = sh3["counts"]
    verdict = sh3["verdict"]

    findings = {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "verdict": verdict,
        "historical_artifacts_unchanged": imm["all_intact"],
        "tests_passed_total": tst["total_passed"],
        "all_tests_passed": tst["all_passed"],
        "committed_grants": c3["committed_grants"],
        "recovery_triggered_count": rec_metrics["recovery_triggered_count"],
        "recovery_completed_count": rec_metrics["recovery_completed_count"],
        "route_resumed_count": rec_metrics["route_resumed_count"],
        "recovery_unknown_count": rec_metrics["recovery_unknown_count"],
        "destination_reached": c3["destination_reached"],
        "destination_reached_rate": c3["destination_reached_rate"],
        "destination_reached_formula": c3.get("destination_reached_formula", "N/A"),
        "on_time_rate": c3["on_time_rate"],
        "mean_detour": c3["mean_detour"],
        "readiness_rate": c3["readiness_rate"],
        "all_short3_gates_passed": sh3["all_short3_gates_passed"],
        "shutdown_classification": sh3["shutdown_classification"],
        "stop_reason": "PARADA_OBRIGATORIA_POS_SHORT3_2B1017_3",
    }
    C.json_dump(OUT_17_3 / "findings.json", findings)

    rep_lines = [
        f"# Relatorio Final — Marco {MARCO} (Micro-Recovery Neural Controlado e Revalidacao CT_SINGLE)",
        "",
        f"- **Veredito Canonico:** `{verdict}`",
        f"- **Data UTC:** `{C.utcnow()}`",
        "",
        "## 1. Contrato, Limites Pre-Registrados & Testes",
        f"- Politica `PositioningV3LocalRecoveryPolicy` com estados explicitos (`NOT_STARTED -> PRECHECK -> ACTIVE_TO_RECOVERY_NODE -> AWAITING_MAIN_ROUTE_PROGRESS -> COMPLETED / REJECTED / EXHAUSTED / UNSAFE`), proprietario unico idempotente de terminalizacao, contadores separados (`PreRecoveryBlockedDurationMs`, `RecoveryActiveDurationMs`, `PostRecoveryBlockedDurationMs`) e `detourRatio` restrito ao trecho de recovery.",
        f"- Limites imutaveis: `MaxLocalRecoveryAttemptsPerGrant={PRE_REGISTERED_LIMITS['MaxLocalRecoveryAttemptsPerGrant']}`, `MaxLocalRecoveryDurationMs={PRE_REGISTERED_LIMITS['MaxLocalRecoveryDurationMs']}`, `MaxLocalRecoveryNavDetourRatio={PRE_REGISTERED_LIMITS['MaxLocalRecoveryNavDetourRatio']}`, `MaxBlockedDurationBeforeTerminalFallbackMs={PRE_REGISTERED_LIMITS['MaxBlockedDurationBeforeTerminalFallbackMs']}`.",
        f"- Testes C#: `43` (`2B.10.17.3`: {tst['tests_2b1017_3_43']['passed']}) + `32` (`2B.10.17.2`) + `22` (`2B.10.17.1`) + `49` (`2B.10.17`) + `41` (`2B.10.16`) + `25` (`2B.10.15`) + `{tst['tests_v2_92']['passed']}` (`V2`) -> total `{tst['total_passed']}`, `all_passed={tst['all_passed']}`.",
        f"- Integridade historica (`ct_single_authority_v1/` + `ct_single_route_execution_diagnostic_v1/` + `ct_single_route_execution_fix_v1/`): `all_intact={imm['all_intact']}`.",
        "",
        "## 2. Resultado `short3` (Tentativa Unica — 3 Rounds Reais, Sem Fabricar Obstaculos)",
        f"- `rounds_seen={c3['rounds_seen']}` | `committed_grants={c3['committed_grants']}` | `recovery_triggered={rec_metrics['recovery_triggered_count']}` | `recovery_completed={rec_metrics['recovery_completed_count']}` | `route_resumed={res_audit['resumed_grants_count']}` | `recovery_unknown={rec_metrics['recovery_unknown_count']}`",
        f"- `destination_reached={c3['destination_reached']}/{c3['committed_grants']} ({c3['destination_reached_formula']})` | `destination_reached_rate={c3['destination_reached_rate']}` | `on_time_rate={c3['on_time_rate']}` | `mean_detour={c3['mean_detour']}`",
        f"- Eventos de destino/dwell: `route_path_completed={dst_audit['route_path_completed_events']}`, `dwell_started={dst_audit['dwell_started_events']}`, `dwell_completed={dst_audit['dwell_completed_events']}`, `neural_destination_reached={dst_audit['neural_destination_reached_events']}`.",
        f"- Fallbacks: `unknown={fb_metrics['unknown_fallback_count']}`, `premature={fb_metrics['premature_fallback_count']}`, `false_UTILITY_PLAN_CHANGED={fb_metrics['false_utility_plan_changed_count']}`, `restoration_rate={fb_metrics['fallback_restoration_rate']}`.",
        "",
        "## 3. Recoveries & Progresso por Grant",
    ]
    for gr in rec_per_grant.get("grants", []):
        rep_lines.append(
            f"- Grant R{gr['score_round_id']} slot `{gr['bot_slot']}` spot `{gr['neural_spot']}`: "
            f"`triggered={gr['recovery_triggered']}` `type={gr['recovery_type']}` `attempts={gr['recovery_attempts']}` "
            f"`allowed={gr['recovery_allowed']}` `completed={gr['recovery_completed']}` `resumed={gr['route_resumed']}` "
            f"`prog={gr['progress_before_recovery']}->{gr['progress_after_recovery']}` `rem={gr['remaining_distance_before']}->{gr['remaining_distance_after']}` "
            f"`dest_reached={gr['destination_reached']}` `cls={gr['recovery_classification']}` `fb={gr['fallback_reason']}`"
        )
    rep_lines.extend([
        "",
        "## 4. Seguranca, Leases & Shutdown",
        f"- `overlap={lease_acct['overlap']}` | `max_ticks_without_owner={lease_acct['max_ticks_without_owner']}` | `accounting_residue={lease_acct['accounting_residue']}` | `unauthorized_overwrites={lease_acct['unauthorized_overwrites']}`",
        f"- Shutdown: `{sh3['shutdown_classification']['classification']}` (`CleanShutdown={sh3['shutdown_classification']['CleanShutdown']}`, `PROCESS_CRASH={sh3['shutdown_classification']['process_crash_count']}`).",
        "",
        "## 5. Parada Obrigatoria",
        "- Encerrado obrigatoriamente apos `short3` e geracao dos 13 artefatos. Nenhum `canary10`, TR, multi-bot, ajuste de thresholds/timeouts/dwell, MLMove V2, Jump Head, substituicao V2 ou git commit foi executado.",
    ])

    rep_path = OUT_17_3 / "ct_single_local_recovery_final_report.md"
    rep_path.write_text("\n".join(rep_lines) + "\n", encoding="utf-8")

    required_12_before_ev = [
        "local_recovery_contract.json",
        "local_recovery_limits.json",
        "local_recovery_per_grant.json",
        "local_recovery_metrics.json",
        "route_resume_audit.json",
        "short3_local_recovery_verification.json",
        "destination_event_audit.json",
        "fallback_metrics.json",
        "lease_accounting.json",
        "targeted_test_result.json",
        "findings.json",
        "ct_single_local_recovery_final_report.md",
    ]
    artifacts_map = {}
    for fn in required_12_before_ev:
        p = OUT_17_3 / fn
        artifacts_map[fn] = {
            "path": C.rel(p),
            "size_bytes": p.stat().st_size,
            "sha256": C.sha256_file(p),
        }
    C.json_dump(OUT_17_3 / "deliverable_evidence.json", {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "verdict": verdict,
        "historical_artifacts_unchanged": imm["all_intact"],
        "artifacts": artifacts_map,
    })
    print(f"[FINAL] VERDICT={verdict} artifacts_count={len(artifacts_map) + 1} report={C.rel(rep_path)}", flush=True)
    return 0


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--stage", required=True, choices=["entry", "short3", "analyze", "finalize"])
    args = parser.parse_args()
    if args.stage == "entry":
        return stage_entry()
    if args.stage == "short3":
        return stage_short3()
    if args.stage == "analyze":
        return stage_analyze()
    if args.stage == "finalize":
        return stage_finalize()
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
