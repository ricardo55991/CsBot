from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path
from typing import Any

sys.path.insert(0, str(Path(__file__).resolve().parent))
import common  # noqa: E402

CANDIDATE_STEAM_GAME_DIRS = [
    Path(r"C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive\game"),
    Path(r"E:\SteamLibrary\steamapps\common\Counter-Strike Global Offensive\game"),
    Path(r"D:\SteamLibrary\steamapps\common\Counter-Strike Global Offensive\game"),
    Path(r"H:\SteamLibrary\steamapps\common\Counter-Strike Global Offensive\game"),
    Path(r"C:\SteamLibrary\steamapps\common\Counter-Strike Global Offensive\game"),
]

_TOP_GAME_JUNCTIONS = ("csgo_community_addons", "csgo_lv")
_CSGO_JUNCTIONS = ("maps", "panorama", "resource", "rpt", "save", "_iconcache")


def ensure_junctions(server_game_dir: Path, steam_game_dir: Path) -> list[str]:
    """Garante que as juncoes de diretorio apontam para o steam_game_dir atual (repara juncoes quebradas apos mudanca de disco)."""
    repaired: list[str] = []
    pairs = [
        (server_game_dir / name, steam_game_dir / name) for name in _TOP_GAME_JUNCTIONS
    ] + [
        (server_game_dir / "csgo" / name, steam_game_dir / "csgo" / name) for name in _CSGO_JUNCTIONS
    ]
    for dst, src in pairs:
        if not src.exists():
            continue
        is_reparse = dst.is_symlink() or os.path.islink(dst)
        try:
            st = os.lstat(dst)
            is_reparse = bool(getattr(st, "st_reparse_tag", 0))
        except FileNotFoundError:
            st = None
            is_reparse = False
        needs_fix = False
        if st is None:
            needs_fix = True
        elif is_reparse:
            try:
                resolved = str(Path(os.path.realpath(dst))).rstrip("\\/").lower()
                expected = str(src.resolve()).rstrip("\\/").lower()
                if not dst.exists() or resolved != expected:
                    needs_fix = True
            except Exception:
                needs_fix = True
        if needs_fix:
            if st is not None:
                subprocess.run(["cmd", "/c", "rmdir", str(dst)], capture_output=True, check=False)
            dst.parent.mkdir(parents=True, exist_ok=True)
            res = subprocess.run(["cmd", "/c", "mklink", "/J", str(dst), str(src)], capture_output=True, text=True, check=False)
            if res.returncode == 0:
                repaired.append(f"{dst} -> {src}")
    return repaired


def parse_steam_inf(path: Path) -> dict[str, str]:
    if not path.exists():
        return {"exists": "false", "PatchVersion": "ABSENT", "ClientVersion": "ABSENT", "ServerVersion": "ABSENT"}
    raw = path.read_text(encoding="utf-8-sig", errors="replace")
    out: dict[str, str] = {"exists": "true"}
    for key in ("PatchVersion", "ClientVersion", "ServerVersion", "SourceRevision", "VersionDate"):
        m = re.search(rf"^{key}=([^\r\n]+)", raw, flags=re.MULTILINE)
        out[key] = m.group(1).strip() if m else "UNKNOWN"
    return out


def find_steam_game_dir(override: Path | None = None) -> Path | None:
    if override is not None:
        return override if (override / "csgo" / "steam.inf").exists() else None
    for cand in CANDIDATE_STEAM_GAME_DIRS:
        if (cand / "csgo" / "steam.inf").exists():
            return cand
    return None


def ensure_metamod_in_gameinfo(server_game_dir: Path) -> dict[str, Any]:
    gi_path = server_game_dir / "csgo" / "gameinfo.gi"
    if not gi_path.exists():
        return {"exists": False, "metamod_present": False, "injected": False}

    raw = gi_path.read_text(encoding="utf-8-sig", errors="replace")
    if "csgo/addons/metamod" in raw:
        return {"exists": True, "metamod_present": True, "injected": False}

    pattern = re.compile(r"(Game_LowViolence\s+csgo_lv[^\r\n]*)")
    if not pattern.search(raw):
        return {"exists": True, "metamod_present": False, "injected": False, "warning": "Game_LowViolence_anchor_not_found"}

    updated = pattern.sub(r"\1\r\n\t\t\tGame\tcsgo/addons/metamod", raw, count=1)
    gi_path.write_text(updated, encoding="utf-8")
    return {"exists": True, "metamod_present": True, "injected": True}


def check_versions(
    server_game_dir: Path | None = None,
    steam_game_dir: Path | None = None,
) -> dict[str, Any]:
    srv_game = server_game_dir or (common.SERVER_ROOT / "game")
    stm_game = find_steam_game_dir(steam_game_dir)
    srv_inf = parse_steam_inf(srv_game / "csgo" / "steam.inf")

    if stm_game is None:
        return {
            "steam_client_found": False,
            "steam_game_dir": None,
            "server_game_dir": str(srv_game),
            "server_version": srv_inf,
            "steam_version": None,
            "in_sync": True,
            "sync_needed": False,
            "note": "Cliente Steam CS2 nao encontrado; verificacao ignorada.",
        }

    stm_inf = parse_steam_inf(stm_game / "csgo" / "steam.inf")
    in_sync = (
        srv_inf.get("ClientVersion") == stm_inf.get("ClientVersion")
        and srv_inf.get("PatchVersion") == stm_inf.get("PatchVersion")
    )
    return {
        "steam_client_found": True,
        "steam_game_dir": str(stm_game),
        "server_game_dir": str(srv_game),
        "server_version": srv_inf,
        "steam_version": stm_inf,
        "in_sync": in_sync,
        "sync_needed": not in_sync,
    }


def _robocopy_incremental(src: Path, dst: Path) -> int:
    if not src.exists():
        return 0
    dst.mkdir(parents=True, exist_ok=True)
    res = subprocess.run(
        ["robocopy", str(src), str(dst), "/xo", "/fft", "/e", "/r:1", "/w:1", "/njh", "/njs", "/ndl", "/nc", "/ns"],
        capture_output=True,
        text=True,
        check=False,
    )
    # Robocopy exit codes 0..7 indicate success / files copied; >=8 indicate failure
    return res.returncode


def sync_server_from_steam(
    server_game_dir: Path | None = None,
    steam_game_dir: Path | None = None,
    check_only: bool = False,
) -> dict[str, Any]:
    status = check_versions(server_game_dir=server_game_dir, steam_game_dir=steam_game_dir)
    srv_game = Path(status["server_game_dir"])

    if not status["steam_client_found"]:
        return {**status, "synced": False, "metamod": ensure_metamod_in_gameinfo(srv_game)}

    if check_only:
        gi_path = srv_game / "csgo" / "gameinfo.gi"
        gi_has_mm = gi_path.exists() and ("csgo/addons/metamod" in gi_path.read_text(encoding="utf-8-sig", errors="replace"))
        return {**status, "synced": False, "check_only": True, "metamod_present": gi_has_mm}

    if not status["sync_needed"]:
        repaired_junctions = ensure_junctions(srv_game, Path(status["steam_game_dir"]))
        mm = ensure_metamod_in_gameinfo(srv_game)
        return {**status, "synced": False, "vpk_links_updated": 0, "junctions_repaired": repaired_junctions, "metamod": mm}

    stm_game = Path(status["steam_game_dir"])
    repaired_junctions = ensure_junctions(srv_game, stm_game)
    print("[CsBot VersionSync] Atualizacao do CS2 detectada na Steam!")
    print(f"    -> Cliente Steam : Patch {status['steam_version']['PatchVersion']} (Build {status['steam_version']['ClientVersion']})")
    print(f"    -> Servidor CS2  : Patch {status['server_version']['PatchVersion']} (Build {status['server_version']['ClientVersion']})")
    print("[CsBot VersionSync] Sincronizando binarios (bin, csgo/bin, core), VPKs (HardLink) e steam.inf...")

    # 1. Incremental robocopy for game/bin, game/csgo/bin, game/core (never touches csgo/addons!)
    rc_codes = {}
    for sub in ("bin", os.path.join("csgo", "bin"), "core"):
        rc = _robocopy_incremental(stm_game / sub, srv_game / sub)
        rc_codes[sub.replace("\\", "/")] = rc
        if rc >= 8:
            raise RuntimeError(f"Robocopy falhou em {sub} (exit code {rc}).")

    # 2. Sync *.vpk in game/csgo via HardLink (fallback to copy2 if cross-volume)
    src_csgo = stm_game / "csgo"
    dst_csgo = srv_game / "csgo"
    dst_csgo.mkdir(parents=True, exist_ok=True)
    vpk_updated = 0
    for vpk in src_csgo.glob("*.vpk"):
        if not vpk.is_file():
            continue
        target = dst_csgo / vpk.name
        needs_update = True
        if target.exists():
            st_src = vpk.stat()
            st_dst = target.stat()
            if st_src.st_size == st_dst.st_size and int(st_src.st_mtime) == int(st_dst.st_mtime):
                needs_update = False
            else:
                target.unlink()
        if needs_update:
            try:
                os.link(vpk, target)
            except OSError:
                shutil.copy2(vpk, target)
            vpk_updated += 1

    # 3. Copy updated steam.inf and gameinfo.gi
    shutil.copy2(src_csgo / "steam.inf", dst_csgo / "steam.inf")
    if (src_csgo / "gameinfo.gi").exists():
        shutil.copy2(src_csgo / "gameinfo.gi", dst_csgo / "gameinfo.gi")

    # 4. Ensure Metamod entry in gameinfo.gi
    mm = ensure_metamod_in_gameinfo(srv_game)

    after = check_versions(server_game_dir=srv_game, steam_game_dir=stm_game)
    print(f"[CsBot VersionSync] Sincronizacao concluida! Servidor atualizado para Patch {after['server_version']['PatchVersion']} (Build {after['server_version']['ClientVersion']}), VPKs atualizados={vpk_updated}, Metamod={mm.get('metamod_present')}.")

    return {
        "steam_client_found": True,
        "steam_game_dir": str(stm_game),
        "server_game_dir": str(srv_game),
        "server_version_before": status["server_version"],
        "server_version_after": after["server_version"],
        "steam_version": after["steam_version"],
        "in_sync": after["in_sync"],
        "sync_needed": False,
        "synced": True,
        "robocopy_codes": rc_codes,
        "vpk_links_updated": vpk_updated,
        "junctions_repaired": repaired_junctions,
        "metamod": mm,
    }


def main() -> int:
    p = argparse.ArgumentParser(description="Verifica e sincroniza versao do servidor CS2 com o cliente oficial da Steam.")
    p.add_argument("--check-only", action="store_true", help="Apenas verifica divergencia sem modificar arquivos.")
    args = p.parse_args()
    res = sync_server_from_steam(check_only=args.check_only)
    print(json.dumps(res, indent=2, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
