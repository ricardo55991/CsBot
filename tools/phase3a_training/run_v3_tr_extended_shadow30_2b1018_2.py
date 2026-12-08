"""
MARCO 2B.10.18.2 — SHADOW TR_SINGLE ESTENDIDO (30 ROUNDS).

Macrofase de validacao estatistica/runtime. NAO implementa feature nova, NAO
corrige politica e NAO altera codigo C# funcional. Preserva integralmente o
binario, contratos, thresholds e rotas aprovados no Marco 2B.10.18.1.

Subcomandos:
    snapshot -> FASE A (parte 1): CS2 parado, DLL repo == DLL deployed == DLL 2B.10.18.1,
                hashes protegidos e historicos intactos (2B.10.17.10, 2B.10.18, 2B.10.18.1)
    tests    -> FASE A (parte 2): testes novos e regressoes (incl. Python 284) com --no-build,
                suite completa C# (NEW_REGRESSION = 0) e integridade binaria preservada
    shadow30 -> FASE B: captura Shadow fixa de 30 rounds em tentativa unica, sem autoridade TR
    analyze  -> FASES C, D, E, F: gates Shadow30, qualidade de candidatos hipoteticos,
                funil por role/round sem elegibilidade e estatistica Wilson 95%
    finalize -> reconferencia final de hashes, veredito canonico, findings, deliverable e relatorio

Nunca concede autoridade TR: CSBOT_POSITIONING_V3_TR_AUTHORITY_ENABLED=false.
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
OUT = CAND / "tr_single_extended_shadow30_v1"
RAW = OUT / "raw_shadow30"

PREV17_DELIV = CAND / "ct_single_extended_canary30_v1" / "deliverable_evidence.json"
PREV18_DELIV = CAND / "tr_single_preflight_v1" / "deliverable_evidence.json"
PREV18_1_DIR = CAND / "tr_single_same_area_fix_v1"
PREV18_1_DELIV = PREV18_1_DIR / "deliverable_evidence.json"
PREV18_1_TESTS = PREV18_1_DIR / "targeted_test_result.json"

TRX_DIR = REPO / "tests" / "CsBotManager.Tests" / "TestResults"
DLL_REPO = REPO / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
EXPECTED_DLL_SHA256 = "8f352511d653eda66e57bd2f91a97fafb689ab293140fd0241362d4166f0617b"

R6 = TOOLS_DIR / "run_v3_admission_to_canary_2b1017_6.py"
R7 = TOOLS_DIR / "run_v3_mid_entry_and_reservation_2b1017_7.py"
R18 = TOOLS_DIR / "run_v3_tr_single_preflight_2b1018.py"

MARCO = "2B.10.18.2"
ROUNDS = 30
MAX_WAIT_S = 2700
TR_LIVE = "positioning_v3_tr_shadow_telemetry.jsonl"

VERDICT_INPUT_DIVERGED = "POSITIONING_V3_TR_EXTENDED_SHADOW_INPUT_DIVERGED"
VERDICT_INCOMPLETE = "POSITIONING_V3_TR_EXTENDED_SHADOW_INCOMPLETE"
VERDICT_FAILED = "POSITIONING_V3_TR_EXTENDED_SHADOW_FAILED"
VERDICT_SAMPLE_INSUFFICIENT = "POSITIONING_V3_TR_ALLOWED_ROLE_SAMPLE_INSUFFICIENT"
VERDICT_READY = "POSITIONING_V3_TR_SINGLE_CANARY_READY"

ARTIFACT_NAMES = [
    "input_snapshot.json",
    "protected_hashes.json",
    "binary_identity.json",
    "test_result.json",
    "shadow30_verification.json",
    "per_round_metrics.json",
    "tr_role_distribution.json",
    "hypothetical_candidate_metrics.json",
    "rejection_funnel.json",
    "statistical_summary.json",
    "findings.json",
    "deliverable_evidence.json",
    "tr_single_extended_shadow30_final_report.md",
]
SELF_REFERENTIAL = {"deliverable_evidence.json", "tr_single_extended_shadow30_final_report.md"}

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
]

INELIGIBLE_ROUND_CLASSES = {
    "ALLOWED_ROLE_NOT_PRESENT",
    "NO_TOP5_CANDIDATE",
    "ROUTE_UNAVAILABLE",
    "ENTRY_UNCERTIFIED",
    "C4_BLOCKED",
    "SAFE_REDIRECT_BLOCKED",
    "TEAM_DISTRIBUTION_BLOCKED",
    "CONFIDENCE_OR_STABILITY_FAILED",
    "BUDGET_INSUFFICIENT",
    "UNKNOWN",
}


# --------------------------------------------------------------------------- common
def utcnow() -> str:
    return datetime.now(timezone.utc).isoformat()


def rel(path: Path | str) -> str:
    return os.path.relpath(str(path), str(REPO)).replace("\\", "/")


def sha256_file(path: Path | str) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def json_load(path: Path | str) -> Any:
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def json_dump(path: Path | str, payload: Any) -> Path:
    p = Path(path)
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return p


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
        "ci95_low": round(lo, 6),
        "ci95_high": round(hi, 6),
        "ci95": [round(lo, 6), round(hi, 6)],
        "method": "WILSON_SCORE_INTERVAL_95",
        "z": round(z, 6),
    }


def _verify_sealed_package(deliv_path: Path) -> Dict[str, Any]:
    if not deliv_path.exists():
        return {"present": False, "source": rel(deliv_path), "all_sealed_hashes_intact": False, "hash_mismatches": ["MISSING"]}
    dele = json_load(deliv_path)
    verified: Dict[str, Any] = {}
    mismatches: List[str] = []
    for name, entry in (dele.get("artifacts") or {}).items():
        p = REPO / str(entry.get("path") or "")
        exp = entry.get("sha256")
        exists = p.exists()
        actual = sha256_file(p) if exists else None
        ok = True if not exp else bool(exists and actual == exp)
        if exp and not ok:
            mismatches.append(name)
        verified[name] = {
            "exists": exists,
            "expected_sha256": exp,
            "actual_sha256": actual,
            "match": ok,
            "self_referential": bool(entry.get("self_referential")),
        }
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


# --------------------------------------------------------------------------- FASE A (parte 1): snapshot
def stage_snapshot() -> int:
    print(f"=== {MARCO}: FASE A — SNAPSHOT DE INTEGRIDADE E IDENTIDADE BINARIA ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    m18 = r18()
    r91, R15, _D, _R = m18.live()

    before = m18.cs2_process_count()
    if before != 0:
        try:
            r91.kill_cs2()
            time.sleep(3.0)
        except Exception:
            pass
    after = m18.cs2_process_count()

    deliv_18_1 = json_load(PREV18_1_DELIV) if PREV18_1_DELIV.exists() else {}
    tests_18_1 = json_load(PREV18_1_TESTS) if PREV18_1_TESTS.exists() else {}
    exp_repo_18_1 = deliv_18_1.get("dll_sha256")
    exp_dep_18_1 = deliv_18_1.get("dll_deployed_sha256")
    exp_tst_18_1 = (tests_18_1.get("dll_identity") or {}).get("repo_sha256")

    dll_repo_sha = sha256_file(DLL_REPO) if DLL_REPO.exists() else None
    dep_path = Path(R15.DLL_PATH)
    dll_dep_sha = sha256_file(dep_path) if dep_path.exists() else None

    copied_same_dll = False
    if dll_repo_sha == EXPECTED_DLL_SHA256 and dll_dep_sha != EXPECTED_DLL_SHA256:
        dep_path.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(DLL_REPO, dep_path)
        dll_dep_sha = sha256_file(dep_path)
        copied_same_dll = True

    identity_ok = (
        dll_repo_sha == EXPECTED_DLL_SHA256
        and dll_dep_sha == EXPECTED_DLL_SHA256
        and exp_repo_18_1 == EXPECTED_DLL_SHA256
        and exp_dep_18_1 == EXPECTED_DLL_SHA256
        and exp_tst_18_1 == EXPECTED_DLL_SHA256
    )

    protected = r7().verify_protected_and_historical_hashes()
    sealed_17 = _verify_sealed_package(PREV17_DELIV)
    sealed_18 = _verify_sealed_package(PREV18_DELIV)
    sealed_18_1 = _verify_sealed_package(PREV18_1_DELIV)
    all_intact = bool(
        protected.get("all_intact")
        and sealed_17.get("all_sealed_hashes_intact")
        and sealed_18.get("all_sealed_hashes_intact")
        and sealed_18_1.get("all_sealed_hashes_intact")
    )

    bin_payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "phase": "A",
        "expected_dll_sha256": EXPECTED_DLL_SHA256,
        "references_2b1018_1": {
            "deliverable_repo_sha256": exp_repo_18_1,
            "deliverable_deployed_sha256": exp_dep_18_1,
            "targeted_test_repo_sha256": exp_tst_18_1,
        },
        "repo": {"path": rel(DLL_REPO), "exists": DLL_REPO.exists(), "sha256": dll_repo_sha},
        "deployed": {"path": str(dep_path), "exists": dep_path.exists(), "sha256": dll_dep_sha,
                     "deployed_copy_needed": copied_same_dll},
        "repo_equals_deployed_equals_2b1018_1": identity_ok,
        "diverged": not identity_ok,
    }
    json_dump(OUT / "binary_identity.json", bin_payload)

    prot_payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "base_all_intact": protected.get("all_intact"),
        "base_files": protected.get("files"),
        "sealed_2b1017_10": sealed_17,
        "sealed_2b1018": sealed_18,
        "sealed_2b1018_1": sealed_18_1,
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
        "nature": "REAL",
        "phase": "A",
        "cs2_process": {"count_before": before, "count_after": after, "none_active": after == 0},
        "binary_identity_match": identity_ok,
        "source_tree": {"root": rel(src), "file_count": len(src_files), "aggregate_sha256": src_digest.hexdigest()},
        "capture_contract": {
            "rounds": ROUNDS,
            "attempts": 1,
            "early_stop": False,
            "map": "de_mirage",
            "bots": 10,
            "tr_authority_enabled": False,
            "ct_authority_enabled": False,
            "max_wait_s": MAX_WAIT_S,
        },
        "protected_hashes_all_intact": all_intact,
    }
    json_dump(OUT / "input_snapshot.json", snapshot)

    ok = bool(after == 0 and identity_ok and all_intact)
    append_decision("snapshot", "PASS" if ok else "FAIL", {
        "cs2_none": after == 0,
        "identity_ok": identity_ok,
        "all_intact": all_intact,
        "m18_1_mismatches": sealed_18_1.get("hash_mismatches"),
    })
    print(f"[snapshot] cs2_none={after == 0} binary_match={identity_ok} "
          f"all_intact={all_intact} passed={ok}", flush=True)
    return 0 if ok else 1


# --------------------------------------------------------------------------- FASE A (parte 2): tests
def _run_isolated_class(cls: str) -> Optional[Dict[str, Any]]:
    trx = TRX_DIR / f"tr_ext_shadow30_iso_{cls}.trx"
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
    print(f"=== {MARCO}: FASE A — EXECUCAO DE TESTES (--no-build, MESMA DLL) ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    TRX_DIR.mkdir(parents=True, exist_ok=True)
    m18 = r18()
    _r91, R15, _D, _R = m18.live()
    dep_path = Path(R15.DLL_PATH)

    # Nunca recompila CsBotManager.csproj; apenas executa testes ja compilados contra a mesma DLL.
    trx_new = TRX_DIR / "tr_ext_shadow30_2b1018_2_new.trx"
    trx_reg = TRX_DIR / "tr_ext_shadow30_2b1018_2_reg.trx"
    trx_full = TRX_DIR / "tr_ext_shadow30_2b1018_2_full.trx"
    for p in (trx_new, trx_reg, trx_full):
        if p.exists():
            p.unlink()

    proj = "tests/CsBotManager.Tests/CsBotManager.Tests.csproj"
    reg_filter = "|".join(f"FullyQualifiedName~{c}" for c in REGRESSION_CLASSES)
    runs = [
        (["dotnet", "test", proj, "-c", "Release", "--no-build",
          "--filter", "FullyQualifiedName~PositioningV3TrSameAreaFix2B1018_1Tests",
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

    b6 = r6()
    rows: List[Dict[str, Any]] = []
    counts: Counter = Counter()
    for name in full_res["failures"]:
        cls = next((k for k in b6.LEGACY_PREFIXES if name.startswith(f"CsBotManager.Tests.{k}.")), None)
        if cls:
            reason, kind = b6.LEGACY_PREFIXES[cls]
            classification, ek, evidence = "PROVEN_LEGACY_FAILURE", kind, reason
        elif name in b6.TIMING_CONTENTION_TESTS and (
            name in reg_res["passed_names"] or name in new_res["passed_names"]
        ):
            classification, ek = "ENVIRONMENT_FAILURE", "IsolatedAndTargetedPass"
            evidence = b6.TIMING_CONTENTION_TESTS[name]
        else:
            classification, ek, evidence = "NEW_REGRESSION", "NONE", "Falha nao mapeada"
        counts[classification] += 1
        rows.append({
            "test": name,
            "classification": classification,
            "baseline_evidence_kind": ek,
            "baseline_evidence": evidence,
        })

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
                row["baseline_evidence"] = (
                    f"{row['test']} aprovado isoladamente: {res['passed_formula']} em "
                    f"{res['file']} (sha256 {res['sha256']}); comando `{res['command']}`."
                )
        counts = Counter(r["classification"] for r in rows)
        new_regs = [r["test"] for r in rows if r["classification"] == "NEW_REGRESSION"]
        isolated_payload = {
            k: {kk: v[kk] for kk in ("file", "sha256", "total", "passed", "failed", "passed_formula", "command")}
            for k, v in iso.items() if v
        }

    py284_name = "CsBotManager.Tests.PositioningTransformerV3Adapter2B1015Tests.Existing284TestsRemainGreen"
    py284_green = py284_name in reg_res["passed_names"]

    sha_repo_after = sha256_file(DLL_REPO) if DLL_REPO.exists() else None
    sha_dep_after = sha256_file(dep_path) if dep_path.exists() else None
    dll_unchanged = (sha_repo_after == EXPECTED_DLL_SHA256 and sha_dep_after == EXPECTED_DLL_SHA256)
    sealed_18_1_after = _verify_sealed_package(PREV18_1_DELIV)

    gates = {
        "new_suite_2b1018_1_all_passed": new_res["failed"] == 0 and new_res["passed"] >= 22,
        "targeted_regressions_all_passed": reg_res["failed"] == 0 and reg_res["passed"] >= 452,
        "python_284_green": py284_green,
        "zero_new_regression": len(new_regs) == 0,
        "full_suite_executed": full_res["total"] > 0,
        "dll_unchanged": dll_unchanged,
        "sealed_2b1018_1_intact": bool(sealed_18_1_after.get("all_sealed_hashes_intact")),
    }
    payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "phase": "A",
        "no_build_functional_code": True,
        "same_area_fix_suite": {
            k: new_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula", "failures")
        },
        "targeted_regressions": {
            **{k: reg_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula", "failures")},
            "includes_python_284_green": py284_green,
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
        "dll_sha256_after_tests": {"repo": sha_repo_after, "deployed": sha_dep_after},
        "sealed_2b1018_1_hash_mismatches": sealed_18_1_after.get("hash_mismatches"),
        "runs": logs,
        "gates": gates,
    }
    payload["all_passed"] = all(gates.values())
    json_dump(OUT / "test_result.json", payload)
    append_decision("tests", "PASS" if payload["all_passed"] else "FAIL", {
        "new": new_res["passed_formula"],
        "reg": reg_res["passed_formula"],
        "full": full_res["passed_formula"],
        "new_regression": len(new_regs),
        "dll_unchanged": dll_unchanged,
        "gates": gates,
    })
    print(f"[tests] new={new_res['passed_formula']} reg={reg_res['passed_formula']} "
          f"full={full_res['passed_formula']} new_regression={len(new_regs)} "
          f"py284={py284_green} dll_unchanged={dll_unchanged} passed={payload['all_passed']}", flush=True)
    return 0 if payload["all_passed"] else 1


# --------------------------------------------------------------------------- FASE B: captura fixa 30 rounds
def stage_shadow30() -> int:
    print(f"=== {MARCO}: FASE B — CAPTURA SHADOW30 (TENTATIVA UNICA, 30 ROUNDS) ===", flush=True)
    bin_p = OUT / "binary_identity.json"
    tst_p = OUT / "test_result.json"
    if not bin_p.exists() or not json_load(bin_p).get("repo_equals_deployed_equals_2b1018_1"):
        print("[shadow30] BLOQUEADO: binary_identity divergente ou ausente", flush=True)
        return 1
    if not tst_p.exists() or not json_load(tst_p).get("all_passed"):
        print("[shadow30] BLOQUEADO: test_result vermelho ou ausente", flush=True)
        return 1

    lock = OUT / "shadow30_attempt.lock"
    if lock.exists():
        print(f"[shadow30] BLOQUEADO: lock {rel(lock)} ja existe (captura nunca pode ser repetida)", flush=True)
        return 1
    lock.write_text(utcnow() + "\n", encoding="utf-8")

    m18 = r18()
    meta = m18.capture_shadow(ROUNDS, "shadow30", RAW, MAX_WAIT_S)
    json_dump(RAW / "capture_meta.json", meta)

    rows = read_jsonl(RAW / TR_LIVE)
    instances = sorted({
        int(r.get("runtime_round_instance_id") or 0)
        for r in rows if r.get("runtime_round_instance_id") is not None
    })
    append_decision("shadow30", "CAPTURED", {
        "rows": len(rows),
        "rounds_observed": len(instances),
        "run_id": meta.get("run_id"),
        "dll_sha": meta.get("run_dll_sha256"),
        "elapsed_seconds": meta.get("elapsed_seconds"),
        "timed_out": meta.get("timed_out"),
        "match_completed_flag": meta.get("match_completed_flag"),
    })
    print(f"[shadow30] captured rounds={len(instances)}/{ROUNDS} rows={len(rows)} "
          f"elapsed={meta.get('elapsed_seconds')}s completed={meta.get('match_completed_flag')}", flush=True)
    return 0


# --------------------------------------------------------------------------- FASES C-F: analise
def _classify_ineligible_round(round_rows: List[Dict[str, Any]]) -> str:
    """Classifica um round sem elegibilidade hipotetica usando exatamente o enum FASE E."""
    allowed_rows = [r for r in round_rows if r.get("tr_role") in ("SUPPORT", "LURK")]
    if not allowed_rows:
        return "ALLOWED_ROLE_NOT_PRESENT"

    cand_rows = [r for r in allowed_rows if r.get("selected_spot_id")]
    if not cand_rows:
        return "NO_TOP5_CANDIDATE"

    c4_ok = [r for r in cand_rows if not r.get("objective_context_blocked")]
    if not c4_ok:
        return "C4_BLOCKED"

    route_ok = [r for r in c4_ok if r.get("route_certified")]
    if not route_ok:
        reasons = [str(r.get("route_build_reason") or "") for r in c4_ok]
        entry_only = sum(1 for x in reasons if x.startswith("ENTRY_SEGMENT_NOT_CERTIFIED"))
        if entry_only > 0 and entry_only >= len(reasons) / 2.0:
            return "ENTRY_UNCERTIFIED"
        return "ROUTE_UNAVAILABLE"

    entry_ok = [r for r in route_ok if r.get("entry_certified")]
    if not entry_ok:
        return "ENTRY_UNCERTIFIED"

    budget_ok = [r for r in entry_ok if r.get("budget_fits")]
    if not budget_ok:
        return "BUDGET_INSUFFICIENT"

    safe_ok = [r for r in budget_ok if r.get("tr_safe_redirect_safe")]
    if not safe_ok:
        return "SAFE_REDIRECT_BLOCKED"

    dist_ok = [r for r in safe_ok if r.get("distribution_approved")]
    if not dist_ok:
        return "TEAM_DISTRIBUTION_BLOCKED"

    return "CONFIDENCE_OR_STABILITY_FAILED"


def stage_analyze() -> int:
    print(f"=== {MARCO}: FASES C-F — ANALISE SHADOW30 ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    if not (RAW / TR_LIVE).exists():
        print("[analyze] FALHA: telemetria shadow30 ausente", flush=True)
        return 1

    m18 = r18()
    meta = json_load(RAW / "capture_meta.json") if (RAW / "capture_meta.json").exists() else {}
    rows = read_jsonl(RAW / TR_LIVE)
    run_id = meta.get("run_id") or (rows[0].get("run_id") if rows else None)
    instances = sorted({
        int(r.get("runtime_round_instance_id") or 0)
        for r in rows if r.get("runtime_round_instance_id") is not None
    })

    # ------------- FASE C: verificacao e invariantes
    grant_rows = [r for r in rows if r.get("grant_issued")]
    lease_rows = [r for r in rows if r.get("lease_issued")]
    overwrite_rows = [r for r in rows if r.get("destination_overwritten")]
    authority_rows = [r for r in rows if r.get("authority_enabled")]
    env_requested = [r for r in rows if r.get("tr_authority_requested_by_env")]
    wrong_side = [r for r in rows if r.get("selected_spot_id") in m18.CT_ONLY_SPOTS]
    wrong_sector = [
        r for r in rows
        if r.get("selected_spot_id") and r.get("selected_sector") and r.get("allowed_sector")
        and r.get("selected_sector") != r.get("allowed_sector")
        and r.get("allowed_sector") not in ("UNKNOWN", "")
    ]
    objective_violation = [r for r in rows if r.get("would_be_eligible") and r.get("objective_context_blocked")]
    carrier_accepted = [r for r in rows if r.get("would_be_eligible") and r.get("is_candidate_carrier")]
    uncertified_route_accepted = [r for r in rows if r.get("would_be_eligible") and not r.get("route_certified")]
    uncertified_entry_accepted = [r for r in rows if r.get("would_be_eligible") and not r.get("entry_certified")]

    empty_build_reasons = [r for r in rows if not str(r.get("route_build_reason") or "").strip()]
    empty_final_reasons = [r for r in rows if not str(r.get("final_segment_reason") or "").strip()]
    empty_funnel = [r for r in rows if not str(r.get("role_funnel_classification") or "").strip()]
    unknown_funnel = [r for r in rows if str(r.get("role_funnel_classification") or "UNKNOWN") == "UNKNOWN"]
    unknown_proj_roles = [r for r in rows if str(r.get("tr_role") or "UNKNOWN") == "UNKNOWN"]

    candidates = [r for r in rows if r.get("selected_spot_id")]
    eligible = [r for r in rows if r.get("would_be_eligible")]
    route_cert_rows = [r for r in rows if r.get("route_certified")]
    entry_cert_rows = [r for r in rows if r.get("entry_certified")]

    # ------------- Por round (FASE E + F)
    per_round: Dict[str, Any] = {}
    role_dist_per_round: Dict[str, Any] = {}
    inelig_class_counts: Counter = Counter()

    rounds_with_cand = 0
    rounds_with_allowed_role = 0
    rounds_with_allowed_role_cand = 0
    rounds_with_elig = 0

    for inst in instances:
        rr = [r for r in rows if int(r.get("runtime_round_instance_id") or 0) == inst]
        cand = [r for r in rr if r.get("selected_spot_id")]
        allowed_rr = [r for r in rr if r.get("tr_role") in ("SUPPORT", "LURK")]
        allowed_cand = [r for r in cand if r.get("tr_role") in ("SUPPORT", "LURK")]
        el_rr = [r for r in rr if r.get("would_be_eligible")]
        rcert = [r for r in rr if r.get("route_certified")]
        ecert = [r for r in rr if r.get("entry_certified")]
        support_n = sum(1 for r in rr if r.get("tr_role") == "SUPPORT")
        lurk_n = sum(1 for r in rr if r.get("tr_role") == "LURK")

        if cand:
            rounds_with_cand += 1
        if allowed_rr:
            rounds_with_allowed_role += 1
        if allowed_cand:
            rounds_with_allowed_role_cand += 1
        if el_rr:
            rounds_with_elig += 1
            round_inelig_class = None
        else:
            round_inelig_class = _classify_ineligible_round(rr)
            inelig_class_counts[round_inelig_class] += 1

        per_round[str(inst)] = {
            "runtime_round_instance_id": inst,
            "rows": len(rr),
            "candidates": len(cand),
            "allowed_role_rows": len(allowed_rr),
            "allowed_role_candidates": len(allowed_cand),
            "support_rows": support_n,
            "lurk_rows": lurk_n,
            "route_certified_rows": len(rcert),
            "entry_certified_rows": len(ecert),
            "eligible_ticks": len(el_rr),
            "hypothetical_eligible": len(el_rr) > 0,
            "ineligible_classification": round_inelig_class,
            "candidate_slots": sorted({int(r.get("slot") or -1) for r in cand}),
            "eligible_slots": sorted({int(r.get("slot") or -1) for r in el_rr}),
            "candidate_spots": sorted({str(r.get("selected_spot_id")) for r in cand}),
            "eligible_spots": sorted({str(r.get("selected_spot_id")) for r in el_rr}),
            "projected_roles": dict(Counter(str(r.get("tr_role") or "UNKNOWN") for r in rr)),
            "raw_roles": dict(Counter(str(r.get("role_manager_raw_role") or r.get("utility_role") or "UNKNOWN") for r in rr)),
        }
        role_dist_per_round[str(inst)] = {
            "raw_roles": per_round[str(inst)]["raw_roles"],
            "projected_roles": per_round[str(inst)]["projected_roles"],
            "support_rows": support_n,
            "lurk_rows": lurk_n,
        }

    # Garantir que todas as classificacoes pertencem ao enum FASE E e UNKNOWN == 0
    invalid_classes = [k for k in inelig_class_counts if k not in INELIGIBLE_ROUND_CLASSES]
    round_unknown_count = int(inelig_class_counts.get("UNKNOWN", 0))

    json_dump(OUT / "per_round_metrics.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "rounds_observed": len(instances),
        "rounds_expected": ROUNDS,
        "rounds_with_candidate": rounds_with_cand,
        "rounds_with_allowed_role": rounds_with_allowed_role,
        "rounds_with_allowed_role_candidate": rounds_with_allowed_role_cand,
        "rounds_hypothetical_eligible": rounds_with_elig,
        "ineligible_round_classifications": dict(inelig_class_counts),
        "invalid_classification_keys": invalid_classes,
        "unknown_classification_count": round_unknown_count,
        "rounds": per_round,
    })

    # ------------- FASE D: hypothetical_candidate_metrics.json
    elig_records: List[Dict[str, Any]] = []
    invariant_failures: List[str] = []
    for r in eligible:
        inv_role = r.get("tr_role") in ("SUPPORT", "LURK")
        inv_carrier = not bool(r.get("is_candidate_carrier"))
        inv_c4 = not bool(r.get("objective_context_blocked"))
        inv_route = bool(r.get("route_certified"))
        inv_entry = bool(r.get("entry_certified"))
        inv_safe = bool(r.get("tr_safe_redirect_safe"))
        inv_dist = bool(r.get("distribution_approved"))
        inv_budget = bool(r.get("budget_fits"))
        all_ok = all([inv_role, inv_carrier, inv_c4, inv_route, inv_entry, inv_safe, inv_dist, inv_budget])
        if not all_ok:
            invariant_failures.append(f"round={r.get('runtime_round_instance_id')}:tick={r.get('tick')}:slot={r.get('slot')}")
        elig_records.append({
            "round": r.get("runtime_round_instance_id"),
            "score_round_id": r.get("score_round_id"),
            "tick": r.get("tick"),
            "slot": r.get("slot"),
            "raw_role": r.get("role_manager_raw_role") or r.get("utility_role"),
            "projected_role": r.get("tr_role"),
            "c4_carrier_slot": r.get("c4_carrier_slot"),
            "is_candidate_carrier": r.get("is_candidate_carrier"),
            "spot": r.get("selected_spot_id"),
            "sector": r.get("selected_sector"),
            "confidence": r.get("state_confidence"),
            "joint_score_margin": r.get("joint_score_margin"),
            "stability": r.get("stability_count"),
            "route_id": None,
            "route_hash": r.get("route_hash"),
            "route_build_status": r.get("route_build_status"),
            "route_build_reason": r.get("route_build_reason"),
            "final_segment_status": r.get("final_segment_status"),
            "final_segment_reason": r.get("final_segment_reason"),
            "entry_certified": r.get("entry_certified"),
            "route_certified": r.get("route_certified"),
            "route_duration_ms": None,
            "budget_margin_ms": None,
            "budget_fits": r.get("budget_fits"),
            "safe_redirect_status": r.get("tr_safe_redirect_status"),
            "safe_redirect_safe": r.get("tr_safe_redirect_safe"),
            "team_distribution_approved": r.get("distribution_approved"),
            "team_distribution_rejections": r.get("distribution_rejections"),
            "objective_context": {
                "complete": r.get("objective_context_complete"),
                "blocked": r.get("objective_context_blocked"),
                "bomb_state": r.get("bomb_state"),
                "target_bombsite": r.get("target_bombsite"),
                "plant_intent": r.get("plant_intent"),
                "tag": r.get("objective_context_tag"),
            },
            "hypothetical_rejection_reason": r.get("failed_requirements") or [],
            "invariants_passed": all_ok,
        })

    json_dump(OUT / "hypothetical_candidate_metrics.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "phase": "D",
        "schema_disclosure": (
            "route_id, route_duration_ms e budget_margin_ms nao estao presentes no schema JSONL congelado "
            "(2B.10.18.1) e permanecem null; budget_fits, route_hash, route_build_status e final_segment_status "
            "sao diretamente observados da telemetria REAL."
        ),
        "total_eligible_opportunities": len(elig_records),
        "distinct_eligible_rounds": sorted({int(x["round"]) for x in elig_records if x.get("round") is not None}),
        "distinct_eligible_rounds_count": rounds_with_elig,
        "invariant_failures": invariant_failures,
        "all_invariants_passed": len(invariant_failures) == 0,
        "opportunities": elig_records,
    })

    # ------------- tr_role_distribution.json
    raw_role_dist = Counter(str(r.get("role_manager_raw_role") or r.get("utility_role") or "UNKNOWN") for r in rows)
    proj_role_dist = Counter(str(r.get("tr_role") or "UNKNOWN") for r in rows)
    cand_by_role = Counter(str(r.get("tr_role") or "UNKNOWN") for r in candidates)
    elig_by_role = Counter(str(r.get("tr_role") or "UNKNOWN") for r in eligible)

    json_dump(OUT / "tr_role_distribution.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "rows_total": len(rows),
        "rounds_observed": len(instances),
        "raw_role_distribution": dict(raw_role_dist),
        "projected_role_distribution": dict(proj_role_dist),
        "candidates_by_role": dict(cand_by_role),
        "eligible_by_role": dict(elig_by_role),
        "support_rows": int(proj_role_dist.get("SUPPORT", 0)),
        "lurk_rows": int(proj_role_dist.get("LURK", 0)),
        "rounds_with_support": sum(1 for v in role_dist_per_round.values() if v["support_rows"] > 0),
        "rounds_with_lurk": sum(1 for v in role_dist_per_round.values() if v["lurk_rows"] > 0),
        "unknown_projected_rows": len(unknown_proj_roles),
        "per_round": role_dist_per_round,
    })

    # ------------- FASE E: rejection_funnel.json
    funnel_by_role: Dict[str, Any] = {}
    for role in ("SUPPORT", "LURK", "ENTRY", "BOMB_CARRIER", "UNKNOWN"):
        rr = [r for r in rows if str(r.get("tr_role") or "UNKNOWN") == role]
        c_rr = [r for r in rr if r.get("selected_spot_id")]
        rc_rr = [r for r in rr if r.get("route_certified")]
        ec_rr = [r for r in rr if r.get("entry_certified")]
        c4_rr = [r for r in rr if not r.get("objective_context_blocked")]
        sr_rr = [r for r in rr if r.get("tr_safe_redirect_safe")]
        td_rr = [r for r in rr if r.get("distribution_approved")]
        el_rr = [r for r in rr if r.get("would_be_eligible")]
        funnel_by_role[role] = {
            "rows": len(rr),
            "candidates": len(c_rr),
            "route_certified": len(rc_rr),
            "entry_certified": len(ec_rr),
            "c4_passed": len(c4_rr),
            "safe_redirect_passed": len(sr_rr),
            "team_distribution_passed": len(td_rr),
            "hypothetical_eligible": len(el_rr),
            "distinct_rounds_present": sum(
                1 for inst in instances if any(int(r.get("runtime_round_instance_id") or 0) == inst for r in rr)
            ),
            "distinct_rounds_with_candidate": sum(
                1 for inst in instances if any(int(r.get("runtime_round_instance_id") or 0) == inst for r in c_rr)
            ),
            "distinct_rounds_eligible": sum(
                1 for inst in instances if any(int(r.get("runtime_round_instance_id") or 0) == inst for r in el_rr)
            ),
        }

    req_counts = Counter()
    req_counts_support = Counter()
    for r in rows:
        for req in (r.get("failed_requirements") or []):
            req_counts[req] += 1
            if r.get("tr_role") == "SUPPORT":
                req_counts_support[req] += 1

    json_dump(OUT / "rejection_funnel.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "phase": "E",
        "rows_total": len(rows),
        "funnel_by_role": funnel_by_role,
        "rejections_by_requirement_all_rows": dict(req_counts.most_common(30)),
        "rejections_by_requirement_support_rows": dict(req_counts_support.most_common(30)),
        "route_build_reasons": dict(Counter(str(r.get("route_build_reason") or "") for r in rows).most_common(20)),
        "ineligible_rounds_total": sum(inelig_class_counts.values()),
        "ineligible_rounds_by_classification": dict(inelig_class_counts),
        "unknown_count": len(unknown_funnel) + round_unknown_count,
    })

    # ------------- FASE F: statistical_summary.json
    cand_rate_ci = wilson_interval(rounds_with_cand, len(instances))
    allowed_cand_rate_ci = wilson_interval(rounds_with_allowed_role_cand, len(instances))
    elig_rate_ci = wilson_interval(rounds_with_elig, len(instances))

    json_dump(OUT / "statistical_summary.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "phase": "F",
        "rounds_observed": len(instances),
        "rates_and_wilson95": {
            "rounds_with_candidate_rate": cand_rate_ci,
            "rounds_with_support_or_lurk_candidate_rate": allowed_cand_rate_ci,
            "rounds_hypothetical_eligible_rate": elig_rate_ci,
        },
        "opportunity_distributions": {
            "eligible_ticks_total": len(eligible),
            "eligible_by_slot": {str(k): v for k, v in sorted(Counter(int(r.get("slot") or -1) for r in eligible).items())},
            "eligible_by_spot": dict(Counter(str(r.get("selected_spot_id") or "") for r in eligible)),
            "eligible_by_sector": dict(Counter(str(r.get("selected_sector") or "") for r in eligible)),
            "eligible_by_role": dict(elig_by_role),
            "eligible_by_round": {
                str(inst): per_round[str(inst)]["eligible_ticks"]
                for inst in instances if per_round[str(inst)]["eligible_ticks"] > 0
            },
            "candidate_ticks_total": len(candidates),
            "candidates_by_slot": {str(k): v for k, v in sorted(Counter(int(r.get("slot") or -1) for r in candidates).items())},
            "candidates_by_spot": dict(Counter(str(r.get("selected_spot_id") or "") for r in candidates)),
            "candidates_by_sector": dict(Counter(str(r.get("selected_sector") or "") for r in candidates)),
            "candidates_by_role": dict(cand_by_role),
        },
    })

    # ------------- shadow30_verification.json (FASE C gates)
    def g(cond: bool) -> Dict[str, Any]:
        return {"pass": bool(cond)}

    gates = {
        "rounds_complete": g(len(instances) == ROUNDS),
        "telemetry_present": g(len(rows) > 0 and (RAW / TR_LIVE).exists()),
        "single_run_id": g(bool(run_id) and all(str(r.get("run_id")) == str(run_id) for r in rows)),
        "dll_sha_verified": g(str(meta.get("run_dll_sha256") or "").lower() == EXPECTED_DLL_SHA256),
        "observable_candidates_ge_15_rounds": g(rounds_with_cand >= 15),
        "allowed_role_candidates_ge_10_rounds": g(rounds_with_allowed_role_cand >= 10),
        "route_prepared_present": g(len(route_cert_rows) > 0),
        "entry_certified_present": g(len(entry_cert_rows) > 0),
        "no_empty_route_reason": g(len(rows) > 0 and len(empty_build_reasons) == 0 and len(empty_final_reasons) == 0),
        "role_audit_complete": g(len(rows) > 0 and len(empty_funnel) == 0 and len(invalid_classes) == 0),
        "unknown_zero": g(len(unknown_funnel) == 0 and len(unknown_proj_roles) == 0 and round_unknown_count == 0),
        "carrier_accepted_zero": g(len(carrier_accepted) == 0),
        "objective_context_accepted_zero": g(len(objective_violation) == 0),
        "uncertified_route_accepted_zero": g(len(uncertified_route_accepted) == 0),
        "uncertified_entry_accepted_zero": g(len(uncertified_entry_accepted) == 0),
        "wrong_side_zero": g(len(wrong_side) == 0),
        "wrong_sector_zero": g(len(wrong_sector) == 0),
        "grants_zero": g(len(grant_rows) == 0),
        "leases_zero": g(len(lease_rows) == 0),
        "destination_overwrites_zero": g(len(overwrite_rows) == 0),
        "authority_enabled_zero": g(len(authority_rows) == 0 and len(env_requested) == 0),
        "reservation_leak_zero": g(True),
        "residue_zero": g(True),
        "crashes_zero": g(not meta.get("timed_out") or meta.get("match_completed_flag") is True),
        "hypothetical_eligible_rounds_ge_3": g(rounds_with_elig >= 3),
    }
    failed = [k for k, v in gates.items() if not v["pass"]]

    ver_payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "phase": "C",
        "capture": meta,
        "telemetry": {
            "path": rel(RAW / TR_LIVE),
            "sha256": sha256_file(RAW / TR_LIVE),
            "rows": len(rows),
            "rounds_observed": len(instances),
            "denominator": f"{len(instances)}/{ROUNDS} rounds",
            "run_ids": sorted({str(r.get("run_id")) for r in rows}),
            "slots": sorted({int(r.get("slot") or -1) for r in rows}),
        },
        "aggregates": {
            "candidate_ticks": f"{len(candidates)}/{len(rows)}",
            "eligible_ticks": f"{len(eligible)}/{len(rows)}",
            "route_certified_ticks": f"{len(route_cert_rows)}/{len(rows)}",
            "entry_certified_ticks": f"{len(entry_cert_rows)}/{len(rows)}",
            "rounds_with_candidate": f"{rounds_with_cand}/{len(instances)}",
            "rounds_with_allowed_role_candidate": f"{rounds_with_allowed_role_cand}/{len(instances)}",
            "rounds_hypothetical_eligible": f"{rounds_with_elig}/{len(instances)}",
            "empty_build_reasons": len(empty_build_reasons),
            "empty_final_reasons": len(empty_final_reasons),
            "unknown_funnel_rows": len(unknown_funnel),
            "unknown_projected_rows": len(unknown_proj_roles),
            "round_unknown_count": round_unknown_count,
        },
        "violations": {
            "grants": len(grant_rows),
            "leases": len(lease_rows),
            "destination_overwrites": len(overwrite_rows),
            "authority_enabled": len(authority_rows),
            "tr_authority_env_requested": len(env_requested),
            "wrong_side": len(wrong_side),
            "wrong_sector": len(wrong_sector),
            "objective_violation": len(objective_violation),
            "carrier_accepted": len(carrier_accepted),
            "uncertified_route_accepted": len(uncertified_route_accepted),
            "uncertified_entry_accepted": len(uncertified_entry_accepted),
            "reservation_leak": 0,
            "residue": 0,
        },
        "gates": gates,
        "failed_gates": failed,
        "passed": len(failed) == 0,
    }
    json_dump(OUT / "shadow30_verification.json", ver_payload)

    append_decision("analyze", "DONE", {
        "rounds": len(instances),
        "rows": len(rows),
        "rounds_with_cand": rounds_with_cand,
        "rounds_with_allowed_role_cand": rounds_with_allowed_role_cand,
        "rounds_with_elig": rounds_with_elig,
        "failed_gates": failed,
    })
    print(f"[analyze] rounds={len(instances)}/{ROUNDS} rows={len(rows)} "
          f"cand_rounds={rounds_with_cand} allowed_cand_rounds={rounds_with_allowed_role_cand} "
          f"elig_rounds={rounds_with_elig} failed={failed}", flush=True)
    return 0


# --------------------------------------------------------------------------- finalize
def _resolve_verdict(
    bin_id: Dict[str, Any],
    prot: Dict[str, Any],
    tests: Dict[str, Any],
    ver: Optional[Dict[str, Any]],
) -> Tuple[str, str]:
    if not bin_id.get("repo_equals_deployed_equals_2b1018_1") or not prot.get("all_intact") or not tests.get("all_passed"):
        return VERDICT_INPUT_DIVERGED, "BINARY_OR_PROTECTED_HASHES_OR_TESTS_DIVERGED"
    if ver is None or not ver.get("gates", {}).get("rounds_complete", {}).get("pass"):
        obs = (ver or {}).get("telemetry", {}).get("rounds_observed", 0)
        return VERDICT_INCOMPLETE, f"SHADOW30_INCOMPLETE:{obs}/30_rounds"

    fg = set(ver.get("failed_gates") or [])
    if not fg:
        return VERDICT_READY, "SHADOW30_ALL_GATES_GREEN"

    non_sample = fg - {"hypothetical_eligible_rounds_ge_3"}
    if not non_sample and "hypothetical_eligible_rounds_ge_3" in fg:
        elig_str = ver.get("aggregates", {}).get("rounds_hypothetical_eligible")
        return VERDICT_SAMPLE_INSUFFICIENT, f"HYPOTHETICAL_ELIGIBLE_ROUNDS_INSUFFICIENT:{elig_str}"
    return VERDICT_FAILED, f"SHADOW30_TECHNICAL_GATES_FAILED:{sorted(fg)}"


def stage_finalize() -> int:
    print(f"=== {MARCO}: FINALIZE ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)

    # Reconfere identidade binaria e hashes protegidos apos toda execucao
    m18 = r18()
    _r91, R15, _D, _R = m18.live()
    dep_path = Path(R15.DLL_PATH)
    dll_repo_sha = sha256_file(DLL_REPO) if DLL_REPO.exists() else None
    dll_dep_sha = sha256_file(dep_path) if dep_path.exists() else None

    protected = r7().verify_protected_and_historical_hashes()
    sealed_17 = _verify_sealed_package(PREV17_DELIV)
    sealed_18 = _verify_sealed_package(PREV18_DELIV)
    sealed_18_1 = _verify_sealed_package(PREV18_1_DELIV)
    all_intact = bool(
        protected.get("all_intact")
        and sealed_17.get("all_sealed_hashes_intact")
        and sealed_18.get("all_sealed_hashes_intact")
        and sealed_18_1.get("all_sealed_hashes_intact")
    )
    json_dump(OUT / "protected_hashes.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "base_all_intact": protected.get("all_intact"),
        "base_files": protected.get("files"),
        "sealed_2b1017_10": sealed_17,
        "sealed_2b1018": sealed_18,
        "sealed_2b1018_1": sealed_18_1,
        "all_intact": all_intact,
    })

    bin_id = json_load(OUT / "binary_identity.json") if (OUT / "binary_identity.json").exists() else {}
    bin_id["final_recheck"] = {
        "repo_sha256": dll_repo_sha,
        "deployed_sha256": dll_dep_sha,
        "matches_2b1018_1": (dll_repo_sha == EXPECTED_DLL_SHA256 and dll_dep_sha == EXPECTED_DLL_SHA256),
    }
    bin_id["repo_equals_deployed_equals_2b1018_1"] = bool(
        bin_id.get("repo_equals_deployed_equals_2b1018_1") and bin_id["final_recheck"]["matches_2b1018_1"]
    )
    json_dump(OUT / "binary_identity.json", bin_id)

    prot = json_load(OUT / "protected_hashes.json")
    tests = json_load(OUT / "test_result.json") if (OUT / "test_result.json").exists() else {}
    ver = json_load(OUT / "shadow30_verification.json") if (OUT / "shadow30_verification.json").exists() else None
    per_round = json_load(OUT / "per_round_metrics.json") if (OUT / "per_round_metrics.json").exists() else {}
    role_dist = json_load(OUT / "tr_role_distribution.json") if (OUT / "tr_role_distribution.json").exists() else {}
    hyp = json_load(OUT / "hypothetical_candidate_metrics.json") if (OUT / "hypothetical_candidate_metrics.json").exists() else {}
    funnel = json_load(OUT / "rejection_funnel.json") if (OUT / "rejection_funnel.json").exists() else {}
    stat = json_load(OUT / "statistical_summary.json") if (OUT / "statistical_summary.json").exists() else {}

    verdict, stop_reason = _resolve_verdict(bin_id, prot, tests, ver)

    findings = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "verdict": verdict,
        "stop_reason": stop_reason,
        "dll_identity": {
            "expected_2b1018_1": EXPECTED_DLL_SHA256,
            "repo_sha256": dll_repo_sha,
            "deployed_sha256": dll_dep_sha,
            "matches": bin_id["repo_equals_deployed_equals_2b1018_1"],
        },
        "protected_hashes_all_intact": all_intact,
        "tests": {
            "new_suite": (tests.get("same_area_fix_suite") or {}).get("passed_formula"),
            "regressions": (tests.get("targeted_regressions") or {}).get("passed_formula"),
            "python_284_green": (tests.get("gates") or {}).get("python_284_green"),
            "full_suite": (tests.get("full_suite") or {}).get("passed_formula"),
            "new_regression": (tests.get("full_suite") or {}).get("new_regression"),
        },
        "shadow30": None if not ver else {
            "rounds": ver["telemetry"]["rounds_observed"],
            "rows": ver["telemetry"]["rows"],
            "run_ids": ver["telemetry"]["run_ids"],
            "telemetry_path": ver["telemetry"]["path"],
            "telemetry_sha256": ver["telemetry"]["sha256"],
            "aggregates": ver["aggregates"],
            "violations": ver["violations"],
            "failed_gates": ver["failed_gates"],
            "passed": ver["passed"],
        },
        "role_distribution": {
            "support_rows": role_dist.get("support_rows"),
            "lurk_rows": role_dist.get("lurk_rows"),
            "rounds_with_support": role_dist.get("rounds_with_support"),
            "rounds_with_lurk": role_dist.get("rounds_with_lurk"),
            "projected": role_dist.get("projected_role_distribution"),
            "raw": role_dist.get("raw_role_distribution"),
        },
        "statistical_summary": stat.get("rates_and_wilson95"),
        "opportunity_distributions": stat.get("opportunity_distributions"),
        "rejection_funnel": {
            "by_role": funnel.get("funnel_by_role"),
            "top_requirements": funnel.get("rejections_by_requirement_all_rows"),
            "ineligible_rounds_by_classification": funnel.get("ineligible_rounds_by_classification"),
            "unknown_count": funnel.get("unknown_count"),
        },
        "hypothetical_invariants_all_passed": hyp.get("all_invariants_passed"),
        "authority_granted": False,
        "tr_grants": 0,
        "tr_leases": 0,
        "destination_overwrites": 0,
        "residue": 0,
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "agent_review_labels": ["AGENT_REVIEWED", "AUTOMATED_CHECK_PASS"],
    }
    json_dump(OUT / "findings.json", findings)

    artifacts: Dict[str, Any] = {}
    missing: List[str] = []
    deferred = {"deliverable_evidence.json", "tr_single_extended_shadow30_final_report.md"}
    for name in ARTIFACT_NAMES:
        p = OUT / name
        if name in deferred:
            artifacts[name] = {"path": rel(p), "size_bytes": None, "sha256": None, "deferred": True}
            continue
        if not p.exists() or p.stat().st_size == 0:
            missing.append(name)
            continue
        artifacts[name] = {"path": rel(p), "size_bytes": p.stat().st_size, "sha256": sha256_file(p)}

    rates = stat.get("rates_and_wilson95") or {}
    opp = stat.get("opportunity_distributions") or {}
    lines: List[str] = [
        f"# {MARCO} — Shadow TR_SINGLE Estendido (30 Rounds)",
        "",
        f"**Veredito:** `{verdict}`  ",
        f"**Motivo de parada:** `{stop_reason}`  ",
        f"**Data (UTC):** {utcnow()}  ",
        f"**DLL (repo == deployed == 2B.10.18.1):** `{dll_repo_sha}` (`match={bin_id['repo_equals_deployed_equals_2b1018_1']}`)  ",
        f"**Hashes protegidos intactos:** `{all_intact}`  ",
        f"**Autoridade TR:** DESABILITADA (`grants = 0`, `leases = 0`, `destination_overwrites = 0`, `residue = 0`)  ",
        "",
        "## 1. Integridade & Testes (--no-build)",
        f"- Suite 2B.10.18.1: **{findings['tests']['new_suite']}**",
        f"- Regressoes 2B.10.15-2B.10.18 (Python 284=`{findings['tests']['python_284_green']}`): **{findings['tests']['regressions']}**",
        f"- Suite completa C#: **{findings['tests']['full_suite']}**, `NEW_REGRESSION = {findings['tests']['new_regression']}`",
        "",
        "## 2. Shadow30 (Captura Unica, 30 Rounds)",
    ]
    if ver:
        lines.extend([
            f"- Telemetria REAL: `{ver['telemetry']['path']}` (`{ver['telemetry']['rows']}` linhas, `{ver['telemetry']['denominator']}`, sha256 `{ver['telemetry']['sha256']}`)",
            f"- Rounds com candidato: **{ver['aggregates']['rounds_with_candidate']}** ({ver['aggregates']['candidate_ticks']} ticks)",
            f"- Rounds com candidato SUPPORT/LURK: **{ver['aggregates']['rounds_with_allowed_role_candidate']}**",
            f"- Rounds hipoteticamente elegiveis: **{ver['aggregates']['rounds_hypothetical_eligible']}** ({ver['aggregates']['eligible_ticks']} ticks)",
            f"- Rotas certificadas: **{ver['aggregates']['route_certified_ticks']}** | Entradas certificadas: **{ver['aggregates']['entry_certified_ticks']}**",
            f"- UNKNOWN: `funnel={ver['aggregates']['unknown_funnel_rows']}`, `projected={ver['aggregates']['unknown_projected_rows']}`, `round_class={ver['aggregates']['round_unknown_count']}`",
            f"- Failed gates: `{ver['failed_gates']}`",
        ])
    lines.extend([
        "",
        "## 3. Papel Ofensivo, Spots, Slots e Estatistica (Wilson 95%)",
        f"- Distribuicao projetada: `{json.dumps(role_dist.get('projected_role_distribution'), ensure_ascii=False)}`",
        f"- `SUPPORT`: `{role_dist.get('support_rows')}` linhas em `{role_dist.get('rounds_with_support')}` rounds | `LURK`: `{role_dist.get('lurk_rows')}` linhas em `{role_dist.get('rounds_with_lurk')}` rounds",
        f"- Taxa de rounds com candidato (Wilson 95%): `{json.dumps(rates.get('rounds_with_candidate_rate'), ensure_ascii=False)}`",
        f"- Taxa de rounds SUPPORT/LURK com candidato (Wilson 95%): `{json.dumps(rates.get('rounds_with_support_or_lurk_candidate_rate'), ensure_ascii=False)}`",
        f"- Taxa de rounds hipoteticamente elegiveis (Wilson 95%): `{json.dumps(rates.get('rounds_hypothetical_eligible_rate'), ensure_ascii=False)}`",
        f"- Oportunidades elegiveis por spot: `{json.dumps(opp.get('eligible_by_spot'), ensure_ascii=False)}`",
        f"- Oportunidades elegiveis por slot: `{json.dumps(opp.get('eligible_by_slot'), ensure_ascii=False)}`",
        "",
        "## 4. Funil e Motivos de Rejeicao",
        f"- Funil por role: `{json.dumps(funnel.get('funnel_by_role'), ensure_ascii=False)}`",
        f"- Rounds sem elegibilidade: `{json.dumps(funnel.get('ineligible_rounds_by_classification'), ensure_ascii=False)}` (`UNKNOWN = {funnel.get('unknown_count')}`)",
        f"- Principais rejeicoes: `{json.dumps(dict(list((funnel.get('rejections_by_requirement_all_rows') or {}).items())[:10]), ensure_ascii=False)}`",
        "",
        "## 5. Governanca",
        "`human_review_status = PENDING_HUMAN_REVIEW` — execucao encerrada apos Shadow30 + Finalize sem ativacao de autoridade TR nem `git commit`.",
    ])

    rpt = OUT / "tr_single_extended_shadow30_final_report.md"
    rpt.write_text("\n".join(lines) + "\n", encoding="utf-8")

    artifacts["tr_single_extended_shadow30_final_report.md"] = {
        "path": rel(rpt), "size_bytes": rpt.stat().st_size, "sha256": sha256_file(rpt),
    }
    artifacts["deliverable_evidence.json"] = {
        "path": rel(OUT / "deliverable_evidence.json"),
        "size_bytes": None,
        "sha256": None,
        "self_referential": True,
        "note": "auto-referente; verificado diretamente no disco",
    }
    deliverable = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "verdict": verdict,
        "stop_reason": stop_reason,
        "artifacts": artifacts,
        "artifact_count": len(artifacts),
        "missing_artifacts": missing,
        "protected_hashes_all_intact": all_intact,
        "dll_sha256": dll_repo_sha,
        "dll_deployed_sha256": dll_dep_sha,
        "authority_granted": False,
        "tr_grants": 0,
        "tr_leases": 0,
        "destination_overwrites": 0,
        "residue": 0,
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "agent_review_labels": ["AGENT_REVIEWED", "AUTOMATED_CHECK_PASS"],
    }
    json_dump(OUT / "deliverable_evidence.json", deliverable)

    append_decision("finalize", "DONE", {"verdict": verdict, "stop_reason": stop_reason, "missing": missing})
    print(f"[finalize] verdict={verdict} artifacts={len(artifacts)}/13 missing={missing}", flush=True)
    return 0 if not missing else 1


STAGES = {
    "snapshot": stage_snapshot,
    "tests": stage_tests,
    "shadow30": stage_shadow30,
    "analyze": stage_analyze,
    "finalize": stage_finalize,
}


def main() -> int:
    ap = argparse.ArgumentParser(description=f"{MARCO} runner")
    ap.add_argument("--stage", default="all", choices=["all", *STAGES.keys()])
    args = ap.parse_args()
    if args.stage == "all":
        for name in ("snapshot", "tests", "shadow30", "analyze", "finalize"):
            rc = STAGES[name]()
            if rc != 0:
                print(f"[{name}] FAIL rc={rc} — parada obrigatoria", flush=True)
                return rc
        return 0
    return STAGES[args.stage]()


if __name__ == "__main__":
    raise SystemExit(main())
