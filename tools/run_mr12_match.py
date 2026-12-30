"""Runner MR12 com detecção multi-sinal de término natural (sem iniciar Match 2)."""

from __future__ import annotations

import argparse
import glob
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

DEFAULT_SERVER_DIR = Path(r"E:\CS2_AI_Server")
DEFAULT_LOGS_DIR = DEFAULT_SERVER_DIR / "debug_logs"
DEFAULT_PLUGIN_LOGS_DIR = (
    DEFAULT_SERVER_DIR / "game" / "csgo" / "addons" / "counterstrikesharp" / "plugins" / "CsBotManager" / "logs"
)
DEFAULT_MODEL_PATH = DEFAULT_SERVER_DIR / "models" / "mlmove_de_mirage.onnx"
DEFAULT_DLL_PATH = (
    DEFAULT_SERVER_DIR
    / "game"
    / "csgo"
    / "addons"
    / "counterstrikesharp"
    / "plugins"
    / "CsBotManager"
    / "CsBotManager.dll"
)

ROUND_END_RE = re.compile(r"\[FIM_ROUND\][^\r\n]*round_oficial=(\d+)[^\r\n]*Placar:\s*CT\s*(\d+)\s*[xX-]\s*(\d+)\s*TR")
MATCH_END_RE = re.compile(r"\[FIM_PARTIDA\][^\r\n]*CT\s*(\d+)\s*[xX-]\s*(\d+)\s*TR[^\r\n]*rounds_oficiais=(\d+)")


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest().lower()


def count_running_dedicated_cs2() -> int:
    try:
        ps_cmd = (
            "Get-CimInstance Win32_Process -Filter \"Name='cs2.exe'\" -ErrorAction SilentlyContinue "
            "| Where-Object { $_.CommandLine -match '-dedicated' } | Measure-Object | Select-Object -ExpandProperty Count"
        )
        out = subprocess.check_output(
            ["powershell", "-NoProfile", "-Command", ps_cmd],
            text=True,
            stderr=subprocess.DEVNULL,
            timeout=10,
        ).strip()
        return int(out) if out.isdigit() else 0
    except Exception:
        return 0


def kill_dedicated_cs2() -> None:
    try:
        ps_cmd = (
            "Get-CimInstance Win32_Process -Filter \"Name='cs2.exe'\" -ErrorAction SilentlyContinue "
            "| Where-Object { $_.CommandLine -match '-dedicated' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }"
        )
        subprocess.run(
            ["powershell", "-NoProfile", "-Command", ps_cmd],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            timeout=15,
        )
    except Exception:
        pass


def detect_natural_match_termination(
    flag_path: Path,
    t_start_epoch: float,
    debug_md_text: str,
    stdout_text: str,
) -> dict:
    """Detecta término natural por múltiplos sinais independentes (sem depender só de 1 flag).

    Sinais:
    1) `match_completed.flag` criado/atualizado após `t_start_epoch` (JSON válido preferencial).
    2) Marcador `[FIM_PARTIDA]` em `debug_match_*.md`.
    3) Marcador `[FIM_PARTIDA]` ou `Long frame (MatchEnded)` em `server_stdout.log`.
    """
    flag_valid = False
    flag_payload: dict | None = None
    if flag_path.is_file():
        try:
            st = flag_path.stat()
            if st.st_mtime >= (t_start_epoch - 1.0):
                raw = flag_path.read_text(encoding="utf-8-sig", errors="replace").strip()
                flag_valid = True
                if raw.startswith("{"):
                    try:
                        parsed = json.loads(raw)
                        if isinstance(parsed, dict):
                            flag_payload = parsed
                    except Exception:
                        flag_payload = {"raw": raw[:200]}
                else:
                    flag_payload = {"raw": raw[:200]}
        except Exception:
            pass

    md_match = MATCH_END_RE.search(debug_md_text or "")
    stdout_match = MATCH_END_RE.search(stdout_text or "")
    stdout_long_frame_end = "Long frame (MatchEnded)" in (stdout_text or "")

    round_hits = ROUND_END_RE.findall(debug_md_text or "")
    official_rounds = len(round_hits)
    # Detecta se iniciou uma segunda partida (round_oficial voltou a 1 após já ter terminado)
    second_match_started = False
    if md_match:
        after_end = debug_md_text[md_match.end() :]
        if ROUND_END_RE.search(after_end) or "## 🎮 Round " in after_end:
            second_match_started = True

    if flag_valid:
        return {
            "terminated": True,
            "signal": "MATCH_COMPLETED_FLAG",
            "flag_valid": True,
            "flag_payload": flag_payload,
            "official_rounds": (flag_payload or {}).get("official_rounds", official_rounds),
            "match_id": (flag_payload or {}).get("match_id"),
            "second_match_started": second_match_started,
        }
    if md_match:
        return {
            "terminated": True,
            "signal": "DEBUG_MD_FIM_PARTIDA",
            "flag_valid": False,
            "flag_payload": None,
            "official_rounds": int(md_match.group(3)),
            "match_id": None,
            "second_match_started": second_match_started,
        }
    if stdout_match:
        return {
            "terminated": True,
            "signal": "STDOUT_FIM_PARTIDA",
            "flag_valid": False,
            "flag_payload": None,
            "official_rounds": int(stdout_match.group(3)),
            "match_id": None,
            "second_match_started": second_match_started,
        }
    if stdout_long_frame_end and official_rounds >= 13:
        return {
            "terminated": True,
            "signal": "STDOUT_MATCH_ENDED_FRAME",
            "flag_valid": False,
            "flag_payload": None,
            "official_rounds": official_rounds,
            "match_id": None,
            "second_match_started": second_match_started,
        }

    return {
        "terminated": False,
        "signal": None,
        "flag_valid": False,
        "flag_payload": None,
        "official_rounds": official_rounds,
        "match_id": None,
        "second_match_started": second_match_started,
    }


def snapshot_plugin_jsonls(plugin_logs_dir: Path) -> list[dict]:
    rows = []
    if not plugin_logs_dir.is_dir():
        return rows
    for p in sorted(plugin_logs_dir.glob("*.jsonl")):
        rows.append({
            "name": p.name,
            "size_bytes": p.stat().st_size,
            "sha256": sha256_file(p),
        })
    return rows


def main() -> int:
    ap = argparse.ArgumentParser(description="Executa 1 partida MR12 não-scriptada e encerra ao término natural.")
    ap.add_argument("--out-dir", required=True)
    ap.add_argument("--cfg", default="ai_competitive.cfg")
    ap.add_argument("--target-rounds-cap", type=int, default=30)
    ap.add_argument("--max-wait-sec", type=int, default=1800)
    ap.add_argument("--flush-wait-sec", type=float, default=12.0)
    args = ap.parse_args()

    out_dir = Path(args.out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    DEFAULT_LOGS_DIR.mkdir(parents=True, exist_ok=True)

    kill_dedicated_cs2()
    time.sleep(1.5)
    if count_running_dedicated_cs2() != 0:
        raise RuntimeError("Failed to stop pre-existing dedicated cs2.exe")

    for stale in ("match_completed.flag", "utility_scenarios_request.flag", "utility_scenarios_done.flag"):
        fp = DEFAULT_LOGS_DIR / stale
        if fp.exists():
            fp.unlink(missing_ok=True)

    auto_flag = DEFAULT_LOGS_DIR / "auto_debug.flag"
    auto_flag.write_text(str(args.target_rounds_cap), encoding="utf-8")

    pre_jsonls = snapshot_plugin_jsonls(DEFAULT_PLUGIN_LOGS_DIR)
    (out_dir / "pre_match_jsonl_snapshot.json").write_text(
        json.dumps(pre_jsonls, indent=2, ensure_ascii=False), encoding="utf-8"
    )
    existing_md = {Path(p) for p in glob.glob(str(DEFAULT_LOGS_DIR / "debug_match_*.md"))}
    existing_jsons = {Path(p) for p in glob.glob(str(DEFAULT_LOGS_DIR / "*.json"))}
    existing_plugin_jsonls = {Path(p) for p in glob.glob(str(DEFAULT_PLUGIN_LOGS_DIR / "*.jsonl"))}

    cs2_exe = DEFAULT_SERVER_DIR / "game" / "bin" / "win64" / "cs2.exe"
    stdout_path = out_dir / "server_stdout.log"
    stderr_path = out_dir / "server_stderr.log"
    flag_path = DEFAULT_LOGS_DIR / "match_completed.flag"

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

    v4_env_flags = {
        "CSBOT_POSITIONING_SHADOW_DISABLED": "true",
        "CSBOT_POSITIONING_V4_ENABLED": "true",
        "CSBOT_POSITIONING_V4_FULL_ROUTE_ENABLED": "true",
        "CSBOT_POSITIONING_V4_TR_TWO_BOT_ENABLED": "true",
        "CSBOT_POSITIONING_V4_CT_FULL_TEAM_ENABLED": "true",
        "CSBOT_POSITIONING_V4_CT_FIVE_BOT_ENABLED": "true",
        "CSBOT_POSITIONING_V4_CT_ROTATION_ENABLED": "true",
        "CSBOT_POSITIONING_V4_CT_SHADOW_ONLY_ENABLED": "false",
    }
    env = os.environ.copy()
    env.update(v4_env_flags)

    t_start = time.time()
    new_md: Path | None = None
    term_info: dict = {"terminated": False, "signal": "TIMEOUT", "flag_valid": False, "second_match_started": False}

    with stdout_path.open("wb") as out_f, stderr_path.open("wb") as err_f:
        proc = subprocess.Popen(cmd, cwd=str(DEFAULT_SERVER_DIR), stdout=out_f, stderr=err_f, env=env)
        try:
            # Espera criação do debug_match_*.md
            while time.time() - t_start < 120:
                if proc.poll() is not None:
                    raise RuntimeError(f"cs2.exe exited early with code {proc.returncode}")
                cur_md = {Path(p) for p in glob.glob(str(DEFAULT_LOGS_DIR / "debug_match_*.md"))}
                diff = sorted(cur_md - existing_md, key=lambda p: p.stat().st_mtime)
                if diff:
                    new_md = diff[-1]
                    print(f"[MR12] debug_match created: {new_md.name}", flush=True)
                    break
                time.sleep(2.0)

            if new_md is None:
                raise TimeoutError("Timed out waiting for debug_match_*.md")

            last_rounds = -1
            while time.time() - t_start < args.max_wait_sec:
                if proc.poll() is not None:
                    md_txt = new_md.read_text(encoding="utf-8", errors="replace") if new_md.is_file() else ""
                    so_txt = stdout_path.read_text(encoding="utf-8", errors="replace") if stdout_path.is_file() else ""
                    term_info = detect_natural_match_termination(flag_path, t_start, md_txt, so_txt)
                    if not term_info["terminated"]:
                        term_info["signal"] = f"PROCESS_EXIT_{proc.returncode}"
                    break

                md_txt = new_md.read_text(encoding="utf-8", errors="replace") if new_md.is_file() else ""
                so_txt = stdout_path.read_text(encoding="utf-8", errors="replace") if stdout_path.is_file() else ""
                det = detect_natural_match_termination(flag_path, t_start, md_txt, so_txt)

                if det["official_rounds"] > last_rounds:
                    last_rounds = det["official_rounds"]
                    print(f"[MR12] progress official_rounds={last_rounds} elapsed={time.time() - t_start:.1f}s", flush=True)

                if det["terminated"]:
                    print(f"[MR12] NATURAL_TERMINATION signal={det['signal']} flag_valid={det['flag_valid']} rounds={det['official_rounds']}", flush=True)
                    # Aguarda flush final (ou surgimento da flag caso tenha disparado por stdout/md antes)
                    flush_deadline = time.time() + args.flush_wait_sec
                    while time.time() < flush_deadline:
                        if flag_path.is_file() and flag_path.stat().st_mtime >= (t_start - 1.0):
                            time.sleep(1.5)
                            break
                        time.sleep(0.5)
                    md_txt = new_md.read_text(encoding="utf-8", errors="replace") if new_md.is_file() else ""
                    so_txt = stdout_path.read_text(encoding="utf-8", errors="replace") if stdout_path.is_file() else ""
                    term_info = detect_natural_match_termination(flag_path, t_start, md_txt, so_txt)
                    break

                time.sleep(2.0)
        finally:
            kill_dedicated_cs2()
            try:
                proc.wait(timeout=8)
            except Exception:
                pass
            time.sleep(1.0)
            auto_flag.unlink(missing_ok=True)

    running_after = count_running_dedicated_cs2()
    elapsed = round(time.time() - t_start, 2)

    # Copia artefatos gerados para out_dir
    copied = []
    if new_md and new_md.is_file():
        dst = out_dir / new_md.name
        shutil.copy2(new_md, dst)
        copied.append(dst)

    cur_jsons = {Path(p) for p in glob.glob(str(DEFAULT_LOGS_DIR / "*.json"))}
    new_jsons = sorted(
        [p for p in cur_jsons if p not in existing_jsons or p.stat().st_mtime >= (t_start - 1.0)],
        key=lambda p: p.stat().st_mtime,
    )
    # Mantém somente o mais recente por prefixo de tipo de auditoria
    latest_by_prefix: dict[str, Path] = {}
    for p in new_jsons:
        pref = re.sub(r"_\d{8}_\d{6}\.json$", ".json", p.name)
        latest_by_prefix[pref] = p
    for p in sorted(latest_by_prefix.values(), key=lambda x: x.name):
        dst = out_dir / p.name
        shutil.copy2(p, dst)
        copied.append(dst)

    # Copia summaries + JSONLs da sessão atual
    for sum_name in ("positioning_v4_full_route_summary.json", "positioning_v4_ct_full_team_summary.json"):
        sp = DEFAULT_PLUGIN_LOGS_DIR / sum_name
        if sp.is_file() and sp.stat().st_mtime >= (t_start - 1.0):
            dst = out_dir / sp.name
            shutil.copy2(sp, dst)
            copied.append(dst)

    cur_plugin_jsonls = {Path(p) for p in glob.glob(str(DEFAULT_PLUGIN_LOGS_DIR / "*.jsonl"))}
    new_plugin_jsonls = sorted(cur_plugin_jsonls - existing_plugin_jsonls, key=lambda p: p.name)
    for p in new_plugin_jsonls:
        dst = out_dir / p.name
        shutil.copy2(p, dst)
        copied.append(dst)

    if flag_path.is_file() and flag_path.stat().st_mtime >= (t_start - 1.0):
        dst = out_dir / "match_completed.flag"
        shutil.copy2(flag_path, dst)
        copied.append(dst)

    term_report = {
        "schema": "csbot.mr12_runner_termination.v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "elapsed_sec": elapsed,
        "cfg": args.cfg,
        "v4_env_flags": v4_env_flags,
        "terminated_naturally": bool(term_info.get("terminated")),
        "termination_signal": term_info.get("signal"),
        "match_completed_flag_present": bool(term_info.get("flag_valid")),
        "match_completed_flag_payload": term_info.get("flag_payload"),
        "match_id": term_info.get("match_id"),
        "official_rounds": term_info.get("official_rounds"),
        "second_match_started": bool(term_info.get("second_match_started")),
        "running_dedicated_after_stop": running_after,
        "server_dll_sha256": sha256_file(DEFAULT_DLL_PATH) if DEFAULT_DLL_PATH.is_file() else None,
        "mlmove_model_sha256": sha256_file(DEFAULT_MODEL_PATH) if DEFAULT_MODEL_PATH.is_file() else None,
        "copied_artifacts_count": len(copied),
    }
    term_path = out_dir / "runner_termination_report.json"
    term_path.write_text(json.dumps(term_report, indent=2, ensure_ascii=False), encoding="utf-8")

    manifest_entries = []
    for p in sorted(out_dir.iterdir()):
        if p.is_file() and p.name != "artifacts_manifest.json":
            manifest_entries.append({
                "name": p.name,
                "size_bytes": p.stat().st_size,
                "sha256": sha256_file(p),
            })
    manifest = {
        "schema": "csbot.mr12_artifacts_manifest.v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "match_id": term_info.get("match_id"),
        "official_rounds": term_info.get("official_rounds"),
        "termination_signal": term_info.get("signal"),
        "second_match_started": bool(term_info.get("second_match_started")),
        "artifacts_count": len(manifest_entries),
        "artifacts": manifest_entries,
    }
    (out_dir / "artifacts_manifest.json").write_text(
        json.dumps(manifest, indent=2, ensure_ascii=False), encoding="utf-8"
    )

    print(
        f"[MR12] DONE elapsed={elapsed}s signal={term_report['termination_signal']} "
        f"flag={term_report['match_completed_flag_present']} rounds={term_report['official_rounds']} "
        f"second_match={term_report['second_match_started']} running_after={running_after} "
        f"artifacts={len(manifest_entries)}",
        flush=True,
    )
    return 0 if term_report["terminated_naturally"] and not term_report["second_match_started"] and running_after == 0 else 2


if __name__ == "__main__":
    raise SystemExit(main())
