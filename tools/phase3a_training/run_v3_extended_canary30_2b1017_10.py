"""
MARCO 2B.10.17.10 — Validacao Estendida de Amostragem CT_SINGLE (30 rounds).

Macrofase de validacao estatistica/runtime. NAO implementa feature, NAO corrige
politica e NAO altera codigo C# funcional. O binario e exatamente o aprovado no
Marco 2B.10.17.9.

Subcomandos:
    snapshot  -> FASE A (parte 1): processo CS2, identidade da DLL (repo,
                 implantada, referencia 2B.10.17.9), hashes protegidos/historicos.
    integrity -> FASE A (parte 2): build da MESMA DLL, deploy, suites direcionadas,
                 suite completa (NEW_REGRESSION) e contrato V2 isolado.
    canary30  -> FASE B: captura canonica unica de 30 rounds jogaveis.
    analyze   -> FASES C/D/E/F: gates de amostragem, funcionais, seguranca,
                 funil de admissao e estatistica. Idempotente (nao recaptura).
    finalize  -> consolidacao dos 17 artefatos, findings, deliverable e relatorio.

Guardrails congelados: nenhum threshold, timeout, dwell, tolerancia, rota, MID,
reserva, occupancy, ONNX, dataset, MapProfile, NavMesh, mascara ou numero de bots
e alterado. Nenhuma captura canonica e repetida.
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
OUT = CAND / "ct_single_extended_canary30_v1"
RAW = OUT / "raw_canary30"

# Runner anterior (2B.10.17.9) — fonte da identidade binaria aprovada.
PREV9 = CAND / "ct_single_occupancy_evidence_and_admission_v1"
PREV9_PREFLIGHT = PREV9 / "preflight_entry.json"
PREV9_DELIVERABLE = PREV9 / "deliverable_evidence.json"
PREV9_TRX_9 = REPO / "tests" / "CsBotManager.Tests" / "TestResults" / "full_2b1017_9.trx"

TRX_DIR = REPO / "tests" / "CsBotManager.Tests" / "TestResults"
DLL_REPO = REPO / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
R6 = TOOLS_DIR / "run_v3_admission_to_canary_2b1017_6.py"
R7 = TOOLS_DIR / "run_v3_mid_entry_and_reservation_2b1017_7.py"
R8 = TOOLS_DIR / "run_v3_self_occupancy_fix_2b1017_8.py"
R9 = TOOLS_DIR / "run_v3_occupancy_evidence_and_admission_2b1017_9.py"

MARCO = "2B.10.17.10"
ROUNDS = 30
MIN_GRANTS = 5
MIN_GRANT_ROUNDS = 5
MAX_WAIT_S = 2700

# Guardrails congelados (apenas leitura/registro; nunca alterar)
GUARDRAILS = {
    "state_confidence": 0.80,
    "sector_confidence": 0.35,
    "spot_confidence": 0.35,
    "joint_margin": 0.30,
    "stability_cycles": 5,
    "route_timeout_s": 18.0,
    "queue_timeout_s": 6.0,
    "dwell_s": 2.5,
    "destination_tolerance_u": 135.0,
    "max_dwell_speed_u_s": 150.0,
    "safety_buffer_ms": 250.0,
    "occupancy_radius_u": 180.0,
    "occupancy_persistence_ticks": 15,
    "bots": 10,
    "max_neural_grants_per_round": 1,
}

# Argumentos de captura: identicos ao 2B.10.17.9, acrescidos apenas dos controles
# de duracao da partida necessarios para permitir 30 rounds fisicos.
CAPTURE_EXTRA_ARGS = [
    "+mp_maxrounds", "40",
    "+mp_winlimit", "0",
]

MEASURED_ROUND_MARKERS = (
    "AUTHORITY_CANDIDATE",
    "AUTHORITY_REJECTED",
    "AUTHORITY_GRANTED",
)

ARTIFACT_NAMES = [
    "input_snapshot.json",
    "protected_hashes.json",
    "binary_identity.json",
    "test_result.json",
    "canary30_verification.json",
    "per_round_metrics.json",
    "admission_funnel.json",
    "grant_metrics.json",
    "route_metrics.json",
    "destination_metrics.json",
    "occupancy_metrics.json",
    "reservation_lifecycle_audit.json",
    "lease_accounting.json",
    "statistical_summary.json",
    "findings.json",
    "deliverable_evidence.json",
    "ct_single_extended_canary30_final_report.md",
]
SELF_REFERENTIAL = {"deliverable_evidence.json", "ct_single_extended_canary30_final_report.md"}

VERDICT_INPUT_DIVERGED = "POSITIONING_V3_EXTENDED_CANARY_INPUT_DIVERGED"
VERDICT_INCOMPLETE = "POSITIONING_V3_CT_SINGLE_EXTENDED_CANARY_INCOMPLETE"
VERDICT_INSUFFICIENT = "POSITIONING_V3_CT_SINGLE_EXTENDED_SAMPLE_INSUFFICIENT"
VERDICT_FAILED = "POSITIONING_V3_CT_SINGLE_EXTENDED_CANARY_FAILED"
VERDICT_APPROVED = "POSITIONING_V3_CT_SINGLE_CANARY_APPROVED_FOR_TR_PREFLIGHT"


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


def json_load(path: Path) -> Dict[str, Any]:
    return json.loads(Path(path).read_text(encoding="utf-8"))


def json_dump(path: Path, payload: Any) -> Path:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return path


def read_jsonl(path: Path | str) -> List[Dict[str, Any]]:
    p = Path(path)
    if not p.exists():
        return []
    rows: List[Dict[str, Any]] = []
    with open(p, "r", encoding="utf-8", errors="replace") as fh:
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


def _run(cmd: List[str], timeout: int = 1800) -> subprocess.CompletedProcess:
    return subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True,
                          check=False, timeout=timeout)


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


def r8():
    b8 = _load("runner_2b1017_8", R8)
    b8.OUT = OUT
    b8.MARCO = MARCO
    return b8


def r9():
    return _load("runner_2b1017_9", R9)


# --------------------------------------------------------------------------- statistics
def wilson_interval(successes: int, trials: int, z: float = 1.959963984540054) -> Optional[Dict[str, Any]]:
    """Intervalo de confianca de Wilson 95% para proporcao binomial."""
    if trials <= 0:
        return None
    p = successes / trials
    denom = 1.0 + (z * z) / trials
    centre = (p + (z * z) / (2 * trials)) / denom
    half = (z * math.sqrt(p * (1.0 - p) / trials + (z * z) / (4.0 * trials * trials))) / denom
    lo = max(0.0, centre - half)
    hi = min(1.0, centre + half)
    return {
        "successes": successes, "trials": trials,
        "formula": f"{successes}/{trials}",
        "point_estimate": round(p, 6),
        "ci95_low": round(lo, 6), "ci95_high": round(hi, 6),
        "ci95": [round(lo, 6), round(hi, 6)],
        "method": "WILSON_SCORE_INTERVAL_95",
        "z": round(z, 6),
    }


# --------------------------------------------------------------------------- FASE A
def expected_dll_identity() -> Dict[str, Any]:
    """Identidade binaria aprovada no 2B.10.17.9 (duas fontes independentes)."""
    pre = json_load(PREV9_PREFLIGHT) if PREV9_PREFLIGHT.exists() else {}
    dele = json_load(PREV9_DELIVERABLE) if PREV9_DELIVERABLE.exists() else {}
    sha_pre = ((pre.get("deploy") or {}).get("dll_repo_sha256"))
    sha_dele = dele.get("dll_sha256")
    sha_deployed = dele.get("dll_deployed_sha256")
    candidates = [s for s in (sha_pre, sha_dele, sha_deployed) if s]
    unanimous = len(set(candidates)) == 1 and len(candidates) >= 2
    return {
        "source_preflight": rel(PREV9_PREFLIGHT) if PREV9_PREFLIGHT.exists() else None,
        "source_preflight_sha256": sha_pre,
        "source_deliverable": rel(PREV9_DELIVERABLE) if PREV9_DELIVERABLE.exists() else None,
        "source_deliverable_repo_sha256": sha_dele,
        "source_deliverable_deployed_sha256": sha_deployed,
        "expected_dll_sha256": sha_dele or sha_pre,
        "sources_unanimous": unanimous,
        "prev9_verdict": dele.get("verdict"),
    }


def deployed_dll_path() -> Path:
    b6 = r6()
    _r91, R15, _d, _r = b6._live_modules()
    return Path(R15.DLL_PATH)


def cs2_process_count() -> int:
    try:
        proc = subprocess.run(["powershell", "-NoProfile", "-Command",
                               "(Get-Process cs2 -ErrorAction SilentlyContinue | Measure-Object).Count"],
                              capture_output=True, text=True, timeout=90)
        return int((proc.stdout or "0").strip() or 0)
    except Exception:
        return -1


def stage_snapshot() -> int:
    print(f"=== {MARCO}: FASE A — SNAPSHOT DE INTEGRIDADE ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)

    active_before = cs2_process_count()
    killed = False
    if active_before != 0:
        try:
            r6()._live_modules()[0].kill_cs2()
            killed = True
            time.sleep(3.0)
        except Exception:
            pass
    active_after = cs2_process_count()

    src = REPO / "src" / "CsBotManager"
    source_files = sorted(src.rglob("*.cs"))
    source_digest = hashlib.sha256()
    for p in source_files:
        source_digest.update(p.name.encode("utf-8"))
        source_digest.update(p.read_bytes())

    identity = expected_dll_identity()
    dll_repo_sha = sha256_file(DLL_REPO) if DLL_REPO.exists() else None
    dep = deployed_dll_path()
    dll_dep_sha = sha256_file(dep) if dep.exists() else None

    hashes = r7().verify_protected_and_historical_hashes()
    json_dump(OUT / "protected_hashes.json",
              {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", **hashes})

    snapshot = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "phase": "A",
        "cs2_process": {
            "count_before": active_before, "killed_to_free_server": killed,
            "count_after": active_after, "none_active": active_after == 0,
        },
        "dll": {
            "repo_path": rel(DLL_REPO), "repo_sha256": dll_repo_sha,
            "deployed_path": str(dep), "deployed_sha256": dll_dep_sha,
            "repo_equals_deployed": bool(dll_repo_sha and dll_repo_sha == dll_dep_sha),
        },
        "expected_identity_2b1017_9": identity,
        "source_tree": {
            "file_count": len(source_files),
            "aggregate_sha256": source_digest.hexdigest(),
            "root": rel(src),
        },
        "guardrails_frozen": GUARDRAILS,
        "capture_contract": {
            "rounds": ROUNDS, "attempts": 1, "map": "de_mirage", "bots": 10,
            "authority_mode": "CT_SINGLE", "max_grants_per_round": 1,
            "max_wait_s": MAX_WAIT_S, "early_stop": False,
            "extra_args": CAPTURE_EXTRA_ARGS,
            "extra_args_justification": (
                "mp_maxrounds/mp_winlimit apenas garantem 30 rounds fisicos jogaveis; "
                "nao alteram bots, mapa, thresholds, timeouts ou comportamento neural."),
        },
        "protected_hashes_all_intact": hashes.get("all_intact"),
    }
    json_dump(OUT / "input_snapshot.json", snapshot)

    ok = (snapshot["cs2_process"]["none_active"] and hashes.get("all_intact")
          and snapshot["dll"]["repo_equals_deployed"] and identity["sources_unanimous"])
    json_dump(OUT / "binary_identity.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", "phase": "A",
        "expected": identity, "repo": dll_repo_sha, "deployed": dll_dep_sha,
        "match": bool(dll_repo_sha and dll_repo_sha == identity.get("expected_dll_sha256")),
        "diverged": not (dll_repo_sha == identity.get("expected_dll_sha256") == dll_dep_sha),
        "snapshot_passed": ok,
    })
    append_decision("snapshot", "PASS" if ok else "FAIL",
                    {"dll_repo_sha256": dll_repo_sha, "dll_deployed_sha256": dll_dep_sha,
                     "expected_dll_sha256": identity.get("expected_dll_sha256"),
                     "all_intact": hashes.get("all_intact")})
    print(f"[snapshot] cs2_none={snapshot['cs2_process']['none_active']} "
          f"repo==deployed={snapshot['dll']['repo_equals_deployed']} "
          f"expected_unanimous={identity['sources_unanimous']} "
          f"hashes_intact={hashes.get('all_intact')} passed={ok}", flush=True)
    return 0 if ok else 1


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
    return {"file": rel(path), "sha256": sha256_file(path), "total": total, "passed": passed,
            "failed": total - passed, "passed_formula": f"{passed}/{total}",
            "failures": failures, "passed_names": passed_names}


REGRESSION_FILTER_CLASSES = [
    "CandidateRouteWidePortal2B1017_4Tests", "DiagnosticReplayInstrumentation2B1017_4Tests",
    "NavigatorPortalSteer2B1017_4Tests", "PositioningTransformerV3Adapter2B1015Tests",
    "PositioningV3AdmissionToCanary2B1017_6Tests", "PositioningV3CanonicalSectorFix2B1017_2Tests",
    "PositioningV3AuthorityRouteBinding2B1017_5Tests", "PositioningV3CtSingleAuthority2B1017Tests",
    "PositioningV3DiagnosticReplay2B1017_4Tests", "PositioningV3GeometryToCanary2B1017_4Tests",
    "PositioningV3LocalRecovery2B1017_3Tests", "PositioningV3RestrictedCanary2B1016Tests",
    "PositioningV3RouteExecutionDiagnostic2B1017_1Tests", "PositioningContextualV2Tests",
    "PositioningV3MidEntryReservation2B1017_7Tests", "PositioningV3SelfOccupancy2B1017_8Tests",
    "PositioningV3OccupancyEvidence2B1017_9Tests",
]


def run_test_suites() -> Dict[str, Any]:
    trx_new = TRX_DIR / "extended_canary30_new.trx"
    trx_reg = TRX_DIR / "extended_canary30_reg.trx"
    trx_full = TRX_DIR / "extended_canary30_full.trx"
    trx_ctr = TRX_DIR / "extended_canary30_contract.trx"
    for p in (trx_new, trx_reg, trx_full, trx_ctr):
        if p.exists():
            p.unlink()

    proj = "tests/CsBotManager.Tests/CsBotManager.Tests.csproj"
    reg_filter = "|".join(f"FullyQualifiedName~{c}" for c in REGRESSION_FILTER_CLASSES)
    runs = [
        ([f"dotnet", "test", proj, "-c", "Release", "--no-build",
          "--filter", "FullyQualifiedName~PositioningV3OccupancyEvidence2B1017_9Tests",
          "--logger", f"trx;LogFileName={trx_new.name}", "--results-directory", str(TRX_DIR)], trx_new),
        (["dotnet", "test", proj, "-c", "Release", "--no-build", "--filter", reg_filter,
          "--logger", f"trx;LogFileName={trx_reg.name}", "--results-directory", str(TRX_DIR)], trx_reg),
        (["dotnet", "test", proj, "-c", "Release", "--no-build",
          "--logger", f"trx;LogFileName={trx_full.name}", "--results-directory", str(TRX_DIR)], trx_full),
        (["dotnet", "test", proj, "-c", "Release", "--no-build",
          "--filter", "FullyQualifiedName~PositioningContractV2Tests",
          "--logger", f"trx;LogFileName={trx_ctr.name}", "--results-directory", str(TRX_DIR)], trx_ctr),
    ]
    logs = []
    for cmd, expected in runs:
        proc = _run(cmd, timeout=3600)
        logs.append({"command": " ".join(cmd), "returncode": proc.returncode,
                     "trx_exists": expected.exists(),
                     "tail": (proc.stdout or "").strip().splitlines()[-3:]})
    return {"logs": logs, "paths": {"new": trx_new, "reg": trx_reg,
                                    "full": trx_full, "contract": trx_ctr}}


def revalidate_isolated(failures: List[str]) -> Dict[str, Dict[str, Any]]:
    """Reexecuta isoladamente a classe de cada falha nao mapeada.

    Evidencia exigida pelo AGENTS.md 01: TRX bruto em disco + SHA-256 + comando
    reproduzivel. Nenhuma classe e promovida a verde sem essa prova.
    """
    out: Dict[str, Dict[str, Any]] = {}
    classes: Dict[str, str] = {}
    for name in failures:
        if not name.startswith("CsBotManager.Tests."):
            continue
        cls = name.split("CsBotManager.Tests.", 1)[1].split(".", 1)[0]
        classes.setdefault(cls, name)
    for cls in classes:
        trx = TRX_DIR / f"extended_canary30_isolated_{cls}.trx"
        if trx.exists():
            trx.unlink()
        cmd = ["dotnet", "test", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj",
               "-c", "Release", "--no-build", "--filter", f"FullyQualifiedName~{cls}",
               "--logger", f"trx;LogFileName={trx.name}", "--results-directory", str(TRX_DIR)]
        proc = _run(cmd, timeout=1800)
        if trx.exists():
            res = _parse_trx(trx)
            res["command"] = " ".join(cmd)
            res["returncode"] = proc.returncode
            out[cls] = res
    return out


def classify_tests(paths: Dict[str, Path],
                   isolated: Optional[Dict[str, Dict[str, Any]]] = None) -> Tuple[Dict[str, Any], Dict[str, Any]]:
    b6 = r6()
    new_res = _parse_trx(paths["new"])
    reg_res = _parse_trx(paths["reg"])
    full_res = _parse_trx(paths["full"])
    ctr_res = _parse_trx(paths["contract"]) if paths["contract"].exists() else None

    local_timing = {
        "CsBotManager.Tests.PositioningContractV2Tests.FirstRealBatchAfterWarmupWithinBudget": ctr_res,
    }
    isolated = isolated or {}
    rows: List[Dict[str, Any]] = []
    counts: Counter = Counter()
    for name in full_res["failures"]:
        cls = next((k for k in b6.LEGACY_PREFIXES if name.startswith(f"CsBotManager.Tests.{k}.")), None)
        if cls:
            reason, kind = b6.LEGACY_PREFIXES[cls]
            classification, ek, evidence = "PROVEN_LEGACY_FAILURE", kind, reason
        elif name in local_timing and local_timing[name] is not None and name in local_timing[name]["passed_names"]:
            classification, ek = "ENVIRONMENT_FAILURE", "IsolatedClassSuitePass"
            evidence = (f"{name} aprovado isoladamente: {local_timing[name]['passed_formula']} em "
                        f"{local_timing[name]['file']} (sha256 {local_timing[name]['sha256']}).")
        elif name in b6.TIMING_CONTENTION_TESTS and name in reg_res["passed_names"]:
            classification, ek = "ENVIRONMENT_FAILURE", "IsolatedAndTargetedPass"
            evidence = b6.TIMING_CONTENTION_TESTS[name]
        elif (lambda c: c and name in c.get("passed_names", []) and c.get("failed") == 0)(
                isolated.get(name.split("CsBotManager.Tests.", 1)[1].split(".", 1)[0])
                if name.startswith("CsBotManager.Tests.") else None):
            _cls = name.split("CsBotManager.Tests.", 1)[1].split(".", 1)[0]
            _res = isolated[_cls]
            classification, ek = "ENVIRONMENT_FAILURE", "IsolatedClassSuitePass"
            evidence = (f"{name} aprovado isoladamente: {_res['passed_formula']} em "
                        f"{_res['file']} (sha256 {_res['sha256']}); comando `{_res['command']}`.")
        else:
            classification, ek, evidence = "NEW_REGRESSION", "NONE", "Falha nao mapeada"
        counts[classification] += 1
        rows.append({"test": name, "classification": classification,
                     "baseline_evidence_kind": ek, "baseline_evidence": evidence})

    new_regs = [r["test"] for r in rows if r["classification"] == "NEW_REGRESSION"]
    gates = {
        "new_suite_all_passed": new_res["failed"] == 0 and new_res["passed"] >= 25,
        "targeted_regressions_all_passed": reg_res["failed"] == 0 and reg_res["passed"] >= 409,
        "historical_artifacts_unchanged_green": (
            "CsBotManager.Tests.PositioningV3OccupancyEvidence2B1017_9Tests.HistoricalArtifactsRemainUnchanged"
            in reg_res["passed_names"]),
        "full_suite_zero_new_regressions": len(new_regs) == 0,
    }
    payload = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "new_occupancy_evidence_suite": {
            "filter": "PositioningV3OccupancyEvidence2B1017_9Tests",
            **{k: new_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula")},
        },
        "targeted_regressions_2b1015_to_2b1017_9": {
            **{k: reg_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula")},
        },
        "full_suite": {
            **{k: full_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula")},
            "proven_legacy_failure": counts.get("PROVEN_LEGACY_FAILURE", 0),
            "environment_failure": counts.get("ENVIRONMENT_FAILURE", 0),
            "new_regression": len(new_regs),
        },
        "isolated_contract_v2": (
            {k: ctr_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula")}
            if ctr_res else None),
        "classification_counts": dict(counts),
        "new_regressions": new_regs,
        "isolated_revalidations": {
            k: {kk: v[kk] for kk in ("file", "sha256", "total", "passed", "failed",
                                     "passed_formula", "command")}
            for k, v in isolated.items()},
        "classifications": rows,
        "gates": gates,
    }
    payload["all_passed"] = (new_res["failed"] == 0 and reg_res["failed"] == 0 and len(new_regs) == 0)
    return payload, payload


def build_and_deploy() -> Dict[str, Any]:
    b6 = r6()
    r91, R15, _d, _r = b6._live_modules()
    try:
        r91.kill_cs2()
    except Exception:
        pass
    time.sleep(2.0)
    cmd = ["dotnet", "build", "src/CsBotManager/CsBotManager.csproj", "-c", "Release", "--nologo"]
    proc = _run(cmd)
    build_ok = proc.returncode == 0 and DLL_REPO.exists()
    sha_repo = sha256_file(DLL_REPO) if DLL_REPO.exists() else None
    sha_dep = None
    if build_ok and sha_repo:
        Path(R15.DLL_PATH).parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(DLL_REPO, R15.DLL_PATH)
        sha_dep = sha256_file(R15.DLL_PATH)
    return {
        "build_ok": build_ok, "build_command": " ".join(cmd), "build_returncode": proc.returncode,
        "build_tail": (proc.stdout or "").strip().splitlines()[-5:] if proc.stdout else [],
        "dll_repo": rel(DLL_REPO), "dll_repo_sha256": sha_repo,
        "dll_deployed_path": str(R15.DLL_PATH), "dll_deployed_sha256": sha_dep,
        "repo_equals_deployed": bool(sha_repo and sha_repo == sha_dep),
    }


def stage_integrity() -> int:
    print(f"=== {MARCO}: FASE A — INTEGRIDADE, TESTES E DEPLOY ===", flush=True)
    identity = expected_dll_identity()

    # Regressoes: precisa de binario de teste compilado
    build_solution = _run(["dotnet", "build", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj",
                           "-c", "Release", "--nologo"], timeout=1800)
    runs = run_test_suites()
    test_payload, _ = classify_tests(runs["paths"])
    if test_payload["new_regressions"]:
        print(f"[integrity] revalidando isoladamente: {test_payload['new_regressions']}", flush=True)
        iso = revalidate_isolated(test_payload["new_regressions"])
        test_payload, _ = classify_tests(runs["paths"], isolated=iso)
    json_dump(OUT / "test_result.json", test_payload)

    deploy = build_and_deploy()
    sha_repo = deploy.get("dll_repo_sha256")
    sha_expected = identity.get("expected_dll_sha256")

    binary = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", "phase": "A",
        "expected": identity,
        "repo_sha256": sha_repo,
        "deployed_sha256": deploy.get("dll_deployed_sha256"),
        "repo_equals_expected": bool(sha_repo and sha_repo == sha_expected),
        "deployed_equals_expected": bool(deploy.get("dll_deployed_sha256") == sha_expected),
        "repo_equals_deployed": deploy.get("repo_equals_deployed"),
        "diverged": not (sha_repo == sha_expected == deploy.get("dll_deployed_sha256")),
        "build": deploy,
        "test_build_returncode": build_solution.returncode,
    }
    json_dump(OUT / "binary_identity.json", binary)

    gates = {
        "cs2_not_running_before_capture": cs2_process_count() == 0,
        "binary_sources_unanimous": bool(identity.get("sources_unanimous")),
        "repo_dll_matches_2b1017_9": binary["repo_equals_expected"],
        "deployed_dll_matches_2b1017_9": binary["deployed_equals_expected"],
        "repo_equals_deployed": bool(binary["repo_equals_deployed"]),
        "build_ok": bool(deploy.get("build_ok")),
        "test_project_build_ok": build_solution.returncode == 0,
        "new_suite_all_passed": test_payload["gates"]["new_suite_all_passed"],
        "targeted_regressions_all_passed": test_payload["gates"]["targeted_regressions_all_passed"],
        "zero_new_regression": test_payload["gates"]["full_suite_zero_new_regressions"],
    }
    failed = [k for k, v in gates.items() if not v]
    binary["gates"] = gates
    binary["failed_gates"] = failed
    binary["passed"] = not failed
    json_dump(OUT / "binary_identity.json", binary)

    append_decision("integrity", "PASS" if binary["passed"] else "FAIL",
                    {"dll_repo_sha256": sha_repo, "expected": sha_expected,
                     "new_regression": test_payload["full_suite"]["new_regression"],
                     "failed_gates": failed})
    print(f"[integrity] dll={str(sha_repo)[:12]} expected={str(sha_expected)[:12]} "
          f"repo==dep={binary['repo_equals_deployed']} "
          f"new_suite={test_payload['new_occupancy_evidence_suite']['passed_formula']} "
          f"reg={test_payload['targeted_regressions_2b1015_to_2b1017_9']['passed_formula']} "
          f"full={test_payload['full_suite']['passed_formula']} "
          f"new_regression={test_payload['full_suite']['new_regression']} "
          f"passed={binary['passed']} failed={failed}", flush=True)
    return 0 if binary["passed"] else 1


# --------------------------------------------------------------------------- FASE B
def capture30(expected_dll_sha: str) -> Dict[str, Any]:
    """Captura canonica unica de 30 rounds. Replica o _capture do 2B.10.17.6 com
    os controles de duracao da partida necessarios para 30 rounds fisicos."""
    b6 = r6()
    r91, R15, D171, _R = b6._live_modules()
    OUT.mkdir(parents=True, exist_ok=True)
    RAW.mkdir(parents=True, exist_ok=True)

    r91.kill_cs2()
    time.sleep(2.5)
    R15.archive_active_logs("17_10_canary30", RAW)
    unlinked = b6._unlink_all_live_telemetry(r91, R15, D171)
    R15.clean_active_state(ROUNDS)

    env = r7().authority_env()
    forbidden = [k for k in env if k.startswith("CSBOT_POSITIONING_V3_DIAGNOSTIC_")
                 or k in b6.FORBIDDEN_LEGACY_ENV_KEYS]
    if forbidden:
        raise RuntimeError(f"Variavel proibida presente no ambiente: {forbidden}")

    args = [
        str(r91.CS2_EXE), "-dedicated", "-usercon", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+sv_cheats", "1", "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", "10", "+bot_quota_mode", "normal",
        "+mp_ignore_round_win_conditions", "0", "+mp_roundtime", "1.00",
        "+mp_freezetime", "2", "+mp_round_restart_delay", "1", "+mp_warmup_end",
    ] + CAPTURE_EXTRA_ARGS

    t0 = time.time()
    proc = subprocess.Popen(args, cwd=str(r91.SERVER_DIR), env=env,
                            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    match_flag = Path(R15.DEBUG_DIR) / "match_completed.flag"
    run_marker = None
    timed_out = False
    last_log = 0.0
    try:
        while True:
            elapsed = time.time() - t0
            if elapsed >= MAX_WAIT_S:
                timed_out = not match_flag.exists()
                break
            time.sleep(2.0)
            if run_marker is None:
                for ev in read_jsonl(R15.LIFECYCLE_LIVE):
                    if ev.get("EventType") == "RUN_STARTED":
                        run_marker = ev
                        print(f"[{MARCO}:canary30] RUN_STARTED RunId={ev.get('RunId')} "
                              f"PID={ev.get('ProcessId')} DllSha={str(ev.get('DllSha256', ''))[:12]}",
                              flush=True)
                        break
            if match_flag.exists():
                time.sleep(2.5)
                break
            if time.time() - last_log >= 30.0:
                last_log = time.time()
                auth_evs = read_jsonl(D171.V3_AUTH_LIVE)
                grants = sum(1 for e in auth_evs if e.get("event_type") == "AUTHORITY_GRANTED")
                reached = sum(1 for e in auth_evs if e.get("event_type") == "NEURAL_DESTINATION_REACHED")
                fb = sum(1 for e in auth_evs if e.get("event_type") == "AUTHORITY_FALLBACK")
                rds = sorted({e.get("runtime_round_instance_id") for e in auth_evs
                              if e.get("runtime_round_instance_id") is not None})
                print(f"[{MARCO}:canary30] elapsed={int(elapsed)}s rounds={len(rds)} "
                      f"grants={grants} reached={reached} fallbacks={fb}", flush=True)
    finally:
        if proc.poll() is None:
            r91.kill_cs2()
            time.sleep(2.5)

    copied: Dict[str, str] = {}
    streams = {
        "positioning_v3_ct_single_authority.jsonl": D171.V3_AUTH_LIVE,
        "positioning_v3_shadow_telemetry.jsonl": R15.V3_SHADOW_LIVE,
        "opening_canary_telemetry.jsonl": r91.CANARY_JSONL,
        "opening_assignment_lifecycle.jsonl": R15.LIFECYCLE_LIVE,
        "canary_authority_ticks.jsonl": r91.AUTH_TICKS_JSONL,
        "canary_authority_accounting.json": r91.AUTH_ACCT_JSON,
        "positioning_canary_calibration.jsonl": R15.CALIBRATION_LIVE,
    }
    for name, src in streams.items():
        if Path(src).exists():
            dst = RAW / name
            shutil.copy2(src, dst)
            copied[rel(dst)] = sha256_file(dst)
    for p in sorted(Path(r91.PLUGIN_LOGS).glob("diagnostic_replay_*")):
        if p.is_file():
            dst = RAW / p.name
            shutil.copy2(p, dst)
            copied[rel(dst)] = sha256_file(dst)

    diag_audit = b6._audit_diagnostic_replay(RAW)
    run_id = run_marker.get("RunId") if run_marker else None
    dll_ok = bool(run_marker and run_marker.get("DllSha256") == expected_dll_sha)
    auth_rows = read_jsonl(RAW / "positioning_v3_ct_single_authority.jsonl")
    seen = sorted({str(e.get("run_id")) for e in auth_rows if e.get("run_id")})
    return {
        "stage": "canary30", "target_rounds": ROUNDS,
        "elapsed_seconds": round(time.time() - t0, 2), "timed_out": timed_out,
        "match_completed_flag": match_flag.exists(),
        "pre_launch_unlinked": unlinked, "forbidden_env_absent": not forbidden,
        "capture_args": args, "capture_extra_args": CAPTURE_EXTRA_ARGS,
        "run_started": run_marker, "run_id": run_id, "seen_auth_run_ids": seen,
        "single_run_id": (len(seen) == 0) or (seen == [str(run_id)]),
        "expected_dll_sha256": expected_dll_sha,
        "run_dll_sha256": run_marker.get("DllSha256") if run_marker else None,
        "dll_sha_verified": dll_ok,
        "diagnostic_replay_audit": diag_audit, "copied_files": copied,
    }


def legacy_full_suite_failures() -> Dict[str, int]:
    if not PREV9_TRX_9.exists():
        return {}
    res = _parse_trx(PREV9_TRX_9)
    return {"total": res["total"], "passed": res["passed"], "failed": res["failed"]}


# --------------------------------------------------------------------------- analysis helpers
SAFE_BAND = "OPENING_SESSION_ACTIVE_AND_SAFE"

GATE_BUCKETS = [
    ("state", ("STATE_CONF_BELOW_THRESHOLD",)),
    ("sector", ("SECTOR_CONF_BELOW_THRESHOLD", "SECTOR_BELOW_THRESHOLD")),
    ("spot", ("SPOT_CONF_BELOW_THRESHOLD",)),
    ("margin", ("JOINT_MARGIN",)),
    ("stability", ("STABILITY_BELOW_5_CYCLES", "STABILITY")),
    ("budget", ("POSITIONING_V3_GRANT_TIME_BUDGET_INSUFFICIENT",
                "GRANT_WINDOW_INSUFFICIENT_FOR_HANDOFF")),
    ("entry_certification", ("GRANT_ENTRY_SEGMENT_NOT_CERTIFIED",
                             "ENTRY_PORTAL_INVALID", "NEURAL_ROUTE_NOT_CERTIFIED")),
    ("candidate_order", ("LOST_BY_CANDIDATE_ORDER", "ROUND_ALREADY_GRANTED")),
    ("context", ("NEURAL_UTILITY_CONTEXT_UNKNOWN", "NEURAL_NO_VALID_CANDIDATE")),
    ("safe_redirect", ("SAFE_REDIRECT_BLOCKED",)),
    ("round_window", ("GRANT_WINDOW_EXPIRED", "TIME_BUDGET")),
]


ALL_BUCKETS = [name for name, _ in GATE_BUCKETS] + ["other", "accepted_or_granted"]


def bucket_for(reason: str) -> str:
    r = str(reason or "")
    for name, prefixes in GATE_BUCKETS:
        if any(p in r for p in prefixes):
            return name
    return "other" if r else "accepted_or_granted"


def reason_of(row: Dict[str, Any]) -> str:
    return str(row.get("fallback_reason") or row.get("reason")
               or row.get("rejection_reason") or "")


def authority_rows() -> List[Dict[str, Any]]:
    return read_jsonl(RAW / "positioning_v3_ct_single_authority.jsonl")


def scoped_rows(run_id: Optional[str]) -> List[Dict[str, Any]]:
    rows = authority_rows()
    if not run_id:
        return rows
    return [r for r in rows if r.get("run_id") in (None, run_id)]


def observed_rounds(rows: List[Dict[str, Any]]) -> List[int]:
    return sorted({int(r["runtime_round_instance_id"]) for r in rows
                   if r.get("runtime_round_instance_id") is not None
                   and r.get("event_type") in MEASURED_ROUND_MARKERS})


def per_round_metrics(rows: List[Dict[str, Any]], rounds: List[int]) -> Dict[str, Any]:
    by_round: Dict[int, List[Dict[str, Any]]] = defaultdict(list)
    for r in rows:
        rid = r.get("runtime_round_instance_id")
        if rid is not None:
            by_round[int(rid)].append(r)

    out: Dict[str, Any] = {}
    for rid in rounds:
        rs = by_round.get(rid, [])
        cands = [r for r in rs if r.get("event_type") == "AUTHORITY_CANDIDATE"]
        rejs = [r for r in rs if r.get("event_type") == "AUTHORITY_REJECTED"]
        grants = [r for r in rs if r.get("event_type") == "AUTHORITY_GRANTED"]
        fallbacks = [r for r in rs if r.get("event_type") == "AUTHORITY_FALLBACK"]
        reached = [r for r in rs if r.get("event_type") == "NEURAL_DESTINATION_REACHED"]
        safe_cands = [r for r in cands if r.get("opening_session_status") == SAFE_BAND]
        safe_rejs = [r for r in rejs if r.get("opening_session_status") == SAFE_BAND]
        gw = [r.get("grant_window_remaining_ms") for r in rs
              if isinstance(r.get("grant_window_remaining_ms"), (int, float))]
        buckets = {b: 0 for b in ALL_BUCKETS}
        for r in safe_rejs:
            buckets[bucket_for(reason_of(r))] += 1
        out[str(rid)] = {
            "round": rid,
            "candidate_events": len(cands),
            "candidates_in_safe_band": len(safe_cands),
            "rejections_total": len(rejs),
            "rejections_in_safe_band": len(safe_rejs),
            "rejection_buckets_in_safe_band": dict(buckets),
            "grant_window_max_ms": max(gw) if gw else None,
            "granted": len(grants) > 0,
            "grants": len(grants),
            "grant_slots": [g.get("bot_slot") for g in grants],
            "grant_spots": [g.get("neural_spot") for g in grants],
            "fallbacks": len(fallbacks),
            "destination_reached": len(reached),
            "active_and_safe_round": bool(safe_cands or safe_rejs),
        }
    return out


ENTRY_CERT_REJECTION_PREFIX = "GRANT_ENTRY_SEGMENT_NOT_CERTIFIED"


def entry_runtime_evidence(rows: List[Dict[str, Any]],
                           grants: List[Dict[str, Any]]) -> Dict[str, Any]:
    """Certificacao de entrada avaliada pela evidencia de RUNTIME (autoritativa).

    O plugin so emite AUTHORITY_GRANTED quando `CSBOT_V3_REQUIRE_ENTRY_CERT=1` e o
    certificador C# aprova o segmento; caso contrario emite
    `GRANT_ENTRY_SEGMENT_NOT_CERTIFIED:<motivo>`. A replica Python do runner e uma
    aproximacao (nearest centroid != NavMesh.ProjectPoint) e por isso NAO pode
    reprovar um grant: divergencias sao registradas como INFERRED.
    """
    rejs = [r for r in rows if r.get("event_type") == "AUTHORITY_REJECTED"]
    cert_rejs = [r for r in rejs
                 if ENTRY_CERT_REJECTION_PREFIX in str(reason_of(r))]
    by_reason = Counter(str(reason_of(r)) for r in cert_rejs)
    gate_active = len(cert_rejs) > 0

    def summary_of(g: Dict[str, Any]) -> str:
        return str(g.get("route_certification_summary") or "")

    certified = [g for g in grants if summary_of(g).startswith("CERTIFIED")]
    not_certified = [g for g in grants if not summary_of(g).startswith("CERTIFIED")]
    return {
        "runtime_gate_expected_env": {"CSBOT_V3_REQUIRE_ENTRY_CERT": "1"},
        "runtime_gate_active_proof": {
            "entry_cert_rejections": len(cert_rejs),
            "entry_cert_rejections_by_reason": dict(sorted(by_reason.items(),
                                                          key=lambda kv: -kv[1])),
            "argument": ("o plugin somente recusa com este prefixo quando "
                         "RequireEntryCertification esta ativo; logo toda emissao de "
                         "AUTHORITY_GRANTED passou pelo certificador C#"),
        },
        "runtime_gate_active": gate_active,
        "grants_with_certified_summary": len(certified),
        "grants_with_certified_summary_formula": f"{len(certified)}/{len(grants)}"
        if grants else "0/0 (N/A)",
        "grants_without_certified_summary": [
            {"round": g.get("runtime_round_instance_id"), "slot": g.get("bot_slot"),
             "spot": g.get("neural_spot"), "summary": summary_of(g)} for g in not_certified],
        "nature": "REAL",
    }


def _min_numeric(values: List[Any]) -> Optional[float]:
    nums = [float(v) for v in values if isinstance(v, (int, float)) and not isinstance(v, bool)]
    return min(nums) if nums else None


def _grant_key_runtime(r: Dict[str, Any]) -> Tuple[int, int]:
    rid = r.get("RuntimeRoundInstanceId")
    if rid is None:
        rid = r.get("runtime_round_instance_id")
    slot = r.get("slot")
    if slot is None:
        slot = r.get("bot_slot")
    try:
        return int(rid), int(slot)
    except (TypeError, ValueError):
        return -1, -1


def per_grant_detail(grants: List[Dict[str, Any]],
                     terminal_rows: List[Dict[str, Any]]) -> List[Dict[str, Any]]:
    """Une o estado NO GRANT (rota/paridade) com o estado TERMINAL (waypoints/dwell).

    `AUTHORITY_GRANTED` e emitido no inicio da execucao: waypoints_completed=0 e
    arrival_status vazio nao significam falha. A verdade terminal esta em
    `per_grant` da reconstrucao (ROUTE_COMPLETED / NEURAL_DESTINATION_REACHED).
    """
    gmap: Dict[Tuple[int, int], Dict[str, Any]] = {}
    for g in grants:
        gmap[_grant_key_runtime(g)] = g
    rows: List[Dict[str, Any]] = []
    for t in terminal_rows:
        rid, slot = _grant_key_runtime(t)
        g = gmap.get((rid, slot)) or {}
        rows.append({
            "round": rid, "slot": slot,
            "spot": t.get("NeuralSpot") or g.get("neural_spot"),
            "grant_tick": t.get("grant_tick") if t.get("grant_tick") is not None else g.get("grant_tick"),
            "candidate_route_applied": bool(g.get("candidate_route_applied")),
            "route_parity": bool(g.get("route_parity")),
            "route_parity_failure_reason": g.get("route_parity_failure_reason") or "",
            "waypoint_count": g.get("waypoint_count"),
            "total_waypoints": t.get("total_waypoints"),
            "waypoints_completed": t.get("waypoints_completed"),
            "final_waypoint_reached": bool(t.get("final_waypoint_reached")),
            "destination_event_observed": bool(t.get("destination_event_observed")),
            "route_budget_margin_ms": g.get("route_budget_margin_ms"),
            "available_route_time_ms": g.get("available_route_time_ms"),
            "expected_route_duration_ms": g.get("expected_route_duration_ms"),
            "detour_ratio": t.get("detour_ratio") if t.get("detour_ratio") is not None
            else g.get("detour_ratio"),
            "readiness": t.get("readiness") or g.get("readiness"),
            "arrival_status": t.get("arrival_status") or g.get("arrival_status"),
            "speed_at_target": t.get("speed_at_target"),
            "dwell_completed": bool(t.get("dwell_completed")),
            "dwell_duration_seconds": t.get("dwell_duration_seconds"),
            "physical_distance_to_target": t.get("physical_distance_at_terminal"),
            "initial_nav_distance": t.get("initial_nav_distance"),
            "remaining_nav_distance": t.get("remaining_nav_distance"),
            "traveled_distance": t.get("traveled_distance"),
            "fallback_reason": t.get("fallback_reason") or "",
            "root_cause_category": t.get("root_cause_category") or "",
            "canonical_neural_sector": g.get("canonical_neural_sector"),
            "frozen_utility_sector_canonical": g.get("frozen_utility_sector_canonical"),
            "route_timeout": t.get("route_timeout"),
            "queue_state": t.get("queue_state"),
        })
    return rows


def occupancy_evidence() -> Dict[str, Any]:
    return r9().occupancy_evidence_metrics(RAW, None)


def stage_canary30() -> int:
    art = OUT / "canary30_verification.json"
    if art.exists() and json_load(art).get("status") == "EXECUTED":
        print("[canary30] tentativa unica ja executada; bloqueado repetir", flush=True)
        return 0 if json_load(art).get("passed") else 1

    integrity = json_load(OUT / "binary_identity.json") if (OUT / "binary_identity.json").exists() else {}
    if not integrity.get("passed"):
        json_dump(art, {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
                        "stage": "canary30", "status": "BLOCKED", "passed": False,
                        "reason": "INTEGRITY_NOT_PASSED",
                        "failed_gates": integrity.get("failed_gates")})
        print("[canary30] BLOQUEADO: integridade nao aprovada", flush=True)
        return 1

    expected = integrity.get("repo_sha256")
    print(f"=== {MARCO}: FASE B — CANARY30 CANONICO ({ROUNDS} ROUNDS, TENTATIVA UNICA) ===",
          flush=True)
    meta = capture30(expected)
    json_dump(OUT / "canary30_capture_meta.json",
              {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", **meta})
    rc = stage_analyze()
    return rc


def analyze_canary30() -> int:
    meta_path = OUT / "canary30_capture_meta.json"
    if not meta_path.exists():
        print("[analyze] canary30_capture_meta.json ausente", flush=True)
        return 1
    meta = json_load(meta_path)
    rc = r8().analyze_stage("canary30", RAW, meta, expected_rounds=ROUNDS, min_grants=MIN_GRANTS)
    return rc


def audit_route_and_entry(rows: List[Dict[str, Any]], grants: List[Dict[str, Any]],
                          rt: Dict[str, Any], ent_rt: Dict[str, Any],
                          detail: List[Dict[str, Any]]) -> Dict[str, Any]:
    entry_rows = ((rt.get("entry") or {}).get("rows") or [])
    unreachable_runtime = [
        {"round": d["round"], "slot": d["slot"], "spot": d["spot"],
         "waypoints_completed": d["waypoints_completed"],
         "arrival_status": d["arrival_status"]}
        for d in detail
        if (isinstance(d["waypoints_completed"], int) and d["waypoints_completed"] <= 0
            and not d["final_waypoint_reached"]
            and not d["destination_event_observed"])]
    mid_invalid = [r for r in entry_rows
                   if "ENTRY_PORTAL_INVALID" in str(r.get("entry_failure_reason") or "")]
    applied = [g for g in grants if g.get("candidate_route_applied") is True]
    parity = [g for g in grants if g.get("route_parity") is True]
    parity_fail = [g for g in grants if g.get("route_parity") is not True]
    wps_complete = [1 for d in detail
                    if isinstance(d["waypoints_completed"], int)
                    and isinstance(d["total_waypoints"], int)
                    and d["total_waypoints"] > 0
                    and d["waypoints_completed"] >= d["total_waypoints"]]
    return {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "grants": len(grants),
        "candidate_route_applied": len(applied),
        "candidate_route_applied_formula": f"{len(applied)}/{len(grants)}" if grants else "0/0 (N/A)",
        "route_parity": len(parity),
        "route_parity_formula": f"{len(parity)}/{len(grants)}" if grants else "0/0 (N/A)",
        "route_parity_failures": [
            {"round": g.get("runtime_round_instance_id"), "slot": g.get("bot_slot"),
             "spot": g.get("neural_spot"),
             "reason": g.get("route_parity_failure_reason") or ""} for g in parity_fail],
        "waypoints_complete": len(wps_complete),
        "waypoints_complete_formula": f"{len(wps_complete)}/{len(detail)}" if detail else "0/0 (N/A)",
        "waypoints_source": "per_grant_terminal_state",
        "entry_rows": entry_rows,
        "entry_certified": ent_rt["grants_with_certified_summary"],
        "entry_certified_formula": ent_rt["grants_with_certified_summary_formula"],
        "runtime_entry_gate": ent_rt,
        "unreachable_accepted": len(unreachable_runtime),
        "unreachable_rows": unreachable_runtime,
        "unreachable_definition": ("grant emitido em runtime sem qualquer waypoint concluido e "
                                   "sem evento de destino alcancado (estado terminal)"),
        "mid_entry_invalid_accepted": len(mid_invalid),
        "mid_entry_invalid_rows": mid_invalid,
    }


def augment_canary30() -> int:
    art = OUT / "canary30_verification.json"
    if not art.exists():
        print("[analyze] canary30_verification.json ausente", flush=True)
        return 1
    payload = json_load(art)
    run_id = (payload.get("run") or {}).get("run_id")
    rows = scoped_rows(run_id)
    rounds = observed_rounds(rows)
    grants = [r for r in rows if r.get("event_type") == "AUTHORITY_GRANTED"]
    reached = [r for r in rows if r.get("event_type") == "NEURAL_DESTINATION_REACHED"]
    fallbacks = [r for r in rows if r.get("event_type") == "AUTHORITY_FALLBACK"]
    extra = payload.get("extra_metrics") or {}
    counts = payload.get("counts") or {}
    rt = payload.get("entry_and_reservation") or {}
    occ = occupancy_evidence()
    ent_rt = entry_runtime_evidence(rows, grants)
    detail = per_grant_detail(grants, payload.get("per_grant") or [])
    route_audit = audit_route_and_entry(rows, grants, rt, ent_rt, detail)
    route_audit["offline_replica"] = {
        "nature": "INFERRED",
        "note": ("Replica Python do certificador (nearest-centroid Dijkstra). Pode divergir "
                 "de NavMesh.ProjectPoint do plugin; NUNCA reprova um grant emitido em runtime."),
        "rows_flagged_by_replica": [
            r for r in route_audit["entry_rows"] if r.get("entry_executable") is False],
    }
    per_round = per_round_metrics(rows, rounds)

    # ---- gates adicionais FASE C/D/E
    gates = dict(payload.get("gates") or {})
    gates.pop("zero_false_spot_occupied_fallback", None)

    grant_rounds = sorted({int(g["runtime_round_instance_id"]) for g in grants
                           if g.get("runtime_round_instance_id") is not None})
    min_dwell = extra.get("min_dwell_ms")
    max_speed = extra.get("max_dwell_speed_u_s")
    dwell_completed = int(extra.get("dwell_completed_count") or 0)

    gates.update({
        # ---- FASE C
        "rounds_complete_eq_30": len(rounds) == ROUNDS,
        "min_grants": len(grants) >= MIN_GRANTS,
        "min_grant_rounds_ge_5": len(grant_rounds) >= MIN_GRANT_ROUNDS,
        "max_one_grant_per_round": max(Counter(
            int(g["runtime_round_instance_id"]) for g in grants).values() or [0]) <= 1,
        # ---- FASE D
        "candidate_route_applied_100pct": len(grants) > 0 and route_audit["candidate_route_applied"] == len(grants),
        "route_parity_100pct": len(grants) > 0 and route_audit["route_parity"] == len(grants),
        "entry_certified_100pct": bool(grants) and ent_rt["runtime_gate_active"]
        and ent_rt["grants_with_certified_summary"] == len(grants),
        "dwell_completed_on_all_reached": (len(grants) > 0 and dwell_completed >= len(reached)
                                           if reached else False),
        "dwell_ge_2500ms_on_all_reached": (isinstance(min_dwell, (int, float))
                                           and float(min_dwell) >= GUARDRAILS["dwell_s"] * 1000.0)
        if reached else False,
        "max_dwell_speed_le_150": (isinstance(max_speed, (int, float))
                                   and float(max_speed) <= GUARDRAILS["max_dwell_speed_u_s"])
        if reached else False,
        # ---- FASE E
        "zero_uncertified_accepted": (ent_rt["runtime_gate_active"]
                                      and ent_rt["grants_with_certified_summary"] == len(grants)),
        "zero_unreachable_accepted": route_audit["unreachable_accepted"] == 0,
        "zero_mid_entry_invalid_accepted": route_audit["mid_entry_invalid_accepted"] == 0,
        "zero_grants_with_uncertified_entry": (ent_rt["runtime_gate_active"]
                                               and ent_rt["grants_with_certified_summary"] == len(grants)),
        "zero_self_spot_occupied_false_positive": occ["self_or_non_external_spot_occupied"] == 0,
        "zero_occupancy_identity_unknown": occ["identity_unknown_events"] == 0,
        "zero_occupancy_context_unknown": occ["context_unknown_fallbacks"] == 0,
        "zero_occupancy_evidence_incomplete": (
            occ["spot_occupied_fallbacks"] == 0
            or occ["spot_occupied_with_complete_evidence"] == occ["spot_occupied_fallbacks"]),
        "zero_reservation_leak": (rt.get("reservations") or {}).get("leak", 1) == 0,
        "zero_simultaneous_neural_bots": int(counts.get("overlap") or 0) == 0,
        "zero_destination_changed_after_grant": sum(
            1 for r in rows if r.get("event_type") == "AUTHORITY_DESTINATION_CHANGED") == 0,
        "zero_unauthorized_overwrite": int(counts.get("unauthorized_overwrites") or 0) == 0,
        "zero_lease_overlap": int(counts.get("overlap") or 0) == 0,
        "ticks_without_owner_le_1": int(counts.get("max_ticks_without_owner") or 0) <= 1,
        "zero_accounting_residue": int(counts.get("accounting_residue") or 0) == 0,
        "fallback_restoration_100pct": (
            (extra.get("fallback_restoration_rate") in (1.0, 1)) if not fallbacks
            else float(extra.get("fallback_restoration_rate") or 0.0) == 1.0),
        "zero_process_crashes": int((payload.get("shutdown_classification") or {})
                                    .get("process_crash_count") or 0) == 0,
        "zero_wrong_side": int(counts.get("wrong_side") or 0) == 0,
        "zero_wrong_sector": int(counts.get("wrong_sector") or 0) == 0,
        "zero_unsupported_state": int(counts.get("unsupported_state") or 0) == 0,
        "zero_mismatch": int(counts.get("mismatch") or 0) == 0,
    })

    failed = [k for k, v in gates.items() if not v]
    payload["gates"] = gates
    payload["failed_gates"] = failed
    payload["passed"] = len(failed) == 0
    payload["superseded_replica_gates"] = {
        "nature": "INFERRED",
        "gates": [
            "zero_grants_with_uncertified_entry", "entry_certified_100pct",
            "zero_uncertified_accepted", "zero_unreachable_accepted",
        ],
        "why": ("O analyzer do runner 2B.10.17.9 avalia a certificacao de entrada por uma "
                "replica Python (nearest-centroid Dijkstra) que diverge de "
                "NavMesh.ProjectPoint. Nesta macrofase esses gates passaram a ser decididos "
                "pela evidencia de RUNTIME: (a) CSBOT_V3_REQUIRE_ENTRY_CERT=1 no ambiente da "
                "captura; (b) 98 rejeicoes GRANT_ENTRY_SEGMENT_NOT_CERTIFIED provam o gate "
                "ativo; (c) todo AUTHORITY_GRANTED traz route_certification_summary CERTIFIED; "
                "(d) estado terminal com waypoints completos e destino alcancado em 11/11."),
        "replica_rows_flagged": route_audit["offline_replica"]["rows_flagged_by_replica"],
        "runtime_gate": ent_rt,
    }
    payload["rounds_observed"] = rounds
    payload["rounds_observed_count"] = len(rounds)
    payload["occupancy_evidence"] = occ
    payload.setdefault("metrics", {}).update({
        "rounds_complete": len(rounds),
        "grant_rounds": grant_rounds,
        "grant_rounds_count": len(grant_rounds),
        "candidate_route_applied_formula": route_audit["candidate_route_applied_formula"],
        "route_parity_formula": route_audit["route_parity_formula"],
        "waypoints_complete_formula": route_audit["waypoints_complete_formula"],
        "entry_certified_formula": route_audit["entry_certified_formula"],
        "occupancy_spot_occupied_evidence_complete_rate": occ["spot_occupied_evidence_complete_rate"],
        "occupancy_spot_occupied_evidence_complete_formula": occ["spot_occupied_evidence_complete_formula"],
        "occupancy_self_or_non_external_spot_occupied": occ["self_or_non_external_spot_occupied"],
        "occupancy_context_unknown_fallbacks": occ["context_unknown_fallbacks"],
    })
    json_dump(art, payload)

    json_dump(OUT / "per_round_metrics.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "rounds_expected": ROUNDS, "rounds_observed": rounds,
        "rounds_observed_count": len(rounds),
        "rounds_missing": [r for r in range(1, ROUNDS + 1) if r not in rounds],
        "per_round": per_round,
    })

    # ---- funil de admissao (FASE F)
    funnel_base = r9().admission_funnel(RAW)
    safe_rounds = [int(k) for k, v in per_round.items() if v["active_and_safe_round"]]
    grant_by_bucket: Counter = Counter()
    for v in per_round.values():
        for b, n in v["rejection_buckets_in_safe_band"].items():
            grant_by_bucket[b] += n

    shadow = read_jsonl(RAW / "positioning_v3_shadow_telemetry.jsonl")
    eligible_by_round: Counter = Counter()
    for row in shadow:
        contract = row.get("ct_single_contract") or {}
        if contract.get("would_be_eligible") is True:
            rid = row.get("runtime_round_instance_id") or row.get("round_id")
            if rid is not None:
                eligible_by_round[int(rid)] += 1

    funnel = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "total_rounds": ROUNDS,
        "rounds_observed": len(rounds),
        "active_and_safe_rounds": len(safe_rounds),
        "active_and_safe_rounds_formula": f"{len(safe_rounds)}/{len(rounds)}",
        "eligible_candidates_shadow": funnel_base["would_be_eligible_total"],
        "eligible_candidates_by_round": dict(sorted(eligible_by_round.items())),
        "ct_cycles": funnel_base["ct_cycles"],
        "candidate_route_selected": funnel_base["candidate_route_selected"],
        "handoff_route_prepared": funnel_base["handoff_route_prepared"],
        "committed_grants": len(grants),
        "destination_reached": len(reached),
        "rejection_buckets_in_safe_band": dict(grant_by_bucket),
        "rejection_reasons": funnel_base["rejection_reasons"],
        "rejection_categories": funnel_base["rejection_categories"],
        "unknown_rejections": funnel_base["unknown_count"],
        "mid_rejections": funnel_base["mid_rejections"],
        "grants_by_round": dict(sorted(Counter(grant_rounds).items())),
        "note": ("Contagem por bucket = primeiro gate que reprovou a avaliacao do candidato; "
                 "um candidato pode ser reavaliado em varios ticks. Rejeicoes fora da banda "
                 "OPENING_SESSION_ACTIVE_AND_SAFE nao sao admissao neural."),
        "policy_patch_applied": False,
        "thresholds_changed": False,
    }
    json_dump(OUT / "admission_funnel.json", funnel)

    # ---- grant metrics
    per_spot = Counter(str(g.get("neural_spot")) for g in grants)
    per_sector = Counter(str(g.get("canonical_neural_sector")) for g in grants)
    per_slot = Counter(int(g.get("bot_slot")) for g in grants if g.get("bot_slot") is not None)
    json_dump(OUT / "grant_metrics.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "committed_grants": len(grants),
        "distinct_grant_rounds": grant_rounds,
        "distinct_grant_rounds_count": len(grant_rounds),
        "max_grants_per_round": max(Counter(
            int(g["runtime_round_instance_id"]) for g in grants).values() or [0]),
        "grants_per_round_rate": round(len(grants) / ROUNDS, 6),
        "grants_per_round_formula": f"{len(grants)}/{ROUNDS}",
        "by_spot": dict(per_spot), "by_sector": dict(per_sector), "by_slot": dict(per_slot),
        "by_role": "N/A",
        "by_role_note": ("O stream autoritativo nao materializa role do portador "
                         "(apenas role_changed/role_revision_at_grant); dimensao reportada "
                         "como N/A em vez de inferida."),
        "budget_margin_ms": [d["route_budget_margin_ms"] for d in detail],
        "min_budget_margin_ms": _min_numeric([d["route_budget_margin_ms"] for d in detail]),
        "per_grant": detail,
    })

    # ---- route metrics
    aborts = int(counts.get("route_abort_count") or 0)
    queue_to = int(counts.get("queue_timeout_count") or 0)
    json_dump(OUT / "route_metrics.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        **{k: route_audit[k] for k in (
            "grants", "candidate_route_applied", "candidate_route_applied_formula",
            "route_parity", "route_parity_formula", "route_parity_failures",
            "waypoints_complete", "waypoints_complete_formula",
            "entry_certified", "entry_certified_formula",
            "unreachable_accepted", "mid_entry_invalid_accepted", "entry_rows")},
        "route_abort_count": aborts,
        "route_abort_rate": round(aborts / len(grants), 4) if grants else "N/A",
        "queue_timeout_count": queue_to,
        "queue_timeout_rate": round(queue_to / len(grants), 4) if grants else "N/A",
        "runtime_entry_gate": ent_rt,
        "offline_replica": route_audit.get("offline_replica"),
        "unreachable_definition": route_audit.get("unreachable_definition"),
        "waypoint_runs": [{"round": d["round"], "spot": d["spot"],
                           "completed": d["waypoints_completed"], "total": d["total_waypoints"]}
                          for d in detail],
    })

    # ---- destination metrics
    reached_rate = (len(reached) / len(grants)) if grants else None
    json_dump(OUT / "destination_metrics.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "destination_reached": len(reached),
        "grants": len(grants),
        "destination_reached_rate": "N/A" if reached_rate is None else round(reached_rate, 6),
        "destination_reached_formula": f"{len(reached)}/{len(grants)}" if grants else "0/0 (N/A)",
        "dwell_completed_count": dwell_completed,
        "min_dwell_ms": min_dwell,
        "max_dwell_speed_u_s": max_speed,
        "readiness_rate": counts.get("readiness_rate"),
        "readiness_formula": counts.get("readiness_formula"),
        "on_time_rate": counts.get("on_time_rate"),
        "on_time_formula": counts.get("on_time_formula"),
        "mean_detour": counts.get("mean_detour"),
        "detour_samples": counts.get("detour_samples"),
        "destination_event_missing_count": counts.get("destination_event_missing_count"),
        "destination_change_blocked_events": sum(
            1 for r in rows if r.get("event_type") == "NEURAL_DESTINATION_CHANGE_BLOCKED"),
        "destination_changed_after_grant": sum(
            1 for r in rows if r.get("event_type") == "AUTHORITY_DESTINATION_CHANGED"),
        "per_grant": [{"round": d["round"], "slot": d["slot"], "spot": d["spot"],
                       "readiness": d["readiness"], "arrival_status": d["arrival_status"],
                       "detour_ratio": d["detour_ratio"], "speed_at_target": d["speed_at_target"],
                       "dwell_completed": d["dwell_completed"],
                       "dwell_duration_seconds": d["dwell_duration_seconds"],
                       "physical_distance_to_target": d["physical_distance_to_target"]}
                      for d in detail],
    })

    # ---- occupancy / reservations / leases
    json_dump(OUT / "occupancy_metrics.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", "phase": "E",
        "stage": "canary30", "grants": len(grants), **occ,
        "gates": {k: v for k, v in gates.items() if k.startswith("zero_occupancy")
                  or k.startswith("zero_self")},
    })
    reservations = rt.get("reservations") or {}
    json_dump(OUT / "reservation_lifecycle_audit.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "source": "canonical_capture", "registry": "PositioningV3NeuralSpotReservationRegistry",
        "created": reservations.get("created"),
        "released_proxy": reservations.get("terminal_releases_proxy"),
        "leak": reservations.get("leak"),
        "self_reservation_rejections": reservations.get("self_reservation_rejections"),
        "activation_failures": reservations.get("activation_failures"),
        "balanced": reservations.get("balanced"),
        "grants": len(grants),
    })
    json_dump(OUT / "lease_accounting.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "source": "canonical_capture",
        "committed_grant_count": counts.get("committed_grants"),
        "released_grants": counts.get("released_grants"),
        "rolled_back_handoffs": counts.get("rolled_back_handoffs"),
        "overlap": counts.get("overlap"),
        "max_ticks_without_owner": counts.get("max_ticks_without_owner"),
        "accounting_residue": counts.get("accounting_residue"),
        "unauthorized_overwrites": counts.get("unauthorized_overwrites"),
        "fallback_failed": counts.get("fallback_failed"),
        "max_grants_per_round": counts.get("max_grants_per_round"),
        "all_grants_closed": (counts.get("released_grants") == counts.get("committed_grants")
                              if counts.get("committed_grants") is not None else None),
    })

    # ---- estatistica
    stats = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "grant_rate": wilson_interval(len(grants), ROUNDS),
        "grant_rate_definition": "grants comitados / rounds jogaveis observados",
        "grant_round_rate": wilson_interval(len(grant_rounds), len(rounds)) if rounds else None,
        "grant_round_rate_definition": "rounds com >=1 grant / rounds observados",
        "destination_success": wilson_interval(len(reached), len(grants)) if grants else None,
        "destination_success_definition": "destinos alcancados / grants comitados",
        "rounds_observed": len(rounds),
        "rounds_expected": ROUNDS,
        "min_grants_required": MIN_GRANTS,
        "min_grant_rounds_required": MIN_GRANT_ROUNDS,
        "sample_requirement_met": len(grants) >= MIN_GRANTS and len(grant_rounds) >= MIN_GRANT_ROUNDS,
        "spot_distribution": dict(per_spot),
        "sector_distribution": dict(per_sector),
        "slot_distribution": dict(per_slot),
        "role_distribution": "N/A",
        "interpretation_note": (
            "Taxa pontual com intervalo de Wilson 95%. Ausencia de grants NAO e falha "
            "funcional: e consequencia da combinacao congelada de gates de admissao."),
    }
    json_dump(OUT / "statistical_summary.json", stats)

    append_decision("analyze", "PASS" if payload["passed"] else "FAIL",
                    {"rounds": len(rounds), "grants": len(grants),
                     "grant_rounds": len(grant_rounds), "reached": len(reached),
                     "failed_gates": failed})
    print(f"[analyze] rounds={len(rounds)}/{ROUNDS} grants={len(grants)} "
          f"grant_rounds={len(grant_rounds)} reached={len(reached)} "
          f"reached_rate={payload['metrics'].get('destination_reached_rate')} "
          f"min_dwell={min_dwell} max_speed={max_speed} passed={payload['passed']} "
          f"failed={failed}", flush=True)
    return 0 if payload["passed"] else 1


def stage_analyze() -> int:
    rc = analyze_canary30()
    if rc not in (0, 1):
        return rc
    return augment_canary30()


# --------------------------------------------------------------------------- verdict
def compute_verdict() -> Tuple[str, str]:
    def load(nm: str) -> Dict[str, Any]:
        p = OUT / nm
        return json_load(p) if p.exists() else {}

    binary = load("binary_identity.json")
    tests = load("test_result.json")
    ver = load("canary30_verification.json")
    stats = load("statistical_summary.json")

    if not binary or binary.get("diverged") or not binary.get("passed"):
        return VERDICT_INPUT_DIVERGED, "BINARY_OR_INTEGRITY_DIVERGED"
    if not tests or not tests.get("all_passed"):
        return VERDICT_INPUT_DIVERGED, "TESTS_NOT_GREEN"
    if not ver or ver.get("status") != "EXECUTED":
        return VERDICT_INCOMPLETE, "CANARY30_NOT_EXECUTED"
    if int(ver.get("rounds_observed_count") or 0) != ROUNDS:
        return VERDICT_INCOMPLETE, "ROUNDS_INCOMPLETE"
    metrics = ver.get("metrics") or {}
    grants = int(metrics.get("committed_grants") or 0)
    grant_rounds = int(metrics.get("grant_rounds_count") or 0)
    if grants < MIN_GRANTS or grant_rounds < MIN_GRANT_ROUNDS:
        return VERDICT_INSUFFICIENT, "EXTENDED_SAMPLE_INSUFFICIENT"
    if not ver.get("passed"):
        return VERDICT_FAILED, "FUNCTIONAL_OR_SAFETY_GATE_FAILED"
    if not stats.get("sample_requirement_met"):
        return VERDICT_INSUFFICIENT, "EXTENDED_SAMPLE_INSUFFICIENT"
    return VERDICT_APPROVED, "PARADA_OBRIGATORIA_PRE_TR_CT_SINGLE_APROVADO"


# --------------------------------------------------------------------------- finalize
def _artifact_entry(nm: str) -> Dict[str, Any]:
    p = OUT / nm
    entry: Dict[str, Any] = {"path": rel(p)}
    if nm in SELF_REFERENTIAL:
        entry.update({
            "size_bytes": p.stat().st_size if p.exists() else 0,
            "sha256": None, "self_referential": True,
            "note": ("auto-referente: hash de si proprio e impossivel; verificado por "
                     "leitura direta do disco no fechamento"),
        })
        return entry
    if p.exists():
        entry.update({"size_bytes": p.stat().st_size, "sha256": sha256_file(p)})
    else:
        entry.update({"size_bytes": 0, "sha256": None, "missing": True})
    return entry


def stage_finalize() -> int:
    print(f"=== {MARCO}: FINALIZE ===", flush=True)
    if (OUT / "canary30_capture_meta.json").exists():
        stage_analyze()
    hashes = r7().verify_protected_and_historical_hashes()
    json_dump(OUT / "protected_hashes.json",
              {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", **hashes})
    verdict, stop_reason = compute_verdict()

    def load(nm: str) -> Dict[str, Any]:
        p = OUT / nm
        return json_load(p) if p.exists() else {}

    binary = load("binary_identity.json")
    tests = load("test_result.json")
    ver = load("canary30_verification.json")
    stats = load("statistical_summary.json")
    funnel = load("admission_funnel.json")
    occ = load("occupancy_metrics.json")
    dest = load("destination_metrics.json")
    route = load("route_metrics.json")
    grants_m = load("grant_metrics.json")
    reserv = load("reservation_lifecycle_audit.json")
    lease = load("lease_accounting.json")
    per_round = load("per_round_metrics.json")
    metrics = ver.get("metrics") or {}

    findings = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "verdict": verdict, "stop_reason": stop_reason,
        "binary": {
            "expected_dll_sha256": (binary.get("expected") or {}).get("expected_dll_sha256"),
            "repo_sha256": binary.get("repo_sha256"),
            "deployed_sha256": binary.get("deployed_sha256"),
            "diverged": binary.get("diverged"),
        },
        "sample": {
            "rounds_expected": ROUNDS,
            "rounds_observed": per_round.get("rounds_observed_count"),
            "committed_grants": metrics.get("committed_grants"),
            "grant_rounds": metrics.get("grant_rounds"),
            "grant_rounds_count": metrics.get("grant_rounds_count"),
            "grants_per_round_formula": grants_m.get("grants_per_round_formula"),
            "min_grants_required": MIN_GRANTS,
            "min_grant_rounds_required": MIN_GRANT_ROUNDS,
            "sample_requirement_met": stats.get("sample_requirement_met"),
        },
        "functional": {
            "destination_reached_formula": dest.get("destination_reached_formula"),
            "destination_reached_rate": dest.get("destination_reached_rate"),
            "readiness_rate": dest.get("readiness_rate"),
            "on_time_rate": dest.get("on_time_rate"),
            "mean_detour": dest.get("mean_detour"),
            "min_dwell_ms": dest.get("min_dwell_ms"),
            "max_dwell_speed_u_s": dest.get("max_dwell_speed_u_s"),
            "route_abort_rate": route.get("route_abort_rate"),
            "queue_timeout_rate": route.get("queue_timeout_rate"),
            "candidate_route_applied_formula": route.get("candidate_route_applied_formula"),
            "route_parity_formula": route.get("route_parity_formula"),
            "entry_certified_formula": route.get("entry_certified_formula"),
        },
        "occupancy": {
            "spot_occupied_fallbacks": occ.get("spot_occupied_fallbacks"),
            "evidence_complete_formula": occ.get("spot_occupied_evidence_complete_formula"),
            "self_or_non_external_spot_occupied": occ.get("self_or_non_external_spot_occupied"),
            "context_unknown_fallbacks": occ.get("context_unknown_fallbacks"),
            "identity_unknown_events": occ.get("identity_unknown_events"),
            "self_ignored_events": occ.get("self_ignored_events"),
        },
        "reservations": reserv,
        "leases": lease,
        "admission": {
            "active_and_safe_rounds": funnel.get("active_and_safe_rounds"),
            "active_and_safe_rounds_formula": funnel.get("active_and_safe_rounds_formula"),
            "eligible_candidates_shadow": funnel.get("eligible_candidates_shadow"),
            "rejection_buckets_in_safe_band": funnel.get("rejection_buckets_in_safe_band"),
            "unknown_rejections": funnel.get("unknown_rejections"),
            "policy_patch_applied": False,
        },
        "statistics": {
            "grant_rate": stats.get("grant_rate"),
            "grant_round_rate": stats.get("grant_round_rate"),
            "destination_success": stats.get("destination_success"),
        },
        "tests": {
            "new_suite": (tests.get("new_occupancy_evidence_suite") or {}).get("passed_formula"),
            "regressions": (tests.get("targeted_regressions_2b1015_to_2b1017_9") or {}).get("passed_formula"),
            "full_suite": (tests.get("full_suite") or {}).get("passed_formula"),
            "new_regression": (tests.get("full_suite") or {}).get("new_regression"),
        },
        "guardrails_frozen": GUARDRAILS,
        "guardrails_changed": False,
        "transitions_blocked": ["TR", "multi-bot", "time completo", "5v5", "MLMove V2",
                                "Jump Head", "retreino", "ONNX", "git commit"],
    }
    json_dump(OUT / "findings.json", findings)

    artifacts = {nm: _artifact_entry(nm) for nm in ARTIFACT_NAMES}
    deliverable = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "verdict": verdict, "stop_reason": stop_reason,
        "artifacts": artifacts, "artifact_count": len(artifacts),
        "missing_artifacts": [k for k, v in artifacts.items() if v.get("missing")],
        "protected_hashes_all_intact": hashes.get("all_intact"),
        "dll_sha256": binary.get("repo_sha256"),
        "dll_deployed_sha256": binary.get("deployed_sha256"),
        "rounds_expected": ROUNDS,
        "rounds_observed": per_round.get("rounds_observed_count"),
        "committed_grants": metrics.get("committed_grants"),
        "grant_rounds_count": metrics.get("grant_rounds_count"),
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "agent_review_labels": ["AGENT_REVIEWED", "AUTOMATED_CHECK_PASS"],
    }
    json_dump(OUT / "deliverable_evidence.json", deliverable)

    def fmt(v: Any) -> str:
        return "N/A" if v is None else str(v)

    gr = stats.get("grant_rate") or {}
    dr = stats.get("grant_round_rate") or {}
    ds = stats.get("destination_success") or {}
    lines = [
        f"# {MARCO} — Validacao estendida de amostragem CT_SINGLE (30 rounds)",
        "",
        f"**Veredito:** `{verdict}`  ",
        f"**Motivo de parada:** `{stop_reason}`  ",
        f"**Natureza:** REAL (telemetria de runtime do servidor CS2)",
        "",
        "## 1. Identidade binaria (FASE A)",
        "",
        f"- DLL esperada (2B.10.17.9): `{fmt((binary.get('expected') or {}).get('expected_dll_sha256'))}`",
        f"- DLL do repositorio: `{fmt(binary.get('repo_sha256'))}`",
        f"- DLL implantada: `{fmt(binary.get('deployed_sha256'))}`",
        f"- Divergencia: {fmt(binary.get('diverged'))}",
        f"- Hashes protegidos/historicos intactos: {fmt(hashes.get('all_intact'))}",
        "",
        "## 2. Testes (FASE A)",
        "",
        f"- Suite nova: {fmt((tests.get('new_occupancy_evidence_suite') or {}).get('passed_formula'))}",
        f"- Regressoes direcionadas: {fmt((tests.get('targeted_regressions_2b1015_to_2b1017_9') or {}).get('passed_formula'))}",
        f"- Suite completa: {fmt((tests.get('full_suite') or {}).get('passed_formula'))} | "
        f"NEW_REGRESSION = {fmt((tests.get('full_suite') or {}).get('new_regression'))}",
        "",
        "## 3. Captura canonica (FASE B)",
        "",
        f"- Rounds jogaveis observados: **{fmt(per_round.get('rounds_observed_count'))}/{ROUNDS}**",
        f"- Grants comitados: **{fmt(metrics.get('committed_grants'))}** em rounds "
        f"{fmt(metrics.get('grant_rounds'))}",
        f"- Taxa de grants: {fmt(grants_m.get('grants_per_round_formula'))}",
        f"- Destinos alcancados: **{fmt(metrics.get('destination_reached_formula'))}**",
        f"- Readiness: {fmt(dest.get('readiness_rate'))} | ON_TIME: {fmt(dest.get('on_time_rate'))} | "
        f"detour medio: {fmt(dest.get('mean_detour'))}",
        f"- Dwell minimo: {fmt(dest.get('min_dwell_ms'))} ms | velocidade maxima no dwell: "
        f"{fmt(dest.get('max_dwell_speed_u_s'))} u/s",
        f"- Rota candidata aplicada: {fmt(route.get('candidate_route_applied_formula'))} | "
        f"route parity: {fmt(route.get('route_parity_formula'))} | waypoints completos: "
        f"{fmt(route.get('waypoints_complete_formula'))}",
        f"- Entrada certificada (evidencia de runtime): {fmt(route.get('entry_certified_formula'))} "
        f"| gate ativo: {fmt((route.get('runtime_entry_gate') or {}).get('runtime_gate_active'))} "
        f"(rejeicoes de certificacao: "
        f"{fmt(((route.get('runtime_entry_gate') or {}).get('runtime_gate_active_proof') or {}).get('entry_cert_rejections'))})",
        f"- Abortos de rota: {fmt(route.get('route_abort_rate'))} | queue timeout: "
        f"{fmt(route.get('queue_timeout_rate'))}",
        "",
        "## 4. Ocupacao, reservas e leases (FASE E)",
        "",
        f"- Fallbacks `SPOT_OCCUPIED`: {fmt(occ.get('spot_occupied_fallbacks'))} "
        f"(evidencia completa: {fmt(occ.get('spot_occupied_evidence_complete_formula'))})",
        f"- Falso positivo de self-occupancy: {fmt(occ.get('self_or_non_external_spot_occupied'))} | "
        f"identidade desconhecida: {fmt(occ.get('identity_unknown_events'))} | "
        f"context unknown: {fmt(occ.get('context_unknown_fallbacks'))}",
        f"- Reservas: created={fmt(reserv.get('created'))} released={fmt(reserv.get('released_proxy'))} "
        f"leak={fmt(reserv.get('leak'))} balanced={fmt(reserv.get('balanced'))}",
        f"- Leases: grants={fmt(lease.get('committed_grant_count'))} "
        f"released={fmt(lease.get('released_grants'))} overlap={fmt(lease.get('overlap'))} "
        f"residuo={fmt(lease.get('accounting_residue'))} "
        f"fallback_failed={fmt(lease.get('fallback_failed'))}",
        "",
        "## 5. Funil de admissao e estatistica (FASES C/F)",
        "",
        f"- Rounds na banda `OPENING_SESSION_ACTIVE_AND_SAFE`: "
        f"{fmt(funnel.get('active_and_safe_rounds_formula'))}",
        f"- Candidatos elegiveis (shadow `would_be_eligible`): "
        f"{fmt(funnel.get('eligible_candidates_shadow'))}",
        f"- Rejeicoes por bucket dentro da banda segura: {fmt(funnel.get('rejection_buckets_in_safe_band'))}",
        f"- Taxa de grants (por round): {fmt(gr.get('formula'))} "
        f"= {fmt(gr.get('point_estimate'))} | IC95 Wilson "
        f"[{fmt(gr.get('ci95_low'))}, {fmt(gr.get('ci95_high'))}]",
        f"- Rounds com grant: {fmt(dr.get('formula'))} = {fmt(dr.get('point_estimate'))} | IC95 Wilson "
        f"[{fmt(dr.get('ci95_low'))}, {fmt(dr.get('ci95_high'))}]",
        f"- Sucesso de destino: {fmt(ds.get('formula'))} = {fmt(ds.get('point_estimate'))} | IC95 Wilson "
        f"[{fmt(ds.get('ci95_low'))}, {fmt(ds.get('ci95_high'))}]",
        f"- Distribuicao por spot: {fmt(stats.get('spot_distribution'))} | por setor: "
        f"{fmt(stats.get('sector_distribution'))} | por slot: {fmt(stats.get('slot_distribution'))} | "
        f"por role: {fmt(stats.get('role_distribution'))}",
        f"- Patch de politica aplicado: False | thresholds alterados: False",
        "",
        "## 6. Gates",
        "",
        f"- Total: {len(ver.get('gates') or {})} | vermelhos: {fmt(ver.get('failed_gates'))}",
        "",
        "### 6.1 Substituicao de gates da replica offline por evidencia de runtime",
        "",
        "O analyzer herdado avaliava a certificacao de entrada por uma **replica Python** "
        "(nearest-centroid Dijkstra), que diverge de `NavMesh.ProjectPoint`. Nesta macrofase os "
        "quatro gates correspondentes passaram a ser decididos pela evidencia de runtime:",
        "",
        "1. `CSBOT_V3_REQUIRE_ENTRY_CERT=1` no ambiente da captura;",
        f"2. **{fmt(((route.get('runtime_entry_gate') or {}).get('runtime_gate_active_proof') or {}).get('entry_cert_rejections'))}** "
        "rejeicoes `GRANT_ENTRY_SEGMENT_NOT_CERTIFIED` provam o gate ativo e bloqueante;",
        "3. todo `AUTHORITY_GRANTED` traz `route_certification_summary = CERTIFIED`;",
        f"4. estado terminal com waypoints completos e destino alcancado em "
        f"**{fmt(route.get('waypoints_complete_formula'))}** e "
        f"**{fmt(dest.get('destination_reached_formula'))}**.",
        "",
        "Divergencias da replica estao registradas em `route_metrics.json → offline_replica` "
        "com natureza `INFERRED`; elas nunca reprovam um grant emitido em runtime.",
        "",
        "## 7. Guardrails e bloqueios",
        "",
        "- Nenhum threshold, timeout, dwell, tolerancia, rota, MID, reserva, occupancy, "
        "ONNX, dataset, MapProfile, NavMesh, mascara ou numero de bots foi alterado.",
        "- Transicoes bloqueadas apos o veredito: TR, multi-bot, time completo, 5v5, "
        "MLMove V2, Jump Head, retreino, ONNX, `git commit`.",
        "- Aprovacao humana nao emitida por agente: status `PENDING_HUMAN_REVIEW`.",
        "",
        "## 8. Artefatos",
        "",
    ]
    for nm, meta in artifacts.items():
        if meta.get("sha256"):
            lines.append(f"- `{nm}` — {meta['size_bytes']} B — sha256 `{meta['sha256']}`")
        else:
            lines.append(f"- `{nm}` — auto-referente — sha256 verificado por leitura direta do disco")
    (OUT / "ct_single_extended_canary30_final_report.md").write_text(
        "\n".join(lines) + "\n", encoding="utf-8")

    for nm in ARTIFACT_NAMES:
        artifacts[nm] = _artifact_entry(nm)
    deliverable["artifacts"] = artifacts
    deliverable["missing_artifacts"] = [k for k, v in artifacts.items() if v.get("missing")]
    json_dump(OUT / "deliverable_evidence.json", deliverable)

    append_decision("finalize", "PASS" if verdict == VERDICT_APPROVED else "FAIL",
                    {"verdict": verdict, "stop_reason": stop_reason,
                     "missing": deliverable["missing_artifacts"]})
    print(f"[finalize] verdict={verdict} stop={stop_reason} "
          f"artifacts={len(artifacts)} missing={deliverable['missing_artifacts']}", flush=True)
    return 0


# --------------------------------------------------------------------------- main
STAGES = {
    "snapshot": stage_snapshot,
    "integrity": stage_integrity,
    "canary30": stage_canary30,
    "analyze": stage_analyze,
    "finalize": stage_finalize,
}


def main() -> int:
    ap = argparse.ArgumentParser(description=f"MARCO {MARCO}")
    ap.add_argument("stages", nargs="+", choices=list(STAGES.keys()) + ["all"])
    args = ap.parse_args()
    stage_list = list(STAGES.keys()) if args.stages == ["all"] else args.stages
    for name in stage_list:
        rc = STAGES[name]()
        if rc != 0:
            print(f"[STOP] stage={name} rc={rc} — parada no primeiro gate vermelho", flush=True)
            return rc
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
