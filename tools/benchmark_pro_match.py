import argparse
import glob
import hashlib
import json
import re
import subprocess
import sys
import time
from collections import Counter
from datetime import datetime, timezone
from pathlib import Path

DEFAULT_SERVER_DIR = Path(r"E:\CS2_AI_Server")
DEFAULT_LOGS_DIR = DEFAULT_SERVER_DIR / "debug_logs"
DEFAULT_PLUGIN_DIR = DEFAULT_SERVER_DIR / "game" / "csgo" / "addons" / "counterstrikesharp" / "plugins" / "CsBotManager"
DEFAULT_MODEL_PATH = DEFAULT_SERVER_DIR / "models" / "mlmove_de_mirage.onnx"


def sha256_file(path: Path) -> str | None:
    if not path.exists() or not path.is_file():
        return None
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def kill_existing_cs2() -> None:
    subprocess.run(["taskkill", "/F", "/IM", "cs2.exe"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    time.sleep(1.5)


def is_official_round_end(body: str) -> bool:
    return "GameCommencing" not in body and "round_oficial=0" not in body


def parse_debug_match_log(log_path: Path) -> dict:
    text = log_path.read_text(encoding="utf-8-sig", errors="replace")
    lines = text.splitlines()

    dll_sha = None
    model_sha = None
    motor_header = None
    for l in lines[:40]:
        if "**DllSha256:**" in l:
            m = re.search(r"`([0-9a-fA-F]{64})`", l)
            if m:
                dll_sha = m.group(1)
        elif "**ModelSha256:**" in l:
            m = re.search(r"`([0-9a-fA-F]{64})`", l)
            if m:
                model_sha = m.group(1)
        elif "**Motor MLMove:**" in l:
            m = re.search(r"\*\*Motor MLMove:\*\*\s*`([^`]+)`", l)
            if m:
                motor_header = m.group(1)

    round_headers = []
    fim_rounds = []
    official_fim_rounds = []
    categories = Counter()
    ct_wins = 0
    tr_wins = 0
    kills_total = 0
    headshots = 0
    trade_alerts = 0
    abrupt_turns = 0
    jump_events = 0
    invalid_jump_events = 0
    utility_requests = 0
    utility_thrown = 0
    utility_detonated = 0
    bomb_plants = 0
    bomb_defuse_starts = 0
    bomb_defuses = 0
    auto_anomalies = 0
    counter_strafe_events = 0
    trade_spacing_events = 0
    mlmove_onnx_events = 0

    snapshot_ct_total = 0
    snapshot_tr_total = 0
    snapshot_ct_sites = Counter()
    snapshot_tr_sites = Counter()
    snapshot_bad_pitch = 0
    snapshot_standstill_zero = 0
    abandoned_post_events = 0

    for l in lines:
        if l.startswith("## "):
            round_headers.append(l)

        if "AUTO-ANOMALY" in l:
            auto_anomalies += 1

        m_cat = re.search(r'\*\*`\[([^\]]+)\]`\*\*\s+`\[([^\]]+)\]`\s*(.*)', l)
        if m_cat:
            cat = m_cat.group(2)
            body = m_cat.group(3)
            categories[cat] += 1

            if cat == "FIM_ROUND":
                fim_rounds.append(body)
                if is_official_round_end(body):
                    official_fim_rounds.append(body)
                    if "Vencedor: CounterTerrorist" in body:
                        ct_wins += 1
                    elif "Vencedor: Terrorist" in body:
                        tr_wins += 1
            elif cat == "MORTE":
                kills_total += 1
                if "HEADSHOT" in body:
                    headshots += 1
            elif "TRADE" in cat and "ALERT" in cat:
                trade_alerts += 1
            elif "ABANDON" in cat or "ABANDONOU" in body.upper():
                abandoned_post_events += 1
            elif cat == "MLMOVE - ONNX 16HZ":
                mlmove_onnx_events += 1
            elif cat == "MLMOVE - COUNTER-STRAFE":
                counter_strafe_events += 1
            elif cat == "MLMOVE - TRADE SPACING":
                trade_spacing_events += 1
            elif cat == "BOMBA":
                if "plantada" in body.lower():
                    bomb_plants += 1
            elif cat == "DEFUSE":
                if "iniciou desarme" in body.lower():
                    bomb_defuse_starts += 1
                if "desarmada" in body.lower():
                    bomb_defuses += 1
            elif "JUMP" in cat or "SALTO" in cat:
                jump_events += 1
                if "VETAD" in body.upper() or "INVALID" in body.upper() or "BLOCK" in body.upper() or "SUPPRESS" in body.upper():
                    invalid_jump_events += 1
            elif "UTIL" in cat:
                if "REQUEST" in body.upper() or "PEDID" in body.upper() or "RESERVED" in body.upper():
                    utility_requests += 1
                if "RELEASED" in body.upper() or "THROWN" in body.upper():
                    utility_thrown += 1
                if "DETONATED" in body.upper():
                    utility_detonated += 1

            if "Teleport" in body and "Yaw" in body:
                abrupt_turns += 1

        if l.startswith("| ") and (" | CT | " in l or " | TR | " in l):
            parts = [p.strip() for p in l.strip().strip("|").split("|")]
            if len(parts) >= 10:
                team = parts[2]
                sector = parts[5]
                mira = parts[7].strip("`")
                vel_str = parts[8]
                pm = re.match(r"(-?\d+(?:\.\d+)?)°", mira)
                if pm and abs(float(pm.group(1))) > 35.0:
                    snapshot_bad_pitch += 1
                if vel_str.startswith("0.0"):
                    snapshot_standstill_zero += 1
                if team == "CT":
                    snapshot_ct_total += 1
                    snapshot_ct_sites[sector] += 1
                elif team == "TR":
                    snapshot_tr_total += 1
                    snapshot_tr_sites[sector] += 1

    return {
        "log_file": str(log_path),
        "log_size_bytes": log_path.stat().st_size,
        "log_sha256": sha256_file(log_path),
        "header_dll_sha256": dll_sha,
        "header_model_sha256": model_sha,
        "header_motor_mlmove": motor_header,
        "round_headers_count": len(round_headers),
        "fim_rounds_count": len(fim_rounds),
        "official_fim_rounds_count": len(official_fim_rounds),
        "ct_wins": ct_wins,
        "tr_wins": tr_wins,
        "kills_total": kills_total,
        "headshots": headshots,
        "headshot_ratio_num": headshots,
        "headshot_ratio_den": kills_total,
        "mlmove_onnx_events": mlmove_onnx_events,
        "mlmove_counter_strafe_events": counter_strafe_events,
        "mlmove_trade_spacing_events": trade_spacing_events,
        "jump_events": jump_events,
        "invalid_jump_events": invalid_jump_events,
        "utility_requests": utility_requests,
        "utility_thrown": utility_thrown,
        "utility_detonated": utility_detonated,
        "trade_alerts": trade_alerts,
        "abandoned_post_events": abandoned_post_events,
        "abrupt_turns": abrupt_turns,
        "bomb_plants": bomb_plants,
        "bomb_defuse_starts": bomb_defuse_starts,
        "bomb_defuses": bomb_defuses,
        "auto_anomalies": auto_anomalies,
        "snapshot_ct_samples": snapshot_ct_total,
        "snapshot_tr_samples": snapshot_tr_total,
        "snapshot_bad_pitch_over_35deg": snapshot_bad_pitch,
        "snapshot_standstill_zero_samples": snapshot_standstill_zero,
        "snapshot_standstill_ratio_num": snapshot_standstill_zero,
        "snapshot_standstill_ratio_den": snapshot_ct_total + snapshot_tr_total,
        "snapshot_ct_sectors_top10": snapshot_ct_sites.most_common(10),
        "snapshot_tr_sectors_top10": snapshot_tr_sites.most_common(10),
        "category_counts": dict(categories.most_common()),
        "fim_rounds_raw": fim_rounds,
    }


def collect_audit_artifacts(existing_files: set[Path], logs_dir: Path) -> dict:
    patterns = ["*_audit*.json", "*mlmove*.json", "*duel_telemetry*.json"]
    current = set()
    for pat in patterns:
        current |= {Path(p) for p in glob.glob(str(logs_dir / pat))}
    new_audits = sorted(current - existing_files, key=lambda p: p.stat().st_mtime)
    result = {}
    for a in new_audits:
        try:
            result[a.name] = {
                "path": str(a),
                "sha256": sha256_file(a),
                "data": json.loads(a.read_text(encoding="utf-8-sig")),
            }
        except Exception as ex:
            result[a.name] = {"path": str(a), "error": str(ex)}
    return result


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--stage", required=True)
    ap.add_argument("--target-rounds", type=int, default=3)
    ap.add_argument("--max-wait-sec", type=int, default=400)
    ap.add_argument("--cfg", default="benchmark_headless.cfg")
    ap.add_argument("--out-dir", required=True)
    ap.add_argument("--reparse-log", default=None)
    ap.add_argument("--extra-flag-file", default=None)
    ap.add_argument("--extra-flag-value", default="1")
    args = ap.parse_args()

    out_dir = Path(args.out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    DEFAULT_LOGS_DIR.mkdir(parents=True, exist_ok=True)

    if args.reparse_log:
        log_path = Path(args.reparse_log)
        parsed = parse_debug_match_log(log_path)
        metrics_path = out_dir / "benchmark_metrics.json"
        if metrics_path.exists():
            existing = json.loads(metrics_path.read_text(encoding="utf-8"))
            existing["match_summary"] = parsed
            existing["reparsed_at_utc"] = datetime.now(timezone.utc).isoformat()
            metrics_path.write_text(json.dumps(existing, indent=2, ensure_ascii=False), encoding="utf-8")
        else:
            metrics_path.write_text(json.dumps({"stage": args.stage, "match_summary": parsed}, indent=2, ensure_ascii=False), encoding="utf-8")
        print(f"[{args.stage}] REPARSED -> {metrics_path} (official_rounds={parsed['official_fim_rounds_count']}, auto_anomalies={parsed['auto_anomalies']}, standstill={parsed['snapshot_standstill_zero_samples']}/{parsed['snapshot_standstill_ratio_den']})")
        return 0

    (DEFAULT_LOGS_DIR / "auto_debug.flag").write_text(str(args.target_rounds), encoding="utf-8")
    extra_flag_path = None
    if args.extra_flag_file:
        extra_flag_path = DEFAULT_LOGS_DIR / args.extra_flag_file
        extra_flag_path.write_text(args.extra_flag_value, encoding="utf-8")

    kill_existing_cs2()

    existing_logs = {Path(p) for p in glob.glob(str(DEFAULT_LOGS_DIR / "debug_match_*.md"))}
    existing_json = set()
    for pat in ["*_audit*.json", "*mlmove*.json", "*duel_telemetry*.json"]:
        existing_json |= {Path(p) for p in glob.glob(str(DEFAULT_LOGS_DIR / pat))}

    cs2_exe = DEFAULT_SERVER_DIR / "game" / "bin" / "win64" / "cs2.exe"
    cmd = [
        str(cs2_exe),
        "-dedicated",
        "-insecure",
        "+sv_lan", "1",
        "-port", "27016",
        "+game_type", "0",
        "+game_mode", "1",
        "+map", "de_mirage",
        "+bot_quota", "10",
        "+bot_quota_mode", "fill",
        "+exec", args.cfg,
    ]

    console_log_path = out_dir / "server_console.log"
    t0 = time.time()
    new_log: Path | None = None
    with console_log_path.open("wb") as console_out:
        proc = subprocess.Popen(cmd, cwd=str(DEFAULT_SERVER_DIR), stdout=console_out, stderr=subprocess.STDOUT)
        try:
            while time.time() - t0 < 85:
                if proc.poll() is not None:
                    raise RuntimeError(f"cs2.exe exited prematurely with code {proc.returncode}")
                current = {Path(p) for p in glob.glob(str(DEFAULT_LOGS_DIR / "debug_match_*.md"))}
                diff = sorted(current - existing_logs, key=lambda p: p.stat().st_mtime)
                if diff:
                    new_log = diff[-1]
                    break
                time.sleep(2.0)

            if new_log is None:
                raise TimeoutError("Timeout waiting for debug_match_*.md to be created")

            last_rounds = 0
            match_flag = DEFAULT_LOGS_DIR / "match_completed.flag"
            while time.time() - t0 < args.max_wait_sec:
                if proc.poll() is not None:
                    break
                time.sleep(4.0)
                if match_flag.is_file() and match_flag.stat().st_mtime >= (t0 - 1.0):
                    print(f"[{args.stage}] match_completed.flag detected, stopping cleanly.")
                    time.sleep(2.0)
                    break
                txt = new_log.read_text(encoding="utf-8", errors="ignore")
                if "[FIM_PARTIDA]" in txt:
                    print(f"[{args.stage}] [FIM_PARTIDA] detected in debug_match log, stopping cleanly.")
                    wait_end = time.time() + 12.0
                    while time.time() < wait_end:
                        if match_flag.is_file() and match_flag.stat().st_mtime >= (t0 - 1.0):
                            time.sleep(1.0)
                            break
                        time.sleep(0.5)
                    break
                official_count = 0
                for l in txt.splitlines():
                    if "`[FIM_ROUND]`" in l and is_official_round_end(l):
                        official_count += 1
                if official_count > last_rounds:
                    last_rounds = official_count
                    print(f"[{args.stage}] progress: official_rounds={official_count}, elapsed={time.time()-t0:.1f}s")
                if official_count >= args.target_rounds:
                    time.sleep(4.0)
                    break
        finally:
            kill_existing_cs2()
            try:
                proc.wait(timeout=5)
            except Exception:
                pass
            if extra_flag_path and extra_flag_path.exists():
                extra_flag_path.unlink(missing_ok=True)

    elapsed = time.time() - t0
    parsed = parse_debug_match_log(new_log)
    extra_audits = collect_audit_artifacts(existing_json, DEFAULT_LOGS_DIR)

    dll_path = DEFAULT_PLUGIN_DIR / "CsBotManager.dll"
    payload = {
        "schema": "csbot.melhorias_pro.benchmark.v1",
        "stage": args.stage,
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "command": " ".join(cmd),
        "cfg": args.cfg,
        "elapsed_sec": round(elapsed, 2),
        "server_dll": str(dll_path),
        "server_dll_sha256": sha256_file(dll_path),
        "mlmove_model": str(DEFAULT_MODEL_PATH),
        "mlmove_model_sha256": sha256_file(DEFAULT_MODEL_PATH),
        "console_log": str(console_log_path),
        "console_log_sha256": sha256_file(console_log_path),
        "match_summary": parsed,
        "runtime_audit_artifacts": extra_audits,
    }
    metrics_path = out_dir / "benchmark_metrics.json"
    metrics_path.write_text(json.dumps(payload, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"[{args.stage}] DONE in {elapsed:.1f}s -> {metrics_path} (official_rounds={parsed['official_fim_rounds_count']}, kills={parsed['kills_total']}, ct={parsed['ct_wins']}, tr={parsed['tr_wins']}, auto_anomalies={parsed['auto_anomalies']})")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
