from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
import time
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parents[1]
DEFAULT_SRV = Path(r"E:\CS2_AI_Server")
DEFAULT_MANIFEST = Path("reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep/baseline_manifest.json")
FALLBACK_MANIFEST = Path("reports/melhorias_pro/melhoria_pro_v3/block4_utility_safety/baseline_manifest.json")

XUNIT_CLASSES = [
    "PreHomologationResidualClosureTests",
    "FreezeTimeAndPortalNavigationTests",
    "ObservabilityAndFreezeTimeTests",
    "UtilityCoordinationAndSafetyTests",
    "CtDefensiveDisciplineTests",
    "TrTacticalContinuityTests",
    "NavigationRecoveryStructuralTests",
    "FlashSafetyPolicyTests",
    "FlashAndLatencyClosureTests",
    "DeterministicUtilityThrowTests",
    "CompetitiveAimUtilityClosureTests",
    "CompetitiveContextualClosureTests",
    "CtAudioDefenseIntelligenceTests",
    "PerceptionAndAimFairnessTests",
    "MovementArbitrationAndStuckTests",
    "MovementAuthorityIsolationTests",
    "FormationAndCommandRouterTests",
]

CS2_SUITES = [
    ("BLOCK4_UTILITY_SUITE", "block4_utility_suite_report.json", 300),
    ("WAVE4_FLASH_SUITE", "wave4_flash_suite_report.json", 240),
    ("BLOCK1_MOV01_SUITE", "block1_mov01_suite_report.json", 180),
    ("BLOCK2_TR02_SUITE", "block2_tr02_suite_report.json", 210),
    ("BLOCK3_CT01_SUITE", "block3_ct01_suite_report.json", 240),
    ("FUNCTIONAL_GAPS", "functional_gaps_report.json", 420),
]

BEHAVIOR_CLASS_MAP: dict[str, tuple[str, list[str]]] = {
    "NAV-01": ("BLOCK1_MOV01_SUITE", ["B1_M1_M2_PORTAL_723_722"]),
    "NAV-02": ("BLOCK1_MOV01_SUITE", ["B1_M3_OVERSHOOT_1139_1219"]),
    "NAV-03": ("BLOCK1_MOV01_SUITE", ["B1_M4_LOW_OBSTACLE_HULL_PROBE"]),
    "NAV-04": ("BLOCK1_MOV01_SUITE", ["B1_C6_ALLY_BLOCK_AND_C10_FAILCLOSED"]),
    "NAV-05": ("BLOCK1_MOV01_SUITE", ["B1_C6_ALLY_BLOCK_AND_C10_FAILCLOSED"]),
    "NAV-06": ("BLOCK1_MOV01_SUITE", ["B1_M1_PORTAL_722_724"]),
    "TR-C1": ("BLOCK2_TR02_SUITE", ["B2_T4_T5_OTHER_SECTOR_AND_SPACED_FIGHTS"]),
    "TR-C2": ("BLOCK2_TR02_SUITE", ["B2_CYCLE_PREEMPT_RESUME_COMPLETE"]),
    "TR-C3": ("BLOCK2_TR02_SUITE", ["B2_CYCLE_PREEMPT_RESUME_COMPLETE"]),
    "TR-C4": ("BLOCK2_TR02_SUITE", ["B2_CYCLE_ADAPT_OR_REPLAN_PROGRESS"]),
    "TR-C5": ("BLOCK2_TR02_SUITE", ["B2_T1_T6_SUPPORT_AND_C4_COVER"]),
    "TR-C6": ("BLOCK2_TR02_SUITE", ["B2_C16_PARTNER_DEATH_AND_INVIABLE_ABORT"]),
    "CT-C1": ("BLOCK3_CT01_SUITE", ["B3_C1_C2_C12_C13_FullTeamArrivalFacingAndHold"]),
    "CT-C2": ("BLOCK3_CT01_SUITE", ["B3_C1_C2_C12_C13_FullTeamArrivalFacingAndHold"]),
    "CT-C3": ("BLOCK3_CT01_SUITE", ["B3_C3_C5_C9_IsolatedContactFakeAndSimultaneousAB"]),
    "CT-C4": ("BLOCK3_CT01_SUITE", ["B3_C7_C11_CombatPreemptionReturnAndExpiredOrder"]),
    "CT-C5": ("BLOCK3_CT01_SUITE", ["B3_C4_C8_ConfirmedRushAuthorizedRotation"]),
    "CT-C6": ("BLOCK3_CT01_SUITE", ["B3_C6_C10_AllyDeathRedistributionAndBombPlantRetake"]),
    "UTL-C1": ("BLOCK4_UTILITY_SUITE", ["B4_01_TrCoordinatedFlash_EntryTraderSafeAndEffective"]),
    "UTL-C2": ("BLOCK4_UTILITY_SUITE", ["B4_03_ProtectedOpeningSmoke_LineupVerified"]),
    "UTL-C3": ("BLOCK4_UTILITY_SUITE", ["B4_05_CtDefensiveHeAndMolotov_UnderActiveSmoke"]),
    "UTL-C4": ("BLOCK4_UTILITY_SUITE", ["B4_04_InternalContextualUtility_PostPlantAllowed"]),
    "UTL-C5": ("BLOCK4_UTILITY_SUITE", ["B4_02_FlashLegitimatelyBlocked_AllyExposedAndOpenLos"]),
    "UTL-C6": ("BLOCK4_UTILITY_SUITE", ["B4_08_W4F4_C4CarrierBlocked_And_EligibleThrowerExecutes"]),
}

CS2_ENV = os.environ.copy()
CS2_ENV.update({
    "CSBOT_POSITIONING_SHADOW_DISABLED": "true",
    "CSBOT_POSITIONING_V4_ENABLED": "true",
    "CSBOT_POSITIONING_V4_FULL_ROUTE_ENABLED": "true",
    "CSBOT_POSITIONING_V4_TR_TWO_BOT_ENABLED": "true",
    "CSBOT_POSITIONING_V4_CT_FULL_TEAM_ENABLED": "true",
    "CSBOT_POSITIONING_V4_CT_FIVE_BOT_ENABLED": "true",
    "CSBOT_POSITIONING_V4_CT_ROTATION_ENABLED": "true",
    "CSBOT_POSITIONING_V4_CT_SHADOW_ONLY_ENABLED": "false",
})


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def classify_suite_attempts(attempts: list[dict[str, Any]]) -> dict[str, Any]:
    """Separa explicitamente PASS, FLAKY_PASS_ON_RETRY e FUNCTIONAL_DEFECT sem mascarar falhas."""
    if not attempts:
        return {"status": "FUNCTIONAL_DEFECT", "flaky": False, "attempts": 0, "failed_scenarios": []}
    last = attempts[-1]
    last_ok = bool(last.get("total", 0) > 0 and last.get("passed", 0) == last.get("total", 0) and not last.get("timeout"))
    first = attempts[0]
    first_ok = bool(first.get("total", 0) > 0 and first.get("passed", 0) == first.get("total", 0) and not first.get("timeout"))
    if first_ok:
        return {"status": "PASS", "flaky": False, "attempts": len(attempts), "failed_scenarios": []}
    if last_ok and len(attempts) > 1:
        failed_earlier: list[str] = []
        for att in attempts[:-1]:
            if att.get("timeout"):
                failed_earlier.append("TIMEOUT")
            else:
                failed_earlier.extend(s.get("ScenarioId", "") for s in att.get("scenarios", []) if not s.get("Passed"))
        return {
            "status": "FLAKY_PASS_ON_RETRY",
            "flaky": True,
            "attempts": len(attempts),
            "failed_scenarios_on_attempt_1": failed_earlier,
            "failed_scenarios": [],
        }
    last_failed = [s.get("ScenarioId", "") for s in last.get("scenarios", []) if not s.get("Passed")]
    return {
        "status": "FUNCTIONAL_DEFECT",
        "flaky": False,
        "attempts": len(attempts),
        "failed_scenarios": last_failed,
    }


def validate_jsonl_file(path: Path) -> dict[str, Any]:
    if not path.is_file():
        return {"exists": False, "bytes": 0, "has_bom": False, "lines": 0, "bad_lines": 0, "valid": False}
    raw = path.read_bytes()
    has_bom = len(raw) >= 3 and raw[:3] == b"\xef\xbb\xbf"
    text = raw.decode("utf-8", errors="replace")
    lines = [ln for ln in text.splitlines() if ln.strip()]
    bad = 0
    for ln in lines:
        try:
            json.loads(ln)
        except Exception:
            bad += 1
    return {
        "exists": True,
        "bytes": len(raw),
        "sha256": sha256_file(path),
        "has_bom": has_bom,
        "lines": len(lines),
        "bad_lines": bad,
        "valid": (not has_bom) and bad == 0 and len(lines) > 0,
    }


def compute_behavior_class_coverage(suite_results: dict[str, dict[str, Any]]) -> dict[str, Any]:
    classes: dict[str, dict[str, Any]] = {}
    covered = 0
    passed = 0
    for cid, (suite_mode, scenario_ids) in BEHAVIOR_CLASS_MAP.items():
        s_res = suite_results.get(suite_mode)
        if not s_res:
            classes[cid] = {"suite": suite_mode, "scenarios": scenario_ids, "status": "NOT_RUN"}
            continue
        scen_map = {s.get("ScenarioId"): bool(s.get("Passed")) for s in s_res.get("last_attempt", {}).get("scenarios", [])}
        all_present = all(sid in scen_map for sid in scenario_ids)
        all_ok = all_present and all(scen_map[sid] for sid in scenario_ids)
        if all_present:
            covered += 1
        if all_ok:
            passed += 1
        classes[cid] = {
            "suite": suite_mode,
            "scenarios": scenario_ids,
            "status": "PASS" if all_ok else ("FAIL" if all_present else "MISSING_SCENARIO"),
            "flaky_suite": bool(s_res.get("classification", {}).get("flaky")),
        }
    return {
        "total_classes": len(BEHAVIOR_CLASS_MAP),
        "covered_classes": covered,
        "passed_classes": passed,
        "classes": classes,
    }


def kill_dedicated() -> None:
    subprocess.run([
        "powershell", "-NoProfile", "-Command",
        "Get-CimInstance Win32_Process -Filter \"Name='cs2.exe'\" -ErrorAction SilentlyContinue "
        "| Where-Object { $_.CommandLine -match '-dedicated' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }"
    ], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=15)
    time.sleep(1.5)


def count_dedicated() -> int:
    proc = subprocess.run([
        "powershell", "-NoProfile", "-Command",
        "@(Get-CimInstance Win32_Process -Filter \"Name='cs2.exe'\" -ErrorAction SilentlyContinue "
        "| Where-Object { $_.CommandLine -match '-dedicated' }).Count"
    ], text=True, capture_output=True, timeout=10)
    out = proc.stdout.strip()
    return int(out) if out.isdigit() else 0


def run_preflight(srv_dir: Path) -> dict[str, Any]:
    local_dll = REPO_ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
    server_dll = srv_dir / "game/csgo/addons/counterstrikesharp/plugins/CsBotManager/CsBotManager.dll"
    local_sha = sha256_file(local_dll) if local_dll.is_file() else "MISSING"
    server_sha = sha256_file(server_dll) if server_dll.is_file() else "MISSING"
    manifest_path = REPO_ROOT / (DEFAULT_MANIFEST if (REPO_ROOT / DEFAULT_MANIFEST).is_file() else FALLBACK_MANIFEST)
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    prot = manifest.get("protected_artifacts", {})
    items = prot if isinstance(prot, list) else [{"path": k, **(v if isinstance(v, dict) else {"sha256": v})} for k, v in prot.items()]
    intact = 0
    for item in items:
        fp = REPO_ROOT / item["path"]
        if fp.is_file() and sha256_file(fp) == item["sha256"]:
            intact += 1
    running_ded = count_dedicated()
    return {
        "local_dll_bytes": local_dll.stat().st_size if local_dll.is_file() else 0,
        "local_dll_sha256": local_sha,
        "server_dll_sha256": server_sha,
        "deploy_parity": (local_sha == server_sha and local_sha != "MISSING"),
        "protected_intact": intact,
        "protected_total": len(items),
        "running_dedicated_before": running_ded,
    }


def run_xunit() -> dict[str, Any]:
    flt = "|".join(f"FullyQualifiedName~{cls}" for cls in XUNIT_CLASSES)
    cmd = [
        "dotnet", "test", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj",
        "-c", "Release", "--no-restore", "--filter", flt, "--verbosity", "minimal",
        "--", "RunConfiguration.MaxCpuCount=1",
    ]
    t0 = time.time()
    proc = subprocess.run(cmd, cwd=str(REPO_ROOT), text=True, capture_output=True)
    elapsed = round(time.time() - t0, 2)
    tail = (proc.stdout + "\n" + proc.stderr).splitlines()[-15:]
    return {
        "command": " ".join(cmd),
        "returncode": proc.returncode,
        "passed": proc.returncode == 0,
        "classes_count": len(XUNIT_CLASSES),
        "elapsed_s": elapsed,
        "output_tail": tail,
    }


def copy_recent_artifacts(srv_dbg: Path, rep_dir: Path, out_dir: Path, t0: float, copy_latency: bool) -> dict[str, list[str]]:
    copied: dict[str, list[str]] = {"latency": [], "decision_trace": [], "freeze_time": []}
    if copy_latency:
        for src_name, dst_name in [
            ("csbot_component_latency_audit.json", "block5_component_latency_audit.json"),
            ("server_tick_latency_audit.json", "block5_server_tick_latency_audit.json"),
            ("mlmove_latency_audit.json", "block5_mlmove_latency_audit.json"),
        ]:
            for base in (rep_dir, srv_dbg):
                cand = base / src_name
                if cand.is_file() and cand.stat().st_mtime >= (t0 - 2.0):
                    dest = out_dir / dst_name
                    shutil.copy2(cand, dest)
                    copied["latency"].append(dest.relative_to(REPO_ROOT).as_posix() if dest.is_relative_to(REPO_ROOT) else dest.as_posix())
                    break
    for prefix, bucket in [("decision_trace_audit_", "decision_trace"), ("freeze_time_c4_audit_", "freeze_time"), ("freeze_time_c4_summary_", "freeze_time")]:
        cands = [p for p in srv_dbg.glob(f"{prefix}*") if p.is_file() and p.stat().st_mtime >= (t0 - 2.0)]
        cands.sort(key=lambda x: x.stat().st_mtime, reverse=True)
        if cands:
            dest = out_dir / cands[0].name
            shutil.copy2(cands[0], dest)
            copied[bucket].append(dest.relative_to(REPO_ROOT).as_posix() if dest.is_relative_to(REPO_ROOT) else dest.as_posix())
    return copied


def run_cs2_suite_once(srv_dir: Path, out_dir: Path, mode: str, out_name: str, max_wait: int, attempt_idx: int) -> dict[str, Any]:
    kill_dedicated()
    cs2_exe = srv_dir / "game/bin/win64/cs2.exe"
    dbg = srv_dir / "debug_logs"
    dbg.mkdir(parents=True, exist_ok=True)
    req_flag = dbg / "utility_scenarios_request.flag"
    done_flag = dbg / "utility_scenarios_done.flag"
    if done_flag.exists():
        done_flag.unlink()
    req_flag.write_text(mode, encoding="utf-8")

    cmd = [
        str(cs2_exe), "-dedicated", "-insecure", "+sv_lan", "1", "-port", "27016",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+bot_quota", "10", "+bot_quota_mode", "fill", "+exec", "ai_competitive.cfg",
    ]
    stdout_log = out_dir / f"{mode.lower()}_a{attempt_idx}_stdout.log"
    stderr_log = out_dir / f"{mode.lower()}_a{attempt_idx}_stderr.log"
    t0 = time.time()
    print(f"[CONSOLIDATED] START {mode} attempt={attempt_idx} (max_wait={max_wait}s)", flush=True)
    with stdout_log.open("wb") as fo, stderr_log.open("wb") as fe:
        proc = subprocess.Popen(cmd, cwd=str(srv_dir), stdout=fo, stderr=fe, env=CS2_ENV)
        try:
            while time.time() - t0 < max_wait:
                if done_flag.is_file() and done_flag.stat().st_mtime >= (t0 - 1.0):
                    rep_path = Path(done_flag.read_text(encoding="utf-8", errors="replace").strip())
                    if rep_path.is_file():
                        time.sleep(0.6)
                        dest = out_dir / out_name
                        attempt_dest = out_dir / f"{Path(out_name).stem}_a{attempt_idx}.json"
                        shutil.copy2(rep_path, attempt_dest)
                        shutil.copy2(rep_path, dest)
                        data = json.loads(dest.read_text(encoding="utf-8"))
                        passed = int(data.get("passed_scenarios", 0))
                        total = int(data.get("total_scenarios", 0))
                        stdout_txt = stdout_log.read_text(encoding="utf-8", errors="replace")
                        stderr_txt = stderr_log.read_text(encoding="utf-8", errors="replace")
                        exc_count = sum(
                            1 for ln in (stdout_txt + "\n" + stderr_txt).splitlines()
                            if "Unhandled exception" in ln or ("System." in ln and "Exception" in ln)
                        )
                        copied = copy_recent_artifacts(dbg, rep_path.parent, out_dir, t0, copy_latency=(mode == "BLOCK4_UTILITY_SUITE"))
                        elapsed = round(time.time() - t0, 1)
                        print(f"[CONSOLIDATED] DONE {mode} attempt={attempt_idx}: {passed}/{total} PASS exc={exc_count} ({elapsed}s)", flush=True)
                        return {
                            "mode": mode,
                            "attempt": attempt_idx,
                            "passed": passed,
                            "total": total,
                            "elapsed_s": elapsed,
                            "stdout_exceptions": exc_count,
                            "report": dest.relative_to(REPO_ROOT).as_posix() if dest.is_relative_to(REPO_ROOT) else dest.as_posix(),
                            "scenarios": data.get("scenarios", []),
                            "copied_artifacts": copied,
                            "timeout": False,
                        }
                if proc.poll() is not None:
                    print(f"[CONSOLIDATED] EXITED EARLY {mode} attempt={attempt_idx} rc={proc.returncode}", flush=True)
                    break
                time.sleep(2.0)
            return {
                "mode": mode,
                "attempt": attempt_idx,
                "passed": 0,
                "total": 0,
                "elapsed_s": round(time.time() - t0, 1),
                "stdout_exceptions": 0,
                "scenarios": [],
                "copied_artifacts": {},
                "timeout": True,
            }
        finally:
            try: proc.terminate()
            except Exception: pass
            try: proc.wait(timeout=5)
            except Exception: pass
            kill_dedicated()
            try:
                if req_flag.exists():
                    req_flag.unlink()
            except Exception:
                pass


def main() -> int:
    parser = argparse.ArgumentParser(description="Runner consolidado de regressão CsBot (QA-03)")
    parser.add_argument("--profile", choices=["full", "unit-only", "cs2-only"], default="full")
    parser.add_argument("--suites", nargs="*", default=None)
    parser.add_argument("--flakiness-retries", type=int, default=1)
    parser.add_argument("--output-dir", default="reports/melhorias_pro/melhoria_pro_v3/block5_integrated_prep")
    parser.add_argument("--server-dir", default=str(DEFAULT_SRV))
    args = parser.parse_args()

    out_dir = Path(args.output_dir)
    if not out_dir.is_absolute():
        out_dir = REPO_ROOT / out_dir
    out_dir.mkdir(parents=True, exist_ok=True)
    srv_dir = Path(args.server_dir)

    preflight = run_preflight(srv_dir)
    print(f"[PREFLIGHT] parity={preflight['deploy_parity']} protected={preflight['protected_intact']}/{preflight['protected_total']} running_dedicated={preflight['running_dedicated_before']}", flush=True)
    if args.profile in ("full", "cs2-only"):
        if not preflight["deploy_parity"] or preflight["protected_intact"] != preflight["protected_total"]:
            print("[PREFLIGHT] FAILED parity or protected integrity check.", flush=True)
            return 2

    xunit_res = None
    if args.profile in ("full", "unit-only"):
        xunit_res = run_xunit()
        print(f"[XUNIT] passed={xunit_res['passed']} classes={xunit_res['classes_count']} ({xunit_res['elapsed_s']}s)", flush=True)
        for ln in xunit_res["output_tail"][-5:]:
            print("  " + ln, flush=True)
        if not xunit_res["passed"] and args.profile == "unit-only":
            return 1

    suite_results: dict[str, dict[str, Any]] = {}
    all_dt_files: list[str] = []
    all_ft_files: list[str] = []
    if args.profile in ("full", "cs2-only"):
        selected = set(args.suites) if args.suites else None
        for mode, out_name, max_wait in CS2_SUITES:
            if selected and mode not in selected:
                continue
            attempts: list[dict[str, Any]] = []
            max_attempts = 1 + max(0, args.flakiness_retries)
            for a in range(1, max_attempts + 1):
                res = run_cs2_suite_once(srv_dir, out_dir, mode, out_name, max_wait, a)
                attempts.append(res)
                ca = res.get("copied_artifacts", {})
                all_dt_files.extend(ca.get("decision_trace", []))
                all_ft_files.extend(ca.get("freeze_time", []))
                if res["total"] > 0 and res["passed"] == res["total"] and not res["timeout"]:
                    break
            cls = classify_suite_attempts(attempts)
            last = attempts[-1]
            suite_results[mode] = {
                "classification": cls,
                "last_attempt": {k: v for k, v in last.items() if k != "scenarios"} | {"scenarios": last.get("scenarios", [])},
                "attempts_summary": [
                    {
                        "attempt": x["attempt"],
                        "passed": x["passed"],
                        "total": x["total"],
                        "elapsed_s": x["elapsed_s"],
                        "stdout_exceptions": x["stdout_exceptions"],
                        "timeout": x["timeout"],
                    }
                    for x in attempts
                ],
            }

    # Validate latest copied JSONL observability logs
    dt_unique = sorted(set(f for f in all_dt_files if f.endswith(".jsonl")))
    ft_unique = sorted(set(f for f in all_ft_files if f.endswith(".jsonl")))
    dt_validation = {f: validate_jsonl_file(REPO_ROOT / f) for f in dt_unique}
    ft_validation = {f: validate_jsonl_file(REPO_ROOT / f) for f in ft_unique}

    total_passed = sum(v["last_attempt"]["passed"] for v in suite_results.values())
    total_scenarios = sum(v["last_attempt"]["total"] for v in suite_results.values())
    total_exc = sum(
        sum(att.get("stdout_exceptions", 0) for att in v["attempts_summary"])
        for v in suite_results.values()
    )
    flaky_suites = [m for m, v in suite_results.items() if v["classification"]["flaky"]]
    defect_suites = [m for m, v in suite_results.items() if v["classification"]["status"] == "FUNCTIONAL_DEFECT"]
    cov = compute_behavior_class_coverage(suite_results)

    report = {
        "schema": "csbot.consolidated_regression.v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "CONTROLLED_SERVER_SCENARIO" if args.profile != "unit-only" else "UNIT_TEST",
        "profile": args.profile,
        "preflight": preflight,
        "xunit": xunit_res,
        "suites_total_passed": total_passed,
        "suites_total_scenarios": total_scenarios,
        "stdout_exceptions_total": total_exc,
        "flaky_suites": flaky_suites,
        "functional_defects": defect_suites,
        "running_dedicated_after": count_dedicated(),
        "behavior_class_coverage": cov,
        "decision_trace_jsonl_validation": dt_validation,
        "freeze_time_jsonl_validation": ft_validation,
        "suites": {
            m: {
                "classification": v["classification"],
                "passed": v["last_attempt"]["passed"],
                "total": v["last_attempt"]["total"],
                "elapsed_s": v["last_attempt"]["elapsed_s"],
                "stdout_exceptions": v["last_attempt"]["stdout_exceptions"],
                "report": v["last_attempt"].get("report", ""),
                "attempts_summary": v["attempts_summary"],
            }
            for m, v in suite_results.items()
        },
    }
    rep_file = out_dir / "consolidated_regression_report.json"
    rep_file.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(
        f"[CONSOLIDATED] WRITTEN {rep_file.relative_to(REPO_ROOT).as_posix() if rep_file.is_relative_to(REPO_ROOT) else rep_file.as_posix()} | "
        f"CS2={total_passed}/{total_scenarios} exc={total_exc} flaky={len(flaky_suites)} defects={len(defect_suites)} "
        f"classes={cov['passed_classes']}/{cov['total_classes']} running_dedicated={report['running_dedicated_after']}",
        flush=True,
    )
    dt_all_ok = (len(dt_validation) > 0 and all(v["valid"] for v in dt_validation.values())) if args.profile in ("full", "cs2-only") else True
    ft_all_ok = (len(ft_validation) > 0 and all(v["valid"] for v in ft_validation.values())) if args.profile in ("full", "cs2-only") else True
    cov_ok = (cov["passed_classes"] == cov["total_classes"]) if (args.profile in ("full", "cs2-only") and not args.suites) else True
    ok = (
        (xunit_res is None or xunit_res["passed"])
        and len(defect_suites) == 0
        and total_exc == 0
        and report["running_dedicated_after"] == 0
        and dt_all_ok
        and ft_all_ok
        and cov_ok
    )
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
