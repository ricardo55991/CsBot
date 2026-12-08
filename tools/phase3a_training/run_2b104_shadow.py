"""MARCO 2B.10.4 - captura Shadow diagnostica (SEM lease, SEM autoridade).

Objetivo §2: materializar os VETORES COMPLETOS pos-mascara (setor 5, spot 53, estado 7),
as mascaras aplicadas, a fisica por spot e as decisoes dos DOIS decoders na MESMA amostra.
O stream `joint_decoder_input_v1.jsonl` nao existia nas capturas anteriores (2B.10.3/2B.10.3.1),
que persistiam apenas top-1/top-2/margem.

Uso:
  python tools/phase3a_training/run_2b104_shadow.py --target-rounds 6 ^
      --out-dir training_runs/.../ct_single/joint_decoder_analysis_v1 --tag joint6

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

CANARY_LIVE = r91.PLUGIN_LOGS / "positioning_one_bot_canary.jsonl"
SHADOW_LIVE = r91.PLUGIN_LOGS / "positioning_shadow_telemetry.jsonl"
LIFECYCLE_LIVE = r91.PLUGIN_LOGS / "opening_assignment_lifecycle.jsonl"
CALIBRATION_LIVE = r91.PLUGIN_LOGS / "positioning_canary_calibration.jsonl"
JOINT_LIVE = r91.PLUGIN_LOGS / "joint_decoder_input_v1.jsonl"

DLL_PATH = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
DEBUG_DIR = Path(r"H:\CS2_AI_Server\debug_logs")
ARCHIVE_ROOT = Path(r"H:\CS2_AI_Server\logs_archive")

ACTIVE_TELEMETRY = [
    CANARY_LIVE,
    SHADOW_LIVE,
    LIFECYCLE_LIVE,
    CALIBRATION_LIVE,
    JOINT_LIVE,
    r91.CANARY_JSONL,
    r91.AUTH_TICKS_JSONL,
    r91.AUTH_ACCT_JSON,
]

STREAMS = {
    "positioning_canary_calibration.jsonl": CALIBRATION_LIVE,
    "positioning_one_bot_canary.jsonl": CANARY_LIVE,
    "positioning_shadow_telemetry.jsonl": SHADOW_LIVE,
    "opening_assignment_lifecycle.jsonl": LIFECYCLE_LIVE,
    "joint_decoder_input_v1.jsonl": JOINT_LIVE,
}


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
        files.append({
            "source": str(p),
            "destination": str(target),
            "size_bytes": target.stat().st_size,
            "sha256": sha256_file(target),
        })
    manifest = {
        "artifact": f"archived_run_manifest_{tag}_pre.json",
        "marco": "2B.10.4",
        "tag": tag,
        "archived_at_utc": datetime.now(timezone.utc).isoformat(),
        "archive_dir": str(dest),
        "file_count": len(files),
        "total_bytes": sum(f["size_bytes"] for f in files),
        "files": files,
    }
    (out_dir / f"archived_run_manifest_{tag}_pre.json").write_text(
        json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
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
    # MARCO 2B.10.4 - vetores completos + decoder conjunto Shadow
    env["CSBOT_POSITIONING_JOINT_DECODER_STREAM"] = "true"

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
                            f"[2B.10.4] RUN_STARTED RunId={ev.get('RunId')} DllSha256={ev.get('DllSha256')}",
                            flush=True,
                        )
                        break
            if match_flag.exists():
                time.sleep(1)
                break
            if time.time() - last_log > 20:
                last_log = time.time()
                print(
                    f"[2B.10.4] elapsed={int(time.time()-t0)}s run_started={run_marker is not None} "
                    f"flag={match_flag.exists()} joint={len(read_jsonl(JOINT_LIVE))} "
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
    ap = argparse.ArgumentParser(description="MARCO 2B.10.4 - captura Shadow com vetores completos")
    ap.add_argument("--target-rounds", type=int, required=True)
    ap.add_argument("--out-dir", type=str, required=True)
    ap.add_argument("--tag", type=str, required=True)
    ap.add_argument("--max-wait-s", type=int, default=1200)
    ap.add_argument("--skip-archive", action="store_true")
    ns = ap.parse_args()

    out_dir = resolve_out_dir(ns.out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)

    print(f"=== MARCO 2B.10.4 SHADOW {ns.target_rounds} ROUNDS (NO LEASE) tag={ns.tag} ===", flush=True)

    if not ns.skip_archive:
        manifest = archive_active_logs(ns.tag, out_dir)
        print(f"[archive] files={manifest['file_count']} bytes={manifest['total_bytes']} dir={manifest['archive_dir']}", flush=True)
    print(f"[deploy] dll_sha256={sha256_file(DLL_PATH) if DLL_PATH.exists() else 'MISSING'}", flush=True)

    run_marker = run_live(ns.target_rounds, ns.max_wait_s)
    if run_marker is None:
        print("CAPTURE_2B104_VERDICT=RUN_NOT_STARTED", flush=True)
        return 3

    if not JOINT_LIVE.exists():
        print("CAPTURE_2B104_VERDICT=JOINT_STREAM_MISSING", flush=True)
        return 4

    for name, src in STREAMS.items():
        if src.exists():
            shutil.copy2(src, out_dir / name)

    joint = read_jsonl(out_dir / "joint_decoder_input_v1.jsonl")
    cal = read_jsonl(out_dir / "positioning_canary_calibration.jsonl")
    canary = read_jsonl(out_dir / "positioning_one_bot_canary.jsonl")

    instances = sorted({s.get("runtime_round_instance_id") for s in joint if s.get("runtime_round_instance_id")})
    committed = sorted({e.get("RuntimeRoundInstanceId") for e in canary
                        if e.get("EventType") == "POSITIONING_GRANT_WINDOW_OPENED" and e.get("RuntimeRoundInstanceId")})
    joint_ok = sum(1 for s in joint if s.get("joint_success"))
    vector_ok = sum(1 for s in joint if isinstance(s.get("spot_probabilities"), list) and len(s["spot_probabilities"]) == 53)

    summary = {
        "artifact": f"capture_{ns.tag}_summary.json",
        "marco": "2B.10.4",
        "tag": ns.tag,
        "target_rounds": ns.target_rounds,
        "run_started": run_marker,
        "calibration_samples": len(cal),
        "joint_samples": len(joint),
        "joint_success": joint_ok,
        "joint_samples_with_full_vectors": vector_ok,
        "distinct_runtime_instances": len(instances),
        "runtime_instance_ids": instances,
        "committed_instance_ids": committed,
        "canary_events": len(canary),
        "streams": {
            name: {
                "path": str(out_dir / name),
                "exists": (out_dir / name).exists(),
                "sha256": sha256_file(out_dir / name) if (out_dir / name).exists() else None,
                "size_bytes": (out_dir / name).stat().st_size if (out_dir / name).exists() else None,
            }
            for name in STREAMS
        },
    }
    (out_dir / f"capture_{ns.tag}_summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print(
        f"CAPTURE_2B104 tag={ns.tag} joint={len(joint)} joint_ok={joint_ok} vectors={vector_ok} "
        f"instances={instances} sha256={summary['streams']['joint_decoder_input_v1.jsonl']['sha256']}",
        flush=True,
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
