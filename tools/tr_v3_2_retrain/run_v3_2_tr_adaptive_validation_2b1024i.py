"""Macrofase 2B.10.24I — TR_SINGLE Adaptive Validation, Root-Cause and Conditional Repair."""

from __future__ import annotations

import argparse
import json
import math
import re
import shutil
import subprocess
import sys
import time
from collections import Counter, defaultdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

from tools.mlmove_pipeline.source_rcon import SourceRcon
from tools.tr_v3_1_retrain import (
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
    V3_2_ONNX_DATA_PATH,
    V3_2_ONNX_PATH,
    V3_BASELINE_ONNX_PATH,
)
from tools.tr_v3_2_retrain.audit_tr_occupancy_2b1024h import audit_case
from tools.tr_v3_2_retrain.run_v3_2_tr_a_ramp_resolution_2b1024g import (
    _audit_a_ramp_and_area743_from_logs,
    _build_capture_env,
)
from tools.tr_v3_2_retrain.run_v3_2_tr_extended_canary60_2b1024c import (
    MAX_WAIT_60_S,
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
    TRX_DIR,
    _m19,
    _m19_1,
    _parse_trx,
    _verify_console_binding,
    _verify_cs_wiring_parity,
)
from tools.tr_v3_2_retrain.shadow_and_finalize_v32 import _read_jsonl

MARCO = "2B.10.24I"
OUT_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "tr_single_adaptive_validation_2b1024i_v1"
)
RAW_PREFLIGHT = OUT_DIR / "raw_preflight"
RAW_INITIAL = OUT_DIR / "raw_initial"
RAW_PREFLIGHT_REPAIRED = OUT_DIR / "raw_preflight_repaired"
RAW_FINAL = OUT_DIR / "raw_final"

H24_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "tr_single_occupancy_finalization_2b1024h_v1"
)
MAP_PROFILE = REPO_ROOT / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json"

EXPECTED_DLL_2B1024H_SHA256 = "d88db416f7d4d2c13a807d862184f9727476bb947072f86610a37dd49805cc2c"

ADAPTIVE_TARGET_ROUNDS = 180
MAXROUNDS_CVAR_ADAPTIVE = 220
REQUIRED_CVARS = {
    "mp_maxrounds": "220",
    "mp_match_can_clinch": "0",
    "mp_winlimit": "0",
    "mp_halftime": "0",
    "mp_overtime_enable": "0",
}
ADAPTIVE_MAX_WAIT_S = 14400
REQUIRED_CONTROLLABLE_SUPPORT = 10

VERDICT_APPROVED = "POSITIONING_V3_TR_SINGLE_CANARY_APPROVED_FOR_MULTIBOT_PREFLIGHT"
VERDICT_SAMPLE_INSUFFICIENT = "POSITIONING_V3_TR_CONTROLLABLE_SAMPLE_INSUFFICIENT"
VERDICT_CONTROLLABLE_FAILED = "POSITIONING_V3_TR_CONTROLLABLE_EXECUTION_FAILED"
VERDICT_NO_SINGLE_ROOT = "POSITIONING_V3_TR_CONTROLLABLE_EXECUTION_FAILED_NO_SINGLE_ROOT_CAUSE"
VERDICT_DEFECT_CONFIRMED = "POSITIONING_V3_TR_EXECUTION_DEFECT_CONFIRMED"
VERDICT_REPAIR_FAILED = "POSITIONING_V3_TR_EXECUTION_REPAIR_FAILED"
VERDICT_INCONCLUSIVE = "POSITIONING_V3_TR_EXECUTION_AUDIT_INCONCLUSIVE"

ALLOWED_CAUSAL_EXCLUSIONS = frozenset({
    "CONTACT_INTERRUPTION",
    "DAMAGE_INTERRUPTION",
    "TR_PLANT_INTENT_ACTIVE",
    "TR_BOMB_DROPPED_RESPONSIBILITY",
    "OBJECTIVE_REVISION",
    "C4_REVISION",
})

RCON_PASSWORD = "csbot_2b1024i"
SERVER_CFG_DIR = Path(r"H:\CS2_AI_Server\game\csgo\cfg")
ADAPTIVE_CFG_FILENAME = "csbot_adaptive_2b1024i.cfg"
ADAPTIVE_CFG_PATH = SERVER_CFG_DIR / ADAPTIVE_CFG_FILENAME
EXPECTED_SERVER_CFG_SHA256 = {
    "gamemode_competitive.cfg": "925ab200b3b3ea50e7d607d1e5d86e057816faa9c25ed39dd1ca6a61b2fd888d",
    "gamemode_competitive_server.cfg": "c2ba8210f6309339e9ace9fbefb16be40bcfc21c432c8eb0463293973e74aa17",
    "server.cfg": "b909bc7258440c5ebef5435761bf17af58e8d4ac64c0e4e2cbafe8a248ca762d",
    "ai_competitive.cfg": "c9dda7751ff1cf80f69dd1b790028468997e569687045e28a49f3ac71e8daa4d",
}


def _wilson_95(successes: int, total: int) -> dict[str, Any]:
    if total <= 0:
        return {"n": 0, "k": 0, "p": None, "low": None, "high": None, "na": True}
    z = 1.959963984540054
    p = successes / total
    denom = 1.0 + (z * z) / total
    center = (p + (z * z) / (2.0 * total)) / denom
    half = (z * math.sqrt((p * (1.0 - p) + (z * z) / (4.0 * total)) / total)) / denom
    return {
        "n": total,
        "k": successes,
        "p": round(p, 6),
        "low": round(max(0.0, center - half), 6),
        "high": round(min(1.0, center + half), 6),
        "na": False,
    }


def _parse_iso_epoch(ts: str | None) -> float | None:
    if not ts:
        return None
    s = str(ts).strip()
    if s.endswith("Z"):
        s = s[:-1] + "+00:00"
    try:
        dt = datetime.fromisoformat(s)
        if dt.tzinfo is None:
            dt = dt.replace(tzinfo=timezone.utc)
        return dt.timestamp()
    except Exception:
        return None


def _verify_frozen_models_and_contract_inputs(expected_dll_sha: str | None = None) -> dict[str, Any]:
    repo_dll = sha256_file(REPO_DLL_PATH)
    srv_dll = sha256_file(SERVER_DLL_PATH)
    exp_dll = expected_dll_sha or EXPECTED_DLL_2B1024H_SHA256
    checks = {
        "repo_dll_sha256": repo_dll,
        "server_dll_sha256": srv_dll,
        "expected_dll_sha256": exp_dll,
        "dll_match": (repo_dll == srv_dll == exp_dll),
        "server_v32_onnx_sha256": sha256_file(SERVER_V32_ONNX),
        "repo_v32_onnx_sha256": sha256_file(V3_2_ONNX_PATH),
        "expected_v32_onnx_sha256": EXPECTED_V32_ONNX_SHA256,
        "v32_onnx_match": (sha256_file(SERVER_V32_ONNX) == sha256_file(V3_2_ONNX_PATH) == EXPECTED_V32_ONNX_SHA256),
        "server_v32_data_sha256": sha256_file(SERVER_V32_DATA),
        "repo_v32_data_sha256": sha256_file(V3_2_ONNX_DATA_PATH),
        "expected_v32_data_sha256": EXPECTED_V32_DATA_SHA256,
        "v32_data_match": (sha256_file(SERVER_V32_DATA) == sha256_file(V3_2_ONNX_DATA_PATH) == EXPECTED_V32_DATA_SHA256),
        "server_ct_onnx_sha256": sha256_file(SERVER_CT_ONNX),
        "repo_ct_onnx_sha256": sha256_file(V3_BASELINE_ONNX_PATH),
        "expected_ct_onnx_sha256": EXPECTED_CT_ONNX_SHA256,
        "ct_onnx_match": (sha256_file(SERVER_CT_ONNX) == sha256_file(V3_BASELINE_ONNX_PATH) == EXPECTED_CT_ONNX_SHA256),
        "manifest_sha256": sha256_file(REPO_V32_ART_DIR / "frozen_dataset_manifest_v32.json"),
        "expected_manifest_sha256": EXPECTED_DATASET_MANIFEST_SHA256,
        "manifest_match": sha256_file(REPO_V32_ART_DIR / "frozen_dataset_manifest_v32.json") == EXPECTED_DATASET_MANIFEST_SHA256,
    }
    if not (
        checks["dll_match"]
        and checks["v32_onnx_match"]
        and checks["v32_data_match"]
        and checks["ct_onnx_match"]
        and checks["manifest_match"]
    ):
        raise RuntimeError(f"Binarios/modelos/manifest divergentes do estado congelado: {checks}")
    return checks


def _verify_2b1024h_intact() -> dict[str, Any]:
    deliv_p = H24_DIR / "deliverable_evidence.json"
    if not deliv_p.exists():
        return {"present": False, "intact": False, "mismatches": ["DELIVERABLE_MISSING"]}
    doc = json_load(deliv_p)
    mismatches: list[str] = []
    for k, entry in (doc.get("artifacts") or {}).items():
        fp = REPO_ROOT / str(entry.get("path") or "")
        if not fp.exists() or sha256_file(fp) != str(entry.get("sha256") or ""):
            mismatches.append(k)
    rep_p = REPO_ROOT / str(doc.get("report_path") or "")
    if not rep_p.exists() or sha256_file(rep_p) != str(doc.get("report_sha256") or ""):
        mismatches.append("final_report")
    return {
        "present": True,
        "path": _rel(deliv_p),
        "sha256": sha256_file(deliv_p),
        "verdict": doc.get("verdict"),
        "mismatches": mismatches,
        "intact": len(mismatches) == 0,
    }


def _run_phase_a_regressions() -> dict[str, Any]:
    TRX_DIR.mkdir(parents=True, exist_ok=True)
    trx_path = TRX_DIR / "phase_a_2b1024i_regressions.trx"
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
    ])
    cs_cmd = [
        "dotnet",
        "test",
        "tests/CsBotManager.Tests/CsBotManager.Tests.csproj",
        "-c",
        "Release",
        "--no-build",
        "--filter",
        flt,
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
        "schema_version": "phase_a_regressions_2b1024i_v1",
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


def _write_execution_gate_contract() -> Path:
    contract = {
        "schema_version": "execution_gate_contract_2b1024i_v1",
        "macrophase": MARCO,
        "pre_registered_before_initial_capture": True,
        "adaptive_max_rounds": ADAPTIVE_TARGET_ROUNDS,
        "cvar_override": {
            "mp_maxrounds": int(REQUIRED_CVARS["mp_maxrounds"]),
            "mp_match_can_clinch": int(REQUIRED_CVARS["mp_match_can_clinch"]),
            "mp_winlimit": int(REQUIRED_CVARS["mp_winlimit"]),
            "mp_halftime": int(REQUIRED_CVARS["mp_halftime"]),
            "mp_overtime_enable": int(REQUIRED_CVARS["mp_overtime_enable"]),
        },
        "early_stop_conditions": [
            "CONDITION_1_CONTROLLABLE_SUPPORT_GE_10",
            "CONDITION_2_REPEATABLE_DEFECT_GE_2 (initial capture only; rigorous provisional forensic match required)",
            "CONDITION_3_MAX_180_ROUNDS",
        ],
        "condition_2_non_trigger_classes": [
            "VALID_PERSISTENT_OCCUPANCY",
            "VALID_EXTERNAL_CAUSAL_INTERRUPTION",
            "VALID_FAIL_CLOSED_FALLBACK",
            "CONTACT_INTERRUPTION",
            "DAMAGE_INTERRUPTION",
            "TR_PLANT_INTENT_ACTIVE",
            "TR_BOMB_DROPPED_RESPONSIBILITY",
            "OBJECTIVE_REVISION",
            "C4_REVISION",
            "PENDING_FORENSIC_CLASSIFICATION",
        ],
        "allowed_causal_exclusions": sorted(ALLOWED_CAUSAL_EXCLUSIONS),
        "prohibited_exclusions": [
            "SPOT_OCCUPIED",
            "ROUTE_TIMEOUT",
            "ROUTE_ABORT",
            "RECOVERY_EXHAUSTED",
            "NEURAL_LOCAL_RECOVERY_EXHAUSTED",
            "QUEUE_TIMEOUT",
            "LOCOMOTION_STALL",
            "LEASE_FAILURE",
            "RESERVATION_FAILURE",
            "OWNER_MISMATCH",
        ],
        "final_gates": {
            "committed_grants_min": 5,
            "distinct_grant_rounds_min": 5,
            "controllable_support_min": REQUIRED_CONTROLLABLE_SUPPORT,
            "controllable_success_min": 0.80,
            "destination_reached_min": 1,
            "fail_closed_safety_exact": 1.0,
            "full_dwell_min": 0.80,
            "readiness_exact": 1.0,
            "on_time_min": 0.70,
            "mean_official_detour_max": 1.20,
            "false_transient_occupancy_max": 0,
            "wall_loop_max": 0,
            "stalls_max": 0,
            "leases_reservations_balanced_exact": 1.0,
            "unsafe_max": 0,
            "overlap_max": 0,
            "residue_max": 0,
            "crashes_max": 0,
        },
    }
    p = OUT_DIR / "execution_gate_contract_2b1024i.json"
    write_json_atomic(p, contract)
    return p


def run_integrity() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    m19 = _m19()
    r91, _r15, _d, _r = m19.r18().live()
    cs2_before = count_active_cs2_processes()
    if cs2_before != 0:
        r91.kill_cs2()
        time.sleep(2.0)
    cs2_after = count_active_cs2_processes()

    bins = _verify_frozen_models_and_contract_inputs(EXPECTED_DLL_2B1024H_SHA256)
    prot_core = verify_protected_hashes(BASE_PROTECTED_HASHES_JSON)
    prot_hist = m19.r7().verify_protected_and_historical_hashes()
    h24_intact = _verify_2b1024h_intact()
    wiring = _verify_cs_wiring_parity()
    reg_res = _run_phase_a_regressions()
    contract_p = _write_execution_gate_contract()

    passed = bool(
        cs2_after == 0
        and bins["dll_match"]
        and bins["v32_onnx_match"]
        and bins["v32_data_match"]
        and bins["ct_onnx_match"]
        and bins["manifest_match"]
        and prot_core.get("all_intact")
        and prot_hist.get("all_intact")
        and h24_intact.get("intact")
        and wiring.get("wiring_parity_verified")
        and reg_res.get("all_passed")
        and int(reg_res.get("new_regression") or 0) == 0
    )

    doc = {
        "schema_version": "phase_a_integrity_2b1024i_v1",
        "macrophase": MARCO,
        "generated_at_utc": utc_now_iso(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "passed": passed,
        "cs2_before": cs2_before,
        "cs2_after": cs2_after,
        "binaries": bins,
        "core_protected_all_intact": bool(prot_core.get("all_intact")),
        "historical_protected_all_intact": bool(prot_hist.get("all_intact")),
        "phase_2b1024h_intact": h24_intact,
        "wiring_parity": wiring,
        "regressions": reg_res,
        "new_regression": reg_res.get("new_regression"),
        "execution_gate_contract_path": _rel(contract_p),
        "execution_gate_contract_sha256": sha256_file(contract_p),
    }
    write_json_atomic(OUT_DIR / "phase_a_integrity.json", doc)
    print(
        f"[{MARCO}][FASE A] passed={passed} dll_ok={bins['dll_match']} 2b1024h_ok={h24_intact['intact']} "
        f"cs={reg_res['csharp']['passed_formula']} py={reg_res['python']['passed_formula']} "
        f"new_reg={reg_res['new_regression']} cs2={cs2_after}",
        flush=True,
    )
    return 0 if passed else 1


def _build_adaptive_cs2_args(r91: Any, enable_rcon_loopback: bool = True) -> list[str]:
    base = _launch_cs2_60_args(r91)
    out: list[str] = []
    skip_next = False
    for tok in base:
        if skip_next:
            skip_next = False
            continue
        if tok in ("+mp_maxrounds", "+mp_winlimit", "+mp_halftime", "+mp_overtime_enable"):
            skip_next = True
            continue
        out.append(tok)
    if enable_rcon_loopback:
        out.extend(["-ip", "127.0.0.1"])
    out.extend([
        "+mp_maxrounds", REQUIRED_CVARS["mp_maxrounds"],
        "+mp_match_can_clinch", REQUIRED_CVARS["mp_match_can_clinch"],
        "+mp_winlimit", REQUIRED_CVARS["mp_winlimit"],
        "+mp_halftime", REQUIRED_CVARS["mp_halftime"],
        "+mp_overtime_enable", REQUIRED_CVARS["mp_overtime_enable"],
        "+rcon_password", RCON_PASSWORD,
    ])
    return out


def _prepare_clean_live_environment(tag: str, raw_dir: Path, target_rounds: int, expected_lock: Path | None) -> tuple[dict[str, str], Any, Any, Any, Any, dict[str, Any]]:
    if expected_lock is not None and expected_lock.exists():
        raise RuntimeError(f"BLOQUEADO: lockfile {_rel(expected_lock)} ja existe antes da captura.")
    if raw_dir.exists() and any(raw_dir.iterdir()):
        raise RuntimeError(f"BLOQUEADO: diretorio bruto {_rel(raw_dir)} ja contem arquivos.")

    env, m19, r91, R15, D171 = _build_capture_env()
    b6 = m19.r6()

    r91.kill_cs2()
    time.sleep(2.0)
    if count_active_cs2_processes() != 0:
        raise RuntimeError("cs2.exe ainda ativo antes do inicio.")

    raw_dir.mkdir(parents=True, exist_ok=True)
    R15.archive_active_logs(tag, raw_dir)
    b6._unlink_all_live_telemetry(r91, R15, D171)

    tr_auth_live = Path(r91.PLUGIN_LOGS) / m19.TR_AUTH_FILENAME
    tr_shadow_live = Path(r91.PLUGIN_LOGS) / m19.TR_SHADOW_FILENAME
    active_paths = [
        tr_auth_live,
        tr_shadow_live,
        Path(D171.V3_AUTH_LIVE),
        Path(R15.V3_SHADOW_LIVE),
        Path(r91.CANARY_JSONL),
        Path(R15.LIFECYCLE_LIVE),
        Path(r91.AUTH_TICKS_JSONL),
        Path(r91.AUTH_ACCT_JSON),
        Path(r91.PLUGIN_LOGS) / "opening_canary_transition_events.json",
    ]
    for ap in active_paths:
        if ap.exists():
            ap.unlink()

    csgo_console_log = Path(r91.SERVER_DIR) / "game" / "csgo" / "console.log"
    if csgo_console_log.exists():
        try:
            csgo_console_log.unlink()
        except Exception:
            pass

    # Remover exclusivamente flags transitorias anteriores antes de R15.clean_active_state
    debug_dir = Path(R15.DEBUG_DIR)
    debug_dir.mkdir(parents=True, exist_ok=True)
    for flag_name in ("match_completed.flag", "run_started.flag", "diagnostic_rounds.flag", "auto_debug.flag"):
        fp = debug_dir / flag_name
        if fp.exists():
            fp.unlink()

    match_flag = debug_dir / "match_completed.flag"
    if match_flag.exists():
        raise RuntimeError("match_completed.flag permanece presente antes do inicio.")

    for ap in active_paths:
        if ap.suffix == ".jsonl" and ap.exists():
            raise RuntimeError(f"JSONL ativo antigo nao foi limpo: {ap}")

    R15.clean_active_state(target_rounds)
    if match_flag.exists():
        raise RuntimeError("match_completed.flag stale reapareceu apos clean_active_state.")

    clean_manifest = {
        "cs2_active_before": count_active_cs2_processes(),
        "stale_match_completed_flag_absent": not match_flag.exists(),
        "stale_active_jsonl_count": sum(1 for ap in active_paths if ap.suffix == ".jsonl" and ap.exists()),
        "auto_debug_target_rounds_written": (debug_dir / "auto_debug.flag").read_text(encoding="utf-8").strip(),
        "raw_dir_rel": _rel(raw_dir),
        "capture_clean_verified_at_utc": utc_now_iso(),
    }
    return env, m19, r91, R15, D171, clean_manifest


def _cvar_matches(expected: str, observed_val: str | None) -> bool:
    if observed_val is None:
        return False
    low = observed_val.strip().lower()
    exp = expected.strip().lower()
    if low == exp:
        return True
    if exp == "0" and low == "false":
        return True
    if exp == "1" and low == "true":
        return True
    return False


def _verify_server_cfgs_untouched() -> dict[str, Any]:
    details: dict[str, Any] = {}
    all_ok = True
    for name, exp_sha in EXPECTED_SERVER_CFG_SHA256.items():
        p = SERVER_CFG_DIR / name
        cur_sha = sha256_file(p) if p.exists() else ""
        ok = cur_sha == exp_sha
        if not ok:
            all_ok = False
        details[name] = {"expected_sha256": exp_sha, "actual_sha256": cur_sha, "untouched": ok}
    adaptive_present = ADAPTIVE_CFG_PATH.exists()
    adaptive_sha = sha256_file(ADAPTIVE_CFG_PATH) if adaptive_present else ""
    return {
        "server_cfgs_untouched": all_ok,
        "standard_cfgs": details,
        "adaptive_cfg_present": adaptive_present,
        "adaptive_cfg_sha256": adaptive_sha,
    }


def _exec_rcon_cfg_and_query(rcon_password: str, apply_cfg: bool = False) -> dict[str, Any]:
    rcon = SourceRcon("127.0.0.1", 27015, rcon_password)
    observed: dict[str, str | None] = {}
    raw_responses: dict[str, str] = {}
    divergent: dict[str, dict[str, str | None]] = {}
    exec_resp = ""
    try:
        rcon.connect()
        if apply_cfg:
            exec_resp = (rcon.command(f"exec {ADAPTIVE_CFG_FILENAME}") or "").strip()
            time.sleep(0.5)
        for cvar, expected in REQUIRED_CVARS.items():
            resp = rcon.command(cvar) or ""
            raw_responses[cvar] = resp.strip()
            # Padrão CS2: 'mp_maxrounds = 220' ou '"mp_maxrounds" = "220"'
            m = re.search(rf'\b{re.escape(cvar)}\b\s*=\s*"?([^"\s\r\n]+)"?', resp, re.IGNORECASE)
            val = m.group(1) if m else None
            observed[cvar] = val
            if not _cvar_matches(expected, val):
                divergent[cvar] = {"expected": expected, "observed": val, "raw": resp.strip()}
        return {
            "rcon_connected": True,
            "apply_cfg": apply_cfg,
            "exec_response": exec_resp,
            "observed": observed,
            "expected": dict(REQUIRED_CVARS),
            "divergent": divergent,
            "all_matched": len(divergent) == 0,
            "raw_responses": raw_responses,
        }
    except Exception as ex:
        return {
            "rcon_connected": False,
            "apply_cfg": apply_cfg,
            "exec_response": exec_resp,
            "error": str(ex),
            "observed": observed,
            "expected": dict(REQUIRED_CVARS),
            "divergent": {k: {"expected": v, "observed": observed.get(k)} for k, v in REQUIRED_CVARS.items()},
            "all_matched": False,
            "raw_responses": raw_responses,
        }
    finally:
        try:
            rcon.close()
        except Exception:
            pass


def _consolidate_rcon_stages(stages: dict[str, dict[str, Any]]) -> dict[str, Any]:
    required_names = ("post_map_load", "post_begin_match", "post_round_1_start")
    divergent_all: dict[str, dict[str, Any]] = {}
    last_observed: dict[str, Any] = {}
    for st_name in required_names:
        st = stages.get(st_name)
        if not st or not st.get("all_matched"):
            divergent_all[st_name] = st or {"error": "STAGE_NOT_EXECUTED"}
    for st_name in ("post_round_2_start", *reversed(required_names)):
        if st_name in stages and stages[st_name].get("observed"):
            last_observed = dict(stages[st_name]["observed"])
            break
    all_ok = all(bool((stages.get(n) or {}).get("all_matched")) for n in required_names)
    if "post_round_2_start" in stages and not stages["post_round_2_start"].get("all_matched"):
        divergent_all["post_round_2_start"] = stages["post_round_2_start"]
        all_ok = False
    return {
        "required_stages": list(required_names),
        "stages": stages,
        "observed": last_observed,
        "divergent": divergent_all,
        "all_matched": all_ok,
    }


def _parse_cvar_overrides_from_console(log_txt: str) -> dict[str, str]:
    found: dict[str, str] = {}
    for cvar in REQUIRED_CVARS:
        matches = re.findall(rf'\b{re.escape(cvar)}\b\s*=\s*"?([^"\s\r\n]+)"?', log_txt, re.IGNORECASE)
        if matches:
            found[cvar] = matches[-1]
    return found


def _filter_session_rows(
    rows: list[dict[str, Any]],
    expected_run_id: str | None,
    start_epoch: float,
    round_field: str = "runtime_round_instance_id",
) -> tuple[list[dict[str, Any]], set[int], list[str]]:
    valid: list[dict[str, Any]] = []
    session_rounds: set[int] = set()
    anomalies: list[str] = []
    for r in rows:
        rid_str = r.get("run_id")
        if expected_run_id and rid_str is not None and str(rid_str) != expected_run_id:
            anomalies.append(f"FOREIGN_RUN_ID:{rid_str}")
            continue
        ts_ep = _parse_iso_epoch(r.get("timestamp_utc"))
        if ts_ep is not None and ts_ep < (start_epoch - 5.0):
            anomalies.append(f"PRE_SESSION_TIMESTAMP:{r.get('timestamp_utc')}")
            continue
        r_inst = int(r.get(round_field) or 0)
        if r_inst > 0:
            session_rounds.add(r_inst)
        valid.append(r)
    return valid, session_rounds, anomalies


def _validate_jsonl_parseable(paths: list[Path]) -> tuple[bool, list[str]]:
    errors: list[str] = []
    for p in paths:
        if not p.exists():
            continue
        try:
            for idx, line in enumerate(p.read_text(encoding="utf-8-sig", errors="strict").splitlines(), start=1):
                if line.strip():
                    json.loads(line)
        except Exception as ex:
            errors.append(f"{p.name}:L{idx}:{ex}")
    return len(errors) == 0, errors


def _classify_incremental_round_grants(
    completed_rounds: list[int],
    auth_rows: list[dict[str, Any]],
    shadow_rows: list[dict[str, Any]],
    tel_rows: list[dict[str, Any]],
    tick_rows: list[dict[str, Any]],
    spots_by_id: dict[str, tuple[float, float, float]],
) -> dict[str, Any]:
    completed_set = set(completed_rounds)
    closed_auth = [r for r in auth_rows if int(r.get("runtime_round_instance_id") or 0) in completed_set]

    grants = [r for r in closed_auth if r.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED"]
    by_key: dict[tuple[int, int], list[dict[str, Any]]] = defaultdict(list)
    for r in closed_auth:
        by_key[(int(r.get("runtime_round_instance_id") or 0), int(r.get("bot_slot") or -1))].append(r)

    valid_causal_count = 0
    valid_causal_restored = 0
    reached_count = 0
    controllable_grants: list[dict[str, Any]] = []
    defect_signatures: dict[tuple[str, str, str, tuple[str, ...]], list[dict[str, Any]]] = defaultdict(list)
    pending_forensic: list[dict[str, Any]] = []

    for g in grants:
        rid = int(g.get("runtime_round_instance_id") or 0)
        slot = int(g.get("bot_slot") or -1)
        spot = str(g.get("neural_spot") or "")
        r_evs = by_key[(rid, slot)]
        rch = next((e for e in r_evs if e.get("event_type") == "TR_DESTINATION_REACHED"), None)
        fb = next((e for e in r_evs if e.get("event_type") == "TR_AUTHORITY_FALLBACK"), None)
        rel = next((e for e in r_evs if e.get("event_type") == "TR_AUTHORITY_RELEASED"), None)

        if rch is not None:
            reached_count += 1
            controllable_grants.append({
                "round": rid, "slot": slot, "spot": spot, "reached": True,
                "fallback_reason": "NONE", "provisional_class": "REACHED",
            })
            continue

        if fb is None or rel is None:
            # Round ainda nao terminou grant com fallback + release -> considerar pendente nao concluido
            pending_forensic.append({"round": rid, "slot": slot, "reason": "MISSING_TERMINAL_OR_RELEASE"})
            controllable_grants.append({
                "round": rid, "slot": slot, "spot": spot, "reached": False,
                "fallback_reason": str((fb or {}).get("fallback_reason") or "INCOMPLETE"),
                "provisional_class": "PENDING_FORENSIC_CLASSIFICATION",
            })
            continue

        fb_reason = str(fb.get("fallback_reason") or "UNKNOWN")
        grant_tk = int(g.get("grant_tick") or 0)
        fb_tk = int(fb.get("grant_tick") or 0)
        rel_tk = int(rel.get("release_tick") or -1)
        post_ticks = [t for t in tick_rows if int(t.get("round_id") or 0) == rid and int(t.get("tick") or 0) > rel_tk] if rel_tk >= 0 else []

        if fb_reason in ALLOWED_CAUSAL_EXCLUSIONS:
            req6_ok = all([
                fb_tk >= grant_tk and grant_tk > 0,
                rel.get("event_type") == "TR_AUTHORITY_RELEASED",
                bool(rel.get("lease_id")) and rel_tk >= fb_tk,
                str(rel.get("reservation_state") or "") == "RELEASED",
                (fb.get("utility_restored") is True) and (rel.get("utility_restored") is True),
                len(post_ticks) == 0,
            ])
            if req6_ok:
                valid_causal_count += 1
                valid_causal_restored += 1
                continue

        # A partir daqui, falha compoe CONTROLLABLE_EXECUTION_SUPPORT (nunca excluida)
        provisional_class = "PENDING_FORENSIC_CLASSIFICATION"
        component = ""
        causal_chain = ""
        invariants: list[str] = []
        evidence_ok = False
        trigger_for_cond2 = False

        if fb_reason == "SPOT_OCCUPIED":
            s_xyz = spots_by_id.get(spot)
            occ_slot = fb.get("occupancy_occupant_slot")
            occ_shadow = [
                r for r in shadow_rows
                if int(r.get("runtime_round_instance_id") or 0) == rid
                and int(r.get("slot") if r.get("slot") is not None else -1) == int(occ_slot if occ_slot is not None else -2)
            ]
            if s_xyz is not None and len(occ_shadow) >= 4:
                try:
                    occ_case = audit_case(rid, s_xyz, auth_rows, shadow_rows, tel_rows, tick_rows)
                    cls = occ_case["forensic_classification"]
                    if cls in ("TRANSIENT_CROSSING", "OCCUPANT_LEAVING", "SELF_OCCUPANCY", "STALE_OCCUPANCY", "RESERVATION_ALREADY_RELEASED"):
                        provisional_class = "TRANSIENT_OCCUPANCY_REGRESSION"
                        component = "PositioningV3RuntimeOccupancySnapshot_And_TrSingleCoordinator"
                        causal_chain = f"SPOT_OCCUPIED->{cls}->{fb.get('occupancy_classification')}"
                        invariants = ["transient_occupancy_must_not_trigger_spot_occupied"]
                        evidence_ok = True
                        trigger_for_cond2 = True
                    elif cls == "VALID_PERSISTENT_OCCUPANCY":
                        provisional_class = "VALID_PERSISTENT_OCCUPANCY"
                        component = "PositioningV3TrSingleAuthorityCoordinator"
                        causal_chain = f"SPOT_OCCUPIED->VALID_PERSISTENT_OCCUPANCY"
                        invariants = []
                        evidence_ok = True
                        trigger_for_cond2 = False
                    elif cls == "DUPLICATE_TARGET_CONFLICT":
                        provisional_class = "RESERVATION_DEFECT"
                        component = "SpotReservationRegistry"
                        causal_chain = f"SPOT_OCCUPIED->DUPLICATE_TARGET_CONFLICT"
                        invariants = ["single_active_target_or_reservation_per_spot"]
                        evidence_ok = True
                        trigger_for_cond2 = True
                    else:
                        provisional_class = "PENDING_FORENSIC_CLASSIFICATION"
                except Exception:
                    provisional_class = "PENDING_FORENSIC_CLASSIFICATION"
            else:
                provisional_class = "PENDING_FORENSIC_CLASSIFICATION"

        else:
            r_hash = str(g.get("route_hash") or fb.get("route_hash") or "")
            trig = str(fb.get("fallback_trigger_field") or "")
            r_tel = [t for t in tel_rows if int(t.get("round") or 0) == int(g.get("score_round_id") or 0)]
            areas = [int(t.get("current_nav_area") or t.get("nav_area") or -1) for t in r_tel if (t.get("current_nav_area") or t.get("nav_area"))]
            has_core_fields = bool(spot and r_hash and fb_reason and fb.get("lease_id"))
            if has_core_fields:
                if fb_reason in ("NEURAL_LOCAL_RECOVERY_EXHAUSTED", "RECOVERY_EXHAUSTED"):
                    last_area = areas[-1] if areas else -1
                    provisional_class = "RECOVERY_DEFECT"
                    component = "LocomotionRecoveryController"
                    causal_chain = f"{fb_reason}|area={last_area}|trig={trig or 'NONE'}"
                    invariants = ["local_recovery_must_progress_or_avoid_wall_loop"]
                    evidence_ok = len(areas) > 0
                    trigger_for_cond2 = evidence_ok
                elif fb_reason in ("ROUTE_TIMEOUT",):
                    provisional_class = "ROUTE_EXECUTION_DEFECT"
                    component = "OpeningRouteExecutor_TrSingle"
                    causal_chain = f"ROUTE_TIMEOUT|spot={spot}|final_wp={fb.get('final_waypoint_reached')}"
                    invariants = ["certified_route_must_complete_within_budget"]
                    evidence_ok = True
                    trigger_for_cond2 = True
                elif fb_reason in ("ROUTE_OR_ENTRY_INVALIDATED", "PORTAL_INCONSISTENT", "ROUTE_ABORT"):
                    provisional_class = "ROUTE_CERTIFICATION_DEFECT"
                    component = "RouteCertificationAndRebindGuard"
                    causal_chain = f"{fb_reason}|spot={spot}|rebind={fb.get('route_rebind')}"
                    invariants = ["certified_route_integrity_and_portal_consistency"]
                    evidence_ok = True
                    trigger_for_cond2 = True
                elif fb_reason in ("QUEUE_TIMEOUT",):
                    provisional_class = "QUEUE_DEFECT"
                    component = "TrAuthorityBatchQueue"
                    causal_chain = f"QUEUE_TIMEOUT|trig={trig or 'NONE'}"
                    invariants = ["post_grant_execution_must_not_expire_in_queue"]
                    evidence_ok = True
                    trigger_for_cond2 = True
                elif fb_reason in ("LOCOMOTION_STALL",):
                    provisional_class = "LOCOMOTION_STALL"
                    component = "LocomotionDriver"
                    causal_chain = f"LOCOMOTION_STALL|area={areas[-1] if areas else -1}"
                    invariants = ["active_neural_locomotion_must_not_stall"]
                    evidence_ok = True
                    trigger_for_cond2 = True
                else:
                    provisional_class = "PENDING_FORENSIC_CLASSIFICATION"

        entry = {
            "round": rid,
            "score_round_id": int(g.get("score_round_id") or 0),
            "slot": slot,
            "spot": spot,
            "route_hash": str(g.get("route_hash") or ""),
            "reached": False,
            "fallback_reason": fb_reason,
            "provisional_class": provisional_class,
            "component": component,
            "causal_chain": causal_chain,
            "violated_invariants": invariants,
            "evidence_sufficient": evidence_ok,
        }
        controllable_grants.append(entry)
        if provisional_class == "PENDING_FORENSIC_CLASSIFICATION":
            pending_forensic.append(entry)
        if trigger_for_cond2 and evidence_ok and invariants:
            sig = (provisional_class, component, causal_chain, tuple(sorted(invariants)))
            defect_signatures[sig].append(entry)

    repeatable = [
        {
            "provisional_class": sig[0],
            "component": sig[1],
            "causal_chain": sig[2],
            "violated_invariants": list(sig[3]),
            "count": len(items),
            "rounds": [x["round"] for x in items],
        }
        for sig, items in defect_signatures.items()
        if len(items) >= 2
    ]

    return {
        "completed_rounds_count": len(completed_rounds),
        "committed_grants": len(grants),
        "reached_count": reached_count,
        "valid_causal_interruption_count": valid_causal_count,
        "valid_causal_restored_count": valid_causal_restored,
        "controllable_execution_support": len(controllable_grants),
        "controllable_grants": controllable_grants,
        "pending_forensic_count": len(pending_forensic),
        "repeatable_defects": repeatable,
    }


def _launch_and_capture_adaptive(
    tag: str,
    raw_dir: Path,
    target_rounds: int,
    expected_dll_sha: str,
    check_rcon_cvars: bool = False,
    stop_after_preflight: bool = False,
    allow_condition_2: bool = False,
    lock_path: Path | None = None,
) -> dict[str, Any]:
    env, m19, r91, R15, D171, clean_manifest = _prepare_clean_live_environment(tag, raw_dir, target_rounds, lock_path)
    if lock_path is not None:
        lock_path.write_text(utc_now_iso() + "\n", encoding="utf-8")

    tr_auth_live = Path(r91.PLUGIN_LOGS) / m19.TR_AUTH_FILENAME
    tr_shadow_live = Path(r91.PLUGIN_LOGS) / m19.TR_SHADOW_FILENAME
    csgo_console_log = Path(r91.SERVER_DIR) / "game" / "csgo" / "console.log"
    match_flag = Path(R15.DEBUG_DIR) / "match_completed.flag"

    spots_by_id = {
        str(s["id"]): (float(s["x"]), float(s["y"]), float(s["z"]))
        for s in json_load(MAP_PROFILE).get("spots", [])
    }

    args = _build_adaptive_cs2_args(r91, enable_rcon_loopback=True)
    stdout_log = raw_dir / "cs2_stdout.log"
    start_epoch = time.time()
    start_utc = utc_now_iso()
    run_marker: dict[str, Any] | None = None
    expected_run_id: str | None = None
    rcon_stages: dict[str, dict[str, Any]] = {}
    rcon_result: dict[str, Any] | None = None
    map_loaded_seen = False
    begin_match_seen = False
    timed_out = False
    stop_reason = ""
    stop_details: dict[str, Any] = {}
    last_log = 0.0
    max_wait_s = 300 if stop_after_preflight else ADAPTIVE_MAX_WAIT_S
    foreign_anomalies: list[str] = []

    with open(stdout_log, "w", encoding="utf-8", errors="replace") as log_fh:
        proc = subprocess.Popen(args, cwd=str(r91.SERVER_DIR), env=env, stdout=log_fh, stderr=subprocess.STDOUT)
        try:
            while True:
                elapsed = time.time() - start_epoch
                if proc.poll() is not None and not match_flag.exists():
                    stop_reason = stop_reason or "PROCESS_EXITED_UNEXPECTEDLY"
                    time.sleep(1.5)
                    break
                if elapsed >= max_wait_s:
                    timed_out = True
                    stop_reason = "SESSION_TIMEOUT"
                    break

                time.sleep(2.0)

                if run_marker is None:
                    for ev in m19.read_jsonl(R15.LIFECYCLE_LIVE):
                        if ev.get("EventType") == "RUN_STARTED":
                            ev_dll = str(ev.get("DllSha256") or "").lower()
                            ev_ep = _parse_iso_epoch(ev.get("StartedUtc"))
                            if ev_ep is not None and ev_ep < (start_epoch - 5.0):
                                continue
                            if ev_dll != expected_dll_sha.lower():
                                raise RuntimeError(f"DLL divergente em RUN_STARTED: {ev_dll} != {expected_dll_sha}")
                            run_marker = ev
                            expected_run_id = str(ev.get("RunId") or "")
                            print(
                                f"[{MARCO}:{tag}] RUN_STARTED RunId={expected_run_id} PID={ev.get('ProcessId')} DllSha={ev_dll[:12]}",
                                flush=True,
                            )
                            break

                if run_marker is None:
                    continue

                sh_raw = _read_jsonl(tr_shadow_live)
                au_raw = _read_jsonl(tr_auth_live)
                tel_raw = _read_jsonl(Path(r91.CANARY_JSONL))
                tick_raw = _read_jsonl(Path(r91.AUTH_TICKS_JSONL))
                life_raw = _read_jsonl(Path(R15.LIFECYCLE_LIVE))

                sh_rows, sh_rounds, sh_anom = _filter_session_rows(sh_raw, expected_run_id, start_epoch)
                au_rows, au_rounds, au_anom = _filter_session_rows(au_raw, expected_run_id, start_epoch)
                foreign_anomalies.extend(sh_anom + au_anom)

                all_session_rounds = sorted(sh_rounds | au_rounds)
                max_round = max(all_session_rounds) if all_session_rounds else 0

                if check_rcon_cvars and (not begin_match_seen or not map_loaded_seen):
                    try:
                        log_head = stdout_log.read_text(encoding="utf-8", errors="replace") if stdout_log.exists() else ""
                    except Exception:
                        log_head = ""
                    if "64 player server started" in log_head or elapsed >= 18.0:
                        map_loaded_seen = True
                    if "BeginMatch" in log_head or len(all_session_rounds) >= 1:
                        begin_match_seen = True

                if check_rcon_cvars:
                    # Marco 1: pos map load (aplica exec csbot_adaptive_2b1024i.cfg uma unica vez)
                    if "post_map_load" not in rcon_stages and map_loaded_seen:
                        st1 = _exec_rcon_cfg_and_query(RCON_PASSWORD, apply_cfg=True)
                        if st1.get("rcon_connected") or elapsed >= 45.0:
                            rcon_stages["post_map_load"] = st1
                            print(
                                f"[{MARCO}:{tag}] RCON[post_map_load] matched={st1.get('all_matched')} observed={st1.get('observed')}",
                                flush=True,
                            )
                    # Marco 2: pos BeginMatch (consulta sem reaplicar)
                    if "post_map_load" in rcon_stages and "post_begin_match" not in rcon_stages and begin_match_seen:
                        st2 = _exec_rcon_cfg_and_query(RCON_PASSWORD, apply_cfg=False)
                        rcon_stages["post_begin_match"] = st2
                        print(
                            f"[{MARCO}:{tag}] RCON[post_begin_match] matched={st2.get('all_matched')} observed={st2.get('observed')}",
                            flush=True,
                        )
                    # Marco 3: pos inicio do primeiro round (consulta sem reaplicar)
                    if "post_begin_match" in rcon_stages and "post_round_1_start" not in rcon_stages and len(all_session_rounds) >= 1:
                        st3 = _exec_rcon_cfg_and_query(RCON_PASSWORD, apply_cfg=False)
                        rcon_stages["post_round_1_start"] = st3
                        print(
                            f"[{MARCO}:{tag}] RCON[post_round_1_start] matched={st3.get('all_matched')} observed={st3.get('observed')}",
                            flush=True,
                        )
                    # Marco extra no preflight ao entrar no round 2
                    if stop_after_preflight and "post_round_1_start" in rcon_stages and "post_round_2_start" not in rcon_stages and len(all_session_rounds) >= 2:
                        st4 = _exec_rcon_cfg_and_query(RCON_PASSWORD, apply_cfg=False)
                        rcon_stages["post_round_2_start"] = st4
                        print(
                            f"[{MARCO}:{tag}] RCON[post_round_2_start] matched={st4.get('all_matched')} observed={st4.get('observed')}",
                            flush=True,
                        )
                    rcon_result = _consolidate_rcon_stages(rcon_stages)

                if stop_after_preflight:
                    if (
                        "post_map_load" in rcon_stages
                        and "post_begin_match" in rcon_stages
                        and "post_round_1_start" in rcon_stages
                        and "post_round_2_start" in rcon_stages
                        and len(all_session_rounds) >= 2
                        and len(life_raw) >= 2
                    ):
                        stop_reason = "PREFLIGHT_VERIFIED"
                        time.sleep(2.0)
                        break
                    continue

                # Identifica rounds ja fechados (toda instancia < max_round atual, ou todos se match_completed legitimo)
                match_completed_valid = (
                    match_flag.exists()
                    and match_flag.stat().st_mtime >= (start_epoch - 2.0)
                    and any(
                        ev.get("EventType") == "RUN_FINISHED"
                        and str(ev.get("RunId") or "") == expected_run_id
                        and ev.get("CleanShutdown") is True
                        for ev in life_raw
                    )
                )
                completed_rounds = list(all_session_rounds) if match_completed_valid else [r for r in all_session_rounds if r < max_round]

                # Garante que todo grant em completed_rounds tem terminal + release quando houver fallback
                closed_terminal_rounds: list[int] = []
                for rid in completed_rounds:
                    r_au = [e for e in au_rows if int(e.get("runtime_round_instance_id") or 0) == rid]
                    r_grants = [e for e in r_au if e.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED"]
                    if not r_grants:
                        closed_terminal_rounds.append(rid)
                        continue
                    all_grants_closed = True
                    for g in r_grants:
                        slot = int(g.get("bot_slot") or -1)
                        slot_evs = [e for e in r_au if int(e.get("bot_slot") or -1) == slot]
                        has_rch = any(e.get("event_type") == "TR_DESTINATION_REACHED" for e in slot_evs)
                        has_fb = any(e.get("event_type") == "TR_AUTHORITY_FALLBACK" for e in slot_evs)
                        has_rel = any(
                            e.get("event_type") == "TR_AUTHORITY_RELEASED"
                            and bool(e.get("lease_id"))
                            and str(e.get("reservation_state") or "") == "RELEASED"
                            for e in slot_evs
                        )
                        if not (has_rch or (has_fb and has_rel)):
                            all_grants_closed = False
                            break
                    if all_grants_closed:
                        closed_terminal_rounds.append(rid)

                inc = _classify_incremental_round_grants(
                    closed_terminal_rounds, au_rows, sh_rows, tel_raw, tick_raw, spots_by_id
                )

                # Avaliacao das condicoes de parada estritamente ao fim de um round fechado
                should_stop = False
                if len(closed_terminal_rounds) >= target_rounds or match_completed_valid:
                    stop_reason = "CONDITION_3_MAX_180_ROUNDS"
                    should_stop = True
                elif inc["controllable_execution_support"] >= REQUIRED_CONTROLLABLE_SUPPORT:
                    stop_reason = "CONDITION_1_CONTROLLABLE_SUPPORT_GE_10"
                    should_stop = True
                elif allow_condition_2 and inc["repeatable_defects"]:
                    stop_reason = "CONDITION_2_REPEATABLE_DEFECT_GE_2"
                    should_stop = True

                if should_stop:
                    stop_details = inc
                    print(
                        f"[{MARCO}:{tag}] STOP_TRIGGERED reason={stop_reason} "
                        f"closed_rounds={len(closed_terminal_rounds)} grants={inc['committed_grants']} "
                        f"ctrl_support={inc['controllable_execution_support']} repeatable={len(inc['repeatable_defects'])}",
                        flush=True,
                    )
                    # Aguardar desligamento seguro: garantir que round corrente tambem feche qualquer grant ativo e flush JSONL
                    wait_safe_t0 = time.time()
                    while time.time() - wait_safe_t0 < 15.0:
                        au_chk = [e for e in _read_jsonl(tr_auth_live) if str(e.get("run_id") or "") == expected_run_id]
                        cur_grants = {
                            (int(e.get("runtime_round_instance_id") or 0), int(e.get("bot_slot") or -1))
                            for e in au_chk
                            if e.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED"
                        }
                        cur_closed = {
                            (int(e.get("runtime_round_instance_id") or 0), int(e.get("bot_slot") or -1))
                            for e in au_chk
                            if e.get("event_type") in ("TR_DESTINATION_REACHED", "TR_AUTHORITY_RELEASED")
                        }
                        if cur_grants.issubset(cur_closed):
                            break
                        time.sleep(0.5)
                    time.sleep(3.0)
                    parse_ok, parse_errs = _validate_jsonl_parseable([tr_auth_live, tr_shadow_live, Path(R15.LIFECYCLE_LIVE)])
                    stop_details["safe_shutdown_jsonl_parseable"] = parse_ok
                    stop_details["safe_shutdown_parse_errors"] = parse_errs
                    break

                if time.time() - last_log >= 30.0:
                    last_log = time.time()
                    print(
                        f"[{MARCO}:{tag}] elapsed={int(elapsed)}s closed_rounds={len(closed_terminal_rounds)}/{target_rounds} "
                        f"grants={inc['committed_grants']} ctrl_support={inc['controllable_execution_support']} "
                        f"valid_causal={inc['valid_causal_interruption_count']} reached={inc['reached_count']} "
                        f"pending_forensic={inc['pending_forensic_count']}",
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
        "capture_started_utc": start_utc,
        "capture_started_epoch": start_epoch,
        "target_rounds": target_rounds,
        "elapsed_seconds": round(time.time() - start_epoch, 2),
        "timed_out": timed_out,
        "stop_reason": stop_reason,
        "stop_details": stop_details,
        "match_completed_flag": match_flag.exists(),
        "run_started": run_marker,
        "run_id": expected_run_id,
        "run_dll_sha256": (run_marker or {}).get("DllSha256"),
        "expected_dll_sha256": expected_dll_sha,
        "rcon_cvar_check": rcon_result,
        "clean_manifest": clean_manifest,
        "foreign_anomalies": sorted(set(foreign_anomalies)),
        "cs2_active_after": count_active_cs2_processes(),
        "copied_hashes": copied,
    }


def _verify_console_tr_ct_settings(raw_dir: Path) -> dict[str, Any]:
    joined = ""
    for fn in ("cs2_stdout.log", "console.log"):
        fp = raw_dir / fn
        if fp.exists():
            joined += "\n" + fp.read_text(encoding="utf-8", errors="replace")
    tr_line = re.search(
        r"\[CsBotManager\]\[PositioningV3TrAuthority\]\s+enabled=(True|False)\s+mode=([^\s]+).*?ct_authority=(True|False)",
        joined,
        re.IGNORECASE,
    )
    fatal_errs = [
        line.strip()
        for line in joined.splitlines()
        if any(tok in line for tok in ("Unhandled exception", "Fatal error", "Exception while loading plugin", "OnnxRuntimeException"))
    ]
    return {
        "tr_authority_line_found": bool(tr_line),
        "tr_authority_enabled": bool(tr_line and tr_line.group(1) == "True"),
        "tr_authority_mode": tr_line.group(2) if tr_line else None,
        "ct_authority_enabled": bool(tr_line and tr_line.group(3) == "True"),
        "console_cvars_last": _parse_cvar_overrides_from_console(joined),
        "fatal_init_errors": fatal_errs,
    }


def run_preflight(mode_tag: str = "preflight", expected_dll_sha: str | None = None) -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    raw_dir = RAW_PREFLIGHT if mode_tag == "preflight" else RAW_PREFLIGHT_REPAIRED
    out_name = "preflight_2b1024i.json" if mode_tag == "preflight" else "preflight_repaired_2b1024i.json"

    exp_dll = expected_dll_sha or sha256_file(REPO_DLL_PATH)
    bins = _verify_frozen_models_and_contract_inputs(exp_dll)
    cfg_integrity = _verify_server_cfgs_untouched()
    if not cfg_integrity["server_cfgs_untouched"]:
        raise RuntimeError(f"BLOQUEADO: configs padrao do servidor foram modificados: {cfg_integrity}")
    if not cfg_integrity["adaptive_cfg_present"]:
        raise RuntimeError(f"BLOQUEADO: {ADAPTIVE_CFG_PATH} ausente.")

    if raw_dir.exists():
        shutil.rmtree(raw_dir)

    meta = _launch_and_capture_adaptive(
        tag=f"{mode_tag}_2b1024i",
        raw_dir=raw_dir,
        target_rounds=ADAPTIVE_TARGET_ROUNDS,
        expected_dll_sha=exp_dll,
        check_rcon_cvars=True,
        stop_after_preflight=True,
        allow_condition_2=False,
        lock_path=None,  # Preflight NUNCA consome o lock oficial!
    )
    console_bind = _verify_console_binding(raw_dir)
    console_cfg = _verify_console_tr_ct_settings(raw_dir)
    rcon_chk = meta.get("rcon_cvar_check") or {}
    sh_rows = _read_jsonl(raw_dir / "positioning_v3_tr_shadow_telemetry.jsonl")
    au_rows = _read_jsonl(raw_dir / "positioning_v3_tr_single_authority.jsonl")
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
        "schema_version": f"{mode_tag}_2b1024i_v1",
        "macrophase": MARCO,
        "generated_at_utc": utc_now_iso(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "passed": passed,
        "verdict_if_failed": VERDICT_INCONCLUSIVE if not passed else None,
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
    write_json_atomic(OUT_DIR / out_name, doc)
    abort_p = OUT_DIR / "phase_b_abort_inconclusive.json"
    if not passed:
        write_json_atomic(abort_p, {
            "schema_version": "phase_b_abort_inconclusive_2b1024i_v1",
            "macrophase": MARCO,
            "generated_at_utc": utc_now_iso(),
            "data_nature": "REAL",
            "review_label": "AGENT_REVIEWED",
            "verdict": VERDICT_INCONCLUSIVE,
            "reason": "Preflight detectou CVAR(s) sobrescritos apos o carregamento do mapa; captura oficial nao iniciada e lock preservado.",
            "divergent_cvars": rcon_chk.get("divergent") or {},
            "rcon_cvar_verification": rcon_chk,
            "preflight_artifact": out_name,
        })
    elif abort_p.exists():
        abort_p.unlink()
    print(
        f"[{MARCO}][{mode_tag.upper()}] passed={passed} cvars_ok={cvar_ok} cfgs_untouched={cfg_integrity['server_cfgs_untouched']} "
        f"dll_ok={bins['dll_match']} bind_ok={console_bind['verified']} "
        f"tr_on={console_cfg['tr_authority_enabled']} ct_off={not console_cfg['ct_authority_enabled']} "
        f"cs2_after={meta.get('cs2_active_after')}",
        flush=True,
    )
    return 0 if passed else 1


def _compute_breakdowns(
    grants_detail: list[dict[str, Any]],
    auth_rows: list[dict[str, Any]],
    controllable_meta_by_key: dict[tuple[int, int], dict[str, Any]],
) -> tuple[dict[str, Any], dict[str, Any], dict[str, Any]]:
    by_key_auth: dict[tuple[int, int], list[dict[str, Any]]] = defaultdict(list)
    for r in auth_rows:
        by_key_auth[(int(r.get("runtime_round_instance_id") or 0), int(r.get("bot_slot") or -1))].append(r)

    spot_stats: dict[str, dict[str, Any]] = defaultdict(lambda: {
        "grants": 0, "valid_causal_exclusions": 0, "controllable_support": 0, "reached": 0, "failures": Counter()
    })
    route_stats: dict[str, dict[str, Any]] = defaultdict(lambda: {
        "grants": 0, "valid_causal_exclusions": 0, "controllable_support": 0, "reached": 0, "route_id": "", "spot": "", "failures": Counter()
    })
    failure_stats: dict[str, dict[str, Any]] = defaultdict(lambda: {
        "count": 0, "in_controllable_denominator": 0, "excluded_valid_causal": 0, "rounds": [], "forensic_classes": Counter()
    })

    for g in grants_detail:
        rid = int(g.get("runtime_round_instance_id") or 0)
        slot = int(g.get("bot_slot") or -1)
        spot = str(g.get("neural_spot") or "UNKNOWN")
        evs = by_key_auth[(rid, slot)]
        g_ev = next((e for e in evs if e.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED"), {})
        r_hash = str(g_ev.get("route_hash") or "UNKNOWN")
        r_id = str(g_ev.get("route_id") or spot)
        cm = controllable_meta_by_key.get((rid, slot), {})
        excluded = bool(cm.get("excluded"))
        reached = bool(cm.get("reached"))
        fb_reason = str(cm.get("fallback_reason") or "NONE")
        f_class = str(cm.get("forensic_class") or ("REACHED" if reached else fb_reason))

        for bucket in (spot_stats[spot], route_stats[r_hash]):
            bucket["grants"] += 1
            if excluded:
                bucket["valid_causal_exclusions"] += 1
            else:
                bucket["controllable_support"] += 1
            if reached:
                bucket["reached"] += 1
            if not reached:
                bucket["failures"][fb_reason] += 1
        route_stats[r_hash]["route_id"] = r_id
        route_stats[r_hash]["spot"] = spot

        if not reached:
            fs = failure_stats[fb_reason]
            fs["count"] += 1
            if excluded:
                fs["excluded_valid_causal"] += 1
            else:
                fs["in_controllable_denominator"] += 1
            fs["rounds"].append(rid)
            fs["forensic_classes"][f_class] += 1

    per_spot = {
        k: {
            "grants": v["grants"],
            "valid_causal_exclusions": v["valid_causal_exclusions"],
            "controllable_support": v["controllable_support"],
            "reached": v["reached"],
            "controllable_success": _ratio_obj(v["reached"], v["controllable_support"]),
            "raw_success": _ratio_obj(v["reached"], v["grants"]),
            "failures": dict(v["failures"]),
        }
        for k, v in sorted(spot_stats.items())
    }
    per_route = {
        k: {
            "route_id": v["route_id"],
            "spot": v["spot"],
            "grants": v["grants"],
            "valid_causal_exclusions": v["valid_causal_exclusions"],
            "controllable_support": v["controllable_support"],
            "reached": v["reached"],
            "controllable_success": _ratio_obj(v["reached"], v["controllable_support"]),
            "failures": dict(v["failures"]),
        }
        for k, v in sorted(route_stats.items())
    }
    per_failure = {
        k: {
            "count": v["count"],
            "in_controllable_denominator": v["in_controllable_denominator"],
            "excluded_valid_causal": v["excluded_valid_causal"],
            "rounds": v["rounds"],
            "forensic_classes": dict(v["forensic_classes"]),
        }
        for k, v in sorted(failure_stats.items())
    }
    return per_spot, per_route, per_failure


def _evaluate_session_full(
    stage_name: str,
    raw_dir: Path,
    meta: dict[str, Any],
    expected_dll_sha: str,
    is_initial: bool,
) -> dict[str, Any]:
    m19 = _m19()
    m19_1 = _m19_1()
    auth_rows = _read_jsonl(raw_dir / m19.TR_AUTH_FILENAME)
    shadow_rows = _read_jsonl(raw_dir / m19.TR_SHADOW_FILENAME)
    tel_rows = _read_jsonl(raw_dir / "opening_canary_telemetry.jsonl")
    tick_rows = _read_jsonl(raw_dir / "canary_authority_ticks.jsonl")

    observed_rounds = sorted({int(r.get("runtime_round_instance_id") or 0) for r in shadow_rows if (r.get("runtime_round_instance_id") or 0) > 0})
    obs_target = max(1, len(observed_rounds))
    valid_adaptive_stop = meta.get("stop_reason") in (
        "CONDITION_1_CONTROLLABLE_SUPPORT_GE_10",
        "CONDITION_2_REPEATABLE_DEFECT_GE_2",
        "CONDITION_3_MAX_180_ROUNDS",
    ) and not bool(meta.get("timed_out"))
    # Adaptacao de meta para usar _evaluate_capture com rounds reais observados na captura adaptativa
    eval_meta = dict(meta)
    eval_meta["match_completed_flag"] = bool(valid_adaptive_stop)
    eval_meta["timed_out"] = bool(meta.get("timed_out"))
    base_res = m19_1._evaluate_capture(raw_dir, eval_meta, target_rounds=obs_target, is_canary30=True)
    console_bind = _verify_console_binding(raw_dir)
    console_cfg = _verify_console_tr_ct_settings(raw_dir)

    parity_doc = audit_shadow_authority_parity(raw_dir, observed_rounds)
    stall_doc, dest_doc = audit_locomotion_stalls_and_failures(raw_dir, base_res)
    grants_detail = list(base_res.get("grants_detail") or [])
    extra_audit = _audit_a_ramp_and_area743_from_logs(raw_dir, grants_detail)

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
                req1 = fb_tk >= grant_tk and grant_tk > 0
                req2 = (rel_ev is not None) and (rel_ev.get("event_type") == "TR_AUTHORITY_RELEASED")
                req3 = bool((rel_ev or {}).get("lease_id")) and rel_tk >= fb_tk
                req4 = str((rel_ev or {}).get("reservation_state") or "") == "RELEASED"
                req5 = (fb_ev.get("utility_restored") is True) and ((rel_ev or {}).get("utility_restored") is True)
                req6 = len(post_ticks) == 0
                all6 = all([req1, req2, req3, req4, req5, req6])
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
                    if req5 and req6:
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
                spot_occupied_audits.append(occ_case)

        controllable_meta_by_key[(rid, slot)] = {"excluded": excluded, "reached": reached, "fallback_reason": fb_reason, "forensic_class": f_class}
        if not excluded:
            controllable_grants.append({
                "runtime_round_instance_id": rid,
                "bot_slot": slot,
                "neural_spot": spot_id,
                "route_hash": str(grant_ev.get("route_hash") or ""),
                "reached": reached,
                "fallback_reason": fb_reason,
                "forensic_class": f_class,
            })

    # Reutilizar classificacao incremental para detectar defeito repetivel no batch inteiro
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

    fd_rate = dest_doc["full_dwell_rate"] or {}
    readiness_rate = base_res.get("readiness_rate") or {}
    on_time_rate = base_res.get("on_time_rate") or {}
    mean_detour = base_res.get("mean_detour")
    grant_rounds = sorted({int(g.get("runtime_round_instance_id") or 0) for g in grants_detail if (g.get("runtime_round_instance_id") or 0) > 0})

    tech_gates = dict(base_res.get("tech_safety_gates") or {})
    tech_gates["console_v3_2_tr_binding_verified"] = bool(console_bind["verified"])
    tech_gates["dll_sha_verified"] = str(meta.get("run_dll_sha256") or "").lower() == expected_dll_sha.lower()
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
    elif is_initial and len(repeatable_defects) > 0:
        decision_case = "CASO_C_REPEATABLE_DEFECT"
        verdict = VERDICT_DEFECT_CONFIRMED
    elif all_tech and all_func:
        decision_case = "CASO_A_APPROVED"
        verdict = VERDICT_APPROVED
    elif ctrl_support >= REQUIRED_CONTROLLABLE_SUPPORT:
        ctrl_val = float(ctrl_rate.get("value") or 0.0)
        if ctrl_val < 0.80 and len(repeatable_defects) == 0:
            decision_case = "CASO_B_FAILED_NO_SINGLE_ROOT_CAUSE"
            verdict = VERDICT_NO_SINGLE_ROOT
        else:
            decision_case = "CONTROLLABLE_FAILED"
            verdict = VERDICT_CONTROLLABLE_FAILED
    elif is_initial and len(observed_rounds) >= ADAPTIVE_TARGET_ROUNDS and ctrl_support < REQUIRED_CONTROLLABLE_SUPPORT and len(repeatable_defects) == 0:
        decision_case = "CASO_D_SAMPLE_INSUFFICIENT"
        verdict = VERDICT_SAMPLE_INSUFFICIENT
    else:
        decision_case = "CONTROLLABLE_FAILED"
        verdict = VERDICT_CONTROLLABLE_FAILED if is_initial else VERDICT_REPAIR_FAILED

    prefix = "initial" if is_initial else "final"
    write_json_atomic(OUT_DIR / f"{prefix}_verification.json", base_res)
    write_json_atomic(OUT_DIR / f"{prefix}_parity.json", parity_doc)
    write_json_atomic(OUT_DIR / f"{prefix}_stalls.json", stall_doc)
    write_json_atomic(OUT_DIR / f"{prefix}_destination_metrics.json", dest_doc)
    write_json_atomic(OUT_DIR / f"{prefix}_exclusions_audit.json", {
        "schema_version": f"{prefix}_exclusions_2b1024i_v1",
        "macrophase": MARCO,
        "generated_at_utc": utc_now_iso(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "valid_causal_interruption_count": valid_causal,
        "valid_causal_restored_count": valid_causal_restored,
        "invalid_exclusion_attempts": invalid_exclusion_attempts,
        "controllable_execution_support": ctrl_support,
        "exclusions": exclusions,
        "spot_occupied_audits": spot_occupied_audits,
        "controllable_grants": controllable_grants,
        "repeatable_defects": repeatable_defects,
    })

    summary = {
        "schema_version": f"{prefix}_summary_2b1024i_v1",
        "macrophase": MARCO,
        "stage": stage_name,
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
    write_json_atomic(OUT_DIR / f"{prefix}_capture_summary.json", summary)
    return summary


def run_capture(is_initial: bool) -> int:
    pref_name = "preflight_2b1024i.json" if is_initial else "preflight_repaired_2b1024i.json"
    pref_p = OUT_DIR / pref_name
    if not pref_p.exists() or not json_load(pref_p).get("passed"):
        write_json_atomic(OUT_DIR / "phase_b_abort_inconclusive.json", {
            "macrophase": MARCO,
            "verdict": VERDICT_INCONCLUSIVE,
            "reason": f"{pref_name} ausente ou reprovado (verifique divergent_cvars / bindings).",
            "generated_at_utc": utc_now_iso(),
        })
        raise RuntimeError(f"BLOQUEADO: {pref_name} ausente ou reprovado ({VERDICT_INCONCLUSIVE}).")

    exp_dll = sha256_file(REPO_DLL_PATH)
    _verify_frozen_models_and_contract_inputs(exp_dll)

    lock = OUT_DIR / ("adaptive_initial_2b1024i_attempt.lock" if is_initial else "adaptive_final_2b1024i_attempt.lock")
    raw_dir = RAW_INITIAL if is_initial else RAW_FINAL
    tag = "adaptive_initial_2b1024i" if is_initial else "adaptive_final_2b1024i"

    meta = _launch_and_capture_adaptive(
        tag=tag,
        raw_dir=raw_dir,
        target_rounds=ADAPTIVE_TARGET_ROUNDS,
        expected_dll_sha=exp_dll,
        check_rcon_cvars=True,
        stop_after_preflight=False,
        allow_condition_2=is_initial,
        lock_path=lock,
    )
    summary = _evaluate_session_full(
        stage_name=("FASE_B_INITIAL" if is_initial else "FASE_G_FINAL"),
        raw_dir=raw_dir,
        meta=meta,
        expected_dll_sha=exp_dll,
        is_initial=is_initial,
    )

    if is_initial:
        write_json_atomic(OUT_DIR / "phase_c_decision.json", {
            "schema_version": "phase_c_decision_2b1024i_v1",
            "macrophase": MARCO,
            "generated_at_utc": utc_now_iso(),
            "data_nature": "REAL",
            "review_label": "AGENT_REVIEWED",
            "stop_reason": summary["stop_reason"],
            "observed_rounds": summary["observed_rounds"],
            "committed_grants": summary["committed_grants"],
            "controllable_execution_support": summary["controllable_execution_support"],
            "CONTROLLABLE_EXECUTION_SUCCESS": summary["CONTROLLABLE_EXECUTION_SUCCESS"],
            "repeatable_defects_count": len(summary["repeatable_defects"]),
            "decision_case": summary["decision_case"],
            "verdict": summary["verdict"],
            "advance_to_phase_d": summary["decision_case"] == "CASO_C_REPEATABLE_DEFECT",
        })

    print(
        f"[{MARCO}][{'INITIAL' if is_initial else 'FINAL'}] case={summary['decision_case']} "
        f"verdict={summary['verdict']} stop={summary['stop_reason']} rounds={summary['observed_rounds']} "
        f"grants={summary['committed_grants']} ctrl_support={summary['controllable_execution_support']} "
        f"CTRL={_ratio_fmt(summary['CONTROLLABLE_EXECUTION_SUCCESS'])} RAW={_ratio_fmt(summary['RAW_DESTINATION_REACHED'])} "
        f"FCS={_ratio_fmt(summary['FAIL_CLOSED_SAFETY'])}",
        flush=True,
    )
    return 0 if summary["verdict"] in (VERDICT_APPROVED, VERDICT_DEFECT_CONFIRMED) else 1


def main() -> int:
    ap = argparse.ArgumentParser(description="Macrofase 2B.10.24I — Adaptive Validation TR_SINGLE")
    ap.add_argument("--mode", choices=["integrity", "preflight", "initial", "preflight-repaired", "final"], required=True)
    args = ap.parse_args()
    if args.mode == "integrity":
        return run_integrity()
    if args.mode == "preflight":
        return run_preflight("preflight", EXPECTED_DLL_2B1024H_SHA256)
    if args.mode == "initial":
        return run_capture(is_initial=True)
    if args.mode == "preflight-repaired":
        return run_preflight("preflight_repaired", None)
    return run_capture(is_initial=False)


if __name__ == "__main__":
    raise SystemExit(main())
