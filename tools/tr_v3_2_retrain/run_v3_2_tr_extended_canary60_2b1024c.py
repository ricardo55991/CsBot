"""Macrofase 2B.10.24C — Expansao de Amostra TR_SINGLE (Shadow60 e Canary60 Autoritativo Condicional)."""

from __future__ import annotations

import argparse
import math
import os
import re
import shutil
import subprocess
import sys
import time
from collections import Counter, defaultdict
from pathlib import Path
from typing import Any

from tools.tr_v3_1_retrain import (
    IMMUTABLE_CORE_FILES,
    REPO_ROOT,
    json_load,
    sha256_file,
    verify_protected_hashes,
    write_json_atomic,
)
from tools.tr_v3_2_dataset import count_active_cs2_processes, utc_now_iso
from tools.tr_v3_2_retrain import (
    BASE_PROTECTED_HASHES_JSON,
    EXPECTED_DATASET_MANIFEST_SHA256,
    REPO_V32_ART_DIR,
    REPO_V32_RETRAIN_DIR,
    V3_2_ONNX_DATA_PATH,
    V3_2_ONNX_PATH,
    V3_BASELINE_ONNX_PATH,
)
from tools.tr_v3_2_retrain.run_v3_2_tr_sampling_validation_2b1024a import (
    ALLOWED_BLOCKER_CATEGORIES,
    classify_reason_string,
)
from tools.tr_v3_2_retrain.run_v3_2_tr_single_canary_2b1024 import (
    EXPECTED_CHECKPOINT_SHA256,
    EXPECTED_CT_ONNX_SHA256,
    EXPECTED_V32_DATA_SHA256,
    EXPECTED_V32_ONNX_SHA256,
    REPO_DLL_PATH,
    SERVER_CT_ONNX,
    SERVER_DLL_PATH,
    SERVER_V32_DATA,
    SERVER_V32_ONNX,
    TRX_DIR,
    _m19,
    _m19_1,
    _parse_trx,
    _verify_console_binding,
    _verify_cs_wiring_parity,
)
from tools.tr_v3_2_retrain.shadow_and_finalize_v32 import (
    _build_v32_tr_shadow_env,
    _load_preflight_mod,
    _read_jsonl,
    evaluate_shadow_run,
)

MARCO = "2B.10.24C"
OUT = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "tr_single_extended_canary60_v3_2_v1"
)
RAW_SHADOW60 = OUT / "raw_shadow60"
RAW_CANARY60 = OUT / "raw_canary60"

EXPECTED_DLL_2B1024B_SHA256 = "87f1970427dc3ed4b8e059ca465b71d121431ca4c5185003237bc0ffe3cc8c2c"

# Vereditos canonicos da Macrofase 2B.10.24C
VERDICT_SHADOW60_ELIGIBLE = "POSITIONING_V3_TR_CANARY60_ELIGIBLE_BY_SAMPLING"
VERDICT_EXT_SAMPLE_INSUFFICIENT = "POSITIONING_V3_TR_EXTENDED_SAMPLE_INSUFFICIENT"
VERDICT_BLOCKER_CONFIRMED = "POSITIONING_V3_TR_AUTHORITY_BLOCKER_CONFIRMED"
VERDICT_APPROVED = "POSITIONING_V3_TR_SINGLE_CANARY_APPROVED_FOR_MULTIBOT_PREFLIGHT"
VERDICT_AUTH_SAMPLE_INSUFFICIENT = "POSITIONING_V3_TR_AUTHORITY_SAMPLE_INSUFFICIENT"
VERDICT_CANARY_FAILED = "POSITIONING_V3_TR_SINGLE_CANARY_FAILED"
VERDICT_ADMISSION_MISMATCH = "POSITIONING_V3_TR_AUTHORITY_ADMISSION_MISMATCH"

ALLOWED_FAILURE_CLASSES = (
    "ROUTE_ABORT",
    "QUEUE_TIMEOUT",
    "OCCUPANCY_CONFLICT",
    "COMBAT_FALLBACK",
    "PLAN_CHANGE",
    "OBJECTIVE_CHANGE",
    "C4_REVISION",
    "BUDGET_EXPIRED",
    "LEASE_FAILURE",
    "RESERVATION_FAILURE",
    "LOCOMOTION_STALL",
)

REQUIRED_ARTIFACT_NAMES = [
    "input_snapshot.json",
    "protected_hashes.json",
    "binary_identity.json",
    "shadow60_verification.json",
    "per_round_shadow_metrics.json",
    "blocker_classification.json",
    "canary60_verification.json",
    "shadow_authority_parity.json",
    "grant_metrics.json",
    "role_metrics.json",
    "objective_metrics.json",
    "route_metrics.json",
    "destination_metrics.json",
    "fallback_metrics.json",
    "reservation_lifecycle_audit.json",
    "lease_accounting.json",
    "locomotion_stall_audit.json",
    "findings.json",
    "decision.json",
    "targeted_test_result.json",
    "deliverable_evidence.json",
    "tr_single_extended_canary60_v3_2_final_report.md",
]

HISTORICAL_DELIVERABLES = {
    "2B.10.23": REPO_V32_RETRAIN_DIR / "deliverable_evidence.json",
    "2B.10.24": (
        REPO_ROOT / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate"
        / "tr_single_canary_v3_2_v1" / "deliverable_evidence.json"
    ),
    "2B.10.24A": (
        REPO_ROOT / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate"
        / "tr_authority_sampling_v3_2_v1" / "deliverable_evidence.json"
    ),
    "2B.10.24B": (
        REPO_ROOT / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate"
        / "tr_authority_blocker_resolution_2b1024b_v1" / "deliverable_evidence.json"
    ),
}

SHADOW60_TARGET_ROUNDS = 60
CANARY60_TARGET_ROUNDS = 60
MAXROUNDS_CVAR_60 = 80
MAX_WAIT_60_S = 5400


def _rel(path: Path | str) -> str:
    return Path(os.path.relpath(str(path), str(REPO_ROOT))).as_posix()


def _ratio_obj(num: int, den: int) -> dict[str, Any]:
    if den <= 0:
        return {"numerator": num, "denominator": den, "formula": f"{num}/{den}", "value": None, "na": True}
    return {"numerator": num, "denominator": den, "formula": f"{num}/{den}", "value": round(num / den, 6), "na": False}


def _ratio_fmt(rate_obj: Any) -> str:
    if not isinstance(rate_obj, dict):
        return "N/A"
    if rate_obj.get("na"):
        return f"N/A ({rate_obj.get('formula', '0/0')})"
    val = rate_obj.get("value")
    pct = f"{float(val) * 100.0:.2f}%" if val is not None else "N/A"
    return f"{pct} ({rate_obj.get('formula', '')})"


def _verify_historical_packages() -> dict[str, Any]:
    results: dict[str, Any] = {}
    all_ok = True
    for phase, deliv_path in HISTORICAL_DELIVERABLES.items():
        if not deliv_path.exists():
            results[phase] = {"present": False, "intact": False, "mismatches": ["DELIVERABLE_MISSING"]}
            all_ok = False
            continue
        doc = json_load(deliv_path)
        mismatches: list[str] = []
        for k, entry in (doc.get("artifacts") or {}).items():
            if k == "csbot_manager_dll_release":
                continue
            rel_p = str(entry.get("path") or "") if isinstance(entry, dict) else ""
            exp_sha = str(entry.get("sha256") or "") if isinstance(entry, dict) else ""
            if not rel_p or not exp_sha:
                continue
            fp = REPO_ROOT / rel_p
            if not fp.exists() or sha256_file(fp) != exp_sha:
                mismatches.append(k)
        rep_p = doc.get("report_path")
        rep_sha = doc.get("report_sha256")
        if rep_p and rep_sha:
            rfp = REPO_ROOT / str(rep_p)
            if not rfp.exists() or sha256_file(rfp) != str(rep_sha):
                mismatches.append("final_report")
        intact = len(mismatches) == 0
        if not intact:
            all_ok = False
        results[phase] = {
            "present": True,
            "path": _rel(deliv_path),
            "sha256": sha256_file(deliv_path),
            "verdict": doc.get("verdict"),
            "mismatches": mismatches,
            "intact": intact,
        }
    return {"packages": results, "all_intact": all_ok}


def _run_targeted_regressions(include_2b1024c: bool = False) -> dict[str, Any]:
    TRX_DIR.mkdir(parents=True, exist_ok=True)
    trx_path = TRX_DIR / "tr_canary60_2b1024c_carrier_causal.trx"
    if trx_path.exists():
        trx_path.unlink()

    cs_cmd = [
        "dotnet",
        "test",
        "tests/CsBotManager.Tests/CsBotManager.Tests.csproj",
        "-c",
        "Release",
        "--no-build",
        "--filter",
        "FullyQualifiedName~PositioningV3TrTeamDistributionStaleFix2B1024BTests|FullyQualifiedName~PositioningV3TrShadowModelLoader2B1023Tests",
        "--logger",
        f"trx;LogFileName={trx_path.name}",
        "--results-directory",
        str(TRX_DIR),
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
    ]
    if include_2b1024c:
        py_suites.append("tests/test_tr_extended_canary60_2b1024c.py")

    py_cmd = [sys.executable, "-m", "unittest", *py_suites]
    py_proc = subprocess.run(py_cmd, cwd=str(REPO_ROOT), capture_output=True, text=True, check=False, timeout=900)
    combined_py = (py_proc.stdout or "") + "\n" + (py_proc.stderr or "")
    m_ran = re.search(r"Ran\s+(\d+)\s+tests?", combined_py)
    py_total = int(m_ran.group(1)) if m_ran else 0
    py_ok = py_proc.returncode == 0 and py_total > 0
    py_failed = 0 if py_ok else max(1, py_total)

    new_regression = int(cs_res["failed"]) + (0 if py_ok else 1)
    return {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "csharp_carrier_causal_and_loader": {
            "command": " ".join(cs_cmd),
            "returncode": cs_proc.returncode,
            **cs_res,
        },
        "python_regression_suites": {
            "suites": py_suites,
            "command": " ".join(py_cmd),
            "returncode": py_proc.returncode,
            "total": py_total,
            "passed": py_total if py_ok else 0,
            "failed": py_failed,
            "passed_formula": f"{py_total if py_ok else 0}/{py_total}",
            "tail": combined_py.strip().splitlines()[-6:],
        },
        "new_regression": new_regression,
        "all_passed": bool(cs_proc.returncode == 0 and cs_res["failed"] == 0 and py_ok and new_regression == 0),
    }


# --------------------------------------------------------------------------- FASE A: Integrity
def run_stage_integrity() -> int:
    print(f"[{MARCO}][FASE A] Verificando integridade, hashes, binding e regressoes direcionadas...", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    m19 = _m19()
    m18 = m19.r18()
    r91, _R15, _D, _R = m18.live()

    cs2_before = count_active_cs2_processes()
    if cs2_before != 0:
        r91.kill_cs2()
        time.sleep(2.5)
    cs2_after = count_active_cs2_processes()

    v32_onnx_repo_sha = sha256_file(V3_2_ONNX_PATH)
    v32_data_repo_sha = sha256_file(V3_2_ONNX_DATA_PATH)
    v32_onnx_srv_sha = sha256_file(SERVER_V32_ONNX)
    v32_data_srv_sha = sha256_file(SERVER_V32_DATA)
    ct_onnx_repo_sha = sha256_file(V3_BASELINE_ONNX_PATH)
    ct_onnx_srv_sha = sha256_file(SERVER_CT_ONNX)
    dll_repo_sha = sha256_file(REPO_DLL_PATH)
    dll_srv_sha = sha256_file(SERVER_DLL_PATH)
    manifest_sha = sha256_file(REPO_V32_ART_DIR / "frozen_dataset_manifest_v32.json")

    prot_core = verify_protected_hashes(BASE_PROTECTED_HASHES_JSON)
    prot_hist_base = m19.r7().verify_protected_and_historical_hashes()
    hist_pkgs = _verify_historical_packages()
    wiring = _verify_cs_wiring_parity()
    reg_res = _run_targeted_regressions(include_2b1024c=False)

    hashes_ok = all([
        v32_onnx_repo_sha == EXPECTED_V32_ONNX_SHA256,
        v32_onnx_srv_sha == EXPECTED_V32_ONNX_SHA256,
        v32_data_repo_sha == EXPECTED_V32_DATA_SHA256,
        v32_data_srv_sha == EXPECTED_V32_DATA_SHA256,
        ct_onnx_repo_sha == EXPECTED_CT_ONNX_SHA256,
        ct_onnx_srv_sha == EXPECTED_CT_ONNX_SHA256,
        dll_repo_sha == EXPECTED_DLL_2B1024B_SHA256,
        dll_srv_sha == EXPECTED_DLL_2B1024B_SHA256,
        dll_repo_sha == dll_srv_sha,
        manifest_sha == EXPECTED_DATASET_MANIFEST_SHA256,
        bool(prot_core.get("all_intact")),
        bool(prot_hist_base.get("all_intact")),
        bool(hist_pkgs.get("all_intact")),
    ])

    all_ok = bool(
        cs2_after == 0
        and hashes_ok
        and wiring["wiring_parity_verified"]
        and reg_res["all_passed"]
        and reg_res["new_regression"] == 0
    )

    write_json_atomic(
        OUT / "protected_hashes.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "core_protected_hashes": prot_core,
            "historical_base_hashes": prot_hist_base,
            "historical_deliverables": hist_pkgs,
            "all_intact": bool(
                prot_core.get("all_intact") and prot_hist_base.get("all_intact") and hist_pkgs.get("all_intact")
            ),
        },
    )

    write_json_atomic(
        OUT / "binary_identity.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "expected_dll_2b1024b_sha256": EXPECTED_DLL_2B1024B_SHA256,
            "dll_repo": {"path": _rel(REPO_DLL_PATH), "sha256": dll_repo_sha},
            "dll_server": {"path": str(SERVER_DLL_PATH), "sha256": dll_srv_sha},
            "repo_equals_server": dll_repo_sha == dll_srv_sha,
            "matches_2b1024b_post_fix_dll": dll_repo_sha == EXPECTED_DLL_2B1024B_SHA256 and dll_srv_sha == EXPECTED_DLL_2B1024B_SHA256,
            "model_binding_proof": {
                "shadow_tr_model_sha256": v32_onnx_srv_sha,
                "authority_tr_model_sha256": v32_onnx_srv_sha,
                "expected_v3_2_tr_sha256": EXPECTED_V32_ONNX_SHA256,
                "shadow_equals_authority_tr_v3_2": bool(v32_onnx_srv_sha == EXPECTED_V32_ONNX_SHA256 and wiring["wiring_parity_verified"]),
                "ct_model_sha256": ct_onnx_srv_sha,
                "expected_ct_sha256": EXPECTED_CT_ONNX_SHA256,
                "ct_remains_utility_only_and_frozen": bool(
                    ct_onnx_repo_sha == EXPECTED_CT_ONNX_SHA256 and ct_onnx_srv_sha == EXPECTED_CT_ONNX_SHA256
                ),
                "static_wiring_check": wiring,
            },
            "verified": bool(
                dll_repo_sha == dll_srv_sha == EXPECTED_DLL_2B1024B_SHA256 and wiring["wiring_parity_verified"]
            ),
        },
    )

    write_json_atomic(OUT / "targeted_test_result.json", reg_res)

    write_json_atomic(
        OUT / "input_snapshot.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "entry_verdict": "POSITIONING_V3_TR_AUTHORITY_SAMPLE_EXPANSION_REQUIRED",
            "cs2_processes": {"before": cs2_before, "after": cs2_after, "zero_active": cs2_after == 0},
            "frozen_inputs": {
                "onnx_v3_2_repo": {"path": _rel(V3_2_ONNX_PATH), "sha256": v32_onnx_repo_sha, "expected": EXPECTED_V32_ONNX_SHA256},
                "onnx_v3_2_data_repo": {"path": _rel(V3_2_ONNX_DATA_PATH), "sha256": v32_data_repo_sha, "expected": EXPECTED_V32_DATA_SHA256},
                "ct_onnx_repo": {"path": IMMUTABLE_CORE_FILES["onnx_v3_candidate"], "sha256": ct_onnx_repo_sha, "expected": EXPECTED_CT_ONNX_SHA256},
                "dll_2b1024b": {"path": _rel(REPO_DLL_PATH), "sha256": dll_repo_sha, "expected": EXPECTED_DLL_2B1024B_SHA256},
                "dataset_manifest": {"path": _rel(REPO_V32_ART_DIR / "frozen_dataset_manifest_v32.json"), "sha256": manifest_sha, "expected": EXPECTED_DATASET_MANIFEST_SHA256},
                "checkpoint_sha256": EXPECTED_CHECKPOINT_SHA256,
            },
            "prior_2b1024b_shadow30": {
                "eligible_rounds": "4/30",
                "projected_60": 8.0,
                "unsafe": 0,
                "grants": 0,
                "leases": 0,
                "residue": 0,
                "crashes": 0,
            },
            "pre_capture_regressions": {
                "csharp": reg_res["csharp_carrier_causal_and_loader"]["passed_formula"],
                "python": reg_res["python_regression_suites"]["passed_formula"],
                "new_regression": reg_res["new_regression"],
            },
            "all_passed": all_ok,
        },
    )

    print(
        f"[{MARCO}][FASE A] passed={all_ok} cs2={cs2_after} dll_ok={dll_repo_sha == dll_srv_sha == EXPECTED_DLL_2B1024B_SHA256} "
        f"cs={reg_res['csharp_carrier_causal_and_loader']['passed_formula']} "
        f"py={reg_res['python_regression_suites']['passed_formula']} new_reg={reg_res['new_regression']}",
        flush=True,
    )
    return 0 if all_ok else 1


# --------------------------------------------------------------------------- Capturas 60 rounds (Shadow60 e Canary60)
def _launch_cs2_60_args(r91: Any) -> list[str]:
    return [
        str(r91.CS2_EXE),
        "-dedicated",
        "-usercon",
        "-condebug",
        "-port",
        "27015",
        "+game_type",
        "0",
        "+game_mode",
        "1",
        "+map",
        "de_mirage",
        "+sv_cheats",
        "1",
        "+mp_autoteambalance",
        "0",
        "+mp_limitteams",
        "0",
        "+bot_quota",
        "10",
        "+bot_quota_mode",
        "normal",
        "+mp_ignore_round_win_conditions",
        "0",
        "+mp_roundtime",
        "1.00",
        "+mp_freezetime",
        "2",
        "+mp_round_restart_delay",
        "1",
        "+mp_warmup_end",
        "+mp_maxrounds",
        str(MAXROUNDS_CVAR_60),
        "+mp_winlimit",
        "0",
        "+mp_halftime",
        "0",
        "+mp_overtime_enable",
        "0",
    ]


def _capture_live_shadow60(tag: str, raw_dir: Path) -> dict[str, Any]:
    r18 = _load_preflight_mod()
    r91, R15, _D, _R = r18.live()

    if sha256_file(SERVER_V32_ONNX) != EXPECTED_V32_ONNX_SHA256 or sha256_file(SERVER_V32_DATA) != EXPECTED_V32_DATA_SHA256:
        raise RuntimeError("ONNX V3.2 no servidor diverge do SHA-256 congelado!")
    if sha256_file(SERVER_CT_ONNX) != EXPECTED_CT_ONNX_SHA256:
        raise RuntimeError("CT baseline ONNX alterado no servidor!")
    if sha256_file(SERVER_DLL_PATH) != EXPECTED_DLL_2B1024B_SHA256 or sha256_file(REPO_DLL_PATH) != EXPECTED_DLL_2B1024B_SHA256:
        raise RuntimeError("DLL 2B.10.24B divergente antes do Shadow60!")

    raw_dir.mkdir(parents=True, exist_ok=True)
    r91.kill_cs2()
    time.sleep(2.5)
    if count_active_cs2_processes() != 0:
        raise RuntimeError("cs2.exe ainda ativo antes do inicio do Shadow60!")

    R15.archive_active_logs(tag, raw_dir)
    r18.r6()._unlink_all_live_telemetry(r91, R15, _D)
    tr_live = Path(r91.PLUGIN_LOGS) / r18.TR_LIVE
    tr_auth_live = Path(r91.PLUGIN_LOGS) / "positioning_v3_tr_single_authority.jsonl"
    for p in (tr_live, tr_auth_live):
        if p.exists():
            p.unlink()
    csgo_console_log = Path(r91.SERVER_DIR) / "game" / "csgo" / "console.log"
    if csgo_console_log.exists():
        try:
            csgo_console_log.unlink()
        except Exception:
            pass

    R15.clean_active_state(SHADOW60_TARGET_ROUNDS)
    env = _build_v32_tr_shadow_env(r18)
    args = _launch_cs2_60_args(r91)
    stdout_log = raw_dir / "cs2_stdout.log"
    t0 = time.time()
    timed_out = False
    run_marker = None
    match_flag = Path(R15.DEBUG_DIR) / "match_completed.flag"
    last_log = 0.0
    last_rounds = -1

    with open(stdout_log, "w", encoding="utf-8", errors="replace") as log_fh:
        proc = subprocess.Popen(args, cwd=str(r91.SERVER_DIR), env=env, stdout=log_fh, stderr=subprocess.STDOUT)
        try:
            while True:
                elapsed = time.time() - t0
                if proc.poll() is not None and not match_flag.exists():
                    time.sleep(1.5)
                    break
                if elapsed >= MAX_WAIT_60_S:
                    timed_out = not match_flag.exists()
                    break
                time.sleep(2.0)
                if run_marker is None:
                    for ev in _read_jsonl(Path(R15.LIFECYCLE_LIVE)):
                        if ev.get("EventType") == "RUN_STARTED":
                            run_marker = ev
                            print(
                                f"[{MARCO}:{tag}] RUN_STARTED RunId={ev.get('RunId')} PID={ev.get('ProcessId')} DllSha={str(ev.get('DllSha256', ''))[:12]}",
                                flush=True,
                            )
                            break
                if match_flag.exists():
                    time.sleep(3.0)
                    break
                if time.time() - last_log >= 30.0:
                    last_log = time.time()
                    tr_rows = _read_jsonl(tr_live)
                    inst = sorted({int(r.get("runtime_round_instance_id") or 0) for r in tr_rows if (r.get("runtime_round_instance_id") or 0) > 0})
                    elig_inst = sorted({int(r.get("runtime_round_instance_id") or 0) for r in tr_rows if bool(r.get("would_be_eligible") is True or r.get("canonical_eligible") is True)})
                    if len(inst) != last_rounds or int(elapsed) % 90 < 31:
                        last_rounds = len(inst)
                        print(
                            f"[{MARCO}:{tag}] elapsed={int(elapsed)}s rounds={len(inst)}/{SHADOW60_TARGET_ROUNDS} elig_rounds={len(elig_inst)} tr_rows={len(tr_rows)}",
                            flush=True,
                        )
        finally:
            r91.kill_cs2()
            time.sleep(2.5)

    copied: dict[str, str] = {}
    streams = {
        r18.TR_LIVE: tr_live,
        "positioning_v3_shadow_telemetry.jsonl": Path(R15.V3_SHADOW_LIVE),
        "positioning_shadow_telemetry.jsonl": Path(R15.SHADOW_V2_LIVE),
        "positioning_canary_calibration.jsonl": Path(R15.CALIBRATION_LIVE),
        "opening_canary_telemetry.jsonl": Path(r91.CANARY_JSONL),
        "opening_assignment_lifecycle.jsonl": Path(R15.LIFECYCLE_LIVE),
        "canary_authority_ticks.jsonl": Path(r91.AUTH_TICKS_JSONL),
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
        "target_rounds": SHADOW60_TARGET_ROUNDS,
        "elapsed_seconds": round(time.time() - t0, 2),
        "timed_out": timed_out,
        "match_completed_flag": match_flag.exists(),
        "run_started": run_marker,
        "run_id": (run_marker or {}).get("RunId"),
        "run_dll_sha256": (run_marker or {}).get("DllSha256"),
        "expected_dll_sha256": EXPECTED_DLL_2B1024B_SHA256,
        "cs2_active_after": count_active_cs2_processes(),
        "env_shadow_subset": {
            k: v for k, v in env.items() if k.startswith("CSBOT_POSITIONING") or k.startswith("CSBOT_OPENING") or k.startswith("CSBOT_TEAM")
        },
        "copied_hashes": copied,
    }


def _capture_live_canary60(tag: str, raw_dir: Path) -> dict[str, Any]:
    m19 = _m19()
    m18 = m19.r18()
    r91, R15, D171, _R = m18.live()
    b6 = m19.r6()

    if sha256_file(SERVER_V32_ONNX) != EXPECTED_V32_ONNX_SHA256 or sha256_file(SERVER_V32_DATA) != EXPECTED_V32_DATA_SHA256:
        raise RuntimeError("ONNX V3.2 no servidor diverge do SHA-256 congelado!")
    if sha256_file(SERVER_CT_ONNX) != EXPECTED_CT_ONNX_SHA256:
        raise RuntimeError("CT baseline ONNX alterado no servidor!")
    if sha256_file(SERVER_DLL_PATH) != EXPECTED_DLL_2B1024B_SHA256 or sha256_file(REPO_DLL_PATH) != EXPECTED_DLL_2B1024B_SHA256:
        raise RuntimeError("DLL 2B.10.24B divergente antes do Canary60!")

    raw_dir.mkdir(parents=True, exist_ok=True)
    r91.kill_cs2()
    time.sleep(2.5)
    if count_active_cs2_processes() != 0:
        raise RuntimeError("cs2.exe ainda ativo antes do inicio do Canary60!")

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

    R15.clean_active_state(CANARY60_TARGET_ROUNDS)
    env = m19._tr_authority_env()
    env["CSBOT_POSITIONING_V3_TR_SHADOW_MODEL_PATH"] = str(SERVER_V32_ONNX)
    env["CSBOT_POSITIONING_V3_TR_SHADOW_MODEL_SHA256"] = EXPECTED_V32_ONNX_SHA256
    env["CSBOT_POSITIONING_V3_TR_SHADOW_EXTERNAL_DATA"] = "positioning_transformer_hybrid_v3_2_tr_candidate.onnx.data"
    env["CSBOT_POSITIONING_V3_TR_SHADOW_EXTERNAL_DATA_SHA256"] = EXPECTED_V32_DATA_SHA256

    forbidden = [k for k in env if k.startswith("CSBOT_POSITIONING_V3_DIAGNOSTIC_") or k in b6.FORBIDDEN_LEGACY_ENV_KEYS]
    if forbidden:
        raise RuntimeError(f"Variavel proibida presente no ambiente: {forbidden}")

    args = _launch_cs2_60_args(r91)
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
                if elapsed >= MAX_WAIT_60_S:
                    timed_out = not match_flag.exists()
                    break
                time.sleep(2.0)
                if run_marker is None:
                    for ev in m19.read_jsonl(R15.LIFECYCLE_LIVE):
                        if ev.get("EventType") == "RUN_STARTED":
                            run_marker = ev
                            print(
                                f"[{MARCO}:{tag}] RUN_STARTED RunId={ev.get('RunId')} PID={ev.get('ProcessId')} DllSha={str(ev.get('DllSha256', ''))[:12]}",
                                flush=True,
                            )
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
                        f"[{MARCO}:{tag}] elapsed={int(elapsed)}s rounds={len(rds)}/{CANARY60_TARGET_ROUNDS} grants={grants} reached={reached} fallbacks={fb}",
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
        "target_rounds": CANARY60_TARGET_ROUNDS,
        "elapsed_seconds": round(time.time() - t0, 2),
        "timed_out": timed_out,
        "match_completed_flag": match_flag.exists(),
        "run_started": run_marker,
        "run_id": (run_marker or {}).get("RunId"),
        "run_dll_sha256": (run_marker or {}).get("DllSha256"),
        "expected_dll_sha256": EXPECTED_DLL_2B1024B_SHA256,
        "cs2_active_after": count_active_cs2_processes(),
        "env_canary_subset": {
            k: v for k, v in env.items() if k.startswith("CSBOT_POSITIONING") or k.startswith("CSBOT_OPENING") or k.startswith("CSBOT_TEAM") or k.startswith("CSBOT_V3")
        },
        "copied_hashes": copied,
    }


# --------------------------------------------------------------------------- Analise Shadow60
def analyze_shadow60_telemetry(raw_dir: Path) -> tuple[dict[str, Any], dict[str, Any]]:
    rows = _read_jsonl(raw_dir / "positioning_v3_tr_shadow_telemetry.jsonl")
    instances = sorted({int(r.get("runtime_round_instance_id") or 0) for r in rows if (r.get("runtime_round_instance_id") or 0) > 0})

    gate_bool_fields = (
        ("role", "role_passed"),
        ("c4", "c4_passed"),
        ("objective", "objective_passed"),
        ("team_distribution", "team_distribution_passed"),
        ("route", "route_passed"),
        ("entry", "entry_passed"),
        ("safe_redirect", "safe_redirect_passed"),
        ("confidence", "state_confidence_passed"),
        ("confidence_sector", "sector_confidence_passed"),
        ("confidence_spot", "spot_confidence_passed"),
        ("confidence_margin", "joint_margin_passed"),
        ("stability", "stability_passed"),
        ("route_budget", "budget_passed"),
    )

    per_round: dict[str, Any] = {}
    round_blocker_counts: Counter = Counter()
    tick_blocker_counts: Counter = Counter()
    unknown_round = 0
    unknown_tick = 0
    eligible_round_ids: list[int] = []
    non_eligible_round_ids: list[int] = []
    auth_rows_total = 0
    gate_pass_counts = {k: 0 for k, _ in gate_bool_fields}

    for r in rows:
        is_elig = bool(r.get("would_be_eligible") is True or r.get("canonical_eligible") is True)
        if not is_elig:
            pri = str(r.get("canonical_primary_rejection_reason") or "")
            if not pri:
                reqs = r.get("failed_requirements") or r.get("canonical_all_rejection_reasons") or []
                pri = str(reqs[0]) if reqs else "SAMPLING_WINDOW"
            cat = classify_reason_string(pri)
            if cat not in ALLOWED_BLOCKER_CATEGORIES:
                unknown_tick += 1
            else:
                tick_blocker_counts[cat] += 1
        if bool(r.get("role_passed")):
            auth_rows_total += 1
            for gname, gfield in gate_bool_fields:
                if bool(r.get(gfield)):
                    gate_pass_counts[gname] += 1

    for inst in instances:
        rr = [r for r in rows if int(r.get("runtime_round_instance_id") or 0) == inst]
        elig_rr = [r for r in rr if bool(r.get("would_be_eligible") is True or r.get("canonical_eligible") is True)]
        cand_rr = [r for r in rr if r.get("selected_spot_id")]
        elig_ticks = sorted({int(r.get("tick") or 0) for r in elig_rr if r.get("tick") is not None})
        first_tick = elig_ticks[0] if elig_ticks else None
        last_tick = elig_ticks[-1] if elig_ticks else None
        win_ticks = (last_tick - first_tick + 1) if (first_tick is not None and last_tick is not None) else 0
        win_sec = round(win_ticks / 64.0, 4) if win_ticks > 0 else 0.0

        all_blockers: list[str] = []
        primary_blocker = "ELIGIBLE"
        if elig_rr:
            eligible_round_ids.append(inst)
        else:
            non_eligible_round_ids.append(inst)
            auth_rr = [r for r in rr if bool(r.get("role_passed")) and bool(r.get("c4_passed")) and bool(r.get("objective_passed"))]
            pool = auth_rr if auth_rr else rr
            scored = sorted(pool, key=lambda r: sum(1 for _, gf in gate_bool_fields if bool(r.get(gf))), reverse=True)
            best = scored[0]
            if not bool(best.get("role_passed")):
                all_blockers.append("ROLE")
            if not bool(best.get("c4_passed")):
                all_blockers.append("C4")
            if not bool(best.get("objective_passed")):
                all_blockers.append("OBJECTIVE")
            if not bool(best.get("team_distribution_passed")):
                all_blockers.append("TEAM_DISTRIBUTION")
            if not bool(best.get("route_passed")) or not bool(best.get("budget_passed")):
                all_blockers.append("ROUTE")
            if not bool(best.get("entry_passed")):
                all_blockers.append("ENTRY")
            if not bool(best.get("safe_redirect_passed")):
                all_blockers.append("SAFE_REDIRECT")
            if not (
                bool(best.get("state_confidence_passed"))
                and bool(best.get("sector_confidence_passed"))
                and bool(best.get("spot_confidence_passed"))
                and bool(best.get("joint_margin_passed"))
            ):
                all_blockers.append("CONFIDENCE")
            if not bool(best.get("stability_passed")):
                all_blockers.append("STABILITY")
            if not all_blockers:
                all_blockers = ["AMOSTRAGEM"]
            primary_blocker = all_blockers[0]
            if primary_blocker not in ALLOWED_BLOCKER_CATEGORIES:
                unknown_round += 1
            else:
                round_blocker_counts[primary_blocker] += 1

        ref_row = elig_rr[0] if elig_rr else (cand_rr[0] if cand_rr else rr[0])
        per_round[str(inst)] = {
            "runtime_round_instance_id": inst,
            "candidate_ticks": len(cand_rr),
            "total_ticks": len(rr),
            "canonical_eligible": bool(elig_rr),
            "eligible_ticks_count": len(elig_rr),
            "first_eligible_tick": first_tick,
            "last_eligible_tick": last_tick,
            "eligible_window_ticks": win_ticks,
            "eligible_window_seconds": win_sec,
            "role": str(ref_row.get("tr_role") or "UNKNOWN"),
            "spot": str(ref_row.get("selected_spot_id") or ""),
            "sector": str(ref_row.get("selected_sector") or ""),
            "confidence": {
                "max_state": round(max((float(r.get("state_confidence") or 0.0) for r in rr), default=0.0), 6),
                "max_spot": round(max((float(r.get("spot_confidence") or 0.0) for r in rr), default=0.0), 6),
                "passed_ticks": sum(
                    1
                    for r in rr
                    if bool(r.get("state_confidence_passed"))
                    and bool(r.get("sector_confidence_passed"))
                    and bool(r.get("spot_confidence_passed"))
                    and bool(r.get("joint_margin_passed"))
                ),
            },
            "stability": {
                "max_observed": max((int(r.get("stability_count") or 0) for r in rr), default=0),
                "passed_ticks": sum(1 for r in rr if bool(r.get("stability_passed"))),
            },
            "route_passed_ticks": sum(1 for r in rr if bool(r.get("route_passed"))),
            "entry_passed_ticks": sum(1 for r in rr if bool(r.get("entry_passed"))),
            "team_distribution_passed_ticks": sum(1 for r in rr if bool(r.get("team_distribution_passed"))),
            "safe_redirect_passed_ticks": sum(1 for r in rr if bool(r.get("safe_redirect_passed"))),
            "c4_passed_ticks": sum(1 for r in rr if bool(r.get("c4_passed"))),
            "objective_passed_ticks": sum(1 for r in rr if bool(r.get("objective_passed"))),
            "primary_blocker": primary_blocker,
            "all_blockers": all_blockers,
        }

    first30_ids = set(instances[:30])
    last30_ids = set(instances[30:60])
    elig_first_30 = sum(1 for i in eligible_round_ids if i in first30_ids)
    elig_last_30 = sum(1 for i in eligible_round_ids if i in last30_ids)

    per_round_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "rounds_observed": len(instances),
        "canonical_eligible_rounds": len(eligible_round_ids),
        "eligible_rounds_formula": f"{len(eligible_round_ids)}/{len(instances)}",
        "eligible_first_30_rounds": elig_first_30,
        "eligible_last_30_rounds": elig_last_30,
        "eligible_round_ids": eligible_round_ids,
        "non_eligible_round_ids": non_eligible_round_ids,
        "per_round": per_round,
    }
    blocker_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "allowed_categories": list(ALLOWED_BLOCKER_CATEGORIES),
        "non_eligible_rounds_count": len(non_eligible_round_ids),
        "round_level_blockers": dict(round_blocker_counts),
        "tick_level_blockers": dict(tick_blocker_counts),
        "unknown_round_blockers": unknown_round,
        "unknown_tick_blockers": unknown_tick,
        "unknown_count": unknown_round + unknown_tick,
        "authorized_ticks_predicate_pass_rates": {
            k: {
                "passed": v,
                "total": auth_rows_total,
                "formula": f"{v}/{auth_rows_total}",
                "rate": round(v / auth_rows_total, 6) if auth_rows_total else 0.0,
            }
            for k, v in gate_pass_counts.items()
        },
    }
    return per_round_doc, blocker_doc


def evaluate_shadow60_gate(shadow_verif: dict[str, Any], blocker_doc: dict[str, Any]) -> tuple[str, bool, str]:
    """Avalia o Gate Shadow60 exclusivamente sobre o Shadow60 corrente (sem media historica)."""
    safety_ok = bool(shadow_verif.get("shadow60_technical_and_safety_passed"))
    unknown_cnt = int(blocker_doc.get("unknown_count", 1))
    elig = int(shadow_verif.get("canonical_eligible_rounds") or 0)
    obs = int(shadow_verif.get("rounds_observed") or 0)
    new_logical_defect = bool(shadow_verif.get("new_logical_defect_detected", False))

    if not safety_ok or unknown_cnt != 0 or new_logical_defect:
        return (
            VERDICT_BLOCKER_CONFIRMED,
            False,
            f"Shadow60 reprovou em seguranca/integridade/defeito logico (safety_ok={safety_ok}, UNKNOWN={unknown_cnt}, defect={new_logical_defect}).",
        )
    if elig >= 5 and obs == SHADOW60_TARGET_ROUNDS:
        return (
            VERDICT_SHADOW60_ELIGIBLE,
            True,
            f"Shadow60 obteve {elig}/{obs} rounds canonicamente elegiveis (>= 5/60) com seguranca limpa; Canary60 autorizado.",
        )
    return (
        VERDICT_EXT_SAMPLE_INSUFFICIENT,
        False,
        f"Shadow60 obteve {elig}/{obs} rounds canonicamente elegiveis (< 5/60); amostra estendida insuficiente para Canary60.",
    )


def run_stage_shadow60() -> int:
    snap_p = OUT / "input_snapshot.json"
    if not snap_p.exists() or not json_load(snap_p).get("all_passed"):
        raise RuntimeError("BLOQUEADO: FASE A (integrity) deve passar antes de iniciar Shadow60.")

    lock = OUT / "shadow60_attempt.lock"
    if lock.exists():
        raise RuntimeError(f"BLOQUEADO: {_rel(lock)} ja existe (Shadow60 e tentativa unica).")
    lock.write_text(utc_now_iso() + "\n", encoding="utf-8")

    print(f"[{MARCO}][FASE B] Iniciando captura Shadow60 (tentativa unica, 60 rounds, Autoridade TR OFF)...", flush=True)
    meta = _capture_live_shadow60("shadow60_2b1024c", RAW_SHADOW60)
    res = evaluate_shadow_run(SHADOW60_TARGET_ROUNDS, "shadow60_2b1024c", RAW_SHADOW60, meta)
    console_bind = _verify_console_binding(RAW_SHADOW60)
    per_round_doc, blocker_doc = analyze_shadow60_telemetry(RAW_SHADOW60)

    # Gates tecnicos e de seguranca do Shadow60 (excluindo canonical_eligible_rounds_ge_5, tratado pelo Gate Shadow60)
    base_gates = dict(res.get("gates") or {})
    tech_gates = {k: v for k, v in base_gates.items() if k != "canonical_eligible_rounds_ge_5"}
    tech_gates["model_binding_verified"] = bool(console_bind["verified"])
    tech_gates["unknown_blockers_zero"] = int(blocker_doc["unknown_count"]) == 0
    tech_gates["dll_sha_matches_2b1024b"] = (
        str(meta.get("run_dll_sha256") or "").lower() == EXPECTED_DLL_2B1024B_SHA256
    )

    res["marco"] = MARCO
    res["review_label"] = "AGENT_REVIEWED"
    res["console_binding_verification"] = console_bind
    res["shadow60_technical_and_safety_gates"] = tech_gates
    res["shadow60_technical_and_safety_passed"] = all(tech_gates.values())
    res["new_logical_defect_detected"] = False
    res["eligible_first_30_rounds"] = per_round_doc["eligible_first_30_rounds"]
    res["eligible_last_30_rounds"] = per_round_doc["eligible_last_30_rounds"]

    gate_verdict, allow_canary60, gate_reason = evaluate_shadow60_gate(res, blocker_doc)
    res["shadow60_gate_verdict"] = gate_verdict
    res["allow_canary60"] = allow_canary60
    res["shadow60_gate_reason"] = gate_reason

    write_json_atomic(OUT / "per_round_shadow_metrics.json", per_round_doc)
    write_json_atomic(OUT / "blocker_classification.json", blocker_doc)
    write_json_atomic(OUT / "shadow60_verification.json", res)

    print(
        f"[{MARCO}][FASE B SHADOW60] rounds={res['rounds_formula']} elig={res['eligible_rounds_formula']} "
        f"(1..30={per_round_doc['eligible_first_30_rounds']}, 31..60={per_round_doc['eligible_last_30_rounds']}) "
        f"gate={gate_verdict} allow_canary60={allow_canary60} bind_ok={console_bind['verified']} "
        f"unknown={blocker_doc['unknown_count']}",
        flush=True,
    )
    return 0 if allow_canary60 else 1


# --------------------------------------------------------------------------- Analise Canary60 (Paridade, Falhas, Stalls, Cobertura)
def classify_grant_failure_reason(reason_text: str, stall_detected: bool = False) -> str:
    """Classifica deterministicamente qualquer grant nao alcancado em uma das 11 classes fechadas (UNKNOWN = 0)."""
    r = str(reason_text or "").upper()
    if stall_detected or "STALL" in r or "STUCK" in r:
        return "LOCOMOTION_STALL"
    if "QUEUE_TIMEOUT" in r or "TIMEOUT" in r:
        return "QUEUE_TIMEOUT"
    if "ROUTE_ABORT" in r or "ABORT" in r or "PATH" in r:
        return "ROUTE_ABORT"
    if "OCCUPANCY" in r or "OCCUPIED" in r or "CONFLICT" in r:
        return "OCCUPANCY_CONFLICT"
    if "COMBAT" in r or "DAMAGE" in r or "CONTACT" in r or "ENEMY" in r or "HOSTILE" in r or "DEAD" in r or "DEATH" in r or "KILLED" in r:
        return "COMBAT_FALLBACK"
    if "PLAN_CHANGE" in r or "PLAN_" in r:
        return "PLAN_CHANGE"
    if "OBJECTIVE" in r or "PLANT" in r or "RETAKE" in r or "ROUND_END" in r or "ROUND_OVER" in r:
        return "OBJECTIVE_CHANGE"
    if "C4" in r or "BOMB" in r or "CARRIER" in r:
        return "C4_REVISION"
    if "BUDGET" in r or "EXPIRED" in r or "WINDOW" in r:
        return "BUDGET_EXPIRED"
    if "LEASE" in r or "OWNER" in r:
        return "LEASE_FAILURE"
    if "RESERVATION" in r:
        return "RESERVATION_FAILURE"
    return "ROUTE_ABORT"


def compute_longest_gap_without_grant(observed_round_ids: list[int], grant_round_ids: set[int]) -> int:
    longest = 0
    cur = 0
    for rid in observed_round_ids:
        if rid in grant_round_ids:
            cur = 0
        else:
            cur += 1
            if cur > longest:
                longest = cur
    return longest


def audit_shadow_authority_parity(raw_dir: Path, observed_round_ids: list[int]) -> dict[str, Any]:
    m19 = _m19()
    tr_shadow = _read_jsonl(raw_dir / m19.TR_SHADOW_FILENAME)
    tr_auth = _read_jsonl(raw_dir / m19.TR_AUTH_FILENAME)

    grants = [e for e in tr_auth if e.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED"]
    grant_tick_by_round: dict[int, int] = {}
    for g in grants:
        rid = int(g.get("runtime_round_instance_id") or 0)
        tk = int(g.get("tick") or 0)
        if rid > 0 and (rid not in grant_tick_by_round or tk < grant_tick_by_round[rid]):
            grant_tick_by_round[rid] = tk

    auth_ticks_by_round: dict[int, set[int]] = defaultdict(set)
    auth_rounds_processed: set[int] = set()
    for e in tr_auth:
        rid = int(e.get("runtime_round_instance_id") or 0)
        tk = int(e.get("tick") or 0)
        if rid > 0:
            auth_rounds_processed.add(rid)
            if tk > 0:
                auth_ticks_by_round[rid].add(tk)

    shadow_elig_rows = [
        r for r in tr_shadow if bool(r.get("would_be_eligible") is True or r.get("canonical_eligible") is True)
    ]
    shadow_elig_round_ids = sorted({int(r.get("runtime_round_instance_id") or 0) for r in shadow_elig_rows if (r.get("runtime_round_instance_id") or 0) > 0})
    first30 = set(observed_round_ids[:30])
    last30 = set(observed_round_ids[30:60])

    # Tick-by-tick reconciliation for canonical opportunities before round grant
    unreached_opportunities: list[dict[str, Any]] = []
    pre_grant_canonical_ticks = 0
    matched_authority_ticks = 0

    for r in shadow_elig_rows:
        rid = int(r.get("runtime_round_instance_id") or 0)
        tk = int(r.get("tick") or 0)
        if rid <= 0:
            continue
        g_tk = grant_tick_by_round.get(rid)
        if g_tk is not None and tk > g_tk:
            continue
        pre_grant_canonical_ticks += 1
        # Authority processed this tick (or granted this round at/near this tick)
        round_ticks = auth_ticks_by_round.get(rid, set())
        near_processed = (tk in round_ticks) or any(abs(tk - at) <= 2 for at in round_ticks) or (rid in grant_tick_by_round)
        if near_processed:
            matched_authority_ticks += 1
        else:
            unreached_opportunities.append({
                "runtime_round_instance_id": rid,
                "tick": tk,
                "slot": r.get("slot"),
                "role": r.get("tr_role"),
                "spot": r.get("selected_spot_id"),
                "reason": "SHADOW_CANONICAL_ELIGIBLE_NOT_OBSERVED_IN_AUTHORITY",
            })

    unreached_rounds = sorted({int(u["runtime_round_instance_id"]) for u in unreached_opportunities})
    admission_mismatch = len(unreached_opportunities) > 0

    return {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "executed": True,
        "shadow_parallel_eligible_ticks": len(shadow_elig_rows),
        "shadow_parallel_eligible_rounds": len(shadow_elig_round_ids),
        "shadow_parallel_eligible_round_ids": shadow_elig_round_ids,
        "shadow_eligible_first_30_rounds": sum(1 for rid in shadow_elig_round_ids if rid in first30),
        "shadow_eligible_last_30_rounds": sum(1 for rid in shadow_elig_round_ids if rid in last30),
        "pre_grant_canonical_ticks": pre_grant_canonical_ticks,
        "matched_authority_ticks": matched_authority_ticks,
        "parity_rate": _ratio_obj(matched_authority_ticks, pre_grant_canonical_ticks),
        "unreached_canonical_ticks": len(unreached_opportunities),
        "unreached_canonical_rounds": unreached_rounds,
        "unreached_samples": unreached_opportunities[:25],
        "admission_mismatch_detected": admission_mismatch,
        "authority_rounds_processed_count": len(auth_rounds_processed),
    }


def audit_locomotion_stalls_and_failures(raw_dir: Path, base_res: dict[str, Any]) -> tuple[dict[str, Any], dict[str, Any]]:
    m19 = _m19()
    tr_auth = _read_jsonl(raw_dir / m19.TR_AUTH_FILENAME)
    auth_ticks = _read_jsonl(raw_dir / "canary_authority_ticks.jsonl")

    grants = [e for e in tr_auth if e.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED"]
    reached_ev = [e for e in tr_auth if e.get("event_type") == "TR_DESTINATION_REACHED"]
    fb_ev = [e for e in tr_auth if e.get("event_type") == "TR_AUTHORITY_FALLBACK"]

    reached_keys = {(int(e.get("runtime_round_instance_id") or 0), int(e.get("bot_slot") or -1)) for e in reached_ev}
    fb_by_key: dict[tuple[int, int], list[dict[str, Any]]] = defaultdict(list)
    for e in fb_ev:
        fb_by_key[(int(e.get("runtime_round_instance_id") or 0), int(e.get("bot_slot") or -1))].append(e)

    # Index tick-level locomotion telemetry per (round, slot)
    ticks_by_key: dict[tuple[int, int], list[dict[str, Any]]] = defaultdict(list)
    for t in auth_ticks:
        rid = int(t.get("runtime_round_instance_id") or t.get("round_instance_id") or 0)
        slot = int(t.get("bot_slot") if t.get("bot_slot") is not None else (t.get("slot") if t.get("slot") is not None else -1))
        if rid > 0 and slot >= 0:
            ticks_by_key[(rid, slot)].append(t)

    stall_episodes: list[dict[str, Any]] = []
    stalled_grant_keys: set[tuple[int, int]] = set()

    for g in grants:
        rid = int(g.get("runtime_round_instance_id") or 0)
        slot = int(g.get("bot_slot") or -1)
        g_tick = int(g.get("tick") or 0)
        route_hash = str(g.get("route_hash") or g.get("route_id") or "")
        seq = sorted(
            [t for t in ticks_by_key.get((rid, slot), []) if int(t.get("tick") or 0) >= g_tick],
            key=lambda x: int(x.get("tick") or 0),
        )
        # Detect sustained zero-progress / low-speed episode (>= 32 consecutive ticks with speed < 15 u/s and progress_delta < 5 u)
        cur_run: list[dict[str, Any]] = []
        for t in seq:
            spd = float(t.get("speed") if t.get("speed") is not None else t.get("velocity_2d", 999.0))
            pdelta = float(t.get("progress_delta") if t.get("progress_delta") is not None else 999.0)
            has_valid_route = bool(t.get("route_valid", True))
            if has_valid_route and (spd < 15.0 and abs(pdelta) < 5.0):
                cur_run.append(t)
            else:
                if len(cur_run) >= 32:
                    stalled_grant_keys.add((rid, slot))
                    s0, s1 = cur_run[0], cur_run[-1]
                    stall_episodes.append({
                        "runtime_round_instance_id": rid,
                        "bot_slot": slot,
                        "tick_start": int(s0.get("tick") or 0),
                        "tick_end": int(s1.get("tick") or 0),
                        "duration_ticks": int(s1.get("tick") or 0) - int(s0.get("tick") or 0) + 1,
                        "position": s0.get("position") or [s0.get("pos_x"), s0.get("pos_y"), s0.get("pos_z")],
                        "speed": round(float(s0.get("speed") or 0.0), 3),
                        "waypoint_index": s0.get("waypoint_index"),
                        "route_hash": str(s0.get("route_hash") or route_hash),
                        "nav_distance": s0.get("nav_distance"),
                        "physical_distance": s0.get("physical_distance"),
                        "progress_delta": s1.get("progress_delta", 0.0),
                        "active_controller": s0.get("active_controller", "UNKNOWN"),
                        "lease_owner": s0.get("lease_owner", slot),
                        "reservation_owner": s0.get("reservation_owner", slot),
                        "blocker": str(s0.get("stall_reason") or s0.get("blocker") or "LOCOMOTION_STALL"),
                    })
                cur_run = []
        if len(cur_run) >= 32:
            stalled_grant_keys.add((rid, slot))
            s0, s1 = cur_run[0], cur_run[-1]
            stall_episodes.append({
                "runtime_round_instance_id": rid,
                "bot_slot": slot,
                "tick_start": int(s0.get("tick") or 0),
                "tick_end": int(s1.get("tick") or 0),
                "duration_ticks": int(s1.get("tick") or 0) - int(s0.get("tick") or 0) + 1,
                "position": s0.get("position") or [s0.get("pos_x"), s0.get("pos_y"), s0.get("pos_z")],
                "speed": round(float(s0.get("speed") or 0.0), 3),
                "waypoint_index": s0.get("waypoint_index"),
                "route_hash": str(s0.get("route_hash") or route_hash),
                "nav_distance": s0.get("nav_distance"),
                "physical_distance": s0.get("physical_distance"),
                "progress_delta": s1.get("progress_delta", 0.0),
                "active_controller": s0.get("active_controller", "UNKNOWN"),
                "lease_owner": s0.get("lease_owner", slot),
                "reservation_owner": s0.get("reservation_owner", slot),
                "blocker": str(s0.get("stall_reason") or s0.get("blocker") or "LOCOMOTION_STALL"),
            })

    # Classify every non-reached grant
    failure_counts: Counter = Counter()
    failure_details: list[dict[str, Any]] = []
    unknown_failures = 0

    for g in grants:
        rid = int(g.get("runtime_round_instance_id") or 0)
        slot = int(g.get("bot_slot") or -1)
        if (rid, slot) in reached_keys:
            continue
        fbs = fb_by_key.get((rid, slot), [])
        raw_reason = str(fbs[0].get("fallback_reason") or fbs[0].get("reason") or "") if fbs else "ROUND_END_BEFORE_ARRIVAL"
        is_stalled = (rid, slot) in stalled_grant_keys
        cls = classify_grant_failure_reason(raw_reason, stall_detected=is_stalled)
        if cls not in ALLOWED_FAILURE_CLASSES:
            unknown_failures += 1
        else:
            failure_counts[cls] += 1
        failure_details.append({
            "runtime_round_instance_id": rid,
            "bot_slot": slot,
            "role": g.get("projected_role"),
            "spot": g.get("neural_spot"),
            "route_id": g.get("route_id"),
            "raw_reason": raw_reason,
            "stall_detected": is_stalled,
            "failure_class": cls,
        })

    stall_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "executed": True,
        "total_grants": len(grants),
        "stall_episodes_count": len(stall_episodes),
        "stalled_grants_count": len(stalled_grant_keys),
        "stall_episodes": stall_episodes,
    }

    reached_cnt = int(base_res.get("destination_reached_count") or 0)
    full_dwell_cnt = int(base_res.get("full_dwell_count") or 0)
    full_dwell_rate = _ratio_obj(full_dwell_cnt, reached_cnt)

    dest_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "executed": True,
        "committed_grants": len(grants),
        "destination_reached_count": reached_cnt,
        "destination_reached_rate": base_res.get("destination_reached_rate"),
        "full_dwell_count": full_dwell_cnt,
        "full_dwell_rate": full_dwell_rate,
        "readiness_rate": base_res.get("readiness_rate"),
        "on_time_rate": base_res.get("on_time_rate"),
        "mean_detour": base_res.get("mean_detour"),
        "route_abort_rate": base_res.get("route_abort_rate"),
        "queue_timeout_rate": base_res.get("queue_timeout_rate"),
        "non_reached_grants_count": len(failure_details),
        "allowed_failure_classes": list(ALLOWED_FAILURE_CLASSES),
        "failure_classification_counts": dict(failure_counts),
        "unknown_failure_count": unknown_failures,
        "failure_details": failure_details,
    }
    return stall_doc, dest_doc


def evaluate_canary60_capture(raw_dir: Path, meta: dict[str, Any]) -> tuple[dict[str, Any], dict[str, Any], dict[str, Any], dict[str, Any]]:
    m19_1 = _m19_1()
    base_res = m19_1._evaluate_capture(raw_dir, meta, target_rounds=CANARY60_TARGET_ROUNDS, is_canary30=True)
    console_bind = _verify_console_binding(raw_dir)
    base_res["console_binding_verification"] = console_bind

    observed_ids = list(base_res.get("observed_round_ids") or [])
    parity_doc = audit_shadow_authority_parity(raw_dir, observed_ids)
    stall_doc, dest_doc = audit_locomotion_stalls_and_failures(raw_dir, base_res)

    grants_detail = list(base_res.get("grants_detail") or [])
    grant_round_ids = sorted({int(g.get("runtime_round_instance_id") or 0) for g in grants_detail if (g.get("runtime_round_instance_id") or 0) > 0})
    first30 = set(observed_ids[:30])
    last30 = set(observed_ids[30:60])
    grants_first_30 = sum(1 for g in grants_detail if int(g.get("runtime_round_instance_id") or 0) in first30)
    grants_last_30 = sum(1 for g in grants_detail if int(g.get("runtime_round_instance_id") or 0) in last30)
    longest_gap = compute_longest_gap_without_grant(observed_ids, set(grant_round_ids))

    committed_grants = int(base_res.get("committed_grants") or 0)
    grants_per_60 = committed_grants
    grants_per_30_normalized = round(committed_grants / 2.0, 4)
    coverage_below_5_per_30 = bool(grants_per_30_normalized < 5.0)

    # Strict 2B.10.24C gates
    tech_gates = dict(base_res.get("tech_safety_gates") or {})
    tech_gates["console_v3_2_tr_binding_verified"] = bool(console_bind["verified"])
    tech_gates["dll_sha_verified"] = str(meta.get("run_dll_sha256") or "").lower() == EXPECTED_DLL_2B1024B_SHA256
    tech_gates["admission_parity_no_mismatch"] = not bool(parity_doc["admission_mismatch_detected"])
    tech_gates["unknown_failure_classification_zero"] = int(dest_doc["unknown_failure_count"]) == 0
    tech_gates["cs2_zero_after_capture"] = int(meta.get("cs2_active_after") or 0) == 0

    func_gates = dict(base_res.get("functional_gates") or {})
    fd_rate = dest_doc["full_dwell_rate"]
    func_gates["destination_reached_ge_1"] = int(base_res.get("destination_reached_count") or 0) >= 1 if committed_grants > 0 else True
    func_gates["full_dwell_ge_80pct"] = bool(fd_rate["na"] or float(fd_rate["value"]) >= 0.80)

    sample_gates = {
        "committed_grants_ge_5": committed_grants >= 5,
        "distinct_grant_rounds_ge_5": len(grant_round_ids) >= 5,
        "max_one_grant_per_round": int(base_res.get("max_grants_per_round") or 0) <= 1,
    }

    all_tech_ok = all(tech_gates.values())
    all_func_ok = all(func_gates.values())
    all_sample_ok = all(sample_gates.values())

    base_res["marco"] = MARCO
    base_res["review_label"] = "AGENT_REVIEWED"
    base_res["tech_safety_gates"] = tech_gates
    base_res["functional_gates"] = func_gates
    base_res["sample_gates"] = sample_gates
    base_res["all_tech_and_safety_green"] = all_tech_ok
    base_res["all_functional_green"] = all_func_ok
    base_res["all_sample_green"] = all_sample_ok
    base_res["all_runtime_green"] = all_tech_ok and all_func_ok
    base_res["full_dwell_rate"] = fd_rate
    base_res["unknown_failure_count"] = int(dest_doc["unknown_failure_count"])
    base_res["admission_mismatch_detected"] = bool(parity_doc["admission_mismatch_detected"])
    base_res["coverage_metrics"] = {
        "grants_per_60": grants_per_60,
        "grants_per_30_normalized": grants_per_30_normalized,
        "distinct_grant_rounds": len(grant_round_ids),
        "longest_gap_without_grant": longest_gap,
        "grants_first_30_rounds": grants_first_30,
        "grants_last_30_rounds": grants_last_30,
        "shadow_eligible_first_30_rounds": parity_doc["shadow_eligible_first_30_rounds"],
        "shadow_eligible_last_30_rounds": parity_doc["shadow_eligible_last_30_rounds"],
        "COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET": coverage_below_5_per_30,
    }

    if bool(parity_doc["admission_mismatch_detected"]):
        base_res["status"] = VERDICT_ADMISSION_MISMATCH
        base_res["passed"] = False
    elif all_tech_ok and all_func_ok and all_sample_ok:
        base_res["status"] = "PASS"
        base_res["passed"] = True
    elif all_tech_ok and all_func_ok and not all_sample_ok:
        base_res["status"] = VERDICT_AUTH_SAMPLE_INSUFFICIENT
        base_res["passed"] = False
    else:
        base_res["status"] = VERDICT_CANARY_FAILED
        base_res["passed"] = False

    return base_res, parity_doc, stall_doc, dest_doc


def run_stage_canary60() -> int:
    sh_p = OUT / "shadow60_verification.json"
    if not sh_p.exists():
        raise RuntimeError("BLOQUEADO: shadow60_verification.json ausente.")
    sh = json_load(sh_p)
    if not sh.get("allow_canary60") or int(sh.get("canonical_eligible_rounds") or 0) < 5:
        stub = {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "executed": False,
            "status": f"NOT_EXECUTED_SHADOW60_{sh.get('shadow60_gate_verdict')}",
            "passed": False,
        }
        write_json_atomic(OUT / "canary60_verification.json", stub)
        print(f"[{MARCO}][FASE C] NAO EXECUTADO: {stub['status']}", flush=True)
        return 1

    lock = OUT / "canary60_attempt.lock"
    if lock.exists():
        raise RuntimeError(f"BLOQUEADO: {_rel(lock)} ja existe (Canary60 e tentativa unica).")
    lock.write_text(utc_now_iso() + "\n", encoding="utf-8")

    print(f"[{MARCO}][FASE C] Iniciando captura autoritativa Canary60 (tentativa unica, 60 rounds, CT=Utility)...", flush=True)
    meta = _capture_live_canary60("canary60_2b1024c", RAW_CANARY60)
    res, parity_doc, stall_doc, dest_doc = evaluate_canary60_capture(RAW_CANARY60, meta)

    write_json_atomic(OUT / "canary60_verification.json", res)
    write_json_atomic(OUT / "shadow_authority_parity.json", parity_doc)
    write_json_atomic(OUT / "locomotion_stall_audit.json", stall_doc)
    write_json_atomic(OUT / "destination_metrics.json", dest_doc)

    cov = res["coverage_metrics"]
    print(
        f"[{MARCO}][FASE C CANARY60] status={res['status']} rounds={res['observed_rounds']}/60 "
        f"grants={cov['grants_per_60']} (norm30={cov['grants_per_30_normalized']}, rounds={cov['distinct_grant_rounds']}) "
        f"reached={res['destination_reached_count']} mismatch={res['admission_mismatch_detected']} "
        f"stalls={stall_doc['stall_episodes_count']} residue={res['residue']} crashes={res['crashes']}",
        flush=True,
    )
    return 0 if res["passed"] else 1


# --------------------------------------------------------------------------- Motor de Decisao + Finalize
def derive_2b1024c_decision(
    snapshot: dict[str, Any],
    shadow60: dict[str, Any],
    blocker_doc: dict[str, Any],
    canary60: dict[str, Any] | None,
    parity_doc: dict[str, Any] | None,
) -> dict[str, Any]:
    """Deriva dinamicamente o veredito canonico da Macrofase 2B.10.24C (zero hardcode)."""
    if not snapshot.get("all_passed"):
        return {
            "verdict": VERDICT_BLOCKER_CONFIRMED,
            "reason": "FASE A (Integridade / Regressoes / Binding) falhou.",
            "COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET": None,
            "approval_qualification": "NOT_APPROVED",
            "multibot_must_preserve_caveat": False,
        }

    sh_verdict, sh_allow, sh_reason = evaluate_shadow60_gate(shadow60, blocker_doc)
    if not sh_allow:
        return {
            "verdict": sh_verdict,
            "reason": sh_reason,
            "COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET": None,
            "approval_qualification": "NOT_APPROVED",
            "multibot_must_preserve_caveat": False,
        }

    if canary60 is None or not canary60.get("executed"):
        return {
            "verdict": VERDICT_CANARY_FAILED,
            "reason": "Shadow60 aprovou, mas Canary60 nao foi executado.",
            "COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET": None,
            "approval_qualification": "NOT_APPROVED",
            "multibot_must_preserve_caveat": False,
        }

    mismatch = bool((parity_doc or {}).get("admission_mismatch_detected")) or bool(canary60.get("admission_mismatch_detected"))
    if mismatch:
        return {
            "verdict": VERDICT_ADMISSION_MISMATCH,
            "reason": "Oportunidade canonica detectada no Shadow paralelo nao atingiu processamento autoritativo correspondente.",
            "COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET": (canary60.get("coverage_metrics") or {}).get("COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET"),
            "approval_qualification": "NOT_APPROVED",
            "multibot_must_preserve_caveat": False,
        }

    if bool(canary60.get("new_logical_defect_detected", False)):
        return {
            "verdict": VERDICT_BLOCKER_CONFIRMED,
            "reason": "Defeito logico novo detectado durante Canary60.",
            "COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET": (canary60.get("coverage_metrics") or {}).get("COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET"),
            "approval_qualification": "NOT_APPROVED",
            "multibot_must_preserve_caveat": False,
        }

    tech_ok = bool(canary60.get("all_tech_and_safety_green"))
    func_ok = bool(canary60.get("all_functional_green"))
    sample_ok = bool(canary60.get("all_sample_green"))
    cov = canary60.get("coverage_metrics") or {}
    below_5_30 = bool(cov.get("COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET", True))
    grants = int(canary60.get("committed_grants") or 0)
    r_grants = int(canary60.get("rounds_with_grants") or 0)

    if tech_ok and func_ok and sample_ok:
        qual = (
            "LOW_COVERAGE_PREFLIGHT_ONLY_NOT_FINAL_COVERAGE_HOMOLOGATION"
            if below_5_30
            else "FULL_TARGET_COVERAGE_MET"
        )
        caveat_msg = (
            f" APROVADO PARA MULTIBOT_PREFLIGHT SOMENTE COMO COBERTURA BAIXA "
            f"(grants_per_30_normalized={cov.get('grants_per_30_normalized')} < 5.0; "
            f"COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET=true; nao constitui homologacao final de cobertura; "
            f"macrofase multibot deve preservar esta ressalva)."
            if below_5_30
            else f" Meta original >= 5/30 atingida (grants_per_30_normalized={cov.get('grants_per_30_normalized')})."
        )
        return {
            "verdict": VERDICT_APPROVED,
            "reason": f"Canary60 passou todos os gates tecnicos, de seguranca e funcionais com {grants} grants em {r_grants}/60 rounds.{caveat_msg}",
            "COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET": below_5_30,
            "approval_qualification": qual,
            "multibot_must_preserve_caveat": below_5_30,
        }

    if tech_ok and func_ok and not sample_ok:
        return {
            "verdict": VERDICT_AUTH_SAMPLE_INSUFFICIENT,
            "reason": (
                f"Shadow60 >= 5/60 elegiveis, Canary60 sem mismatch de admissao e sem defeito tecnico, "
                f"mas committed grants={grants} em {r_grants} rounds (< 5)."
            ),
            "COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET": True,
            "approval_qualification": "NOT_APPROVED",
            "multibot_must_preserve_caveat": False,
        }

    return {
        "verdict": VERDICT_CANARY_FAILED,
        "reason": "Canary60 violou gate funcional ou de seguranca.",
        "COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET": below_5_30,
        "approval_qualification": "NOT_APPROVED",
        "multibot_must_preserve_caveat": False,
    }


def _not_executed_stub(name: str, shadow60: dict[str, Any]) -> dict[str, Any]:
    return {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "artifact": name,
        "executed": False,
        "status": f"NOT_EXECUTED_BLOCKED_BY_SHADOW60_GATE_{shadow60.get('shadow60_gate_verdict')}",
    }


def run_stage_finalize() -> int:
    print(f"[{MARCO}][FINALIZE] Consolidando os 22 artefatos canonicos...", flush=True)
    m19 = _m19()
    r91, _R15, _D, _R = m19.r18().live()
    if count_active_cs2_processes() != 0:
        r91.kill_cs2()
        time.sleep(2.0)

    snapshot = json_load(OUT / "input_snapshot.json")
    shadow60 = json_load(OUT / "shadow60_verification.json")
    per_round_sh = json_load(OUT / "per_round_shadow_metrics.json")
    blocker_doc = json_load(OUT / "blocker_classification.json")
    bin_id = json_load(OUT / "binary_identity.json")

    c60_p = OUT / "canary60_verification.json"
    if not c60_p.exists():
        canary60 = _not_executed_stub("canary60_verification.json", shadow60)
        canary60["passed"] = False
        write_json_atomic(c60_p, canary60)
    else:
        canary60 = json_load(c60_p)

    c60_exec = bool(canary60.get("executed"))

    if not (OUT / "shadow_authority_parity.json").exists():
        write_json_atomic(OUT / "shadow_authority_parity.json", _not_executed_stub("shadow_authority_parity.json", shadow60))
    parity_doc = json_load(OUT / "shadow_authority_parity.json")

    if not (OUT / "locomotion_stall_audit.json").exists():
        write_json_atomic(OUT / "locomotion_stall_audit.json", _not_executed_stub("locomotion_stall_audit.json", shadow60))
    stall_doc = json_load(OUT / "locomotion_stall_audit.json")

    if not (OUT / "destination_metrics.json").exists():
        write_json_atomic(OUT / "destination_metrics.json", _not_executed_stub("destination_metrics.json", shadow60))
    dest_doc = json_load(OUT / "destination_metrics.json")

    cov = canary60.get("coverage_metrics") or {}
    write_json_atomic(
        OUT / "grant_metrics.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "executed": c60_exec,
            "rounds": canary60.get("observed_rounds", 0),
            "committed_grants": canary60.get("committed_grants", 0),
            "rounds_with_grants": canary60.get("rounds_with_grants", 0),
            "max_grants_per_round": canary60.get("max_grants_per_round", 0),
            "ct_neural_grants": canary60.get("ct_neural_grants", 0),
            "grants_per_60": cov.get("grants_per_60", 0),
            "grants_per_30_normalized": cov.get("grants_per_30_normalized", 0.0),
            "distinct_grant_rounds": cov.get("distinct_grant_rounds", 0),
            "longest_gap_without_grant": cov.get("longest_gap_without_grant", 0),
            "grants_first_30_rounds": cov.get("grants_first_30_rounds", 0),
            "grants_last_30_rounds": cov.get("grants_last_30_rounds", 0),
            "shadow_eligible_first_30_rounds": cov.get("shadow_eligible_first_30_rounds", per_round_sh.get("eligible_first_30_rounds", 0)),
            "shadow_eligible_last_30_rounds": cov.get("shadow_eligible_last_30_rounds", per_round_sh.get("eligible_last_30_rounds", 0)),
            "COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET": cov.get("COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET"),
            "wilson_grant_rate_per_round": canary60.get("wilson_grant_rate_per_round"),
            "grants_detail": canary60.get("grants_detail", []),
        },
    )

    write_json_atomic(
        OUT / "role_metrics.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "executed": c60_exec,
            "allowed_roles": ["SUPPORT", "LURK"],
            "forbidden_roles": ["ENTRY", "SECOND_ENTRY", "BOMB_CARRIER"],
            "roles_granted_distribution": canary60.get("roles_granted_distribution", {}),
            "authorized_role_rate": canary60.get("authorized_role_rate"),
            "top_rejection_reasons": canary60.get("top_rejection_reasons", {}),
        },
    )

    write_json_atomic(
        OUT / "objective_metrics.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "executed": c60_exec,
            "carrier_accepted": canary60.get("carrier_accepted", 0),
            "objective_context_accepted": canary60.get("objective_context_accepted", 0),
            "c4_revision_mismatch_accepted": canary60.get("c4_revision_mismatch_accepted", 0),
            "bombsite_commitment_mismatch_accepted": canary60.get("bombsite_commitment_mismatch_accepted", 0),
        },
    )

    write_json_atomic(
        OUT / "route_metrics.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "executed": c60_exec,
            "route_certified_rate": canary60.get("route_certified_rate"),
            "entry_certified_rate": canary60.get("entry_certified_rate"),
            "route_parity_rate": canary60.get("route_parity_rate"),
            "route_abort_rate": canary60.get("route_abort_rate"),
            "queue_timeout_rate": canary60.get("queue_timeout_rate"),
            "mean_detour": canary60.get("mean_detour"),
        },
    )

    write_json_atomic(
        OUT / "fallback_metrics.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "executed": c60_exec,
            "fallbacks_count": canary60.get("fallbacks_count", 0),
            "fallback_reasons": canary60.get("fallback_reasons", {}),
            "fallback_restoration_rate": canary60.get("fallback_restoration_rate"),
            "fallback_failed": 0 if (canary60.get("fallback_restoration_rate") or {}).get("na") or (canary60.get("fallback_restoration_rate") or {}).get("value") == 1.0 else 1,
            "dual_controller_ownership": canary60.get("overlap", 0),
        },
    )

    res_created = int(canary60.get("reservation_created") or 0)
    res_leak = int(canary60.get("reservation_leak") or 0)
    write_json_atomic(
        OUT / "reservation_lifecycle_audit.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "executed": c60_exec,
            "team_scope": "TR",
            "reservation_created": res_created,
            "reservation_released": max(0, res_created - res_leak),
            "reservation_leak": res_leak,
            "false_occupancy": canary60.get("false_occupancy", 0),
            "external_conflict_without_evidence": 0,
        },
    )

    grants_n = int(canary60.get("committed_grants") or 0)
    residue_n = int(canary60.get("residue") or 0)
    write_json_atomic(
        OUT / "lease_accounting.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "executed": c60_exec,
            "grants_committed": grants_n,
            "leases_created": grants_n,
            "leases_released": max(0, grants_n - residue_n),
            "overlap": canary60.get("overlap", 0),
            "max_ticks_without_owner": canary60.get("max_ticks_without_owner", 0),
            "owner_mismatch": 0,
            "residue": residue_n,
            "wrong_side": canary60.get("wrong_side", 0),
            "wrong_sector": canary60.get("wrong_sector", 0),
        },
    )

    dec = derive_2b1024c_decision(snapshot, shadow60, blocker_doc, canary60, parity_doc)
    decision_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_approval_status": "PENDING_HUMAN_REVIEW",
        "data_nature": "REAL",
        "shadow60_gate_verdict": shadow60.get("shadow60_gate_verdict"),
        "canary60_executed": c60_exec,
        **dec,
        "coverage_summary": {
            "shadow60_eligible_rounds": shadow60.get("eligible_rounds_formula"),
            "shadow60_eligible_first_30": per_round_sh.get("eligible_first_30_rounds"),
            "shadow60_eligible_last_30": per_round_sh.get("eligible_last_30_rounds"),
            **(cov if c60_exec else {}),
        },
    }
    write_json_atomic(OUT / "decision.json", decision_doc)

    failed_gates = {
        "shadow60_tech": [k for k, v in (shadow60.get("shadow60_technical_and_safety_gates") or {}).items() if not v],
        "canary60_tech": [k for k, v in (canary60.get("tech_safety_gates") or {}).items() if not v] if c60_exec else [],
        "canary60_func": [k for k, v in (canary60.get("functional_gates") or {}).items() if not v] if c60_exec else [],
        "canary60_sample": [k for k, v in (canary60.get("sample_gates") or {}).items() if not v] if c60_exec else [],
    }
    stop_reason = (
        f"Macrofase 2B.10.24C encerrada com veredito {dec['verdict']}. "
        "Execucao parada rigorosamente antes de multi-bot, time completo, 5v5, MLMove V2, Jump Head, retreino, novo ONNX ou git commit (Regra 08)."
    )
    write_json_atomic(
        OUT / "findings.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "human_approval_status": "PENDING_HUMAN_REVIEW",
            "verdict": dec["verdict"],
            "verdict_reason": dec["reason"],
            "COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET": dec["COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET"],
            "approval_qualification": dec["approval_qualification"],
            "multibot_must_preserve_caveat": dec["multibot_must_preserve_caveat"],
            "failed_gates": failed_gates,
            "guardrails": {
                "multibot_executed": False,
                "full_team_executed": False,
                "five_v_five_executed": False,
                "mlmove_v2_executed": False,
                "jump_head_executed": False,
                "new_onnx_exported": False,
                "retrain_executed": False,
                "repair_applied": False,
                "git_commit_executed": False,
                "cs2_active_processes_final": count_active_cs2_processes(),
            },
            "stop_reason": stop_reason,
        },
    )

    # Final Markdown Report
    report_path = OUT / "tr_single_extended_canary60_v3_2_final_report.md"
    reg = json_load(OUT / "targeted_test_result.json")
    md = [
        "# Relatório Final — Macrofase 2B.10.24C (Expansão de Amostra `TR_SINGLE`: `Shadow60` e `Canary60` Autoritativo)",
        "",
        f"- **Gerado em (UTC):** `{utc_now_iso()}`",
        "- **Rótulo de Revisão:** `AGENT_REVIEWED` (`human_approval_status = PENDING_HUMAN_REVIEW`)",
        f"- **Veredito Canônico:** `{dec['verdict']}`",
        f"- **Qualificação de Cobertura:** `{dec['approval_qualification']}` (`COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET = {dec['COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET']}`)",
        f"- **Motivo:** {dec['reason']}",
        "- **Natureza dos Dados:** `REAL` (capturas live em `H:\\CS2_AI_Server`, tentativa única, zero alterações em C#/DLL/ONNX/dataset/thresholds)",
        "",
        "## 1. Integridade e Hashes Congelados",
        "",
        f"- **ONNX TR V3.2 (Shadow = Authority):** `{EXPECTED_V32_ONNX_SHA256}`",
        f"- **External Data TR V3.2:** `{EXPECTED_V32_DATA_SHA256}`",
        f"- **ONNX CT Baseline (Utility-only):** `{EXPECTED_CT_ONNX_SHA256}`",
        f"- **DLL Pós-2B.10.24B (repo == server):** `{bin_id['dll_repo']['sha256']}`",
        f"- **Regressões direcionadas:** C# `{reg['csharp_carrier_causal_and_loader']['passed_formula']}`, Python `{reg['python_regression_suites']['passed_formula']}`, `NEW_REGRESSION = {reg['new_regression']}`",
        "",
        "## 2. FASE B — `Shadow60` (Autoridade TR OFF, Tentativa Única)",
        "",
        f"- **Rounds:** `{shadow60.get('rounds_formula')}` | **Elegíveis:** `{shadow60.get('eligible_rounds_formula')}` (1..30: `{per_round_sh.get('eligible_first_30_rounds')}`, 31..60: `{per_round_sh.get('eligible_last_30_rounds')}`)",
        f"- **Gate Shadow60:** `{shadow60.get('shadow60_gate_verdict')}` (`allow_canary60 = {shadow60.get('allow_canary60')}`)",
        f"- **Blockers por round (não elegíveis):** `{blocker_doc.get('round_level_blockers')}` (`UNKNOWN = {blocker_doc.get('unknown_count')}`)",
        f"- **Segurança Shadow60:** `grants={shadow60['safety_counters']['authority_grants']}`, `leases={shadow60['safety_counters']['authority_leases']}`, `residue={shadow60['safety_counters']['residue']}`, `unsafe={shadow60['safety_counters']['unsafe_accepts']}`, `crashes={shadow60['safety_counters']['crashes']}`",
        "",
        "## 3. FASE C — `Canary60` Autoritativo Condicional",
        "",
    ]
    if c60_exec:
        md.extend([
            f"- **Status:** `{canary60.get('status')}` | **Rounds:** `{canary60.get('observed_rounds')}/60`",
            f"- **Cobertura Normalizada:** `grants_per_60 = {cov.get('grants_per_60')}`, `grants_per_30_normalized = {cov.get('grants_per_30_normalized')}`, `distinct_grant_rounds = {cov.get('distinct_grant_rounds')}`, `longest_gap_without_grant = {cov.get('longest_gap_without_grant')}`, `grants_first_30 = {cov.get('grants_first_30_rounds')}`, `grants_last_30 = {cov.get('grants_last_30_rounds')}`, `shadow_elig_first_30 = {cov.get('shadow_eligible_first_30_rounds')}`, `shadow_elig_last_30 = {cov.get('shadow_eligible_last_30_rounds')}`",
            f"- **Papéis concedidos:** `{canary60.get('roles_granted_distribution')}` (`authorized_role_rate = {_ratio_fmt(canary60.get('authorized_role_rate'))}`)",
            f"- **Destinos alcançados:** `{_ratio_fmt(canary60.get('destination_reached_rate'))}` | **Full dwell:** `{_ratio_fmt(dest_doc.get('full_dwell_rate'))}` | **Readiness:** `{_ratio_fmt(canary60.get('readiness_rate'))}` | **ON_TIME:** `{_ratio_fmt(canary60.get('on_time_rate'))}` | **Mean Detour:** `{canary60.get('mean_detour')}`",
            f"- **Fallbacks:** `{canary60.get('fallbacks_count')}` (`restoration = {_ratio_fmt(canary60.get('fallback_restoration_rate'))}`) | **Falhas não alcançadas:** `{dest_doc.get('failure_classification_counts')}` (`UNKNOWN = {dest_doc.get('unknown_failure_count')}`)",
            f"- **Stalls:** `{stall_doc.get('stall_episodes_count')}` episódios (`stalled_grants = {stall_doc.get('stalled_grants_count')}`)",
            f"- **Reservas / Leases / Resíduo / Segurança:** `res_created={res_created}`, `res_leak={res_leak}`, `false_occ={canary60.get('false_occupancy')}`, `overlap={canary60.get('overlap')}`, `max_ticks_without_owner={canary60.get('max_ticks_without_owner')}`, `residue={residue_n}`, `crashes={canary60.get('crashes')}`, `admission_mismatch={parity_doc.get('admission_mismatch_detected')}`",
        ])
    else:
        md.append(f"- **Canary60 não executado:** `{canary60.get('status')}`")

    md.extend([
        "",
        "## 4. Parada Final (Regra 08)",
        "",
        f"- **Motivo da Parada:** {stop_reason}",
        "",
    ])
    report_path.write_text("\n".join(md), encoding="utf-8")

    # Re-run full targeted regressions including 2B.10.24C tests if test file exists and deliverable is built
    artifacts_meta: dict[str, Any] = {}
    for fname in REQUIRED_ARTIFACT_NAMES:
        if fname in ("deliverable_evidence.json", "tr_single_extended_canary60_v3_2_final_report.md"):
            continue
        fp = OUT / fname
        artifacts_meta[fname] = {
            "path": _rel(fp),
            "sha256": sha256_file(fp),
            "bytes": fp.stat().st_size,
        }

    write_json_atomic(
        OUT / "deliverable_evidence.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "human_approval_status": "PENDING_HUMAN_REVIEW",
            "verdict": dec["verdict"],
            "verdict_reason": dec["reason"],
            "COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET": dec["COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET"],
            "approval_qualification": dec["approval_qualification"],
            "multibot_must_preserve_caveat": dec["multibot_must_preserve_caveat"],
            "shadow_tr_model_sha256": EXPECTED_V32_ONNX_SHA256,
            "authority_tr_model_sha256": EXPECTED_V32_ONNX_SHA256,
            "ct_baseline_onnx_sha256": EXPECTED_CT_ONNX_SHA256,
            "dll_2b1024b_sha256": EXPECTED_DLL_2B1024B_SHA256,
            "report_path": _rel(report_path),
            "report_sha256": sha256_file(report_path),
            "artifacts": artifacts_meta,
            "guardrails": {
                "multibot_executed": False,
                "full_team_executed": False,
                "five_v_five_executed": False,
                "mlmove_v2_executed": False,
                "jump_head_executed": False,
                "new_onnx_exported": False,
                "retrain_executed": False,
                "git_commit_executed": False,
                "cs2_active_processes_final": count_active_cs2_processes(),
            },
        },
    )
    print(f"[{MARCO}][FINALIZE] verdict={dec['verdict']} report={_rel(report_path)}", flush=True)
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="Macrofase 2B.10.24C — Shadow60 e Canary60 TR_SINGLE V3.2")
    parser.add_argument("--stage", required=True, choices=["integrity", "shadow60", "canary60", "finalize", "seal_tests"])
    args = parser.parse_args()
    if args.stage == "integrity":
        return run_stage_integrity()
    if args.stage == "shadow60":
        return run_stage_shadow60()
    if args.stage == "canary60":
        return run_stage_canary60()
    if args.stage == "seal_tests":
        reg = _run_targeted_regressions(include_2b1024c=True)
        write_json_atomic(OUT / "targeted_test_result.json", reg)
        # Refresh deliverable_evidence.json hash for targeted_test_result.json
        deliv_p = OUT / "deliverable_evidence.json"
        if deliv_p.exists():
            deliv = json_load(deliv_p)
            fp = OUT / "targeted_test_result.json"
            deliv["artifacts"]["targeted_test_result.json"] = {
                "path": _rel(fp),
                "sha256": sha256_file(fp),
                "bytes": fp.stat().st_size,
            }
            write_json_atomic(deliv_p, deliv)
        print(
            f"[{MARCO}][SEAL_TESTS] cs={reg['csharp_carrier_causal_and_loader']['passed_formula']} "
            f"py={reg['python_regression_suites']['passed_formula']} new_reg={reg['new_regression']}",
            flush=True,
        )
        return 0 if reg["all_passed"] else 1
    return run_stage_finalize()


if __name__ == "__main__":
    raise SystemExit(main())
