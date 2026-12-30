import hashlib
import json
import os
import shutil
import subprocess
import sys
import threading
import time
from datetime import datetime, timezone

SERVER_ROOT = r"E:\CS2_AI_Server"
CS2_EXE = os.path.join(SERVER_ROOT, r"game\bin\win64\cs2.exe")
DEBUG_LOGS = os.path.join(SERVER_ROOT, "debug_logs")
PLUGIN_LOGS = os.path.join(SERVER_ROOT, r"game\csgo\addons\counterstrikesharp\plugins\CsBotManager\logs")
OUT_BASE = r"c:\Users\ricar\OneDrive\Documentos\Dev\CsBot\reports\melhorias_pro\melhoria_pro_v3\wave3_performance_authority"

ENV_FLAGS = {
    "CSBOT_POSITIONING_SHADOW_DISABLED": "true",
    "CSBOT_POSITIONING_V4_ENABLED": "true",
    "CSBOT_POSITIONING_V4_FULL_ROUTE_ENABLED": "true",
    "CSBOT_POSITIONING_V4_TR_TWO_BOT_ENABLED": "true",
    "CSBOT_POSITIONING_V4_CT_FULL_TEAM_ENABLED": "true",
    "CSBOT_POSITIONING_V4_CT_FIVE_BOT_ENABLED": "true",
    "CSBOT_POSITIONING_V4_CT_ROTATION_ENABLED": "true",
}

BENCH_FLAGS = [
    "bench_mode.flag", "auto_bench_seconds.flag", "bench_completed.flag",
    "auto_debug.flag", "match_completed.flag", "mlmove_disabled.flag",
    "utility_scenarios_request.flag", "utility_scenarios_done.flag", "auto_spottest.flag",
]


def sha256(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for ch in iter(lambda: f.read(1 << 20), b""):
            h.update(ch)
    return h.hexdigest()


def kill_dedicated_only():
    cmd = (
        f"$srv='{SERVER_ROOT}'.ToLower(); "
        "$procs=@(Get-CimInstance Win32_Process | Where-Object { "
        "$_.Name -eq 'cs2.exe' -and (($_.ExecutablePath -and $_.ExecutablePath.ToLower().StartsWith($srv)) "
        "-or ($_.CommandLine -and ($_.CommandLine.ToLower().Contains($srv) -or $_.CommandLine -match '(^|\\s)-dedicated(\\s|$)'))) }); "
        "foreach ($p in $procs) { Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue }; "
        "Write-Output $procs.Count"
    )
    res = subprocess.run(["powershell", "-NoProfile", "-Command", cmd], capture_output=True, text=True)
    return (res.stdout or "0").strip()


def clear_flags():
    for fn in BENCH_FLAGS:
        p = os.path.join(DEBUG_LOGS, fn)
        if os.path.exists(p):
            try:
                os.remove(p)
            except Exception:
                pass


def sample_proc_stats(pid, stop_evt, samples):
    prev_cpu = None
    prev_t = None
    ncpu = os.cpu_count() or 1
    while not stop_evt.is_set():
        time.sleep(1.5)
        try:
            cmd = f"$p=Get-Process -Id {pid} -ErrorAction Stop; Write-Output ($p.CPU.ToString('F4',[cultureinfo]::InvariantCulture)+'|'+$p.WorkingSet64+'|'+$p.PrivateMemorySize64+'|'+$p.Threads.Count)"
            r = subprocess.run(["powershell", "-NoProfile", "-Command", cmd], capture_output=True, text=True)
            out = (r.stdout or "").strip()
            if "|" not in out:
                continue
            cpu_s, ws, pm, nt = out.split("|")
            cpu_val = float(cpu_s)
            now_t = time.time()
            p_cpu = ((cpu_val - prev_cpu) / (now_t - prev_t)) * 100.0 if (prev_cpu is not None and now_t > prev_t) else 0.0
            prev_cpu, prev_t = cpu_val, now_t
            samples.append({
                "ts": now_t,
                "proc_cpu_pct_1core": round(p_cpu, 2),
                "proc_cpu_pct_host": round(p_cpu / ncpu, 2),
                "rss_mb": round(int(ws) / (1024 * 1024), 2),
                "num_threads": int(nt),
            })
        except Exception:
            break


def count_lines_and_valid_json(path):
    if not os.path.isfile(path):
        return {"exists": False, "size_bytes": 0, "lines": 0, "invalid_json_lines": 0}
    lines = 0
    bad = 0
    with open(path, "r", encoding="utf-8") as f:
        for line in f:
            s = line.strip()
            if not s:
                continue
            lines += 1
            try:
                json.loads(s)
            except Exception:
                bad += 1
    return {"exists": True, "size_bytes": os.path.getsize(path), "lines": lines, "invalid_json_lines": bad}


def main():
    label = sys.argv[1] if len(sys.argv) > 1 else "before"
    dur = int(sys.argv[2]) if len(sys.argv) > 2 else 55

    bench_dir = os.path.join(OUT_BASE, f"bench_{label}")
    os.makedirs(bench_dir, exist_ok=True)
    os.makedirs(DEBUG_LOGS, exist_ok=True)

    kill_dedicated_only()
    time.sleep(1.5)
    clear_flags()

    tr_trace_path = os.path.join(PLUGIN_LOGS, "positioning_v4_tick_trace.jsonl")
    tr_events_path = os.path.join(PLUGIN_LOGS, "positioning_v4_full_route_events.jsonl")
    tr_summary_path = os.path.join(PLUGIN_LOGS, "positioning_v4_full_route_summary.json")
    ct_summary_path = os.path.join(PLUGIN_LOGS, "positioning_v4_ct_full_team_summary.json")
    for p in (
        tr_trace_path, tr_events_path, tr_summary_path, ct_summary_path,
        os.path.join(DEBUG_LOGS, "server_tick_latency_audit_full_standard.json"),
        os.path.join(DEBUG_LOGS, "csbot_component_latency_audit_full_standard.json"),
        os.path.join(DEBUG_LOGS, "mlmove_latency_audit_full_standard.json"),
    ):
        if os.path.exists(p):
            try:
                os.remove(p)
            except Exception:
                pass

    with open(os.path.join(DEBUG_LOGS, "bench_mode.flag"), "w", encoding="utf-8") as f:
        f.write("full_standard")
    with open(os.path.join(DEBUG_LOGS, "auto_bench_seconds.flag"), "w", encoding="utf-8") as f:
        f.write(str(dur))

    env = os.environ.copy()
    env.update(ENV_FLAGS)
    args = [
        CS2_EXE, "-dedicated", "-insecure", "+sv_lan", "1", "-port", "27016",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+bot_quota", "10", "+bot_quota_mode", "fill",
        "+mp_spectators_max", "4", "+exec", "ai_competitive.cfg",
    ]
    stdout_path = os.path.join(bench_dir, f"stdout_{label}.log")
    t0 = time.time()
    samples = []
    stop_evt = threading.Event()
    done_flag = os.path.join(DEBUG_LOGS, "bench_completed.flag")
    completed = False
    dll_path = r"E:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll"
    dll_sha = sha256(dll_path)

    print(f"=== WAVE3 BENCH: {label} ({dur}s, tv_enable=1, dll={dll_sha[:12]}...) ===", flush=True)
    with open(stdout_path, "w", encoding="utf-8", errors="replace") as logf:
        proc = subprocess.Popen(args, cwd=SERVER_ROOT, env=env, stdout=logf, stderr=subprocess.STDOUT)
        sampler = threading.Thread(target=sample_proc_stats, args=(proc.pid, stop_evt, samples), daemon=True)
        sampler.start()
        while (time.time() - t0) < dur + 100:
            if os.path.isfile(done_flag):
                completed = True
                break
            if proc.poll() is not None:
                break
            time.sleep(1.0)
        stop_evt.set()
        sampler.join(timeout=2.0)
        try:
            proc.terminate()
            proc.wait(timeout=8)
        except Exception:
            kill_dedicated_only()
        kill_dedicated_only()

    elapsed = round(time.time() - t0, 2)
    clear_flags()

    p_cpus = [s["proc_cpu_pct_1core"] for s in samples if s["proc_cpu_pct_1core"] > 0]
    rss_vals = [s["rss_mb"] for s in samples]
    ncpu = os.cpu_count() or 1
    avg1 = round(sum(p_cpus) / len(p_cpus), 2) if p_cpus else 0.0

    rec = {
        "schema": "csbot.wave3_bench.v1",
        "label": label,
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "dll_sha256": dll_sha,
        "duration_requested_s": dur,
        "tv_enable": 1,
        "completed": completed,
        "wall_elapsed_s": elapsed,
        "os_summary": {
            "samples": len(samples),
            "proc_cpu_1core_avg_pct": avg1,
            "proc_cpu_1core_max_pct": round(max(p_cpus), 2) if p_cpus else 0.0,
            "proc_cpu_host_avg_pct": round(avg1 / ncpu, 2),
            "rss_mb_avg": round(sum(rss_vals) / len(rss_vals), 2) if rss_vals else 0.0,
            "rss_mb_peak": round(max(rss_vals), 2) if rss_vals else 0.0,
        },
        "tr_trace_integrity": count_lines_and_valid_json(tr_trace_path),
        "tr_events_integrity": count_lines_and_valid_json(tr_events_path),
        "tr_summary": json.load(open(tr_summary_path, encoding="utf-8-sig")) if os.path.isfile(tr_summary_path) else None,
        "ct_summary": json.load(open(ct_summary_path, encoding="utf-8-sig")) if os.path.isfile(ct_summary_path) else None,
    }
    for key, src_name in [
        ("server_tick", "server_tick_latency_audit_full_standard.json"),
        ("components", "csbot_component_latency_audit_full_standard.json"),
        ("mlmove_latency", "mlmove_latency_audit_full_standard.json"),
    ]:
        src = os.path.join(DEBUG_LOGS, src_name)
        if os.path.isfile(src):
            shutil.copy2(src, os.path.join(bench_dir, src_name))
            rec[key] = json.load(open(src, encoding="utf-8-sig"))
        else:
            rec[key] = None

    out_path = os.path.join(OUT_BASE, f"bench_{label}.json")
    with open(out_path, "w", encoding="utf-8") as f:
        json.dump(rec, f, indent=2, ensure_ascii=False)

    st = (rec.get("server_tick") or {}).get("tick_wall_delta_ms") or {}
    ov = (rec.get("server_tick") or {}).get("overruns") or {}
    gc = (rec.get("server_tick") or {}).get("gc_and_memory") or {}
    tr_sup = (rec.get("tr_summary") or {}).get("suppressed_weapon_writes_count")
    ct_sup = (rec.get("ct_summary") or {}).get("suppressed_weapon_writes_count")
    arb = next((c for c in ((rec.get("components") or {}).get("components") or []) if c.get("Name") == "MovementArbitrator_ResolveAndApply"), {})
    print(f"DONE|{label}|completed={completed}|hz={(rec.get('server_tick') or {}).get('effective_tickrate_hz')}|bots={(rec.get('server_tick') or {}).get('active_bots_avg')}|p50={st.get('p50')}|p95={st.get('p95')}|p99={st.get('p99')}|over={ov.get('pct_over_budget')}%|gc0={gc.get('gc_gen0_collections')}|arb_mean={arb.get('MeanMs')}|arb_p95={arb.get('P95Ms')}|arb_p99={arb.get('P99Ms')}|tr_sup={tr_sup}|ct_sup={ct_sup}|tr_bad={rec['tr_trace_integrity']['invalid_json_lines']}")
    print("SAVED:", out_path)
    print("REMAINING_DEDICATED:", kill_dedicated_only())


if __name__ == "__main__":
    main()
