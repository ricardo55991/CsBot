#!/usr/bin/env python3
"""Macrofase 2B.12-R4 - Etapa 1: Micro-sonda fisica local em 524 -> 611 -> 693 -> 704 (Opcao D-A).
Testa 5 offsets Y (545, 558, 570, 582, 595), 3 reps cada (15 passagens), remove plugin no finally,
garante CsBotManager.dll intacta e cs2.exe == 0.
"""
from __future__ import annotations

import hashlib
import json
import os
import re
import shutil
import socket
import struct
import subprocess
import time
from datetime import datetime, timezone
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
OUT_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_breakthrough_2b12_r4_v1"
PROBE_DIR = REPO_ROOT / "tools/positioning_v4_2b12_r4/BApps611ProbePlugin"
PROBE_CSPROJ = PROBE_DIR / "BApps611ProbePlugin.csproj"
PROBE_DLL = PROBE_DIR / "bin/Release/net10.0/BApps611ProbePlugin.dll"

SERVER_ROOT = Path(r"H:\CS2_AI_Server\game")
CS2_EXE = SERVER_ROOT / "bin/win64/cs2.exe"
PLUGINS_ROOT = SERVER_ROOT / "csgo/addons/counterstrikesharp/plugins"
DEPLOY_DIR = PLUGINS_ROOT / "BApps611ProbePlugin"
REPO_CSBOT = REPO_ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
SERVER_CSBOT = PLUGINS_ROOT / "CsBotManager/CsBotManager.dll"


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for c in iter(lambda: f.read(65536), b""):
            h.update(c)
    return h.hexdigest()


def count_cs2() -> int:
    try:
        out = subprocess.check_output(
            ["powershell", "-NoProfile", "-Command", "(Get-Process -Name cs2 -ErrorAction SilentlyContinue).Count"],
            text=True, timeout=10,
        ).strip()
        return int(out) if out else 0
    except Exception:
        return 0


def kill_cs2() -> None:
    subprocess.run(
        ["powershell", "-NoProfile", "-Command", "Get-Process -Name cs2 -ErrorAction SilentlyContinue | Stop-Process -Force"],
        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=15,
    )
    time.sleep(2)


def rcon_exec(host: str, port: int, password: str, command: str, timeout: float = 3.0) -> str:
    def _pkt(req_id: int, ptype: int, body: str) -> bytes:
        b = body.encode("utf-8") + b"\x00\x00"
        return struct.pack("<iii", len(b) + 8, req_id, ptype) + b

    def _recv_pkt(sock: socket.socket) -> tuple[int, int, str]:
        hdr = b""
        while len(hdr) < 4:
            ch = sock.recv(4 - len(hdr))
            if not ch:
                return (-1, -1, "")
            hdr += ch
        size = struct.unpack("<i", hdr)[0]
        data = b""
        while len(data) < size:
            ch = sock.recv(size - len(data))
            if not ch:
                break
            data += ch
        if len(data) < 8:
            return (-1, -1, "")
        rid, ptype = struct.unpack("<ii", data[:8])
        return (rid, ptype, data[8:-2].decode("utf-8", errors="replace"))

    with socket.create_connection((host, port), timeout=timeout) as s:
        s.settimeout(timeout)
        s.sendall(_pkt(1, 3, password))
        _recv_pkt(s)
        _recv_pkt(s)
        s.sendall(_pkt(2, 2, command))
        _, _, resp = _recv_pkt(s)
        return resp


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    if count_cs2() > 0:
        kill_cs2()

    dll_before = sha256_file(SERVER_CSBOT)
    build = subprocess.run(["dotnet", "build", str(PROBE_CSPROJ), "-c", "Release", "--nologo", "-v", "minimal"],
                           cwd=str(REPO_ROOT), capture_output=True, text=True)
    if build.returncode != 0 or not PROBE_DLL.exists():
        raise RuntimeError(f"Probe build failed:\n{build.stdout}\n{build.stderr}")

    raw_out = OUT_DIR / "raw_probe_611_output.json"
    flag_out = OUT_DIR / "probe_611_completed.flag"
    for p in (raw_out, flag_out):
        if p.exists():
            p.unlink()

    if DEPLOY_DIR.exists():
        shutil.rmtree(DEPLOY_DIR)
    DEPLOY_DIR.mkdir(parents=True, exist_ok=True)
    shutil.copy2(PROBE_DLL, DEPLOY_DIR / "BApps611ProbePlugin.dll")

    env = os.environ.copy()
    env["CSBOT_PROBE_611_OUT_DIR"] = str(OUT_DIR)
    rcon_pw = "probe611r4"
    args = [
        str(CS2_EXE), "-dedicated", "-usercon", "-port", "27015",
        "+rcon_password", rcon_pw,
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+mp_warmup_pausetimer", "1",
    ]
    t0 = time.time()
    completed = False
    unloaded_csbot = False
    try:
        proc = subprocess.Popen(args, cwd=str(SERVER_ROOT / "bin/win64"), env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        while time.time() - t0 < 150:
            time.sleep(2.0)
            if not unloaded_csbot and (time.time() - t0) > 10:
                try:
                    lst = rcon_exec("127.0.0.1", 27015, rcon_pw, "css_plugins list")
                    for line in lst.splitlines():
                        if "CsBotManager" in line:
                            m = re.search(r"\[#(\d+)\]", line)
                            if m:
                                rcon_exec("127.0.0.1", 27015, rcon_pw, f"css_plugins unload {m.group(1)}")
                                unloaded_csbot = True
                except Exception:
                    pass
            if flag_out.exists() and raw_out.exists():
                completed = True
                break
            if proc.poll() is not None:
                break
    finally:
        kill_cs2()
        if DEPLOY_DIR.exists():
            shutil.rmtree(DEPLOY_DIR, ignore_errors=True)
        if flag_out.exists():
            flag_out.unlink()

    elapsed_s = round(time.time() - t0, 2)
    dll_after = sha256_file(SERVER_CSBOT)
    cs2_after = count_cs2()
    probe_removed = not DEPLOY_DIR.exists()

    summary_by_y = {}
    if completed and raw_out.exists():
        raw = json.loads(raw_out.read_text(encoding="utf-8"))
        for tr in raw.get("trials", []):
            yk = str(int(tr["y_offset"]))
            s = summary_by_y.setdefault(yk, {"completed": 0, "blocked": 0, "total": 0, "min_x_list": []})
            s["total"] += 1
            if tr["completed"]:
                s["completed"] += 1
            if tr["blocked"]:
                s["blocked"] += 1
            s["min_x_list"].append(tr["min_x_reached"])

    report = {
        "schema_version": "2b12_r4_b_apps_611_physical_probe_v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL_OBSERVED",
        "completed": completed,
        "elapsed_s": elapsed_s,
        "cs2_after": cs2_after,
        "probe_removed": probe_removed,
        "csbot_dll_intact": (dll_before == dll_after),
        "summary_by_y_offset": summary_by_y,
    }
    (OUT_DIR / "b_apps_611_physical_probe.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(report, indent=2))
    return 0 if (completed and probe_removed and cs2_after == 0 and dll_before == dll_after) else 1


if __name__ == "__main__":
    raise SystemExit(main())
