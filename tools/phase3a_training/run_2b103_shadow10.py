"""MARCO 2B.10.3 - captura Shadow de 10 rounds completos (SEM lease neural).

Ordem:
  1. arquiva os logs ativos (origem/destino/tamanho/sha256) em archived_run_manifest_2b103_pre.json;
  2. limpa telemetria ativa, flags e processos antigos;
  3. sobe o servidor com COMBINED + CT_SINGLE + DIAGNOSTIC_NO_LEASE + CALIBRATION_STREAM;
  4. aguarda RUN_STARTED e exatamente 10 rounds oficiais encerrados;
  5. copia os streams para threshold_calibration_v1/.

Nao concede autoridade neural, nao altera thresholds, nao toca ONNX.
"""

import hashlib
import json
import os
import shutil
import subprocess
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(Path(__file__).resolve().parent))
import run_2b91_two_bot_ct as r91  # noqa: E402

CT_SINGLE_DIR = BASE_DIR / "training_runs" / "positioning_v2_real_temporal" / "positioning_authority_canary_v1" / "ct_single"
OUT_DIR = CT_SINGLE_DIR / "threshold_calibration_v1"
OUT_DIR.mkdir(parents=True, exist_ok=True)

CANARY_LIVE = r91.PLUGIN_LOGS / "positioning_one_bot_canary.jsonl"
SHADOW_LIVE = r91.PLUGIN_LOGS / "positioning_shadow_telemetry.jsonl"
LIFECYCLE_LIVE = r91.PLUGIN_LOGS / "opening_assignment_lifecycle.jsonl"
CALIBRATION_LIVE = r91.PLUGIN_LOGS / "positioning_canary_calibration.jsonl"

CALIBRATION_OUT = OUT_DIR / "positioning_canary_calibration.jsonl"
CANARY_OUT = OUT_DIR / "positioning_one_bot_canary.jsonl"
SHADOW_OUT = OUT_DIR / "positioning_shadow_telemetry.jsonl"
LIFECYCLE_OUT = OUT_DIR / "opening_assignment_lifecycle.jsonl"

DLL_PATH = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
DEBUG_DIR = Path(r"H:\CS2_AI_Server\debug_logs")
ARCHIVE_ROOT = Path(r"H:\CS2_AI_Server\logs_archive")

TARGET_ROUNDS = 10
MAX_WAIT_S = 900

ACTIVE_TELEMETRY = [
    CANARY_LIVE,
    SHADOW_LIVE,
    LIFECYCLE_LIVE,
    CALIBRATION_LIVE,
    r91.CANARY_JSONL,
    r91.AUTH_TICKS_JSONL,
    r91.AUTH_ACCT_JSON,
]


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def read_jsonl(p: Path):
    if not p.exists():
        return []
    out = []
    for line in p.read_text(encoding="utf-8", errors="replace").splitlines():
        line = line.strip()
        if not line:
            continue
        try:
            out.append(json.loads(line))
        except json.JSONDecodeError:
            continue
    return out


def archive_active_logs(tag: str) -> dict:
    ts = datetime.now().strftime("%Y%m%d_%H%M%S")
    dest = ARCHIVE_ROOT / f"{tag}_{ts}"
    dest.mkdir(parents=True, exist_ok=True)
    files = []
    for p in sorted(r91.PLUGIN_LOGS.glob("*")):
        if not p.is_file():
            continue
        target = dest / p.name
        shutil.copy2(p, target)
        files.append(
            {
                "source": str(p),
                "destination": str(target),
                "size_bytes": target.stat().st_size,
                "sha256": sha256_file(target),
            }
        )
    manifest = {
        "artifact": "archived_run_manifest_2b103_pre.json",
        "marco": "2B.10.3",
        "tag": tag,
        "archived_at_utc": datetime.now(timezone.utc).isoformat(),
        "archive_dir": str(dest),
        "file_count": len(files),
        "total_bytes": sum(f["size_bytes"] for f in files),
        "files": files,
    }
    (OUT_DIR / "archived_run_manifest_2b103_pre.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    return manifest


def clean_active_state(target_rounds: int):
    for p in ACTIVE_TELEMETRY:
        if p.exists():
            p.unlink()
    DEBUG_DIR.mkdir(parents=True, exist_ok=True)
    for flag in ("match_completed.flag", "run_started.flag", "diagnostic_rounds.flag"):
        f = DEBUG_DIR / flag
        if f.exists():
            f.unlink()
    (DEBUG_DIR / "auto_debug.flag").write_text(str(target_rounds), encoding="utf-8")


def run_live(target_rounds: int, max_wait_s: int):
    r91.kill_cs2()
    time.sleep(3)
    clean_active_state(target_rounds)

    env = os.environ.copy()
    env["CSBOT_OPENING_CANARY_MODE"] = "COMBINED"
    env["CSBOT_TEAM_OPENING_CANARY_ENABLED"] = "true"
    env["CSBOT_TEAM_MAX_LEASES"] = "10"
    env["CSBOT_TEAM_MAX_CT_LEASES"] = "5"
    env["CSBOT_TEAM_MAX_TR_LEASES"] = "5"
    env["CSBOT_TEAM_MAX_TOTAL_LEASES"] = "10"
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
    subprocess.Popen(args, cwd=str(r91.SERVER_DIR), env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)

    match_flag = DEBUG_DIR / "match_completed.flag"
    t0 = time.time()
    run_marker = None
    last_log = 0.0
    try:
        while time.time() - t0 < max_wait_s:
            time.sleep(2)
            if run_marker is None:
                for ev in read_jsonl(LIFECYCLE_LIVE):
                    if ev.get("EventType") == "RUN_STARTED":
                        run_marker = ev
                        print(
                            f"[2B.10.3] RUN_STARTED RunId={ev.get('RunId')} PluginInstanceId={ev.get('PluginInstanceId')} "
                            f"ProcessId={ev.get('ProcessId')} DllSha256={ev.get('DllSha256')}",
                            flush=True,
                        )
                        break
            if match_flag.exists():
                time.sleep(1)
                break
            if time.time() - last_log > 20:
                last_log = time.time()
                closed = None
                try:
                    closed = len(read_jsonl(CANARY_LIVE))
                except Exception:
                    closed = None
                print(
                    f"[2B.10.3] elapsed={int(time.time()-t0)}s run_started={run_marker is not None} "
                    f"flag={match_flag.exists()} canary_events={closed} calibration={len(read_jsonl(CALIBRATION_LIVE))}",
                    flush=True,
                )
    finally:
        r91.kill_cs2()
        time.sleep(2)
    return run_marker


def main() -> int:
    print("=== MARCO 2B.10.3 SHADOW 10 ROUNDS (NO LEASE) ===", flush=True)

    manifest = archive_active_logs("2b103_pre")
    print(f"[archive] files={manifest['file_count']} bytes={manifest['total_bytes']} dir={manifest['archive_dir']}", flush=True)
    print(f"[deploy] dll_sha256={sha256_file(DLL_PATH) if DLL_PATH.exists() else 'MISSING'}", flush=True)

    run_marker = run_live(TARGET_ROUNDS, MAX_WAIT_S)
    if run_marker is None:
        print("CAPTURE_2B103_VERDICT=RUN_NOT_STARTED", flush=True)
        return 3

    if not CALIBRATION_LIVE.exists():
        print("CAPTURE_2B103_VERDICT=CALIBRATION_STREAM_MISSING", flush=True)
        return 4

    for src, dst in (
        (CALIBRATION_LIVE, CALIBRATION_OUT),
        (CANARY_LIVE, CANARY_OUT),
        (SHADOW_LIVE, SHADOW_OUT),
        (LIFECYCLE_LIVE, LIFECYCLE_OUT),
    ):
        if src.exists():
            shutil.copy2(src, dst)

    cal = read_jsonl(CALIBRATION_OUT)
    instances = sorted({s.get("runtime_round_instance_id") for s in cal if s.get("runtime_round_instance_id")})
    summary = {
        "run_started": run_marker,
        "target_rounds": TARGET_ROUNDS,
        "calibration_samples": len(cal),
        "distinct_runtime_instances": len(instances),
        "runtime_instance_ids": instances,
        "calibration_path": str(CALIBRATION_OUT),
        "calibration_sha256": sha256_file(CALIBRATION_OUT),
    }
    (OUT_DIR / "capture_2b103_summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print(
        f"CAPTURE_2B103 samples={len(cal)} instances={len(instances)} ids={instances} sha256={summary['calibration_sha256'][:16]}",
        flush=True,
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
