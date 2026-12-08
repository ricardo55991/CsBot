from __future__ import annotations

import hashlib
import json
import os
import shutil
import subprocess
import time
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parents[2]
SERVER_ROOT = Path(r"H:\CS2_AI_Server")
CS2_EXE = SERVER_ROOT / "game" / "bin" / "win64" / "cs2.exe"
SERVER_PLUGINS_ROOT = SERVER_ROOT / "game" / "csgo" / "addons" / "counterstrikesharp" / "plugins"
SERVER_PLUGIN_DIR = SERVER_PLUGINS_ROOT / "CsBotManager"
SERVER_DLL = SERVER_PLUGIN_DIR / "CsBotManager.dll"
TEMP_DEBUG_PLUGIN_DIR = SERVER_PLUGINS_ROOT / "CsBotHumanDebugPlugin"
BOTSTATE_PLUGIN_DIR = SERVER_PLUGINS_ROOT / "BotState"
BOTSTATE_DISABLED_DIR = SERVER_PLUGINS_ROOT / "BotState.disabled_by_human_debug"

CANDIDATE_BUILD_DIR = REPO_ROOT / "src" / "CsBotManager" / "bin" / "Release" / "net10.0"
CANDIDATE_DLL = CANDIDATE_BUILD_DIR / "CsBotManager.dll"
DEBUG_PLUGIN_BUILD_DIR = REPO_ROOT / "tools" / "human_debug" / "plugin" / "bin" / "Release" / "net10.0"
DEBUG_PLUGIN_DLL = DEBUG_PLUGIN_BUILD_DIR / "CsBotHumanDebugPlugin.dll"
MAP_PROFILE_JSON = REPO_ROOT / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json"
MAP_PROFILE_NAV_GRAPH = REPO_ROOT / "src" / "CsBotManager" / "MapProfiles" / "de_mirage_nav_graph.json"
SERVER_MAP_PROFILE_JSON = SERVER_PLUGIN_DIR / "MapProfiles" / "de_mirage.json"
SERVER_MAP_PROFILE_NAV_GRAPH = SERVER_PLUGIN_DIR / "MapProfiles" / "de_mirage_nav_graph.json"
R8_MAP_PROFILE_BACKUP = REPO_ROOT / "training_runs" / "human_debug_sessions" / "de_mirage.json.r8.bak"

R8_IMMUTABLE_BACKUP = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v4_team_planner"
    / "ct_navmesh_profile_1451_1449_gate4a_v1"
    / "backups"
    / "CsBotManager.dll.r8.pre_gate4a.bak"
)
R8_EXPECTED_SHA256 = "1bb4645085ce2f350e3b20214bbf442d6114e83133f6d313f9ab7e71f2b86626"

SESSIONS_ROOT = REPO_ROOT / "training_runs" / "human_debug_sessions"
ACTIVE_SESSION_FILE = SESSIONS_ROOT / "active_session.json"
PREP_OUT_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v4_team_planner"
    / "stage5_human_debug_prep_v1"
)


def utc_now_iso() -> str:
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest().lower()


def atomic_write_json(path: Path, payload: dict[str, Any]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_suffix(path.suffix + ".tmp")
    tmp.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    tmp.replace(path)


def is_dedicated_server_process(executable_path: str | None, command_line: str | None) -> bool:
    """Identifica estritamente o processo do servidor dedicado CS2, nunca o cliente Steam do usuario."""
    exe = (executable_path or "").strip().lower()
    cmd = (command_line or "").strip().lower()
    server_root_low = str(SERVER_ROOT).strip().lower()
    if exe and exe.startswith(server_root_low):
        return True
    if " -dedicated" in f" {cmd}":
        return True
    return False


def list_dedicated_cs2_pids() -> list[int]:
    ps_cmd = (
        "Get-CimInstance Win32_Process -Filter \"Name='cs2.exe'\" | "
        "Select-Object ProcessId, ExecutablePath, CommandLine | ConvertTo-Json -Compress"
    )
    res = subprocess.run(
        ["powershell", "-NoProfile", "-Command", ps_cmd],
        capture_output=True,
        text=True,
        check=False,
    )
    raw = (res.stdout or "").strip()
    if not raw:
        return []
    try:
        parsed = json.loads(raw)
    except Exception:
        return []
    items = parsed if isinstance(parsed, list) else [parsed]
    pids: list[int] = []
    for item in items:
        if not isinstance(item, dict):
            continue
        if is_dedicated_server_process(item.get("ExecutablePath"), item.get("CommandLine")):
            pid = item.get("ProcessId")
            if isinstance(pid, int):
                pids.append(pid)
    return pids


def count_cs2_processes() -> int:
    return len(list_dedicated_cs2_pids())


def kill_cs2_processes(wait_timeout_s: float = 10.0) -> int:
    pids = list_dedicated_cs2_pids()
    if pids:
        for pid in pids:
            subprocess.run(["taskkill", "/F", "/PID", str(pid)], capture_output=True, text=True, check=False)
        deadline = time.time() + wait_timeout_s
        while time.time() < deadline and count_cs2_processes() > 0:
            time.sleep(0.4)
    return count_cs2_processes()


def remove_temp_debug_plugin() -> bool:
    if TEMP_DEBUG_PLUGIN_DIR.exists():
        shutil.rmtree(TEMP_DEBUG_PLUGIN_DIR, ignore_errors=False)
    return not TEMP_DEBUG_PLUGIN_DIR.exists()


def restore_r8_baseline() -> dict[str, Any]:
    if not R8_IMMUTABLE_BACKUP.exists():
        raise FileNotFoundError(f"Backup imutavel R8 ausente: {R8_IMMUTABLE_BACKUP}")
    bak_sha = sha256_file(R8_IMMUTABLE_BACKUP)
    if bak_sha != R8_EXPECTED_SHA256:
        raise RuntimeError(f"Hash do backup R8 divergente: {bak_sha} != {R8_EXPECTED_SHA256}")

    SERVER_PLUGIN_DIR.mkdir(parents=True, exist_ok=True)
    shutil.copy2(R8_IMMUTABLE_BACKUP, SERVER_DLL)
    server_sha = sha256_file(SERVER_DLL)
    if server_sha != R8_EXPECTED_SHA256:
        raise RuntimeError(f"Hash pos-restauracao R8 divergente: {server_sha} != {R8_EXPECTED_SHA256}")

    temp_removed = remove_temp_debug_plugin()
    if BOTSTATE_DISABLED_DIR.exists() and not BOTSTATE_PLUGIN_DIR.exists():
        BOTSTATE_DISABLED_DIR.rename(BOTSTATE_PLUGIN_DIR)
    if R8_MAP_PROFILE_BACKUP.exists():
        SERVER_MAP_PROFILE_JSON.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(R8_MAP_PROFILE_BACKUP, SERVER_MAP_PROFILE_JSON)
    return {
        "restored": True,
        "server_dll_sha256": server_sha,
        "expected_r8_sha256": R8_EXPECTED_SHA256,
        "r8_hash_match": server_sha == R8_EXPECTED_SHA256,
        "temp_debug_plugin_removed": temp_removed,
        "promoted_to_production": False,
        "candidate_local_preserved": CANDIDATE_DLL.exists(),
    }


def validate_jsonl_file(path: Path) -> dict[str, Any]:
    if not path.exists():
        return {"exists": False, "records": 0, "invalid_lines": 0, "bytes": 0, "sha256": None}
    records = 0
    invalid = 0
    with path.open("r", encoding="utf-8-sig") as f:
        for ln in f:
            s = ln.strip()
            if not s:
                continue
            try:
                json.loads(s)
                records += 1
            except Exception:
                invalid += 1
    return {
        "exists": True,
        "records": records,
        "invalid_lines": invalid,
        "bytes": path.stat().st_size,
        "sha256": sha256_file(path),
    }
