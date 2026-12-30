import argparse
import hashlib
import json
import shutil
import subprocess
import time
from pathlib import Path

SERVER_DIR = Path(r"E:\CS2_AI_Server")
LOGS_DIR = SERVER_DIR / "debug_logs"
FLAG_PATH = LOGS_DIR / "calibrate_lineups.flag"
DONE_PATH = LOGS_DIR / "lineup_calibration_done.flag"


def kill_cs2() -> None:
    subprocess.run(["taskkill", "/F", "/IM", "cs2.exe"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    time.sleep(1.5)


def sha256_file(p: Path) -> str:
    return hashlib.sha256(p.read_bytes()).hexdigest()


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--out-dir", required=True)
    ap.add_argument("--tag", default="iter1")
    ap.add_argument("--max-wait-sec", type=int, default=260)
    args = ap.parse_args()

    out_dir = Path(args.out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    LOGS_DIR.mkdir(parents=True, exist_ok=True)

    kill_cs2()
    if DONE_PATH.exists():
        DONE_PATH.unlink()
    FLAG_PATH.write_text("1", encoding="utf-8")

    cmd = [
        str(SERVER_DIR / "game" / "bin" / "win64" / "cs2.exe"),
        "-dedicated", "-insecure", "+sv_lan", "1", "-port", "27016",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+bot_quota", "10", "+bot_quota_mode", "fill",
        "+exec", "benchmark_armed.cfg",
    ]
    console_log = out_dir / f"server_console_{args.tag}.log"
    t0 = time.time()
    report_path: Path | None = None
    with console_log.open("wb") as cout:
        proc = subprocess.Popen(cmd, cwd=str(SERVER_DIR), stdout=cout, stderr=subprocess.STDOUT)
        try:
            while time.time() - t0 < args.max_wait_sec:
                if proc.poll() is not None:
                    raise RuntimeError(f"cs2.exe exited early: {proc.returncode}")
                if DONE_PATH.exists():
                    txt = DONE_PATH.read_text(encoding="utf-8").strip()
                    if txt and Path(txt).exists():
                        report_path = Path(txt)
                        time.sleep(1.0)
                        break
                time.sleep(2.0)
        finally:
            kill_cs2()
            try:
                proc.wait(timeout=5)
            except Exception:
                pass
            if FLAG_PATH.exists():
                FLAG_PATH.unlink(missing_ok=True)
            if DONE_PATH.exists():
                DONE_PATH.unlink(missing_ok=True)

    if report_path is None:
        raise TimeoutError(f"Lineup calibration did not finish within {args.max_wait_sec}s")

    dst = out_dir / f"lineup_calibration_{args.tag}.json"
    shutil.copy2(report_path, dst)
    data = json.loads(dst.read_text(encoding="utf-8"))
    print(f"[LineupCalibration:{args.tag}] validated={data['validated_lineups_2of2']}/{data['total_lineups']} sha256={sha256_file(dst)}")
    for item in data.get("lineups", []):
        a0 = item["attempts_detail"][0] if item.get("attempts_detail") else {}
        print(
            f"  {item['lineup_id']:40s} | pass={item['passed_attempts']}/{item['attempts']} "
            f"| err2D={item['mean_error_2d']:6.1f} | landing={a0.get('LandingPosition')} | detail={a0.get('TacticalEffectDetail') or a0.get('CancelReason')}"
        )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
