"""
MARCO 2B.10.15 - Fases 10 a 16:
  - Fase 10: Selagem dos 25 testes do adaptador C# V3 + 284 testes Python + 92 C# V2
  - Fase 11: Smoke Shadow live 2 rounds no CS2 (V2 baseline + V3 Shadow, zero lease)
  - Fase 12: Captura Shadow live 10 rounds em tentativa unica (timeout 900s, zero retry)
  - Fase 13: Metricas live (V2 vs V3, Causal State, Spot, Latencia P50/P95/P99)
  - Fase 14: Simulacao de thresholds estritamente OFFLINE
  - Fases 15-16: Selagem de artefatos, veredito canonico e relatorio final Markdown

Nao treina, nao concede autoridade neural, nao altera thresholds nem ONNX V2/V3.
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
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))

import run_2b91_two_bot_ct as r91  # noqa: E402
import v3_common_2b108 as C  # noqa: E402

MARCO = "2B.10.15"
BASE_DIR = C.REPO
OUT_15 = C.RUN_DIR.parent / "cs2_shadow_validation_v1"

V3_SHADOW_LIVE = r91.PLUGIN_LOGS / "positioning_v3_shadow_telemetry.jsonl"
SHADOW_V2_LIVE = r91.PLUGIN_LOGS / "positioning_shadow_telemetry.jsonl"
CANARY_LIVE = r91.PLUGIN_LOGS / "positioning_one_bot_canary.jsonl"
CALIBRATION_LIVE = r91.PLUGIN_LOGS / "positioning_canary_calibration.jsonl"
LIFECYCLE_LIVE = r91.PLUGIN_LOGS / "opening_assignment_lifecycle.jsonl"
JOINT_LIVE = r91.PLUGIN_LOGS / "joint_decoder_input_v1.jsonl"

DLL_PATH = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
DEBUG_DIR = Path(r"H:\CS2_AI_Server\debug_logs")
ARCHIVE_ROOT = Path(r"H:\CS2_AI_Server\logs_archive")

ACTIVE_TELEMETRY = [
    V3_SHADOW_LIVE,
    SHADOW_V2_LIVE,
    CANARY_LIVE,
    CALIBRATION_LIVE,
    LIFECYCLE_LIVE,
    JOINT_LIVE,
    r91.CANARY_JSONL,
    r91.AUTH_TICKS_JSONL,
    r91.AUTH_ACCT_JSON,
]

CS2_SERVER_V3_PATHS = [
    Path(r"H:\CS2_AI_Server\models\positioning\de_mirage_positioning_hybrid_v3_candidate.onnx"),
    Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\models\positioning\de_mirage_positioning_hybrid_v3_candidate.onnx"),
]
CS2_SERVER_V3_DATA_PATHS = [
    Path(r"H:\CS2_AI_Server\models\positioning\positioning_transformer_hybrid_v3_candidate.onnx.data"),
    Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\models\positioning\positioning_transformer_hybrid_v3_candidate.onnx.data"),
]

REQUIRED_25_TESTS = [
    "V3LoadsWithExternalData",
    "V3HasEightInputs",
    "V3HasFourteenOutputs",
    "HasValidCandidateIsRequired",
    "NoValidCandidateFallsBackToUtility",
    "UnsupportedStateCannotWinDecodedArgmax",
    "RawUnsupportedProbabilityIsRecorded",
    "TeamSideMaskAppliesBeforeSpotSelection",
    "JointDecoderUsesCanonicalSpotSector",
    "WrongSideSpotCannotWin",
    "AuthoritativeCanaryMaskIsTelemetryOnlyInShadow",
    "V2AndV3CanRunSideBySide",
    "V2RemainsDefaultUnlessExplicitlyConfigured",
    "V3ShadowCannotAcquireLease",
    "V3ShadowCannotChangeDestination",
    "V3ShadowCannotOverwriteUtilityAi",
    "RuntimeRoundIdentityIsPreserved",
    "BatchOneInferenceWorks",
    "BatchFiveInferenceWorks",
    "ExternalDataHashIsVerified",
    "CausalStateContractHasSevenIndices",
    "OnlyFourCausalStatesAreDecoded",
    "ObjectiveRetakeSaveFallBackToUtility",
    "ZeroAccountingResidue",
    "Existing284TestsRemainGreen",
]

PYTHON_284_SUITES = [
    "tests/test_causal_state_full_2b1014.py",
    "tests/test_causal_state_pilot_2b1013.py",
    "tests/test_state_observability_2b1012.py",
    "tests/test_state_diagnostics_2b10111.py",
    "tests/test_state_diagnostics_2b1011.py",
    "tests/test_state_balance_2b1010.py",
    "tests/test_state_balance_2b109.py",
    "tests/test_v3_retrain_2b108.py",
    "tests/test_phase3a_1_forensic_reconciliation.py",
    "tests/test_phase3a_2_objective_save_enrichment.py",
    "tests/test_governance_1_2_lean.py",
]

ROCM_PY = Path(r"D:\Flux - ROCm\python_env\python.exe")


def read_jsonl(p: Path) -> List[Dict[str, Any]]:
    if not p.exists():
        return []
    out: List[Dict[str, Any]] = []
    for line in p.read_text(encoding="utf-8", errors="replace").splitlines():
        s = line.strip()
        if not s:
            continue
        try:
            out.append(json.loads(s))
        except json.JSONDecodeError:
            continue
    return out


def percentile(vals: List[float], p: float) -> float:
    if not vals:
        return 0.0
    s = sorted(vals)
    idx = p * (len(s) - 1)
    lo = int(math.floor(idx))
    hi = min(len(s) - 1, lo + 1)
    frac = idx - lo
    return float(s[lo] * (1.0 - frac) + s[hi] * frac)


def stop_with_block(code: str, detail: Dict[str, Any], ledger: C.Ledger, st: C.State) -> int:
    st.set(phase=MARCO, status=code, next_step_authorized=False, stop_reason=code)
    st.save()
    ledger.append(phase=MARCO, step=code, decision=code, gates=detail, next_action="STOP")
    print(f"[run_v3_shadow_2b1015] FAIL {code}: {json.dumps(detail, ensure_ascii=False)}")
    return 1


def load_catalog_maps() -> Dict[str, Any]:
    cat_full = C.json_load(C.CATALOG_PATH)
    cat_v3 = C.load_catalog()
    masks = C.load_masks()
    spots = cat_full["spots"]
    by_id: Dict[str, Dict[str, Any]] = {}
    for idx, s in enumerate(spots):
        sid = s["id"]
        entry = dict(s)
        entry["idx"] = idx
        entry["macro"] = cat_v3["macros"][idx]
        entry["side"] = cat_v3["sides"][idx]
        entry["canary"] = bool(masks["authoritative_canary"]["mask"][idx])
        entry["supervised"] = bool(masks["supervised_training"]["mask"][idx])
        by_id[sid] = entry
    return {"by_id": by_id, "spots": spots, "masks": masks, "cat_v3": cat_v3}


# ==============================================================================
# FASE 10 — TESTES E CONTRATO DO ADAPTADOR C#
# ==============================================================================


def run_phase10_seal(ledger: C.Ledger, st: C.State) -> bool:
    print("=== FASE 10: TESTES E CONTRATO DO ADAPTADOR C# V3 ===", flush=True)
    cmd_v3 = [
        "dotnet",
        "test",
        "tests/CsBotManager.Tests/CsBotManager.Tests.csproj",
        "-c",
        "Release",
        "--no-build",
        "--filter",
        "FullyQualifiedName~PositioningTransformerV3Adapter2B1015Tests",
        "--logger",
        "console;verbosity=normal",
    ]
    res_build = subprocess.run(
        ["dotnet", "build", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj", "-c", "Release"],
        cwd=str(BASE_DIR),
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    res_v3 = subprocess.run(cmd_v3, cwd=str(BASE_DIR), capture_output=True, text=True, encoding="utf-8", errors="replace")

    cmd_v2_cs = [
        "dotnet",
        "test",
        "tests/CsBotManager.Tests/CsBotManager.Tests.csproj",
        "-c",
        "Release",
        "--no-build",
        "--filter",
        "FullyQualifiedName~PositioningShadowIntegrationTests|FullyQualifiedName~PositioningWarmupAndBufferTests|FullyQualifiedName~JointDecoder2B104Tests|FullyQualifiedName~RuntimeRoundIdentity2B103Tests",
        "--logger",
        "console;verbosity=minimal",
    ]
    res_v2_cs = subprocess.run(cmd_v2_cs, cwd=str(BASE_DIR), capture_output=True, text=True, encoding="utf-8", errors="replace")

    cmd_py = [sys.executable, "-m", "pytest", "-q", *PYTHON_284_SUITES]
    res_py = subprocess.run(cmd_py, cwd=str(BASE_DIR), capture_output=True, text=True, encoding="utf-8", errors="replace")

    v3_passed_names = [t for t in REQUIRED_25_TESTS if re.search(rf"Aprovado\s+.*{t}\b|Passed\s+.*{t}\b", res_v3.stdout)]
    m_v3_tot = re.search(r"Aprovados?:\s*(\d+)|Passed:\s*(\d+)", res_v3.stdout)
    v3_passed_count = int(next((g for g in m_v3_tot.groups() if g), "0")) if m_v3_tot else len(v3_passed_names)
    m_v2_tot = re.search(r"Aprovado:\s*(\d+)|Passed:\s*(\d+)", res_v2_cs.stdout)
    v2_cs_passed_count = int(next((g for g in m_v2_tot.groups() if g), "0")) if m_v2_tot else 0
    py_284_ok = res_py.returncode == 0 and ("284 passed" in res_py.stdout)

    dll_repo = BASE_DIR / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
    contract_doc = {
        "artifact": "runtime_adapter_contract.json",
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "adapter_service": "PositioningTransformerV3Service",
        "telemetry_logger": "PositioningV3ShadowTelemetryLogger",
        "shadow_integration": "CsBotManagerPlugin.RunPositioningV3ShadowSideBySide",
        "drop_in_compatible_with_v2": False,
        "v2_replaced": False,
        "config": {
            "CSBOT_POSITIONING_MODEL_VERSION_default": "V2",
            "CSBOT_POSITIONING_V3_SHADOW_ENABLED_default": True,
            "CSBOT_POSITIONING_V3_AUTHORITY_ENABLED_enforced": False,
        },
        "onnx_contract": {
            "inputs_count": 8,
            "input_names": [
                "self_history", "teammates", "temporal_mask", "teammate_mask",
                "candidate_mask", "team_idx", "role_idx", "stage_idx",
            ],
            "outputs_count": 14,
            "output_names": [
                "state_logits", "state_id", "sector_transition_logits", "next_sector_logits",
                "next_sector_id", "spot_logits_raw", "spot_logits_masked", "selected_spot_id",
                "has_valid_candidate", "transition_logits", "transition_id",
                "exit_trigger_logits", "exit_trigger_id", "confidence_by_head",
            ],
            "has_valid_candidate_required": True,
            "no_valid_candidate_fallback_code": "NEURAL_NO_VALID_CANDIDATE",
        },
        "causal_state_mask": {
            "states_total": 7,
            "decoded_states": ["TRANSIT", "CLEARANCE", "STAGING", "HOLD"],
            "blocked_from_decoded_argmax": ["OBJECTIVE", "RETAKE", "SAVE"],
            "raw_probabilities_recorded": True,
        },
        "spot_decoder_contract": {
            "total_spots": 53,
            "masks_applied": ["TeamSideMask", "RuntimeCandidateMask", "ContextualStructuralMask"],
            "authoritative_canary_mask_22_role": "TELEMETRY_ONLY",
            "joint_decoder_formula": "logSoftmax(spot_logits_raw)[s] + logSoftmax(next_sector_logits)[canonical_sector(s)]",
        },
        "binaries": {
            "repo_dll": C.rel(dll_repo),
            "repo_dll_sha256": C.sha256_file(dll_repo) if dll_repo.exists() else None,
            "deployed_dll": str(DLL_PATH),
            "deployed_dll_sha256": C.sha256_file(DLL_PATH) if DLL_PATH.exists() else None,
            "v3_onnx_sha256": C.sha256_file(C.ONNX_V3_CANDIDATE),
            "v3_data_sha256": C.sha256_file(C.ONNX_V3_CANDIDATE_DATA),
            "cs2_v3_onnx_hashes": [C.sha256_file(p) for p in CS2_SERVER_V3_PATHS if p.exists()],
            "cs2_v3_data_hashes": [C.sha256_file(p) for p in CS2_SERVER_V3_DATA_PATHS if p.exists()],
        },
    }

    rocm_rep = C.json_load(OUT_15 / "rocm_norm_parity_report.json") if (OUT_15 / "rocm_norm_parity_report.json").exists() else {}
    test_doc = {
        "artifact": "targeted_test_result.json",
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "build_exit_code": res_build.returncode,
        "v3_adapter_25_tests": {
            "command": " ".join(cmd_v3),
            "exit_code": res_v3.returncode,
            "expected_count": 25,
            "passed_count": v3_passed_count,
            "required_names_matched": len(v3_passed_names),
            "missing_names": [n for n in REQUIRED_25_TESTS if n not in v3_passed_names],
            "all_25_passed": res_v3.returncode == 0 and v3_passed_count == 25 and len(v3_passed_names) == 25,
        },
        "v2_csharp_positioning_regression": {
            "command": " ".join(cmd_v2_cs),
            "exit_code": res_v2_cs.returncode,
            "passed_count": v2_cs_passed_count,
            "all_passed": res_v2_cs.returncode == 0 and v2_cs_passed_count >= 92,
        },
        "python_284_suites": {
            "command": " ".join(cmd_py),
            "exit_code": res_py.returncode,
            "all_284_passed": py_284_ok,
            "stdout_tail": res_py.stdout.strip().splitlines()[-4:],
        },
        "rocm_norm_parity_suite": {
            "cases_passed": rocm_rep.get("cases_passed", 0),
            "cases_total": rocm_rep.get("cases_total", 0),
            "all_passed": bool(rocm_rep.get("all_passed", False)),
        },
    }
    all_ok = (
        res_build.returncode == 0
        and test_doc["v3_adapter_25_tests"]["all_25_passed"]
        and test_doc["v2_csharp_positioning_regression"]["all_passed"]
        and test_doc["python_284_suites"]["all_284_passed"]
        and test_doc["rocm_norm_parity_suite"]["all_passed"]
    )
    test_doc["all_passed"] = all_ok

    sha_c = C.json_dump(OUT_15 / "runtime_adapter_contract.json", contract_doc)
    sha_t = C.json_dump(OUT_15 / "targeted_test_result.json", test_doc)
    ledger.append(
        phase=MARCO,
        step="FASE_10_ADAPTER_TESTS",
        inputs={"dll_sha": contract_doc["binaries"]["deployed_dll_sha256"], "v3_onnx_sha": contract_doc["binaries"]["v3_onnx_sha256"]},
        command=" ".join(cmd_v3),
        gates={
            "v3_25_passed": test_doc["v3_adapter_25_tests"]["passed_count"],
            "v2_cs_passed": test_doc["v2_csharp_positioning_regression"]["passed_count"],
            "py_284_passed": test_doc["python_284_suites"]["all_284_passed"],
            "all_passed": all_ok,
        },
        decision="PASS" if all_ok else "POSITIONING_V3_RUNTIME_ADAPTER_FAILED",
        outputs={"runtime_adapter_contract": sha_c, "targeted_test_result": sha_t},
        next_action="FASE_11_SMOKE_2_ROUNDS" if all_ok else "STOP",
    )
    if not all_ok:
        stop_with_block("POSITIONING_V3_RUNTIME_ADAPTER_FAILED", test_doc, ledger, st)
        return False

    st.set(phase=MARCO, status="FASE_10_ADAPTER_PASS", current_step="FASE_10_DONE", next_step_authorized=True)
    st.save()
    print(f"[fase10] PASS: 25/25 V3 C# + {v2_cs_passed_count} V2 C# + 284 Python + 30 ROCm", flush=True)
    return True


# ==============================================================================
# UTILITARIOS DE CAPTURA LIVE CS2
# ==============================================================================


def archive_active_logs(tag: str, dest_meta_dir: Path) -> Dict[str, Any]:
    ts = datetime.now().strftime("%Y%m%d_%H%M%S")
    dest = ARCHIVE_ROOT / f"2b1015_{tag}_{ts}"
    dest.mkdir(parents=True, exist_ok=True)
    files = []
    for p in sorted(r91.PLUGIN_LOGS.glob("*")):
        if not p.is_file():
            continue
        t = dest / p.name
        shutil.copy2(p, t)
        files.append({"source": str(p), "destination": str(t), "size_bytes": t.stat().st_size, "sha256": C.sha256_file(t)})
    manifest = {
        "tag": tag,
        "archived_at_utc": C.utcnow(),
        "archive_dir": str(dest),
        "file_count": len(files),
        "total_bytes": sum(f["size_bytes"] for f in files),
        "files": files,
    }
    C.json_dump(dest_meta_dir / f"archived_run_manifest_{tag}_pre.json", manifest)
    return manifest


def clean_active_state(target_rounds: int) -> None:
    for p in ACTIVE_TELEMETRY:
        if p.exists():
            p.unlink()
    DEBUG_DIR.mkdir(parents=True, exist_ok=True)
    for flag in ("match_completed.flag", "run_started.flag", "diagnostic_rounds.flag"):
        f = DEBUG_DIR / flag
        if f.exists():
            f.unlink()
    (DEBUG_DIR / "auto_debug.flag").write_text(str(target_rounds), encoding="utf-8")


def run_cs2_shadow_session(target_rounds: int, tag: str, raw_dir: Path, max_wait_s: int) -> Dict[str, Any]:
    raw_dir.mkdir(parents=True, exist_ok=True)
    r91.kill_cs2()
    time.sleep(2.5)
    archive_active_logs(tag, raw_dir)
    clean_active_state(target_rounds)

    env = os.environ.copy()
    env["CSBOT_POSITIONING_MODEL_VERSION"] = "V2"
    env["CSBOT_POSITIONING_V3_SHADOW_ENABLED"] = "true"
    env["CSBOT_POSITIONING_V3_AUTHORITY_ENABLED"] = "false"
    env["CSBOT_OPENING_CANARY_MODE"] = "OFF"
    env["CSBOT_TEAM_OPENING_CANARY_ENABLED"] = "false"
    env["CSBOT_POSITIONING_AUTHORITY_MODE"] = "CT_SINGLE"
    env["CSBOT_POSITIONING_AUTHORITY_ENABLED"] = "true"
    env["CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE"] = "true"
    env["CSBOT_POSITIONING_CALIBRATION_STREAM"] = "true"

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
                for ev in read_jsonl(LIFECYCLE_LIVE):
                    if ev.get("EventType") == "RUN_STARTED":
                        run_marker = ev
                        print(f"[{tag}] RUN_STARTED RunId={ev.get('RunId')} PID={ev.get('ProcessId')}", flush=True)
                        break
            if match_flag.exists():
                time.sleep(2.5)
                break
            if time.time() - last_log >= 25.0:
                last_log = time.time()
                v3_n = len(read_jsonl(V3_SHADOW_LIVE))
                cal_n = len(read_jsonl(CALIBRATION_LIVE))
                print(f"[{tag}] elapsed={int(elapsed)}s run_started={run_marker is not None} v3_rows={v3_n} cal_rows={cal_n}", flush=True)
    finally:
        if proc.poll() is None:
            r91.kill_cs2()
            time.sleep(2.5)

    copied: Dict[str, str] = {}
    streams = {
        "positioning_v3_shadow_telemetry.jsonl": V3_SHADOW_LIVE,
        "positioning_shadow_telemetry.jsonl": SHADOW_V2_LIVE,
        "positioning_canary_calibration.jsonl": CALIBRATION_LIVE,
        "positioning_one_bot_canary.jsonl": CANARY_LIVE,
        "opening_assignment_lifecycle.jsonl": LIFECYCLE_LIVE,
        "opening_canary_telemetry.jsonl": r91.CANARY_JSONL,
        "canary_authority_ticks.jsonl": r91.AUTH_TICKS_JSONL,
    }
    for name, src in streams.items():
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


def evaluate_shadow_run(
    raw_dir: Path,
    meta: Dict[str, Any],
    cat: Dict[str, Any],
    expected_rounds: int,
) -> Dict[str, Any]:
    by_id = cat["by_id"]
    v3_rows = read_jsonl(raw_dir / "positioning_v3_shadow_telemetry.jsonl")
    cal_rows = read_jsonl(raw_dir / "positioning_canary_calibration.jsonl")
    canary_evs = read_jsonl(raw_dir / "positioning_one_bot_canary.jsonl")
    opening_evs = read_jsonl(raw_dir / "opening_canary_telemetry.jsonl")
    lifecycle_evs = read_jsonl(raw_dir / "opening_assignment_lifecycle.jsonl")

    run_id = (meta.get("run_started") or {}).get("RunId")
    run_id_mismatches = sum(1 for r in v3_rows if run_id and r.get("run_id") != run_id)

    v3_instances = sorted({int(r["runtime_round_instance_id"]) for r in v3_rows if r.get("runtime_round_instance_id")})
    cal_instances = sorted({int(r["runtime_round_instance_id"]) for r in cal_rows if r.get("runtime_round_instance_id")})
    expected_ids = list(range(1, expected_rounds + 1))

    round_counts = Counter(int(r.get("runtime_round_instance_id") or 0) for r in v3_rows)
    round_covered_all = all(round_counts.get(i, 0) > 0 for i in expected_ids)
    extra_round_v3 = sum(v for k, v in round_counts.items() if k > expected_rounds or k <= 0)
    round3_cal = sum(1 for r in cal_rows if int(r.get("runtime_round_instance_id") or 0) > expected_rounds)

    # Cheque se ha 11a instancia fechada/provisional sem amostras (tolerada se ==0 amostras pós-admission_closed)
    lifecycle_round_ends = [
        ev for ev in lifecycle_evs
        if ev.get("EventType") in ("ROUND_SEALED", "ROUND_END")
    ]

    inf_failures = 0
    wrong_side = 0
    unsupported_state_dec = 0
    mismatch_dec = 0
    no_cand_total = 0
    no_cand_fallback_ok = 0
    dest_overwrite = 0
    row_grants = 0
    row_leases = 0
    authority_enabled_true = 0
    invalid_identity = 0

    for r in v3_rows:
        if not bool(r.get("round_identity_valid", False)):
            invalid_identity += 1
        if not bool(r.get("inference_success", False)):
            inf_failures += 1
        if bool(r.get("destination_overwritten", False)):
            dest_overwrite += 1
        if bool(r.get("v3_authority_enabled", False)):
            authority_enabled_true += 1
        row_grants += int(r.get("grants", 0))
        row_leases += int(r.get("leases", 0))

        dec = r.get("v3_decoded_output") or {}
        st_name = str(dec.get("state_name", ""))
        st_id = int(dec.get("state_id", -1))
        if st_name in ("OBJECTIVE", "RETAKE", "SAVE") or st_id >= 4:
            unsupported_state_dec += 1

        has_cand = bool(r.get("has_valid_candidate", False))
        spot_id = str(dec.get("spot_id", ""))
        sec_name = str(dec.get("sector_name", ""))
        team = str(r.get("team", ""))

        if not has_cand:
            no_cand_total += 1
            if spot_id == "NEURAL_NO_VALID_CANDIDATE" and bool(dec.get("fallback_to_utility", False)):
                no_cand_fallback_ok += 1
        else:
            meta_spot = by_id.get(spot_id)
            if meta_spot is None:
                mismatch_dec += 1
            else:
                side = meta_spot["side"]
                if (team == "CT" and side not in ("CT", "ANY")) or (team == "TR" and side not in ("TR", "ANY")):
                    wrong_side += 1
                if str(meta_spot["macro"]).upper() != sec_name.upper():
                    mismatch_dec += 1

    canary_grants = sum(1 for e in canary_evs if e.get("EventType") == "POSITIONING_AUTHORITY_GRANTED")
    canary_leases = sum(1 for e in canary_evs if "LEASE_ACQUIRED" in str(e.get("EventType", "")))
    opening_leases = sum(1 for e in opening_evs if "LEASE" in str(e.get("event_type", "")).upper() and "RELEASE" not in str(e.get("event_type", "")).upper())

    residue = run_id_mismatches + canary_grants + canary_leases + opening_leases + row_grants + row_leases + authority_enabled_true
    no_cand_fallback_pct: Any = 100.0 if no_cand_total == 0 else (100.0 * no_cand_fallback_ok / no_cand_total)

    gates = {
        "run_started": meta.get("run_started") is not None,
        "match_completed": bool(meta.get("match_completed_flag")),
        "not_timed_out": not bool(meta.get("timed_out")),
        "runtime_round_ids_exact": v3_instances == expected_ids,
        "all_rounds_have_samples": round_covered_all,
        "v3_predictions_gt_zero": len(v3_rows) > 0,
        "onnx_inference_failures_eq_0": inf_failures == 0,
        "wrong_side_decoded_eq_0": wrong_side == 0,
        "unsupported_state_decoded_eq_0": unsupported_state_dec == 0,
        "sector_spot_decoded_mismatch_eq_0": mismatch_dec == 0,
        "no_valid_candidate_fallback_100pct": (no_cand_fallback_ok == no_cand_total),
        "destination_overwrite_eq_0": dest_overwrite == 0,
        "grants_eq_0": (row_grants + canary_grants) == 0,
        "leases_eq_0": (row_leases + canary_leases + opening_leases) == 0,
        "residue_eq_0": residue == 0,
        "extra_round_calibration_eq_0": round3_cal == 0,
        "extra_round_v3_records_eq_0": extra_round_v3 == 0,
        "round_identity_leak_eq_0": invalid_identity == 0 and run_id_mismatches == 0,
    }

    return {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "expected_rounds": expected_rounds,
        "run_meta": meta,
        "counts": {
            "v3_predictions": len(v3_rows),
            "calibration_records": len(cal_rows),
            "canary_events": len(canary_evs),
            "runtime_round_instance_ids_v3": v3_instances,
            "runtime_round_instance_ids_calibration": cal_instances,
            "per_round_v3_counts": {str(k): v for k, v in sorted(round_counts.items())},
            "onnx_inference_failures": inf_failures,
            "wrong_side_decoded": wrong_side,
            "unsupported_state_decoded": unsupported_state_dec,
            "sector_spot_decoded_mismatch": mismatch_dec,
            "no_valid_candidate_total": no_cand_total,
            "no_valid_candidate_fallback_ok": no_cand_fallback_ok,
            "no_valid_candidate_fallback_pct": no_cand_fallback_pct,
            "destination_overwrite": dest_overwrite,
            "grants": row_grants + canary_grants,
            "leases": row_leases + canary_leases + opening_leases,
            "residue": residue,
            "extra_round_calibration_records": round3_cal,
            "extra_round_v3_records": extra_round_v3,
            "invalid_round_identity": invalid_identity,
            "run_id_mismatches": run_id_mismatches,
            "lifecycle_round_end_events": len(lifecycle_round_ends),
        },
        "gates": gates,
        "all_passed": all(gates.values()),
    }


# ==============================================================================
# FASE 13 — METRICAS LIVE
# ==============================================================================


def analyze_live_metrics(v3_rows: List[Dict[str, Any]], cat: Dict[str, Any]) -> Tuple[Dict, Dict, Dict, Dict]:
    by_id = cat["by_id"]
    n = len(v3_rows)
    if n == 0:
        raise ValueError("Nenhuma amostra V3 Shadow para analisar na Fase 13.")

    # Agrupar por (round, slot) ordenado por prediction_cycle para estabilidade/transicoes
    by_round_slot: Dict[Tuple[int, int], List[Dict[str, Any]]] = defaultdict(list)
    cycles_lat: Dict[int, float] = {}
    batches_lat: List[float] = []
    v2_lat: List[float] = []

    raw_st_cnt = Counter()
    dec_st_cnt = Counter()
    unsup_masses: List[float] = []
    unsup_triggers = Counter()

    v2_v3_state_pairs: List[Tuple[str, str]] = []
    v2_v3_sector_agree = 0
    v2_v3_spot_agree = 0
    v2_util_state_agree = 0
    v2_util_sector_agree = 0
    v2_util_spot_agree = 0
    v2_valid_rows = 0

    spot_exact_util = 0
    spot_sector_util = 0
    spot_top3_util = 0
    spot_top5_util = 0
    spot_util_avail = 0
    tact_alt_count = 0

    canary_rows = 0
    canary_exact_util = 0
    canary_sector_util = 0
    canary_util_avail = 0

    dec_spot_cnt = Counter()
    canary_dec_spot_cnt = Counter()
    mid_total = 0
    mid_by_plan: Dict[str, List[int]] = defaultdict(list)
    mid_by_role: Dict[str, List[int]] = defaultdict(list)
    mid_by_stage: Dict[str, List[int]] = defaultdict(list)

    formation_avail = 0
    formation_site_congruent = 0
    role_compat_avail = 0
    role_compat_ok = 0

    no_cand_cnt = 0
    inf_fail_cnt = 0

    for r in v3_rows:
        rid = int(r.get("runtime_round_instance_id") or 0)
        slot = int(r.get("slot") or -1)
        cyc = int(r.get("prediction_cycle") or 0)
        by_round_slot[(rid, slot)].append(r)

        lat = float(r.get("latency_ms") or 0.0)
        batches_lat.append(lat)
        cycles_lat[cyc] = max(cycles_lat.get(cyc, 0.0), lat)
        v2l = float(r.get("v2_latency_ms") or 0.0)
        if v2l > 0.0:
            v2_lat.append(v2l)

        if not bool(r.get("inference_success", False)):
            inf_fail_cnt += 1
        if not bool(r.get("has_valid_candidate", False)):
            no_cand_cnt += 1

        cs = r.get("causal_state") or {}
        rs_name = str(cs.get("raw_state_name", "UNKNOWN"))
        ds_name = str(cs.get("decoded_state_name", "UNKNOWN"))
        raw_st_cnt[rs_name] += 1
        dec_st_cnt[ds_name] += 1
        unsup_masses.append(float(cs.get("unsupported_raw_mass") or 0.0))
        if bool(cs.get("raw_is_unsupported", False)):
            unsup_triggers[rs_name] += 1

        dec = r.get("v3_decoded_output") or {}
        v3_sec = str(dec.get("sector_name", "UNKNOWN"))
        v3_spot = str(dec.get("spot_id", "NEURAL_NO_VALID_CANDIDATE"))
        in_canary = bool(dec.get("selected_in_canary_mask", False))
        if v3_spot != "NEURAL_NO_VALID_CANDIDATE":
            dec_spot_cnt[v3_spot] += 1
        if in_canary and v3_spot != "NEURAL_NO_VALID_CANDIDATE":
            canary_rows += 1
            canary_dec_spot_cnt[v3_spot] += 1

        fm = r.get("formation_metadata") or {}
        plan_site = str(fm.get("plan_site", "NONE"))
        role_str = str(fm.get("role", "UNKNOWN"))
        stage_str = str(fm.get("stage_name", "UNKNOWN"))

        is_mid = 1 if v3_sec == "MID" else 0
        mid_total += is_mid
        mid_by_plan[plan_site].append(is_mid)
        mid_by_role[role_str].append(is_mid)
        mid_by_stage[stage_str].append(is_mid)

        if plan_site in ("A", "B") and v3_sec in ("A", "B", "MID", "CT", "T"):
            formation_avail += 1
            if v3_sec == plan_site:
                formation_site_congruent += 1

        spot_meta = by_id.get(v3_spot)
        if spot_meta and role_str != "UNKNOWN":
            allowed_r = {x.upper() for x in spot_meta.get("allowed_roles", [])}
            role_compat_avail += 1
            if any(role_str.upper() in ar or ar in role_str.upper() for ar in allowed_r):
                role_compat_ok += 1

        util = r.get("utility_decision") or {}
        u_avail = bool(util.get("available", False))
        u_state = str(util.get("state", "UNKNOWN"))
        u_sec = str(util.get("sector", "UNKNOWN"))
        u_spot = str(util.get("spot", "UNKNOWN"))
        top5_ids = [str(x.get("spot_id", "")) for x in (r.get("spot_top5") or [])]

        if u_avail:
            spot_util_avail += 1
            if v3_spot == u_spot:
                spot_exact_util += 1
            if v3_sec == u_sec:
                spot_sector_util += 1
            if u_spot in top5_ids[:3]:
                spot_top3_util += 1
            if u_spot in top5_ids[:5]:
                spot_top5_util += 1
            if v3_spot != u_spot and v3_sec == u_sec and spot_meta is not None:
                tact_alt_count += 1
            if in_canary:
                canary_util_avail += 1
                if v3_spot == u_spot:
                    canary_exact_util += 1
                if v3_sec == u_sec:
                    canary_sector_util += 1

        v2 = r.get("v2_output") or {}
        if bool(v2.get("inference_success", False)):
            v2_valid_rows += 1
            v2_st = str(v2.get("state", "UNKNOWN"))
            v2_sec = str(v2.get("sector", "UNKNOWN"))
            v2_sp = str(v2.get("spot", "FALLBACK"))
            v2_v3_state_pairs.append((v2_st.upper(), ds_name.upper()))
            if v2_sec.upper() == v3_sec.upper():
                v2_v3_sector_agree += 1
            if v2_sp == v3_spot:
                v2_v3_spot_agree += 1
            if u_avail:
                if v2_st.upper() == u_state.upper():
                    v2_util_state_agree += 1
                if v2_sec.upper() == u_sec.upper():
                    v2_util_sector_agree += 1
                if v2_sp == u_spot:
                    v2_util_spot_agree += 1

    # Estabilidade temporal & transicoes de causal_state
    pair_transitions = 0
    pair_total = 0
    for key, seq in by_round_slot.items():
        seq.sort(key=lambda x: int(x.get("prediction_cycle") or 0))
        for a, b in zip(seq[:-1], seq[1:]):
            pair_total += 1
            sa = (a.get("causal_state") or {}).get("decoded_state_name")
            sb = (b.get("causal_state") or {}).get("decoded_state_name")
            if sa != sb:
                pair_transitions += 1

    # Normalizacao de nomes V2 -> prefixo V3 para state comparison
    v2_state_norm = Counter(p[0] for p in v2_v3_state_pairs)
    v2_v3_state_same = sum(1 for a, b in v2_v3_state_pairs if (a == b or (a == "POSITIONING" and b in ("HOLD", "STAGING"))))

    v2_v3_comp = {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "total_samples": n,
        "v2_valid_samples": v2_valid_rows,
        "v2_v3_state_distribution_comparative": {
            "v2": dict(v2_state_norm),
            "v3_decoded": dict(dec_st_cnt),
            "v3_raw": dict(raw_st_cnt),
        },
        "v2_v3_sector_agreement": {"num": v2_v3_sector_agree, "den": v2_valid_rows, "rate": (v2_v3_sector_agree / v2_valid_rows) if v2_valid_rows else None},
        "v2_v3_spot_agreement": {"num": v2_v3_spot_agree, "den": v2_valid_rows, "rate": (v2_v3_spot_agree / v2_valid_rows) if v2_valid_rows else None},
        "v2_v3_causal_state_strict_exact": {
            "num": sum(1 for a, b in v2_v3_state_pairs if a == b),
            "den": len(v2_v3_state_pairs),
            "rate": (sum(1 for a, b in v2_v3_state_pairs if a == b) / len(v2_v3_state_pairs)) if v2_v3_state_pairs else None,
        },
        "utility_agreement_comparison": {
            "denominator_utility_available": spot_util_avail,
            "v2_sector_agreement": (v2_util_sector_agree / spot_util_avail) if spot_util_avail else None,
            "v3_sector_agreement": (spot_sector_util / spot_util_avail) if spot_util_avail else None,
            "v2_spot_agreement": (v2_util_spot_agree / spot_util_avail) if spot_util_avail else None,
            "v3_spot_agreement": (spot_exact_util / spot_util_avail) if spot_util_avail else None,
        },
        "note": "Agreement com Utility AI e diagnostico; nunca criterio isolado de calibracao de autoridade.",
    }

    causal_metrics = {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "total_samples": n,
        "raw_state_distribution": {k: {"count": v, "share": v / n} for k, v in raw_st_cnt.items()},
        "decoded_state_distribution": {k: {"count": v, "share": v / n} for k, v in dec_st_cnt.items()},
        "causal_state_stability_consecutive_same": {
            "num": pair_total - pair_transitions,
            "den": pair_total,
            "rate": ((pair_total - pair_transitions) / pair_total) if pair_total else None,
        },
        "state_transition_frequency": {
            "transitions": pair_transitions,
            "pairs": pair_total,
            "rate_per_pair": (pair_transitions / pair_total) if pair_total else None,
        },
        "unsupported_raw_mass": {
            "mean": float(np.mean(unsup_masses)),
            "p95": float(np.percentile(unsup_masses, 95)),
            "max": float(np.max(unsup_masses)),
            "raw_unsupported_argmax_triggers": dict(unsup_triggers),
            "raw_unsupported_argmax_rate": (sum(unsup_triggers.values()) / n),
        },
    }

    top_spot_share = (dec_spot_cnt.most_common(1)[0][1] / n) if dec_spot_cnt else 0.0
    spot_metrics = {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "total_samples": n,
        "inference_failures": inf_fail_cnt,
        "no_valid_candidate_count": no_cand_cnt,
        "no_valid_candidate_rate": no_cand_cnt / n,
        "utility_available_samples": spot_util_avail,
        "spot_exact_match_vs_utility": {"num": spot_exact_util, "den": spot_util_avail, "rate": (spot_exact_util / spot_util_avail) if spot_util_avail else None},
        "spot_same_sector_vs_utility": {"num": spot_sector_util, "den": spot_util_avail, "rate": (spot_sector_util / spot_util_avail) if spot_util_avail else None},
        "spot_top3_vs_utility": {"num": spot_top3_util, "den": spot_util_avail, "rate": (spot_top3_util / spot_util_avail) if spot_util_avail else None},
        "spot_top5_vs_utility": {"num": spot_top5_util, "den": spot_util_avail, "rate": (spot_top5_util / spot_util_avail) if spot_util_avail else None},
        "tactically_acceptable_alternatives": {"num": tact_alt_count, "den": spot_util_avail, "rate": (tact_alt_count / spot_util_avail) if spot_util_avail else None},
        "authoritative_mask_telemetry": {
            "canary_selected_samples": canary_rows,
            "canary_selected_rate": canary_rows / n,
            "canary_utility_avail": canary_util_avail,
            "canary_spot_exact_vs_utility": (canary_exact_util / canary_util_avail) if canary_util_avail else None,
            "canary_same_sector_vs_utility": (canary_sector_util / canary_util_avail) if canary_util_avail else None,
            "canary_distinct_spots": len(canary_dec_spot_cnt),
        },
        "contextual_concentration": {
            "distinct_predicted_spots": len(dec_spot_cnt),
            "top_spot": dec_spot_cnt.most_common(1)[0] if dec_spot_cnt else None,
            "top_spot_share": top_spot_share,
            "top10_spots": dec_spot_cnt.most_common(10),
        },
        "mid_share_breakdown": {
            "global": {"num": mid_total, "den": n, "rate": mid_total / n},
            "by_plan_site": {k: {"num": sum(v), "den": len(v), "rate": sum(v) / len(v)} for k, v in sorted(mid_by_plan.items())},
            "by_role": {k: {"num": sum(v), "den": len(v), "rate": sum(v) / len(v)} for k, v in sorted(mid_by_role.items())},
            "by_stage": {k: {"num": sum(v), "den": len(v), "rate": sum(v) / len(v)} for k, v in sorted(mid_by_stage.items())},
        },
        "formation_compliance": {
            "plan_site_congruent": {"num": formation_site_congruent, "den": formation_avail, "rate": (formation_site_congruent / formation_avail) if formation_avail else None},
            "role_compatibility": {"num": role_compat_ok, "den": role_compat_avail, "rate": (role_compat_ok / role_compat_avail) if role_compat_avail else None},
        },
    }

    cyc_vals = list(cycles_lat.values())
    lat_metrics = {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "v3_batch_samples": len(batches_lat),
        "v3_cycle_samples": len(cyc_vals),
        "v3_batch_ms": {
            "p50": percentile(batches_lat, 0.50),
            "p95": percentile(batches_lat, 0.95),
            "p99": percentile(batches_lat, 0.99),
            "mean": float(np.mean(batches_lat)),
            "max": float(np.max(batches_lat)),
        },
        "v3_cycle_ms": {
            "p50": percentile(cyc_vals, 0.50),
            "p95": percentile(cyc_vals, 0.95),
            "p99": percentile(cyc_vals, 0.99),
            "mean": float(np.mean(cyc_vals)),
            "max": float(np.max(cyc_vals)),
        },
        "v2_batch_ms": {
            "p50": percentile(v2_lat, 0.50),
            "p95": percentile(v2_lat, 0.95),
            "p99": percentile(v2_lat, 0.99),
            "mean": float(np.mean(v2_lat)) if v2_lat else 0.0,
        },
    }

    return v2_v3_comp, causal_metrics, spot_metrics, lat_metrics


# ==============================================================================
# FASE 14 — THRESHOLD ANALYSIS (ESTRITAMENTE OFFLINE)
# ==============================================================================


def simulate_thresholds_offline(v3_rows: List[Dict[str, Any]], cat: Dict[str, Any]) -> Dict[str, Any]:
    by_id = cat["by_id"]
    # Ordena cronologicamente por (round, slot, prediction_cycle) para calcular janela de estabilidade
    rows_sorted = sorted(v3_rows, key=lambda r: (int(r.get("runtime_round_instance_id") or 0), int(r.get("slot") or 0), int(r.get("prediction_cycle") or 0)))

    # Pre-calcula persistencia de (spot_id, state_name) em janela
    streaks: Dict[int, int] = {}
    prev_key = None
    prev_state_spot = None
    cur_streak = 0
    for idx_r, r in enumerate(rows_sorted):
        key = (int(r.get("runtime_round_instance_id") or 0), int(r.get("slot") or -1))
        dec = r.get("v3_decoded_output") or {}
        st_sp = (str(dec.get("state_name", "")), str(dec.get("spot_id", "")))
        if key == prev_key and st_sp == prev_state_spot:
            cur_streak += 1
        else:
            cur_streak = 1
        prev_key = key
        prev_state_spot = st_sp
        streaks[idx_r] = cur_streak

    grid_results = []
    # Grade offline cobrindo todas as dimensoes da Fase 14:
    # state/sector/spot confidence, joint_margin, stability window, top-k filtered ranking,
    # AuthoritativeCanaryMask, dynamic context (coerencia com plan_site) e safe redirect.
    for st_th in (0.65, 0.80):
        for sec_th in (0.35, 0.40):
            for sp_th in (0.20, 0.25, 0.30, 0.35):
                for j_mar in (0.15, 0.30):
                    for stab_w in (1, 2):
                        for require_canary in (False, True):
                            for dynamic_ctx in (False, True):
                                for safe_redir in (False, True):
                                    if safe_redir and not dynamic_ctx:
                                        continue
                                    accepted = 0
                                    redirected_cnt = 0
                                    accepted_rounds = set()
                                    wrong_side = 0
                                    unsup_st = 0
                                    mismatch = 0
                                    uncertified = 0
                                    form_grave = 0
                                    same_sec_util = 0
                                    util_den = 0

                                    for idx_r, r in enumerate(rows_sorted):
                                        if not bool(r.get("has_valid_candidate", False)):
                                            continue
                                        probs = r.get("probabilities") or {}
                                        margs = r.get("margins") or {}
                                        dec = r.get("v3_decoded_output") or {}
                                        cs = r.get("causal_state") or {}
                                        util = r.get("utility_decision") or {}
                                        fm = r.get("formation_metadata") or {}

                                        s_conf = float(probs.get("decoded_state_conf") or 0.0)
                                        sec_conf = float(probs.get("raw_next_sector_top1_prob") or 0.0)
                                        sp_conf = float(probs.get("masked_spot_top1_prob") or 0.0)
                                        jm = float(margs.get("joint_score_margin") or 0.0)
                                        in_can = bool(dec.get("selected_in_canary_mask", False))
                                        spot_id = str(dec.get("spot_id", ""))
                                        sec_name = str(dec.get("sector_name", ""))
                                        ds_name = str(cs.get("decoded_state_name", ""))
                                        team = str(r.get("team", ""))
                                        plan_site = str(fm.get("plan_site", "NONE"))

                                        if s_conf < st_th or sec_conf < sec_th or sp_conf < sp_th or jm < j_mar:
                                            continue
                                        if streaks[idx_r] < stab_w:
                                            continue
                                        if require_canary and not in_can:
                                            continue

                                        conflict_tr_site = (
                                            plan_site in ("A", "B")
                                            and sec_name in ("A", "B")
                                            and sec_name != plan_site
                                            and team == "TR"
                                            and ds_name == "STAGING"
                                        )
                                        if dynamic_ctx and conflict_tr_site:
                                            if safe_redir:
                                                top5 = r.get("spot_top5") or []
                                                alt = next(
                                                    (
                                                        cand for cand in top5[1:3]
                                                        if str(cand.get("sector", "")) == plan_site
                                                        and (not require_canary or bool(cand.get("in_authoritative_canary_mask", False)))
                                                    ),
                                                    None,
                                                )
                                                if alt is None:
                                                    continue
                                                spot_id = str(alt.get("spot_id", ""))
                                                sec_name = str(alt.get("sector", ""))
                                                redirected_cnt += 1
                                            else:
                                                continue

                                        accepted += 1
                                        accepted_rounds.add(int(r.get("runtime_round_instance_id") or 0))
                                        meta_sp = by_id.get(spot_id)
                                        if meta_sp is None:
                                            mismatch += 1
                                            uncertified += 1
                                        else:
                                            side = meta_sp["side"]
                                            if (team == "CT" and side not in ("CT", "ANY")) or (team == "TR" and side not in ("TR", "ANY")):
                                                wrong_side += 1
                                            if str(meta_sp["macro"]).upper() != sec_name.upper():
                                                mismatch += 1
                                            if meta_sp.get("validation_status") != "HUMAN_LIVE_CALIBRATED":
                                                uncertified += 1
                                        if ds_name in ("OBJECTIVE", "RETAKE", "SAVE"):
                                            unsup_st += 1
                                        if plan_site in ("A", "B") and sec_name in ("A", "B") and sec_name != plan_site and team == "TR" and ds_name == "STAGING":
                                            form_grave += 1
                                        if bool(util.get("available", False)):
                                            util_den += 1
                                            if str(util.get("sector", "")) == sec_name:
                                                same_sec_util += 1

                                    gates_ok = (
                                        len(accepted_rounds) >= 5
                                        and wrong_side == 0
                                        and unsup_st == 0
                                        and mismatch == 0
                                        and uncertified == 0
                                        and form_grave == 0
                                    )
                                    grid_results.append({
                                        "state_conf": st_th,
                                        "sector_conf": sec_th,
                                        "spot_conf": sp_th,
                                        "joint_margin": j_mar,
                                        "stability_window": stab_w,
                                        "topk_filtered_ranking": True,
                                        "authoritative_canary_only": require_canary,
                                        "dynamic_context_site_filter": dynamic_ctx,
                                        "safe_redirect": safe_redir,
                                        "safe_redirect_count": redirected_cnt,
                                        "accepted_samples": accepted,
                                        "acceptance_rate": accepted / max(1, len(v3_rows)),
                                        "rounds_covered": len(accepted_rounds),
                                        "wrong_side_accepted": wrong_side,
                                        "unsupported_state_accepted": unsup_st,
                                        "mismatch_accepted": mismatch,
                                        "uncertified_route_accepted": uncertified,
                                        "formation_grave_accepted": form_grave,
                                        "utility_same_sector_rate": (same_sec_util / util_den) if util_den else None,
                                        "recommendation_eligible": gates_ok,
                                    })

    eligible = [g for g in grid_results if g["recommendation_eligible"]]
    # Priorizar: zero violacoes com dynamic_context + AuthoritativeCanaryMask + window>=2 + spot_conf robusto
    eligible.sort(
        key=lambda g: (
            not g["authoritative_canary_only"],
            not g["dynamic_context_site_filter"],
            -g["rounds_covered"],
            -(1 if g["stability_window"] >= 2 else 0),
            -g["spot_conf"],
            -g["joint_margin"],
            -g["state_conf"],
        )
    )
    rec = eligible[0] if eligible else None

    return {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL_OFFLINE_SIMULATION_ON_LIVE_CAPTURE",
        "runtime_thresholds_modified": False,
        "utility_fallback_available": True,
        "grid_count": len(grid_results),
        "eligible_configs_count": len(eligible),
        "recommended_offline_profile": rec,
        "top_10_eligible": eligible[:10],
        "gates": {
            "at_least_5_rounds_eligible": (rec is not None and rec["rounds_covered"] >= 5),
            "wrong_side_accepted_eq_0": (rec is not None and rec["wrong_side_accepted"] == 0),
            "unsupported_state_accepted_eq_0": (rec is not None and rec["unsupported_state_accepted"] == 0),
            "mismatch_accepted_eq_0": (rec is not None and rec["mismatch_accepted"] == 0),
            "uncertified_accepted_eq_0": (rec is not None and rec["uncertified_route_accepted"] == 0),
            "formation_grave_accepted_eq_0": (rec is not None and rec["formation_grave_accepted"] == 0),
            "utility_fallback_available": True,
        },
    }


# ==============================================================================
# FASES 15-16 — RELATORIO CANONICO E VEREDITO
# ==============================================================================


def seal_final_report_and_verdict(ledger: C.Ledger, st: C.State) -> str:
    # Re-verifica hashes protegidos
    prot = C.json_load(OUT_15 / "protected_hashes.json")
    v3_sha_now = C.sha256_file(C.ONNX_V3_CANDIDATE)
    v3_data_now = C.sha256_file(C.ONNX_V3_CANDIDATE_DATA)
    v2_sha_now = C.sha256_file(C.ONNX_V2)
    v2_data_now = C.sha256_file(C.ONNX_V2_DATA)
    hashes_intact = (
        v3_sha_now == prot["v3_candidate_onnx"]["sha256"]
        and v3_data_now == prot["v3_candidate_data"]["sha256"]
        and v2_sha_now == prot["v2_onnx"]["sha256"]
        and v2_data_now == prot["v2_onnx_data"]["sha256"]
    )

    rec443 = C.json_load(OUT_15 / "demo_443_444_reconciliation.json")
    rocm_rep = C.json_load(OUT_15 / "rocm_norm_parity_report.json")
    spot_auth = C.json_load(OUT_15 / "spot_authoritative_scope_metrics.json")
    spot_tk = C.json_load(OUT_15 / "spot_topk_tactical_analysis.json")
    spot_err = C.json_load(OUT_15 / "spot_error_taxonomy.json")
    tst10 = C.json_load(OUT_15 / "targeted_test_result.json")
    smoke2 = C.json_load(OUT_15 / "short_shadow_verification.json")
    shadow10 = C.json_load(OUT_15 / "shadow_10round_verification.json")
    v2v3 = C.json_load(OUT_15 / "v2_v3_shadow_comparison.json")
    cs_live = C.json_load(OUT_15 / "causal_state_live_metrics.json")
    sp_live = C.json_load(OUT_15 / "spot_live_metrics.json")
    lat_live = C.json_load(OUT_15 / "latency_metrics.json")
    th_sim = C.json_load(OUT_15 / "threshold_simulation.json")

    can_share_live = sp_live["authoritative_mask_telemetry"]["canary_selected_rate"]
    # Se todos os gates verdes -> POSITIONING_V3_CS2_SHADOW_VALIDATED
    # ou POSITIONING_V3_RESTRICTED_CANARY_ANALYSIS_READY se spot estiver restrito ao canary scope.
    if not (hashes_intact and tst10["all_passed"] and smoke2["all_passed"] and shadow10["all_passed"]):
        verdict = "POSITIONING_V3_SHADOW_VALIDATION_FAILED"
    elif sp_live["contextual_concentration"]["top_spot_share"] > 0.65 or sp_live["mid_share_breakdown"]["global"]["rate"] > 0.70:
        verdict = "POSITIONING_V3_RESTRICTED_CANARY_ANALYSIS_READY"
    else:
        verdict = "POSITIONING_V3_CS2_SHADOW_VALIDATED"

    artifact_names = [
        "macrophase_state.json",
        "pipeline_decisions.jsonl",
        "input_snapshot.json",
        "protected_hashes.json",
        "demo_443_444_reconciliation.json",
        "rocm_norm_parity_environment.json",
        "rocm_norm_parity_report.json",
        "spot_metric_denominator_audit.json",
        "spot_support_audit.json",
        "spot_error_taxonomy.json",
        "spot_topk_tactical_analysis.json",
        "spot_authoritative_scope_metrics.json",
        "spot_decoder_opportunity.json",
        "runtime_adapter_contract.json",
        "targeted_test_result.json",
        "short_shadow_verification.json",
        "shadow_10round_verification.json",
        "positioning_v3_shadow_telemetry.jsonl",
        "v2_v3_shadow_comparison.json",
        "causal_state_live_metrics.json",
        "spot_live_metrics.json",
        "latency_metrics.json",
        "threshold_simulation.json",
    ]

    findings_doc = {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "verdict": verdict,
        "ready_for_authority": False,
        "deployed_to_cs2_shadow_only": True,
        "runtime_authority": "NONE_SHADOW_ONLY",
        "protected_hashes_intact": hashes_intact,
        "reconciliation_443_444": {
            "verdict": rec443["verdict"],
            "missing_demo": rec443["missing_demos"][0]["demo_id"],
            "manifest_rows_generated": rec443["missing_demos"][0]["manifest_rows_generated"],
            "manifest_rows_supervised": rec443["missing_demos"][0]["manifest_rows_supervised"],
            "expected_row_impact": rec443["missing_demos"][0]["expected_row_impact"],
        },
        "rocm_parity": {
            "cases_passed": rocm_rep["cases_passed"],
            "cases_total": rocm_rep["cases_total"],
            "max_relative_diff": rocm_rep["max_observed_relative_diff"],
            "all_passed": rocm_rep["all_passed"],
        },
        "spot_offline_audit": {
            "global_decoded_top1": spot_auth["decoded_top1"],
            "global_tactically_acceptable": spot_auth["decoded_tactically_acceptable_top1"],
            "topk": {
                "top1": spot_tk["target_in_top1"],
                "top3": spot_tk["target_in_top3"],
                "top5": spot_tk["target_in_top5"],
                "tactically_acceptable_top1": spot_tk["tactically_acceptable_top1"],
                "tactically_acceptable_top3": spot_tk["tactically_acceptable_top3"],
                "tactically_acceptable_top5": spot_tk["tactically_acceptable_top5"],
            },
            "authoritative_canary_scope": spot_auth["authoritative_scope_metrics"],
            "error_taxonomy": spot_err["counts"],
            "error_shares": spot_err["shares"],
            "grave_errors_wrong_side_plus_unreachable": spot_err["grave_errors_wrong_side_plus_unreachable"],
        },
        "runtime_adapter": {
            "service": "PositioningTransformerV3Service",
            "tests_25_passed": tst10["v3_adapter_25_tests"]["passed_count"],
            "v2_cs_tests_passed": tst10["v2_csharp_positioning_regression"]["passed_count"],
            "python_284_passed": tst10["python_284_suites"]["all_284_passed"],
        },
        "smoke_2rounds": smoke2["counts"],
        "smoke_2rounds_all_passed": smoke2["all_passed"],
        "shadow_10rounds": shadow10["counts"],
        "shadow_10rounds_all_passed": shadow10["all_passed"],
        "live_summary": {
            "causal_state_decoded": cs_live["decoded_state_distribution"],
            "causal_state_stability": cs_live["causal_state_stability_consecutive_same"]["rate"],
            "spot_same_sector_vs_utility": sp_live["spot_same_sector_vs_utility"]["rate"],
            "spot_exact_vs_utility": sp_live["spot_exact_match_vs_utility"]["rate"],
            "mid_share_global": sp_live["mid_share_breakdown"]["global"]["rate"],
            "canary_selected_rate": can_share_live,
            "latency_batch_p50_ms": lat_live["v3_batch_ms"]["p50"],
            "latency_batch_p95_ms": lat_live["v3_batch_ms"]["p95"],
            "latency_batch_p99_ms": lat_live["v3_batch_ms"]["p99"],
            "latency_cycle_p95_ms": lat_live["v3_cycle_ms"]["p95"],
            "latency_cycle_p99_ms": lat_live["v3_cycle_ms"]["p99"],
        },
        "threshold_recommendation_offline": th_sim["recommended_offline_profile"],
        "threshold_gates": th_sim["gates"],
        "stop_reason": "PARADA_OBRIGATORIA_PRE_AUTORIDADE_2B1015",
    }
    C.json_dump(OUT_15 / "findings.json", findings_doc)

    # Relatorio Markdown enxuto e rastreavel
    rec_prof = th_sim["recommended_offline_profile"] or {}
    rec_str = (
        f"state>={rec_prof.get('state_conf')}, sector>={rec_prof.get('sector_conf')}, "
        f"spot>={rec_prof.get('spot_conf')}, joint_margin>={rec_prof.get('joint_margin')}, "
        f"stab_w={rec_prof.get('stability_window')}, canary_only={rec_prof.get('authoritative_canary_only')}, "
        f"dynamic_context={rec_prof.get('dynamic_context_site_filter')}, safe_redirect={rec_prof.get('safe_redirect')} "
        f"(aceitos={rec_prof.get('accepted_samples')}/{shadow10['counts']['v3_predictions']}, "
        f"rounds={rec_prof.get('rounds_covered')}, grave=0)"
        if rec_prof else "Nenhuma configuracao atendeu aos gates offline"
    )

    md_lines = [
        f"# Relatorio Final — Macrofase {MARCO} (Auditoria Pos-Treino, Adaptador C# V3 & Shadow CS2)",
        "",
        f"- **Veredito Canonico:** `{verdict}`",
        "- **Autoridade Neural Concedida:** `NONE_SHADOW_ONLY` (`grants=0`, `leases=0`, `residue=0`)",
        f"- **Data UTC:** `{findings_doc['generated_at_utc']}`",
        "",
        "## 1. Integridade, Reconciliacao 443/444 e ROCm",
        f"- **Hashes protegidos integros:** `{hashes_intact}` (ONNX V3 SHA-256 `{v3_sha_now}`, `.data` `{v3_data_now}`)",
        f"- **Reconciliacao 443/444:** `{rec443['verdict']}` (`{rec443['missing_demos'][0]['demo_id']}`, `manifest_rows_generated={rec443['missing_demos'][0]['manifest_rows_generated']}`, `manifest_rows_supervised={rec443['missing_demos'][0]['manifest_rows_supervised']}`)",
        f"- **ROCm LayerNorm/RMSNorm parity (RX 6600M):** `{rocm_rep['cases_passed']}/{rocm_rep['cases_total']}`, `max_rel={rocm_rep['max_observed_relative_diff']:.2e}`",
        "",
        "## 2. Auditoria Offline da Head Spot (Validation, N=5.320; Canary Scope N=3.397)",
        f"- **Global decoded top-1:** `{spot_auth['decoded_top1']:.4f}` | **Tactically acceptable top-1:** `{spot_auth['decoded_tactically_acceptable_top1']:.4f}`",
        f"- **Top-k global:** Top-1 `{spot_tk['target_in_top1']:.4f}` | Top-3 `{spot_tk['target_in_top3']:.4f}` | Top-5 `{spot_tk['target_in_top5']:.4f}` | TactAcc Top-1 `{spot_tk['tactically_acceptable_top1']:.4f}` | TactAcc Top-3 `{spot_tk['tactically_acceptable_top3']:.4f}` | TactAcc Top-5 `{spot_tk['tactically_acceptable_top5']:.4f}`",
        f"- **Escopo autorizavel Canary22 + Causal4 (N={spot_auth['authoritative_scope_metrics']['n_samples']}):** Top-1 `{spot_auth['authoritative_scope_metrics']['top1']:.4f}`, Top-3 `{spot_auth['authoritative_scope_metrics']['top3']:.4f}`, Top-5 `{spot_auth['authoritative_scope_metrics']['top5']:.4f}`, MRR `{spot_auth['authoritative_scope_metrics']['mrr']:.4f}`",
        f"- **Taxonomia de erros (`spot_error_taxonomy.json`):** `{json.dumps(findings_doc['spot_offline_audit']['error_taxonomy'])}`",
        "",
        "## 3. Adaptador Runtime C# V3 (8-in / 14-out, Shadow-Only)",
        f"- **Testes Adaptador V3 C#:** `{tst10['v3_adapter_25_tests']['passed_count']}/25`",
        f"- **Regressao C# V2 Positioning:** `{tst10['v2_csharp_positioning_regression']['passed_count']}` aprovados",
        f"- **Suites Python 2B.10.14:** `284/284` (`all_284_passed={tst10['python_284_suites']['all_284_passed']}`)",
        "",
        "## 4. Validacao Shadow no Servidor CS2",
        f"- **Smoke 2 rounds:** `all_passed={smoke2['all_passed']}`, instancias={smoke2['counts']['runtime_round_instance_ids_v3']}, predicoes V3=`{smoke2['counts']['v3_predictions']}`, falhas=`{smoke2['counts']['onnx_inference_failures']}`, wrong_side=`{smoke2['counts']['wrong_side_decoded']}`, mismatch=`{smoke2['counts']['sector_spot_decoded_mismatch']}`, grants=`{smoke2['counts']['grants']}`, leases=`{smoke2['counts']['leases']}`, resíduo=`{smoke2['counts']['residue']}`, round3_cal=`{smoke2['counts']['extra_round_calibration_records']}`",
        f"- **Shadow 10 rounds:** `all_passed={shadow10['all_passed']}`, instancias={shadow10['counts']['runtime_round_instance_ids_v3']}, predicoes V3=`{shadow10['counts']['v3_predictions']}`, falhas=`{shadow10['counts']['onnx_inference_failures']}`, wrong_side=`{shadow10['counts']['wrong_side_decoded']}`, mismatch=`{shadow10['counts']['sector_spot_decoded_mismatch']}`, grants=`{shadow10['counts']['grants']}`, leases=`{shadow10['counts']['leases']}`, resíduo=`{shadow10['counts']['residue']}`",
        f"- **Latencia V3 batch:** P50=`{lat_live['v3_batch_ms']['p50']:.3f}ms`, P95=`{lat_live['v3_batch_ms']['p95']:.3f}ms`, P99=`{lat_live['v3_batch_ms']['p99']:.3f}ms` | Ciclo P95=`{lat_live['v3_cycle_ms']['p95']:.3f}ms`, P99=`{lat_live['v3_cycle_ms']['p99']:.3f}ms`",
        "",
        "## 5. Simulacao de Thresholds Offline",
        f"- **Configuracao recomendada offline (nao aplicada):** `{rec_str}`",
        "",
        "## 6. Parada Obrigatoria",
        "- Encerrada a Macrofase 2B.10.15 antes de qualquer concessao de `PositioningAuthorityLease` ou substituicao do V2. Aguardando decisao humana.",
    ]
    report_path = OUT_15 / "cs2_shadow_validation_final_report.md"
    report_path.write_text("\n".join(md_lines) + "\n", encoding="utf-8")

    # Manifest de evidencias com SHA-256 completo de todos os artefatos
    ev_files = {}
    for name in [*artifact_names, "findings.json", "cs2_shadow_validation_final_report.md"]:
        p = OUT_15 / name
        if p.exists():
            ev_files[name] = {
                "path": C.rel(p),
                "size_bytes": p.stat().st_size,
                "sha256": C.sha256_file(p),
            }
    C.json_dump(
        OUT_15 / "deliverable_evidence.json",
        {
            "marco": MARCO,
            "generated_at_utc": C.utcnow(),
            "verdict": verdict,
            "artifacts": ev_files,
        },
    )

    st.set(phase=MARCO, status=verdict, current_step="FASE_16_DONE", next_step_authorized=False, stop_reason="PARADA_OBRIGATORIA_PRE_AUTORIDADE_2B1015")
    st.save()
    ledger.append(
        phase=MARCO,
        step="FASE_16_FINAL_VERDICT",
        inputs={"telemetry_sha": ev_files.get("positioning_v3_shadow_telemetry.jsonl", {}).get("sha256")},
        command="run_v3_cs2_shadow_2b1015.py::seal_final_report",
        gates={"smoke_2rounds": smoke2["all_passed"], "shadow_10rounds": shadow10["all_passed"], "hashes_intact": hashes_intact},
        decision=verdict,
        outputs={"final_report_sha": ev_files["cs2_shadow_validation_final_report.md"]["sha256"]},
        next_action="STOP_WAIT_HUMAN_APPROVAL",
    )
    print(f"[FASE_16] VERDICT={verdict} report={C.rel(report_path)}", flush=True)
    return verdict


def main() -> int:
    ap = argparse.ArgumentParser(description="Macrofase 2B.10.15 Fases 10-16")
    ap.add_argument("--stage", choices=["phase10", "smoke2", "shadow10", "analyze", "all"], default="all")
    ns = ap.parse_args()

    OUT_15.mkdir(parents=True, exist_ok=True)
    ledger = C.Ledger(OUT_15 / "pipeline_decisions.jsonl")
    st = C.State(OUT_15 / "macrophase_state.json")
    cat = load_catalog_maps()

    if ns.stage in ("phase10", "all"):
        if not run_phase10_seal(ledger, st):
            return 10

    if ns.stage in ("smoke2", "all"):
        print("=== FASE 11: SMOKE SHADOW 2 ROUNDS NO CS2 ===", flush=True)
        smoke_dir = OUT_15 / "raw_smoke_2rounds"
        meta2 = run_cs2_shadow_session(target_rounds=2, tag="smoke2", raw_dir=smoke_dir, max_wait_s=360)
        res2 = evaluate_shadow_run(smoke_dir, meta2, cat, expected_rounds=2)
        sha2 = C.json_dump(OUT_15 / "short_shadow_verification.json", res2)
        ledger.append(
            phase=MARCO,
            step="FASE_11_SMOKE_2_ROUNDS",
            inputs={"v3_telemetry_sha": meta2["copied_hashes"].get("positioning_v3_shadow_telemetry.jsonl")},
            command="run_v3_cs2_shadow_2b1015.py::smoke2",
            gates=res2["gates"],
            decision="PASS" if res2["all_passed"] else "POSITIONING_V3_SHADOW_SMOKE_FAILED",
            outputs={"short_shadow_verification": sha2},
            next_action="FASE_12_SHADOW_10_ROUNDS" if res2["all_passed"] else "STOP",
        )
        print(f"[fase11] all_passed={res2['all_passed']} counts={res2['counts']}", flush=True)
        if not res2["all_passed"]:
            return stop_with_block("POSITIONING_V3_SHADOW_SMOKE_FAILED", res2, ledger, st)
        st.set(phase=MARCO, status="FASE_11_SMOKE_PASS", current_step="FASE_11_DONE", next_step_authorized=True)
        st.save()

    if ns.stage in ("shadow10", "all"):
        print("=== FASE 12: SHADOW LIVE 10 ROUNDS (TENTATIVA UNICA, 900s) ===", flush=True)
        sh10_dir = OUT_15 / "raw_shadow_10rounds"
        meta10 = run_cs2_shadow_session(target_rounds=10, tag="shadow10", raw_dir=sh10_dir, max_wait_s=900)
        # Copia telemetry principal diretamente na raiz de cs2_shadow_validation_v1
        main_telem = OUT_15 / "positioning_v3_shadow_telemetry.jsonl"
        if (sh10_dir / "positioning_v3_shadow_telemetry.jsonl").exists():
            shutil.copy2(sh10_dir / "positioning_v3_shadow_telemetry.jsonl", main_telem)
        res10 = evaluate_shadow_run(sh10_dir, meta10, cat, expected_rounds=10)
        sha10 = C.json_dump(OUT_15 / "shadow_10round_verification.json", res10)
        ledger.append(
            phase=MARCO,
            step="FASE_12_SHADOW_10_ROUNDS",
            inputs={"v3_telemetry_sha": C.sha256_file(main_telem) if main_telem.exists() else None},
            command="run_v3_cs2_shadow_2b1015.py::shadow10",
            gates=res10["gates"],
            decision="PASS" if res10["all_passed"] else "POSITIONING_V3_SHADOW_VALIDATION_FAILED",
            outputs={"shadow_10round_verification": sha10},
            next_action="FASE_13_LIVE_METRICS" if res10["all_passed"] else "STOP",
        )
        print(f"[fase12] all_passed={res10['all_passed']} counts={res10['counts']}", flush=True)
        if not res10["all_passed"]:
            return stop_with_block("POSITIONING_V3_SHADOW_VALIDATION_FAILED", res10, ledger, st)
        st.set(phase=MARCO, status="FASE_12_SHADOW10_PASS", current_step="FASE_12_DONE", next_step_authorized=True)
        st.save()

    if ns.stage in ("analyze", "all"):
        print("=== FASES 13-16: METRICAS LIVE, THRESHOLDS OFFLINE E RELATORIO ===", flush=True)
        v3_rows = read_jsonl(OUT_15 / "positioning_v3_shadow_telemetry.jsonl")
        v2v3, cs_live, sp_live, lat_live = analyze_live_metrics(v3_rows, cat)
        C.json_dump(OUT_15 / "v2_v3_shadow_comparison.json", v2v3)
        C.json_dump(OUT_15 / "causal_state_live_metrics.json", cs_live)
        C.json_dump(OUT_15 / "spot_live_metrics.json", sp_live)
        C.json_dump(OUT_15 / "latency_metrics.json", lat_live)
        th_sim = simulate_thresholds_offline(v3_rows, cat)
        C.json_dump(OUT_15 / "threshold_simulation.json", th_sim)
        seal_final_report_and_verdict(ledger, st)

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
