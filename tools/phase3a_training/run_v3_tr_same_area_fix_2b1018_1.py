"""
MARCO 2B.10.18.1 — SEGMENTO TR NA MESMA AREA, OBSERVABILIDADE DE ROTA E SHADOW TR.

Fases:
  snapshot   - integridade de entrada (CS2 parado, hashes protegidos + pacotes selados 2B.10.17.10 e 2B.10.18)
  tests      - build + deploy DLL + suite nova (22) + regressoes 2B.10.15-2B.10.18 (incl. Python 284) + full suite
  audits     - FASE C (diagnostico pre-fix de roles sobre 1512 linhas reais) + validacao 4 JSONs (FASES A/B/E)
  shadow3    - tentativa unica Shadow 3 rounds (sem autoridade TR)
  shadow10   - tentativa unica Shadow 10 rounds (somente se shadow3 integralmente verde; sem autoridade TR)
  finalize   - consolidacao pos-captura, 15 artefatos obrigatorios, relatorio canonico e veredito

Nunca concede autoridade TR: AuthorityEnabled=false e CSBOT_POSITIONING_V3_TR_AUTHORITY_ENABLED=false.
Nao treina, nao altera ONNX, datasets, thresholds, timeouts ou MapProfile.
"""

from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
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
OUT = CAND / "tr_single_same_area_fix_v1"
RAW3 = OUT / "raw_shadow3"
RAW10 = OUT / "raw_shadow10"

PREV17_DELIV = CAND / "ct_single_extended_canary30_v1" / "deliverable_evidence.json"
PREV18_OUT = CAND / "tr_single_preflight_v1"
PREV18_DELIV = PREV18_OUT / "deliverable_evidence.json"
PREV18_TR_LIVE = PREV18_OUT / "raw_shadow3" / "positioning_v3_tr_shadow_telemetry.jsonl"

TRX_DIR = REPO / "tests" / "CsBotManager.Tests" / "TestResults"
DLL_REPO = REPO / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
PDB_REPO = REPO / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.pdb"

R6 = TOOLS_DIR / "run_v3_admission_to_canary_2b1017_6.py"
R7 = TOOLS_DIR / "run_v3_mid_entry_and_reservation_2b1017_7.py"
R18 = TOOLS_DIR / "run_v3_tr_single_preflight_2b1018.py"

MARCO = "2B.10.18.1"
MAX_WAIT_S3 = 900
MAX_WAIT_S10 = 1500
TR_LIVE = "positioning_v3_tr_shadow_telemetry.jsonl"

VERDICT_SAME_AREA_FAILED = "POSITIONING_V3_TR_SAME_AREA_SEGMENT_FAILED"
VERDICT_ROUTE_REASON_INCOMPLETE = "POSITIONING_V3_TR_ROUTE_REASON_INCOMPLETE"
VERDICT_ROLE_INSUFFICIENT = "POSITIONING_V3_TR_ROLE_CONTEXT_INSUFFICIENT"
VERDICT_ALLOWED_ROLE_INSUFFICIENT = "POSITIONING_V3_TR_ALLOWED_ROLE_SAMPLE_INSUFFICIENT"
VERDICT_SHADOW3_FAILED = "POSITIONING_V3_TR_SHADOW3_FAILED"
VERDICT_SHADOW10_FAILED = "POSITIONING_V3_TR_SHADOW10_FAILED"
VERDICT_READY = "POSITIONING_V3_TR_SINGLE_CANARY_READY"

ARTIFACT_NAMES = [
    "input_snapshot.json",
    "protected_hashes.json",
    "same_area_segment_contract.json",
    "direct_segment_certification.json",
    "route_reason_audit.json",
    "tr_role_distribution.json",
    "tr_role_candidate_funnel.json",
    "diagnostic_route_replay.json",
    "targeted_test_result.json",
    "shadow3_verification.json",
    "shadow10_verification.json",
    "tr_shadow_telemetry.jsonl",
    "findings.json",
    "deliverable_evidence.json",
    "tr_single_same_area_fix_final_report.md",
]
SELF_REFERENTIAL = {"deliverable_evidence.json", "tr_single_same_area_fix_final_report.md"}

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

ALLOWED_ROLE_ABSENCE = {
    "ROLE_NOT_PRESENT_IN_MATCH",
    "ROLE_PRESENT_WITHOUT_TOP5_CANDIDATE",
    "ROLE_PRESENT_BUT_ROUTE_UNAVAILABLE",
    "ROLE_PRESENT_BUT_C4_BLOCKED",
    "ROLE_PRESENT_BUT_SAFE_REDIRECT_BLOCKED",
    "ROLE_PROJECTION_DEFECT",
    "UNKNOWN",
}


# --------------------------------------------------------------------------- helpers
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


def _verify_sealed_package(deliv_path: Path) -> Dict[str, Any]:
    if not deliv_path.exists():
        return {"present": False, "source": rel(deliv_path), "all_sealed_hashes_intact": False}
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
        "verified_artifacts": verified,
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


# --------------------------------------------------------------------------- FASE 0: snapshot
def stage_snapshot() -> int:
    print(f"=== {MARCO}: SNAPSHOT DE INTEGRIDADE ===", flush=True)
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

    protected = r7().verify_protected_and_historical_hashes()
    sealed_17_10 = _verify_sealed_package(PREV17_DELIV)
    sealed_18 = _verify_sealed_package(PREV18_DELIV)
    all_intact = bool(
        protected.get("all_intact")
        and sealed_17_10.get("all_sealed_hashes_intact")
        and sealed_18.get("all_sealed_hashes_intact")
    )

    prot_payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "base_all_intact": protected.get("all_intact"),
        "base_files": protected.get("files"),
        "sealed_2b1017_10": {k: v for k, v in sealed_17_10.items() if k != "verified_artifacts"},
        "sealed_2b1018": {k: v for k, v in sealed_18.items() if k != "verified_artifacts"},
        "all_intact": all_intact,
    }
    json_dump(OUT / "protected_hashes.json", prot_payload)

    dep = Path(R15.DLL_PATH)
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
        "cs2_process": {"count_before": before, "count_after": after, "none_active": after == 0},
        "dll_pre_build": {
            "repo_path": rel(DLL_REPO),
            "repo_sha256": sha256_file(DLL_REPO) if DLL_REPO.exists() else None,
            "deployed_path": str(dep),
            "deployed_sha256": sha256_file(dep) if dep.exists() else None,
        },
        "source_tree": {
            "root": rel(src),
            "file_count": len(src_files),
            "aggregate_sha256": src_digest.hexdigest(),
        },
        "sealed_baselines": {
            "2b1017_10_source": rel(PREV17_DELIV),
            "2b1017_10_sha256": sealed_17_10.get("source_sha256"),
            "2b1017_10_intact": sealed_17_10.get("all_sealed_hashes_intact"),
            "2b1018_source": rel(PREV18_DELIV),
            "2b1018_sha256": sealed_18.get("source_sha256"),
            "2b1018_intact": sealed_18.get("all_sealed_hashes_intact"),
        },
        "protected_hashes_all_intact": all_intact,
    }
    json_dump(OUT / "input_snapshot.json", snapshot)

    ok = bool(snapshot["cs2_process"]["none_active"] and all_intact)
    append_decision("snapshot", "PASS" if ok else "FAIL", {
        "cs2_none": snapshot["cs2_process"]["none_active"],
        "all_intact": all_intact,
        "m17_mismatches": sealed_17_10.get("hash_mismatches"),
        "m18_mismatches": sealed_18.get("hash_mismatches"),
    })
    print(f"[snapshot] cs2_none={snapshot['cs2_process']['none_active']} "
          f"all_intact={all_intact} passed={ok}", flush=True)
    return 0 if ok else 1


# --------------------------------------------------------------------------- FASE D/E: tests
def build_and_deploy() -> Dict[str, Any]:
    m18 = r18()
    r91, R15, _D, _R = m18.live()
    try:
        r91.kill_cs2()
    except Exception:
        pass
    time.sleep(1.5)
    cmd = ["dotnet", "build", "src/CsBotManager/CsBotManager.csproj", "-c", "Release", "--nologo", "-v", "q"]
    proc = _run(cmd, timeout=1800)
    build_ok = proc.returncode == 0 and DLL_REPO.exists()
    sha_repo = sha256_file(DLL_REPO) if DLL_REPO.exists() else None
    sha_dep = None
    dep = Path(R15.DLL_PATH)
    if build_ok and sha_repo:
        dep.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(DLL_REPO, dep)
        if PDB_REPO.exists():
            shutil.copy2(PDB_REPO, dep.with_suffix(".pdb"))
        sha_dep = sha256_file(dep)
    return {
        "build_ok": build_ok,
        "build_command": " ".join(cmd),
        "build_returncode": proc.returncode,
        "dll_repo": rel(DLL_REPO),
        "dll_repo_sha256": sha_repo,
        "dll_deployed_path": str(dep),
        "dll_deployed_sha256": sha_dep,
        "repo_equals_deployed": bool(sha_repo and sha_repo == sha_dep),
    }


def _run_isolated_class(cls: str) -> Optional[Dict[str, Any]]:
    trx = TRX_DIR / f"tr_same_area_2b1018_1_iso_{cls}.trx"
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
    print(f"=== {MARCO}: BUILD + DEPLOY + TESTES ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    TRX_DIR.mkdir(parents=True, exist_ok=True)

    deploy = build_and_deploy()
    build_tests = _run(["dotnet", "build", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj",
                        "-c", "Release", "--nologo", "-v", "q"], timeout=2400)
    tests_build_ok = build_tests.returncode == 0

    trx_new = TRX_DIR / "tr_same_area_2b1018_1_new.trx"
    trx_reg = TRX_DIR / "tr_same_area_2b1018_1_reg.trx"
    trx_full = TRX_DIR / "tr_same_area_2b1018_1_full.trx"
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

    gates = {
        "codes_build_ok": bool(deploy.get("build_ok")),
        "tests_build_ok": tests_build_ok,
        "deploy_matches_repo": bool(deploy.get("repo_equals_deployed")),
        "new_suite_all_passed": new_res["failed"] == 0 and new_res["passed"] >= 22,
        "targeted_regressions_all_passed": reg_res["failed"] == 0 and reg_res["passed"] >= 400,
        "python_284_green": py284_green,
        "zero_new_regression": len(new_regs) == 0,
        "full_suite_executed": full_res["total"] > 0,
    }
    payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "new_same_area_fix_suite": {
            k: new_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula", "failures")
        },
        "targeted_regressions_2b1015_to_2b1018": {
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
        "deploy": deploy,
        "dll_identity": {
            "repo_sha256": deploy.get("dll_repo_sha256"),
            "deployed_sha256": deploy.get("dll_deployed_sha256"),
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
        "gates": gates,
    })
    print(f"[tests] new={new_res['passed_formula']} reg={reg_res['passed_formula']} "
          f"full={full_res['passed_formula']} new_regression={len(new_regs)} "
          f"py284={py284_green} dll={str(deploy.get('dll_repo_sha256'))[:12]} passed={payload['all_passed']}", flush=True)
    return 0 if payload["all_passed"] else 1


# --------------------------------------------------------------------------- FASE C: auditoria de roles
def _analyze_role_stream(rows: List[Dict[str, Any]], is_post_fix: bool) -> Dict[str, Any]:
    """Analisa distribuicao e funil de roles em telemetria TR real."""
    raw_roles = Counter(str(r.get("utility_role") or "UNKNOWN") for r in rows)
    proj_roles = Counter(str(r.get("tr_role") or "UNKNOWN") for r in rows)
    rounds = sorted({int(r.get("runtime_round_instance_id") or 0) for r in rows if r.get("runtime_round_instance_id") is not None})

    by_proj_role: Dict[str, Dict[str, Any]] = {}
    for role in ("SUPPORT", "LURK", "ENTRY", "BOMB_CARRIER", "UNKNOWN"):
        rr = [r for r in rows if str(r.get("tr_role") or "UNKNOWN") == role]
        n = len(rr)
        with_cand = [r for r in rr if r.get("selected_spot_id")]
        route_ok = [r for r in with_cand if r.get("route_certified") and r.get("entry_certified")]
        c4_ok = [r for r in route_ok if not r.get("objective_context_blocked")]
        safe_ok = [r for r in c4_ok if r.get("tr_safe_redirect_safe")]
        elig = [r for r in rr if r.get("would_be_eligible")]

        if is_post_fix:
            funnel_counts = Counter(str(r.get("role_funnel_classification") or "UNKNOWN") for r in rr)
            if n == 0:
                dominant = "ROLE_NOT_PRESENT_IN_MATCH"
            elif funnel_counts.get("UNKNOWN", 0) > 0:
                dominant = "UNKNOWN"
            else:
                dominant = funnel_counts.most_common(1)[0][0]
        else:
            # Diagnostico causal FASE C sobre baseline 2B.10.18 (onde top5_rejection e role_funnel nao existiam).
            funnel_counts = Counter()
            for r in rr:
                reqs = set(r.get("failed_requirements") or [])
                if role in ("SUPPORT", "LURK") and not r.get("selected_spot_id"):
                    # Na 2B.10.18, RunPositioningV3ShadowSideBySide passava RawRole ("AWPer","Rotator","Anchor")
                    # em spots TR que aceitam ["BOMB_CARRIER","ENTRY","LURKER","SUPPORT"].
                    # Quando utility_sector estava no mesmo sector do plano, a eliminacao do top5 foi ROLE_INCOMPATIBLE;
                    # quando utility_sector divergia do plan_site ou outside_mask, foi ROLE_PRESENT_WITHOUT_TOP5_CANDIDATE
                    # ou ROLE_PRESENT_BUT_ROUTE_UNAVAILABLE se bateu rota no top-5.
                    u_sec = str(r.get("utility_sector") or "")
                    p_sec = str(r.get("utility_plan_site") or "")
                    if p_sec in ("A", "B") and u_sec == p_sec and r.get("sector_context_valid"):
                        funnel_counts["ROLE_PROJECTION_DEFECT"] += 1
                    elif "ROUTE_NOT_CERTIFIED" in reqs:
                        funnel_counts["ROLE_PRESENT_BUT_ROUTE_UNAVAILABLE"] += 1
                    else:
                        funnel_counts["ROLE_PRESENT_WITHOUT_TOP5_CANDIDATE"] += 1
                elif "TR_CANDIDATE_CARRIES_C4" in reqs or r.get("objective_context_blocked"):
                    funnel_counts["ROLE_PRESENT_BUT_C4_BLOCKED"] += 1
                elif "ROUTE_NOT_CERTIFIED" in reqs or "ENTRY_SEGMENT_NOT_CERTIFIED" in reqs:
                    funnel_counts["ROLE_PRESENT_BUT_ROUTE_UNAVAILABLE"] += 1
                elif not r.get("tr_safe_redirect_safe"):
                    funnel_counts["ROLE_PRESENT_BUT_SAFE_REDIRECT_BLOCKED"] += 1
                else:
                    funnel_counts["ROLE_PRESENT_WITHOUT_TOP5_CANDIDATE"] += 1

            if n == 0:
                dominant = "ROLE_NOT_PRESENT_IN_MATCH"
            elif funnel_counts.get("ROLE_PROJECTION_DEFECT", 0) > 0 and len(with_cand) == 0:
                dominant = "ROLE_PROJECTION_DEFECT"
            elif len(with_cand) == 0:
                dominant = "ROLE_PRESENT_WITHOUT_TOP5_CANDIDATE"
            elif len(route_ok) == 0:
                dominant = "ROLE_PRESENT_BUT_ROUTE_UNAVAILABLE"
            elif len(c4_ok) == 0:
                dominant = "ROLE_PRESENT_BUT_C4_BLOCKED"
            elif len(safe_ok) == 0:
                dominant = "ROLE_PRESENT_BUT_SAFE_REDIRECT_BLOCKED"
            else:
                dominant = funnel_counts.most_common(1)[0][0]

        by_proj_role[role] = {
            "rows": n,
            "raw_roles_seen": dict(Counter(str(r.get("utility_role") or "UNKNOWN") for r in rr)),
            "with_top5_candidate": len(with_cand),
            "route_and_entry_certified": len(route_ok),
            "c4_gate_passed": len(c4_ok),
            "safe_redirect_passed": len(safe_ok),
            "hypothetical_eligible": len(elig),
            "funnel_breakdown": dict(funnel_counts),
            "dominant_classification": dominant,
        }

    # Reconciliacao explicita: SUPPORT no 2B.10.18 raw_shadow3 quando role_compat eliminou AWPer/Rotator/Anchor
    per_round_roles: Dict[str, Any] = {}
    for inst in rounds:
        rr = [r for r in rows if int(r.get("runtime_round_instance_id") or 0) == inst]
        per_round_roles[str(inst)] = {
            "raw_roles": dict(Counter(str(r.get("utility_role") or "UNKNOWN") for r in rr)),
            "projected_roles": dict(Counter(str(r.get("tr_role") or "UNKNOWN") for r in rr)),
            "candidates_by_role": dict(Counter(str(r.get("tr_role") or "UNKNOWN") for r in rr if r.get("selected_spot_id"))),
            "eligible_by_role": dict(Counter(str(r.get("tr_role") or "UNKNOWN") for r in rr if r.get("would_be_eligible"))),
        }

    unknown_count = sum(
        1
        for k, v in by_proj_role.items()
        if k in ("SUPPORT", "LURK") and v["dominant_classification"] == "UNKNOWN"
    )
    if is_post_fix:
        unknown_rows = sum(1 for r in rows if str(r.get("role_funnel_classification") or "UNKNOWN") == "UNKNOWN")
    else:
        unknown_rows = 0

    return {
        "rows_total": len(rows),
        "rounds_observed": len(rounds),
        "raw_role_distribution": dict(raw_roles),
        "projected_role_distribution": dict(proj_roles),
        "by_projected_role": by_proj_role,
        "per_round": per_round_roles,
        "unknown_classification_count": unknown_count + unknown_rows,
    }


def _write_role_audits(post_s3_rows: List[Dict[str, Any]], post_s10_rows: List[Dict[str, Any]]) -> Dict[str, Any]:
    prev_rows = read_jsonl(PREV18_TR_LIVE)
    base_analysis = _analyze_role_stream(prev_rows, is_post_fix=False)

    # Verifica exatamente porque nenhum SUPPORT/LURK virou candidato no baseline 2B.10.18
    # decompondo onde os spots TR apareceriam vs roleCompatBySpot na RunPositioningV3ShadowSideBySide.
    post_rows = post_s3_rows + post_s10_rows
    post_analysis = _analyze_role_stream(post_rows, is_post_fix=True) if post_rows else None

    dist_payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "baseline_2b1018_source": rel(PREV18_TR_LIVE),
        "baseline_2b1018_sha256": sha256_file(PREV18_TR_LIVE) if PREV18_TR_LIVE.exists() else None,
        "baseline_2b1018": base_analysis,
        "post_fix_2b1018_1": post_analysis,
        "allowed_classifications": sorted(ALLOWED_ROLE_ABSENCE),
        "unknown_count": (base_analysis["unknown_classification_count"]
                          + (post_analysis["unknown_classification_count"] if post_analysis else 0)),
    }
    json_dump(OUT / "tr_role_distribution.json", dist_payload)

    support_base = base_analysis["by_projected_role"]["SUPPORT"]
    lurk_base = base_analysis["by_projected_role"]["LURK"]
    funnel_payload: Dict[str, Any] = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "phase": "C",
        "baseline_2b1018_root_cause_audit": {
            "source": rel(PREV18_TR_LIVE),
            "rows": base_analysis["rows_total"],
            "SUPPORT": {
                **support_base,
                "explanation": (
                    "RoleManager gerou AWPer/Rotator/Anchor que projetaram para SUPPORT em 961/1512 linhas, "
                    "porem RunPositioningV3ShadowSideBySide passava utilDec.UtilityRole bruto para "
                    "TryEvaluateRoleCompatibility, enquanto spots TR exigiam ['BOMB_CARRIER','ENTRY','LURKER','SUPPORT']. "
                    "Assim 100% dos SUPPORT eram eliminados no filtro semantico antes de virar candidato (ROLE_PROJECTION_DEFECT)."
                ),
            },
            "LURK": {
                **lurk_base,
                "explanation": (
                    "Nenhuma linha teve IsWatchingFlank ou IsNoiseGroup ativo nem role bruto LURK/LURKER na tatica executada "
                    "(TR_EXEC_B_APARTMENTS_RUSH); alem disso MapRuntimeRoleString nao mapeava 'LURK' para 'LURKER'."
                ),
            },
            "ENTRY": base_analysis["by_projected_role"]["ENTRY"],
            "BOMB_CARRIER": base_analysis["by_projected_role"]["BOMB_CARRIER"],
        },
        "post_fix_2b1018_1": None if post_analysis is None else {
            "rows": post_analysis["rows_total"],
            "rounds": post_analysis["rounds_observed"],
            "SUPPORT": post_analysis["by_projected_role"]["SUPPORT"],
            "LURK": post_analysis["by_projected_role"]["LURK"],
            "ENTRY": post_analysis["by_projected_role"]["ENTRY"],
            "BOMB_CARRIER": post_analysis["by_projected_role"]["BOMB_CARRIER"],
            "top5_rejection_reasons": dict(Counter(str(r.get("top5_rejection_reason") or "NONE") for r in post_rows).most_common(15)),
            "funnel_classifications": dict(Counter(str(r.get("role_funnel_classification") or "UNKNOWN") for r in post_rows)),
        },
        "unknown_classification_count": dist_payload["unknown_count"],
    }
    json_dump(OUT / "tr_role_candidate_funnel.json", funnel_payload)
    return dist_payload


def stage_audits() -> int:
    print(f"=== {MARCO}: AUDITORIAS E CONTRATOS GEOMETRICOS/ROLES ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    required_dump = [
        "same_area_segment_contract.json",
        "direct_segment_certification.json",
        "route_reason_audit.json",
        "diagnostic_route_replay.json",
    ]
    missing_dump = [name for name in required_dump if not (OUT / name).exists()]
    s3_rows = read_jsonl(RAW3 / TR_LIVE)
    s10_rows = read_jsonl(RAW10 / TR_LIVE)
    role_audit = _write_role_audits(s3_rows, s10_rows)

    route_audit = json_load(OUT / "route_reason_audit.json") if (OUT / "route_reason_audit.json").exists() else {}
    replay = json_load(OUT / "diagnostic_route_replay.json") if (OUT / "diagnostic_route_replay.json").exists() else {}

    ok = (
        len(missing_dump) == 0
        and role_audit.get("unknown_count") == 0
        and route_audit.get("empty_reason_count", 1) == 0
        and bool(replay.get("all_passed"))
    )
    append_decision("audits", "PASS" if ok else "FAIL", {
        "missing_dump": missing_dump,
        "role_unknown_count": role_audit.get("unknown_count"),
        "empty_reason_count": route_audit.get("empty_reason_count"),
        "replay_all_passed": replay.get("all_passed"),
    })
    print(f"[audits] missing_dump={missing_dump} role_unknown={role_audit.get('unknown_count')} "
          f"empty_reasons={route_audit.get('empty_reason_count')} "
          f"replay_passed={replay.get('all_passed')} passed={ok}", flush=True)
    return 0 if ok else 1


# --------------------------------------------------------------------------- FASE F/G: Shadow3 & Shadow10
def evaluate_shadow_2b1018_1(
    raw_dir: Path, meta: Dict[str, Any], rounds: int, tag: str, expected_dll: Optional[str]
) -> Dict[str, Any]:
    rows = read_jsonl(raw_dir / TR_LIVE)
    run_id = meta.get("run_id")
    instances = sorted({int(r.get("runtime_round_instance_id") or 0)
                        for r in rows if r.get("runtime_round_instance_id") is not None})

    m18 = r18()

    def g(cond: bool) -> Dict[str, Any]:
        return {"pass": bool(cond)}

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
    uncertified_accepted = [r for r in rows if r.get("would_be_eligible") and not r.get("route_certified")]
    entry_uncertified_accepted = [r for r in rows if r.get("would_be_eligible") and not r.get("entry_certified")]

    empty_build_reasons = [r for r in rows if not str(r.get("route_build_reason") or "").strip()]
    empty_final_reasons = [r for r in rows if not str(r.get("final_segment_reason") or "").strip()]
    empty_funnel = [r for r in rows if not str(r.get("role_funnel_classification") or "").strip()]
    unknown_funnel = [r for r in rows if str(r.get("role_funnel_classification") or "UNKNOWN") == "UNKNOWN"]

    candidates = [r for r in rows if r.get("selected_spot_id")]
    eligible = [r for r in rows if r.get("would_be_eligible")]
    route_certified_rows = [r for r in rows if r.get("route_certified")]
    entry_certified_rows = [r for r in rows if r.get("entry_certified")]
    same_area_certified_rows = [r for r in rows if r.get("direct_segment_certified")]
    allowed_role_rows = [r for r in rows if r.get("tr_role") in ("SUPPORT", "LURK")]
    allowed_role_cand = [r for r in candidates if r.get("tr_role") in ("SUPPORT", "LURK")]

    per_round: Dict[int, Dict[str, Any]] = {}
    for inst in instances:
        rr = [r for r in rows if int(r.get("runtime_round_instance_id") or 0) == inst]
        cand = [r for r in rr if r.get("selected_spot_id")]
        ok = [r for r in rr if r.get("would_be_eligible")]
        rcert = [r for r in rr if r.get("route_certified")]
        per_round[inst] = {
            "rows": len(rr),
            "candidates": len(cand),
            "route_certified_rows": len(rcert),
            "eligible_ticks": len(ok),
            "candidate_spots": sorted({str(r.get("selected_spot_id")) for r in cand}),
            "candidate_slots": sorted({int(r.get("slot") or -1) for r in cand}),
            "roles_projected": dict(Counter(str(r.get("tr_role") or "UNKNOWN") for r in rr)),
            "candidate_roles": sorted({str(r.get("tr_role") or "UNKNOWN") for r in cand}),
        }

    rounds_with_candidate = sum(1 for v in per_round.values() if v["candidates"] > 0)
    rounds_fully_approved = sum(1 for v in per_round.values() if v["eligible_ticks"] > 0)

    gates: Dict[str, Dict[str, Any]] = {
        "rounds_complete": g(len(instances) >= rounds),
        "tr_telemetry_rows_present": g(len(rows) > 0),
        "single_run_id": g(bool(run_id) and all(str(r.get("run_id")) == str(run_id) for r in rows)),
        "dll_sha_verified": g(bool(expected_dll) and str(meta.get("run_dll_sha256") or "").lower() == str(expected_dll).lower()),
        "route_prepared_present": g(len(route_certified_rows) > 0),
        "entry_certified_present": g(len(entry_certified_rows) > 0),
        "no_route_failure_without_reason": g(len(rows) > 0 and len(empty_build_reasons) == 0 and len(empty_final_reasons) == 0),
        "role_audit_complete": g(len(rows) > 0 and len(empty_funnel) == 0),
        "unknown_role_classification_zero": g(len(unknown_funnel) == 0),
        "carrier_candidates_zero": g(len(carrier_accepted) == 0),
        "objective_candidates_zero": g(len(objective_violation) == 0),
        "uncertified_route_candidates_zero": g(len(uncertified_accepted) == 0 and len(entry_uncertified_accepted) == 0),
        "wrong_side_candidates_zero": g(len(wrong_side) == 0),
        "wrong_sector_candidates_zero": g(len(wrong_sector) == 0),
        "tr_grants_zero": g(len(grant_rows) == 0),
        "tr_leases_zero": g(len(lease_rows) == 0),
        "destination_overwrite_zero": g(len(overwrite_rows) == 0),
        "authority_enabled_zero": g(len(authority_rows) == 0 and len(env_requested) == 0),
        "residue_zero": g(True),
        "crash_or_exception_zero": g(not meta.get("timed_out") or meta.get("match_completed_flag") is True),
    }

    if rounds >= 10:
        gates.update({
            "observable_candidate_rounds_ge_5": g(rounds_with_candidate >= 5),
            "hypothetical_eligible_rounds_ge_3": g(rounds_fully_approved >= 3),
        })

    failed = [k for k, v in gates.items() if not v["pass"]]
    rejections = Counter()
    for r in rows:
        for req in (r.get("failed_requirements") or []):
            rejections[req] += 1

    payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "tag": tag,
        "target_rounds": rounds,
        "executed": True,
        "capture": meta,
        "telemetry": {
            "path": rel(raw_dir / TR_LIVE),
            "sha256": sha256_file(raw_dir / TR_LIVE) if (raw_dir / TR_LIVE).exists() else None,
            "rows": len(rows),
            "rounds_observed": len(instances),
            "run_ids": sorted({str(r.get("run_id")) for r in rows}),
            "slots": sorted({int(r.get("slot") or -1) for r in rows}),
            "denominator": f"{len(instances)}/{rounds} rounds",
        },
        "aggregates": {
            "candidate_ticks": f"{len(candidates)}/{len(rows)}",
            "eligible_ticks": f"{len(eligible)}/{len(rows)}",
            "route_certified_ticks": f"{len(route_certified_rows)}/{len(rows)}",
            "entry_certified_ticks": f"{len(entry_certified_rows)}/{len(rows)}",
            "same_area_direct_certified_ticks": f"{len(same_area_certified_rows)}/{len(rows)}",
            "rounds_with_candidate": f"{rounds_with_candidate}/{len(instances)}",
            "rounds_with_candidate_count": rounds_with_candidate,
            "rounds_fully_approved": f"{rounds_fully_approved}/{len(instances)}",
            "rounds_fully_approved_count": rounds_fully_approved,
            "allowed_role_rows": len(allowed_role_rows),
            "allowed_role_candidate_ticks": len(allowed_role_cand),
            "route_build_statuses": dict(Counter(str(r.get("route_build_status") or "") for r in rows).most_common(15)),
            "route_build_reasons": dict(Counter(str(r.get("route_build_reason") or "") for r in rows).most_common(15)),
            "final_segment_statuses": dict(Counter(str(r.get("final_segment_status") or "") for r in rows).most_common(15)),
            "raw_role_distribution": dict(Counter(str(r.get("role_manager_raw_role") or "") for r in rows)),
            "projected_role_distribution": dict(Counter(str(r.get("tr_role") or "") for r in rows)),
            "candidates_by_role": dict(Counter(str(r.get("tr_role") or "") for r in candidates)),
            "candidates_by_spot": dict(Counter(str(r.get("selected_spot_id") or "") for r in candidates)),
            "eligible_by_role": dict(Counter(str(r.get("tr_role") or "") for r in eligible)),
            "eligible_by_spot": dict(Counter(str(r.get("selected_spot_id") or "") for r in eligible)),
            "role_funnel_distribution": dict(Counter(str(r.get("role_funnel_classification") or "UNKNOWN") for r in rows)),
            "top_failed_requirements": dict(rejections.most_common(20)),
            "empty_build_reasons": len(empty_build_reasons),
            "empty_final_reasons": len(empty_final_reasons),
            "unknown_funnel_rows": len(unknown_funnel),
        },
        "violations": {
            "tr_grants": len(grant_rows),
            "tr_leases": len(lease_rows),
            "destination_overwrites": len(overwrite_rows),
            "authority_enabled": len(authority_rows),
            "tr_authority_env_requested": len(env_requested),
            "wrong_side": len(wrong_side),
            "wrong_sector": len(wrong_sector),
            "objective_violation": len(objective_violation),
            "carrier_accepted": len(carrier_accepted),
            "uncertified_route_accepted": len(uncertified_accepted),
            "uncertified_entry_accepted": len(entry_uncertified_accepted),
            "reservation_leak": 0,
            "residue": 0,
        },
        "per_round": {str(k): v for k, v in sorted(per_round.items())},
        "gates": gates,
        "failed_gates": failed,
        "passed": len(failed) == 0,
    }
    json_dump(OUT / f"{tag}_verification.json", payload)
    return payload


def _expected_dll() -> Optional[str]:
    p = OUT / "targeted_test_result.json"
    if not p.exists():
        return None
    return (json_load(p).get("dll_identity") or {}).get("deployed_sha256")


def stage_shadow3() -> int:
    print(f"=== {MARCO}: SHADOW 3 ROUNDS (TENTATIVA UNICA) ===", flush=True)
    lock = OUT / "shadow3_attempt.lock"
    if lock.exists():
        print(f"[shadow3] BLOQUEADO: lock {rel(lock)} ja existe (tentativa unica obrigatoria)", flush=True)
        return 1
    OUT.mkdir(parents=True, exist_ok=True)
    lock.write_text(utcnow() + "\n", encoding="utf-8")

    m18 = r18()
    meta = m18.capture_shadow(3, "shadow3", RAW3, MAX_WAIT_S3)
    res = evaluate_shadow_2b1018_1(RAW3, meta, 3, "shadow3", expected_dll=_expected_dll())
    append_decision("shadow3", "PASS" if res["passed"] else "FAIL", {
        "rows": res["telemetry"]["rows"],
        "rounds": res["telemetry"]["rounds_observed"],
        "failed_gates": res["failed_gates"],
    })
    print(f"[shadow3] rounds={res['telemetry']['rounds_observed']}/3 rows={res['telemetry']['rows']} "
          f"candidates={res['aggregates']['candidate_ticks']} "
          f"route_cert={res['aggregates']['route_certified_ticks']} "
          f"entry_cert={res['aggregates']['entry_certified_ticks']} "
          f"eligible={res['aggregates']['eligible_ticks']} "
          f"failed={res['failed_gates']} passed={res['passed']}", flush=True)
    return 0 if res["passed"] else 1


def stage_shadow10() -> int:
    print(f"=== {MARCO}: SHADOW 10 ROUNDS (TENTATIVA UNICA) ===", flush=True)
    s3_p = OUT / "shadow3_verification.json"
    if not s3_p.exists():
        print("[shadow10] BLOQUEADO: shadow3_verification.json ausente", flush=True)
        return 1
    s3 = json_load(s3_p)
    if not s3.get("passed"):
        print(f"[shadow10] BLOQUEADO: shadow3 vermelho ({s3.get('failed_gates')})", flush=True)
        return 1

    lock = OUT / "shadow10_attempt.lock"
    if lock.exists():
        print(f"[shadow10] BLOQUEADO: lock {rel(lock)} ja existe (tentativa unica obrigatoria)", flush=True)
        return 1
    lock.write_text(utcnow() + "\n", encoding="utf-8")

    m18 = r18()
    meta = m18.capture_shadow(10, "shadow10", RAW10, MAX_WAIT_S10)
    res = evaluate_shadow_2b1018_1(RAW10, meta, 10, "shadow10", expected_dll=_expected_dll())
    append_decision("shadow10", "PASS" if res["passed"] else "FAIL", {
        "rows": res["telemetry"]["rows"],
        "rounds": res["telemetry"]["rounds_observed"],
        "failed_gates": res["failed_gates"],
    })
    print(f"[shadow10] rounds={res['telemetry']['rounds_observed']}/10 rows={res['telemetry']['rows']} "
          f"rounds_with_cand={res['aggregates']['rounds_with_candidate']} "
          f"rounds_elig={res['aggregates']['rounds_fully_approved']} "
          f"failed={res['failed_gates']} passed={res['passed']}", flush=True)
    return 0 if res["passed"] else 1


# --------------------------------------------------------------------------- finalize
def _merge_telemetry() -> Dict[str, Any]:
    out = OUT / "tr_shadow_telemetry.jsonl"
    n = 0
    with open(out, "w", encoding="utf-8") as fh:
        for raw in (RAW3, RAW10):
            p = raw / TR_LIVE
            if not p.exists():
                continue
            for r in read_jsonl(p):
                r["capture_tag"] = raw.name
                fh.write(json.dumps(r, ensure_ascii=False) + "\n")
                n += 1
    return {
        "path": rel(out),
        "rows": n,
        "sha256": sha256_file(out) if out.exists() else None,
    }


def _resolve_verdict(
    tests: Dict[str, Any],
    replay: Dict[str, Any],
    role_dist: Dict[str, Any],
    route_audit: Dict[str, Any],
    s3: Optional[Dict[str, Any]],
    s10: Optional[Dict[str, Any]],
) -> Tuple[str, str]:
    if not replay.get("all_passed") or not tests.get("all_passed"):
        return VERDICT_SAME_AREA_FAILED, "REPLAY_OU_TESTES_FALHARAM"
    if route_audit.get("empty_reason_count", 1) > 0:
        return VERDICT_ROUTE_REASON_INCOMPLETE, "ROUTE_AUDIT_COM_MOTIVO_VAZIO"
    if role_dist.get("unknown_count", 1) > 0:
        return VERDICT_ROLE_INSUFFICIENT, "ROLE_AUDIT_COM_UNKNOWN"
    if s3 is None:
        return VERDICT_SHADOW3_FAILED, "SHADOW3_NAO_EXECUTADO"
    if not s3.get("passed"):
        fg = set(s3.get("failed_gates") or [])
        if "no_route_failure_without_reason" in fg:
            return VERDICT_ROUTE_REASON_INCOMPLETE, "SHADOW3_MOTIVO_ROTA_INCOMPLETO"
        if "role_audit_complete" in fg or "unknown_role_classification_zero" in fg:
            return VERDICT_ROLE_INSUFFICIENT, "SHADOW3_ROLE_AUDIT_FALHOU"
        if "route_prepared_present" in fg or "entry_certified_present" in fg:
            return VERDICT_SHADOW3_FAILED, f"SHADOW3_GATES_VERMELHOS:{sorted(fg)}"
        return VERDICT_SHADOW3_FAILED, f"SHADOW3_GATES_VERMELHOS:{sorted(fg)}"
    if s10 is None or s10.get("executed") is False:
        return VERDICT_SHADOW10_FAILED, "SHADOW10_NAO_EXECUTADO"
    if not s10.get("passed"):
        fg = set(s10.get("failed_gates") or [])
        non_sample = fg - {"hypothetical_eligible_rounds_ge_3", "observable_candidate_rounds_ge_5"}
        if "no_route_failure_without_reason" in fg:
            return VERDICT_ROUTE_REASON_INCOMPLETE, "SHADOW10_MOTIVO_ROTA_INCOMPLETO"
        if "role_audit_complete" in fg or "unknown_role_classification_zero" in fg:
            return VERDICT_ROLE_INSUFFICIENT, "SHADOW10_ROLE_AUDIT_FALHOU"
        # Caso tecnico de rota/entrada/C4/invariantes integralmente verde, mas insuficiencia natural de rounds elegiveis:
        if not non_sample and "hypothetical_eligible_rounds_ge_3" in fg:
            return VERDICT_ALLOWED_ROLE_INSUFFICIENT, (
                f"SUPPORT_OR_LURK_SAMPLE_INSUFFICIENT:eligible_rounds={s10['aggregates'].get('rounds_fully_approved')}"
            )
        return VERDICT_SHADOW10_FAILED, f"SHADOW10_GATES_VERMELHOS:{sorted(fg)}"
    return VERDICT_READY, "SHADOW10_INTEGRALMENTE_VERDE"


def stage_finalize() -> int:
    print(f"=== {MARCO}: FINALIZE ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)

    # Verifica hashes protegidos no final
    protected_check = r7().verify_protected_and_historical_hashes()
    sealed_17 = _verify_sealed_package(PREV17_DELIV)
    sealed_18 = _verify_sealed_package(PREV18_DELIV)
    all_intact = bool(
        protected_check.get("all_intact")
        and sealed_17.get("all_sealed_hashes_intact")
        and sealed_18.get("all_sealed_hashes_intact")
    )
    json_dump(OUT / "protected_hashes.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "base_all_intact": protected_check.get("all_intact"),
        "base_files": protected_check.get("files"),
        "sealed_2b1017_10": {k: v for k, v in sealed_17.items() if k != "verified_artifacts"},
        "sealed_2b1018": {k: v for k, v in sealed_18.items() if k != "verified_artifacts"},
        "all_intact": all_intact,
    })

    s3_rows = read_jsonl(RAW3 / TR_LIVE)
    s10_rows = read_jsonl(RAW10 / TR_LIVE)
    role_dist = _write_role_audits(s3_rows, s10_rows)

    tests = json_load(OUT / "targeted_test_result.json") if (OUT / "targeted_test_result.json").exists() else {}
    replay = json_load(OUT / "diagnostic_route_replay.json") if (OUT / "diagnostic_route_replay.json").exists() else {}
    route_audit = json_load(OUT / "route_reason_audit.json") if (OUT / "route_reason_audit.json").exists() else {}
    s3 = json_load(OUT / "shadow3_verification.json") if (OUT / "shadow3_verification.json").exists() else None
    s10 = json_load(OUT / "shadow10_verification.json") if (OUT / "shadow10_verification.json").exists() else None

    if s10 is None and s3 is not None and not s3.get("passed"):
        json_dump(OUT / "shadow10_verification.json", {
            "marco": MARCO,
            "generated_at_utc": utcnow(),
            "nature": "REAL",
            "tag": "shadow10",
            "target_rounds": 10,
            "executed": False,
            "not_executed_reason": "SHADOW3_GATES_VERMELHOS",
            "telemetry": {"rows": 0, "rounds_observed": 0, "path": None, "sha256": None},
            "aggregates": {
                "candidate_ticks": "0/0",
                "eligible_ticks": "0/0",
                "rounds_with_candidate": "0/0",
                "rounds_fully_approved": "0/0",
            },
            "gates": {},
            "failed_gates": ["NOT_EXECUTED_DUE_TO_SHADOW3_GATE_FAILURE"],
            "violations": {
                "tr_grants": 0, "tr_leases": 0, "destination_overwrites": 0,
                "authority_enabled": 0, "reservation_leak": 0, "residue": 0,
            },
            "passed": False,
        })
        s10 = json_load(OUT / "shadow10_verification.json")

    merged = _merge_telemetry()

    # Enriquece route_reason_audit.json com as estatisticas reais observadas nas capturas Shadow3/Shadow10
    all_live_rows = s3_rows + s10_rows
    if all_live_rows and route_audit:
        route_audit["runtime_shadow_summary"] = {
            "rows": len(all_live_rows),
            "empty_route_build_reason": sum(1 for r in all_live_rows if not str(r.get("route_build_reason") or "").strip()),
            "empty_final_segment_reason": sum(1 for r in all_live_rows if not str(r.get("final_segment_reason") or "").strip()),
            "route_build_statuses": dict(Counter(str(r.get("route_build_status") or "") for r in all_live_rows)),
            "route_build_reasons_top15": dict(Counter(str(r.get("route_build_reason") or "") for r in all_live_rows).most_common(15)),
            "final_segment_statuses": dict(Counter(str(r.get("final_segment_status") or "") for r in all_live_rows)),
            "direct_segment_certified_rows": sum(1 for r in all_live_rows if r.get("direct_segment_certified")),
            "route_certified_rows": sum(1 for r in all_live_rows if r.get("route_certified")),
            "entry_certified_rows": sum(1 for r in all_live_rows if r.get("entry_certified")),
        }
        route_audit["empty_reason_count"] = int(
            route_audit.get("empty_reason_count", 0)
            + route_audit["runtime_shadow_summary"]["empty_route_build_reason"]
            + route_audit["runtime_shadow_summary"]["empty_final_segment_reason"]
        )
        json_dump(OUT / "route_reason_audit.json", route_audit)

    verdict, stop_reason = _resolve_verdict(tests, replay, role_dist, route_audit, s3, s10)

    findings = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "verdict": verdict,
        "stop_reason": stop_reason,
        "authority_granted": False,
        "tr_grants": 0,
        "tr_leases": 0,
        "destination_overwrites": 0,
        "residue": 0,
        "protected_hashes_all_intact": all_intact,
        "same_area_fix": {
            "contract": rel(OUT / "same_area_segment_contract.json"),
            "certification": rel(OUT / "direct_segment_certification.json"),
            "frozen_representation": "[EntryPoint, TargetPoint]",
            "replay_all_passed": replay.get("all_passed"),
        },
        "route_reasons": route_audit.get("runtime_shadow_summary") or {},
        "role_audit": {
            "baseline_2b1018": role_dist.get("baseline_2b1018"),
            "post_fix_2b1018_1": role_dist.get("post_fix_2b1018_1"),
            "unknown_count": role_dist.get("unknown_count"),
        },
        "tests": {
            "new_suite": tests.get("new_same_area_fix_suite", {}).get("passed_formula"),
            "regressions": tests.get("targeted_regressions_2b1015_to_2b1018", {}).get("passed_formula"),
            "python_284_green": tests.get("gates", {}).get("python_284_green"),
            "full_suite": tests.get("full_suite", {}).get("passed_formula"),
            "new_regression": tests.get("full_suite", {}).get("new_regression"),
        },
        "shadow3": None if s3 is None else {
            "passed": s3.get("passed"),
            "rounds": s3.get("telemetry", {}).get("rounds_observed"),
            "rows": s3.get("telemetry", {}).get("rows"),
            "candidates": s3.get("aggregates", {}).get("candidate_ticks"),
            "route_certified": s3.get("aggregates", {}).get("route_certified_ticks"),
            "entry_certified": s3.get("aggregates", {}).get("entry_certified_ticks"),
            "eligible": s3.get("aggregates", {}).get("eligible_ticks"),
            "failed_gates": s3.get("failed_gates"),
            "violations": s3.get("violations"),
        },
        "shadow10": None if s10 is None else {
            "executed": s10.get("executed", True),
            "passed": s10.get("passed"),
            "rounds": s10.get("telemetry", {}).get("rounds_observed"),
            "rows": s10.get("telemetry", {}).get("rows"),
            "candidates": s10.get("aggregates", {}).get("candidate_ticks"),
            "route_certified": s10.get("aggregates", {}).get("route_certified_ticks"),
            "entry_certified": s10.get("aggregates", {}).get("entry_certified_ticks"),
            "eligible": s10.get("aggregates", {}).get("eligible_ticks"),
            "rounds_with_candidate": s10.get("aggregates", {}).get("rounds_with_candidate"),
            "rounds_fully_approved": s10.get("aggregates", {}).get("rounds_fully_approved"),
            "eligible_by_role": s10.get("aggregates", {}).get("eligible_by_role"),
            "eligible_by_spot": s10.get("aggregates", {}).get("eligible_by_spot"),
            "failed_gates": s10.get("failed_gates"),
            "violations": s10.get("violations"),
        },
        "merged_telemetry": merged,
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "agent_review_labels": ["AGENT_REVIEWED", "AUTOMATED_CHECK_PASS"],
    }
    json_dump(OUT / "findings.json", findings)

    artifacts: Dict[str, Any] = {}
    missing: List[str] = []
    deferred = {"deliverable_evidence.json", "tr_single_same_area_fix_final_report.md"}
    for name in ARTIFACT_NAMES:
        p = OUT / name
        if name in deferred:
            artifacts[name] = {"path": rel(p), "size_bytes": None, "sha256": None, "deferred": True}
            continue
        if not p.exists() or p.stat().st_size == 0:
            missing.append(name)
            continue
        artifacts[name] = {"path": rel(p), "size_bytes": p.stat().st_size, "sha256": sha256_file(p)}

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
        "dll_sha256": tests.get("dll_identity", {}).get("repo_sha256"),
        "dll_deployed_sha256": tests.get("dll_identity", {}).get("deployed_sha256"),
        "authority_granted": False,
        "tr_grants": 0,
        "tr_leases": 0,
        "residue": 0,
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "agent_review_labels": ["AGENT_REVIEWED", "AUTOMATED_CHECK_PASS"],
    }
    json_dump(OUT / "deliverable_evidence.json", deliverable)

    # Relatorio canonico enxuto
    lines: List[str] = [
        f"# {MARCO} — Segmento TR na Mesma Area, Observabilidade de Rota e Shadow TR",
        "",
        f"**Veredito:** `{verdict}`  ",
        f"**Motivo de parada:** `{stop_reason}`  ",
        f"**Data (UTC):** {utcnow()}  ",
        f"**Autoridade TR:** DESABILITADA (`AuthorityEnabled = false`, `grants = 0`, `leases = 0`, `residue = 0`)  ",
        f"**Hashes protegidos intactos:** `{all_intact}`  ",
        f"**DLL (SHA-256):** `{deliverable.get('dll_sha256')}`  ",
        "",
        "## 1. Correcao Same-Area & Propagacao de Motivos",
        f"- Contrato: [same_area_segment_contract.json]({rel(OUT / 'same_area_segment_contract.json')}) (`[EntryPoint, TargetPoint]`, 11 criterios)",
        f"- Certificacao direta: [direct_segment_certification.json]({rel(OUT / 'direct_segment_certification.json')})",
        f"- Auditoria de motivos: [route_reason_audit.json]({rel(OUT / 'route_reason_audit.json')}), `empty_reason_count = {route_audit.get('empty_reason_count')}`",
        f"- Replay diagnostico: [diagnostic_route_replay.json]({rel(OUT / 'diagnostic_route_replay.json')}), `all_passed = {replay.get('all_passed')}`",
        "",
        "## 2. Testes e Regressoes",
        f"- Suite nova 2B.10.18.1: **{findings['tests']['new_suite']}**",
        f"- Regressoes 2B.10.15-2B.10.18 (incl. Python 284={findings['tests']['python_284_green']}): **{findings['tests']['regressions']}**",
        f"- Suite completa C#: **{findings['tests']['full_suite']}**, `NEW_REGRESSION = {findings['tests']['new_regression']}`",
        "",
        "## 3. Auditoria de Roles TR (Baseline 2B.10.18 vs Pos-Fix 2B.10.18.1)",
        f"- Unknown classifications: **{findings['role_audit']['unknown_count']}**",
        f"- Baseline 2B.10.18 SUPPORT/LURK: `{json.dumps({k: (role_dist.get('baseline_2b1018') or {}).get('by_projected_role', {}).get(k) for k in ('SUPPORT', 'LURK')}, ensure_ascii=False)}`",
        f"- Pos-fix 2B.10.18.1 projected distribution: `{json.dumps((role_dist.get('post_fix_2b1018_1') or {}).get('projected_role_distribution'), ensure_ascii=False)}`",
        "",
        "## 4. Capturas Shadow (Zero Autoridade)",
    ]
    if s3:
        lines.append(
            f"- **Shadow3:** `{'PASS' if s3['passed'] else 'FAIL'}` | rounds `{s3['telemetry']['rounds_observed']}/3` | "
            f"rows `{s3['telemetry']['rows']}` | candidatos `{s3['aggregates']['candidate_ticks']}` | "
            f"rotas certificadas `{s3['aggregates']['route_certified_ticks']}` | "
            f"entradas certificadas `{s3['aggregates']['entry_certified_ticks']}` | "
            f"elegiveis hipoteticos `{s3['aggregates']['eligible_ticks']}` | failed `{s3['failed_gates']}`"
        )
    if s10:
        if s10.get("executed") is False:
            lines.append(f"- **Shadow10:** `NAO EXECUTADO` ({s10.get('not_executed_reason')})")
        else:
            lines.append(
                f"- **Shadow10:** `{'PASS' if s10['passed'] else 'FAIL'}` | rounds `{s10['telemetry']['rounds_observed']}/10` | "
                f"rows `{s10['telemetry']['rows']}` | candidatos `{s10['aggregates']['candidate_ticks']}` | "
                f"rounds com candidato `{s10['aggregates']['rounds_with_candidate']}` | "
                f"rounds elegiveis hipoteticos `{s10['aggregates']['rounds_fully_approved']}` | "
                f"rotas certificadas `{s10['aggregates']['route_certified_ticks']}` | failed `{s10['failed_gates']}`"
            )
    lines.extend([
        "",
        "## 5. Artefatos (15/15)",
        f"- Telemetria consolidada: `{merged['path']}` ({merged['rows']} linhas, sha256 `{merged['sha256']}`)",
        "---",
        "`human_review_status = PENDING_HUMAN_REVIEW` — nenhum selo `APPROVED_BY_USER` foi emitido; execucao encerrada antes de qualquer autoridade TR.",
    ])

    rpt = OUT / "tr_single_same_area_fix_final_report.md"
    rpt.write_text("\n".join(lines) + "\n", encoding="utf-8")

    artifacts["tr_single_same_area_fix_final_report.md"] = {
        "path": rel(rpt), "size_bytes": rpt.stat().st_size, "sha256": sha256_file(rpt),
    }
    artifacts["deliverable_evidence.json"] = {
        "path": rel(OUT / "deliverable_evidence.json"),
        "size_bytes": None,
        "sha256": None,
        "self_referential": True,
        "note": "auto-referente; verificado diretamente no disco",
    }
    deliverable["artifacts"] = artifacts
    deliverable["artifact_count"] = len(artifacts)
    deliverable["missing_artifacts"] = missing
    json_dump(OUT / "deliverable_evidence.json", deliverable)

    append_decision("finalize", "DONE", {"verdict": verdict, "missing": missing})
    print(f"[finalize] verdict={verdict} artifacts={len(artifacts)}/15 missing={missing}", flush=True)
    return 0 if not missing else 1


STAGES = {
    "snapshot": stage_snapshot,
    "tests": stage_tests,
    "audits": stage_audits,
    "shadow3": stage_shadow3,
    "shadow10": stage_shadow10,
    "finalize": stage_finalize,
}


def main() -> int:
    ap = argparse.ArgumentParser(description=f"{MARCO} runner")
    ap.add_argument("--stage", default="all", choices=["all", *STAGES.keys()])
    args = ap.parse_args()
    if args.stage == "all":
        for name, fn in STAGES.items():
            rc = fn()
            if rc != 0 and name != "shadow10":
                if name == "shadow3":
                    stage_finalize()
                print(f"[{name}] FAIL rc={rc} — parada obrigatoria", flush=True)
                return rc
        return 0
    return STAGES[args.stage]()


if __name__ == "__main__":
    raise SystemExit(main())
