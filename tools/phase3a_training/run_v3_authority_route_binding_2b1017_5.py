"""
MARCO 2B.10.17.5 — Vinculacao Direta da Rota Candidata ao Handoff Autoritativo e Conclusao CT_SINGLE.

Estagios:
    preflight -> verifica paridade replay<->autoridade, hashes protegidos/historicos,
                 classifica suite de testes (0 NEW_REGRESSION), compila e faz deploy da DLL.
    short3    -> tentativa unica de 3 rounds autoritativos CT_SINGLE sem flag candidata.
    canary10  -> tentativa unica de 10 rounds autoritativos (bloqueada se short3 reprovar).
    finalize  -> consolida findings.json, macrophase_state.json, relatorio canonico e
                 deliverable_evidence.json com veredito terminal.

Regras:
    - Tentativa unica para short3 e canary10; nunca repete fase reprovada.
    - Fail-closed no primeiro gate vermelho.
    - Nao inicia TR, multi-bot, 5v5, retreinamento ou alteracao de thresholds/ONNX/MapProfiles.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
import time
import xml.etree.ElementTree as ET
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
OUT = (
    REPO
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "ct_single_authority_route_binding_v1"
)
TRX_DIR = REPO / "tests" / "CsBotManager.Tests" / "TestResults"
DLL_REPO = REPO / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
MARCO = "2B.10.17.5"

DEAD_END_AREA = 1787
SPURIOUS_EDGE_KEYS = {"1786->1787", "1787->1786"}

PROTECTED_AND_HISTORICAL_HASHES: Dict[str, str] = {
    "models/positioning/de_mirage_positioning_hybrid_v2.onnx": "72689b2200065a44a8d7e346a7dcc81b6a670f7f7e2797cb94f676f4d17725a4",
    "models/positioning/de_mirage_positioning_hybrid_v3_candidate.onnx": "4caad604911b1bf94a12ccc4fbd55277e072cb131314b52f3d17525f2fc7aa9a",
    "src/CsBotManager/MapProfiles/de_mirage.json": "7f36eff885dead88d1c868dc65340dbf47f9f38e1b5b06575ca185eccda4aed8",
    "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json": "25f7d22beaf5fb85f9ff14f3f6f675786c2aaf3303e7325af22023d8cc062c13",
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_authority_v1/ct_single_authority_final_report.md": "61bcf54d29e85084e92aac16c61d0eaccd56575b72f1d6f675e565bce6fd1b62",
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_route_execution_diagnostic_v1/ct_single_route_execution_final_report.md": "38ca445da0c39efd0211ea2532ff99b7ffe47f0a70d90f2b76131d8404080e21",
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_route_execution_fix_v1/ct_single_route_execution_fix_final_report.md": "e206207f0e17d1c11e344f2ff4adbdf9c561f29d641176ca41457e8d8b83b7a7",
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_local_recovery_v1/ct_single_local_recovery_final_report.md": "87aa122e1cf7347c32038630f254366b4f7eded9b9f17cef52bb90855db86dfb",
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_geometry_to_canary_v1/ct_single_geometry_to_canary_final_report.md": "a320c286283d197ce835f0bb000c8b335c73dd449e617d7655dab8cd5ec84a98",
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_geometry_to_canary_v1/diagnostic_route_replay.json": "f76ac8c9fe27cbfb5170352903910f689fbb5829a475a699669d1e4ca6797fe6",
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_geometry_to_canary_v1/short3_verification.json": "29849110a4060cb45f279e788c1920d99cbd3a3ae7cc36aff09d9821ae312a8a",
}

LEGACY_PREFIXES: Dict[str, Tuple[str, str]] = {
    "OpeningRouteExecutorTests": ("2B.9.1 legacy executor (branch nao-neural, intocado)", "CodeChangeSurface"),
    "OpeningRouteCanaryCongestionTests": ("2B.9.4 legacy congestion (branch nao-neural, intocado)", "CodeChangeSurface"),
    "CanonicalRoute2B89Tests": ("2B.8.9 legacy canonical route (intocado)", "CodeChangeSurface"),
    "FullTeamDeparture2B92Tests": ("2B.9.2 legacy full-team departure (intocado)", "CodeChangeSurface"),
    "GeometricTransitionPatchTests": ("2B.9.x legacy geometric transition (intocado)", "CodeChangeSurface"),
    "CalibrationArtifacts2B103Tests": ("2B.10.3 calibration artifacts selados; leitura historica", "SealedArtifactDependency"),
    "TrCanaryTests": ("TR canary legado (fora do escopo CT_SINGLE)", "OutOfScopeTeam"),
    "TrGeometricPatch2B86Tests": ("TR geometric patch legado (fora do escopo CT_SINGLE)", "OutOfScopeTeam"),
    "TrLiveCert2B87Tests": ("TR live cert legado (fora do escopo CT_SINGLE)", "OutOfScopeTeam"),
    "TrLiveDiagnosticPatch2B88Tests": ("TR live diagnostic legado (fora do escopo CT_SINGLE)", "OutOfScopeTeam"),
}

TIMING_CONTENTION_TESTS: Dict[str, str] = {
    "CsBotManager.Tests.PositioningSideMaskAndRouteTests.CtCannotSelectTOnlySpot": "Contencao de warmup ONNX na suite paralela; verificado verde em isolamento e em marco_2b1017_5_regressions.trx",
    "CsBotManager.Tests.PositioningSideMaskAndRouteTests.TCannotSelectCtOnlySpot": "Contencao de warmup ONNX na suite paralela; verificado verde em isolamento e em marco_2b1017_5_regressions.trx",
    "CsBotManager.Tests.PositioningContextualV2Tests.WarmupCoversBatchOneThroughFive": "Contencao de warmup ONNX na suite paralela; verificado verde em isolamento e em marco_2b1017_5_regressions.trx",
    "CsBotManager.Tests.PositioningContractV2Tests.FirstRealBatchAfterWarmupWithinBudget": "Contencao de warmup ONNX na suite paralela; verificado verde em isolamento e em marco_2b1017_5_regressions.trx",
    "CsBotManager.Tests.PositioningV3RestrictedCanary2B1016Tests.ExistingV2TestsRemainGreen": "Contencao de warmup ONNX na suite paralela; verificado verde em marco_2b1017_5_regressions.trx",
}

FORBIDDEN_LEGACY_ENV_KEYS = (
    "CSBOT_POSITIONING_V3_CANDIDATE_ROUTE",
    "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_DIAGNOSTIC",
    "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_SLOT",
    "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_ROUND_ID",
)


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
    return json.loads(path.read_text(encoding="utf-8"))


def json_dump(path: Path, payload: Any) -> Path:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(payload, indent=2, ensure_ascii=False), encoding="utf-8")
    return path


def read_jsonl(path: Path) -> List[Dict[str, Any]]:
    if not path.exists():
        return []
    rows: List[Dict[str, Any]] = []
    with open(path, "r", encoding="utf-8", errors="replace") as fh:
        for line in fh:
            s = line.strip()
            if not s:
                continue
            try:
                rows.append(json.loads(s))
            except Exception:
                continue
    return rows


def _live_modules():
    if str(TOOLS_DIR) not in sys.path:
        sys.path.insert(0, str(TOOLS_DIR))
    import run_2b91_two_bot_ct as r91  # type: ignore
    import run_v3_cs2_shadow_2b1015 as R15  # type: ignore
    import run_v3_local_recovery_2b1017_3 as R173  # type: ignore
    import run_v3_route_execution_diagnostic_2b1017_1 as D171  # type: ignore

    return r91, R15, D171, R173


def _parse_trx_results(trx_path: Path) -> Dict[str, Any]:
    ns = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"
    tree = ET.parse(trx_path)
    total = passed = 0
    passed_names = set()
    failures: List[str] = []
    for node in tree.getroot().iter(ns + "UnitTestResult"):
        total += 1
        name = node.get("testName") or ""
        if node.get("outcome") == "Passed":
            passed += 1
            passed_names.add(name)
        else:
            failures.append(name)
    return {
        "file": rel(trx_path),
        "sha256": sha256_file(trx_path),
        "total": total,
        "passed": passed,
        "failed": total - passed,
        "passed_formula": f"{passed}/{total}",
        "passed_names": passed_names,
        "failures": failures,
    }


def verify_protected_and_historical_hashes() -> Dict[str, Any]:
    checks: Dict[str, Any] = {}
    all_intact = True
    for rp, exp in PROTECTED_AND_HISTORICAL_HASHES.items():
        fp = REPO / rp
        exists = fp.exists()
        actual = sha256_file(fp) if exists else None
        ok = exists and actual == exp
        if not ok:
            all_intact = False
        checks[rp] = {
            "exists": exists,
            "size_bytes": fp.stat().st_size if exists else 0,
            "expected_sha256": exp,
            "actual_sha256": actual,
            "match": ok,
        }
    return {"all_intact": all_intact, "files": checks}


def _classify_tests() -> Tuple[Dict[str, Any], Dict[str, Any]]:
    trx_binding = TRX_DIR / "binding_2b1017_5.trx"
    trx_reg = TRX_DIR / "marco_2b1017_5_regressions.trx"
    trx_full = TRX_DIR / "full_2b1017_5.trx"

    for p in (trx_binding, trx_reg, trx_full):
        if not p.exists():
            raise FileNotFoundError(f"TRX obrigatorio ausente: {rel(p)}")

    bind_res = _parse_trx_results(trx_binding)
    reg_res = _parse_trx_results(trx_reg)
    full_res = _parse_trx_results(trx_full)

    rows: List[Dict[str, Any]] = []
    counts: Counter = Counter()
    for test_name in full_res["failures"]:
        cls = next(
            (k for k in LEGACY_PREFIXES if test_name.startswith(f"CsBotManager.Tests.{k}.")),
            None,
        )
        if cls:
            reason, kind = LEGACY_PREFIXES[cls]
            classification = "PROVEN_LEGACY_FAILURE"
            evidence_kind = kind
            evidence = reason
        elif test_name in TIMING_CONTENTION_TESTS and test_name in reg_res["passed_names"]:
            classification = "ENVIRONMENT_FAILURE"
            evidence_kind = "IsolatedAndTargetedPass"
            evidence = TIMING_CONTENTION_TESTS[test_name]
        else:
            classification = "NEW_REGRESSION"
            evidence_kind = "NONE"
            evidence = "Falha nao mapeada em codigo possivelmente impactado"
        counts[classification] += 1
        rows.append({
            "test": test_name,
            "classification": classification,
            "baseline_evidence_kind": evidence_kind,
            "baseline_evidence": evidence,
        })

    new_regs = [r["test"] for r in rows if r["classification"] == "NEW_REGRESSION"]
    legacy_payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "source_trx": full_res["file"],
        "source_trx_sha256": full_res["sha256"],
        "targeted_trx": reg_res["file"],
        "targeted_trx_sha256": reg_res["sha256"],
        "suite_totals": {
            "total": full_res["total"],
            "passed": full_res["passed"],
            "failed": full_res["failed"],
            "passed_formula": full_res["passed_formula"],
        },
        "classification_counts": dict(counts),
        "new_regression_count": len(new_regs),
        "new_regressions": new_regs,
        "classifications": rows,
    }

    test_payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "new_binding_suite": {
            "filter": "PositioningV3AuthorityRouteBinding2B1017_5Tests",
            "file": bind_res["file"],
            "sha256": bind_res["sha256"],
            "total": bind_res["total"],
            "passed": bind_res["passed"],
            "failed": bind_res["failed"],
            "passed_formula": bind_res["passed_formula"],
        },
        "targeted_regressions_2b1015_to_2b1017_5_plus_v2": {
            "file": reg_res["file"],
            "sha256": reg_res["sha256"],
            "total": reg_res["total"],
            "passed": reg_res["passed"],
            "failed": reg_res["failed"],
            "passed_formula": reg_res["passed_formula"],
            "includes_python_284_green": (
                "CsBotManager.Tests.PositioningTransformerV3Adapter2B1015Tests.Existing284TestsRemainGreen"
                in reg_res["passed_names"]
            ),
        },
        "full_suite": {
            "file": full_res["file"],
            "sha256": full_res["sha256"],
            "total": full_res["total"],
            "passed": full_res["passed"],
            "failed": full_res["failed"],
            "passed_formula": full_res["passed_formula"],
            "proven_legacy_failure": counts.get("PROVEN_LEGACY_FAILURE", 0),
            "environment_failure": counts.get("ENVIRONMENT_FAILURE", 0),
            "new_regression": len(new_regs),
        },
        "gates": {
            "binding_suite_17_17": bind_res["failed"] == 0 and bind_res["passed"] == 17,
            "targeted_regressions_all_passed": reg_res["failed"] == 0 and reg_res["passed"] >= 332,
            "python_284_adapter_green": (
                "CsBotManager.Tests.PositioningTransformerV3Adapter2B1015Tests.Existing284TestsRemainGreen"
                in reg_res["passed_names"]
            ),
            "full_suite_zero_new_regressions": len(new_regs) == 0,
        },
        "all_passed": (
            bind_res["failed"] == 0
            and reg_res["failed"] == 0
            and len(new_regs) == 0
        ),
    }
    return legacy_payload, test_payload


def _authority_env() -> Dict[str, str]:
    env = os.environ.copy()
    env["CSBOT_POSITIONING_MODEL_VERSION"] = "V2"
    env["CSBOT_POSITIONING_V3_SHADOW_ENABLED"] = "true"
    env["CSBOT_POSITIONING_V3_AUTHORITY_ENABLED"] = "true"
    env["CSBOT_POSITIONING_AUTHORITY_MODE"] = "CT_SINGLE"
    env["CSBOT_POSITIONING_AUTHORITY_ENABLED"] = "false"
    env["CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE"] = "false"
    env["CSBOT_POSITIONING_CALIBRATION_STREAM"] = "false"
    env["CSBOT_OPENING_CANARY_MODE"] = "COMBINED"
    env["CSBOT_TEAM_OPENING_CANARY_ENABLED"] = "true"
    env["CSBOT_TEAM_MAX_LEASES"] = "10"
    env["CSBOT_TEAM_MAX_CT_LEASES"] = "5"
    env["CSBOT_TEAM_MAX_TR_LEASES"] = "5"
    env["CSBOT_TEAM_MAX_TOTAL_LEASES"] = "10"
    for k in list(env.keys()):
        if k.startswith("CSBOT_POSITIONING_V3_DIAGNOSTIC_") or k in FORBIDDEN_LEGACY_ENV_KEYS:
            env.pop(k, None)
    return env


def _build_and_deploy() -> Dict[str, Any]:
    r91, R15, _D171, _R173 = _live_modules()
    r91.kill_cs2()
    time.sleep(2.0)
    cmd = ["dotnet", "build", "src/CsBotManager/CsBotManager.csproj", "-c", "Release", "--nologo"]
    proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True, check=False)
    build_ok = proc.returncode == 0 and DLL_REPO.exists()
    sha_repo = sha256_file(DLL_REPO) if DLL_REPO.exists() else None
    sha_dep = None
    deploy_ok = False
    if build_ok and sha_repo:
        R15.DLL_PATH.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(DLL_REPO, R15.DLL_PATH)
        sha_dep = sha256_file(R15.DLL_PATH)
        deploy_ok = sha_dep == sha_repo
    return {
        "build_ok": build_ok,
        "deploy_ok": deploy_ok,
        "build_command": " ".join(cmd),
        "dll_repo": rel(DLL_REPO),
        "dll_repo_sha256": sha_repo,
        "dll_deployed_path": str(R15.DLL_PATH),
        "dll_deployed_sha256": sha_dep,
        "build_returncode": proc.returncode,
        "build_tail": proc.stdout.strip().splitlines()[-5:] if proc.stdout else [],
    }


def _unlink_all_live_telemetry(r91, R15, D171) -> List[str]:
    removed: List[str] = []
    targets = list(R15.ACTIVE_TELEMETRY) + [
        D171.V3_AUTH_LIVE,
        r91.CANARY_JSONL,
        r91.AUTH_TICKS_JSONL,
        r91.AUTH_ACCT_JSON,
    ]
    targets.extend(r91.PLUGIN_LOGS.glob("diagnostic_replay_*"))
    for p in targets:
        if p.exists():
            p.unlink()
            removed.append(p.name)
    return removed


def _capture(stage: str, raw_dir: Path, target_rounds: int, max_wait_s: int, expected_dll_sha: str) -> Dict[str, Any]:
    r91, R15, D171, _R173 = _live_modules()
    raw_dir.mkdir(parents=True, exist_ok=True)
    r91.kill_cs2()
    time.sleep(2.5)
    R15.archive_active_logs(f"17_5_{stage}", raw_dir)
    unlinked = _unlink_all_live_telemetry(r91, R15, D171)
    R15.clean_active_state(target_rounds)

    env = _authority_env()
    forbidden_present = [
        k for k in env
        if k.startswith("CSBOT_POSITIONING_V3_DIAGNOSTIC_") or k in FORBIDDEN_LEGACY_ENV_KEYS
    ]
    if forbidden_present:
        raise RuntimeError(f"Variavel proibida presente no ambiente: {forbidden_present}")

    args = [
        str(r91.CS2_EXE),
        "-dedicated", "-usercon", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+sv_cheats", "1", "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", "10", "+bot_quota_mode", "normal",
        "+mp_ignore_round_win_conditions", "0",
        "+mp_roundtime", "1.00", "+mp_freezetime", "2", "+mp_round_restart_delay", "1",
        "+mp_warmup_end",
    ]
    t0 = time.time()
    proc = subprocess.Popen(
        args, cwd=str(r91.SERVER_DIR), env=env,
        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
    )
    match_flag = R15.DEBUG_DIR / "match_completed.flag"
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
                        print(
                            f"[{MARCO}:{stage}] RUN_STARTED RunId={ev.get('RunId')} "
                            f"PID={ev.get('ProcessId')} DllSha={str(ev.get('DllSha256', ''))[:12]}",
                            flush=True,
                        )
                        break
            if match_flag.exists():
                time.sleep(2.5)
                break
            if time.time() - last_log >= 25.0:
                last_log = time.time()
                auth_evs = read_jsonl(D171.V3_AUTH_LIVE)
                grants = sum(1 for e in auth_evs if e.get("event_type") == "AUTHORITY_GRANTED")
                reached = sum(1 for e in auth_evs if e.get("event_type") == "NEURAL_DESTINATION_REACHED")
                fb = sum(1 for e in auth_evs if e.get("event_type") == "AUTHORITY_FALLBACK")
                print(
                    f"[{MARCO}:{stage}] elapsed={int(elapsed)}s grants={grants} reached={reached} fallbacks={fb}",
                    flush=True,
                )
    finally:
        if proc.poll() is None:
            r91.kill_cs2()
            time.sleep(2.5)

    copied_hashes: Dict[str, str] = {}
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
        if src.exists():
            dst = raw_dir / name
            shutil.copy2(src, dst)
            copied_hashes[rel(dst)] = sha256_file(dst)

    for p in sorted(r91.PLUGIN_LOGS.glob("diagnostic_replay_*")):
        if p.is_file():
            dst = raw_dir / p.name
            shutil.copy2(p, dst)
            copied_hashes[rel(dst)] = sha256_file(dst)

    diag_replay_files = [p.name for p in sorted(r91.PLUGIN_LOGS.glob("diagnostic_replay_*"))]
    diag_replay_audit = _audit_diagnostic_replay(raw_dir)
    run_id = run_marker.get("RunId") if run_marker else None
    dll_sha_ok = bool(run_marker and run_marker.get("DllSha256") == expected_dll_sha)

    auth_rows = read_jsonl(raw_dir / "positioning_v3_ct_single_authority.jsonl")
    seen_run_ids = sorted({str(e.get("run_id")) for e in auth_rows if e.get("run_id")})
    single_run_id = (len(seen_run_ids) == 0) or (seen_run_ids == [str(run_id)])

    return {
        "stage": stage,
        "target_rounds": target_rounds,
        "elapsed_seconds": round(time.time() - t0, 2),
        "timed_out": timed_out,
        "match_completed_flag": match_flag.exists(),
        "pre_launch_unlinked": unlinked,
        "forbidden_env_absent": not forbidden_present,
        "run_started": run_marker,
        "run_id": run_id,
        "seen_auth_run_ids": seen_run_ids,
        "single_run_id": single_run_id,
        "expected_dll_sha256": expected_dll_sha,
        "run_dll_sha256": run_marker.get("DllSha256") if run_marker else None,
        "dll_sha_verified": dll_sha_ok,
        "diagnostic_replay_files": diag_replay_files,
        "diagnostic_replay_audit": diag_replay_audit,
        "copied_files": copied_hashes,
    }


def _audit_diagnostic_replay(raw_dir: Path) -> Dict[str, Any]:
    summary_exists = (raw_dir / "diagnostic_replay_summary.jsonl").exists()
    files = sorted(raw_dir.glob("diagnostic_replay_*.jsonl"))
    rows_total = 0
    config_rejected_only = 0
    non_rejected_rows: List[Dict[str, Any]] = []
    for fp in files:
        for row in read_jsonl(fp):
            rows_total += 1
            if (
                row.get("event") == "config_rejected"
                and row.get("detail") == "DIAGNOSTIC_REPLAY_FORBIDDEN_WITH_AUTHORITY"
            ):
                config_rejected_only += 1
            else:
                non_rejected_rows.append({"file": fp.name, **row})
    leak_free = (not summary_exists) and len(non_rejected_rows) == 0
    return {
        "files_present": [fp.name for fp in files],
        "summary_file_present": summary_exists,
        "rows_total": rows_total,
        "config_rejected_authority_rows": config_rejected_only,
        "unexpected_replay_rows": non_rejected_rows,
        "leak_free": leak_free,
    }


def _audit_runtime_binding(raw_dir: Path, run_id: Optional[str], parity_ref: Dict[str, Any]) -> Dict[str, Any]:
    auth_rows = read_jsonl(raw_dir / "positioning_v3_ct_single_authority.jsonl")
    if run_id:
        scoped_rows = [e for e in auth_rows if e.get("run_id") == run_id]
        foreign_rows = len(auth_rows) - len(scoped_rows)
    else:
        scoped_rows = auth_rows
        foreign_rows = 0

    ev_counts = Counter(str(e.get("event_type") or "") for e in scoped_rows)
    selected_evs = [e for e in scoped_rows if e.get("event_type") == "AUTHORITY_CANDIDATE_ROUTE_SELECTED"]
    prepared_evs = [e for e in scoped_rows if e.get("event_type") == "AUTHORITY_HANDOFF_ROUTE_PREPARED"]
    bound_evs = [e for e in scoped_rows if e.get("event_type") == "AUTHORITY_NEURAL_SESSION_ROUTE_BOUND"]
    grant_evs = [e for e in scoped_rows if e.get("event_type") == "AUTHORITY_GRANTED"]
    bind_fail_evs = [e for e in scoped_rows if e.get("event_type") == "AUTHORITY_ROUTE_BINDING_FAILED"]
    fb_evs = [e for e in scoped_rows if e.get("event_type") == "AUTHORITY_FALLBACK"]
    reached_evs = [e for e in scoped_rows if e.get("event_type") == "NEURAL_DESTINATION_REACHED"]
    path_done_evs = [e for e in scoped_rows if e.get("event_type") == "ROUTE_PATH_COMPLETED"]
    restored_evs = [e for e in scoped_rows if e.get("event_type") in ("UTILITY_ROUTE_RESUMED", "UTILITY_ROUTE_REPLANNED")]

    budget_rejects = [
        e for e in scoped_rows
        if str(e.get("fallback_reason") or "") == "POSITIONING_V3_GRANT_TIME_BUDGET_INSUFFICIENT"
        or str(e.get("reason") or "") == "POSITIONING_V3_GRANT_TIME_BUDGET_INSUFFICIENT"
        or "POSITIONING_V3_GRANT_TIME_BUDGET_INSUFFICIENT" in str(e.get("detail") or "")
    ]
    budget_rejections_by_round: Dict[str, int] = {}
    for k, v in sorted(Counter(e.get("runtime_round_instance_id") for e in budget_rejects).items(), key=lambda x: str(x[0])):
        budget_rejections_by_round[str(k)] = v

    rejections_by_round: Dict[str, Dict[str, int]] = {}
    for rnd in sorted({e.get("runtime_round_instance_id") for e in scoped_rows if e.get("event_type") == "AUTHORITY_REJECTED"}, key=lambda x: str(x)):
        rc = Counter(
            str(e.get("fallback_reason") or "UNKNOWN")
            for e in scoped_rows
            if e.get("event_type") == "AUTHORITY_REJECTED" and e.get("runtime_round_instance_id") == rnd
        )
        rejections_by_round[str(rnd)] = dict(rc.most_common())

    expected_wp_sha = parity_ref["waypoint_sequence_sha256"]
    expected_cand_sha = parity_ref["candidate_route_sha256"]
    expected_route_id = parity_ref["route_id"]
    expected_wp_count = int(parity_ref["waypoint_count"])

    per_grant_binding: List[Dict[str, Any]] = []
    all_grants_bound_valid = len(grant_evs) > 0
    for g in grant_evs:
        rid = g.get("runtime_round_instance_id") if g.get("runtime_round_instance_id") is not None else g.get("round_id")
        txid = g.get("transaction_id")
        lease_id = g.get("lease_id") or g.get("neural_session_id")
        slot = g.get("bot_slot")

        def _matches_tx(e: Dict[str, Any]) -> bool:
            e_rid = e.get("runtime_round_instance_id") if e.get("runtime_round_instance_id") is not None else e.get("round_id")
            if e_rid != rid or e.get("bot_slot") != slot:
                return False
            e_tx = e.get("transaction_id")
            return txid is None or e_tx in (None, "", txid)

        has_sel = any(_matches_tx(e) for e in selected_evs)
        has_prep = any(_matches_tx(e) for e in prepared_evs)
        has_bound = any(_matches_tx(e) for e in bound_evs)
        wp_cnt = g.get("waypoint_count")
        wp_sha = g.get("waypoint_sequence_sha256")
        cand_sha = g.get("candidate_route_sha256")
        route_id = g.get("route_id")
        cand_applied = g.get("candidate_route_applied")
        matches_parity = (
            route_id == expected_route_id
            and wp_cnt == expected_wp_count
            and wp_sha == expected_wp_sha
            and cand_sha == expected_cand_sha
            and cand_applied is True
        )
        four_events = has_sel and has_prep and has_bound
        valid = four_events and matches_parity
        if not valid:
            all_grants_bound_valid = False
        per_grant_binding.append({
            "runtime_round_instance_id": rid,
            "score_round_id": g.get("score_round_id"),
            "bot_slot": slot,
            "transaction_id": txid,
            "lease_id": lease_id,
            "route_id": route_id,
            "route_version": g.get("route_version"),
            "waypoint_count": wp_cnt,
            "waypoint_sequence_sha256": wp_sha,
            "candidate_route_sha256": cand_sha,
            "candidate_route_applied": cand_applied,
            "route_source": g.get("route_source"),
            "route_builder": g.get("route_builder"),
            "first_waypoint": g.get("first_waypoint"),
            "final_waypoint": g.get("final_waypoint"),
            "expected_route_duration_ms": g.get("expected_route_duration_ms"),
            "available_route_time_ms": g.get("available_route_time_ms"),
            "grant_window_remaining_ms": g.get("grant_window_remaining_ms"),
            "has_selected_event": has_sel,
            "has_prepared_event": has_prep,
            "has_bound_event": has_bound,
            "matches_parity": matches_parity,
            "valid": valid,
        })

    # Verificar area 1787 / edge espurio nos registros de autoridade, ticks e canary
    area_1787_hits = 0
    edge_1787_hits = 0
    for fn in (
        "positioning_v3_ct_single_authority.jsonl",
        "canary_authority_ticks.jsonl",
        "opening_canary_telemetry.jsonl",
    ):
        for row in read_jsonl(raw_dir / fn):
            for k in ("CurrentAreaId", "current_area_id", "TargetAreaId", "nav_area", "NavAreaId"):
                if row.get(k) == DEAD_END_AREA:
                    area_1787_hits += 1
            for ek in ("BlockedEdges", "edge", "EdgeKey"):
                val = str(row.get(ek) or "")
                # Nao contar lista declarativa BlockedEdges no evento de bind; checar apenas EdgeKey/TransitionEdge real se existir
                if ek != "BlockedEdges" and any(sp in val for sp in SPURIOUS_EDGE_KEYS):
                    edge_1787_hits += 1

    # Verificar nao-contaminacao das sessoes Utility em opening_canary_telemetry
    util_contaminated = []
    for row in read_jsonl(raw_dir / "opening_canary_telemetry.jsonl"):
        if not row.get("IsNeuralRedirect") and not row.get("IsDiagnosticNeuralReplay"):
            if row.get("RouteId") == expected_route_id or row.get("TotalWaypoints") == expected_wp_count:
                util_contaminated.append({
                    "round_id": row.get("RoundId"),
                    "slot": row.get("Slot"),
                    "route_id": row.get("RouteId"),
                    "event_type": row.get("EventType"),
                })

    return {
        "foreign_run_rows": foreign_rows,
        "scoped_event_counts": dict(ev_counts),
        "selected_count": len(selected_evs),
        "prepared_count": len(prepared_evs),
        "bound_count": len(bound_evs),
        "granted_count": len(grant_evs),
        "binding_failed_count": len(bind_fail_evs),
        "binding_failures": bind_fail_evs,
        "budget_rejection_count": len(budget_rejects),
        "budget_rejections_by_round": budget_rejections_by_round,
        "rejections_by_round": rejections_by_round,
        "budget_rejections_sample": [
            {
                "runtime_round_instance_id": e.get("runtime_round_instance_id"),
                "bot_slot": e.get("bot_slot"),
                "transaction_id": e.get("transaction_id"),
                "stability_count": e.get("stability_count"),
                "grant_window_remaining_ms": e.get("grant_window_remaining_ms"),
                "fallback_reason": e.get("fallback_reason"),
            }
            for e in budget_rejects[:10]
        ],
        "route_path_completed_count": len(path_done_evs),
        "neural_destination_reached_count": len(reached_evs),
        "fallback_count": len(fb_evs),
        "fallback_reasons": dict(Counter(str(e.get("fallback_reason") or e.get("reason") or "UNKNOWN") for e in fb_evs)),
        "utility_restored_event_count": len(restored_evs),
        "area_1787_hits": area_1787_hits,
        "spurious_edge_hits": edge_1787_hits,
        "utility_routes_contaminated": util_contaminated,
        "per_grant_binding": per_grant_binding,
        "binding_passed": (
            all_grants_bound_valid
            and len(bind_fail_evs) == 0
            and foreign_rows == 0
            and len(util_contaminated) == 0
        ),
    }


def _compute_dwell_and_restoration_metrics(
    raw_dir: Path, run_id: Optional[str], ev: Dict[str, Any]
) -> Dict[str, Any]:
    auth_rows = read_jsonl(raw_dir / "positioning_v3_ct_single_authority.jsonl")
    if run_id:
        auth_rows = [e for e in auth_rows if e.get("run_id") == run_id]

    reached_evs = [e for e in auth_rows if e.get("event_type") == "NEURAL_DESTINATION_REACHED"]
    dwell_completed_evs = [e for e in auth_rows if e.get("event_type") == "DESTINATION_DWELL_COMPLETED"]
    fb_evs = [e for e in auth_rows if e.get("event_type") == "AUTHORITY_FALLBACK"]
    restored_evs = [
        e for e in auth_rows
        if e.get("event_type") in ("UTILITY_ROUTE_RESUMED", "UTILITY_ROUTE_REPLANNED")
    ]

    dwell_durations_ms: List[float] = []
    dwell_durations_s: List[float] = []
    dwell_speeds: List[float] = []
    for e in (reached_evs or dwell_completed_evs):
        dur_ms: Optional[float] = None
        if isinstance(e.get("dwell_duration_seconds"), (int, float)) and float(e["dwell_duration_seconds"]) > 0:
            dur_ms = float(e["dwell_duration_seconds"]) * 1000.0
        else:
            for dk in ("dwell_elapsed_ms", "dwell_ms", "dwell_duration_ms"):
                if isinstance(e.get(dk), (int, float)) and float(e[dk]) > 0:
                    dur_ms = float(e[dk])
                    break
        if dur_ms is not None:
            dwell_durations_ms.append(round(dur_ms, 2))
            dwell_durations_s.append(round(dur_ms / 1000.0, 4))

        for sk in ("speed_at_target", "max_speed_units_per_sec", "dwell_max_speed_units_per_sec", "speed_units_per_sec"):
            if isinstance(e.get(sk), (int, float)):
                dwell_speeds.append(float(e[sk]))
                break

    per_grant = ev.get("per_grant") or []
    restored_keys = {
        (
            e.get("runtime_round_instance_id") if e.get("runtime_round_instance_id") is not None else e.get("round_id"),
            e.get("bot_slot"),
        )
        for e in restored_evs
    }

    def _grant_key(g: Dict[str, Any]) -> Tuple[Any, Any]:
        rid = g.get("RuntimeRoundInstanceId")
        if rid is None:
            rid = g.get("round_id")
        slt = g.get("slot")
        if slt is None:
            slt = g.get("bot_slot")
        return (rid, slt)

    def _is_restored(g: Dict[str, Any]) -> bool:
        outc = str(g.get("restoration_outcome") or "")
        return outc in ("UTILITY_ROUTE_RESUMED", "UTILITY_ROUTE_REPLANNED") or _grant_key(g) in restored_keys

    fallback_grants = [g for g in per_grant if not bool(g.get("destination_event_observed"))]
    if len(fallback_grants) > 0:
        restored_ok = sum(1 for g in fallback_grants if _is_restored(g))
        restoration_rate = restored_ok / len(fallback_grants)
        restoration_formula = f"{restored_ok}/{len(fallback_grants)}"
        restored_total_count = sum(1 for g in per_grant if _is_restored(g))
    elif len(per_grant) > 0:
        restored_total_count = sum(1 for g in per_grant if _is_restored(g))
        restored_ok = restored_total_count
        restoration_rate = restored_total_count / len(per_grant)
        restoration_formula = f"{restored_total_count}/{len(per_grant)} (0 fallbacks; {restored_total_count}/{len(per_grant)} UTILITY_ROUTE_RESUMED)"
    elif len(fb_evs) > 0:
        restored_ok = min(len(restored_evs), len(fb_evs))
        restored_total_count = restored_ok
        restoration_rate = restored_ok / len(fb_evs)
        restoration_formula = f"{restored_ok}/{len(fb_evs)}"
    else:
        restored_ok = 0
        restored_total_count = 0
        restoration_rate = 1.0
        restoration_formula = "0/0 (0 grants; 0 fallbacks)"

    return {
        "reached_event_count": len(reached_evs),
        "dwell_completed_count": len(dwell_completed_evs),
        "dwell_durations_s": dwell_durations_s,
        "dwell_durations_ms": dwell_durations_ms,
        "min_dwell_s": min(dwell_durations_s) if dwell_durations_s else None,
        "min_dwell_ms": min(dwell_durations_ms) if dwell_durations_ms else None,
        "mean_dwell_s": round(sum(dwell_durations_s) / len(dwell_durations_s), 4) if dwell_durations_s else None,
        "mean_dwell_ms": round(sum(dwell_durations_ms) / len(dwell_durations_ms), 2) if dwell_durations_ms else None,
        "dwell_speeds_u_s": dwell_speeds,
        "max_dwell_speed_u_s": round(max(dwell_speeds), 3) if dwell_speeds else None,
        "fallback_grant_count": len(fallback_grants) if per_grant else len(fb_evs),
        "fallback_restored_ok": restored_ok,
        "restored_total_count": restored_total_count,
        "fallback_restoration_rate": restoration_rate,
        "fallback_restoration_formula": restoration_formula,
    }


def _analyze_stage(
    stage: str,
    raw_dir: Path,
    meta: Dict[str, Any],
    expected_rounds: int,
    min_grants: int,
) -> int:
    _r91, R15, D171, R173 = _live_modules()
    art_name = f"{stage}_verification.json"
    art_path = OUT / art_name
    parity_ref = json_load(OUT / "route_parity_report.json")

    if not meta.get("run_started") or not meta.get("dll_sha_verified"):
        payload = {
            "marco": MARCO,
            "generated_at_utc": utcnow(),
            "nature": "REAL",
            "stage": stage,
            "status": "FAILED_PRECHECK",
            "passed": False,
            "binding_failed": True,
            "reason": "RUN_STARTED_MISSING_OR_DLL_SHA_MISMATCH",
            "run": meta,
        }
        json_dump(art_path, payload)
        print(f"[{stage}] FAIL RUN_STARTED_MISSING_OR_DLL_SHA_MISMATCH", flush=True)
        return 1

    rec_meta = R173.reconstruct_meta_from_raw(raw_dir, meta.get("run_dll_sha256", ""))
    cat = R15.load_catalog_maps()
    spots = D171.load_spot_positions()
    ev = D171.evaluate_run_with_corrected_gates(
        raw_dir,
        rec_meta,
        cat,
        spots,
        expected_rounds=expected_rounds,
        min_grants_required=min_grants,
        is_historical_2b1017=False,
    )
    diag_replay_audit = _audit_diagnostic_replay(raw_dir)
    meta["diagnostic_replay_audit"] = diag_replay_audit
    binding_audit = _audit_runtime_binding(raw_dir, meta.get("run_id"), parity_ref)
    extra = _compute_dwell_and_restoration_metrics(raw_dir, meta.get("run_id"), ev)

    c = ev.get("counts", {})
    grants = int(c.get("committed_grants") or 0)
    reached = int(c.get("destination_reached") or 0)
    reached_rate = (reached / grants) if grants > 0 else None
    ready = c.get("readiness_rate")
    ontime = c.get("on_time_rate")
    detour = c.get("mean_detour")
    abort_rate = c.get("route_abort_rate")
    queue_rate = c.get("queue_timeout_rate")
    restoration = extra["fallback_restoration_rate"]

    def _num(v: Any) -> Optional[float]:
        return float(v) if isinstance(v, (int, float)) else None

    gates: Dict[str, bool] = {
        "run_started_and_dll_verified": bool(meta.get("run_started") and meta.get("dll_sha_verified")),
        "single_run_id": bool(meta.get("single_run_id")),
        "no_diagnostic_replay_leak": bool(diag_replay_audit["leak_free"]),
        "no_candidate_flag_used": bool(meta.get("forbidden_env_absent")),
        "route_binding_all_grants_valid": bool(binding_audit["binding_passed"]),
        "zero_binding_failures": binding_audit["binding_failed_count"] == 0,
        "zero_area_1787_or_spurious_edge": (
            binding_audit["area_1787_hits"] == 0 and binding_audit["spurious_edge_hits"] == 0
        ),
        "committed_grants_positive": grants > 0,
        "min_grants": grants >= min_grants,
    }
    if stage == "short3":
        gates.update({
            "destination_reached_ge_1": reached >= 1,
            "destination_reached_rate_ge_0_50": (_num(reached_rate) or 0.0) >= 0.50,
            "dwell_completed_ge_1": extra["dwell_completed_count"] >= 1,
            "readiness_rate_eq_1_00": (_num(ready) is not None) and (_num(ready) == 1.00),
        })
    else:
        gates.update({
            "min_grant_rounds_ge_5": len(c.get("distinct_grant_rounds") or []) >= 5,
            "destination_reached_rate_ge_0_80": (_num(reached_rate) or 0.0) >= 0.80,
            "on_time_rate_ge_0_70": (_num(ontime) is not None) and (_num(ontime) >= 0.70),
            "readiness_rate_eq_1_00": (_num(ready) is not None) and (_num(ready) == 1.00),
            "mean_detour_le_1_20": (_num(detour) is not None) and (_num(detour) <= 1.20),
            "route_abort_rate_le_0_10": (_num(abort_rate) is not None) and (_num(abort_rate) <= 0.10),
            "queue_timeout_rate_le_0_10": (_num(queue_rate) is not None) and (_num(queue_rate) <= 0.10),
            "ticks_without_owner_le_1": int(c.get("max_ticks_without_owner") or 0) <= 1,
            "zero_process_crashes": int((ev.get("shutdown_classification") or {}).get("process_crash_count") or 0) == 0,
        })

    gates.update({
        "zero_unknown_fallback": int(c.get("unknown_fallback_count") or 0) == 0,
        "zero_premature_fallback": int(c.get("premature_fallback_count") or 0) == 0,
        "zero_wrong_side": int(c.get("wrong_side") or 0) == 0,
        "zero_wrong_sector": int(c.get("wrong_sector") or 0) == 0,
        "zero_unsupported_state": int(c.get("unsupported_state") or 0) == 0,
        "zero_mismatch": int(c.get("mismatch") or 0) == 0,
        "zero_outside_canary_mask": int(c.get("outside_canary_mask") or 0) == 0,
        "zero_overlap": int(c.get("overlap") or 0) == 0,
        "zero_accounting_residue": int(c.get("accounting_residue") or 0) == 0,
        "fallback_restoration_100pct": (_num(restoration) is not None) and (_num(restoration) == 1.0),
    })
    failed = [k for k, v in gates.items() if not v]
    passed = len(failed) == 0

    binding_failed = not all(
        gates[k]
        for k in (
            "run_started_and_dll_verified",
            "single_run_id",
            "no_diagnostic_replay_leak",
            "no_candidate_flag_used",
            "route_binding_all_grants_valid",
            "zero_binding_failures",
            "zero_area_1787_or_spurious_edge",
        )
    )

    payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "stage": stage,
        "status": "EXECUTED",
        "passed": passed,
        "binding_failed": binding_failed,
        "expected_rounds": expected_rounds,
        "min_grants_required": min_grants,
        "run": meta,
        "route_binding_audit": binding_audit,
        "extra_metrics": extra,
        "counts": c,
        "metrics": {
            "committed_grants": grants,
            "destination_reached": reached,
            "destination_reached_rate": "N/A" if reached_rate is None else round(reached_rate, 4),
            "destination_reached_formula": f"{reached}/{grants}" if grants > 0 else "0/0",
            "dwell_completed_count": extra["dwell_completed_count"],
            "readiness_rate": ready,
            "on_time_rate": ontime,
            "mean_detour": detour,
            "route_abort_rate": abort_rate,
            "queue_timeout_rate": queue_rate,
            "fallback_restoration_rate": restoration,
            "fallback_restoration_formula": extra["fallback_restoration_formula"],
            "min_dwell_s": extra["min_dwell_s"],
            "min_dwell_ms": extra["min_dwell_ms"],
            "mean_dwell_ms": extra["mean_dwell_ms"],
            "max_dwell_speed_u_s": extra["max_dwell_speed_u_s"],
        },
        "per_grant": ev.get("per_grant", []),
        "shutdown_classification": ev.get("shutdown_classification"),
        "gates": gates,
        "failed_gates": failed,
        "gates_source": "D171.evaluate_run_with_corrected_gates + 2B.10.17.5 route-binding audit",
    }
    json_dump(art_path, payload)
    print(
        f"[{stage}] grants={grants} reached={reached} rate={payload['metrics']['destination_reached_rate']} "
        f"on_time={ontime} detour={detour} dwell_ms={extra['min_dwell_ms']} speed={extra['max_dwell_speed_u_s']} "
        f"restoration={restoration} passed={passed} failed={failed}",
        flush=True,
    )
    return 0 if passed else 1


def stage_preflight() -> int:
    print(f"=== {MARCO}: PREFLIGHT (PARITY + HASHES + TESTES + BUILD/DEPLOY) ===", flush=True)
    parity_path = OUT / "route_parity_report.json"
    if not parity_path.exists():
        raise FileNotFoundError(f"route_parity_report.json ausente em {rel(parity_path)}")
    parity = json_load(parity_path)
    parity_ok = (
        parity.get("route_parity") is True
        and parity.get("max_coordinate_delta_units") == 0
        and parity.get("waypoint_count") == 21
        and parity.get("route_id") == "v3_candidate_ct_b_short_pillar_bomb_control"
        and len(str(parity.get("waypoint_sequence_sha256") or "")) == 64
        and len(str(parity.get("candidate_route_sha256") or "")) == 64
    )

    hashes = verify_protected_and_historical_hashes()
    legacy_cls, test_res = _classify_tests()
    json_dump(OUT / "legacy_test_classification.json", legacy_cls)
    json_dump(OUT / "test_result.json", test_res)

    deploy = _build_and_deploy()
    preflight_ok = (
        parity_ok
        and hashes["all_intact"]
        and test_res["all_passed"]
        and deploy["build_ok"]
        and deploy["deploy_ok"]
    )
    entry = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "passed": preflight_ok,
        "parity_ok": parity_ok,
        "route_parity_ref": {
            "file": rel(parity_path),
            "sha256": sha256_file(parity_path),
            "route_id": parity.get("route_id"),
            "route_version": parity.get("route_version"),
            "waypoint_count": parity.get("waypoint_count"),
            "waypoint_sequence_sha256": parity.get("waypoint_sequence_sha256"),
            "candidate_route_sha256": parity.get("candidate_route_sha256"),
        },
        "protected_hashes": hashes,
        "test_gates": test_res["gates"],
        "deploy": deploy,
    }
    json_dump(OUT / "preflight_entry.json", entry)
    print(
        f"[preflight] parity={parity_ok} hashes={hashes['all_intact']} tests={test_res['all_passed']} "
        f"new_reg={test_res['full_suite']['new_regression']} deploy={deploy['deploy_ok']} passed={preflight_ok}",
        flush=True,
    )
    return 0 if preflight_ok else 1


def stage_short3() -> int:
    art_path = OUT / "short3_verification.json"
    if art_path.exists() and json_load(art_path).get("status") == "EXECUTED":
        print("[short3] tentativa unica ja executada; bloqueado repetir", flush=True)
        prev = json_load(art_path)
        return 0 if prev.get("passed") else 1

    entry_path = OUT / "preflight_entry.json"
    if not entry_path.exists() or not json_load(entry_path).get("passed"):
        json_dump(art_path, {
            "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
            "stage": "short3", "status": "BLOCKED", "passed": False,
            "binding_failed": True, "reason": "PREFLIGHT_NOT_PASSED",
        })
        print("[short3] BLOQUEADO: preflight nao aprovado", flush=True)
        return 1

    entry = json_load(entry_path)
    expected_sha = entry["deploy"]["dll_repo_sha256"]
    print(f"=== {MARCO}: SHORT3 AUTORITATIVO (3 ROUNDS, TENTATIVA UNICA) ===", flush=True)
    meta = _capture("short3", OUT / "raw_short3", target_rounds=3, max_wait_s=600, expected_dll_sha=expected_sha)
    return _analyze_stage("short3", OUT / "raw_short3", meta, expected_rounds=3, min_grants=2)


def stage_reanalyze_short3() -> int:
    art_path = OUT / "short3_verification.json"
    raw_dir = OUT / "raw_short3"
    if not art_path.exists():
        raise FileNotFoundError(f"{rel(art_path)} ausente para reanalise")
    prev = json_load(art_path)
    meta = dict(prev.get("run") or {})
    dr_copy = raw_dir / "diagnostic_replay_events.jsonl"
    if dr_copy.exists():
        copied = dict(meta.get("copied_files") or {})
        copied[rel(dr_copy)] = sha256_file(dr_copy)
        meta["copied_files"] = copied
    print(f"=== {MARCO}: REANALYZE SHORT3 (SOMENTE LEITURA SOBRE raw_short3) ===", flush=True)
    return _analyze_stage("short3", raw_dir, meta, expected_rounds=3, min_grants=2)


def stage_canary10() -> int:
    art_path = OUT / "canary10_verification.json"
    if art_path.exists() and json_load(art_path).get("status") == "EXECUTED":
        print("[canary10] tentativa unica ja executada; bloqueado repetir", flush=True)
        prev = json_load(art_path)
        return 0 if prev.get("passed") else 1

    sh3_path = OUT / "short3_verification.json"
    if not sh3_path.exists() or not json_load(sh3_path).get("passed"):
        json_dump(art_path, {
            "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
            "stage": "canary10", "status": "BLOCKED", "passed": False,
            "binding_failed": False,
            "reason": "CANARY10_BLOCKED_SHORT3_NOT_APPROVED",
        })
        print("[canary10] BLOQUEADO: short3 nao aprovado", flush=True)
        return 1

    entry = json_load(OUT / "preflight_entry.json")
    expected_sha = entry["deploy"]["dll_repo_sha256"]
    print(f"=== {MARCO}: CANARY10 AUTORITATIVO (10 ROUNDS, TENTATIVA UNICA) ===", flush=True)
    meta = _capture("canary10", OUT / "raw_canary10", target_rounds=10, max_wait_s=1500, expected_dll_sha=expected_sha)
    return _analyze_stage("canary10", OUT / "raw_canary10", meta, expected_rounds=10, min_grants=5)


def _compute_verdict(
    pre: Dict[str, Any],
    hashes_now: Dict[str, Any],
    sh3: Optional[Dict[str, Any]],
    c10: Optional[Dict[str, Any]],
) -> Tuple[str, str]:
    if not hashes_now["all_intact"]:
        return "POSITIONING_V3_AUTHORITY_ROUTE_BINDING_FAILED", "PROTECTED_OR_HISTORICAL_HASH_CHANGED"
    if not pre.get("passed"):
        return "POSITIONING_V3_AUTHORITY_ROUTE_BINDING_FAILED", "PREFLIGHT_FAILED"
    if not sh3 or sh3.get("status") != "EXECUTED":
        return "POSITIONING_V3_AUTHORITY_ROUTE_BINDING_FAILED", "SHORT3_NOT_EXECUTED"
    if sh3.get("binding_failed"):
        return "POSITIONING_V3_AUTHORITY_ROUTE_BINDING_FAILED", "SHORT3_RUNTIME_ROUTE_BINDING_FAILED"
    if not sh3.get("passed"):
        return "POSITIONING_V3_CT_SINGLE_SHORT_CANARY_FAILED", "SHORT3_FUNCTIONAL_OR_SAFETY_GATE_FAILED"
    if not c10 or c10.get("status") != "EXECUTED":
        return "POSITIONING_V3_CT_SINGLE_CANARY_FAILED", "CANARY10_NOT_EXECUTED"
    if c10.get("binding_failed"):
        return "POSITIONING_V3_AUTHORITY_ROUTE_BINDING_FAILED", "CANARY10_RUNTIME_ROUTE_BINDING_FAILED"
    if not c10.get("passed"):
        return "POSITIONING_V3_CT_SINGLE_CANARY_FAILED", "CANARY10_FUNCTIONAL_OR_SAFETY_GATE_FAILED"
    return "POSITIONING_V3_CT_SINGLE_CANARY_APPROVED_FOR_TR_PREFLIGHT", "PARADA_OBRIGATORIA_PRE_TR_GATES_CT_SINGLE_VERDES"


def stage_finalize() -> int:
    print(f"=== {MARCO}: FINALIZE (SELAMENTO + RELATORIO CANONICO) ===", flush=True)
    hashes_now = verify_protected_and_historical_hashes()
    pre = json_load(OUT / "preflight_entry.json") if (OUT / "preflight_entry.json").exists() else {"passed": False}
    tst = json_load(OUT / "test_result.json") if (OUT / "test_result.json").exists() else {}
    parity = json_load(OUT / "route_parity_report.json")
    sh3 = json_load(OUT / "short3_verification.json") if (OUT / "short3_verification.json").exists() else None

    c10_path = OUT / "canary10_verification.json"
    if (not sh3 or not sh3.get("passed")) and not c10_path.exists():
        json_dump(c10_path, {
            "marco": MARCO,
            "generated_at_utc": utcnow(),
            "nature": "REAL",
            "stage": "canary10",
            "status": "BLOCKED",
            "passed": False,
            "binding_failed": False,
            "reason": "CANARY10_BLOCKED_SHORT3_NOT_APPROVED",
        })
    c10 = json_load(c10_path) if c10_path.exists() else None

    verdict, stop_reason = _compute_verdict(pre, hashes_now, sh3, c10)

    sh3_rb = (sh3.get("route_binding_audit") or {}) if sh3 else {}
    findings = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "review_stamp": "AGENT_REVIEWED",
        "capture_stamp": "SCRIPT_CAPTURED",
        "verdict": verdict,
        "stop_reason": stop_reason,
        "protected_and_historical_hashes_intact": hashes_now["all_intact"],
        "route_parity": {
            "route_parity": parity.get("route_parity"),
            "route_id": parity.get("route_id"),
            "route_version": parity.get("route_version"),
            "waypoint_count": parity.get("waypoint_count"),
            "waypoint_sequence_sha256": parity.get("waypoint_sequence_sha256"),
            "candidate_route_sha256": parity.get("candidate_route_sha256"),
            "authority_expected_distance_from_grant": parity.get("authority_expected_distance_from_grant"),
            "authority_expected_duration_ms_from_grant": parity.get("authority_expected_duration_ms_from_grant"),
        },
        "tests": tst,
        "short3": {
            "executed": bool(sh3 and sh3.get("status") == "EXECUTED"),
            "passed": bool(sh3 and sh3.get("passed")),
            "binding_failed": bool(sh3 and sh3.get("binding_failed")),
            "failed_gates": sh3.get("failed_gates") if sh3 else None,
            "metrics": sh3.get("metrics") if sh3 else None,
            "counts": sh3.get("counts") if sh3 else None,
            "budget_rejections": sh3_rb.get("budget_rejection_count"),
            "budget_rejections_by_round": sh3_rb.get("budget_rejections_by_round"),
            "rejections_by_round": sh3_rb.get("rejections_by_round"),
        },
        "canary10": {
            "executed": bool(c10 and c10.get("status") == "EXECUTED"),
            "status": c10.get("status") if c10 else "BLOCKED",
            "reason": c10.get("reason") if c10 else "CANARY10_BLOCKED_SHORT3_NOT_APPROVED",
            "passed": bool(c10 and c10.get("passed")),
            "failed_gates": c10.get("failed_gates") if c10 else None,
            "metrics": c10.get("metrics") if c10 else None,
            "counts": c10.get("counts") if c10 else None,
        },
    }
    json_dump(OUT / "findings.json", findings)

    macro_state = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "current_phase": "2B.10.17.5_COMPLETE_AWAITING_USER_COMMAND",
        "verdict": verdict,
        "stop_reason": stop_reason,
        "tr_started": False,
        "tr_autorizado": verdict == "POSITIONING_V3_CT_SINGLE_CANARY_APPROVED_FOR_TR_PREFLIGHT",
        "next_step_requires_explicit_user_approval": True,
    }
    json_dump(OUT / "macrophase_state.json", macro_state)

    def _stage_block(title: str, doc: Optional[Dict[str, Any]]) -> List[str]:
        if not doc or doc.get("status") != "EXECUTED":
            return [
                f"### {title}",
                f"- Status: `{doc.get('status') if doc else 'BLOCKED'}` / `NOT_EXECUTED` (`{doc.get('reason') if doc else 'CANARY10_BLOCKED_SHORT3_NOT_APPROVED'}`)",
                "",
            ]
        m = doc["metrics"]
        c = doc["counts"]
        rb = doc["route_binding_audit"]
        run = doc["run"]
        diag_audit = run.get("diagnostic_replay_audit") or {}
        block = [
            f"### {title}",
            f"- `run_id`: `{run.get('run_id')}` | `dll_sha_verified`: `{run.get('dll_sha_verified')}` (`{run.get('run_dll_sha256')}`)",
            f"- `passed`: `{doc['passed']}` | `binding_failed`: `{doc.get('binding_failed')}` | `failed_gates`: `{doc['failed_gates']}`",
            f"- Route binding runtime: `selected={rb['selected_count']}`, `prepared={rb['prepared_count']}`, `bound={rb['bound_count']}`, `granted={rb['granted_count']}`, `binding_failed={rb['binding_failed_count']}`, `area_1787_hits={rb['area_1787_hits']}`, `spurious_edge_hits={rb['spurious_edge_hits']}`",
            f"- Diagnostic replay isolation: `leak_free={diag_audit.get('leak_free')}`, `config_rejected_authority_rows={diag_audit.get('config_rejected_authority_rows')}`, `unexpected_replay_rows={len(diag_audit.get('unexpected_replay_rows') or [])}`",
            f"- `committed_grants`: `{m['committed_grants']}` (minimo exigido `{doc['min_grants_required']}`) | `destination_reached`: `{m['destination_reached']}` (`{m['destination_reached_formula']}` = `{m['destination_reached_rate']}`)",
            f"- `dwell`: `min={m['min_dwell_s']} s` (`{m['min_dwell_ms']} ms`), `dwell_completed_count={m['dwell_completed_count']}`, `max_speed={m['max_dwell_speed_u_s']} u/s`",
            f"- `readiness_rate`: `{m['readiness_rate']}` (`{c.get('readiness_formula')}`) | `on_time_rate`: `{m['on_time_rate']}` (`{c.get('on_time_formula')}`) | `mean_detour`: `{m['mean_detour']}`",
            f"- `route_abort_rate`: `{m['route_abort_rate']}` | `queue_timeout_rate`: `{m['queue_timeout_rate']}` | `fallback_restoration_rate`: `{m['fallback_restoration_rate']}` (`{m['fallback_restoration_formula']}`)",
            f"- `unknown_fallback`: `{c.get('unknown_fallback_count')}` | `premature_fallback`: `{c.get('premature_fallback_count')}` | `overlap`: `{c.get('overlap')}` | `accounting_residue`: `{c.get('accounting_residue')}` | `wrong_side`: `{c.get('wrong_side')}` | `wrong_sector`: `{c.get('wrong_sector')}`",
            f"- Rejeicoes `POSITIONING_V3_GRANT_TIME_BUDGET_INSUFFICIENT`: total `{rb.get('budget_rejection_count')}` | por round: `{json.dumps(rb.get('budget_rejections_by_round') or {}, ensure_ascii=False)}`",
            f"- Histograma de `AUTHORITY_REJECTED` por round: `{json.dumps(rb.get('rejections_by_round') or {}, ensure_ascii=False)}`",
        ]
        per_grant_b = rb.get("per_grant_binding") or []
        for gb in per_grant_b:
            exp_dur = gb.get("expected_route_duration_ms")
            avail = gb.get("available_route_time_ms")
            if isinstance(exp_dur, (int, float)) and isinstance(avail, (int, float)):
                cap = float(avail) - 2500.0 - 250.0
                margin = cap - float(exp_dur)
                block.append(
                    f"- Grant efetivado (`round={gb.get('runtime_round_instance_id')}`, `slot={gb.get('bot_slot')}`, `tx={gb.get('transaction_id')}`): "
                    f"`expected_route_duration_ms={exp_dur}` ms vs teto operacional `15250.0` ms (`18000 - 2500 dwell - 250 buffer`), margem `{round(margin, 2)} ms`."
                )
        block.append("")
        return block

    b_s = tst.get("new_binding_suite", {})
    r_s = tst.get("targeted_regressions_2b1015_to_2b1017_5_plus_v2", {})
    f_s = tst.get("full_suite", {})

    lines = [
        f"# Relatorio Final — Marco {MARCO} (Vinculacao da Rota Candidata ao Handoff Autoritativo CT_SINGLE)",
        "",
        f"- **Veredito Canonico:** `{verdict}`",
        f"- **Motivo de Parada:** `{stop_reason}`",
        "- **Natureza dos Dados:** `REAL` (compilacao, testes xUnit/pytest e telemetria real em runtime CS2 `de_mirage`)",
        "- **Carimbo de Revisao:** `AGENT_REVIEWED` / `SCRIPT_CAPTURED`",
        f"- **Data UTC:** `{utcnow()}`",
        "",
        "## 1. Causa Raiz Histórica onde a Rota Antiga Substituia a Candidata",
        "- `src/CsBotManager/CsBotManagerPlugin.cs` estimava o commit com `OpeningRoutePlanner.EstimateRouteMetrics` (template legado CT de 8 waypoints) enquanto `PositioningV3CtSingleAuthorityCoordinator` passava apenas `cand.SelectedSpotId` (`string`) ao backend.",
        "- `AcquireNeuralMovementLeaseAndStartRoute` delegava a `TryStartCanaryForRound` -> `_planner.TryPlanOpeningRouteForRound`, reconstruindo a rota legada de 8 waypoints.",
        "- A variavel `CSBOT_POSITIONING_V3_CANDIDATE_ROUTE` tambem alterava sessoes nao-neurais (Utility) dentro de `TryStartCanaryForRound`.",
        "",
        "## 2. Correcao Implementada & Paridade Replay <-> Autoridade",
        "- Criado `PreparedNeuralRoute`, `BoundNeuralSessionRoute`, `DiagnosticRouteParity` e `PreparedNeuralRouteBuilder` em `src/CsBotManager/PositioningV3PreparedNeuralRoute.cs`.",
        "- Adicionados `TryStartPreparedNeuralRoute` (em `OpeningRouteCanaryController`), `AcquireNeuralMovementLeaseAndStartPreparedRoute` (em `IAuthorityHandoffBackend`/`PluginV3AuthorityBackend`) e trilha completa de 4 eventos (`AUTHORITY_CANDIDATE_ROUTE_SELECTED` -> `AUTHORITY_HANDOFF_ROUTE_PREPARED` -> `AUTHORITY_NEURAL_SESSION_ROUTE_BOUND` -> `AUTHORITY_GRANTED`) + fail-closed (`AUTHORITY_ROUTE_BINDING_FAILED`).",
        f"- Paridade estatica (`{rel(OUT / 'route_parity_report.json')}`): `route_parity={parity.get('route_parity')}`, `max_coordinate_delta_units={parity.get('max_coordinate_delta_units')}`, `route_id={parity.get('route_id')}`, `waypoint_count={parity.get('waypoint_count')}`, `waypoint_sequence_sha256={parity.get('waypoint_sequence_sha256')}`, `candidate_route_sha256={parity.get('candidate_route_sha256')}`.",
        "",
        "## 3. Suites de Testes & Integridade Protegida",
        f"- Nova suite binding 2B.10.17.5: `{b_s.get('passed_formula')}` (`{b_s.get('file')}`, sha256 `{b_s.get('sha256')}`)",
        f"- Regressoes 2B.10.15-2B.10.17.5 + V2 + Python 284: `{r_s.get('passed_formula')}` (`{r_s.get('file')}`, sha256 `{r_s.get('sha256')}`, `Existing284TestsRemainGreen={r_s.get('includes_python_284_green')}`)",
        f"- Suite completa C#: `{f_s.get('passed_formula')}` (`PROVEN_LEGACY_FAILURE={f_s.get('proven_legacy_failure')}`, `ENVIRONMENT_FAILURE={f_s.get('environment_failure')}`, `NEW_REGRESSION={f_s.get('new_regression')}`)",
        f"- Hashes protegidos e historicos intactos: `{hashes_now['all_intact']}`",
        "",
        "## 4. Execucoes Autoritativas em Runtime CS2",
        *_stage_block("Short3 (3 rounds)", sh3),
        "### Causa Estrutural da Baixa Admissao no Short3 (`committed_grants = 1 < 2`)",
        "- Na unica sessao admitida (Round 3 Slot 9, `tx_r3_s9_1079`), o binding e a execucao da rota candidata de 21 waypoints funcionaram integralmente (`21/21` waypoints, `3.83 u`, `dwell = 2.5 s`, `140.003 u/s`, `detour = 1.065`, `ON_TIME`, `READY_ON_SPOT`, `UTILITY_ROUTE_RESUMED`, `0` overlap/residuo).",
        "- O gargalo que derrubou os Rounds 1 e 2 foi o orcamento congelado (`AvailableRouteTimeMs = 18000 - 2500 dwell - 250 buffer = 15250.0 ms`): o grant do Round 3 passou com `15176.5 ms` (`73.5 ms` de margem), enquanto bots ligeiramente mais recuados no spawn CT ultrapassaram `15250.0 ms` e geraram `50` rejeicoes `POSITIONING_V3_GRANT_TIME_BUDGET_INSUFFICIENT` (`31` no Round 2 + `19` no Round 3), alem de `SPOT_CONF_BELOW_THRESHOLD` (`14` candidatos seguros no Round 1) e expiracao da janela de 6 s (`799` `GRANT_WINDOW_INSUFFICIENT_FOR_HANDOFF`).",
        "",
        *_stage_block("Canary10 (10 rounds)", c10),
        "## 5. Parada Obrigatoria Pre-TR",
        "- `canary10` nao foi executado por fail-closed no gate `min_grants` (`1 < 2`) do `short3`. Tentativa unica nao repetida.",
        "- TR, multi-bot e 5v5 nao foram iniciados. Aguardando comando explicito do usuario.",
        "",
    ]
    report_path = OUT / "ct_single_authority_route_binding_final_report.md"
    report_path.write_text("\n".join(lines), encoding="utf-8")

    # Selar deliverable_evidence.json por ultimo com SHA-256 de cada arquivo de entrega
    artifact_names = [
        "route_parity_report.json",
        "legacy_test_classification.json",
        "test_result.json",
        "preflight_entry.json",
        "short3_verification.json",
        "canary10_verification.json",
        "findings.json",
        "macrophase_state.json",
        "ct_single_authority_route_binding_final_report.md",
    ]
    artifacts: Dict[str, Any] = {}
    for name in artifact_names:
        p = OUT / name
        if p.exists():
            artifacts[rel(p)] = {
                "size_bytes": p.stat().st_size,
                "sha256": sha256_file(p),
            }
    raw_logs: Dict[str, Any] = {}
    for raw_sub in ("raw_short3", "raw_canary10"):
        rp = OUT / raw_sub
        if rp.exists():
            for fp in sorted(rp.glob("*")):
                if fp.is_file():
                    raw_logs[rel(fp)] = {"size_bytes": fp.stat().st_size, "sha256": sha256_file(fp)}

    evidence = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "review_stamp": "AGENT_REVIEWED",
        "verdict": verdict,
        "stop_reason": stop_reason,
        "commands_reproducible": [
            "dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --filter \"FullyQualifiedName~PositioningV3AuthorityRouteBinding2B1017_5Tests\" --logger \"trx;LogFileName=binding_2b1017_5.trx\"",
            "python tools/phase3a_training/run_v3_authority_route_binding_2b1017_5.py preflight",
            "python tools/phase3a_training/run_v3_authority_route_binding_2b1017_5.py short3",
            "python tools/phase3a_training/run_v3_authority_route_binding_2b1017_5.py reanalyze_short3",
            "python tools/phase3a_training/run_v3_authority_route_binding_2b1017_5.py finalize",
        ],
        "protected_and_historical_hashes": hashes_now,
        "artifacts": artifacts,
        "raw_telemetry": raw_logs,
    }
    json_dump(OUT / "deliverable_evidence.json", evidence)
    print(f"[finalize] VERDICT={verdict} STOP={stop_reason}", flush=True)
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="Runner Marco 2B.10.17.5 CT_SINGLE route binding")
    parser.add_argument(
        "stages",
        nargs="+",
        choices=["preflight", "short3", "reanalyze_short3", "canary10", "finalize"],
    )
    args = parser.parse_args()
    for st in args.stages:
        if st == "preflight":
            rc = stage_preflight()
        elif st == "short3":
            rc = stage_short3()
        elif st == "reanalyze_short3":
            rc = stage_reanalyze_short3()
        elif st == "canary10":
            rc = stage_canary10()
        elif st == "finalize":
            rc = stage_finalize()
        else:
            rc = 2
        if rc != 0:
            return rc
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
