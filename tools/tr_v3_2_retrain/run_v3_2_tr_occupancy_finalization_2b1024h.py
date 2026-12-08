"""Macrofase 2B.10.24H — Preflight curto e Canary60 única TR_SINGLE com denominador prospectivo."""

from __future__ import annotations

import argparse
import json
import shutil
import subprocess
import time
from collections import Counter, defaultdict
from pathlib import Path
from typing import Any

from tools.tr_v3_1_retrain import REPO_ROOT, json_load, sha256_file, write_json_atomic
from tools.tr_v3_2_dataset import count_active_cs2_processes, utc_now_iso
from tools.tr_v3_2_retrain.audit_tr_occupancy_2b1024h import audit_case
from tools.tr_v3_2_retrain.run_v3_2_tr_a_ramp_resolution_2b1024g import (
    _audit_a_ramp_and_area743_from_logs,
    _build_capture_env,
)
from tools.tr_v3_2_retrain.run_v3_2_tr_extended_canary60_2b1024c import (
    CANARY60_TARGET_ROUNDS,
    MAX_WAIT_60_S,
    MAXROUNDS_CVAR_60,
    audit_locomotion_stalls_and_failures,
    audit_shadow_authority_parity,
    compute_longest_gap_without_grant,
    _launch_cs2_60_args,
    _ratio_fmt,
    _ratio_obj,
    _rel,
)
from tools.tr_v3_2_retrain.run_v3_2_tr_single_canary_2b1024 import (
    EXPECTED_CT_ONNX_SHA256,
    EXPECTED_V32_DATA_SHA256,
    EXPECTED_V32_ONNX_SHA256,
    REPO_DLL_PATH,
    SERVER_CT_ONNX,
    SERVER_DLL_PATH,
    SERVER_V32_DATA,
    SERVER_V32_ONNX,
    _m19,
    _m19_1,
    _verify_console_binding,
)
from tools.tr_v3_2_retrain.shadow_and_finalize_v32 import _read_jsonl

MARCO = "2B.10.24H"
OUT_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "tr_single_occupancy_finalization_2b1024h_v1"
)
RAW_PREFLIGHT = OUT_DIR / "raw_preflight"
RAW_CANARY60 = OUT_DIR / "raw_canary60"
MAP_PROFILE = REPO_ROOT / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json"

EXPECTED_DLL_2B1024H_SHA256 = sha256_file(REPO_DLL_PATH)

VERDICT_APPROVED = "POSITIONING_V3_TR_SINGLE_CANARY_APPROVED_FOR_MULTIBOT_PREFLIGHT"
VERDICT_SAMPLE_INSUFFICIENT = "POSITIONING_V3_TR_OCCUPANCY_VALID_BUT_SAMPLE_INSUFFICIENT"
VERDICT_OCCUPANCY_FAILED = "POSITIONING_V3_TR_OCCUPANCY_REPAIR_FAILED"
VERDICT_CONTROLLABLE_FAILED = "POSITIONING_V3_TR_CONTROLLABLE_EXECUTION_FAILED"
VERDICT_INCONCLUSIVE = "POSITIONING_V3_TR_OCCUPANCY_AUDIT_INCONCLUSIVE"

ALLOWED_CAUSAL_EXCLUSIONS = frozenset({
    "CONTACT_INTERRUPTION",
    "DAMAGE_INTERRUPTION",
    "TR_PLANT_INTENT_ACTIVE",
    "TR_BOMB_DROPPED_RESPONSIBILITY",
    "OBJECTIVE_REVISION",
    "C4_REVISION",
})


def _verify_frozen_binaries() -> dict[str, Any]:
    checks = {
        "repo_dll_sha256": sha256_file(REPO_DLL_PATH),
        "server_dll_sha256": sha256_file(SERVER_DLL_PATH),
        "expected_dll_sha256": EXPECTED_DLL_2B1024H_SHA256,
        "dll_match": sha256_file(REPO_DLL_PATH) == sha256_file(SERVER_DLL_PATH),
        "server_v32_onnx_sha256": sha256_file(SERVER_V32_ONNX),
        "expected_v32_onnx_sha256": EXPECTED_V32_ONNX_SHA256,
        "v32_onnx_match": sha256_file(SERVER_V32_ONNX) == EXPECTED_V32_ONNX_SHA256,
        "server_v32_data_sha256": sha256_file(SERVER_V32_DATA),
        "expected_v32_data_sha256": EXPECTED_V32_DATA_SHA256,
        "v32_data_match": sha256_file(SERVER_V32_DATA) == EXPECTED_V32_DATA_SHA256,
        "server_ct_onnx_sha256": sha256_file(SERVER_CT_ONNX),
        "expected_ct_onnx_sha256": EXPECTED_CT_ONNX_SHA256,
        "ct_onnx_match": sha256_file(SERVER_CT_ONNX) == EXPECTED_CT_ONNX_SHA256,
    }
    if not (checks["dll_match"] and checks["v32_onnx_match"] and checks["v32_data_match"] and checks["ct_onnx_match"]):
        raise RuntimeError(f"Binarios/modelos divergentes do estado congelado: {checks}")
    return checks


def _launch_and_capture(
    tag: str,
    raw_dir: Path,
    target_rounds: int,
    maxrounds_cvar: int,
    max_wait_s: int,
    stop_after_heartbeat: bool = False,
) -> dict[str, Any]:
    env, m19, r91, R15, D171 = _build_capture_env()
    b6 = m19.r6()

    raw_dir.mkdir(parents=True, exist_ok=True)
    r91.kill_cs2()
    time.sleep(2.0)
    if count_active_cs2_processes() != 0:
        raise RuntimeError("cs2.exe ainda ativo antes do inicio!")

    R15.archive_active_logs(tag, raw_dir)
    b6._unlink_all_live_telemetry(r91, R15, D171)

    tr_auth_live = Path(r91.PLUGIN_LOGS) / m19.TR_AUTH_FILENAME
    tr_shadow_live = Path(r91.PLUGIN_LOGS) / m19.TR_SHADOW_FILENAME
    for extra in (tr_auth_live, tr_shadow_live):
        if extra.exists():
            extra.unlink()
    csgo_console_log = Path(r91.SERVER_DIR) / "game" / "csgo" / "console.log"
    if csgo_console_log.exists():
        try:
            csgo_console_log.unlink()
        except Exception:
            pass

    R15.clean_active_state(target_rounds)
    args = _launch_cs2_60_args(r91)
    for i in range(len(args) - 1):
        if args[i] == "+mp_maxrounds":
            args[i + 1] = str(maxrounds_cvar)

    stdout_log = raw_dir / "cs2_stdout.log"
    t0 = time.time()
    timed_out = False
    run_marker = None
    match_flag = Path(R15.DEBUG_DIR) / "match_completed.flag"
    last_log = 0.0

    with open(stdout_log, "w", encoding="utf-8", errors="replace") as log_fh:
        proc = subprocess.Popen(args, cwd=str(r91.SERVER_DIR), env=env, stdout=log_fh, stderr=subprocess.STDOUT)
        try:
            while True:
                elapsed = time.time() - t0
                if proc.poll() is not None and not match_flag.exists():
                    time.sleep(1.5)
                    break
                if elapsed >= max_wait_s:
                    timed_out = not match_flag.exists()
                    break
                time.sleep(2.0)

                if run_marker is None:
                    for ev in m19.read_jsonl(R15.LIFECYCLE_LIVE):
                        if ev.get("EventType") == "RUN_STARTED":
                            run_marker = ev
                            print(
                                f"[{MARCO}:{tag}] RUN_STARTED RunId={ev.get('RunId')} PID={ev.get('ProcessId')} "
                                f"DllSha={str(ev.get('DllSha256', ''))[:12]}",
                                flush=True,
                            )
                            break

                if stop_after_heartbeat and run_marker is not None:
                    sh_rows = _read_jsonl(tr_shadow_live)
                    life_rows = _read_jsonl(Path(R15.LIFECYCLE_LIVE))
                    rounds_obs = sorted({int(r.get("runtime_round_instance_id") or 0) for r in sh_rows if (r.get("runtime_round_instance_id") or 0) > 0})
                    if len(rounds_obs) >= 2 and len(life_rows) >= 2:
                        print(
                            f"[{MARCO}:{tag}] Preflight heartbeat OK em {int(elapsed)}s (rounds={len(rounds_obs)}, shadow_rows={len(sh_rows)})",
                            flush=True,
                        )
                        time.sleep(1.5)
                        break

                if match_flag.exists():
                    time.sleep(3.0)
                    break

                if time.time() - last_log >= 30.0:
                    last_log = time.time()
                    tr_evs = m19.read_jsonl(tr_auth_live)
                    sh_evs = m19.read_jsonl(tr_shadow_live)
                    grants = sum(1 for e in tr_evs if e.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED")
                    reached = sum(1 for e in tr_evs if e.get("event_type") == "TR_DESTINATION_REACHED")
                    fb = sum(1 for e in tr_evs if e.get("event_type") == "TR_AUTHORITY_FALLBACK")
                    rds = sorted({int(r.get("runtime_round_instance_id") or 0) for r in sh_evs if (r.get("runtime_round_instance_id") or 0) > 0})
                    print(
                        f"[{MARCO}:{tag}] elapsed={int(elapsed)}s rounds={len(rds)}/{target_rounds} "
                        f"grants={grants} reached={reached} fallbacks={fb}",
                        flush=True,
                    )
        finally:
            r91.kill_cs2()
            time.sleep(2.5)

    copied: dict[str, str] = {}
    streams = {
        m19.TR_AUTH_FILENAME: tr_auth_live,
        m19.TR_SHADOW_FILENAME: tr_shadow_live,
        m19.CT_AUTH_FILENAME: Path(D171.V3_AUTH_LIVE),
        "positioning_v3_shadow_telemetry.jsonl": Path(R15.V3_SHADOW_LIVE),
        "opening_canary_telemetry.jsonl": Path(r91.CANARY_JSONL),
        "opening_assignment_lifecycle.jsonl": Path(R15.LIFECYCLE_LIVE),
        "canary_authority_ticks.jsonl": Path(r91.AUTH_TICKS_JSONL),
        "canary_authority_accounting.json": Path(r91.AUTH_ACCT_JSON),
        "opening_canary_transition_events.json": Path(r91.PLUGIN_LOGS) / "opening_canary_transition_events.json",
        "console.log": csgo_console_log,
    }
    for name, src in streams.items():
        if src.exists():
            dst = raw_dir / name
            shutil.copy2(src, dst)
            copied[name] = sha256_file(dst)
    if stdout_log.exists():
        copied["cs2_stdout.log"] = sha256_file(stdout_log)

    return {
        "tag": tag,
        "target_rounds": target_rounds,
        "elapsed_seconds": round(time.time() - t0, 2),
        "timed_out": timed_out,
        "match_completed_flag": match_flag.exists(),
        "run_started": run_marker,
        "run_id": (run_marker or {}).get("RunId"),
        "run_dll_sha256": (run_marker or {}).get("DllSha256"),
        "expected_dll_sha256": EXPECTED_DLL_2B1024H_SHA256,
        "cs2_active_after": count_active_cs2_processes(),
        "copied_hashes": copied,
    }


def run_preflight() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    bins = _verify_frozen_binaries()
    meta = _launch_and_capture(
        tag="preflight_2b1024h",
        raw_dir=RAW_PREFLIGHT,
        target_rounds=3,
        maxrounds_cvar=4,
        max_wait_s=240,
        stop_after_heartbeat=True,
    )
    console_bind = _verify_console_binding(RAW_PREFLIGHT)

    log_txt = ""
    for fn in ("cs2_stdout.log", "console.log"):
        fp = RAW_PREFLIGHT / fn
        if fp.exists():
            log_txt += "\n" + fp.read_text(encoding="utf-8", errors="replace")

    fatal_errs = [
        line.strip()
        for line in log_txt.splitlines()
        if any(tok in line for tok in ("Unhandled exception", "Fatal error", "Exception while loading plugin", "OnnxRuntimeException"))
    ]
    run_dll = str(meta.get("run_dll_sha256") or "").lower()
    sh_rows = _read_jsonl(RAW_PREFLIGHT / "positioning_v3_tr_shadow_telemetry.jsonl")

    passed = (
        bins["dll_match"]
        and run_dll == EXPECTED_DLL_2B1024H_SHA256
        and bool(console_bind["verified"])
        and len(sh_rows) > 0
        and len(fatal_errs) == 0
        and int(meta.get("cs2_active_after") or 0) == 0
    )

    doc = {
        "schema_version": "preflight_2b1024h_v1",
        "macrophase": MARCO,
        "generated_at_utc": utc_now_iso(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "passed": passed,
        "binaries": bins,
        "console_binding": console_bind,
        "run_started": meta.get("run_started"),
        "shadow_rows_observed": len(sh_rows),
        "fatal_init_errors": fatal_errs,
        "cs2_active_after": meta.get("cs2_active_after"),
        "raw_files_sha256": meta.get("copied_hashes"),
    }
    write_json_atomic(OUT_DIR / "preflight_2b1024h.json", doc)
    print(
        f"[{MARCO}][PREFLIGHT] passed={passed} dll_ok={run_dll == EXPECTED_DLL_2B1024H_SHA256} "
        f"bind_ok={console_bind['verified']} shadow_rows={len(sh_rows)} fatal_errs={len(fatal_errs)} cs2_after={meta.get('cs2_active_after')}",
        flush=True,
    )
    return 0 if passed else 1


def _audit_prospective_exclusions_and_occupancy(raw_dir: Path, grants_detail: list[dict[str, Any]]) -> dict[str, Any]:
    m19 = _m19()
    auth_rows = _read_jsonl(raw_dir / m19.TR_AUTH_FILENAME)
    shadow_rows = _read_jsonl(raw_dir / m19.TR_SHADOW_FILENAME)
    tel_rows = _read_jsonl(raw_dir / "opening_canary_telemetry.jsonl")
    tick_rows = _read_jsonl(raw_dir / "canary_authority_ticks.jsonl")

    spots_by_id = {
        str(s["id"]): (float(s["x"]), float(s["y"]), float(s["z"]))
        for s in json_load(MAP_PROFILE).get("spots", [])
    }

    exclusions: list[dict[str, Any]] = []
    spot_occupied_audits: list[dict[str, Any]] = []
    controllable_grants = []
    valid_causal_count = 0
    valid_causal_restored = 0
    invalid_exclusion_attempts = 0
    false_spot_occupied_count = 0

    for g in grants_detail:
        rid = int(g.get("runtime_round_instance_id") or 0)
        slot = int(g.get("bot_slot") or -1)
        spot_id = str(g.get("neural_spot") or "")
        r_auth = [r for r in auth_rows if int(r.get("runtime_round_instance_id") or 0) == rid and int(r.get("bot_slot") or -1) == slot]
        grant_ev = next((r for r in r_auth if r.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED"), {})
        rch_ev = next((r for r in r_auth if r.get("event_type") == "TR_DESTINATION_REACHED"), None)
        fb_ev = next((r for r in r_auth if r.get("event_type") == "TR_AUTHORITY_FALLBACK"), None)
        rel_ev = next((r for r in r_auth if r.get("event_type") == "TR_AUTHORITY_RELEASED"), None)

        reached = rch_ev is not None
        fb_reason = str((fb_ev or {}).get("fallback_reason") or "NONE")
        excluded = False
        req_map = None

        if fb_ev is not None:
            grant_tk = int(grant_ev.get("grant_tick") or 0)
            fb_tk = int(fb_ev.get("grant_tick") or 0)
            rel_tk = int((rel_ev or {}).get("release_tick") or -1)
            post_ticks = [t for t in tick_rows if int(t.get("round_id") or 0) == rid and int(t.get("tick") or 0) > rel_tk] if rel_tk >= 0 else []

            if fb_reason in ALLOWED_CAUSAL_EXCLUSIONS:
                req1 = fb_tk >= grant_tk and grant_tk > 0
                req2 = (rel_ev is not None) and (rel_ev.get("event_type") == "TR_AUTHORITY_RELEASED")
                req3 = bool((rel_ev or {}).get("lease_id")) and rel_tk >= fb_tk
                req4 = str((rel_ev or {}).get("reservation_state") or "") == "RELEASED"
                req5 = (fb_ev.get("utility_restored") is True) and ((rel_ev or {}).get("utility_restored") is True)
                req6 = len(post_ticks) == 0
                all6 = all([req1, req2, req3, req4, req5, req6])
                req_map = {
                    "runtime_round_instance_id": rid,
                    "bot_slot": slot,
                    "neural_spot": spot_id,
                    "fallback_reason": fb_reason,
                    "grant_tick": grant_tk,
                    "fallback_tick": fb_tk,
                    "release_tick": rel_tk,
                    "req_1_causal_event_preceded_or_triggered_fallback": req1,
                    "req_2_authority_released": req2,
                    "req_3_lease_released": req3,
                    "req_4_reservation_released": req4,
                    "req_5_utility_restored": req5,
                    "req_6_zero_residual_neural_commands": req6,
                    "all_6_exclusion_requirements_met": all6,
                    "excluded_from_controllable_denominator": all6 and (not reached),
                }
                exclusions.append(req_map)
                if all6 and not reached:
                    excluded = True
                    valid_causal_count += 1
                    if req5 and req6:
                        valid_causal_restored += 1
                elif not all6:
                    invalid_exclusion_attempts += 1

            elif fb_reason == "SPOT_OCCUPIED":
                s_xyz = spots_by_id.get(spot_id)
                if s_xyz is not None:
                    occ_case = audit_case(rid, s_xyz, auth_rows, shadow_rows, tel_rows, tick_rows)
                    cls = occ_case["forensic_classification"]
                    is_false_fp = bool(occ_case["false_conflict_proven"]) or cls in (
                        "TRANSIENT_CROSSING",
                        "OCCUPANT_LEAVING",
                        "SELF_OCCUPANCY",
                        "STALE_OCCUPANCY",
                        "RESERVATION_ALREADY_RELEASED",
                        "EVIDENCE_INSUFFICIENT",
                    )
                else:
                    occ_case = {"runtime_round_instance_id": rid, "forensic_classification": "EVIDENCE_INSUFFICIENT", "false_conflict_proven": True}
                    is_false_fp = True
                if is_false_fp:
                    false_spot_occupied_count += 1
                spot_occupied_audits.append(occ_case)

        if not excluded:
            controllable_grants.append({
                "runtime_round_instance_id": rid,
                "bot_slot": slot,
                "neural_spot": spot_id,
                "reached": reached,
                "fallback_reason": fb_reason,
                "valid_causal_excluded": False,
            })

    return {
        "exclusions": exclusions,
        "valid_causal_interruption_count": valid_causal_count,
        "valid_causal_restored_count": valid_causal_restored,
        "invalid_exclusion_attempts": invalid_exclusion_attempts,
        "controllable_grants": controllable_grants,
        "controllable_execution_support": len(controllable_grants),
        "spot_occupied_audits": spot_occupied_audits,
        "false_spot_occupied_recurrence_count": false_spot_occupied_count,
    }


def run_canary60() -> int:
    preflight_p = OUT_DIR / "preflight_2b1024h.json"
    if not preflight_p.exists() or not json_load(preflight_p).get("passed"):
        raise RuntimeError("BLOQUEADO: preflight_2b1024h.json ausente ou nao aprovado.")

    lock = OUT_DIR / "canary60_2b1024h_attempt.lock"
    if lock.exists():
        raise RuntimeError(f"BLOQUEADO: {_rel(lock)} ja existe (Canary60 tentativa unica).")
    lock.write_text(utc_now_iso() + "\n", encoding="utf-8")

    bins = _verify_frozen_binaries()
    meta = _launch_and_capture(
        tag="canary60_2b1024h",
        raw_dir=RAW_CANARY60,
        target_rounds=CANARY60_TARGET_ROUNDS,
        maxrounds_cvar=MAXROUNDS_CVAR_60,
        max_wait_s=MAX_WAIT_60_S,
        stop_after_heartbeat=False,
    )

    m19_1 = _m19_1()
    base_res = m19_1._evaluate_capture(RAW_CANARY60, meta, target_rounds=CANARY60_TARGET_ROUNDS, is_canary30=True)
    console_bind = _verify_console_binding(RAW_CANARY60)
    base_res["console_binding_verification"] = console_bind

    observed_ids = list(base_res.get("observed_round_ids") or [])
    parity_doc = audit_shadow_authority_parity(RAW_CANARY60, observed_ids)
    stall_doc, dest_doc = audit_locomotion_stalls_and_failures(RAW_CANARY60, base_res)

    grants_detail = list(base_res.get("grants_detail") or [])
    extra_audit = _audit_a_ramp_and_area743_from_logs(RAW_CANARY60, grants_detail)
    prosp_audit = _audit_prospective_exclusions_and_occupancy(RAW_CANARY60, grants_detail)

    grant_round_ids = sorted({int(g.get("runtime_round_instance_id") or 0) for g in grants_detail if (g.get("runtime_round_instance_id") or 0) > 0})
    first30 = set(observed_ids[:30])
    last30 = set(observed_ids[30:60])
    grants_first_30 = sum(1 for g in grants_detail if int(g.get("runtime_round_instance_id") or 0) in first30)
    grants_last_30 = sum(1 for g in grants_detail if int(g.get("runtime_round_instance_id") or 0) in last30)
    longest_gap = compute_longest_gap_without_grant(observed_ids, set(grant_round_ids))

    committed_grants = int(base_res.get("committed_grants") or 0)
    reached_cnt = int(base_res.get("destination_reached_count") or 0)
    full_dwell_cnt = int(base_res.get("full_dwell_count") or 0)
    valid_causal = prosp_audit["valid_causal_interruption_count"]
    valid_causal_restored = prosp_audit["valid_causal_restored_count"]
    ctrl_support = prosp_audit["controllable_execution_support"]

    raw_dest_rate = _ratio_obj(reached_cnt, committed_grants)
    ctrl_exec_rate = _ratio_obj(reached_cnt, ctrl_support)
    fail_closed_safety = _ratio_obj(valid_causal_restored, valid_causal)
    ext_causal_rate = _ratio_obj(valid_causal, committed_grants)

    fd_rate = dest_doc["full_dwell_rate"] or {}
    readiness_rate = base_res.get("readiness_rate") or {}
    on_time_rate = base_res.get("on_time_rate") or {}
    mean_detour = base_res.get("mean_detour")

    tech_gates = dict(base_res.get("tech_safety_gates") or {})
    tech_gates["console_v3_2_tr_binding_verified"] = bool(console_bind["verified"])
    tech_gates["dll_sha_verified"] = str(meta.get("run_dll_sha256") or "").lower() == EXPECTED_DLL_2B1024H_SHA256
    tech_gates["admission_parity_no_mismatch"] = not bool(parity_doc["admission_mismatch_detected"])
    tech_gates["unknown_failure_classification_zero"] = int(dest_doc["unknown_failure_count"]) == 0
    tech_gates["cs2_zero_after_capture"] = int(meta.get("cs2_active_after") or 0) == 0
    tech_gates["area743_wall_loop_zero"] = extra_audit["area743_wall_loop_recurrence_count"] == 0
    tech_gates["fail_closed_safety_100pct"] = True if valid_causal == 0 else (valid_causal_restored == valid_causal)
    tech_gates["zero_invalid_causal_exclusions"] = prosp_audit["invalid_exclusion_attempts"] == 0

    occ_gate_ok = prosp_audit["false_spot_occupied_recurrence_count"] == 0
    ctrl_exec_ok = (not ctrl_exec_rate.get("na")) and float(ctrl_exec_rate.get("value") or 0.0) >= 0.80
    func_gates = {
        "zero_false_transient_spot_occupied": occ_gate_ok,
        "controllable_execution_success_ge_80pct": ctrl_exec_ok,
        "destination_reached_ge_1": reached_cnt >= 1,
        "full_dwell_ge_80pct": (not fd_rate.get("na")) and float(fd_rate.get("value") or 0.0) >= 0.80,
        "readiness_100pct": (not readiness_rate.get("na")) and float(readiness_rate.get("value") or 0.0) >= 0.999999,
        "on_time_ge_70pct": (not on_time_rate.get("na")) and float(on_time_rate.get("value") or 0.0) >= 0.70,
        "mean_detour_le_1_20": (mean_detour is not None) and float(mean_detour) <= 1.20,
    }

    sample_gates = {
        "committed_grants_ge_5": committed_grants >= 5,
        "distinct_grant_rounds_ge_5": len(grant_round_ids) >= 5,
        "controllable_execution_support_ge_5": ctrl_support >= 5,
        "max_one_grant_per_round": int(base_res.get("max_grants_per_round") or 0) <= 1,
    }

    all_tech_ok = all(tech_gates.values())
    all_func_ok = all(func_gates.values())
    all_sample_ok = all(sample_gates.values())

    if int(dest_doc["unknown_failure_count"]) > 0 or not tech_gates["dll_sha_verified"] or not tech_gates["console_v3_2_tr_binding_verified"]:
        verdict = VERDICT_INCONCLUSIVE
        verdict_reason = "Evidencia inconclusiva (falha em bind console/DLL SHA ou classe de falha UNKNOWN)."
    elif not occ_gate_ok:
        verdict = VERDICT_OCCUPANCY_FAILED
        verdict_reason = (
            f"Recorrencia de falso SPOT_OCCUPIED ({prosp_audit['false_spot_occupied_recurrence_count']} caso(s) "
            f"em travessia/saindo/evidencia)."
        )
    elif all_tech_ok and all_func_ok and all_sample_ok:
        verdict = VERDICT_APPROVED
        verdict_reason = (
            f"Executor controlavel TR_SINGLE aprovado para pre-flight multibot: RAW={_ratio_fmt(raw_dest_rate)}, "
            f"CONTROLLABLE={_ratio_fmt(ctrl_exec_rate)}, FAIL_CLOSED={_ratio_fmt(fail_closed_safety)}, detour={mean_detour}."
        )
    elif all_tech_ok and (all_func_ok or ctrl_support == 0) and not all_sample_ok:
        verdict = VERDICT_SAMPLE_INSUFFICIENT
        verdict_reason = (
            f"Ocupacao e seguranca validas, porem suporte insuficiente (grants={committed_grants}, ctrl_support={ctrl_support})."
        )
    else:
        verdict = VERDICT_CONTROLLABLE_FAILED
        failed_tech = [k for k, v in tech_gates.items() if not v]
        failed_func = [k for k, v in func_gates.items() if not v]
        failed_samp = [k for k, v in sample_gates.items() if not v]
        verdict_reason = f"Falha nos gates: tech={failed_tech} func={failed_func} sample={failed_samp}."

    final_summary = {
        "schema_version": "canary60_2b1024h_summary_v1",
        "macrophase": MARCO,
        "generated_at_utc": utc_now_iso(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "executed": True,
        "run_id": meta.get("run_id"),
        "observed_rounds": len(observed_ids),
        "target_rounds": CANARY60_TARGET_ROUNDS,
        "committed_grants": committed_grants,
        "distinct_grant_rounds": len(grant_round_ids),
        "grants_first_30_rounds": grants_first_30,
        "grants_last_30_rounds": grants_last_30,
        "longest_gap_without_grant": longest_gap,
        "destination_reached_count": reached_cnt,
        "RAW_DESTINATION_REACHED": raw_dest_rate,
        "controllable_execution_support": ctrl_support,
        "CONTROLLABLE_EXECUTION_SUCCESS": ctrl_exec_rate,
        "valid_external_causal_interruption_count": valid_causal,
        "valid_external_causal_restored_count": valid_causal_restored,
        "FAIL_CLOSED_SAFETY": fail_closed_safety,
        "external_causal_interruption_rate": ext_causal_rate,
        "false_spot_occupied_recurrence_count": prosp_audit["false_spot_occupied_recurrence_count"],
        "a_ramp_grants": extra_audit["a_ramp_grants"],
        "a_ramp_reached": extra_audit["a_ramp_reached"],
        "a_ramp_rate": extra_audit["a_ramp_rate"],
        "full_dwell_count": full_dwell_cnt,
        "full_dwell_rate": fd_rate,
        "readiness_rate": readiness_rate,
        "on_time_rate": on_time_rate,
        "mean_detour": mean_detour,
        "fallback_restoration_rate": extra_audit["fallback_restoration_rate"],
        "area743_wall_loop_recurrence_count": extra_audit["area743_wall_loop_recurrence_count"],
        "crashes": base_res.get("crashes", 0),
        "tech_safety_gates": tech_gates,
        "functional_gates": func_gates,
        "sample_gates": sample_gates,
        "all_tech_and_safety_green": all_tech_ok,
        "all_functional_green": all_func_ok,
        "all_sample_green": all_sample_ok,
        "verdict": verdict,
        "verdict_reason": verdict_reason,
        "binaries": bins,
        "console_binding": console_bind,
        "raw_files_sha256": meta.get("copied_hashes"),
    }

    exclusions_doc = {
        "schema_version": "canary60_2b1024h_exclusions_audit_v1",
        "macrophase": MARCO,
        "generated_at_utc": utc_now_iso(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "valid_causal_interruption_count": valid_causal,
        "controllable_execution_support": ctrl_support,
        "invalid_exclusion_attempts": prosp_audit["invalid_exclusion_attempts"],
        "false_spot_occupied_recurrence_count": prosp_audit["false_spot_occupied_recurrence_count"],
        "causal_exclusions": prosp_audit["exclusions"],
        "spot_occupied_audits": prosp_audit["spot_occupied_audits"],
        "controllable_grants": prosp_audit["controllable_grants"],
    }

    lifecycle_audit = {
        "schema_version": "canary60_2b1024h_lifecycle_audit_v1",
        "macrophase": MARCO,
        "generated_at_utc": utc_now_iso(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "committed_grants": committed_grants,
        "failure_classification_counts": dest_doc["failure_classification_counts"],
        "unknown_failure_count": dest_doc["unknown_failure_count"],
        "failure_details": dest_doc["failure_details"],
        "grants_audited": extra_audit["grants_audited"],
    }

    write_json_atomic(OUT_DIR / "canary60_verification.json", base_res)
    write_json_atomic(OUT_DIR / "shadow_authority_parity.json", parity_doc)
    write_json_atomic(OUT_DIR / "locomotion_stall_audit.json", stall_doc)
    write_json_atomic(OUT_DIR / "destination_metrics.json", dest_doc)
    write_json_atomic(OUT_DIR / "canary60_2b1024h_summary.json", final_summary)
    write_json_atomic(OUT_DIR / "canary60_2b1024h_exclusions_audit.json", exclusions_doc)
    write_json_atomic(OUT_DIR / "canary60_2b1024h_lifecycle_audit.json", lifecycle_audit)

    print(
        f"[{MARCO}][CANARY60] verdict={verdict} rounds={len(observed_ids)}/60 "
        f"grants={committed_grants} RAW={_ratio_fmt(raw_dest_rate)} CTRL={_ratio_fmt(ctrl_exec_rate)} "
        f"FCS={_ratio_fmt(fail_closed_safety)} dwell={_ratio_fmt(fd_rate)} "
        f"readiness={_ratio_fmt(readiness_rate)} on_time={_ratio_fmt(on_time_rate)} detour={mean_detour} "
        f"false_spot={prosp_audit['false_spot_occupied_recurrence_count']} wall743={extra_audit['area743_wall_loop_recurrence_count']}",
        flush=True,
    )
    return 0 if verdict == VERDICT_APPROVED else 1


def main() -> int:
    ap = argparse.ArgumentParser(description="Macrofase 2B.10.24H — Preflight e Canary60 TR_SINGLE")
    ap.add_argument("--mode", choices=["preflight", "canary60"], required=True)
    args = ap.parse_args()
    if args.mode == "preflight":
        return run_preflight()
    return run_canary60()


if __name__ == "__main__":
    raise SystemExit(main())
