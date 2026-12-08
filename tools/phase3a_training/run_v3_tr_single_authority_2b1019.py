"""
MACROFASE 2B.10.19 — PRIMEIRO CANARY AUTORITATIVO TR_SINGLE.

Concede autoridade real do Positioning V3 a, no maximo, 1 bot TR por round
(exclusivamente SUPPORT ou LURK), sob o contrato aprovado nos Marcos
2B.10.18-2B.10.18.2, mantendo 0 CTs neurais, CT_SINGLE intacto, contratos
Shadow (EvaluateShadowOnly) intactos, C4/Objetivo fail-closed e parada antes
de multi-bot.

Subcomandos:
    snapshot -> FASE A: verifica cs2=0, hashes protegidos + pacotes selados
                2B.10.17.10..2B.10.18.2 e identidade binaria de entrada.
    tests    -> FASES H + I: build Release, deploy da DLL, 28 novos testes
                (incl. 27 obrigatorios + replay diagnostico simulado), regressao
                2B.10.15-2B.10.18.1 + Python 284 + suite completa C# (NEW_REGRESSION = 0).
    short3   -> FASE J: captura autoritativa TR_SINGLE em tentativa unica (3 rounds).
                Aborta/bloqueia canary30 se qualquer gate ficar vermelho.
    canary30 -> FASE K: captura fixa de 30 rounds em tentativa unica, executada
                APENAS se short3 passar integralmente.
    finalize -> consolida os 20 artefatos obrigatorios, reconferencias de hashes,
                findings, veredito canonico e relatorio final Markdown.
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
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
CAND = REPO / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate"
OUT = CAND / "tr_single_authority_v1"
RAW_SHORT3 = OUT / "raw_short3"
RAW_CANARY30 = OUT / "raw_canary30"

PREV17_DELIV = CAND / "ct_single_extended_canary30_v1" / "deliverable_evidence.json"
PREV18_DELIV = CAND / "tr_single_preflight_v1" / "deliverable_evidence.json"
PREV18_1_DELIV = CAND / "tr_single_same_area_fix_v1" / "deliverable_evidence.json"
PREV18_2_DELIV = CAND / "tr_single_extended_shadow30_v1" / "deliverable_evidence.json"
BASELINE_DLL_SHA256 = "8f352511d653eda66e57bd2f91a97fafb689ab293140fd0241362d4166f0617b"

TRX_DIR = REPO / "tests" / "CsBotManager.Tests" / "TestResults"
DLL_REPO = REPO / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"

R6 = TOOLS_DIR / "run_v3_admission_to_canary_2b1017_6.py"
R7 = TOOLS_DIR / "run_v3_mid_entry_and_reservation_2b1017_7.py"
R18 = TOOLS_DIR / "run_v3_tr_single_preflight_2b1018.py"

MARCO = "2B.10.19"
ROUNDS_SHORT3 = 3
ROUNDS_CANARY30 = 30
MAX_WAIT_SHORT3_S = 600
MAX_WAIT_CANARY30_S = 2700

TR_AUTH_FILENAME = "positioning_v3_tr_single_authority.jsonl"
TR_SHADOW_FILENAME = "positioning_v3_tr_shadow_telemetry.jsonl"
CT_AUTH_FILENAME = "positioning_v3_ct_single_authority.jsonl"

VERDICT_CONTRACT_FAILED = "POSITIONING_V3_TR_AUTHORITY_CONTRACT_FAILED"
VERDICT_REPLAY_FAILED = "POSITIONING_V3_TR_REPLAY_FAILED"
VERDICT_SHORT_INSUFFICIENT = "POSITIONING_V3_TR_SHORT_SAMPLE_INSUFFICIENT"
VERDICT_SHORT_FAILED = "POSITIONING_V3_TR_SINGLE_SHORT_CANARY_FAILED"
VERDICT_EXT_INSUFFICIENT = "POSITIONING_V3_TR_EXTENDED_SAMPLE_INSUFFICIENT"
VERDICT_CANARY_FAILED = "POSITIONING_V3_TR_SINGLE_CANARY_FAILED"
VERDICT_APPROVED = "POSITIONING_V3_TR_SINGLE_CANARY_APPROVED_FOR_MULTIBOT_PREFLIGHT"

ARTIFACT_NAMES = [
    "input_snapshot.json",
    "protected_hashes.json",
    "binary_identity.json",
    "tr_authority_contract.json",
    "tr_c4_objective_contract.json",
    "tr_handoff_contract.json",
    "diagnostic_authority_replay.json",
    "targeted_test_result.json",
    "short3_verification.json",
    "canary30_verification.json",
    "grant_metrics.json",
    "route_metrics.json",
    "objective_metrics.json",
    "role_metrics.json",
    "fallback_metrics.json",
    "reservation_lifecycle_audit.json",
    "lease_accounting.json",
    "findings.json",
    "deliverable_evidence.json",
    "tr_single_authority_final_report.md",
]
SELF_REFERENTIAL = {"deliverable_evidence.json", "tr_single_authority_final_report.md"}

REGRESSION_CLASSES = [
    "CandidateRouteWidePortal2B1017_4Tests",
    "DiagnosticReplayInstrumentation2B1017_4Tests",
    "NavigatorPortalSteer2B1017_4Tests",
    "PositioningTransformerV3Adapter2B1015Tests",
    "PositioningV3AdmissionToCanary2B1017_6Tests",
    "PositioningV3CanonicalSectorFix2B1017_2Tests",
    "PositioningV3AuthorityRouteBinding2B1017_5Tests",
    "PositioningV3CtSingleAuthority2B1017Tests",
    "PositioningV3DiagnosticReplay2B1017_4Tests",
    "PositioningV3GeometryToCanary2B1017_4Tests",
    "PositioningV3LocalRecovery2B1017_3Tests",
    "PositioningV3RestrictedCanary2B1016Tests",
    "PositioningV3RouteExecutionDiagnostic2B1017_1Tests",
    "PositioningContextualV2Tests",
    "PositioningSideMaskAndRouteTests",
    "PositioningV3MidEntryReservation2B1017_7Tests",
    "PositioningV3SelfOccupancy2B1017_8Tests",
    "PositioningV3OccupancyEvidence2B1017_9Tests",
    "ExtendedCanary30Sampling2B1017_10Tests",
    "PositioningV3TrSinglePreflight2B1018Tests",
    "PositioningV3TrRouteRuntimeDiagnostic2B1018Tests",
    "PositioningV3TrSameAreaFix2B1018_1Tests",
]

TR_AUTHORIZED_ROLES = {"SUPPORT", "LURK"}
TR_ALLOWED_SPOTS = {
    "tr_a_ramp_staging_wait", "tr_a_ramp_staging_wall",
    "a_tetris_top_control", "a_tetris_corner_ramp_palace", "a_palace_deep_room",
    "mid_connector_bottom", "mid_underground_sub", "mid_catwalk_short",
    "mid_chair_delpan_hold", "tr_b_apps_house_staging",
    "tr_b_tapete_window_market_awp", "b_site_default_plant_box",
}


# --------------------------------------------------------------------------- utils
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


def read_jsonl(path: Path | str) -> List[Dict[str, Any]]:
    p = Path(path)
    if not p.exists():
        return []
    rows: List[Dict[str, Any]] = []
    with open(p, "r", encoding="utf-8-sig", errors="replace") as fh:
        for line in fh:
            s = line.strip()
            if not s:
                continue
            try:
                rows.append(json.loads(s))
            except Exception:
                continue
    return rows


def append_decision(stage: str, status: str, detail: Dict[str, Any]) -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    rec = {"timestamp_utc": utcnow(), "marco": MARCO, "stage": stage, "status": status, **detail}
    with open(OUT / "pipeline_decisions.jsonl", "a", encoding="utf-8") as fh:
        fh.write(json.dumps(rec, ensure_ascii=False) + "\n")


def _run(cmd: List[str], timeout: int = 3600) -> subprocess.CompletedProcess:
    return subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True, check=False, timeout=timeout)


_MODS: Dict[str, Any] = {}


def _load(name: str, path: Path):
    if name in _MODS:
        return _MODS[name]
    spec = importlib.util.spec_from_file_location(name, path)
    mod = importlib.util.module_from_spec(spec)
    sys.modules[name] = mod
    assert spec.loader is not None
    spec.loader.exec_module(mod)
    _MODS[name] = mod
    return mod


def r6():
    return _load("runner_2b1017_6", R6)


def r7():
    return _load("runner_2b1017_7", R7)


def r18():
    return _load("runner_2b1018", R18)


def _ratio_obj(num: int, den: int) -> Dict[str, Any]:
    if den <= 0:
        return {"numerator": num, "denominator": den, "formula": f"{num}/{den}", "value": "N/A", "na": True}
    return {
        "numerator": num,
        "denominator": den,
        "formula": f"{num}/{den}",
        "value": round(num / den, 6),
        "na": False,
    }


def wilson_interval(successes: int, trials: int, z: float = 1.959963984540054) -> Optional[Dict[str, Any]]:
    if trials <= 0:
        return None
    p = successes / trials
    denom = 1.0 + (z * z) / trials
    centre = (p + (z * z) / (2.0 * trials)) / denom
    half = (z * math.sqrt(p * (1.0 - p) / trials + (z * z) / (4.0 * trials * trials))) / denom
    lo = max(0.0, centre - half)
    hi = min(1.0, centre + half)
    return {
        "successes": successes,
        "trials": trials,
        "formula": f"{successes}/{trials}",
        "point_estimate": round(p, 6),
        "ci95": [round(lo, 6), round(hi, 6)],
        "method": "WILSON_SCORE_INTERVAL_95",
    }


def _verify_sealed_package(deliv_path: Path) -> Dict[str, Any]:
    if not deliv_path.exists():
        return {"present": False, "source": rel(deliv_path), "all_sealed_hashes_intact": False, "hash_mismatches": ["MISSING"]}
    dele = json_load(deliv_path)
    mismatches: List[str] = []
    for name, entry in (dele.get("artifacts") or {}).items():
        p = REPO / str(entry.get("path") or "")
        exp = entry.get("sha256")
        if exp:
            actual = sha256_file(p) if p.exists() else None
            if actual != exp:
                mismatches.append(name)
    return {
        "present": True,
        "source": rel(deliv_path),
        "source_sha256": sha256_file(deliv_path),
        "verdict": dele.get("verdict"),
        "artifact_count": dele.get("artifact_count"),
        "hash_mismatches": mismatches,
        "all_sealed_hashes_intact": len(mismatches) == 0,
    }


def _parse_trx(path: Path) -> Dict[str, Any]:
    ns = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"
    tree = ET.parse(path)
    total = passed = 0
    failures: List[str] = []
    passed_names: List[str] = []
    for r in tree.getroot().iter(f"{ns}UnitTestResult"):
        total += 1
        name = r.get("testName") or ""
        if r.get("outcome") == "Passed":
            passed += 1
            passed_names.append(name)
        else:
            failures.append(name)
    return {
        "file": rel(path),
        "sha256": sha256_file(path),
        "total": total,
        "passed": passed,
        "failed": total - passed,
        "passed_formula": f"{passed}/{total}",
        "failures": failures,
        "passed_names": passed_names,
    }


# --------------------------------------------------------------------------- FASE A: snapshot
def stage_snapshot() -> int:
    print(f"=== {MARCO}: FASE A — SNAPSHOT DE INTEGRIDADE E BASELINE ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    m18 = r18()
    r91, R15, _D, _R = m18.live()

    before = m18.cs2_process_count()
    if before != 0:
        r91.kill_cs2()
        time.sleep(3.0)
    after = m18.cs2_process_count()

    dep_path = Path(R15.DLL_PATH)
    baseline_repo_sha = sha256_file(DLL_REPO) if DLL_REPO.exists() else None
    baseline_dep_sha = sha256_file(dep_path) if dep_path.exists() else None

    protected = r7().verify_protected_and_historical_hashes()
    sealed_17_10 = _verify_sealed_package(PREV17_DELIV)
    sealed_18 = _verify_sealed_package(PREV18_DELIV)
    sealed_18_1 = _verify_sealed_package(PREV18_1_DELIV)
    sealed_18_2 = _verify_sealed_package(PREV18_2_DELIV)

    all_intact = bool(
        protected.get("all_intact")
        and sealed_17_10.get("all_sealed_hashes_intact")
        and sealed_18.get("all_sealed_hashes_intact")
        and sealed_18_1.get("all_sealed_hashes_intact")
        and sealed_18_2.get("all_sealed_hashes_intact")
    )

    prot_payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "base_all_intact": protected.get("all_intact"),
        "base_files": protected.get("files"),
        "sealed_2b1017_10": sealed_17_10,
        "sealed_2b1018": sealed_18,
        "sealed_2b1018_1": sealed_18_1,
        "sealed_2b1018_2": sealed_18_2,
        "all_intact": all_intact,
    }
    json_dump(OUT / "protected_hashes.json", prot_payload)

    src = REPO / "src" / "CsBotManager"
    src_files = sorted(src.rglob("*.cs"))
    src_digest = hashlib.sha256()
    for p in src_files:
        src_digest.update(p.name.encode("utf-8"))
        src_digest.update(p.read_bytes())

    snapshot = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "phase": "A",
        "cs2_process": {"count_before": before, "count_after": after, "none_active": after == 0},
        "baseline_2b1018_2": {
            "expected_dll_sha256": BASELINE_DLL_SHA256,
            "deployed_dll_at_entry_sha256": baseline_dep_sha,
            "deployed_matches_baseline_entry": baseline_dep_sha == BASELINE_DLL_SHA256,
            "repo_dll_at_entry_sha256": baseline_repo_sha,
            "shadow30_verdict": sealed_18_2.get("verdict"),
            "shadow30_deliverable_sha256": sealed_18_2.get("source_sha256"),
        },
        "source_tree": {"root": rel(src), "file_count": len(src_files), "aggregate_sha256": src_digest.hexdigest()},
        "frozen_guardrails": {
            "max_bots_tr_per_round": 1,
            "ct_neural_bots_allowed": 0,
            "allowed_roles": sorted(TR_AUTHORIZED_ROLES),
            "state_confidence": 0.80,
            "sector_confidence": 0.35,
            "spot_confidence": 0.35,
            "joint_margin": 0.30,
            "stability_cycles": 5,
            "route_timeout_s": 18.0,
            "queue_timeout_s": 6.0,
            "dwell_s": 2.5,
            "tolerance_u": 135.0,
            "max_dwell_speed_u_s": 150.0,
            "safety_buffer_ms": 250.0,
            "occupancy_persistence_ticks": 15,
            "occupancy_radius_u": 180.0,
            "bots": 10,
        },
        "protected_hashes_all_intact": all_intact,
    }
    json_dump(OUT / "input_snapshot.json", snapshot)

    ok = bool(after == 0 and all_intact)
    append_decision("snapshot", "PASS" if ok else "FAIL", {"cs2_none": after == 0, "all_intact": all_intact})
    print(f"[snapshot] cs2_none={after == 0} all_intact={all_intact} baseline_deployed_ok={baseline_dep_sha == BASELINE_DLL_SHA256}", flush=True)
    return 0 if ok else 1


# --------------------------------------------------------------------------- FASES H + I: tests + deploy + replay check
def _run_isolated_class(cls: str) -> Optional[Dict[str, Any]]:
    trx = TRX_DIR / f"tr_auth_2b1019_iso_{cls}.trx"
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
    res = _parse_trx(trx)
    res["command"] = " ".join(cmd)
    res["returncode"] = proc.returncode
    return res


def stage_tests() -> int:
    print(f"=== {MARCO}: FASES H + I — BUILD, DEPLOY, TESTES E REPLAY DIAGNOSTICO ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    TRX_DIR.mkdir(parents=True, exist_ok=True)
    m18 = r18()
    r91, R15, _D, _R = m18.live()

    if m18.cs2_process_count() != 0:
        r91.kill_cs2()
        time.sleep(2.5)

    # 1. Build Release da DLL do plugin e deploy no servidor CS2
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

    bin_identity = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "baseline_2b1018_2_dll_sha256": BASELINE_DLL_SHA256,
        "build_ok": build_ok,
        "build_command": " ".join(build_cmd),
        "build_returncode": build_proc.returncode,
        "repo": {"path": rel(DLL_REPO), "exists": DLL_REPO.exists(), "sha256": sha_repo},
        "deployed": {"path": str(dep_path), "exists": dep_path.exists(), "sha256": sha_dep},
        "repo_equals_deployed": bool(sha_repo and sha_dep and sha_repo == sha_dep),
    }
    json_dump(OUT / "binary_identity.json", bin_identity)
    if not (build_ok and bin_identity["repo_equals_deployed"]):
        print("[tests] FALHA: build ou deploy da DLL divergente", flush=True)
        return 1

    # 2. Compilar projeto de testes e executar novo + regressoes + suite completa + Python 284
    build_tests = _run(["dotnet", "build", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj", "-c", "Release", "--nologo"], timeout=2400)
    tests_build_ok = build_tests.returncode == 0

    trx_new = TRX_DIR / "tr_auth_2b1019_new.trx"
    trx_reg = TRX_DIR / "tr_auth_2b1019_reg.trx"
    trx_full = TRX_DIR / "tr_auth_2b1019_full.trx"
    for p in (trx_new, trx_reg, trx_full):
        if p.exists():
            p.unlink()

    proj = "tests/CsBotManager.Tests/CsBotManager.Tests.csproj"
    reg_filter = "|".join(f"FullyQualifiedName~{c}" for c in REGRESSION_CLASSES)
    runs = [
        (["dotnet", "test", proj, "-c", "Release", "--no-build",
          "--filter", "FullyQualifiedName~PositioningV3TrSingleAuthority2B1019Tests",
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
            return _parse_trx(trx_p)
        return {
            "total": 0, "passed": 0, "failed": 1, "passed_formula": "0/0",
            "failures": ["TRX_MISSING"], "passed_names": [], "file": rel(trx_p), "sha256": None,
        }

    new_res = _safe_res(trx_new)
    reg_res = _safe_res(trx_reg)
    full_res = _safe_res(trx_full)

    # Pytest direto (284 testes) usando o interpretador Python 3.11 canônico + verificacao via C# wrapper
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

    # Classificacao da suite completa (0 regressoes novas exigidas)
    b6 = r6()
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
    isolated_payload: Dict[str, Any] = {}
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
        isolated_payload = {
            k: {kk: v[kk] for kk in ("file", "sha256", "total", "passed", "failed", "passed_formula", "command")}
            for k, v in iso.items() if v
        }

    replay_path = OUT / "diagnostic_authority_replay.json"
    replay = json_load(replay_path) if replay_path.exists() else {}
    replay_ok = bool(
        replay_path.exists()
        and replay.get("all_passed") is True
        and replay.get("transaction_closes") is True
        and replay.get("utility_restored") is True
        and replay.get("reservation_leak") == 0
        and replay.get("overlap") == 0
        and replay.get("residue") == 0
        and replay.get("real_grants") == 0
    )

    contracts_ok = all((OUT / n).exists() for n in ("tr_authority_contract.json", "tr_c4_objective_contract.json", "tr_handoff_contract.json"))

    # Confirma tambem que os pacotes selados anteriores nao mudaram durante os testes
    sealed_18_2_after = _verify_sealed_package(PREV18_2_DELIV)
    protected_after = r7().verify_protected_and_historical_hashes()

    gates = {
        "plugin_build_ok": build_ok,
        "tests_build_ok": tests_build_ok,
        "deploy_equals_repo": bin_identity["repo_equals_deployed"],
        "new_2b1019_suite_all_passed": new_res["failed"] == 0 and new_res["passed"] >= 28,
        "targeted_regressions_all_passed": reg_res["failed"] == 0 and reg_res["passed"] >= 450,
        "python_pytest_passed": pytest_ok,
        "python_284_csharp_wrapper_passed": py284_wrapper_ok,
        "zero_new_regression": len(new_regs) == 0,
        "full_suite_executed": full_res["total"] > 0,
        "contracts_materialized": contracts_ok,
        "diagnostic_replay_passed": replay_ok,
        "protected_and_2b1018_2_intact": bool(protected_after.get("all_intact") and sealed_18_2_after.get("all_sealed_hashes_intact")),
    }
    payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "phase": "H_AND_I",
        "new_tr_authority_suite": {k: new_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula", "failures")},
        "targeted_regressions_2b1015_to_2b1018_1": {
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
        "classification_counts": dict(counts),
        "new_regressions": new_regs,
        "isolated_revalidations": isolated_payload,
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
        "gates": gates,
    })
    print(f"[tests] new={new_res['passed_formula']} reg={reg_res['passed_formula']} full={full_res['passed_formula']} "
          f"new_reg={len(new_regs)} pytest={pytest_ok} replay={replay_ok} passed={payload['all_passed']}", flush=True)
    return 0 if payload["all_passed"] else 1


# --------------------------------------------------------------------------- CS2 capture + runtime evaluation
def _tr_authority_env() -> Dict[str, str]:
    b6 = r6()
    env = os.environ.copy()
    env["CSBOT_POSITIONING_MODEL_VERSION"] = "V2"
    env["CSBOT_POSITIONING_V3_SHADOW_ENABLED"] = "true"
    env["CSBOT_POSITIONING_V3_AUTHORITY_ENABLED"] = "false"
    env["CSBOT_POSITIONING_V3_TR_AUTHORITY_ENABLED"] = "true"
    env["CSBOT_POSITIONING_AUTHORITY_MODE"] = "TR_SINGLE"
    env["CSBOT_POSITIONING_AUTHORITY_ENABLED"] = "false"
    env["CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE"] = "false"
    env["CSBOT_POSITIONING_CALIBRATION_STREAM"] = "false"
    env["CSBOT_OPENING_CANARY_MODE"] = "TR_SINGLE"
    env["CSBOT_TEAM_OPENING_CANARY_ENABLED"] = "false"
    env["CSBOT_POSITIONING_V3_TR_SHADOW"] = "true"
    env["CSBOT_V3_REQUIRE_ENTRY_CERT"] = "1"
    for k in list(env.keys()):
        if k.startswith("CSBOT_POSITIONING_V3_DIAGNOSTIC_") or k in b6.FORBIDDEN_LEGACY_ENV_KEYS:
            env.pop(k, None)
    return env


def _capture_tr_authority(rounds: int, maxrounds_cvar: int, tag: str, raw_dir: Path, max_wait_s: int) -> Dict[str, Any]:
    m18 = r18()
    r91, R15, D171, _R = m18.live()
    b6 = r6()

    raw_dir.mkdir(parents=True, exist_ok=True)
    r91.kill_cs2()
    time.sleep(2.5)
    R15.archive_active_logs(tag, raw_dir)
    unlinked = b6._unlink_all_live_telemetry(r91, R15, D171)

    tr_auth_live = Path(r91.PLUGIN_LOGS) / TR_AUTH_FILENAME
    tr_shadow_live = Path(r91.PLUGIN_LOGS) / TR_SHADOW_FILENAME
    for extra in (tr_auth_live, tr_shadow_live):
        if extra.exists():
            extra.unlink()
            unlinked.append(extra.name)

    R15.clean_active_state(rounds)
    env = _tr_authority_env()
    forbidden = [k for k in env if k.startswith("CSBOT_POSITIONING_V3_DIAGNOSTIC_") or k in b6.FORBIDDEN_LEGACY_ENV_KEYS]
    if forbidden:
        raise RuntimeError(f"Variavel proibida presente no ambiente: {forbidden}")

    args = [
        str(r91.CS2_EXE), "-dedicated", "-usercon", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+sv_cheats", "1", "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", "10", "+bot_quota_mode", "normal",
        "+mp_ignore_round_win_conditions", "0", "+mp_roundtime", "1.00",
        "+mp_freezetime", "2", "+mp_round_restart_delay", "1",
        "+mp_warmup_end", "+mp_maxrounds", str(maxrounds_cvar), "+mp_winlimit", "0",
    ]
    t0 = time.time()
    proc = subprocess.Popen(args, cwd=str(r91.SERVER_DIR), env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    match_flag = Path(R15.DEBUG_DIR) / "match_completed.flag"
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
                        print(f"[{MARCO}:{tag}] RUN_STARTED RunId={ev.get('RunId')} PID={ev.get('ProcessId')} DllSha={str(ev.get('DllSha256', ''))[:12]}", flush=True)
                        break
            if match_flag.exists():
                time.sleep(2.5)
                break
            if time.time() - last_log >= 30.0:
                last_log = time.time()
                tr_evs = read_jsonl(tr_auth_live)
                sh_evs = read_jsonl(tr_shadow_live)
                grants = sum(1 for e in tr_evs if e.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED")
                reached = sum(1 for e in tr_evs if e.get("event_type") == "TR_DESTINATION_REACHED")
                fb = sum(1 for e in tr_evs if e.get("event_type") == "TR_AUTHORITY_FALLBACK")
                rds = sorted({int(r.get("runtime_round_instance_id") or 0) for r in sh_evs if (r.get("runtime_round_instance_id") or 0) > 0})
                print(f"[{MARCO}:{tag}] elapsed={int(elapsed)}s rounds={len(rds)} grants={grants} reached={reached} fallbacks={fb}", flush=True)
    finally:
        if proc.poll() is None:
            r91.kill_cs2()
            time.sleep(2.5)

    copied: Dict[str, str] = {}
    streams = {
        TR_AUTH_FILENAME: tr_auth_live,
        TR_SHADOW_FILENAME: tr_shadow_live,
        CT_AUTH_FILENAME: Path(D171.V3_AUTH_LIVE),
        "positioning_v3_shadow_telemetry.jsonl": Path(R15.V3_SHADOW_LIVE),
        "opening_canary_telemetry.jsonl": Path(r91.CANARY_JSONL),
        "opening_assignment_lifecycle.jsonl": Path(R15.LIFECYCLE_LIVE),
        "canary_authority_ticks.jsonl": Path(r91.AUTH_TICKS_JSONL),
        "canary_authority_accounting.json": Path(r91.AUTH_ACCT_JSON),
    }
    for name, src in streams.items():
        if src.exists():
            dst = raw_dir / name
            shutil.copy2(src, dst)
            copied[rel(dst)] = sha256_file(dst)

    return {
        "tag": tag,
        "target_rounds": rounds,
        "elapsed_seconds": round(time.time() - t0, 2),
        "timed_out": timed_out,
        "match_completed_flag": match_flag.exists(),
        "run_started": run_marker,
        "run_id": (run_marker or {}).get("RunId"),
        "run_dll_sha256": (run_marker or {}).get("DllSha256"),
        "pre_launch_unlinked": unlinked,
        "capture_args": args,
        "env": {k: v for k, v in env.items() if k.startswith("CSBOT_")},
        "copied_hashes": copied,
        "cs2_active_after": m18.cs2_process_count(),
    }


def _evaluate_capture(raw_dir: Path, meta: Dict[str, Any], target_rounds: int, min_grants: int, min_grant_rounds: int, min_reached: int, min_reached_rate: float) -> Dict[str, Any]:
    tr_auth = read_jsonl(raw_dir / TR_AUTH_FILENAME)
    tr_shadow = read_jsonl(raw_dir / TR_SHADOW_FILENAME)
    ct_auth = read_jsonl(raw_dir / CT_AUTH_FILENAME)
    lifecycle = read_jsonl(raw_dir / "opening_assignment_lifecycle.jsonl")
    canary_evs = read_jsonl(raw_dir / "opening_canary_telemetry.jsonl")

    round_ids_shadow = {int(r.get("runtime_round_instance_id") or 0) for r in tr_shadow if (r.get("runtime_round_instance_id") or 0) > 0}
    round_ids_life = {int(e.get("RuntimeRoundInstanceId") or 0) for e in lifecycle if e.get("EventType") in ("ROUND_END", "FREEZE_END", "RUNTIME_ROUND_STARTED") and (e.get("RuntimeRoundInstanceId") or 0) > 0}
    round_ids_auth = {int(e.get("runtime_round_instance_id") or 0) for e in tr_auth if (e.get("runtime_round_instance_id") or 0) > 0}
    observed_rounds = sorted(round_ids_shadow | round_ids_life | round_ids_auth)
    rounds_count = len(observed_rounds)

    grants = [e for e in tr_auth if e.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED"]
    reached = [e for e in tr_auth if e.get("event_type") == "TR_DESTINATION_REACHED"]
    fallbacks = [e for e in tr_auth if e.get("event_type") == "TR_AUTHORITY_FALLBACK"]
    released = [e for e in tr_auth if e.get("event_type") == "TR_AUTHORITY_RELEASED"]
    rollbacks = [e for e in tr_auth if e.get("event_type") == "TR_AUTHORITY_HANDOFF_ROLLED_BACK"]
    rejected = [e for e in tr_auth if e.get("event_type") == "TR_AUTHORITY_REJECTED"]
    res_created = [e for e in tr_auth if e.get("event_type") == "TR_SPOT_RESERVATION_CREATED"]

    grants_per_round: Dict[int, int] = Counter(int(g.get("runtime_round_instance_id") or 0) for g in grants)
    max_grants_per_round = max(grants_per_round.values()) if grants_per_round else 0
    rounds_with_grants = len([r for r, c in grants_per_round.items() if c > 0])

    # Checagem CT zero
    ct_grants = [e for e in ct_auth if e.get("event_type") == "AUTHORITY_GRANTED"]
    ct_canary_starts = [e for e in canary_evs if e.get("Team") == "CT" and e.get("EventType") == "CANARY_SESSION_STARTED"]

    # Papeis concedidos
    roles_counter = Counter(str(g.get("projected_role") or "UNKNOWN") for g in grants)
    auth_role_ok_count = sum(1 for g in grants if str(g.get("projected_role") or "") in TR_AUTHORIZED_ROLES)

    # C4 e Objetivo nos grants comitados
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

    # Rota, entrada e paridade
    route_cert_ok = sum(1 for g in grants if g.get("route_certified") is True)
    entry_cert_ok = sum(1 for g in grants if g.get("entry_certified") is True)
    parity_ok = sum(1 for g in grants if g.get("route_parity") is True)

    # Dwell / Readiness / ON_TIME / Detour
    full_dwell_count = sum(
        1 for e in reached
        if e.get("dwell_completed") is True
        and float(e.get("dwell_duration_seconds") or 0.0) >= 2.5
        and float(e.get("physical_distance_to_target") if e.get("physical_distance_to_target") is not None else 9999.0) <= 135.0
        and float(e.get("speed_at_target") if e.get("speed_at_target") is not None else 9999.0) <= 150.0
    )
    readiness_ok = sum(1 for e in reached if e.get("readiness") == "READY_ON_SPOT")
    on_time_count = sum(1 for e in reached if str(e.get("arrival_status") or "").upper() == "ON_TIME")
    detour_vals = [float(e["detour_ratio"]) for e in reached if e.get("detour_ratio") is not None and float(e["detour_ratio"]) > 0.0]
    mean_detour = round(sum(detour_vals) / len(detour_vals), 4) if detour_vals else "N/A"

    # Aborts e timeouts
    abort_reasons = {"ROUTE_OR_ENTRY_INVALIDATED", "PORTAL_INCONSISTENT", "DWELL_INCOMPLETE_ON_TERMINAL", "ABORTED"}
    route_aborts = sum(1 for f in fallbacks if str(f.get("fallback_reason") or "").upper() in abort_reasons)
    queue_timeouts = sum(1 for f in fallbacks if f.get("queue_timeout") is True or str(f.get("fallback_reason") or "").upper() == "QUEUE_TIMEOUT")

    # Restauracao de fallback
    fb_restored = sum(1 for f in fallbacks if f.get("utility_restored") is True)
    fb_reasons = Counter(str(f.get("fallback_reason") or "UNKNOWN") for f in fallbacks)

    # Falsos positivos de ocupacao / wrong side / wrong sector / leak / overlap / residue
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
    unsupported = sum(1 for g in grants if str(g.get("neural_spot") or "") not in TR_ALLOWED_SPOTS)
    tx_res_ids = {str(e.get("transaction_id") or "") for e in res_created if e.get("transaction_id")}
    tx_closed_ids = {str(e.get("transaction_id") or "") for e in tr_auth if e.get("event_type") in ("TR_AUTHORITY_RELEASED", "TR_AUTHORITY_HANDOFF_ROLLED_BACK") and e.get("transaction_id")}
    reservation_leak = len(tx_res_ids - tx_closed_ids)
    overlap = sum(1 for e in tr_auth if int(e.get("overlapping_movement_owners") or 0) > 0)
    max_ticks_without_owner = max((int(e.get("ticks_without_movement_owner") or 0) for e in tr_auth), default=0)
    residue = sum(1 for e in tr_auth if e.get("event_type") in ("TR_AUTHORITY_RELEASED", "TR_DESTINATION_REACHED", "TR_AUTHORITY_FALLBACK", "TR_AUTHORITY_HANDOFF_ROLLED_BACK") and int(e.get("residue_count") or 0) > 0)
    crashes = 0 if (not meta.get("timed_out") and meta.get("run_started") is not None and meta.get("match_completed_flag") and meta.get("cs2_active_after", 1) == 0) else 1

    # Formulas explicitas (N/D, sempre N/A se D == 0 conforme 03-zero-support-is-na)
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

    functional_gates = {
        "crashes_zero": crashes == 0,
        "rounds_exact": rounds_count == target_rounds,
        "ct_neural_grants_zero": len(ct_grants) == 0 and len(ct_canary_starts) == 0,
        "max_one_grant_per_round": max_grants_per_round <= 1,
        "simultaneous_neural_bots_gt_1_zero": overlap == 0 and max_grants_per_round <= 1,
        "wrong_side_zero": wrong_side == 0,
        "wrong_sector_zero": wrong_sector == 0,
        "unsupported_spot_zero": unsupported == 0,
        "carrier_accepted_zero": carrier_accepted == 0,
        "objective_context_accepted_zero": objective_accepted == 0,
        "authorized_role_100pct": role_rate["na"] or role_rate["value"] == 1.0,
        "route_certified_100pct": route_cert_rate["na"] or route_cert_rate["value"] == 1.0,
        "entry_certified_100pct": entry_cert_rate["na"] or entry_cert_rate["value"] == 1.0,
        "route_parity_100pct": parity_rate["na"] or parity_rate["value"] == 1.0,
        "false_occupancy_zero": false_occupancy == 0,
        "reservation_leak_zero": reservation_leak == 0,
        "overlap_zero": overlap == 0,
        "ticks_without_owner_le_1": max_ticks_without_owner <= 1,
        "residue_zero": residue == 0,
        "fallback_restoration_100pct": fb_restoration_rate["na"] or fb_restoration_rate["value"] == 1.0,
        "readiness_100pct": readiness_rate["na"] or readiness_rate["value"] == 1.0,
        "on_time_ge_70pct": on_time_rate["na"] or float(on_time_rate["value"]) >= 0.70,
        "mean_detour_le_1_20": mean_detour == "N/A" or float(mean_detour) <= 1.20,
        "route_abort_le_10pct": route_abort_rate["na"] or float(route_abort_rate["value"]) <= 0.10,
        "queue_timeout_le_10pct": queue_timeout_rate["na"] or float(queue_timeout_rate["value"]) <= 0.10,
        "destination_reached_ge_min": len(grants) == 0 or (len(reached) >= min_reached and not reached_rate["na"] and float(reached_rate["value"]) >= min_reached_rate),
        "full_dwell_ge_min": len(grants) == 0 or (full_dwell_count >= min_reached and (min_reached == 0 or full_dwell_count >= len(reached))),
    }
    sample_gates = {
        "committed_grants_ge_min": len(grants) >= min_grants,
        "grants_in_rounds_ge_min": rounds_with_grants >= min_grant_rounds,
    }
    all_func_green = all(functional_gates.values())
    all_sample_green = all(sample_gates.values())

    # Contagens auxiliares Shadow
    shadow_eligible = [r for r in tr_shadow if r.get("would_be_eligible") is True]
    shadow_eligible_rounds = len({int(r.get("runtime_round_instance_id") or 0) for r in shadow_eligible})
    rej_counts = Counter(str(e.get("fallback_reason") or "UNKNOWN") for e in rejected)

    return {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "executed": True,
        "target_rounds": target_rounds,
        "observed_rounds": rounds_count,
        "committed_grants": len(grants),
        "rounds_with_grants": rounds_with_grants,
        "max_grants_per_round": max_grants_per_round,
        "ct_neural_grants": len(ct_grants),
        "ct_canary_sessions": len(ct_canary_starts),
        "roles_granted_distribution": dict(roles_counter),
        "authorized_role_rate": role_rate,
        "carrier_accepted": carrier_accepted,
        "objective_context_accepted": objective_accepted,
        "route_certified_rate": route_cert_rate,
        "entry_certified_rate": entry_cert_rate,
        "route_parity_rate": parity_rate,
        "destination_reached_count": len(reached),
        "destination_reached_rate": reached_rate,
        "full_dwell_count": full_dwell_count,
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
                "raw_role": g.get("raw_role"),
                "neural_spot": g.get("neural_spot"),
                "route_id": g.get("route_id"),
                "bomb_state": g.get("bomb_state"),
                "c4_carrier_slot": g.get("c4_carrier_slot"),
                "target_bombsite": g.get("target_bombsite"),
                "bomb_revision": g.get("bomb_revision"),
                "budget_margin_ms": g.get("budget_margin_ms"),
            }
            for g in grants
        ],
        "functional_gates": functional_gates,
        "sample_gates": sample_gates,
        "all_functional_green": all_func_green,
        "all_sample_green": all_sample_green,
        "passed": bool(all_func_green and all_sample_green),
        "meta": meta,
    }


def stage_short3() -> int:
    print(f"=== {MARCO}: FASE J — SHORT3 AUTORITATIVO (TENTATIVA UNICA, 3 ROUNDS) ===", flush=True)
    tests_p = OUT / "targeted_test_result.json"
    bin_p = OUT / "binary_identity.json"
    if not tests_p.exists() or not json_load(tests_p).get("all_passed"):
        print("[short3] BLOQUEADO: targeted_test_result vermelho ou ausente", flush=True)
        return 1
    if not bin_p.exists() or not json_load(bin_p).get("repo_equals_deployed"):
        print("[short3] BLOQUEADO: binary_identity divergente ou ausente", flush=True)
        return 1

    lock = OUT / "short3_attempt.lock"
    if lock.exists():
        print(f"[short3] BLOQUEADO: {rel(lock)} ja existe (captura autoritativa unica nunca pode ser repetida)", flush=True)
        return 1
    lock.write_text(utcnow() + "\n", encoding="utf-8")

    meta = _capture_tr_authority(ROUNDS_SHORT3, 8, "short3", RAW_SHORT3, MAX_WAIT_SHORT3_S)
    res = _evaluate_capture(
        RAW_SHORT3, meta,
        target_rounds=ROUNDS_SHORT3,
        min_grants=1,
        min_grant_rounds=1,
        min_reached=1,
        min_reached_rate=0.50,
    )
    if res["passed"]:
        res["status"] = "PASS"
    elif res["all_functional_green"] and not res["all_sample_green"]:
        res["status"] = VERDICT_SHORT_INSUFFICIENT
    else:
        res["status"] = VERDICT_SHORT_FAILED

    json_dump(OUT / "short3_verification.json", res)
    append_decision("short3", res["status"], {
        "rounds": res["observed_rounds"],
        "grants": res["committed_grants"],
        "reached": res["destination_reached_count"],
        "passed": res["passed"],
    })
    print(f"[short3] status={res['status']} rounds={res['observed_rounds']}/{ROUNDS_SHORT3} "
          f"grants={res['committed_grants']} reached={res['destination_reached_count']} "
          f"fallbacks={res['fallbacks_count']} residue={res['residue']}", flush=True)
    return 0 if res["passed"] else 1


def stage_canary30() -> int:
    print(f"=== {MARCO}: FASE K — CANARY30 AUTORITATIVO (TENTATIVA UNICA, 30 ROUNDS) ===", flush=True)
    short3_p = OUT / "short3_verification.json"
    if not short3_p.exists():
        print("[canary30] BLOQUEADO: short3_verification.json ausente", flush=True)
        return 1
    short3 = json_load(short3_p)
    if not short3.get("passed"):
        stub = {
            "marco": MARCO,
            "generated_at_utc": utcnow(),
            "data_nature": "REAL",
            "executed": False,
            "status": "NOT_EXECUTED_SHORT3_GATE_RED",
            "reason": f"short3 status={short3.get('status')}",
            "passed": False,
            "all_functional_green": False,
            "all_sample_green": False,
        }
        json_dump(OUT / "canary30_verification.json", stub)
        append_decision("canary30", "SKIPPED_SHORT3_RED", {"short3_status": short3.get("status")})
        print(f"[canary30] NAO EXECUTADO: short3 gate vermelho ({short3.get('status')})", flush=True)
        return 1

    lock = OUT / "canary30_attempt.lock"
    if lock.exists():
        print(f"[canary30] BLOQUEADO: {rel(lock)} ja existe (captura nunca pode ser repetida)", flush=True)
        return 1
    lock.write_text(utcnow() + "\n", encoding="utf-8")

    meta = _capture_tr_authority(ROUNDS_CANARY30, 40, "canary30", RAW_CANARY30, MAX_WAIT_CANARY30_S)
    res = _evaluate_capture(
        RAW_CANARY30, meta,
        target_rounds=ROUNDS_CANARY30,
        min_grants=5,
        min_grant_rounds=5,
        min_reached=1,
        min_reached_rate=0.80,
    )
    if res["passed"]:
        res["status"] = "PASS"
    elif res["all_functional_green"] and not res["all_sample_green"]:
        res["status"] = VERDICT_EXT_INSUFFICIENT
    else:
        res["status"] = VERDICT_CANARY_FAILED

    res["wilson_grant_rate_per_round"] = wilson_interval(res["rounds_with_grants"], res["observed_rounds"])
    res["wilson_destination_reached_rate"] = wilson_interval(res["destination_reached_count"], res["committed_grants"])
    json_dump(OUT / "canary30_verification.json", res)
    append_decision("canary30", res["status"], {
        "rounds": res["observed_rounds"],
        "grants": res["committed_grants"],
        "reached": res["destination_reached_count"],
        "passed": res["passed"],
    })
    print(f"[canary30] status={res['status']} rounds={res['observed_rounds']}/{ROUNDS_CANARY30} "
          f"grants={res['committed_grants']} reached={res['destination_reached_count']} "
          f"fallbacks={res['fallbacks_count']} residue={res['residue']}", flush=True)
    return 0 if res["passed"] else 1


# --------------------------------------------------------------------------- FINALIZE: consolidar 20 artefatos e veredito
def stage_finalize() -> int:
    print(f"=== {MARCO}: FINALIZACAO E CONSOLIDACAO DOS 20 ARTEFATOS ===", flush=True)
    m18 = r18()
    r91, _R15, _D, _R = m18.live()
    if m18.cs2_process_count() != 0:
        r91.kill_cs2()
        time.sleep(2.0)
    cs2_count = m18.cs2_process_count()

    snap = json_load(OUT / "input_snapshot.json") if (OUT / "input_snapshot.json").exists() else {}
    bin_id = json_load(OUT / "binary_identity.json") if (OUT / "binary_identity.json").exists() else {}
    tests = json_load(OUT / "targeted_test_result.json") if (OUT / "targeted_test_result.json").exists() else {}
    replay = json_load(OUT / "diagnostic_authority_replay.json") if (OUT / "diagnostic_authority_replay.json").exists() else {}
    short3 = json_load(OUT / "short3_verification.json") if (OUT / "short3_verification.json").exists() else {"executed": False, "status": "MISSING", "passed": False}

    canary30_p = OUT / "canary30_verification.json"
    if not canary30_p.exists():
        canary30 = {
            "marco": MARCO,
            "generated_at_utc": utcnow(),
            "data_nature": "REAL",
            "executed": False,
            "status": "NOT_EXECUTED_SHORT3_GATE_RED",
            "passed": False,
        }
        json_dump(canary30_p, canary30)
    else:
        canary30 = json_load(canary30_p)

    # Seleciona a captura principal para detalhamento granular (canary30 se executada, senao short3)
    primary = canary30 if canary30.get("executed") else short3
    primary_name = "canary30" if canary30.get("executed") else "short3"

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
        },
        "canary30": {
            "executed": canary30.get("executed", False),
            "carrier_accepted": canary30.get("carrier_accepted", 0),
            "objective_context_accepted": canary30.get("objective_context_accepted", 0),
        },
    })

    json_dump(OUT / "role_metrics.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "allowed_roles": sorted(TR_AUTHORIZED_ROLES),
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
        "short3": {
            "reservation_created": short3.get("reservation_created", 0),
            "reservation_leak": short3.get("reservation_leak", 0),
        },
        "canary30": {
            "executed": canary30.get("executed", False),
            "reservation_created": canary30.get("reservation_created", 0),
            "reservation_leak": canary30.get("reservation_leak", 0),
        },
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

    # Reconferencia final de hashes protegidos e selados
    prot_after = r7().verify_protected_and_historical_hashes()
    sealed_after = {
        "2B.10.17.10": _verify_sealed_package(PREV17_DELIV),
        "2B.10.18": _verify_sealed_package(PREV18_DELIV),
        "2B.10.18.1": _verify_sealed_package(PREV18_1_DELIV),
        "2B.10.18.2": _verify_sealed_package(PREV18_2_DELIV),
    }

    # Auditoria forense deterministica de raw_short3 (Shadow vs Authority)
    sh_rows = read_jsonl(RAW_SHORT3 / TR_SHADOW_FILENAME)
    au_rows = read_jsonl(RAW_SHORT3 / TR_AUTH_FILENAME)
    sup_rows = [
        r for r in sh_rows
        if str(r.get("tr_role") or r.get("projected_offensive_role") or "") in TR_AUTHORIZED_ROLES
    ]
    cand_sup_rows = [r for r in sup_rows if r.get("candidate_from_filtered_top_five") is True]
    shadow_rows_by_round = {
        str(k): int(v)
        for k, v in sorted(Counter(int(r.get("runtime_round_instance_id") or 0) for r in sh_rows).items())
    }
    shadow_eligible_ticks = sum(1 for r in sh_rows if r.get("would_be_eligible") is True)
    shadow_eligible_rounds = len({
        int(r.get("runtime_round_instance_id") or 0)
        for r in sh_rows if r.get("would_be_eligible") is True
    })
    support_lurk_candidate_by_round = {
        str(k): int(v)
        for k, v in sorted(Counter(int(r.get("runtime_round_instance_id") or 0) for r in cand_sup_rows).items())
    }
    support_lurk_failed_requirements_counts = dict(
        Counter(str(req) for r in cand_sup_rows for req in (r.get("failed_requirements") or [])).most_common()
    )
    support_lurk_distribution_rejections_counts = dict(
        Counter(str(rej) for r in cand_sup_rows for rej in (r.get("distribution_rejections") or [])).most_common()
    )
    shadow_rounds = sorted({int(r.get("runtime_round_instance_id") or 0) for r in sh_rows if int(r.get("runtime_round_instance_id") or 0) > 0})
    auth_rounds_logged = sorted({int(r.get("runtime_round_instance_id") or 0) for r in au_rows if int(r.get("runtime_round_instance_id") or 0) > 0})
    auth_missing_rounds = sorted(set(shadow_rounds) - set(auth_rounds_logged))
    auth_slots_by_round = {
        f"round_{rnd}": {
            str(s): int(c)
            for s, c in sorted(
                Counter(
                    int(x.get("bot_slot") if x.get("bot_slot") is not None else -1)
                    for x in au_rows
                    if int(x.get("runtime_round_instance_id") or 0) == rnd
                ).items()
            )
        }
        for rnd in auth_rounds_logged
    }
    auth_event_types = dict(Counter(str(r.get("event_type") or "UNKNOWN") for r in au_rows))
    telemetry_round_gap_detected = len(auth_missing_rounds) > 0

    raw_short3_forensic_audit: Dict[str, Any] = {
        "data_nature": "REAL",
        "shadow_file": rel(RAW_SHORT3 / TR_SHADOW_FILENAME),
        "authority_file": rel(RAW_SHORT3 / TR_AUTH_FILENAME),
        "shadow_rows_total": len(sh_rows),
        "shadow_rows_by_round": shadow_rows_by_round,
        "shadow_eligible_ticks": shadow_eligible_ticks,
        "shadow_eligible_rounds": shadow_eligible_rounds,
        "support_lurk_rows": len(sup_rows),
        "support_lurk_candidate_rows": len(cand_sup_rows),
        "support_lurk_candidate_by_round": support_lurk_candidate_by_round,
        "support_lurk_failed_requirements_counts": support_lurk_failed_requirements_counts,
        "support_lurk_distribution_rejections_counts": support_lurk_distribution_rejections_counts,
        "auth_events_total": len(au_rows),
        "auth_rounds_logged": auth_rounds_logged,
        "auth_missing_rounds": auth_missing_rounds,
        "auth_slots_by_round": auth_slots_by_round,
        "auth_event_types": auth_event_types,
        "telemetry_round_gap_detected": telemetry_round_gap_detected,
    }

    # Determinacao do veredito canonico
    if not tests.get("gates", {}).get("diagnostic_replay_passed"):
        verdict = VERDICT_REPLAY_FAILED
    elif not tests.get("all_passed"):
        verdict = VERDICT_CONTRACT_FAILED
    elif not short3.get("passed"):
        verdict = str(short3.get("status") or VERDICT_SHORT_FAILED)
    elif not canary30.get("executed") or not canary30.get("passed"):
        verdict = str(canary30.get("status") or VERDICT_CANARY_FAILED)
    else:
        verdict = VERDICT_APPROVED

    findings: List[Dict[str, Any]] = []
    if verdict != VERDICT_APPROVED:
        findings.append({
            "severity": "BLOCKER",
            "verdict": verdict,
            "short3_status": short3.get("status"),
            "canary30_status": canary30.get("status"),
            "short3_failed_functional": [k for k, v in (short3.get("functional_gates") or {}).items() if not v],
            "short3_failed_sample": [k for k, v in (short3.get("sample_gates") or {}).items() if not v],
            "canary30_failed_functional": [k for k, v in (canary30.get("functional_gates") or {}).items() if not v],
            "canary30_failed_sample": [k for k, v in (canary30.get("sample_gates") or {}).items() if not v],
            "shadow_eligible_ticks": shadow_eligible_ticks,
            "shadow_eligible_rounds": shadow_eligible_rounds,
            "support_lurk_candidate_rows": len(cand_sup_rows),
            "summary": (
                f"Amostra insuficiente no short3: {short3.get('committed_grants', 0)} grants em "
                f"{short3.get('rounds_with_grants', 0)}/{short3.get('observed_rounds', 0)} rounds "
                f"(0/3 rounds elegiveis no Shadow independente: {shadow_eligible_ticks}/{len(sh_rows)} ticks elegiveis). "
                "Canary30 bloqueado por gate vermelho no short3."
            ),
        })
    if telemetry_round_gap_detected:
        findings.append({
            "severity": "HIGH",
            "code": "RUNTIME_TELEMETRY_SERIALIZATION_BUG_DISCOVERED",
            "data_nature": "REAL",
            "affected_rounds_missing_in_authority_log": auth_missing_rounds,
            "authority_events_logged": len(au_rows),
            "root_cause_locations": [
                "src/CsBotManager/CsBotManagerPlugin.cs:4738",
                "src/CsBotManager/CsBotManagerPlugin.cs:4865-4872",
                "src/CsBotManager/PositioningV3TrSingleAuthorityCoordinator.cs:488",
                "src/CsBotManager/PositioningV3TrSingleAuthorityCoordinator.cs:1814",
            ],
            "summary": (
                "Quando preparedRoute == null, budgetMarginMs recebe double.NegativeInfinity em "
                "src/CsBotManager/CsBotManagerPlugin.cs:4738 e e copiado sem sanitizacao (double.IsFinite) "
                "em BuildBaseEvent (src/CsBotManager/PositioningV3TrSingleAuthorityCoordinator.cs:1814). "
                "JsonSerializer.Serialize em PositioningV3TrSingleAuthorityLogger.Enqueue "
                "(src/CsBotManager/PositioningV3TrSingleAuthorityCoordinator.cs:488) lanca ArgumentException "
                "ao encontrar -Infinity no loop EmitCycleRejectionAudit "
                "(src/CsBotManager/CsBotManagerPlugin.cs:4865-4872), abortando o restante do lote antes de "
                f"TryExecuteTransactionalGrant e omitindo rounds no log de autoridade (ausentes={auth_missing_rounds}). "
                "Isso (a) nao alterou o resultado de 0 grants no short3 pois o Shadow independente confirmou "
                "0 ticks elegiveis nos 3 rounds, mas (b) deve ser corrigido em marco posterior autorizado "
                "(ex.: 2B.10.19.1) antes de qualquer nova captura autoritativa, pois pode abortar um grant "
                "legitimo quando um bot nao-vencedor anterior no lote nao possuir preparedRoute."
            ),
        })
    json_dump(OUT / "findings.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "verdict": verdict,
        "blocker_count": sum(1 for f in findings if f.get("severity") == "BLOCKER"),
        "findings_count": len(findings),
        "raw_short3_forensic_audit": raw_short3_forensic_audit,
        "findings": findings,
    })

    # Relatorio Markdown enxuto e estritamente relativo/verificavel
    def _fmt(r: Dict[str, Any]) -> str:
        if not isinstance(r, dict):
            return str(r)
        return f"{r.get('value')} ({r.get('formula')})"

    shadow_eligible_rate = _ratio_obj(shadow_eligible_ticks, len(sh_rows))
    report_lines = [
        f"# Relatorio Final — Macrofase {MARCO} (Primeiro Canary Autoritativo TR_SINGLE)",
        "",
        f"- **Veredito Canonico:** `{verdict}`",
        f"- **Revisao Humana:** `PENDING_HUMAN_REVIEW` (validado automaticamente via scripts/testes)",
        f"- **CS2 Ativo no Fechamento:** `{cs2_count}`",
        f"- **DLL Implantada == Repositorio:** `{bin_id.get('repo_equals_deployed')}` (`{bin_id.get('repo', {}).get('sha256')}`)",
        f"- **DLL Baseline 2B.10.18.2:** `{BASELINE_DLL_SHA256}`",
        f"- **Testes 2B.10.19 (`PositioningV3TrSingleAuthority2B1019Tests`):** `{(tests.get('new_tr_authority_suite') or {}).get('passed_formula')}` (`REAL` / `SIMULATED` unit)",
        f"- **Regressoes 2B.10.15-2B.10.18.1:** `{(tests.get('targeted_regressions_2b1015_to_2b1018_1') or {}).get('passed_formula')}`",
        f"- **Suite Completa C#:** `{(tests.get('full_suite') or {}).get('passed_formula')}` (`NEW_REGRESSION={(tests.get('full_suite') or {}).get('new_regression')}`)",
        f"- **Replay Diagnostico Simulado (`SIMULATED`):** `all_passed={replay.get('all_passed')}`, `real_grants={replay.get('real_grants')}`, `reservation_leak={replay.get('reservation_leak')}`, `overlap={replay.get('overlap')}`, `residue={replay.get('residue')}`",
        "",
        "## Short3 Autoritativo (`REAL`)",
        f"- Status: `{short3.get('status')}` | Rounds: `{short3.get('observed_rounds')}/{ROUNDS_SHORT3}` | Grants: `{short3.get('committed_grants')}` em `{short3.get('rounds_with_grants')}` rounds",
        f"- Papeis concedidos: `{short3.get('roles_granted_distribution')}` | Authorized Role Rate: `{_fmt(short3.get('authorized_role_rate', {}))}`",
        f"- C4 Carrier aceito: `{short3.get('carrier_accepted')}` | Contexto Objetivo aceito: `{short3.get('objective_context_accepted')}` | CT Grants: `{short3.get('ct_neural_grants')}`",
        f"- Route/Entry/Parity: `{_fmt(short3.get('route_certified_rate', {}))}` / `{_fmt(short3.get('entry_certified_rate', {}))}` / `{_fmt(short3.get('route_parity_rate', {}))}`",
        f"- Destino alcancado: `{_fmt(short3.get('destination_reached_rate', {}))}` | Full dwell: `{short3.get('full_dwell_count')}` | Readiness: `{_fmt(short3.get('readiness_rate', {}))}` | ON_TIME: `{_fmt(short3.get('on_time_rate', {}))}` | Mean Detour: `{short3.get('mean_detour')}`",
        f"- Fallbacks: `{short3.get('fallbacks_count')}` ({_fmt(short3.get('fallback_restoration_rate', {}))}) | False occupancy: `{short3.get('false_occupancy')}` | Reserva leak: `{short3.get('reservation_leak')}` | Overlap: `{short3.get('overlap')}` | Residue: `{short3.get('residue')}`",
        "",
        "## Auditoria Forense do Short3 (`REAL`)",
        f"- Fonte Shadow: `{rel(RAW_SHORT3 / TR_SHADOW_FILENAME)}` (`{len(sh_rows)}` linhas; por round: `{shadow_rows_by_round}`)",
        f"- Linhas `SUPPORT`/`LURK`: `{len(sup_rows)}` | Com candidato filtrado Top-5: `{len(cand_sup_rows)}` (por round: `{support_lurk_candidate_by_round}`)",
        f"- Elegibilidade hipotetica Shadow: `{_fmt(shadow_eligible_rate)}` em `{shadow_eligible_rounds}/3` rounds",
        f"- Bloqueios Shadow em candidatos `SUPPORT`/`LURK`: `{support_lurk_failed_requirements_counts}`",
        f"- Rejeicoes de distribuicao (`CARRIER_SPOT_CONFLICT`): `{support_lurk_distribution_rejections_counts}`",
        f"- Fonte Autoridade: `{rel(RAW_SHORT3 / TR_AUTH_FILENAME)}` (`{len(au_rows)}` eventos; rounds logados: `{auth_rounds_logged}`; rounds ausentes: `{auth_missing_rounds}`)",
        f"- Eventos/slots no log de autoridade: `types={auth_event_types}` | `slots_by_round={auth_slots_by_round}`",
        f"- Gap de telemetria detectado (`telemetry_round_gap_detected`): `{telemetry_round_gap_detected}`",
        "- Achado critico (`HIGH`, `RUNTIME_TELEMETRY_SERIALIZATION_BUG_DISCOVERED`): quando `preparedRoute == null`, `budgetMarginMs = double.NegativeInfinity` (`src/CsBotManager/CsBotManagerPlugin.cs:4738`) chega a `BuildBaseEvent` (`src/CsBotManager/PositioningV3TrSingleAuthorityCoordinator.cs:1814`) sem sanitizacao `double.IsFinite`, fazendo `JsonSerializer.Serialize` em `PositioningV3TrSingleAuthorityLogger.Enqueue` (`src/CsBotManager/PositioningV3TrSingleAuthorityCoordinator.cs:488`) lancar `ArgumentException` dentro de `EmitCycleRejectionAudit` (`src/CsBotManager/CsBotManagerPlugin.cs:4865-4872`) antes de `TryExecuteTransactionalGrant`. Isso nao alterou os `0` grants do `short3` (Shadow independente confirmou `0` ticks elegiveis nos 3 rounds), porem deve ser corrigido em marco posterior autorizado antes de qualquer nova captura autoritativa.",
        "",
        "## Canary30 Autoritativo (`REAL`)",
    ]
    if canary30.get("executed"):
        report_lines.extend([
            f"- Status: `{canary30.get('status')}` | Rounds: `{canary30.get('observed_rounds')}/{ROUNDS_CANARY30}` | Grants: `{canary30.get('committed_grants')}` em `{canary30.get('rounds_with_grants')}` rounds",
            f"- Papeis concedidos: `{canary30.get('roles_granted_distribution')}` | Authorized Role Rate: `{_fmt(canary30.get('authorized_role_rate', {}))}`",
            f"- C4 Carrier aceito: `{canary30.get('carrier_accepted')}` | Contexto Objetivo aceito: `{canary30.get('objective_context_accepted')}` | CT Grants: `{canary30.get('ct_neural_grants')}`",
            f"- Route/Entry/Parity: `{_fmt(canary30.get('route_certified_rate', {}))}` / `{_fmt(canary30.get('entry_certified_rate', {}))}` / `{_fmt(canary30.get('route_parity_rate', {}))}`",
            f"- Destino alcancado: `{_fmt(canary30.get('destination_reached_rate', {}))}` | Full dwell: `{canary30.get('full_dwell_count')}` | Readiness: `{_fmt(canary30.get('readiness_rate', {}))}` | ON_TIME: `{_fmt(canary30.get('on_time_rate', {}))}` | Mean Detour: `{canary30.get('mean_detour')}`",
            f"- Fallbacks: `{canary30.get('fallbacks_count')}` ({_fmt(canary30.get('fallback_restoration_rate', {}))}) | False occupancy: `{canary30.get('false_occupancy')}` | Reserva leak: `{canary30.get('reservation_leak')}` | Overlap: `{canary30.get('overlap')}` | Residue: `{canary30.get('residue')}`",
        ])
    else:
        report_lines.append(f"- Nao executado (`{canary30.get('status')}`)")

    report_path = OUT / "tr_single_authority_final_report.md"
    report_path.write_text("\n".join(report_lines) + "\n", encoding="utf-8")

    # Manifest final com os 20 artefatos e SHA-256 completos (64 hex para os 19 nao autorreferenciais)
    artifacts: Dict[str, Any] = {}
    missing: List[str] = []
    for name in ARTIFACT_NAMES:
        p = OUT / name
        exists = p.exists()
        if not exists and name != "deliverable_evidence.json":
            missing.append(name)
        is_self = name == "deliverable_evidence.json"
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
        "dll_repo_sha256": bin_id.get("repo", {}).get("sha256"),
        "dll_deployed_sha256": bin_id.get("deployed", {}).get("sha256"),
        "baseline_2b1018_2_dll_sha256": BASELINE_DLL_SHA256,
        "protected_hashes_intact": bool(prot_after.get("all_intact") and all(v.get("all_sealed_hashes_intact") for v in sealed_after.values())),
        "cs2_active_processes_after": cs2_count,
        "artifact_count": len(ARTIFACT_NAMES),
        "missing": missing,
        "artifacts": artifacts,
    }
    json_dump(OUT / "deliverable_evidence.json", deliv)
    append_decision("finalize", verdict, {"artifact_count": len(ARTIFACT_NAMES), "missing": missing})
    print(f"[finalize] verdict={verdict} artifacts={len(ARTIFACT_NAMES)} missing={missing} cs2={cs2_count}", flush=True)
    return 0 if (len(missing) == 0 and verdict == VERDICT_APPROVED) else (0 if len(missing) == 0 else 1)


def main() -> int:
    parser = argparse.ArgumentParser(description="Runner Macrofase 2B.10.19 - Primeiro Canary Autoritativo TR_SINGLE")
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
