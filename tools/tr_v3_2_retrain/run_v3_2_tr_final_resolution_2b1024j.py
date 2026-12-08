"""Macrofase 2B.10.24J — Final Resolution TR_SINGLE: Integrity, Preflight e Captura Adaptativa Unica."""

from __future__ import annotations

import argparse
import json
import re
import shutil
import subprocess
import sys
import time
from collections import Counter
from pathlib import Path
from typing import Any

from tools.tr_v3_1_retrain import (
    REPO_ROOT,
    json_load,
    sha256_file,
    verify_protected_hashes,
    write_json_atomic,
)
from tools.tr_v3_2_dataset import count_active_cs2_processes, utc_now_iso
from tools.tr_v3_2_retrain import BASE_PROTECTED_HASHES_JSON
from tools.tr_v3_2_retrain.audit_tr_occupancy_2b1024h import audit_case
from tools.tr_v3_2_retrain.run_v3_2_tr_a_ramp_resolution_2b1024g import _audit_a_ramp_and_area743_from_logs
from tools.tr_v3_2_retrain.run_v3_2_tr_adaptive_validation_2b1024i import (
    ADAPTIVE_CFG_PATH,
    ADAPTIVE_TARGET_ROUNDS,
    ALLOWED_CAUSAL_EXCLUSIONS,
    MAP_PROFILE,
    REQUIRED_CONTROLLABLE_SUPPORT,
    VERDICT_APPROVED,
    VERDICT_CONTROLLABLE_FAILED,
    VERDICT_INCONCLUSIVE,
    VERDICT_NO_SINGLE_ROOT,
    VERDICT_REPAIR_FAILED,
    VERDICT_SAMPLE_INSUFFICIENT,
    _classify_incremental_round_grants,
    _compute_breakdowns,
    _launch_and_capture_adaptive,
    _verify_console_tr_ct_settings,
    _verify_frozen_models_and_contract_inputs,
    _verify_server_cfgs_untouched,
    _wilson_95,
)
from tools.tr_v3_2_retrain.run_v3_2_tr_extended_canary60_2b1024c import (
    audit_locomotion_stalls_and_failures,
    audit_shadow_authority_parity,
    compute_longest_gap_without_grant,
    _ratio_fmt,
    _ratio_obj,
    _rel,
)
from tools.tr_v3_2_retrain.run_v3_2_tr_single_canary_2b1024 import (
    REPO_DLL_PATH,
    TRX_DIR,
    _m19,
    _m19_1,
    _parse_trx,
    _verify_console_binding,
    _verify_cs_wiring_parity,
)
from tools.tr_v3_2_retrain.shadow_and_finalize_v32 import _read_jsonl

MARCO = "2B.10.24J"
CAND_DIR = REPO_ROOT / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate"
OUT_DIR = CAND_DIR / "tr_single_final_resolution_2b1024j_v1"
RAW_PREFLIGHT = OUT_DIR / "raw_preflight"
RAW_FINAL = OUT_DIR / "raw_final"

PRIOR_PHASE_DELIVS = {
    "2B.10.24G": CAND_DIR / "tr_a_ramp_step_down_resolution_v1" / "deliverable_evidence.json",
    "2B.10.24H": CAND_DIR / "tr_single_occupancy_finalization_2b1024h_v1" / "deliverable_evidence.json",
    "2B.10.24I": CAND_DIR / "tr_single_adaptive_validation_2b1024i_v1" / "deliverable_evidence.json",
}


def _verify_prior_phases_intact() -> dict[str, Any]:
    out: dict[str, Any] = {}
    all_ok = True
    for name, dp in PRIOR_PHASE_DELIVS.items():
        if not dp.exists():
            out[name] = {"present": False, "intact": False}
            all_ok = False
            continue
        doc = json_load(dp)
        mismatches: list[str] = []
        for k, entry in (doc.get("artifacts") or {}).items():
            fp = REPO_ROOT / str(entry.get("path") or "")
            # CsBotManager.dll in bin/Release legitimately changed after 24J patch; check all non-bin artifacts!
            if "bin/Release" in str(entry.get("path") or "").replace("\\", "/"):
                continue
            if not fp.exists() or sha256_file(fp) != str(entry.get("sha256") or ""):
                mismatches.append(k)
        rep_p = REPO_ROOT / str(doc.get("report_path") or "")
        if not rep_p.exists() or sha256_file(rep_p) != str(doc.get("report_sha256") or ""):
            mismatches.append("final_report")
        intact = len(mismatches) == 0
        if not intact:
            all_ok = False
        out[name] = {"present": True, "sha256": sha256_file(dp), "mismatches": mismatches, "intact": intact}
    return {"all_intact": all_ok, "phases": out}


def _run_24j_regressions() -> dict[str, Any]:
    TRX_DIR.mkdir(parents=True, exist_ok=True)
    trx_path = TRX_DIR / "phase_b_2b1024j_regressions.trx"
    if trx_path.exists():
        trx_path.unlink()

    flt = "|".join([
        "FullyQualifiedName~PositioningTransformerV3Adapter2B1015Tests",
        "FullyQualifiedName~PositioningV3Tr",
        "FullyQualifiedName~PositioningV3OccupancyEvidence2B1017_9Tests",
        "FullyQualifiedName~PositioningV3SelfOccupancy2B1017_8Tests",
        "FullyQualifiedName~PositioningV3LocalRecovery2B1017_3Tests",
        "FullyQualifiedName~CertifiedRouteRebind2B1024FTests",
        "FullyQualifiedName~ARampStepDown2B1024GTests",
        "FullyQualifiedName~TrOccupancyFinalization2B1024HTests",
        "FullyQualifiedName~TrFinalResolution2B1024JTests",
    ])
    cs_cmd = [
        "dotnet", "test", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj",
        "-c", "Release", "--no-build",
        "--filter", flt,
        "--logger", f"trx;LogFileName={trx_path.name}",
        "--results-directory", str(TRX_DIR),
    ]
    cs_proc = subprocess.run(cs_cmd, cwd=str(REPO_ROOT), capture_output=True, text=True, check=False, timeout=900)
    cs_res = (
        _parse_trx(trx_path)
        if trx_path.exists()
        else {"total": 0, "passed": 0, "failed": 1, "failures": ["TRX_MISSING"], "passed_formula": "0/0"}
    )

    py_suites = [
        "tests/test_tr_retrain_v3_2_2b1023.py",
        "tests/test_tr_single_canary_v3_2_2b1024.py",
        "tests/test_tr_sampling_validation_2b1024a.py",
        "tests/test_tr_blocker_resolution_2b1024b.py",
        "tests/test_tr_extended_canary60_2b1024c.py",
    ]
    py_cmd = [sys.executable, "-m", "unittest", *py_suites]
    py_proc = subprocess.run(py_cmd, cwd=str(REPO_ROOT), capture_output=True, text=True, check=False, timeout=900)
    comb = (py_proc.stdout or "") + "\n" + (py_proc.stderr or "")
    m_ran = re.search(r"Ran\s+(\d+)\s+tests?", comb)
    py_total = int(m_ran.group(1)) if m_ran else 0
    py_ok = py_proc.returncode == 0 and py_total > 0

    new_reg = int(cs_res["failed"]) + (0 if py_ok else 1)
    return {
        "schema_version": "phase_b_regressions_2b1024j_v1",
        "generated_at_utc": utc_now_iso(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "csharp": {"command": " ".join(cs_cmd), "returncode": cs_proc.returncode, **cs_res},
        "python": {
            "command": " ".join(py_cmd),
            "returncode": py_proc.returncode,
            "total": py_total,
            "passed": py_total if py_ok else 0,
            "failed": 0 if py_ok else max(1, py_total),
            "passed_formula": f"{py_total if py_ok else 0}/{py_total}",
        },
        "new_regression": new_reg,
        "all_passed": cs_proc.returncode == 0 and int(cs_res["failed"]) == 0 and py_ok and new_reg == 0,
    }


def run_integrity() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    m19 = _m19()
    r91, _r15, _d, _r = m19.r18().live()
    if count_active_cs2_processes() != 0:
        r91.kill_cs2()
        time.sleep(2.0)
    cs2_after = count_active_cs2_processes()

    exp_dll = sha256_file(REPO_DLL_PATH)
    bins = _verify_frozen_models_and_contract_inputs(exp_dll)
    prot_core = verify_protected_hashes(BASE_PROTECTED_HASHES_JSON)
    prot_hist = m19.r7().verify_protected_and_historical_hashes()
    prior_ok = _verify_prior_phases_intact()
    wiring = _verify_cs_wiring_parity()
    reg_res = _run_24j_regressions()

    pre_code_p = OUT_DIR / "pre_code_forensic_and_decision.json"
    pre_patch_p = OUT_DIR / "pre_patch_decision.json"
    backup_p = OUT_DIR / "backups" / "CsBotManager_pre_2b1024j.dll"

    passed = bool(
        cs2_after == 0
        and bins["dll_match"]
        and bins["v32_onnx_match"]
        and bins["v32_data_match"]
        and bins["ct_onnx_match"]
        and bins["manifest_match"]
        and prot_core.get("all_intact")
        and prot_hist.get("all_intact")
        and prior_ok["all_intact"]
        and wiring.get("wiring_parity_verified")
        and reg_res["all_passed"]
        and pre_code_p.exists()
        and pre_patch_p.exists()
        and backup_p.exists()
        and exp_dll != sha256_file(backup_p)
    )

    doc = {
        "schema_version": "phase_b_integrity_2b1024j_v1",
        "macrophase": MARCO,
        "generated_at_utc": utc_now_iso(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "passed": passed,
        "cs2_after": cs2_after,
        "binaries": bins,
        "prior_phases_intact": prior_ok,
        "wiring_parity": wiring,
        "regressions": reg_res,
        "new_regression": reg_res["new_regression"],
        "pre_code_sha256": sha256_file(pre_code_p) if pre_code_p.exists() else "",
        "pre_patch_sha256": sha256_file(pre_patch_p) if pre_patch_p.exists() else "",
        "backup_dll_sha256": sha256_file(backup_p) if backup_p.exists() else "",
    }
    write_json_atomic(OUT_DIR / "phase_b_integrity.json", doc)
    print(
        f"[{MARCO}][INTEGRITY] passed={passed} dll={exp_dll[:12]} prior_intact={prior_ok['all_intact']} "
        f"cs={reg_res['csharp']['passed_formula']} py={reg_res['python']['passed_formula']} new_reg={reg_res['new_regression']}",
        flush=True,
    )
    return 0 if passed else 1


def run_preflight() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    exp_dll = sha256_file(REPO_DLL_PATH)
    bins = _verify_frozen_models_and_contract_inputs(exp_dll)
    cfg_integrity = _verify_server_cfgs_untouched()
    if not cfg_integrity["server_cfgs_untouched"] or not cfg_integrity["adaptive_cfg_present"]:
        raise RuntimeError(f"BLOQUEADO: cfg integrity falhou: {cfg_integrity}")

    if RAW_PREFLIGHT.exists():
        shutil.rmtree(RAW_PREFLIGHT)

    meta = _launch_and_capture_adaptive(
        tag="preflight_2b1024j",
        raw_dir=RAW_PREFLIGHT,
        target_rounds=ADAPTIVE_TARGET_ROUNDS,
        expected_dll_sha=exp_dll,
        check_rcon_cvars=True,
        stop_after_preflight=True,
        allow_condition_2=False,
        lock_path=None,
    )
    console_bind = _verify_console_binding(RAW_PREFLIGHT)
    console_cfg = _verify_console_tr_ct_settings(RAW_PREFLIGHT)
    rcon_chk = meta.get("rcon_cvar_check") or {}
    sh_rows = _read_jsonl(RAW_PREFLIGHT / "positioning_v3_tr_shadow_telemetry.jsonl")
    au_rows = _read_jsonl(RAW_PREFLIGHT / "positioning_v3_tr_single_authority.jsonl")
    grants = [r for r in au_rows if r.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED"]
    max_g_per_r = max(Counter(int(g.get("runtime_round_instance_id") or 0) for g in grants).values(), default=0)

    cvar_ok = bool(rcon_chk.get("all_matched"))
    passed = bool(
        bins["dll_match"]
        and cfg_integrity["server_cfgs_untouched"]
        and cfg_integrity["adaptive_cfg_present"]
        and str(meta.get("run_dll_sha256") or "").lower() == exp_dll.lower()
        and console_bind.get("verified")
        and console_cfg.get("tr_authority_enabled") is True
        and console_cfg.get("tr_authority_mode") == "TR_SINGLE"
        and console_cfg.get("ct_authority_enabled") is False
        and cvar_ok
        and len(sh_rows) > 0
        and max_g_per_r <= 1
        and len(console_cfg.get("fatal_init_errors") or []) == 0
        and int(meta.get("cs2_active_after") or 0) == 0
    )

    doc = {
        "schema_version": "preflight_2b1024j_v1",
        "macrophase": MARCO,
        "generated_at_utc": utc_now_iso(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "passed": passed,
        "divergent_cvars": rcon_chk.get("divergent") or {},
        "rcon_cvar_verification": rcon_chk,
        "server_cfg_integrity": cfg_integrity,
        "adaptive_target_rounds": ADAPTIVE_TARGET_ROUNDS,
        "max_grants_per_round_observed": max_g_per_r,
        "binaries": bins,
        "console_binding": console_bind,
        "console_settings": console_cfg,
        "run_started": meta.get("run_started"),
        "clean_manifest": meta.get("clean_manifest"),
        "shadow_rows_observed": len(sh_rows),
        "cs2_active_after": meta.get("cs2_active_after"),
        "raw_files_sha256": meta.get("copied_hashes"),
    }
    write_json_atomic(OUT_DIR / "preflight_2b1024j.json", doc)
    print(
        f"[{MARCO}][PREFLIGHT] passed={passed} cvars_ok={cvar_ok} cfgs_untouched={cfg_integrity['server_cfgs_untouched']} "
        f"dll_ok={bins['dll_match']} bind_ok={console_bind['verified']} cs2_after={meta.get('cs2_active_after')}",
        flush=True,
    )
    return 0 if passed else 1


def run_final_capture() -> int:
    pref_p = OUT_DIR / "preflight_2b1024j.json"
    if not pref_p.exists() or not json_load(pref_p).get("passed"):
        raise RuntimeError(f"BLOQUEADO: preflight_2b1024j.json ausente ou reprovado ({VERDICT_INCONCLUSIVE}).")

    exp_dll = sha256_file(REPO_DLL_PATH)
    _verify_frozen_models_and_contract_inputs(exp_dll)

    lock = OUT_DIR / "final_capture_2b1024j_attempt.lock"
    meta = _launch_and_capture_adaptive(
        tag="adaptive_final_2b1024j",
        raw_dir=RAW_FINAL,
        target_rounds=ADAPTIVE_TARGET_ROUNDS,
        expected_dll_sha=exp_dll,
        check_rcon_cvars=True,
        stop_after_preflight=False,
        allow_condition_2=False,
        lock_path=lock,
    )

    m19 = _m19()
    m19_1 = _m19_1()
    auth_rows = _read_jsonl(RAW_FINAL / m19.TR_AUTH_FILENAME)
    shadow_rows = _read_jsonl(RAW_FINAL / m19.TR_SHADOW_FILENAME)
    tel_rows = _read_jsonl(RAW_FINAL / "opening_canary_telemetry.jsonl")
    tick_rows = _read_jsonl(RAW_FINAL / "canary_authority_ticks.jsonl")

    observed_rounds = sorted({int(r.get("runtime_round_instance_id") or 0) for r in shadow_rows if (r.get("runtime_round_instance_id") or 0) > 0})
    obs_target = max(1, len(observed_rounds))
    valid_adaptive_stop = meta.get("stop_reason") in (
        "CONDITION_1_CONTROLLABLE_SUPPORT_GE_10",
        "CONDITION_3_MAX_180_ROUNDS",
    ) and not bool(meta.get("timed_out"))
    eval_meta = dict(meta)
    eval_meta["match_completed_flag"] = bool(valid_adaptive_stop)
    eval_meta["timed_out"] = bool(meta.get("timed_out"))

    base_res = m19_1._evaluate_capture(RAW_FINAL, eval_meta, target_rounds=obs_target, is_canary30=True)
    console_bind = _verify_console_binding(RAW_FINAL)
    console_cfg = _verify_console_tr_ct_settings(RAW_FINAL)
    parity_doc = audit_shadow_authority_parity(RAW_FINAL, observed_rounds)
    stall_doc, dest_doc = audit_locomotion_stalls_and_failures(RAW_FINAL, base_res)
    grants_detail = list(base_res.get("grants_detail") or [])
    extra_audit = _audit_a_ramp_and_area743_from_logs(RAW_FINAL, grants_detail)

    spots_by_id = {
        str(s["id"]): (float(s["x"]), float(s["y"]), float(s["z"]))
        for s in json_load(MAP_PROFILE).get("spots", [])
    }

    exclusions: list[dict[str, Any]] = []
    spot_occupied_audits: list[dict[str, Any]] = []
    controllable_grants: list[dict[str, Any]] = []
    valid_causal = 0
    valid_causal_restored = 0
    invalid_exclusion_attempts = 0
    false_spot_occ = 0
    executor_mechanical_defect_count = 0
    valid_persistent_occ_count = 0
    controllable_meta_by_key: dict[tuple[int, int], dict[str, Any]] = {}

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
        f_class = "REACHED" if reached else fb_reason

        if fb_ev is not None:
            grant_tk = int(grant_ev.get("grant_tick") or 0)
            fb_tk = int(fb_ev.get("grant_tick") or 0)
            rel_tk = int((rel_ev or {}).get("release_tick") or -1)
            post_ticks = [t for t in tick_rows if int(t.get("round_id") or 0) == rid and int(t.get("tick") or 0) > rel_tk] if rel_tk >= 0 else []

            if fb_reason in ALLOWED_CAUSAL_EXCLUSIONS:
                all6 = all([
                    fb_tk >= grant_tk and grant_tk > 0,
                    (rel_ev is not None) and (rel_ev.get("event_type") == "TR_AUTHORITY_RELEASED"),
                    bool((rel_ev or {}).get("lease_id")) and rel_tk >= fb_tk,
                    str((rel_ev or {}).get("reservation_state") or "") == "RELEASED",
                    (fb_ev.get("utility_restored") is True) and ((rel_ev or {}).get("utility_restored") is True),
                    len(post_ticks) == 0,
                ])
                exclusions.append({
                    "runtime_round_instance_id": rid,
                    "bot_slot": slot,
                    "neural_spot": spot_id,
                    "fallback_reason": fb_reason,
                    "all_6_exclusion_requirements_met": all6,
                    "excluded_from_controllable_denominator": all6 and (not reached),
                })
                if all6 and not reached:
                    excluded = True
                    valid_causal += 1
                    f_class = f"VALID_EXTERNAL_CAUSAL_INTERRUPTION:{fb_reason}"
                    valid_causal_restored += 1
                elif not all6:
                    invalid_exclusion_attempts += 1
            elif fb_reason == "SPOT_OCCUPIED":
                s_xyz = spots_by_id.get(spot_id)
                occ_case = audit_case(rid, s_xyz, auth_rows, shadow_rows, tel_rows, tick_rows) if s_xyz else {"runtime_round_instance_id": rid, "forensic_classification": "EVIDENCE_INSUFFICIENT", "false_conflict_proven": True}
                cls = occ_case["forensic_classification"]
                f_class = cls
                if bool(occ_case.get("false_conflict_proven")) or cls in ("TRANSIENT_CROSSING", "OCCUPANT_LEAVING", "SELF_OCCUPANCY", "STALE_OCCUPANCY", "RESERVATION_ALREADY_RELEASED", "EVIDENCE_INSUFFICIENT"):
                    false_spot_occ += 1
                elif cls == "VALID_PERSISTENT_OCCUPANCY":
                    valid_persistent_occ_count += 1
                spot_occupied_audits.append(occ_case)
            elif not reached:
                executor_mechanical_defect_count += 1

        controllable_meta_by_key[(rid, slot)] = {"excluded": excluded, "reached": reached, "fallback_reason": fb_reason, "forensic_class": f_class}
        if not excluded:
            controllable_grants.append({
                "runtime_round_instance_id": rid,
                "bot_slot": slot,
                "neural_spot": spot_id,
                "route_id": str(grant_ev.get("route_id") or ""),
                "route_hash": str(grant_ev.get("route_hash") or ""),
                "reached": reached,
                "fallback_reason": fb_reason,
                "forensic_class": f_class,
            })

    inc_full = _classify_incremental_round_grants(observed_rounds, auth_rows, shadow_rows, tel_rows, tick_rows, spots_by_id)
    repeatable_defects = inc_full["repeatable_defects"]
    per_spot, per_route, per_failure = _compute_breakdowns(grants_detail, auth_rows, controllable_meta_by_key)

    committed_grants = int(base_res.get("committed_grants") or 0)
    reached_cnt = int(base_res.get("destination_reached_count") or 0)
    ctrl_support = len(controllable_grants)
    raw_rate = _ratio_obj(reached_cnt, committed_grants)
    ctrl_rate = _ratio_obj(reached_cnt, ctrl_support)
    wilson_95 = _wilson_95(reached_cnt, ctrl_support)
    fcs_rate = _ratio_obj(valid_causal_restored, valid_causal)
    ext_rate = _ratio_obj(valid_causal, committed_grants)
    mech_clean_cnt = ctrl_support - executor_mechanical_defect_count - false_spot_occ
    mech_rate = _ratio_obj(mech_clean_cnt, ctrl_support)

    fd_rate = dest_doc["full_dwell_rate"] or {}
    readiness_rate = base_res.get("readiness_rate") or {}
    on_time_rate = base_res.get("on_time_rate") or {}
    mean_detour = base_res.get("mean_detour")
    grant_rounds = sorted({int(g.get("runtime_round_instance_id") or 0) for g in grants_detail if (g.get("runtime_round_instance_id") or 0) > 0})

    tech_gates = dict(base_res.get("tech_safety_gates") or {})
    tech_gates["console_v3_2_tr_binding_verified"] = bool(console_bind["verified"])
    tech_gates["dll_sha_verified"] = str(meta.get("run_dll_sha256") or "").lower() == exp_dll.lower()
    tech_gates["admission_parity_no_mismatch"] = not bool(parity_doc["admission_mismatch_detected"])
    tech_gates["unknown_failure_classification_zero"] = int(dest_doc["unknown_failure_count"]) == 0
    tech_gates["cs2_zero_after_capture"] = int(meta.get("cs2_active_after") or 0) == 0
    tech_gates["area743_wall_loop_zero"] = extra_audit["area743_wall_loop_recurrence_count"] == 0
    tech_gates["fail_closed_safety_100pct"] = True if valid_causal == 0 else (valid_causal_restored == valid_causal)
    tech_gates["zero_invalid_causal_exclusions"] = invalid_exclusion_attempts == 0
    tech_gates["tr_authority_on_ct_off"] = bool(console_cfg["tr_authority_enabled"] and not console_cfg["ct_authority_enabled"])
    tech_gates["locomotion_stalls_zero"] = int(stall_doc.get("total_stalls") or 0) == 0
    tech_gates["foreign_anomalies_zero"] = len(meta.get("foreign_anomalies") or []) == 0
    tech_gates["rcon_cvars_3_stages_matched"] = bool((meta.get("rcon_cvar_check") or {}).get("all_matched"))

    func_gates = {
        "committed_grants_ge_5": committed_grants >= 5,
        "distinct_grant_rounds_ge_5": len(grant_rounds) >= 5,
        "controllable_support_ge_10": ctrl_support >= REQUIRED_CONTROLLABLE_SUPPORT,
        "controllable_success_ge_80pct": (not ctrl_rate.get("na")) and float(ctrl_rate.get("value") or 0.0) >= 0.80,
        "destination_reached_ge_1": reached_cnt >= 1,
        "fail_closed_safety_100pct": True if valid_causal == 0 else (valid_causal_restored == valid_causal),
        "full_dwell_ge_80pct": (not fd_rate.get("na")) and float(fd_rate.get("value") or 0.0) >= 0.80,
        "readiness_100pct": (not readiness_rate.get("na")) and float(readiness_rate.get("value") or 0.0) >= 0.999999,
        "on_time_ge_70pct": (not on_time_rate.get("na")) and float(on_time_rate.get("value") or 0.0) >= 0.70,
        "mean_detour_le_1_20": (mean_detour != "N/A" and mean_detour is not None) and float(mean_detour) <= 1.20,
        "zero_false_transient_occupancy": false_spot_occ == 0,
    }

    all_tech = all(tech_gates.values())
    all_func = all(func_gates.values())

    if not tech_gates["dll_sha_verified"] or not tech_gates["console_v3_2_tr_binding_verified"] or not tech_gates["unknown_failure_classification_zero"]:
        decision_case = "INCONCLUSIVE"
        verdict = VERDICT_INCONCLUSIVE
    elif all_tech and all_func:
        decision_case = "CASO_A_APPROVED"
        verdict = VERDICT_APPROVED
    elif ctrl_support < REQUIRED_CONTROLLABLE_SUPPORT and len(observed_rounds) >= ADAPTIVE_TARGET_ROUNDS:
        decision_case = "CASO_D_SAMPLE_INSUFFICIENT"
        verdict = VERDICT_SAMPLE_INSUFFICIENT
    elif ctrl_support >= REQUIRED_CONTROLLABLE_SUPPORT and len(repeatable_defects) == 0 and executor_mechanical_defect_count == 0:
        decision_case = "CASO_B_MULTIBOT_PERSISTENT_OCCUPANCY_BOUNDED"
        verdict = VERDICT_NO_SINGLE_ROOT
    else:
        decision_case = "CONTROLLABLE_FAILED"
        verdict = VERDICT_REPAIR_FAILED if len(repeatable_defects) > 0 else VERDICT_CONTROLLABLE_FAILED

    write_json_atomic(OUT_DIR / "final_verification.json", base_res)
    write_json_atomic(OUT_DIR / "final_parity.json", parity_doc)
    write_json_atomic(OUT_DIR / "final_stalls.json", stall_doc)
    write_json_atomic(OUT_DIR / "final_destination_metrics.json", dest_doc)
    write_json_atomic(OUT_DIR / "final_exclusions_audit.json", {
        "schema_version": "final_exclusions_2b1024j_v1",
        "macrophase": MARCO,
        "generated_at_utc": utc_now_iso(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "valid_causal_interruption_count": valid_causal,
        "valid_causal_restored_count": valid_causal_restored,
        "invalid_exclusion_attempts": invalid_exclusion_attempts,
        "controllable_execution_support": ctrl_support,
        "executor_mechanical_defect_count": executor_mechanical_defect_count,
        "valid_persistent_occupancy_count": valid_persistent_occ_count,
        "exclusions": exclusions,
        "spot_occupied_audits": spot_occupied_audits,
        "controllable_grants": controllable_grants,
        "repeatable_defects": repeatable_defects,
    })

    summary = {
        "schema_version": "final_summary_2b1024j_v1",
        "macrophase": MARCO,
        "generated_at_utc": utc_now_iso(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "run_id": meta.get("run_id"),
        "stop_reason": meta.get("stop_reason"),
        "elapsed_seconds": meta.get("elapsed_seconds"),
        "observed_rounds": len(observed_rounds),
        "committed_grants": committed_grants,
        "distinct_grant_rounds": len(grant_rounds),
        "longest_gap_without_grant": compute_longest_gap_without_grant(observed_rounds, set(grant_rounds)),
        "destination_reached_count": reached_cnt,
        "RAW_DESTINATION_REACHED": raw_rate,
        "controllable_execution_support": ctrl_support,
        "CONTROLLABLE_EXECUTION_SUCCESS": ctrl_rate,
        "controllable_success_wilson_95": wilson_95,
        "EXECUTOR_MECHANICAL_CLEAN_RATE": mech_rate,
        "executor_mechanical_defect_count": executor_mechanical_defect_count,
        "valid_persistent_occupancy_count": valid_persistent_occ_count,
        "valid_external_causal_interruption_count": valid_causal,
        "valid_external_causal_restored_count": valid_causal_restored,
        "FAIL_CLOSED_SAFETY": fcs_rate,
        "external_causal_interruption_rate": ext_rate,
        "false_spot_occupied_recurrence_count": false_spot_occ,
        "full_dwell_rate": fd_rate,
        "readiness_rate": readiness_rate,
        "on_time_rate": on_time_rate,
        "mean_detour": mean_detour,
        "area743_wall_loop_recurrence_count": extra_audit["area743_wall_loop_recurrence_count"],
        "stalls": int(stall_doc.get("total_stalls") or 0),
        "crashes": base_res.get("crashes", 0),
        "repeatable_defects": repeatable_defects,
        "per_spot_metrics": per_spot,
        "per_route_metrics": per_route,
        "per_failure_metrics": per_failure,
        "tech_safety_gates": tech_gates,
        "functional_gates": func_gates,
        "all_tech_green": all_tech,
        "all_functional_green": all_func,
        "decision_case": decision_case,
        "verdict": verdict,
        "console_binding": console_bind,
        "rcon_cvar_check": meta.get("rcon_cvar_check"),
        "clean_manifest": meta.get("clean_manifest"),
        "raw_files_sha256": meta.get("copied_hashes"),
    }
    write_json_atomic(OUT_DIR / "final_capture_summary.json", summary)
    print(
        f"[{MARCO}][FINAL] case={decision_case} verdict={verdict} stop={meta.get('stop_reason')} "
        f"rounds={len(observed_rounds)} grants={committed_grants} ctrl_support={ctrl_support} "
        f"CTRL={_ratio_fmt(ctrl_rate)} MECH={_ratio_fmt(mech_rate)} RAW={_ratio_fmt(raw_rate)} FCS={_ratio_fmt(fcs_rate)}",
        flush=True,
    )
    return 0


def main() -> int:
    ap = argparse.ArgumentParser(description="Macrofase 2B.10.24J — Final Resolution TR_SINGLE")
    ap.add_argument("--mode", choices=["integrity", "preflight", "final"], required=True)
    args = ap.parse_args()
    if args.mode == "integrity":
        return run_integrity()
    if args.mode == "preflight":
        return run_preflight()
    return run_final_capture()


if __name__ == "__main__":
    raise SystemExit(main())
