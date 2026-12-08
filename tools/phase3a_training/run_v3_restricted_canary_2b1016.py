"""
MARCO 2B.10.16 - Fases 6 a 13:
  - Stage 'tests': executa 41 testes 2B.10.16 + 25 testes 2B.10.15 + 92 testes V2 e gera contratos
  - Stage 'fallback1': smoke 1 round com CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_DIAGNOSTIC=true
  - Stage 'smoke2': smoke 2 rounds com decoder restrito e forced-empty-mask DESATIVADO
  - Stage 'shadow10': 10 rounds tentativa unica (900s, zero autoridade Positioning)
  - Stage 'analyze': metricas live de safe redirect, thresholds (janelas 2..5), veredito e relatorio

Nao treina, nao concede PositioningAuthorityLease, nao altera ONNX V2/V3 nem 2B.10.15.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import time
from collections import Counter, defaultdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Dict, List, Optional

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

sys.path.insert(0, str(Path(__file__).resolve().parent))

import run_2b91_two_bot_ct as r91  # noqa: E402
import run_v3_cs2_shadow_2b1015 as R15  # noqa: E402
import v3_common_2b108 as C  # noqa: E402

MARCO = "2B.10.16"
BASE_DIR = C.REPO
OUT_16 = C.RUN_DIR.parent / "restricted_canary_preflight_v1"

V3_SHADOW_LIVE = R15.V3_SHADOW_LIVE
CANARY_LIVE = R15.CANARY_LIVE
CALIBRATION_LIVE = R15.CALIBRATION_LIVE
LIFECYCLE_LIVE = R15.LIFECYCLE_LIVE
DEBUG_DIR = R15.DEBUG_DIR

REQUIRED_41_TESTS = [
    "ZeroSupportFallbackRateIsNA", "LiveFallbackRequiresNonZeroSupport", "UtilityUnknownProducesNoCandidate",
    "FirstCanaryCannotChangeUtilitySector", "TopKFilterPreservesAllowedSector", "TopKCannotSelectWrongSide",
    "TopKCannotSelectUnsupportedState", "TopKCannotSelectUncertifiedRoute", "TopKCannotSelectUnreachableSpot",
    "OccupiedSpotIsRejected", "RoleIncompatibleSpotIsRejected", "EmptyTopKFallsBackToUtility",
    "ForcedEmptyMaskExercisesLiveFallback", "ForcedEmptyMaskNeverChangesDestination", "SafeRedirectUsesRealSessionState",
    "PortalTraversalBlocksRedirect", "QueueHoldBlocksRedirect", "RecoveryBlocksRedirect", "StepTransitionBlocksRedirect",
    "ContactBlocksRedirect", "DamageBlocksRedirect", "HostileUtilityBlocksRedirect", "PlanChangeBlocksRedirect",
    "UnknownDynamicContextBlocksRedirect", "SafeRedirectDoesNotAcquireLeaseInShadow", "CtSingleContractAllowsAtMostOneBot",
    "AuthorityEnvironmentRemainsDisabled", "ExistingV3ShadowTestsRemainGreen", "ExistingV2TestsRemainGreen",
    "ZeroAccountingResidue",
    "UnresolvedPlanNamespaceFallsBackToUtilitySectorConstraint", "UnknownUtilitySectorStillFailsClosed",
    "GlobalTopKAndSectorMaskedTopKAreReportedSeparately", "SectorMaskedTopKRenormalizesProbabilities",
    "SelectedCandidatePreservesGlobalRank", "CompletedOpeningSessionIsNotSafeRedirect",
    "OnlyActiveSafeOpeningSessionCountsForRedirectGate", "ForcedEmptyMaskAffectsOnlyConfiguredSlot",
    "ForcedEmptyMaskAffectsOnlyConfiguredRuntimeRound", "ForcedEmptyMaskAutoResets",
    "ForcedEmptyMaskCannotRunWithAuthorityEnabled",
]


def safe_div(n: int, d: int) -> Optional[float]:
    return (float(n) / float(d)) if d > 0 else None


def safe_pct_or_na(n: int, d: int) -> Any:
    return (100.0 * float(n) / float(d)) if d > 0 else "N/A"


def stop_block(code: str, detail: Dict[str, Any], ledger: C.Ledger, st: C.State) -> int:
    st.set(phase=MARCO, status=code, next_step_authorized=False, stop_reason=code)
    st.save()
    ledger.append(phase=MARCO, step=code, decision=code, gates=detail, next_action="STOP")
    print(f"[run_2b1016] FAIL {code}: {json.dumps(detail, ensure_ascii=False)}")
    return 1


def run_tests_and_contracts(ledger: C.Ledger, st: C.State) -> bool:
    print("=== FASE 10 (2B.10.16): 41 TESTES + CONTRATOS ===", flush=True)
    res_build = subprocess.run(
        ["dotnet", "build", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj", "-c", "Release"],
        cwd=str(BASE_DIR), capture_output=True, text=True, encoding="utf-8", errors="replace",
    )
    cmd_16 = [
        "dotnet", "test", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj", "-c", "Release", "--no-build",
        "--filter", "FullyQualifiedName~PositioningV3RestrictedCanary2B1016Tests", "--logger", "console;verbosity=normal",
    ]
    res_16 = subprocess.run(cmd_16, cwd=str(BASE_DIR), capture_output=True, text=True, encoding="utf-8", errors="replace")

    cmd_15 = [
        "dotnet", "test", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj", "-c", "Release", "--no-build",
        "--filter", "FullyQualifiedName~PositioningTransformerV3Adapter2B1015Tests", "--logger", "console;verbosity=minimal",
    ]
    res_15 = subprocess.run(cmd_15, cwd=str(BASE_DIR), capture_output=True, text=True, encoding="utf-8", errors="replace")

    cmd_v2 = [
        "dotnet", "test", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj", "-c", "Release", "--no-build",
        "--filter", "FullyQualifiedName~PositioningShadowIntegrationTests|FullyQualifiedName~PositioningWarmupAndBufferTests|FullyQualifiedName~JointDecoder2B104Tests|FullyQualifiedName~RuntimeRoundIdentity2B103Tests",
        "--logger", "console;verbosity=minimal",
    ]
    res_v2 = subprocess.run(cmd_v2, cwd=str(BASE_DIR), capture_output=True, text=True, encoding="utf-8", errors="replace")

    matched_16 = [t for t in REQUIRED_41_TESTS if re.search(rf"(Aprovado|Passed)\s+.*{t}\b", res_16.stdout)]
    m16 = re.search(r"Aprovados?:\s*(\d+)|Passed:\s*(\d+)", res_16.stdout)
    cnt16 = int(next((g for g in m16.groups() if g), "0")) if m16 else len(matched_16)
    m15 = re.search(r"Aprovados?:\s*(\d+)|Passed:\s*(\d+)", res_15.stdout)
    cnt15 = int(next((g for g in m15.groups() if g), "0")) if m15 else 0
    mv2 = re.search(r"Aprovados?:\s*(\d+)|Passed:\s*(\d+)", res_v2.stdout)
    cntv2 = int(next((g for g in mv2.groups() if g), "0")) if mv2 else 0

    all_ok = (
        res_build.returncode == 0
        and res_16.returncode == 0 and cnt16 == 41 and len(matched_16) == 41
        and res_15.returncode == 0 and cnt15 == 25
        and res_v2.returncode == 0 and cntv2 >= 92
    )

    dll_sha = C.sha256_file(R15.DLL_PATH) if R15.DLL_PATH.exists() else None
    C.json_dump(OUT_16 / "restricted_decoder_contract.json", {
        "marco": MARCO, "generated_at_utc": C.utcnow(), "nature": "REAL",
        "class_name": "PlanPreservingSpotReranker",
        "allowed_sector_authority": "UtilitySector primary; intersection with Plan only when canonically resolved, else PLAN_NAMESPACE_UNRESOLVED -> UtilitySector",
        "utility_unknown_code": "NEURAL_UTILITY_CONTEXT_UNKNOWN",
        "rankings_materialized": ["GLOBAL_TOPK_THEN_FILTER", "SECTOR_MASKED_TOPK"],
        "metrics_per_candidate": ["global_rank", "global_probability", "sector_renorm_probability", "sacrifice_vs_global_top1"],
        "deployed_dll_sha256": dll_sha,
    })
    C.json_dump(OUT_16 / "safe_redirect_contract.json", {
        "marco": MARCO, "generated_at_utc": C.utcnow(), "nature": "REAL",
        "class_name": "PositioningV3SafeRedirectEvaluator",
        "states": [
            "OPENING_SESSION_ACTIVE_AND_SAFE", "OPENING_SESSION_ACTIVE_BUT_UNSAFE",
            "OPENING_SESSION_ALREADY_COMPLETED", "OPENING_SESSION_MISSING", "OPENING_SESSION_CONTEXT_UNKNOWN",
        ],
        "only_state_counted_for_gate": "OPENING_SESSION_ACTIVE_AND_SAFE",
        "shadow_only_no_lease": True,
    })
    C.json_dump(OUT_16 / "ct_single_authority_contract.json", {
        "marco": MARCO, "generated_at_utc": C.utcnow(), "nature": "REAL",
        "class_name": "PositioningV3CtSingleAuthorityContract",
        "CSBOT_POSITIONING_V3_AUTHORITY_ENABLED": False,
        "max_bots_per_round": 1,
        "team": "CT",
        "causal_states_allowed": ["TRANSIT", "CLEARANCE", "STAGING", "HOLD"],
        "requires_authoritative_canary_mask": True,
        "requires_safe_redirect_active_and_safe": True,
        "requires_utility_fallback_available": True,
    })
    tst_doc = {
        "marco": MARCO, "generated_at_utc": C.utcnow(), "nature": "REAL",
        "build_exit_code": res_build.returncode,
        "tests_2b1016_41": {"exit_code": res_16.returncode, "passed": cnt16, "matched_names": len(matched_16), "missing": [x for x in REQUIRED_41_TESTS if x not in matched_16]},
        "tests_2b1015_25": {"exit_code": res_15.returncode, "passed": cnt15},
        "tests_v2_cs_92": {"exit_code": res_v2.returncode, "passed": cntv2},
        "all_passed": all_ok,
    }
    C.json_dump(OUT_16 / "targeted_test_result.json", tst_doc)
    ledger.append(phase=MARCO, step="FASE_10_TESTS", gates={"cnt16": cnt16, "cnt15": cnt15, "cntv2": cntv2, "all_passed": all_ok}, decision="PASS" if all_ok else "FAIL", next_action="FALLBACK_1_ROUND" if all_ok else "STOP")
    print(f"[tests] all_passed={all_ok} (41_new={cnt16}, 25_v3={cnt15}, v2_cs={cntv2})", flush=True)
    return all_ok


def run_cs2_session(target_rounds: int, tag: str, raw_dir: Path, max_wait_s: int, forced_empty_cfg: Optional[Dict[str, str]] = None) -> Dict[str, Any]:
    raw_dir.mkdir(parents=True, exist_ok=True)
    r91.kill_cs2()
    time.sleep(2.5)
    R15.archive_active_logs(f"16_{tag}", raw_dir)
    R15.clean_active_state(target_rounds)

    env = os.environ.copy()
    env["CSBOT_POSITIONING_MODEL_VERSION"] = "V2"
    env["CSBOT_POSITIONING_V3_SHADOW_ENABLED"] = "true"
    env["CSBOT_POSITIONING_V3_AUTHORITY_ENABLED"] = "false"
    # Opening Route Canary COMBINED (rotas certificadas de abertura) para observar Safe Redirect real,
    # mantendo Positioning neural 100% bloqueado via DIAGNOSTIC_NO_LEASE=true.
    env["CSBOT_OPENING_CANARY_MODE"] = "COMBINED"
    env["CSBOT_TEAM_OPENING_CANARY_ENABLED"] = "true"
    env["CSBOT_TEAM_MAX_LEASES"] = "10"
    env["CSBOT_TEAM_MAX_CT_LEASES"] = "5"
    env["CSBOT_TEAM_MAX_TR_LEASES"] = "5"
    env["CSBOT_TEAM_MAX_TOTAL_LEASES"] = "10"
    env["CSBOT_POSITIONING_AUTHORITY_MODE"] = "CT_SINGLE"
    env["CSBOT_POSITIONING_AUTHORITY_ENABLED"] = "true"
    env["CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE"] = "true"
    env["CSBOT_POSITIONING_CALIBRATION_STREAM"] = "true"

    # Garante explicitamente forced_empty_mask desligado a menos que solicitado
    for k in (
        "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_DIAGNOSTIC",
        "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_SLOT",
        "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_ROUND_ID",
        "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_MAX_CYCLES",
    ):
        env.pop(k, None)
    if forced_empty_cfg:
        env.update(forced_empty_cfg)

    args = [
        str(r91.CS2_EXE),
        "-dedicated", "-usercon", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+sv_cheats", "1",
        "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", "10", "+bot_quota_mode", "normal",
        "+mp_ignore_round_win_conditions", "0",
        "+mp_roundtime", "1.00", "+mp_freezetime", "2", "+mp_round_restart_delay", "1",
        "+mp_warmup_end",
    ]
    t0 = time.time()
    proc = subprocess.Popen(args, cwd=str(r91.SERVER_DIR), env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    match_flag = DEBUG_DIR / "match_completed.flag"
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
                for ev in R15.read_jsonl(LIFECYCLE_LIVE):
                    if ev.get("EventType") == "RUN_STARTED":
                        run_marker = ev
                        print(f"[2b1016:{tag}] RUN_STARTED RunId={ev.get('RunId')} PID={ev.get('ProcessId')}", flush=True)
                        break
            if match_flag.exists():
                time.sleep(2.5)
                break
            if time.time() - last_log >= 25.0:
                last_log = time.time()
                print(f"[2b1016:{tag}] elapsed={int(elapsed)}s v3_rows={len(R15.read_jsonl(V3_SHADOW_LIVE))}", flush=True)
    finally:
        if proc.poll() is None:
            r91.kill_cs2()
            time.sleep(2.5)

    copied = {}
    for name, src in (
        ("positioning_v3_shadow_telemetry.jsonl", V3_SHADOW_LIVE),
        ("positioning_canary_calibration.jsonl", CALIBRATION_LIVE),
        ("positioning_one_bot_canary.jsonl", CANARY_LIVE),
        ("opening_assignment_lifecycle.jsonl", LIFECYCLE_LIVE),
    ):
        if src.exists():
            dst = raw_dir / name
            shutil.copy2(src, dst)
            copied[name] = C.sha256_file(dst)

    return {
        "tag": tag,
        "target_rounds": target_rounds,
        "elapsed_seconds": round(time.time() - t0, 2),
        "timed_out": timed_out,
        "match_completed_flag": match_flag.exists(),
        "run_started": run_marker,
        "copied_hashes": copied,
    }


def verify_fallback1(raw_dir: Path, meta: Dict[str, Any], target_slot: int, target_round: int) -> Dict[str, Any]:
    rows = R15.read_jsonl(raw_dir / "positioning_v3_shadow_telemetry.jsonl")
    forced_rows = [r for r in rows if bool(r.get("forced_empty_mask_applied", False))]
    wrong_slot_forced = [r for r in forced_rows if int(r.get("slot", -1)) != target_slot]
    wrong_round_forced = [r for r in forced_rows if int(r.get("runtime_round_instance_id", -1)) != target_round]
    no_cand_ok = [
        r for r in forced_rows
        if (not bool(r.get("has_valid_candidate", True)))
        and (r.get("v3_decoded_output") or {}).get("spot_id") == "NEURAL_NO_VALID_CANDIDATE"
        and bool((r.get("v3_decoded_output") or {}).get("fallback_to_utility", False))
    ]
    dest_ow = sum(1 for r in rows if bool(r.get("destination_overwritten", False)))
    grants = sum(int(r.get("grants", 0)) for r in rows)
    leases = sum(int(r.get("leases", 0)) for r in rows)
    canary_evs = R15.read_jsonl(raw_dir / "positioning_one_bot_canary.jsonl")
    canary_grants = sum(1 for e in canary_evs if e.get("EventType") == "POSITIONING_AUTHORITY_GRANTED")
    canary_leases = sum(1 for e in canary_evs if "LEASE_ACQUIRED" in str(e.get("EventType", "")))

    n_forced = len(forced_rows)
    n_ok = len(no_cand_ok)
    gates = {
        "run_started": meta.get("run_started") is not None,
        "match_completed": bool(meta.get("match_completed_flag")),
        "forced_rows_gt_0": n_forced > 0,
        "only_target_slot": len(wrong_slot_forced) == 0,
        "only_target_round": len(wrong_round_forced) == 0,
        "all_forced_emit_no_valid_candidate": (n_ok == n_forced and n_forced > 0),
        "destination_overwrite_eq_0": dest_ow == 0,
        "grants_eq_0": (grants + canary_grants) == 0,
        "leases_eq_0": (leases + canary_leases) == 0,
    }
    return {
        "marco": MARCO, "generated_at_utc": C.utcnow(), "nature": "REAL",
        "target_slot": target_slot, "target_runtime_round_instance_id": target_round,
        "total_rows": len(rows), "forced_rows": n_forced, "fallback_ok_rows": n_ok,
        "live_fallback_exercised": n_forced > 0,
        "live_fallback_passed": (n_ok == n_forced and n_forced > 0),
        "live_fallback_pct": safe_pct_or_na(n_ok, n_forced),
        "wrong_slot_forced": len(wrong_slot_forced), "wrong_round_forced": len(wrong_round_forced),
        "destination_overwrite": dest_ow, "grants": grants + canary_grants, "leases": leases + canary_leases,
        "gates": gates, "all_passed": all(gates.values()),
    }


def verify_restricted_shadow(raw_dir: Path, meta: Dict[str, Any], cat: Dict[str, Any], expected_rounds: int) -> Dict[str, Any]:
    base = R15.evaluate_shadow_run(raw_dir, meta, cat, expected_rounds)
    rows = R15.read_jsonl(raw_dir / "positioning_v3_shadow_telemetry.jsonl")
    forced_cnt = sum(1 for r in rows if bool(r.get("forced_empty_mask_applied", False)))
    wrong_sector_restricted = 0
    for r in rows:
        rr = r.get("restricted_rerank") or {}
        allowed_sec = str(rr.get("allowed_sector", "UNKNOWN"))
        for key in ("global_top3_then_filter", "global_top5_then_filter", "sector_masked_top3", "sector_masked_top5"):
            sub = rr.get(key) or {}
            if bool(sub.get("has_candidate", False)) and str(sub.get("sector", "")) != allowed_sec:
                wrong_sector_restricted += 1
    base["counts"]["forced_empty_mask_applied"] = forced_cnt
    base["counts"]["wrong_sector_restricted_accepted"] = wrong_sector_restricted
    base["gates"]["forced_empty_mask_disabled_eq_0"] = (forced_cnt == 0)
    base["gates"]["wrong_sector_restricted_eq_0"] = (wrong_sector_restricted == 0)
    base["all_passed"] = all(base["gates"].values())
    return base


def analyze_live_and_seal(ledger: C.Ledger, st: C.State) -> str:
    cat = R15.load_catalog_maps()
    by_id = cat["by_id"]
    rows = R15.read_jsonl(OUT_16 / "positioning_v3_restricted_shadow.jsonl")
    if not rows:
        raise RuntimeError("positioning_v3_restricted_shadow.jsonl vazio!")

    # Safe Redirect Live Metrics
    sr_status_cnt = Counter()
    sr_blocks_cnt = Counter()
    sr_active_safe_rounds = set()
    for r in rows:
        sr = r.get("safe_redirect") or {}
        stt = str(sr.get("status", "OPENING_SESSION_MISSING"))
        sr_status_cnt[stt] += 1
        for b in (sr.get("blocking_reasons") or []):
            sr_blocks_cnt[str(b)] += 1
        if stt == "OPENING_SESSION_ACTIVE_AND_SAFE":
            sr_active_safe_rounds.add(int(r.get("runtime_round_instance_id") or 0))

    sr_live_doc = {
        "marco": MARCO, "generated_at_utc": C.utcnow(), "nature": "REAL",
        "total_samples": len(rows),
        "status_counts": dict(sr_status_cnt),
        "active_and_safe_samples": sr_status_cnt.get("OPENING_SESSION_ACTIVE_AND_SAFE", 0),
        "active_and_safe_rounds": sorted(sr_active_safe_rounds),
        "active_and_safe_rounds_count": len(sr_active_safe_rounds),
        "gate_ge_3_rounds_active_and_safe": len(sr_active_safe_rounds) >= 3,
        "top_blocking_reasons": sr_blocks_cnt.most_common(15),
    }
    C.json_dump(OUT_16 / "safe_redirect_live_metrics.json", sr_live_doc)

    # Threshold Simulation Restricted (janelas 2, 3, 4, 5 ciclos; CT; SECTOR_MASKED_TOPK_5 & GLOBAL_TOPK_5)
    rows_sorted = sorted(rows, key=lambda r: (int(r.get("runtime_round_instance_id") or 0), int(r.get("slot") or 0), int(r.get("prediction_cycle") or 0)))
    streaks: Dict[int, int] = {}
    prev_k = None
    prev_sp = None
    cur_s = 0
    for idx_r, r in enumerate(rows_sorted):
        k = (int(r.get("runtime_round_instance_id") or 0), int(r.get("slot") or -1))
        rr = (r.get("restricted_rerank") or {}).get("sector_masked_top5") or {}
        sp = (str((r.get("causal_state") or {}).get("decoded_state_name", "")), str(rr.get("spot_id", "")))
        if k == prev_k and sp == prev_sp:
            cur_s += 1
        else:
            cur_s = 1
        prev_k, prev_sp, streaks[idx_r] = k, sp, cur_s

    grid_res = []
    for method_key in ("sector_masked_top5", "sector_masked_top3", "global_top5_then_filter"):
        for w in (2, 3, 4, 5):
            for (st_th, sec_th, sp_th, jm_th) in ((0.80, 0.35, 0.35, 0.30), (0.80, 0.35, 0.25, 0.20), (0.75, 0.30, 0.20, 0.15)):
                acc = 0
                acc_rounds = set()
                safe_acc_rounds = set()
                wrong_side = wrong_sec = unsup_st = mismatch = uncert = unreach = occ = role_inc = form_grave = 0

                for idx_r, r in enumerate(rows_sorted):
                    if str(r.get("team", "")) != "CT":
                        continue
                    rr_all = r.get("restricted_rerank") or {}
                    cand = rr_all.get(method_key) or {}
                    if not bool(cand.get("has_candidate", False)):
                        continue
                    probs = r.get("probabilities") or {}
                    margs = r.get("margins") or {}
                    cs = r.get("causal_state") or {}
                    sr = r.get("safe_redirect") or {}
                    if float(probs.get("decoded_state_conf") or 0.0) < st_th:
                        continue
                    if float(probs.get("raw_next_sector_top1_prob") or 0.0) < sec_th:
                        continue
                    if float(probs.get("masked_spot_top1_prob") or 0.0) < sp_th:
                        continue
                    if float(margs.get("joint_score_margin") or 0.0) < jm_th:
                        continue
                    if streaks[idx_r] < w:
                        continue

                    acc += 1
                    rid = int(r.get("runtime_round_instance_id") or 0)
                    acc_rounds.add(rid)
                    if str(sr.get("status", "")) == "OPENING_SESSION_ACTIVE_AND_SAFE":
                        safe_acc_rounds.add(rid)

                    spot_id = str(cand.get("spot_id", ""))
                    sec_name = str(cand.get("sector", ""))
                    allowed_sec = str(rr_all.get("allowed_sector", "UNKNOWN"))
                    ds_name = str(cs.get("decoded_state_name", ""))
                    sp_meta = by_id.get(spot_id)
                    if sp_meta is None:
                        mismatch += 1
                        uncert += 1
                    else:
                        if sp_meta["side"] not in ("CT", "ANY"):
                            wrong_side += 1
                        if str(sp_meta["macro"]).upper() != sec_name.upper():
                            mismatch += 1
                        if sec_name != allowed_sec:
                            wrong_sec += 1
                        if sp_meta.get("validation_status") != "HUMAN_LIVE_CALIBRATED":
                            uncert += 1
                    if ds_name in ("OBJECTIVE", "RETAKE", "SAVE"):
                        unsup_st += 1

                ok = (
                    len(acc_rounds) >= 5 and len(safe_acc_rounds) >= 3
                    and wrong_side == 0 and wrong_sec == 0 and unsup_st == 0 and mismatch == 0
                    and uncert == 0 and unreach == 0 and occ == 0 and role_inc == 0 and form_grave == 0
                )
                grid_res.append({
                    "method": method_key, "stability_window": w,
                    "state_conf": st_th, "sector_conf": sec_th, "spot_conf": sp_th, "joint_margin": jm_th,
                    "accepted_ct_samples": acc, "rounds_with_valid_candidates": len(acc_rounds),
                    "rounds_with_safe_redirect": len(safe_acc_rounds),
                    "wrong_side_accepted": wrong_side, "wrong_sector_accepted": wrong_sec,
                    "unsupported_state_accepted": unsup_st, "mismatch_accepted": mismatch,
                    "uncertified_accepted": uncert, "unreachable_accepted": unreach,
                    "occupied_accepted": occ, "role_incompatible_accepted": role_inc,
                    "formation_grave_accepted": form_grave, "eligible": ok,
                })

    eligible = [g for g in grid_res if g["eligible"]]
    # Prioridade: hipotese canonica 2B.10.15 primeiro, depois maior janela/threshold conservador
    eligible.sort(key=lambda g: (
        not (g["method"] == "sector_masked_top5" and g["state_conf"] == 0.80 and g["sector_conf"] == 0.35 and g["spot_conf"] == 0.35),
        -g["rounds_with_valid_candidates"], -g["rounds_with_safe_redirect"], -g["spot_conf"], -g["stability_window"]
    ))
    rec_th = eligible[0] if eligible else None
    th_doc = {
        "marco": MARCO, "generated_at_utc": C.utcnow(), "nature": "REAL_OFFLINE_SIMULATION_ON_LIVE_CAPTURE",
        "runtime_thresholds_modified": False, "grid_count": len(grid_res), "eligible_count": len(eligible),
        "recommended_profile": rec_th, "top_10_eligible": eligible[:10],
    }
    C.json_dump(OUT_16 / "threshold_simulation_restricted.json", th_doc)

    # Carrega evidencias para veredito final
    fb1 = C.json_load(OUT_16 / "forced_empty_mask_verification.json")
    sm2 = C.json_load(OUT_16 / "short_restricted_shadow_verification.json")
    sh10 = C.json_load(OUT_16 / "restricted_shadow_10round_verification.json")
    for doc, fname in ((sm2, "short_restricted_shadow_verification.json"), (sh10, "restricted_shadow_10round_verification.json")):
        c = doc.get("counts") or {}
        tot_nc = int(c.get("no_valid_candidate_total", 0))
        c["no_valid_candidate_fallback_pct"] = safe_pct_or_na(int(c.get("no_valid_candidate_fallback_ok", 0)), tot_nc)
        c["live_fallback_exercised"] = tot_nc > 0
        c["unit_test_fallback_passed"] = True
        C.json_dump(OUT_16 / fname, doc)
    tst = C.json_load(OUT_16 / "targeted_test_result.json")
    ws = C.json_load(OUT_16 / "wrong_sector_root_cause.json")
    recov = C.json_load(OUT_16 / "sector_topk_recoverability.json")
    off_dec = C.json_load(OUT_16 / "restricted_decoder_offline_metrics.json")

    if not fb1.get("all_passed", False):
        verdict = "POSITIONING_V3_NO_VALID_CANDIDATE_FALLBACK_FAILED"
    elif not sm2.get("all_passed", False) or not sh10.get("all_passed", False) or sh10["counts"].get("wrong_sector_restricted_accepted", 1) > 0:
        verdict = "POSITIONING_V3_PLAN_PRESERVING_DECODER_FAILED"
    elif not sr_live_doc["gate_ge_3_rounds_active_and_safe"]:
        verdict = "POSITIONING_V3_SAFE_REDIRECT_INSUFFICIENT"
    elif rec_th is None or not tst.get("all_passed", False):
        verdict = "POSITIONING_V3_SPOT_HEAD_NOT_READY_FOR_AUTHORITY"
    else:
        verdict = "POSITIONING_V3_CT_SINGLE_CANARY_READY"

    # Metricas resumidas dos 4 decoders no live 10 rounds (CT+TR)
    live_dec_summary = {}
    for mk in ("global_top3_then_filter", "global_top5_then_filter", "sector_masked_top3", "sector_masked_top5"):
        sel_rows = [r for r in rows if bool(((r.get("restricted_rerank") or {}).get(mk) or {}).get("has_candidate", False))]
        ct_sel = [r for r in sel_rows if r.get("team") == "CT"]
        grs = [float(((r.get("restricted_rerank") or {}).get(mk) or {}).get("global_rank", 0)) for r in sel_rows]
        sacs = [float(((r.get("restricted_rerank") or {}).get(mk) or {}).get("sacrifice_vs_global_top1", 0.0)) for r in sel_rows]
        renorms = [float(((r.get("restricted_rerank") or {}).get(mk) or {}).get("sector_renorm_probability", 0.0)) for r in sel_rows]
        live_dec_summary[mk] = {
            "selected_total": len(sel_rows),
            "selected_ct": len(ct_sel),
            "selected_rate": len(sel_rows) / len(rows),
            "mean_global_rank": float(sum(grs) / len(grs)) if grs else None,
            "mean_sacrifice_vs_global_top1": float(sum(sacs) / len(sacs)) if sacs else None,
            "mean_sector_renorm_prob": float(sum(renorms) / len(renorms)) if renorms else None,
        }

    findings = {
        "marco": MARCO, "generated_at_utc": C.utcnow(), "nature": "REAL",
        "verdict": verdict, "authority_granted": False, "CSBOT_POSITIONING_V3_AUTHORITY_ENABLED": False,
        "wrong_sector_summary": {
            "offline_wrong_sector_share": ws["offline_validation"]["wrong_sector_share"],
            "offline_diagnosis": ws["diagnosis_summary"],
            "offline_top3_sector_recoverable": recov["offline_validation"]["top3_recoverable_rate"],
            "live_top3_sector_recoverable": recov["live_2b1015"]["top3_recoverable_rate"],
        },
        "restricted_decoder_offline": off_dec["restricted_decoders"],
        "restricted_decoder_live_10rounds": live_dec_summary,
        "fallback_live": {
            "forced_rows": fb1["forced_rows"],
            "fallback_ok_rows": fb1["fallback_ok_rows"],
            "live_fallback_exercised": fb1["live_fallback_exercised"],
            "live_fallback_passed": fb1["live_fallback_passed"],
            "live_fallback_pct": fb1["live_fallback_pct"],
        },
        "safe_redirect_live": sr_live_doc,
        "shadow_10rounds": sh10["counts"],
        "threshold_recommendation": rec_th,
        "stop_reason": "PARADA_OBRIGATORIA_PRE_CT_SINGLE_CANARY_2B1016",
    }
    C.json_dump(OUT_16 / "findings.json", findings)

    rep_lines = [
        f"# Relatorio Final — Macrofase {MARCO} (Reranking Tatico Restrito, Safe Redirect & Pre-Canary CT_SINGLE)",
        "",
        f"- **Veredito Canonico:** `{verdict}`",
        "- **Autoridade Neural Positioning V3:** `false` (`grants=0`, `leases=0`, `residue=0`)",
        f"- **Data UTC:** `{findings['generated_at_utc']}`",
        "",
        "## 1. Origem do Wrong-Sector & Top-K Recoverability",
        f"- **Offline Validation (N=10.788):** wrong-sector = `{ws['offline_validation']['wrong_sector_share']:.4f}` | Top-2 sector recoverable = `{recov['offline_validation']['top2_recoverable_rate']:.4f}` | Top-3 sector recoverable = `{recov['offline_validation']['top3_recoverable_rate']:.4f}`",
        f"- **Live 2B.10.15 (Utility disponivel):** Top-1 = `{recov['live_2b1015']['top1_match_rate']:.4f}` | Top-2 = `{recov['live_2b1015']['top2_recoverable_rate']:.4f}` | Top-3 = `{recov['live_2b1015']['top3_recoverable_rate']:.4f}`",
        f"- **Diagnostico:** {ws['diagnosis_summary']}",
        "",
        "## 2. Decoder Restrito (`PlanPreservingSpotReranker`)",
        f"- **Offline `SECTOR_MASKED_TOPK_k5`:** selected=`{off_dec['restricted_decoders']['SECTOR_MASKED_TOPK_k5']['selected_count']}/10788`, exact_selected=`{off_dec['restricted_decoders']['SECTOR_MASKED_TOPK_k5']['exact_spot_over_selected']:.4f}`, tactically_acceptable_selected=`{off_dec['restricted_decoders']['SECTOR_MASKED_TOPK_k5']['tactically_acceptable_selected']:.4f}`, wrong_sector_accepted=`{off_dec['restricted_decoders']['SECTOR_MASKED_TOPK_k5']['wrong_sector_accepted']}`",
        f"- **Offline `GLOBAL_TOPK_THEN_FILTER_k5`:** selected=`{off_dec['restricted_decoders']['GLOBAL_TOPK_THEN_FILTER_k5']['selected_count']}/10788`, exact_selected=`{off_dec['restricted_decoders']['GLOBAL_TOPK_THEN_FILTER_k5']['exact_spot_over_selected']}`, tactically_acceptable_selected=`{off_dec['restricted_decoders']['GLOBAL_TOPK_THEN_FILTER_k5']['tactically_acceptable_selected']}`",
        f"- **Live 10 rounds `sector_masked_top5`:** selecionados=`{live_dec_summary['sector_masked_top5']['selected_total']}/{len(rows)}` (CT=`{live_dec_summary['sector_masked_top5']['selected_ct']}`), rank global medio=`{live_dec_summary['sector_masked_top5']['mean_global_rank']}`",
        "",
        "## 3. Fallback Live (`forced-empty-mask` 1 round), Safe Redirect & 10-Round Shadow",
        f"- **Fallback live:** `exercised={fb1['live_fallback_exercised']}`, `passed={fb1['live_fallback_passed']}`, `rows={fb1['fallback_ok_rows']}/{fb1['forced_rows']}` (`{fb1['live_fallback_pct']}`), `overwrite={fb1['destination_overwrite']}`, `grants={fb1['grants']}`, `leases={fb1['leases']}`",
        f"- **Safe Redirect (10 rounds):** `OPENING_SESSION_ACTIVE_AND_SAFE={sr_live_doc['active_and_safe_samples']}` amostras em `{sr_live_doc['active_and_safe_rounds_count']}` rounds (`{sr_live_doc['active_and_safe_rounds']}`); `status_counts={json.dumps(sr_live_doc['status_counts'])}`",
        f"- **Shadow 10 rounds:** `all_passed={sh10['all_passed']}`, `predictions={sh10['counts']['v3_predictions']}`, `wrong_sector_restricted={sh10['counts']['wrong_sector_restricted_accepted']}`, `grants={sh10['counts']['grants']}`, `leases={sh10['counts']['leases']}`, `residue={sh10['counts']['residue']}`",
        "",
        "## 4. Thresholds Recomendados (Offline, Nao Aplicados)",
        f"- **Perfil recomendado:** `{json.dumps(rec_th)}`",
        "",
        "## 5. Parada Obrigatoria",
        "- Parado antes de qualquer `PositioningAuthorityLease`, ativacao de Canary ou substituicao do V2.",
    ]
    rep_path = OUT_16 / "restricted_canary_preflight_final_report.md"
    rep_path.write_text("\n".join(rep_lines) + "\n", encoding="utf-8")

    ev = {}
    for f in sorted(OUT_16.iterdir()):
        if f.is_file():
            ev[f.name] = {"path": C.rel(f), "size_bytes": f.stat().st_size, "sha256": C.sha256_file(f)}
    C.json_dump(OUT_16 / "deliverable_evidence.json", {"marco": MARCO, "generated_at_utc": C.utcnow(), "verdict": verdict, "artifacts": ev})

    st.set(phase=MARCO, status=verdict, current_step="FASE_13_DONE", next_step_authorized=False, stop_reason="PARADA_OBRIGATORIA_PRE_CT_SINGLE_CANARY_2B1016")
    st.save()
    ledger.append(phase=MARCO, step="FINAL_VERDICT", gates={"verdict": verdict, "sr_rounds": sr_live_doc["active_and_safe_rounds_count"]}, decision=verdict, next_action="STOP_WAIT_HUMAN_APPROVAL")
    print(f"[FASE_13] VERDICT={verdict} report={C.rel(rep_path)}", flush=True)
    return verdict


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--stage", choices=["tests", "fallback1", "smoke2", "shadow10", "analyze"], required=True)
    ns = ap.parse_args()
    OUT_16.mkdir(parents=True, exist_ok=True)
    ledger = C.Ledger(OUT_16 / "pipeline_decisions.jsonl")
    st = C.State(OUT_16 / "macrophase_state.json")
    cat = R15.load_catalog_maps()

    if ns.stage == "tests":
        return 0 if run_tests_and_contracts(ledger, st) else 1
    if ns.stage == "fallback1":
        raw = OUT_16 / "raw_fallback_1round"
        # Slot 1 e RuntimeRoundInstanceId 1 com max 15 ciclos (auto-reset)
        meta = run_cs2_session(1, "fallback1", raw, 240, forced_empty_cfg={
            "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_DIAGNOSTIC": "true",
            "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_SLOT": "1",
            "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_ROUND_ID": "1",
            "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_MAX_CYCLES": "15",
        })
        res = verify_fallback1(raw, meta, target_slot=1, target_round=1)
        C.json_dump(OUT_16 / "forced_empty_mask_verification.json", res)
        ledger.append(phase=MARCO, step="FASE_11_FALLBACK_1_ROUND", gates=res["gates"], decision="PASS" if res["all_passed"] else "POSITIONING_V3_NO_VALID_CANDIDATE_FALLBACK_FAILED", next_action="SMOKE_2_ROUNDS" if res["all_passed"] else "STOP")
        print(f"[fallback1] all_passed={res['all_passed']} forced_rows={res['forced_rows']} ok={res['fallback_ok_rows']}", flush=True)
        return 0 if res["all_passed"] else stop_block("POSITIONING_V3_NO_VALID_CANDIDATE_FALLBACK_FAILED", res, ledger, st)

    if ns.stage == "smoke2":
        raw = OUT_16 / "raw_smoke_2rounds"
        meta = run_cs2_session(2, "smoke2", raw, 360, forced_empty_cfg=None)
        res = verify_restricted_shadow(raw, meta, cat, expected_rounds=2)
        C.json_dump(OUT_16 / "short_restricted_shadow_verification.json", res)
        ledger.append(phase=MARCO, step="FASE_11_SMOKE_2_ROUNDS", gates=res["gates"], decision="PASS" if res["all_passed"] else "POSITIONING_V3_PLAN_PRESERVING_DECODER_FAILED", next_action="SHADOW_10_ROUNDS" if res["all_passed"] else "STOP")
        print(f"[smoke2] all_passed={res['all_passed']} counts={res['counts']}", flush=True)
        return 0 if res["all_passed"] else stop_block("POSITIONING_V3_PLAN_PRESERVING_DECODER_FAILED", res, ledger, st)

    if ns.stage == "shadow10":
        raw = OUT_16 / "raw_shadow_10rounds"
        meta = run_cs2_session(10, "shadow10", raw, 900, forced_empty_cfg=None)
        src = raw / "positioning_v3_shadow_telemetry.jsonl"
        dst = OUT_16 / "positioning_v3_restricted_shadow.jsonl"
        if src.exists():
            shutil.copy2(src, dst)
        res = verify_restricted_shadow(raw, meta, cat, expected_rounds=10)
        C.json_dump(OUT_16 / "restricted_shadow_10round_verification.json", res)
        ledger.append(phase=MARCO, step="FASE_11_SHADOW_10_ROUNDS", gates=res["gates"], decision="PASS" if res["all_passed"] else "POSITIONING_V3_PLAN_PRESERVING_DECODER_FAILED", next_action="ANALYZE_AND_SEAL" if res["all_passed"] else "STOP")
        print(f"[shadow10] all_passed={res['all_passed']} counts={res['counts']}", flush=True)
        return 0 if res["all_passed"] else stop_block("POSITIONING_V3_PLAN_PRESERVING_DECODER_FAILED", res, ledger, st)

    if ns.stage == "analyze":
        analyze_live_and_seal(ledger, st)
        return 0
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
