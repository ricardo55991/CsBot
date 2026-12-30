from __future__ import annotations

import json
import os
import socket
import subprocess
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import common  # noqa: E402


def run_human_debug_script(script_name: str, extra_args: list[str], cwd: Path | None = None) -> dict:
    script_path = common.REPO_ROOT / "tools" / "human_debug" / script_name
    env = os.environ.copy()
    env["CSBOT_BAT_NO_PAUSE"] = "1"
    cmd = [sys.executable, str(script_path), *extra_args]
    t0 = time.time()
    proc = subprocess.run(cmd, cwd=str(cwd or common.REPO_ROOT), env=env, capture_output=True, text=True, check=False)
    return {
        "script": script_name,
        "args": extra_args,
        "cwd": str(cwd or common.REPO_ROOT),
        "exit_code": proc.returncode,
        "elapsed_s": round(time.time() - t0, 2),
        "stdout_tail": proc.stdout[-1800:],
        "stderr_tail": proc.stderr[-800:],
    }


def probe_udp_a2s_info(host: str = "127.0.0.1", port: int = 27015, timeout_s: float = 3.0) -> dict:
    """Real Source Engine A2S_INFO UDP query proving server accepts connections during warmup."""
    query = b"\xff\xff\xff\xffTSource Engine Query\x00"
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    sock.settimeout(timeout_s)
    try:
        sock.sendto(query, (host, port))
        data, addr = sock.recvfrom(4096)
        # Handle A2S_INFO challenge response (0x41)
        if len(data) >= 9 and data[4] == 0x41:
            challenge = data[5:9]
            sock.sendto(query + challenge, (host, port))
            data, addr = sock.recvfrom(4096)
        return {
            "reachable": True,
            "endpoint": f"{addr[0]}:{addr[1]}",
            "response_bytes": len(data),
            "header_byte_hex": hex(data[4]) if len(data) > 4 else None,
        }
    except Exception as exc:
        return {"reachable": False, "error": str(exc)}
    finally:
        sock.close()


def main() -> int:
    cand_sha = common.sha256_file(common.CANDIDATE_DLL)

    # 1. Preflight negative test (invalid SHA) + external cwd preflight
    bad_hash_res = run_human_debug_script(
        "start_human_debug.py",
        ["--mode", "SPECTATOR_5V5_FULL_MATCH_DEBUG", "--preflight-only", "--expected-candidate-sha", "0" * 64],
        cwd=Path("C:/Windows/Temp"),
    )
    ext_cwd_preflight = run_human_debug_script(
        "start_human_debug.py",
        ["--mode", "SPECTATOR_5V5_FULL_MATCH_DEBUG", "--preflight-only", "--expected-candidate-sha", cand_sha],
        cwd=Path("C:/Windows/Temp"),
    )
    if bad_hash_res["exit_code"] != 11 or ext_cwd_preflight["exit_code"] != 0:
        raise RuntimeError(f"Preflight checks failed: bad={bad_hash_res['exit_code']} ext={ext_cwd_preflight['exit_code']}")

    # 2. Real physical start in SPECTATOR_5V5_FULL_MATCH_DEBUG with real 120s CS2 warmup
    start_res = run_human_debug_script(
        "start_human_debug.py",
        [
            "--mode", "SPECTATOR_5V5_FULL_MATCH_DEBUG",
            "--map", "de_mirage",
            "--expected-candidate-sha", cand_sha,
            "--smoke-trigger",
            "--wait-ready-timeout", "90",
        ],
        cwd=Path("C:/Windows/Temp"),
    )
    if start_res["exit_code"] != 0:
        raise RuntimeError(f"start_human_debug.py failed: {start_res}")

    active_meta = json.loads(common.ACTIVE_SESSION_FILE.read_text(encoding="utf-8-sig"))
    session_dir = Path(active_meta["session_dir"])
    cs2_while_running = common.count_cs2_processes()
    server_sha_during = common.sha256_file(common.SERVER_DLL)
    ready_flag_data = json.loads((session_dir / "server_ready.flag").read_text(encoding="utf-8-sig"))

    # 3. Probe real UDP connection reachability during warmup
    time.sleep(3.0)
    a2s_probe = probe_udp_a2s_info("127.0.0.1", 27015)

    # 4. Wait for real 120s CS2 warmup to finish naturally and transition into Official Round 1 (max 165s)
    warmup_lifecycle_path = session_dir / "warmup_lifecycle.json"
    deadline = time.time() + 165.0
    transitioned = False
    while time.time() < deadline:
        if warmup_lifecycle_path.exists():
            transitioned = True
            break
        if common.count_cs2_processes() == 0:
            break
        time.sleep(1.5)

    # Give ~12 seconds into Official Round 1 so OFFICIAL_MATCH ticks, events and official smoke incident are captured
    if transitioned:
        time.sleep(12.0)

    # 5. Collect snapshot while server is running (must NOT kill server or touch DLL)
    collect_res = run_human_debug_script("collect_human_debug.py", [], cwd=Path("C:/Windows/Temp"))
    cs2_after_collect = common.count_cs2_processes()

    # 6. Stop (1st call: graceful flush + human_session_report.md + R8 rollback)
    stop1_res = run_human_debug_script("stop_human_debug.py", [], cwd=Path("C:/Windows/Temp"))
    cs2_after_stop1 = common.count_cs2_processes()
    server_sha_after_stop1 = common.sha256_file(common.SERVER_DLL)
    temp_exists_after_stop1 = common.TEMP_DEBUG_PLUGIN_DIR.exists()

    # 7. Stop (2nd call: idempotency) + Restore (idempotency)
    stop2_res = run_human_debug_script("stop_human_debug.py", [], cwd=Path("C:/Windows/Temp"))
    cs2_after_stop2 = common.count_cs2_processes()
    server_sha_after_stop2 = common.sha256_file(common.SERVER_DLL)

    restore_res = run_human_debug_script("restore_baseline.py", [], cwd=Path("C:/Windows/Temp"))
    cs2_after_restore = common.count_cs2_processes()
    server_sha_after_restore = common.sha256_file(common.SERVER_DLL)
    temp_exists_after_restore = common.TEMP_DEBUG_PLUGIN_DIR.exists()

    summary_data = json.loads((session_dir / "session_summary.json").read_text(encoding="utf-8-sig"))
    files_val = summary_data["files_validation"]
    warmup_lifecycle = summary_data.get("warmup_lifecycle") or {}
    human_report_path = session_dir / "human_session_report.md"
    human_report_text = human_report_path.read_text(encoding="utf-8-sig") if human_report_path.exists() else ""

    # Parse ticks to verify WARMUP vs OFFICIAL_MATCH separation and 5 CT + 5 TR roster
    warmup_ticks = 0
    official_ticks = 0
    max_ct_bots = 0
    max_tr_bots = 0
    tick_path = session_dir / "telemetry_ticks.jsonl"
    if tick_path.exists():
        for ln in tick_path.read_text(encoding="utf-8-sig").splitlines():
            if not ln.strip():
                continue
            rec = json.loads(ln)
            if rec.get("phase") == "WARMUP":
                warmup_ticks += 1
            elif rec.get("phase") == "OFFICIAL_MATCH":
                official_ticks += 1
            max_ct_bots = max(max_ct_bots, int(rec.get("ct_bots", 0)))
            max_tr_bots = max(max_tr_bots, int(rec.get("tr_bots", 0)))

    milestones = warmup_lifecycle.get("EmittedCountdownMilestones", [])
    cleanup = warmup_lifecycle.get("WarmupStateCleanupResult", {})
    actual_warmup_s = float(warmup_lifecycle.get("WarmupDurationActualS", 0.0))

    warmup_120_pass = (
        ready_flag_data.get("warmup_duration_configured_s") == 120
        and ready_flag_data.get("mp_freezetime") == 12
        and transitioned
        and 105.0 <= actual_warmup_s <= 135.0
        and all(m in milestones for m in ["120s", "60s", "30s", "10s", "5s", "MATCH_STARTING"])
        and a2s_probe.get("reachable") is True
    )
    isolation_pass = (
        warmup_ticks >= 20
        and official_ticks >= 10
        and summary_data.get("warmup_incident_count", 0) >= 1
        and cleanup.get("CleanupStatus") == "CLEAN_ZERO_LEAK"
        and cleanup.get("LeakedDeathsCount") == 0
        and cleanup.get("LeakedPlansCount") == 0
        and cleanup.get("LeakedAuthorityLeasesCount") == 0
        and cleanup.get("LeakedCommandsCount") == 0
        and cleanup.get("LeakedIncidentsCount") == 0
    )
    round1_clean_pass = (
        transitioned
        and cleanup.get("ConfirmedFiveTrFiveCt") is True
        and cleanup.get("SpectatorOutsideTeamSlots") is True
        and cleanup.get("OfficialInitialCtScore") == 0
        and cleanup.get("OfficialInitialTrScore") == 0
        and bool(warmup_lifecycle.get("OfficialRound1UniqueId"))
        and max_ct_bots == 5
        and max_tr_bots == 5
        and human_report_path.exists()
        and "HUMAN_SPECTATOR_PRESENT_AT_MATCH_START" in human_report_text
        and "120" in human_report_text
    )

    smoke_pass = (
        bad_hash_res["exit_code"] == 11
        and ext_cwd_preflight["exit_code"] == 0
        and start_res["exit_code"] == 0
        and cs2_while_running >= 1
        and server_sha_during == cand_sha
        and ready_flag_data.get("ready") is True
        and ready_flag_data.get("mode") == "SPECTATOR_5V5_FULL_MATCH_DEBUG"
        and collect_res["exit_code"] == 0
        and cs2_after_collect >= 1
        and stop1_res["exit_code"] == 0
        and cs2_after_stop1 == 0
        and server_sha_after_stop1 == common.R8_EXPECTED_SHA256
        and not temp_exists_after_stop1
        and files_val["telemetry_ticks.jsonl"]["invalid_lines"] == 0
        and files_val["match_events.jsonl"]["invalid_lines"] == 0
        and warmup_120_pass
        and isolation_pass
        and round1_clean_pass
    )

    rollback_pass = (
        stop1_res["exit_code"] == 0
        and stop2_res["exit_code"] == 0
        and restore_res["exit_code"] == 0
        and cs2_after_stop1 == 0
        and cs2_after_stop2 == 0
        and cs2_after_restore == 0
        and server_sha_after_stop1 == common.R8_EXPECTED_SHA256
        and server_sha_after_stop2 == common.R8_EXPECTED_SHA256
        and server_sha_after_restore == common.R8_EXPECTED_SHA256
        and not temp_exists_after_stop1
        and not temp_exists_after_restore
        and common.CANDIDATE_DLL.exists()
        and (session_dir / "session_summary.json").exists()
        and human_report_path.exists()
    )

    smoke_report = {
        "schema_version": "human_debug_smoke_test_results_v2",
        "generated_at_utc": common.utc_now_iso(),
        "data_classification": "REAL",
        "human_session_started": False,
        "status": "PASS" if smoke_pass else "FAIL",
        "warmup_gates": {
            "DEBUG_WARMUP_120_SECONDS": "PASS" if warmup_120_pass else "FAIL",
            "SPECTATOR_JOIN_DURING_WARMUP": "PASS" if (a2s_probe.get("reachable") and cleanup.get("SpectatorOutsideTeamSlots") and max_ct_bots == 5 and max_tr_bots == 5) else "FAIL",
            "WARMUP_MATCH_STATE_ISOLATION": "PASS" if isolation_pass else "FAIL",
            "OFFICIAL_ROUND_ONE_CLEAN_START": "PASS" if round1_clean_pass else "FAIL",
        },
        "session_id": active_meta["session_id"],
        "session_dir_rel": active_meta["session_dir_rel"],
        "human_session_report_rel": str(human_report_path.relative_to(common.REPO_ROOT)).replace("\\", "/"),
        "preflight_bad_hash_rejected": {"exit_code": bad_hash_res["exit_code"], "pass": bad_hash_res["exit_code"] == 11},
        "external_cwd_preflight": {"exit_code": ext_cwd_preflight["exit_code"], "cwd": "C:/Windows/Temp", "pass": ext_cwd_preflight["exit_code"] == 0},
        "udp_a2s_info_probe_during_warmup": a2s_probe,
        "start_script": start_res,
        "collect_script": collect_res,
        "ready_flag": ready_flag_data,
        "cs2_processes_while_running": cs2_while_running,
        "cs2_processes_after_collect": cs2_after_collect,
        "server_dll_sha256_during_run": server_sha_during,
        "candidate_dll_sha256": cand_sha,
        "max_ct_bots_observed": max_ct_bots,
        "max_tr_bots_observed": max_tr_bots,
        "max_bots_observed_in_normal_match": max_ct_bots + max_tr_bots,
        "warmup_ticks_observed": warmup_ticks,
        "official_match_ticks_observed": official_ticks,
        "warmup_lifecycle": warmup_lifecycle,
        "flushed_gracefully": summary_data.get("flushed_gracefully"),
        "files_validation": files_val,
        "incident_count": summary_data.get("incident_count"),
        "warmup_incident_count": summary_data.get("warmup_incident_count"),
        "official_incident_count": summary_data.get("official_incident_count"),
        "incidents_preview": summary_data.get("incidents_preview"),
    }
    rollback_report = {
        "schema_version": "human_debug_rollback_rehearsal_v2",
        "generated_at_utc": common.utc_now_iso(),
        "data_classification": "REAL",
        "status": "PASS" if rollback_pass else "FAIL",
        "stop_first_call": {"exit_code": stop1_res["exit_code"], "cs2_after": cs2_after_stop1, "server_sha256": server_sha_after_stop1, "temp_plugin_exists": temp_exists_after_stop1},
        "stop_second_call_idempotent": {"exit_code": stop2_res["exit_code"], "cs2_after": cs2_after_stop2, "server_sha256": server_sha_after_stop2},
        "restore_baseline_call_idempotent": {"exit_code": restore_res["exit_code"], "cs2_after": cs2_after_restore, "server_sha256": server_sha_after_restore, "temp_plugin_exists": temp_exists_after_restore},
        "expected_r8_sha256": common.R8_EXPECTED_SHA256,
        "r8_restored_verified": server_sha_after_restore == common.R8_EXPECTED_SHA256,
        "candidate_local_preserved": common.CANDIDATE_DLL.exists(),
        "evidences_preserved": (session_dir / "session_summary.json").exists() and human_report_path.exists(),
        "promoted_to_production": False,
    }

    common.atomic_write_json(common.PREP_OUT_DIR / "debug_smoke_test_results.json", smoke_report)
    common.atomic_write_json(common.PREP_OUT_DIR / "debug_rollback_rehearsal.json", rollback_report)
    print(json.dumps({
        "smoke_status": smoke_report["status"],
        "rollback_status": rollback_report["status"],
        "warmup_gates": smoke_report["warmup_gates"],
        "actual_warmup_s": actual_warmup_s,
        "milestones": milestones,
        "a2s_reachable": a2s_probe.get("reachable"),
        "ct_tr_bots": f"{max_ct_bots}CT/{max_tr_bots}TR",
        "warmup_ticks": warmup_ticks,
        "official_ticks": official_ticks,
        "warmup_incidents": summary_data.get("warmup_incident_count"),
        "official_incidents": summary_data.get("official_incident_count"),
        "final_server_r8_match": server_sha_after_restore == common.R8_EXPECTED_SHA256,
    }))
    return 0 if (smoke_pass and rollback_pass) else 1


if __name__ == "__main__":
    raise SystemExit(main())
