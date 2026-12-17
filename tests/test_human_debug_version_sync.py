from __future__ import annotations

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools" / "human_debug"))
import common  # noqa: E402
import sync_cs2_version  # noqa: E402


def _make_fake_env(tmp_path: Path, steam_build: str = "2000951", srv_build: str = "2000942", with_metamod: bool = False):
    stm = tmp_path / "steam_game"
    srv = tmp_path / "server_game"

    for base, build, patch in ((stm, steam_build, "1.42.0.1"), (srv, srv_build, "1.41.9.6")):
        (base / "bin" / "win64").mkdir(parents=True, exist_ok=True)
        (base / "csgo" / "bin" / "win64").mkdir(parents=True, exist_ok=True)
        (base / "core").mkdir(parents=True, exist_ok=True)
        (base / "csgo" / "steam.inf").write_text(
            f"ClientVersion={build}\nServerVersion={build}\nPatchVersion={patch}\n",
            encoding="utf-8",
        )

    (stm / "bin" / "win64" / "cs2.exe").write_bytes(b"NEW_CS2_BIN_2000951")
    (srv / "bin" / "win64" / "cs2.exe").write_bytes(b"OLD_CS2_BIN")
    (stm / "csgo" / "pak01_dir.vpk").write_bytes(b"NEW_VPK_DATA_123456")
    (srv / "csgo" / "pak01_dir.vpk").write_bytes(b"OLD_VPK")

    # Preserve server addon untouched
    addon = srv / "csgo" / "addons" / "counterstrikesharp" / "plugins" / "CsBotManager" / "CsBotManager.dll"
    addon.parent.mkdir(parents=True, exist_ok=True)
    addon.write_bytes(b"R8_BASELINE_DLL_UNTOUCHED")

    gi_lines = ['"GameInfo"', "{", "\tFileSystem", "\t{", "\t\tSearchPaths", "\t\t{", "\t\t\tGame_LowViolence\tcsgo_lv"]
    if with_metamod:
        gi_lines.append("\t\t\tGame\tcsgo/addons/metamod")
    gi_lines.extend(["\t\t\tGame\tcsgo", "\t\t}", "\t}", "}"])
    (srv / "csgo" / "gameinfo.gi").write_text("\r\n".join(gi_lines) + "\r\n", encoding="utf-8")

    return stm, srv, addon


def test_detects_mismatch_syncs_and_reinjects_metamod_preserving_addons(tmp_path: Path):
    stm, srv, addon = _make_fake_env(tmp_path, with_metamod=False)

    chk = sync_cs2_version.sync_server_from_steam(server_game_dir=srv, steam_game_dir=stm, check_only=True)
    assert chk["in_sync"] is False
    assert chk["sync_needed"] is True
    assert chk["metamod_present"] is False

    res = sync_cs2_version.sync_server_from_steam(server_game_dir=srv, steam_game_dir=stm, check_only=False)
    assert res["synced"] is True
    assert res["in_sync"] is True
    assert res["vpk_links_updated"] == 1
    assert res["metamod"]["metamod_present"] is True
    assert res["metamod"]["injected"] is True
    assert (srv / "bin" / "win64" / "cs2.exe").read_bytes() == b"NEW_CS2_BIN_2000951"
    assert (srv / "csgo" / "pak01_dir.vpk").read_bytes() == b"NEW_VPK_DATA_123456"
    assert addon.read_bytes() == b"R8_BASELINE_DLL_UNTOUCHED"

    # Second run is a no-op and does not duplicate metamod line
    res2 = sync_cs2_version.sync_server_from_steam(server_game_dir=srv, steam_game_dir=stm, check_only=False)
    assert res2["synced"] is False
    assert res2["in_sync"] is True
    assert res2["metamod"]["injected"] is False
    gi_text = (srv / "csgo" / "gameinfo.gi").read_text(encoding="utf-8")
    assert gi_text.count("csgo/addons/metamod") == 1


def test_dedicated_server_process_filter_ignores_steam_game_client():
    assert common.is_dedicated_server_process(
        r"C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe",
        r'"C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe" -steam',
    ) is False
    assert common.is_dedicated_server_process(
        r"E:\CS2_AI_Server\game\bin\win64\cs2.exe",
        r'"E:\CS2_AI_Server\game\bin\win64\cs2.exe" -dedicated -console -port 27015',
    ) is True

