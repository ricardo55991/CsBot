"""MARCO 2B.10.3.1 - captura Shadow dirigida (SEM lease neural).

Uso:
  python tools/phase3a_training/run_2b1031_shadow.py --target-rounds 2 ^
      --out-dir training_runs/.../threshold_calibration_v1/retry_after_identity_fix_v1 --tag short

  python tools/phase3a_training/run_2b1031_shadow.py --target-rounds 10 ^
      --out-dir training_runs/.../threshold_calibration_v1/retry_after_identity_fix_v1 --tag calibration10

Ordem:
  1. arquiva os logs ativos (origem/destino/tamanho/sha256) em archived_run_manifest_<tag>_pre.json;
  2. limpa telemetria ativa, flags e processos antigos;
  3. sobe o servidor com COMBINED + CT_SINGLE + DIAGNOSTIC_NO_LEASE + CALIBRATION_STREAM;
  4. aguarda RUN_STARTED e o fechamento automatico apos N instancias ADMITIDAS;
  5. copia os streams para OUT_DIR.

Nao concede autoridade neural, nao altera thresholds, nao toca ONNX.
"""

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

BASE_DIR = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(Path(__file__).resolve().parent))
import run_2b91_two_bot_ct as r91  # noqa: E402

CT_SINGLE_DIR = BASE_DIR / "training_runs" / "positioning_v2_real_temporal" / "positioning_authority_canary_v1" / "ct_single"

CANARY_LIVE = r91.PLUGIN_LOGS / "positioning_one_bot_canary.jsonl"
SHADOW_LIVE = r91.PLUGIN_LOGS / "positioning_shadow_telemetry.jsonl"
LIFECYCLE_LIVE = r91.PLUGIN_LOGS / "opening_assignment_lifecycle.jsonl"
CALIBRATION_LIVE = r91.PLUGIN_LOGS / "positioning_canary_calibration.jsonl"

DLL_PATH = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
DEBUG_DIR = Path(r"H:\CS2_AI_Server\debug_logs")
ARCHIVE_ROOT = Path(r"H:\CS2_AI_Server\logs_archive")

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


def archive_active_logs(tag: str, out_dir: Path) -> dict:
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
        "artifact": f"archived_run_manifest_{tag}_pre.json",
        "marco": "2B.10.3.1",
        "tag": tag,
        "archived_at_utc": datetime.now(timezone.utc).isoformat(),
        "archive_dir": str(dest),
        "file_count": len(files),
        "total_bytes": sum(f["size_bytes"] for f in files),
        "files": files,
    }
    (out_dir / f"archived_run_manifest_{tag}_pre.json").write_text(
        json.dumps(manifest, indent=2) + "\n", encoding="utf-8"
    )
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
                            f"[2B.10.3.1] RUN_STARTED RunId={ev.get('RunId')} PluginInstanceId={ev.get('PluginInstanceId')} "
                            f"ProcessId={ev.get('ProcessId')} DllSha256={ev.get('DllSha256')}",
                            flush=True,
                        )
                        break
            if match_flag.exists():
                time.sleep(1)
                break
            if time.time() - last_log > 20:
                last_log = time.time()
                print(
                    f"[2B.10.3.1] elapsed={int(time.time()-t0)}s run_started={run_marker is not None} "
                    f"flag={match_flag.exists()} canary_events={len(read_jsonl(CANARY_LIVE))} "
                    f"calibration={len(read_jsonl(CALIBRATION_LIVE))}",
                    flush=True,
                )
    finally:
        r91.kill_cs2()
        time.sleep(2)
    return run_marker


def resolve_out_dir(raw: str) -> Path:
    p = Path(raw)
    if not p.is_absolute():
        p = (BASE_DIR / p).resolve()
    return p


def main() -> int:
    ap = argparse.ArgumentParser(description="MARCO 2B.10.3.1 - captura Shadow sem lease")
    ap.add_argument("--target-rounds", type=int, required=True)
    ap.add_argument("--out-dir", type=str, required=True)
    ap.add_argument("--tag", type=str, required=True)
    ap.add_argument("--max-wait-s", type=int, default=900)
    ap.add_argument("--skip-archive", action="store_true")
    ns = ap.parse_args()

    out_dir = resolve_out_dir(ns.out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)

    print(f"=== MARCO 2B.10.3.1 SHADOW {ns.target_rounds} ROUNDS (NO LEASE) tag={ns.tag} ===", flush=True)

    if not ns.skip_archive:
        manifest = archive_active_logs(ns.tag, out_dir)
        print(
            f"[archive] files={manifest['file_count']} bytes={manifest['total_bytes']} dir={manifest['archive_dir']}",
            flush=True,
        )
    print(f"[deploy] dll_sha256={sha256_file(DLL_PATH) if DLL_PATH.exists() else 'MISSING'}", flush=True)

    run_marker = run_live(ns.target_rounds, ns.max_wait_s)
    if run_marker is None:
        print("CAPTURE_2B1031_VERDICT=RUN_NOT_STARTED", flush=True)
        return 3

    if not CALIBRATION_LIVE.exists():
        print("CAPTURE_2B1031_VERDICT=CALIBRATION_STREAM_MISSING", flush=True)
        return 4

    outputs = {
        "positioning_canary_calibration.jsonl": CALIBRATION_LIVE,
        "positioning_one_bot_canary.jsonl": CANARY_LIVE,
        "positioning_shadow_telemetry.jsonl": SHADOW_LIVE,
        "opening_assignment_lifecycle.jsonl": LIFECYCLE_LIVE,
    }
    for name, src in outputs.items():
        if src.exists():
            shutil.copy2(src, out_dir / name)

    cal = read_jsonl(out_dir / "positioning_canary_calibration.jsonl")
    canary = read_jsonl(out_dir / "positioning_one_bot_canary.jsonl")
    instances = sorted({s.get("runtime_round_instance_id") for s in cal if s.get("runtime_round_instance_id")})
    committed = sorted(
        {e.get("RuntimeRoundInstanceId") for e in canary
         if e.get("EventType") == "POSITIONING_GRANT_WINDOW_OPENED" and e.get("RuntimeRoundInstanceId")}
    )
    summary = {
        "run_started": run_marker,
        "tag": ns.tag,
        "target_rounds": ns.target_rounds,
        "calibration_samples": len(cal),
        "distinct_runtime_instances": len(instances),
        "runtime_instance_ids": instances,
        "committed_instance_ids": committed,
        "canary_events": len(canary),
        "calibration_path": str(out_dir / "positioning_canary_calibration.jsonl"),
        "calibration_sha256": sha256_file(out_dir / "positioning_canary_calibration.jsonl"),
        "canary_path": str(out_dir / "positioning_one_bot_canary.jsonl"),
        "canary_sha256": sha256_file(out_dir / "positioning_one_bot_canary.jsonl"),
    }
    (out_dir / f"capture_{ns.tag}_summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print(
        f"CAPTURE_2B1031 tag={ns.tag} samples={len(cal)} instances={instances} "
        f"committed={committed} sha256={summary['calibration_sha256'][:16]}",
        flush=True,
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
