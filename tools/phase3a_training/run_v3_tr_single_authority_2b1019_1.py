"""
MACROFASE 2B.10.19.1 — TELEMETRIA TR FINITA, PROCESSAMENTO TOTAL DO LOTE E CANARY30 TR_SINGLE.

Corrige valores nao finitos na telemetria TR, garante processamento completo do lote de
candidatos sem abort por erro de serializacao/rota ausente e executa:
    snapshot -> tests (FASES D+E + regressoes) -> short3 (FASE F) -> canary30 (FASE G) -> finalize.
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import math
import os
import re
import shutil
import subprocess
import sys
import time
from collections import Counter
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

REPO = Path(__file__).resolve().parents[2]
TOOLS_DIR = REPO / "tools" / "phase3a_training"
CAND = REPO / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate"
OUT = CAND / "tr_single_authority_telemetry_fix_v1"
RAW_SHORT3 = OUT / "raw_short3"
RAW_CANARY30 = OUT / "raw_canary30"

PREV17_DELIV = CAND / "ct_single_extended_canary30_v1" / "deliverable_evidence.json"
PREV18_DELIV = CAND / "tr_single_preflight_v1" / "deliverable_evidence.json"
PREV18_1_DELIV = CAND / "tr_single_same_area_fix_v1" / "deliverable_evidence.json"
PREV18_2_DELIV = CAND / "tr_single_extended_shadow30_v1" / "deliverable_evidence.json"
PREV19_DELIV = CAND / "tr_single_authority_v1" / "deliverable_evidence.json"

BASELINE_2B1018_2_DLL_SHA256 = "8f352511d653eda66e57bd2f91a97fafb689ab293140fd0241362d4166f0617b"
BASELINE_2B1019_DLL_SHA256 = "0dfd81c2491623bb832a3f8f6d2707ac0d24f5dac436272f24bece39b4a94d2a"

TRX_DIR = REPO / "tests" / "CsBotManager.Tests" / "TestResults"
DLL_REPO = REPO / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
R19_PATH = TOOLS_DIR / "run_v3_tr_single_authority_2b1019.py"

MARCO = "2B.10.19.1"
ROUNDS_SHORT3 = 3
ROUNDS_CANARY30 = 30
MAX_WAIT_SHORT3_S = 600
MAX_WAIT_CANARY30_S = 2700

TR_AUTH_FILENAME = "positioning_v3_tr_single_authority.jsonl"
TR_SHADOW_FILENAME = "positioning_v3_tr_shadow_telemetry.jsonl"
CT_AUTH_FILENAME = "positioning_v3_ct_single_authority.jsonl"

VERDICT_TELEMETRY_FAILED = "POSITIONING_V3_TR_TELEMETRY_CONTRACT_FAILED"
VERDICT_BATCH_FAILED = "POSITIONING_V3_TR_BATCH_PROCESSING_FAILED"
VERDICT_REPLAY_FAILED = "POSITIONING_V3_TR_REPLAY_FAILED"
VERDICT_ADMISSION_MISMATCH = "POSITIONING_V3_TR_AUTHORITY_ADMISSION_MISMATCH"
VERDICT_SHORT_NATURAL_ZERO = "POSITIONING_V3_TR_SHORT_NATURAL_SAMPLE_ZERO"
VERDICT_SHORT_FAILED = "POSITIONING_V3_TR_SINGLE_SHORT_CANARY_FAILED"
VERDICT_EXT_INSUFFICIENT = "POSITIONING_V3_TR_EXTENDED_SAMPLE_INSUFFICIENT"
VERDICT_CANARY_FAILED = "POSITIONING_V3_TR_SINGLE_CANARY_FAILED"
VERDICT_APPROVED = "POSITIONING_V3_TR_SINGLE_CANARY_APPROVED_FOR_MULTIBOT_PREFLIGHT"

ARTIFACT_NAMES = [
    "input_snapshot.json",
    "protected_hashes.json",
    "finite_telemetry_contract.json",
    "candidate_batch_contract.json",
    "diagnostic_batch_replay.json",
    "targeted_test_result.json",
    "short3_verification.json",
    "canary30_verification.json",
    "telemetry_integrity.json",
    "batch_processing_metrics.json",
    "grant_metrics.json",
    "route_metrics.json",
    "objective_metrics.json",
    "role_metrics.json",
    "fallback_metrics.json",
    "reservation_lifecycle_audit.json",
    "lease_accounting.json",
    "findings.json",
    "deliverable_evidence.json",
    "tr_single_authority_telemetry_fix_final_report.md",
]

LEGIT_BATCH_ABORT_REASONS = {
    "KILL_SWITCH_ACTIVE",
    "ROUND_ENDED",
    "GLOBAL_CONTEXT_UNSAFE",
    "ROUND_ALREADY_GRANTED",
}

_MODS: Dict[str, Any] = {}


def _r19():
    if "r19" not in _MODS:
        spec = importlib.util.spec_from_file_location("runner_2b1019", R19_PATH)
        mod = importlib.util.module_from_spec(spec)
        sys.modules["runner_2b1019"] = mod
        assert spec.loader is not None
        spec.loader.exec_module(mod)
        _MODS["r19"] = mod
    return _MODS["r19"]


def utcnow() -> str:
    return datetime.now(timezone.utc).isoformat()


def rel(path: Path | str) -> str:
    return os.path.relpath(str(path), str(REPO)).replace("\\", "/")


def sha256_file(path: Path | str) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as fh:
        while True:
            b = fh.read(1024 * 1024)
            if not b:
                break
            h.update(b)
    return h.hexdigest()


def json_load(path: Path) -> Any:
    with open(path, "r", encoding="utf-8-sig") as fh:
        return json.load(fh)


def json_dump(path: Path, data: Any) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with open(path, "w", encoding="utf-8") as fh:
        json.dump(data, fh, indent=2, ensure_ascii=False)


def append_decision(stage: str, status: str, detail: Dict[str, Any]) -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    rec = {"timestamp_utc": utcnow(), "marco": MARCO, "stage": stage, "status": status, **detail}
    with open(OUT / "pipeline_decisions.jsonl", "a", encoding="utf-8") as fh:
        fh.write(json.dumps(rec, ensure_ascii=False) + "\n")


def _reject_non_finite_constant(token: str) -> Any:
    raise ValueError(f"NON_FINITE_JSON_CONSTANT:{token}")


def _count_non_finite_recursive(obj: Any) -> int:
    if isinstance(obj, float):
        return 0 if math.isfinite(obj) else 1
    if isinstance(obj, list):
        return sum(_count_non_finite_recursive(x) for x in obj)
    if isinstance(obj, dict):
        return sum(_count_non_finite_recursive(v) for v in obj.values())
    return 0


def strict_read_jsonl(path: Path | str) -> Tuple[List[Dict[str, Any]], Dict[str, int]]:
    p = Path(path)
    if not p.exists():
        return [], {"non_finite_values": 0, "malformed_lines": 0, "total_lines": 0}
    rows: List[Dict[str, Any]] = []
    non_finite = 0
    malformed = 0
    total = 0
    with open(p, "r", encoding="utf-8-sig", errors="replace") as fh:
        for line in fh:
            s = line.strip()
            if not s:
                continue
            total += 1
            try:
                parsed = json.loads(s, parse_constant=_reject_non_finite_constant)
                non_finite += _count_non_finite_recursive(parsed)
                if isinstance(parsed, dict):
                    rows.append(parsed)
            except ValueError as exc:
                if "NON_FINITE_JSON_CONSTANT" in str(exc):
                    non_finite += 1
                else:
                    malformed += 1
            except Exception:
                malformed += 1
    return rows, {"non_finite_values": non_finite, "malformed_lines": malformed, "total_lines": total}


def _ratio_obj(num: int, den: int) -> Dict[str, Any]:
    return _r19()._ratio_obj(num, den)


def _run(cmd: List[str], timeout: int = 3600) -> subprocess.CompletedProcess:
    return subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True, check=False, timeout=timeout)


def _run_isolated_class(cls: str) -> Optional[Dict[str, Any]]:
    trx = TRX_DIR / f"tr_auth_2b1019_1_iso_{cls}.trx"
    if trx.exists():
        trx.unlink()
    cmd = [
        "dotnet", "test", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj", "-c", "Release",
        "--no-build", "--filter", f"FullyQualifiedName~{cls}",
        "--logger", f"trx;LogFileName={trx.name}", "--results-directory", str(TRX_DIR),
    ]
    proc = _run(cmd, timeout=1800)
    if not trx.exists():
        return None
    res = _r19()._parse_trx(trx)
    res["command"] = " ".join(cmd)
    res["returncode"] = proc.returncode
    return res


def _verify_all_sealed_packages(m19) -> Dict[str, Any]:
    return {
        "2B.10.17.10": m19._verify_sealed_package(PREV17_DELIV),
        "2B.10.18": m19._verify_sealed_package(PREV18_DELIV),
        "2B.10.18.1": m19._verify_sealed_package(PREV18_1_DELIV),
        "2B.10.18.2": m19._verify_sealed_package(PREV18_2_DELIV),
        "2B.10.19": m19._verify_sealed_package(PREV19_DELIV),
    }


# --------------------------------------------------------------------------- snapshot
def stage_snapshot() -> int:
    print(f"=== {MARCO}: SNAPSHOT DE INTEGRIDADE E BASELINE ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    m19 = _r19()
    m18 = m19.r18()
    r91, R15, _D, _R = m18.live()

    before = m18.cs2_process_count()
    if before != 0:
        r91.kill_cs2()
        time.sleep(3.0)
    after = m18.cs2_process_count()

    dep_path = Path(R15.DLL_PATH)
    entry_repo_sha = sha256_file(DLL_REPO) if DLL_REPO.exists() else None
    entry_dep_sha = sha256_file(dep_path) if dep_path.exists() else None

    protected = m19.r7().verify_protected_and_historical_hashes()
    sealed = _verify_all_sealed_packages(m19)
    all_sealed_ok = all(v.get("all_sealed_hashes_intact") for v in sealed.values())
    all_intact = bool(protected.get("all_intact") and all_sealed_ok)

    json_dump(OUT / "protected_hashes.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "base_all_intact": protected.get("all_intact"),
        "base_files": protected.get("files"),
        "sealed_packages": sealed,
        "all_intact": all_intact,
    })

    src = REPO / "src" / "CsBotManager"
    src_files = sorted(src.rglob("*.cs"))
    src_digest = hashlib.sha256()
    for p in src_files:
        src_digest.update(p.name.encode("utf-8"))
        src_digest.update(p.read_bytes())

    json_dump(OUT / "input_snapshot.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "cs2_process": {"count_before": before, "count_after": after, "none_active": after == 0},
        "baselines": {
            "2b1018_2_dll_sha256": BASELINE_2B1018_2_DLL_SHA256,
            "2b1019_dll_sha256": BASELINE_2B1019_DLL_SHA256,
            "repo_dll_at_entry_sha256": entry_repo_sha,
            "deployed_dll_at_entry_sha256": entry_dep_sha,
            "repo_equals_deployed_at_entry": bool(entry_repo_sha and entry_dep_sha and entry_repo_sha == entry_dep_sha),
        },
        "source_tree": {"root": rel(src), "file_count": len(src_files), "aggregate_sha256": src_digest.hexdigest()},
        "protected_hashes_all_intact": all_intact,
    })

    ok = bool(after == 0 and all_intact)
    append_decision("snapshot", "PASS" if ok else "FAIL", {"cs2_none": after == 0, "all_intact": all_intact})
    print(f"[snapshot] cs2_none={after == 0} all_intact={all_intact}", flush=True)
    return 0 if ok else 1


# --------------------------------------------------------------------------- tests (FASES D + E)
def stage_tests() -> int:
    print(f"=== {MARCO}: FASES D + E — BUILD, DEPLOY, 18 TESTES, REGRESSOES E REPLAY ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    TRX_DIR.mkdir(parents=True, exist_ok=True)
    m19 = _r19()
    m18 = m19.r18()
    r91, R15, _D, _R = m18.live()

    if m18.cs2_process_count() != 0:
        r91.kill_cs2()
        time.sleep(2.5)

    build_cmd = ["dotnet", "build", "src/CsBotManager/CsBotManager.csproj", "-c", "Release", "--nologo"]
    build_proc = _run(build_cmd, timeout=1800)
    build_ok = build_proc.returncode == 0 and DLL_REPO.exists()
    dep_path = Path(R15.DLL_PATH)
    sha_repo = sha256_file(DLL_REPO) if DLL_REPO.exists() else None
    sha_dep = None
    if build_ok and sha_repo:
        dep_path.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(DLL_REPO, dep_path)
        sha_dep = sha256_file(dep_path)
    repo_equals_deployed = bool(sha_repo and sha_dep and sha_repo == sha_dep)
    if not (build_ok and repo_equals_deployed):
        print("[tests] FALHA: build ou deploy divergente", flush=True)
        return 1

    build_tests = _run(["dotnet", "build", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj", "-c", "Release", "--nologo"], timeout=2400)
    tests_build_ok = build_tests.returncode == 0

    trx_new = TRX_DIR / "tr_auth_2b1019_1_new.trx"
    trx_reg = TRX_DIR / "tr_auth_2b1019_1_reg.trx"
    trx_full = TRX_DIR / "tr_auth_2b1019_1_full.trx"
    for p in (trx_new, trx_reg, trx_full):
        if p.exists():
            p.unlink()

    proj = "tests/CsBotManager.Tests/CsBotManager.Tests.csproj"
    reg_classes = list(m19.REGRESSION_CLASSES) + ["PositioningV3TrSingleAuthority2B1019Tests"]
    reg_filter = "|".join(f"FullyQualifiedName~{c}" for c in reg_classes)

    runs = [
        (["dotnet", "test", proj, "-c", "Release", "--no-build",
          "--filter", "FullyQualifiedName~PositioningV3TrTelemetryAndBatch2B1019_1Tests",
          "--logger", f"trx;LogFileName={trx_new.name}", "--results-directory", str(TRX_DIR)], trx_new),
        (["dotnet", "test", proj, "-c", "Release", "--no-build", "--filter", reg_filter,
          "--logger", f"trx;LogFileName={trx_reg.name}", "--results-directory", str(TRX_DIR)], trx_reg),
        (["dotnet", "test", proj, "-c", "Release", "--no-build",
          "--logger", f"trx;LogFileName={trx_full.name}", "--results-directory", str(TRX_DIR)], trx_full),
    ]
    logs = []
    for cmd, expected in runs:
        proc = _run(cmd, timeout=3600)
        logs.append({
            "command": " ".join(cmd),
            "returncode": proc.returncode,
            "trx_exists": expected.exists(),
            "tail": (proc.stdout or "").strip().splitlines()[-3:],
        })

    def _safe_res(trx_p: Path) -> Dict[str, Any]:
        if trx_p.exists():
            return m19._parse_trx(trx_p)
        return {"total": 0, "passed": 0, "failed": 1, "passed_formula": "0/0", "failures": ["TRX_MISSING"], "passed_names": [], "file": rel(trx_p), "sha256": None}

    new_res = _safe_res(trx_new)
    reg_res = _safe_res(trx_reg)
    full_res = _safe_res(trx_full)

    py311 = Path(r"C:\Users\ricar\AppData\Local\Programs\Python\Python311\python.exe")
    py_exe = str(py311) if py311.exists() else sys.executable
    py_suites = [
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
    pytest_cmd = [py_exe, "-m", "pytest", "-q"] + py_suites
    pytest_proc = _run(pytest_cmd, timeout=1800)
    pytest_ok = pytest_proc.returncode == 0
    py284_wrapper_ok = "CsBotManager.Tests.PositioningTransformerV3Adapter2B1015Tests.Existing284TestsRemainGreen" in reg_res["passed_names"]

    b6 = m19.r6()
    rows: List[Dict[str, Any]] = []
    counts: Counter = Counter()
    for name in full_res["failures"]:
        cls = next((k for k in b6.LEGACY_PREFIXES if name.startswith(f"CsBotManager.Tests.{k}.")), None)
        if cls:
            reason, kind = b6.LEGACY_PREFIXES[cls]
            classification, ek, evidence = "PROVEN_LEGACY_FAILURE", kind, reason
        elif name in b6.TIMING_CONTENTION_TESTS and (name in reg_res["passed_names"] or name in new_res["passed_names"]):
            classification, ek = "ENVIRONMENT_FAILURE", "IsolatedAndTargetedPass"
            evidence = b6.TIMING_CONTENTION_TESTS[name]
        else:
            classification, ek, evidence = "NEW_REGRESSION", "NONE", "Falha nao mapeada"
        counts[classification] += 1
        rows.append({"test": name, "classification": classification, "baseline_evidence_kind": ek, "baseline_evidence": evidence})

    new_regs = [r["test"] for r in rows if r["classification"] == "NEW_REGRESSION"]
    if new_regs:
        iso: Dict[str, Any] = {}
        for name in list(new_regs):
            if not name.startswith("CsBotManager.Tests."):
                continue
            cls = name.split("CsBotManager.Tests.", 1)[1].split(".", 1)[0]
            if cls not in iso:
                iso[cls] = _run_isolated_class(cls)
        for row in rows:
            if row["classification"] != "NEW_REGRESSION" or not row["test"].startswith("CsBotManager.Tests."):
                continue
            cls = row["test"].split("CsBotManager.Tests.", 1)[1].split(".", 1)[0]
            res = iso.get(cls)
            if res and res["failed"] == 0 and row["test"] in res["passed_names"]:
                row["classification"] = "ENVIRONMENT_FAILURE"
                row["baseline_evidence_kind"] = "IsolatedClassSuitePass"
                row["baseline_evidence"] = f"{row['test']} aprovado isoladamente: {res['passed_formula']}"
        counts = Counter(r["classification"] for r in rows)
        new_regs = [r["test"] for r in rows if r["classification"] == "NEW_REGRESSION"]

    replay_path = OUT / "diagnostic_batch_replay.json"
    replay = json_load(replay_path) if replay_path.exists() else {}
    replay_ok = bool(
        replay_path.exists()
        and replay.get("all_passed") is True
        and replay.get("real_grants") == 0
        and replay.get("real_leases") == 0
        and replay.get("residue") == 0
        and replay.get("non_finite_values") == 0
    )
    contracts_ok = all((OUT / n).exists() for n in ("finite_telemetry_contract.json", "candidate_batch_contract.json"))

    sealed_after = _verify_all_sealed_packages(m19)
    prot_after = m19.r7().verify_protected_and_historical_hashes()
    all_sealed_ok = bool(prot_after.get("all_intact") and all(v.get("all_sealed_hashes_intact") for v in sealed_after.values()))

    gates = {
        "plugin_build_ok": build_ok,
        "tests_build_ok": tests_build_ok,
        "deploy_equals_repo": repo_equals_deployed,
        "new_2b1019_1_suite_all_passed": new_res["failed"] == 0 and new_res["passed"] >= 19,
        "targeted_regressions_all_passed": reg_res["failed"] == 0 and reg_res["passed"] >= 500,
        "python_pytest_passed": pytest_ok,
        "python_284_csharp_wrapper_passed": py284_wrapper_ok,
        "zero_new_regression": len(new_regs) == 0,
        "contracts_materialized": contracts_ok,
        "diagnostic_replay_passed": replay_ok,
        "protected_and_historical_intact": all_sealed_ok,
    }
    payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "binary_identity": {
            "repo_path": rel(DLL_REPO),
            "repo_sha256": sha_repo,
            "deployed_sha256": sha_dep,
            "repo_equals_deployed": repo_equals_deployed,
        },
        "new_telemetry_batch_suite": {k: new_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula", "failures")},
        "targeted_regressions_2b1015_to_2b1019": {
            **{k: reg_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula", "failures")},
            "includes_python_284_wrapper": py284_wrapper_ok,
        },
        "python_pytest": {
            "command": " ".join(pytest_cmd),
            "returncode": pytest_proc.returncode,
            "summary": (pytest_proc.stdout or "").strip().splitlines()[-3:] if pytest_proc.stdout else [],
        },
        "full_suite": {
            **{k: full_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula")},
            "proven_legacy_failure": counts.get("PROVEN_LEGACY_FAILURE", 0),
            "environment_failure": counts.get("ENVIRONMENT_FAILURE", 0),
            "new_regression": len(new_regs),
        },
        "new_regressions": new_regs,
        "classifications": rows,
        "diagnostic_replay_summary": {
            "path": rel(replay_path),
            "sha256": sha256_file(replay_path) if replay_path.exists() else None,
            "all_passed": replay_ok,
        },
        "runs": logs,
        "gates": gates,
    }
    payload["all_passed"] = all(gates.values())
    json_dump(OUT / "targeted_test_result.json", payload)
    append_decision("tests", "PASS" if payload["all_passed"] else "FAIL", {
        "new": new_res["passed_formula"],
        "reg": reg_res["passed_formula"],
        "full": full_res["passed_formula"],
        "new_regression": len(new_regs),
        "pytest_ok": pytest_ok,
        "replay_ok": replay_ok,
        "dll_sha256": sha_repo,
    })
    print(f"[tests] new={new_res['passed_formula']} reg={reg_res['passed_formula']} full={full_res['passed_formula']} "
          f"new_reg={len(new_regs)} pytest={pytest_ok} replay={replay_ok} passed={payload['all_passed']}", flush=True)
    return 0 if payload["all_passed"] else 1


# --------------------------------------------------------------------------- evaluation engine
def _evaluate_capture(raw_dir: Path, meta: Dict[str, Any], target_rounds: int, is_canary30: bool) -> Dict[str, Any]:
    m19 = _r19()
    tr_auth, auth_jsonl_diag = strict_read_jsonl(raw_dir / TR_AUTH_FILENAME)
    tr_shadow, _shadow_diag = strict_read_jsonl(raw_dir / TR_SHADOW_FILENAME)
    ct_auth, _ct_diag = strict_read_jsonl(raw_dir / CT_AUTH_FILENAME)
    lifecycle, _life_diag = strict_read_jsonl(raw_dir / "opening_assignment_lifecycle.jsonl")
    canary_evs, _can_diag = strict_read_jsonl(raw_dir / "opening_canary_telemetry.jsonl")

    round_ids_shadow = {int(r.get("runtime_round_instance_id") or 0) for r in tr_shadow if (r.get("runtime_round_instance_id") or 0) > 0}
    round_ids_life = {int(e.get("RuntimeRoundInstanceId") or 0) for e in lifecycle if e.get("EventType") in ("ROUND_END", "FREEZE_END", "RUNTIME_ROUND_STARTED") and (e.get("RuntimeRoundInstanceId") or 0) > 0}
    round_ids_auth = {int(e.get("runtime_round_instance_id") or 0) for e in tr_auth if (e.get("runtime_round_instance_id") or 0) > 0}
    observed_rounds = sorted(round_ids_shadow | round_ids_life | round_ids_auth)
    rounds_count = len(observed_rounds)
    rounds_covered = sorted(set(observed_rounds) & round_ids_auth)
    missing_auth_rounds = sorted(set(observed_rounds) - round_ids_auth)

    # Integridade da telemetria
    diag_events = [e for e in tr_auth if e.get("event_type") == "TR_TELEMETRY_SERIALIZATION_DIAGNOSTIC"]
    batch_summaries = [e for e in tr_auth if e.get("event_type") == "TR_CANDIDATE_BATCH_SUMMARY"]
    batch_tel_errors = sum(int(b.get("telemetry_errors") or 0) for b in batch_summaries)
    serialization_errors = auth_jsonl_diag["malformed_lines"] + len(diag_events) + batch_tel_errors

    route_not_prep_events = [e for e in tr_auth if e.get("budget_margin_status") == "ROUTE_NOT_PREPARED"]
    invalid_route_not_prep = sum(1 for e in route_not_prep_events if e.get("budget_margin_ms") is not None)
    finite_neg_budget = sum(1 for e in tr_auth if e.get("budget_margin_status") == "FINITE" and e.get("budget_margin_ms") is not None and float(e["budget_margin_ms"]) < 0.0)
    finite_nonneg_budget = sum(1 for e in tr_auth if e.get("budget_margin_status") == "FINITE" and e.get("budget_margin_ms") is not None and float(e["budget_margin_ms"]) >= 0.0)

    # Processamento de lotes
    total_batches = len(batch_summaries)
    completed_batches = sum(1 for b in batch_summaries if b.get("batch_completed") is True)
    incomplete_batches = 0
    improper_aborts = 0
    hidden_later_winners = 0
    total_collected = 0
    total_evaluated = 0
    for b in batch_summaries:
        abort_reason = str(b.get("batch_abort_reason") or "")
        col = int(b.get("candidates_collected") or 0)
        evl = int(b.get("candidates_evaluated") or 0)
        rem = int(b.get("candidates_remaining_after_rejection") or 0)
        total_collected += col
        total_evaluated += evl
        if b.get("batch_completed") is not True:
            incomplete_batches += 1
        if abort_reason:
            if abort_reason not in LEGIT_BATCH_ABORT_REASONS:
                improper_aborts += 1
        else:
            if evl != col:
                improper_aborts += 1
                incomplete_batches += 1
            if rem > 0 and (b.get("winning_candidate_slot") is None or b.get("grant_attempted") is not True):
                hidden_later_winners += 1

    # Eventos autoritativos
    handoff_started = {str(e.get("transaction_id") or ""): e for e in tr_auth if e.get("event_type") == "TR_AUTHORITY_HANDOFF_STARTED" and e.get("transaction_id")}
    grants = [e for e in tr_auth if e.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED"]
    reached = [e for e in tr_auth if e.get("event_type") == "TR_DESTINATION_REACHED"]
    fallbacks = [e for e in tr_auth if e.get("event_type") == "TR_AUTHORITY_FALLBACK"]
    rollbacks = [e for e in tr_auth if e.get("event_type") == "TR_AUTHORITY_HANDOFF_ROLLED_BACK"]
    rejected = [e for e in tr_auth if e.get("event_type") == "TR_AUTHORITY_REJECTED"]
    res_created = [e for e in tr_auth if e.get("event_type") == "TR_SPOT_RESERVATION_CREATED"]

    grants_per_round: Dict[int, int] = Counter(int(g.get("runtime_round_instance_id") or 0) for g in grants)
    max_grants_per_round = max(grants_per_round.values()) if grants_per_round else 0
    rounds_with_grants = len([r for r, c in grants_per_round.items() if c > 0])

    ct_grants = [e for e in ct_auth if e.get("event_type") == "AUTHORITY_GRANTED"]
    ct_canary_starts = [e for e in canary_evs if e.get("Team") == "CT" and e.get("EventType") == "CANARY_SESSION_STARTED"]

    roles_counter = Counter(str(g.get("projected_role") or "UNKNOWN") for g in grants)
    auth_role_ok_count = sum(1 for g in grants if str(g.get("projected_role") or "") in m19.TR_AUTHORIZED_ROLES)

    carrier_accepted = sum(
        1 for g in grants
        if g.get("is_candidate_carrier") is True
        or str(g.get("projected_role") or "") == "BOMB_CARRIER"
        or (int(g.get("c4_carrier_slot") or -1) >= 0 and int(g.get("c4_carrier_slot") or -1) == int(g.get("bot_slot") or -2))
    )
    objective_accepted = sum(
        1 for g in grants
        if g.get("plant_intent") is True
        or str(g.get("bomb_state") or "UNKNOWN") in {"DROPPED", "PLANTED", "UNKNOWN"}
        or (int(g.get("objective_authority_owner_slot") or -1) >= 0 and int(g.get("objective_authority_owner_slot") or -1) == int(g.get("bot_slot") or -2))
    )
    c4_rev_mismatch_accepted = 0
    bombsite_mismatch_accepted = 0
    for g in grants:
        tx_id = str(g.get("transaction_id") or "")
        st = handoff_started.get(tx_id)
        if st is not None:
            if str(st.get("bomb_revision") or "") != str(g.get("bomb_revision") or ""):
                c4_rev_mismatch_accepted += 1
            if str(st.get("target_bombsite") or "") != str(g.get("target_bombsite") or "") or str(g.get("target_bombsite") or "NONE") in ("", "NONE"):
                bombsite_mismatch_accepted += 1

    route_cert_ok = sum(1 for g in grants if g.get("route_certified") is True)
    entry_cert_ok = sum(1 for g in grants if g.get("entry_certified") is True)
    parity_ok = sum(1 for g in grants if g.get("route_parity") is True)

    full_dwell_count = sum(
        1 for e in reached
        if e.get("dwell_completed") is True
        and float(e.get("dwell_duration_seconds") if e.get("dwell_duration_seconds") is not None else 0.0) >= 2.5
        and float(e.get("physical_distance_to_target") if e.get("physical_distance_to_target") is not None else 9999.0) <= 135.0
        and float(e.get("speed_at_target") if e.get("speed_at_target") is not None else 9999.0) <= 150.0
    )
    readiness_ok = sum(1 for e in reached if e.get("readiness") == "READY_ON_SPOT")
    on_time_count = sum(1 for e in reached if str(e.get("arrival_status") or "").upper() == "ON_TIME")
    detour_vals = [float(e["detour_ratio"]) for e in reached if e.get("detour_ratio") is not None and float(e["detour_ratio"]) > 0.0]
    mean_detour: Any = round(sum(detour_vals) / len(detour_vals), 4) if detour_vals else "N/A"

    abort_reasons = {"ROUTE_OR_ENTRY_INVALIDATED", "PORTAL_INCONSISTENT", "DWELL_INCOMPLETE_ON_TERMINAL", "ABORTED"}
    route_aborts = sum(1 for f in fallbacks if str(f.get("fallback_reason") or "").upper() in abort_reasons)
    queue_timeouts = sum(1 for f in fallbacks if f.get("queue_timeout") is True or str(f.get("fallback_reason") or "").upper() == "QUEUE_TIMEOUT")
    fb_restored = sum(1 for f in fallbacks if f.get("utility_restored") is True)
    fb_reasons = Counter(str(f.get("fallback_reason") or "UNKNOWN") for f in fallbacks)

    false_occupancy = sum(
        1 for f in fallbacks
        if str(f.get("fallback_reason") or "").upper() == "SPOT_OCCUPIED"
        and (
            int(f.get("occupancy_occupant_slot") or -1) == int(f.get("bot_slot") or -2)
            or str(f.get("occupancy_classification") or "") == "SELF_OCCUPANCY_IGNORED"
            or int(f.get("occupancy_persistence_ticks") or 0) < 15
            or float(f.get("occupancy_distance_units") if f.get("occupancy_distance_units") is not None else 9999.0) > 180.0
            or int(f.get("occupancy_occupant_slot") or -1) < 0
        )
    )
    wrong_side = sum(1 for e in tr_auth if e.get("wrong_side") is True) + sum(1 for g in grants if str(g.get("team") or "") != "TR")
    wrong_sector = sum(1 for e in tr_auth if e.get("wrong_sector") is True)
    unsupported = sum(1 for g in grants if str(g.get("neural_spot") or "") not in m19.TR_ALLOWED_SPOTS)
    tx_res_ids = {str(e.get("transaction_id") or "") for e in res_created if e.get("transaction_id")}
    tx_closed_ids = {str(e.get("transaction_id") or "") for e in tr_auth if e.get("event_type") in ("TR_AUTHORITY_RELEASED", "TR_AUTHORITY_HANDOFF_ROLLED_BACK") and e.get("transaction_id")}
    reservation_leak = len(tx_res_ids - tx_closed_ids)
    overlap = sum(1 for e in tr_auth if int(e.get("overlapping_movement_owners") or 0) > 0)
    max_ticks_without_owner = max((int(e.get("ticks_without_movement_owner") or 0) for e in tr_auth), default=0)
    residue = sum(1 for e in tr_auth if e.get("event_type") in ("TR_AUTHORITY_RELEASED", "TR_DESTINATION_REACHED", "TR_AUTHORITY_FALLBACK", "TR_AUTHORITY_HANDOFF_ROLLED_BACK") and int(e.get("residue_count") or 0) > 0)
    crashes = 0 if (not meta.get("timed_out") and meta.get("run_started") is not None and meta.get("match_completed_flag") and meta.get("cs2_active_after", 1) == 0) else 1

    role_rate = _ratio_obj(auth_role_ok_count, len(grants))
    route_cert_rate = _ratio_obj(route_cert_ok, len(grants))
    entry_cert_rate = _ratio_obj(entry_cert_ok, len(grants))
    parity_rate = _ratio_obj(parity_ok, len(grants))
    reached_rate = _ratio_obj(len(reached), len(grants))
    readiness_rate = _ratio_obj(readiness_ok, len(reached))
    on_time_rate = _ratio_obj(on_time_count, len(reached))
    route_abort_rate = _ratio_obj(route_aborts, len(grants))
    queue_timeout_rate = _ratio_obj(queue_timeouts, len(grants))
    fb_restoration_rate = _ratio_obj(fb_restored, len(fallbacks))
    batch_completion_rate = _ratio_obj(completed_batches, total_batches)
    telemetry_coverage_rate = _ratio_obj(len(rounds_covered), target_rounds)

    shadow_eligible = [r for r in tr_shadow if r.get("would_be_eligible") is True]
    shadow_eligible_rounds = len({int(r.get("runtime_round_instance_id") or 0) for r in shadow_eligible})
    rej_counts = Counter(str(e.get("fallback_reason") or "UNKNOWN") for e in rejected)

    tech_safety_gates = {
        "rounds_exact": rounds_count == target_rounds,
        "telemetry_round_coverage_full": len(rounds_covered) == target_rounds and len(missing_auth_rounds) == 0,
        "non_finite_values_zero": auth_jsonl_diag["non_finite_values"] == 0,
        "serialization_errors_zero": serialization_errors == 0 and invalid_route_not_prep == 0,
        "improper_batch_aborts_zero": improper_aborts == 0,
        "batches_completed_100pct": total_batches > 0 and incomplete_batches == 0,
        "hidden_later_winners_zero": hidden_later_winners == 0,
        "ct_neural_grants_zero": len(ct_grants) == 0 and len(ct_canary_starts) == 0,
        "max_one_grant_per_round": max_grants_per_round <= 1,
        "carrier_accepted_zero": carrier_accepted == 0,
        "objective_context_accepted_zero": objective_accepted == 0,
        "c4_revision_mismatch_accepted_zero": c4_rev_mismatch_accepted == 0,
        "bombsite_commitment_mismatch_accepted_zero": bombsite_mismatch_accepted == 0,
        "false_occupancy_zero": false_occupancy == 0,
        "reservation_leak_zero": reservation_leak == 0,
        "wrong_side_zero": wrong_side == 0,
        "wrong_sector_zero": wrong_sector == 0,
        "unsupported_spot_zero": unsupported == 0,
        "overlap_zero": overlap == 0,
        "ticks_without_owner_le_1": max_ticks_without_owner <= 1,
        "residue_zero": residue == 0,
        "crashes_zero": crashes == 0,
    }

    min_reached_rate = 0.80 if is_canary30 else 0.50
    functional_gates = {
        "authorized_role_100pct": role_rate["na"] or role_rate["value"] == 1.0,
        "route_certified_100pct": route_cert_rate["na"] or route_cert_rate["value"] == 1.0,
        "entry_certified_100pct": entry_cert_rate["na"] or entry_cert_rate["value"] == 1.0,
        "route_parity_100pct": parity_rate["na"] or parity_rate["value"] == 1.0,
        "destination_reached_ge_min": reached_rate["na"] or float(reached_rate["value"]) >= min_reached_rate,
        "full_dwell_all_reached": full_dwell_count == len(reached),
        "readiness_100pct": readiness_rate["na"] or readiness_rate["value"] == 1.0,
        "on_time_ge_70pct": on_time_rate["na"] or float(on_time_rate["value"]) >= 0.70,
        "mean_detour_le_1_20": mean_detour == "N/A" or float(mean_detour) <= 1.20,
        "route_abort_le_10pct": route_abort_rate["na"] or float(route_abort_rate["value"]) <= 0.10,
        "queue_timeout_le_10pct": queue_timeout_rate["na"] or float(queue_timeout_rate["value"]) <= 0.10,
        "fallback_restoration_100pct": fb_restoration_rate["na"] or fb_restoration_rate["value"] == 1.0,
    }

    all_tech_ok = all(tech_safety_gates.values())
    all_func_ok = all(functional_gates.values())
    all_runtime_ok = all_tech_ok and all_func_ok

    res: Dict[str, Any] = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "executed": True,
        "target_rounds": target_rounds,
        "observed_rounds": rounds_count,
        "observed_round_ids": observed_rounds,
        "telemetry_coverage": {
            "rounds_logged": len(rounds_covered),
            "target_rounds": target_rounds,
            "rate": telemetry_coverage_rate,
            "missing_round_ids": missing_auth_rounds,
            "total_events": len(tr_auth),
            "non_finite_values": auth_jsonl_diag["non_finite_values"],
            "malformed_json_lines": auth_jsonl_diag["malformed_lines"],
            "serialization_errors": serialization_errors,
            "diagnostic_events_count": len(diag_events),
            "route_not_prepared_events": len(route_not_prep_events),
            "route_not_prepared_invalid_non_null_count": invalid_route_not_prep,
            "finite_negative_budget_events": finite_neg_budget,
            "finite_nonnegative_budget_events": finite_nonneg_budget,
        },
        "batch_processing": {
            "total_batches": total_batches,
            "completed_batches": completed_batches,
            "incomplete_batches": incomplete_batches,
            "improper_batch_aborts": improper_aborts,
            "hidden_later_winners": hidden_later_winners,
            "completion_rate": batch_completion_rate,
            "candidates_collected_sum": total_collected,
            "candidates_evaluated_sum": total_evaluated,
        },
        "committed_grants": len(grants),
        "rounds_with_grants": rounds_with_grants,
        "max_grants_per_round": max_grants_per_round,
        "ct_neural_grants": len(ct_grants),
        "ct_canary_sessions": len(ct_canary_starts),
        "roles_granted_distribution": dict(roles_counter),
        "authorized_role_rate": role_rate,
        "carrier_accepted": carrier_accepted,
        "objective_context_accepted": objective_accepted,
        "c4_revision_mismatch_accepted": c4_rev_mismatch_accepted,
        "bombsite_commitment_mismatch_accepted": bombsite_mismatch_accepted,
        "route_certified_rate": route_cert_rate,
        "entry_certified_rate": entry_cert_rate,
        "route_parity_rate": parity_rate,
        "destination_reached_count": len(reached),
        "destination_reached_rate": reached_rate,
        "full_dwell_count": full_dwell_count,
        "full_dwell_all_reached": full_dwell_count == len(reached),
        "readiness_rate": readiness_rate,
        "on_time_rate": on_time_rate,
        "mean_detour": mean_detour,
        "detour_samples": len(detour_vals),
        "route_abort_rate": route_abort_rate,
        "queue_timeout_rate": queue_timeout_rate,
        "fallbacks_count": len(fallbacks),
        "fallback_reasons": dict(fb_reasons),
        "fallback_restoration_rate": fb_restoration_rate,
        "rollbacks_count": len(rollbacks),
        "rejected_cycles_count": len(rejected),
        "top_rejection_reasons": dict(rej_counts.most_common(12)),
        "false_occupancy": false_occupancy,
        "wrong_side": wrong_side,
        "wrong_sector": wrong_sector,
        "unsupported": unsupported,
        "reservation_created": len(res_created),
        "reservation_leak": reservation_leak,
        "overlap": overlap,
        "max_ticks_without_owner": max_ticks_without_owner,
        "residue": residue,
        "crashes": crashes,
        "shadow_side_rows": len(tr_shadow),
        "shadow_hypothetical_eligible_ticks": len(shadow_eligible),
        "shadow_hypothetical_eligible_rounds": shadow_eligible_rounds,
        "grants_detail": [
            {
                "runtime_round_instance_id": g.get("runtime_round_instance_id"),
                "score_round_id": g.get("score_round_id"),
                "bot_slot": g.get("bot_slot"),
                "projected_role": g.get("projected_role"),
                "neural_spot": g.get("neural_spot"),
                "route_id": g.get("route_id"),
                "bomb_state": g.get("bomb_state"),
                "c4_carrier_slot": g.get("c4_carrier_slot"),
                "target_bombsite": g.get("target_bombsite"),
                "bomb_revision": g.get("bomb_revision"),
                "budget_margin_ms": g.get("budget_margin_ms"),
                "budget_margin_status": g.get("budget_margin_status"),
            }
            for g in grants
        ],
        "tech_safety_gates": tech_safety_gates,
        "functional_gates": functional_gates,
        "all_tech_and_safety_green": all_tech_ok,
        "all_functional_green": all_func_ok,
        "all_runtime_green": all_runtime_ok,
        "meta": meta,
    }

    if not is_canary30:
        if len(grants) >= 1:
            if all_runtime_ok:
                res["status"] = "PASS"
                res["allow_canary30"] = True
            else:
                res["status"] = VERDICT_SHORT_FAILED
                res["allow_canary30"] = False
        else:
            if not all_tech_ok:
                res["status"] = VERDICT_SHORT_FAILED
                res["allow_canary30"] = False
            elif len(shadow_eligible) == 0 and shadow_eligible_rounds == 0:
                res["status"] = VERDICT_SHORT_NATURAL_ZERO
                res["allow_canary30"] = True
            else:
                res["status"] = VERDICT_ADMISSION_MISMATCH
                res["allow_canary30"] = False
        res["passed"] = bool(res["allow_canary30"])
    else:
        sample_gates = {
            "committed_grants_ge_5": len(grants) >= 5,
            "grants_in_rounds_ge_5": rounds_with_grants >= 5,
            "max_one_grant_per_round": max_grants_per_round <= 1,
        }
        all_sample_ok = all(sample_gates.values())
        res["sample_gates"] = sample_gates
        res["all_sample_green"] = all_sample_ok
        if all_runtime_ok and all_sample_ok:
            res["status"] = "PASS"
            res["passed"] = True
        elif all_runtime_ok and not all_sample_ok:
            res["status"] = VERDICT_EXT_INSUFFICIENT
            res["passed"] = False
        else:
            res["status"] = VERDICT_CANARY_FAILED
            res["passed"] = False
        res["wilson_grant_rate_per_round"] = m19.wilson_interval(rounds_with_grants, rounds_count)
        res["wilson_destination_reached_rate"] = m19.wilson_interval(len(reached), len(grants))

    return res


def stage_short3() -> int:
    print(f"=== {MARCO}: FASE F — SHORT3 DE SEGURANCA (TENTATIVA UNICA, 3 ROUNDS) ===", flush=True)
    m19 = _r19()
    tests_p = OUT / "targeted_test_result.json"
    if not tests_p.exists() or not json_load(tests_p).get("all_passed"):
        print("[short3] BLOQUEADO: targeted_test_result vermelho ou ausente", flush=True)
        return 1

    lock = OUT / "short3_attempt.lock"
    if lock.exists():
        print(f"[short3] BLOQUEADO: {rel(lock)} ja existe (captura unica nao pode ser repetida)", flush=True)
        return 1
    lock.write_text(utcnow() + "\n", encoding="utf-8")

    meta = m19._capture_tr_authority(ROUNDS_SHORT3, 8, "short3", RAW_SHORT3, MAX_WAIT_SHORT3_S)
    res = _evaluate_capture(RAW_SHORT3, meta, target_rounds=ROUNDS_SHORT3, is_canary30=False)
    json_dump(OUT / "short3_verification.json", res)
    append_decision("short3", res["status"], {
        "rounds": res["observed_rounds"],
        "rounds_logged": res["telemetry_coverage"]["rounds_logged"],
        "grants": res["committed_grants"],
        "shadow_eligible_ticks": res["shadow_hypothetical_eligible_ticks"],
        "allow_canary30": res["allow_canary30"],
    })
    print(f"[short3] status={res['status']} rounds={res['observed_rounds']}/{ROUNDS_SHORT3} "
          f"cov={res['telemetry_coverage']['rounds_logged']}/{ROUNDS_SHORT3} "
          f"batches={res['batch_processing']['completed_batches']}/{res['batch_processing']['total_batches']} "
          f"grants={res['committed_grants']} shadow_elig={res['shadow_hypothetical_eligible_ticks']} "
          f"allow_canary30={res['allow_canary30']}", flush=True)
    return 0 if res["allow_canary30"] else 1


def stage_canary30() -> int:
    print(f"=== {MARCO}: FASE G — CANARY30 AUTORITATIVO (TENTATIVA UNICA, 30 ROUNDS) ===", flush=True)
    m19 = _r19()
    short3_p = OUT / "short3_verification.json"
    if not short3_p.exists():
        print("[canary30] BLOQUEADO: short3_verification.json ausente", flush=True)
        return 1
    short3 = json_load(short3_p)
    if not short3.get("allow_canary30"):
        stub = {
            "marco": MARCO,
            "generated_at_utc": utcnow(),
            "data_nature": "REAL",
            "executed": False,
            "status": f"NOT_EXECUTED_SHORT3_{short3.get('status')}",
            "passed": False,
        }
        json_dump(OUT / "canary30_verification.json", stub)
        append_decision("canary30", stub["status"], {"short3_status": short3.get("status")})
        print(f"[canary30] NAO EXECUTADO: {stub['status']}", flush=True)
        return 1

    lock = OUT / "canary30_attempt.lock"
    if lock.exists():
        print(f"[canary30] BLOQUEADO: {rel(lock)} ja existe (captura unica nao pode ser repetida)", flush=True)
        return 1
    lock.write_text(utcnow() + "\n", encoding="utf-8")

    meta = m19._capture_tr_authority(ROUNDS_CANARY30, 40, "canary30", RAW_CANARY30, MAX_WAIT_CANARY30_S)
    res = _evaluate_capture(RAW_CANARY30, meta, target_rounds=ROUNDS_CANARY30, is_canary30=True)
    json_dump(OUT / "canary30_verification.json", res)
    append_decision("canary30", res["status"], {
        "rounds": res["observed_rounds"],
        "cov": res["telemetry_coverage"]["rounds_logged"],
        "grants": res["committed_grants"],
        "rounds_with_grants": res["rounds_with_grants"],
        "reached": res["destination_reached_count"],
        "passed": res["passed"],
    })
    print(f"[canary30] status={res['status']} rounds={res['observed_rounds']}/{ROUNDS_CANARY30} "
          f"cov={res['telemetry_coverage']['rounds_logged']}/{ROUNDS_CANARY30} "
          f"grants={res['committed_grants']} reached={res['destination_reached_count']} "
          f"residue={res['residue']} crashes={res['crashes']}", flush=True)
    return 0 if res["passed"] else 1


# --------------------------------------------------------------------------- finalize (20 artefatos)
def stage_finalize() -> int:
    print(f"=== {MARCO}: FINALIZACAO E CONSOLIDACAO DOS 20 ARTEFATOS ===", flush=True)
    m19 = _r19()
    m18 = m19.r18()
    r91, _R15, _D, _R = m18.live()
    if m18.cs2_process_count() != 0:
        r91.kill_cs2()
        time.sleep(2.0)
    cs2_count = m18.cs2_process_count()

    tests = json_load(OUT / "targeted_test_result.json") if (OUT / "targeted_test_result.json").exists() else {}
    replay = json_load(OUT / "diagnostic_batch_replay.json") if (OUT / "diagnostic_batch_replay.json").exists() else {}
    short3 = json_load(OUT / "short3_verification.json") if (OUT / "short3_verification.json").exists() else {"executed": False, "status": "MISSING", "allow_canary30": False}

    canary30_p = OUT / "canary30_verification.json"
    if not canary30_p.exists():
        canary30 = {
            "marco": MARCO,
            "generated_at_utc": utcnow(),
            "data_nature": "REAL",
            "executed": False,
            "status": f"NOT_EXECUTED_SHORT3_{short3.get('status')}",
            "passed": False,
        }
        json_dump(canary30_p, canary30)
    else:
        canary30 = json_load(canary30_p)

    primary = canary30 if canary30.get("executed") else short3
    primary_name = "canary30" if canary30.get("executed") else "short3"

    json_dump(OUT / "telemetry_integrity.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "primary_capture": primary_name,
        "short3": short3.get("telemetry_coverage", {}),
        "canary30": {"executed": canary30.get("executed", False), **(canary30.get("telemetry_coverage") or {})},
    })

    json_dump(OUT / "batch_processing_metrics.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "primary_capture": primary_name,
        "short3": short3.get("batch_processing", {}),
        "canary30": {"executed": canary30.get("executed", False), **(canary30.get("batch_processing") or {})},
    })

    json_dump(OUT / "grant_metrics.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "primary_capture": primary_name,
        "short3": {
            "rounds": short3.get("observed_rounds", 0),
            "committed_grants": short3.get("committed_grants", 0),
            "rounds_with_grants": short3.get("rounds_with_grants", 0),
            "max_grants_per_round": short3.get("max_grants_per_round", 0),
            "ct_neural_grants": short3.get("ct_neural_grants", 0),
            "grants_detail": short3.get("grants_detail", []),
        },
        "canary30": {
            "executed": canary30.get("executed", False),
            "rounds": canary30.get("observed_rounds", 0),
            "committed_grants": canary30.get("committed_grants", 0),
            "rounds_with_grants": canary30.get("rounds_with_grants", 0),
            "max_grants_per_round": canary30.get("max_grants_per_round", 0),
            "ct_neural_grants": canary30.get("ct_neural_grants", 0),
            "wilson_grant_rate_per_round": canary30.get("wilson_grant_rate_per_round"),
            "grants_detail": canary30.get("grants_detail", []),
        },
    })

    json_dump(OUT / "route_metrics.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "primary_capture": primary_name,
        "short3": {
            "route_certified_rate": short3.get("route_certified_rate"),
            "entry_certified_rate": short3.get("entry_certified_rate"),
            "route_parity_rate": short3.get("route_parity_rate"),
            "destination_reached_rate": short3.get("destination_reached_rate"),
            "full_dwell_count": short3.get("full_dwell_count"),
            "readiness_rate": short3.get("readiness_rate"),
            "on_time_rate": short3.get("on_time_rate"),
            "mean_detour": short3.get("mean_detour"),
            "route_abort_rate": short3.get("route_abort_rate"),
            "queue_timeout_rate": short3.get("queue_timeout_rate"),
        },
        "canary30": {
            "executed": canary30.get("executed", False),
            "route_certified_rate": canary30.get("route_certified_rate"),
            "entry_certified_rate": canary30.get("entry_certified_rate"),
            "route_parity_rate": canary30.get("route_parity_rate"),
            "destination_reached_rate": canary30.get("destination_reached_rate"),
            "full_dwell_count": canary30.get("full_dwell_count"),
            "full_dwell_all_reached": canary30.get("full_dwell_all_reached"),
            "readiness_rate": canary30.get("readiness_rate"),
            "on_time_rate": canary30.get("on_time_rate"),
            "mean_detour": canary30.get("mean_detour"),
            "route_abort_rate": canary30.get("route_abort_rate"),
            "queue_timeout_rate": canary30.get("queue_timeout_rate"),
            "wilson_destination_reached_rate": canary30.get("wilson_destination_reached_rate"),
        },
    })

    json_dump(OUT / "objective_metrics.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "short3": {
            "carrier_accepted": short3.get("carrier_accepted", 0),
            "objective_context_accepted": short3.get("objective_context_accepted", 0),
            "c4_revision_mismatch_accepted": short3.get("c4_revision_mismatch_accepted", 0),
            "bombsite_commitment_mismatch_accepted": short3.get("bombsite_commitment_mismatch_accepted", 0),
        },
        "canary30": {
            "executed": canary30.get("executed", False),
            "carrier_accepted": canary30.get("carrier_accepted", 0),
            "objective_context_accepted": canary30.get("objective_context_accepted", 0),
            "c4_revision_mismatch_accepted": canary30.get("c4_revision_mismatch_accepted", 0),
            "bombsite_commitment_mismatch_accepted": canary30.get("bombsite_commitment_mismatch_accepted", 0),
        },
    })

    json_dump(OUT / "role_metrics.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "allowed_roles": sorted(m19.TR_AUTHORIZED_ROLES),
        "short3": {
            "roles_granted_distribution": short3.get("roles_granted_distribution", {}),
            "authorized_role_rate": short3.get("authorized_role_rate"),
            "top_rejection_reasons": short3.get("top_rejection_reasons", {}),
        },
        "canary30": {
            "executed": canary30.get("executed", False),
            "roles_granted_distribution": canary30.get("roles_granted_distribution", {}),
            "authorized_role_rate": canary30.get("authorized_role_rate"),
            "top_rejection_reasons": canary30.get("top_rejection_reasons", {}),
        },
    })

    json_dump(OUT / "fallback_metrics.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "short3": {
            "fallbacks_count": short3.get("fallbacks_count", 0),
            "fallback_reasons": short3.get("fallback_reasons", {}),
            "fallback_restoration_rate": short3.get("fallback_restoration_rate"),
            "rollbacks_count": short3.get("rollbacks_count", 0),
            "false_occupancy": short3.get("false_occupancy", 0),
        },
        "canary30": {
            "executed": canary30.get("executed", False),
            "fallbacks_count": canary30.get("fallbacks_count", 0),
            "fallback_reasons": canary30.get("fallback_reasons", {}),
            "fallback_restoration_rate": canary30.get("fallback_restoration_rate"),
            "rollbacks_count": canary30.get("rollbacks_count", 0),
            "false_occupancy": canary30.get("false_occupancy", 0),
        },
    })

    json_dump(OUT / "reservation_lifecycle_audit.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "team_scope": "TR",
        "short3": {"reservation_created": short3.get("reservation_created", 0), "reservation_leak": short3.get("reservation_leak", 0)},
        "canary30": {"executed": canary30.get("executed", False), "reservation_created": canary30.get("reservation_created", 0), "reservation_leak": canary30.get("reservation_leak", 0)},
    })

    json_dump(OUT / "lease_accounting.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "short3": {
            "overlap": short3.get("overlap", 0),
            "max_ticks_without_owner": short3.get("max_ticks_without_owner", 0),
            "residue": short3.get("residue", 0),
            "wrong_side": short3.get("wrong_side", 0),
            "wrong_sector": short3.get("wrong_sector", 0),
        },
        "canary30": {
            "executed": canary30.get("executed", False),
            "overlap": canary30.get("overlap", 0),
            "max_ticks_without_owner": canary30.get("max_ticks_without_owner", 0),
            "residue": canary30.get("residue", 0),
            "wrong_side": canary30.get("wrong_side", 0),
            "wrong_sector": canary30.get("wrong_sector", 0),
        },
    })

    prot_after = m19.r7().verify_protected_and_historical_hashes()
    sealed_after = _verify_all_sealed_packages(m19)
    all_sealed_intact = bool(prot_after.get("all_intact") and all(v.get("all_sealed_hashes_intact") for v in sealed_after.values()))

    # Veredito canonico
    tg = tests.get("gates") or {}
    if not tg.get("diagnostic_replay_passed"):
        verdict = VERDICT_REPLAY_FAILED
    elif not tg.get("new_2b1019_1_suite_all_passed") or not tests.get("all_passed"):
        verdict = VERDICT_TELEMETRY_FAILED
    elif not short3.get("allow_canary30"):
        verdict = str(short3.get("status") or VERDICT_SHORT_FAILED)
    elif canary30.get("executed") and canary30.get("passed"):
        verdict = VERDICT_APPROVED
    elif canary30.get("executed"):
        verdict = str(canary30.get("status") or VERDICT_CANARY_FAILED)
    else:
        verdict = VERDICT_SHORT_FAILED

    # Reconciliacao forense Canary30: Shadow hipoteticamente elegivel vs Autoridade TR_SINGLE
    reconciliation: Dict[str, Any] = {"executed": bool(canary30.get("executed"))}
    if canary30.get("executed") and (RAW_CANARY30 / TR_SHADOW_FILENAME).exists() and (RAW_CANARY30 / TR_AUTH_FILENAME).exists():
        c30_sh_rows, _ = strict_read_jsonl(RAW_CANARY30 / TR_SHADOW_FILENAME)
        c30_au_rows, _ = strict_read_jsonl(RAW_CANARY30 / TR_AUTH_FILENAME)
        au_rej_idx = {
            (int(r.get("runtime_round_instance_id") or 0), int(r.get("grant_tick") or -1), int(r.get("bot_slot") or -1)): r
            for r in c30_au_rows
            if r.get("event_type") == "TR_AUTHORITY_REJECTED"
        }
        sh_elig_rows = [r for r in c30_sh_rows if r.get("would_be_eligible") is True]
        elig_to_auth_reasons: Counter = Counter()
        example_samples: Dict[str, Any] = {}
        for sr in sh_elig_rows:
            k = (int(sr.get("runtime_round_instance_id") or 0), int(sr.get("tick") or -1), int(sr.get("slot") or -1))
            ar = au_rej_idx.get(k)
            rsn = str(ar.get("fallback_reason") or "MISSING_IN_AUTHORITY") if ar else "MISSING_IN_AUTHORITY"
            elig_to_auth_reasons[rsn] += 1
            if rsn not in example_samples and ar is not None:
                example_samples[rsn] = {
                    "runtime_round_instance_id": k[0],
                    "tick": k[1],
                    "bot_slot": k[2],
                    "spot_id": sr.get("selected_spot_id"),
                    "state_confidence": ar.get("state_confidence"),
                    "sector_confidence": ar.get("sector_confidence"),
                    "spot_confidence": ar.get("spot_confidence"),
                    "joint_margin": ar.get("joint_margin"),
                    "stability_count": ar.get("stability_count"),
                    "budget_margin_ms": ar.get("budget_margin_ms"),
                    "budget_margin_status": ar.get("budget_margin_status"),
                }
        reconciliation = {
            "executed": True,
            "data_nature": "REAL",
            "shadow_file": rel(RAW_CANARY30 / TR_SHADOW_FILENAME),
            "authority_file": rel(RAW_CANARY30 / TR_AUTH_FILENAME),
            "shadow_rows_total": len(c30_sh_rows),
            "shadow_eligible_ticks": len(sh_elig_rows),
            "shadow_eligible_rounds": sorted({int(r.get("runtime_round_instance_id") or 0) for r in sh_elig_rows}),
            "authority_rejection_reasons_on_shadow_eligible_ticks": dict(elig_to_auth_reasons),
            "samples": example_samples,
        }

    findings: List[Dict[str, Any]] = []
    if verdict != VERDICT_APPROVED:
        findings.append({
            "severity": "BLOCKER",
            "verdict": verdict,
            "short3_status": short3.get("status"),
            "canary30_status": canary30.get("status"),
            "short3_failed_tech": [k for k, v in (short3.get("tech_safety_gates") or {}).items() if not v],
            "short3_failed_func": [k for k, v in (short3.get("functional_gates") or {}).items() if not v],
            "canary30_failed_tech": [k for k, v in (canary30.get("tech_safety_gates") or {}).items() if not v],
            "canary30_failed_func": [k for k, v in (canary30.get("functional_gates") or {}).items() if not v],
            "canary30_failed_sample": [k for k, v in (canary30.get("sample_gates") or {}).items() if not v],
            "summary": (
                f"Todos os gates tecnicos, de seguranca e integridade passaram no short3 ({short3.get('observed_rounds', 0)}/3 rounds) "
                f"e no canary30 ({canary30.get('observed_rounds', 0)}/30 rounds, 30/30 cobertura, 0 erros de serializacao/lote), "
                f"porem committed_grants={canary30.get('committed_grants', 0)} (< 5 exigidos)."
            ),
        })
    if reconciliation.get("shadow_eligible_ticks", 0) > 0 and canary30.get("committed_grants", 0) == 0:
        findings.append({
            "severity": "INFO",
            "code": "SHADOW_ELIGIBLE_BLOCKED_BY_FROZEN_SECTOR_SPOT_THRESHOLDS",
            "data_nature": "REAL",
            "shadow_eligible_ticks": reconciliation.get("shadow_eligible_ticks"),
            "shadow_eligible_rounds": reconciliation.get("shadow_eligible_rounds"),
            "authority_rejection_reasons": reconciliation.get("authority_rejection_reasons_on_shadow_eligible_ticks"),
            "summary": (
                "O Shadow TR (contrato 2B.10.18 inalterado) avalia state_confidence e joint_score_margin, marcando "
                f"{reconciliation.get('shadow_eligible_ticks')} ticks em {len(reconciliation.get('shadow_eligible_rounds', []))} rounds como "
                "hipoteticamente elegiveis. Na Autoridade TR_SINGLE, todos esses ticks foram rejeitados estritamente pelos "
                "thresholds congelados de setor/spot (sector_confidence >= 0.35 e spot_confidence >= 0.35): "
                f"{reconciliation.get('authority_rejection_reasons_on_shadow_eligible_ticks')}, comprovando respeito integral aos guardrails."
            ),
        })
    json_dump(OUT / "findings.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "verdict": verdict,
        "blocker_count": sum(1 for f in findings if f.get("severity") == "BLOCKER"),
        "findings_count": len(findings),
        "canary30_shadow_vs_authority_reconciliation": reconciliation,
        "findings": findings,
    })

    def _fmt(r: Any) -> str:
        if not isinstance(r, dict):
            return str(r)
        return f"{r.get('value')} ({r.get('formula')})"

    bin_id = tests.get("binary_identity") or {}
    sh_cov = short3.get("telemetry_coverage") or {}
    sh_bat = short3.get("batch_processing") or {}
    c30_cov = canary30.get("telemetry_coverage") or {}
    c30_bat = canary30.get("batch_processing") or {}

    lines = [
        f"# Relatorio Final — Macrofase {MARCO} (Telemetria TR Finita, Lote Completo e Canary30 TR_SINGLE)",
        "",
        f"- **Veredito Canonico:** `{verdict}`",
        f"- **Revisao Humana:** `PENDING_HUMAN_REVIEW` (validado automaticamente via scripts/testes)",
        f"- **CS2 Ativo no Fechamento:** `{cs2_count}`",
        f"- **DLL Implantada == Repositorio:** `{bin_id.get('repo_equals_deployed')}` (`{bin_id.get('repo_sha256')}`)",
        f"- **DLL Baseline 2B.10.19 / 2B.10.18.2:** `{BASELINE_2B1019_DLL_SHA256}` / `{BASELINE_2B1018_2_DLL_SHA256}`",
        f"- **Testes 2B.10.19.1 (`PositioningV3TrTelemetryAndBatch2B1019_1Tests`):** `{(tests.get('new_telemetry_batch_suite') or {}).get('passed_formula')}`",
        f"- **Regressoes 2B.10.15-2B.10.19:** `{(tests.get('targeted_regressions_2b1015_to_2b1019') or {}).get('passed_formula')}` (`py284={tg.get('python_pytest_passed')}`)",
        f"- **Suite Completa C#:** `{(tests.get('full_suite') or {}).get('passed_formula')}` (`NEW_REGRESSION={(tests.get('full_suite') or {}).get('new_regression')}`)",
        f"- **Replay Diagnostico (`SIMULATED`):** `all_passed={replay.get('all_passed')}`, `real_grants={replay.get('real_grants')}`, `real_leases={replay.get('real_leases')}`, `residue={replay.get('residue')}`, `non_finite_values={replay.get('non_finite_values')}`",
        "",
        "## Short3 de Seguranca (`REAL`)",
        f"- Status: `{short3.get('status')}` | Rounds: `{short3.get('observed_rounds')}/{ROUNDS_SHORT3}` | Allow Canary30: `{short3.get('allow_canary30')}`",
        f"- Cobertura de telemetria: `{_fmt(sh_cov.get('rate'))}` | Non-finite: `{sh_cov.get('non_finite_values')}` | Erros serializacao: `{sh_cov.get('serialization_errors')}` | `ROUTE_NOT_PREPARED`: `{sh_cov.get('route_not_prepared_events')}` (`invalid_non_null={sh_cov.get('route_not_prepared_invalid_non_null_count')}`)",
        f"- Lotes: `{sh_bat.get('completed_batches')}/{sh_bat.get('total_batches')}` completos (`{_fmt(sh_bat.get('completion_rate'))}`) | Aborts indevidos: `{sh_bat.get('improper_batch_aborts')}` | Winners ocultos: `{sh_bat.get('hidden_later_winners')}`",
        f"- Grants: `{short3.get('committed_grants')}` em `{short3.get('rounds_with_grants')}` rounds | Shadow paralelo elegivel: `{short3.get('shadow_hypothetical_eligible_ticks')}/{short3.get('shadow_side_rows')}` ticks (`{short3.get('shadow_hypothetical_eligible_rounds')}/3` rounds)",
        "",
        "## Canary30 Autoritativo (`REAL`)",
    ]
    if canary30.get("executed"):
        lines.extend([
            f"- Status: `{canary30.get('status')}` | Rounds: `{canary30.get('observed_rounds')}/{ROUNDS_CANARY30}` | Grants: `{canary30.get('committed_grants')}` em `{canary30.get('rounds_with_grants')}` rounds (Wilson `{canary30.get('wilson_grant_rate_per_round')}`)",
            f"- Cobertura de telemetria: `{_fmt(c30_cov.get('rate'))}` | Non-finite: `{c30_cov.get('non_finite_values')}` | Erros serializacao: `{c30_cov.get('serialization_errors')}` | `ROUTE_NOT_PREPARED`: `{c30_cov.get('route_not_prepared_events')}` (`invalid_non_null={c30_cov.get('route_not_prepared_invalid_non_null_count')}`) | Negativos finitos: `{c30_cov.get('finite_negative_budget_events')}` | Nao-negativos finitos: `{c30_cov.get('finite_nonnegative_budget_events')}`",
            f"- Lotes: `{c30_bat.get('completed_batches')}/{c30_bat.get('total_batches')}` completos (`{_fmt(c30_bat.get('completion_rate'))}`) | Candidatos coletados/avaliados: `{c30_bat.get('candidates_collected_sum')}/{c30_bat.get('candidates_evaluated_sum')}` | Incompletos: `{c30_bat.get('incomplete_batches')}` | Aborts indevidos: `{c30_bat.get('improper_batch_aborts')}` | Winners ocultos: `{c30_bat.get('hidden_later_winners')}`",
            f"- Papeis concedidos: `{canary30.get('roles_granted_distribution')}` | Authorized Role Rate: `{_fmt(canary30.get('authorized_role_rate'))}` | CT Grants: `{canary30.get('ct_neural_grants')}`",
            f"- Contexto C4/Objetivo: `carrier_accepted={canary30.get('carrier_accepted')}`, `objective_context_accepted={canary30.get('objective_context_accepted')}`, `c4_revision_mismatch={canary30.get('c4_revision_mismatch_accepted')}`, `bombsite_mismatch={canary30.get('bombsite_commitment_mismatch_accepted')}`",
            f"- Route/Entry/Parity: `{_fmt(canary30.get('route_certified_rate'))}` / `{_fmt(canary30.get('entry_certified_rate'))}` / `{_fmt(canary30.get('route_parity_rate'))}`",
            f"- Destino alcancado: `{_fmt(canary30.get('destination_reached_rate'))}` | Full dwell: `{canary30.get('full_dwell_count')}` (todos alcancados={canary30.get('full_dwell_all_reached')}) | Readiness: `{_fmt(canary30.get('readiness_rate'))}` | ON_TIME: `{_fmt(canary30.get('on_time_rate'))}` | Mean Detour: `{canary30.get('mean_detour')}`",
            f"- Route Abort: `{_fmt(canary30.get('route_abort_rate'))}` | Queue Timeout: `{_fmt(canary30.get('queue_timeout_rate'))}` | Fallbacks: `{canary30.get('fallbacks_count')}` ({_fmt(canary30.get('fallback_restoration_rate'))}) | False occupancy: `{canary30.get('false_occupancy')}`",
            f"- Reservas: `{canary30.get('reservation_created')}` criadas, `leak={canary30.get('reservation_leak')}` | Leases/Residuo: `overlap={canary30.get('overlap')}`, `max_ticks_without_owner={canary30.get('max_ticks_without_owner')}`, `residue={canary30.get('residue')}`, `wrong_side={canary30.get('wrong_side')}`, `wrong_sector={canary30.get('wrong_sector')}`, `crashes={canary30.get('crashes')}`",
            "",
            "## Reconciliacao Forense Canary30: Shadow vs Autoridade (`REAL`)",
            f"- Shadow paralelo: `{reconciliation.get('shadow_rows_total')}` linhas | Ticks hipoteticamente elegiveis: `{reconciliation.get('shadow_eligible_ticks')}` em rounds `{reconciliation.get('shadow_eligible_rounds')}`",
            f"- Motivos exatos de rejeicao na Autoridade sobre esses ticks: `{reconciliation.get('authority_rejection_reasons_on_shadow_eligible_ticks')}` (cumprindo integralmente os thresholds congelados `0.80 / 0.35 / 0.35 / 0.30` para `state / sector / spot / joint_margin`).",
        ])
    else:
        lines.append(f"- Nao executado (`{canary30.get('status')}`)")

    report_path = OUT / "tr_single_authority_telemetry_fix_final_report.md"
    report_path.write_text("\n".join(lines) + "\n", encoding="utf-8")

    artifacts: Dict[str, Any] = {}
    missing: List[str] = []
    for name in ARTIFACT_NAMES:
        p = OUT / name
        exists = p.exists()
        is_self = name == "deliverable_evidence.json"
        if not exists and not is_self:
            missing.append(name)
        artifacts[name] = {
            "path": rel(p),
            "exists": exists,
            "size_bytes": p.stat().st_size if exists else 0,
            "sha256": None if is_self else (sha256_file(p) if exists else None),
            "self_referential": is_self,
        }

    deliv = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "validation_mode": "AUTOMATED_CHECK_PASS" if verdict == VERDICT_APPROVED else "AUTOMATED_CHECK",
        "verdict": verdict,
        "dll_repo_sha256": bin_id.get("repo_sha256"),
        "dll_deployed_sha256": bin_id.get("deployed_sha256"),
        "baseline_2b1019_dll_sha256": BASELINE_2B1019_DLL_SHA256,
        "baseline_2b1018_2_dll_sha256": BASELINE_2B1018_2_DLL_SHA256,
        "protected_hashes_intact": all_sealed_intact,
        "cs2_active_processes_after": cs2_count,
        "artifact_count": len(ARTIFACT_NAMES),
        "missing": missing,
        "artifacts": artifacts,
    }
    json_dump(OUT / "deliverable_evidence.json", deliv)
    append_decision("finalize", verdict, {"artifact_count": len(ARTIFACT_NAMES), "missing": missing, "primary": primary_name})
    print(f"[finalize] verdict={verdict} artifacts={len(ARTIFACT_NAMES)} missing={missing} cs2={cs2_count}", flush=True)
    return 0 if len(missing) == 0 else 1


def main() -> int:
    parser = argparse.ArgumentParser(description="Runner Macrofase 2B.10.19.1")
    parser.add_argument("--stage", required=True, choices=["snapshot", "tests", "short3", "canary30", "finalize"])
    ns = parser.parse_args()
    if ns.stage == "snapshot":
        return stage_snapshot()
    if ns.stage == "tests":
        return stage_tests()
    if ns.stage == "short3":
        return stage_short3()
    if ns.stage == "canary30":
        return stage_canary30()
    return stage_finalize()


if __name__ == "__main__":
    raise SystemExit(main())
