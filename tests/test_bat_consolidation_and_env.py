import hashlib
import re
import unittest
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
SERVER_ROOT = Path(r"E:\CS2_AI_Server")
EXPECTED_BATS = {"start_cs2_ai_server.bat", "abrir_central_csbot.bat", "conectar_cs2.bat"}

REQUIRED_V4_SHADOW_ENV_VARS = [
    "CSBOT_POSITIONING_SHADOW_DISABLED",
    "CSBOT_POSITIONING_V4_ENABLED",
    "CSBOT_POSITIONING_V4_FULL_ROUTE_ENABLED",
    "CSBOT_POSITIONING_V4_TR_TWO_BOT_ENABLED",
    "CSBOT_POSITIONING_V4_CT_FULL_TEAM_ENABLED",
    "CSBOT_POSITIONING_V4_CT_FIVE_BOT_ENABLED",
    "CSBOT_POSITIONING_V4_CT_ROTATION_ENABLED",
]

PROTECTED_ARTIFACTS = [
    (
        "BotController.dll",
        [SERVER_ROOT / "game" / "csgo" / "addons" / "BotController" / "bin" / "win64" / "BotController.dll"],
        "c957e7cdec12a0e8ee20cb45c18bd1f16d2dfeebf5b5f2324a3adbfabb314756",
    ),
    (
        "BotControllerApi.dll",
        [SERVER_ROOT / "game" / "csgo" / "addons" / "counterstrikesharp" / "shared" / "BotControllerApi" / "BotControllerApi.dll"],
        "d0fe3c696654de54c4bb31341cf7e02c6414108e97295ed99e9663fc653f7849",
    ),
    (
        "BotControllerImpl.dll",
        [SERVER_ROOT / "game" / "csgo" / "addons" / "counterstrikesharp" / "plugins" / "BotControllerImpl" / "BotControllerImpl.dll"],
        "3e5cea0532c30b416bb23626b111b22ffdbf63ed251decf7bc91c5705b83b1e2",
    ),
    (
        "mlmove_de_mirage.onnx",
        [SERVER_ROOT / "models" / "mlmove_de_mirage.onnx"],
        "6ce07226d84c8b3ff812500f85d7e0be855eac3b917ed58486501b7404a5a522",
    ),
    (
        "cs2_flash_ballistics.json",
        [
            REPO_ROOT / "src" / "CsBotManager" / "MapProfiles" / "cs2_flash_ballistics.json",
            SERVER_ROOT / "game" / "csgo" / "addons" / "counterstrikesharp" / "plugins" / "CsBotManager" / "MapProfiles" / "cs2_flash_ballistics.json",
        ],
        "155702d6988a98e7e80c8be085025cbbfc1ea7751cb76e334451e0b58727f879",
    ),
    (
        "de_mirage_lineups.json",
        [
            REPO_ROOT / "src" / "CsBotManager" / "MapProfiles" / "de_mirage_lineups.json",
            SERVER_ROOT / "game" / "csgo" / "addons" / "counterstrikesharp" / "plugins" / "CsBotManager" / "MapProfiles" / "de_mirage_lineups.json",
        ],
        "36304c43fcb11d972b6492d552235f219698c3dab7b88f1427379cd16bc9cd52",
    ),
]

FORBIDDEN_PROCESS_PATTERNS = [
    re.compile(r"Stop-Process\s+-Name\s+['\"]?cs2\b", re.IGNORECASE),
    re.compile(r"Get-Process\s+-Name\s+['\"]?cs2\b", re.IGNORECASE),
    re.compile(r"taskkill\b[^\r\n]*/IM\s+cs2\.exe\b", re.IGNORECASE),
]


def _sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


class TestBatConsolidationAndEnv(unittest.TestCase):
    def test_executaveis_contain_strictly_three_synced_bats(self):
        repo_exec = REPO_ROOT / "executaveis"
        server_exec = SERVER_ROOT / "executaveis"

        self.assertTrue(repo_exec.is_dir(), f"Missing directory: {repo_exec}")
        self.assertTrue(server_exec.is_dir(), f"Missing directory: {server_exec}")

        repo_bats = {p.name for p in repo_exec.glob("*.bat")}
        server_bats = {p.name for p in server_exec.glob("*.bat")}
        self.assertEqual(repo_bats, EXPECTED_BATS, f"Unexpected repo executaveis: {repo_bats}")
        self.assertEqual(server_bats, EXPECTED_BATS, f"Unexpected server executaveis: {server_bats}")

        repo_all = {p.name for p in repo_exec.iterdir() if p.is_file()}
        server_all = {p.name for p in server_exec.iterdir() if p.is_file()}
        self.assertEqual(repo_all, EXPECTED_BATS, f"Non-.bat files in repo executaveis: {repo_all}")
        self.assertEqual(server_all, EXPECTED_BATS, f"Non-.bat files in server executaveis: {server_all}")

        for bat_name in sorted(EXPECTED_BATS):
            self.assertEqual(
                _sha256(repo_exec / bat_name),
                _sha256(server_exec / bat_name),
                f"SHA-256 mismatch between repo and server for {bat_name}",
            )

    def test_zero_residual_bats_outside_executaveis(self):
        repo_root_bats = [p.name for p in REPO_ROOT.glob("*.bat")]
        self.assertEqual(repo_root_bats, [], f"Residual .bat files in repo root: {repo_root_bats}")

        ml_pipeline_bats = [p.name for p in (REPO_ROOT / "tools" / "mlmove_pipeline").glob("*.bat")]
        self.assertEqual(ml_pipeline_bats, [], f"Residual .bat files in tools/mlmove_pipeline: {ml_pipeline_bats}")

        server_root_bats = [p.name for p in SERVER_ROOT.glob("*.bat")]
        self.assertEqual(server_root_bats, [], f"Residual .bat files in server root: {server_root_bats}")

        # .venv activation scripts must remain untouched
        self.assertTrue((SERVER_ROOT / ".venv" / "Scripts" / "activate.bat").exists())
        self.assertTrue((SERVER_ROOT / ".venv" / "Scripts" / "deactivate.bat").exists())

    def test_bats_use_server_venv_python_and_mariadb_3306(self):
        repo_exec = REPO_ROOT / "executaveis"
        for bat_name in ("abrir_central_csbot.bat", "start_cs2_ai_server.bat"):
            content = (repo_exec / bat_name).read_text(encoding="utf-8", errors="replace")
            self.assertIn(r"E:\CS2_AI_Server", content, f"{bat_name} must resolve SERVER_ROOT=E:\\CS2_AI_Server")
            self.assertIn(r".venv\Scripts\python.exe", content, f"{bat_name} must use .venv\\Scripts\\python.exe")

        for db_bat in ("abrir_central_csbot.bat",):
            content = (repo_exec / db_bat).read_text(encoding="utf-8", errors="replace")
            self.assertIn("3306", content, f"{db_bat} must check/wait on MariaDB port 3306")
            self.assertIn("mysqld.exe", content, f"{db_bat} must start mysqld.exe if port 3306 is down")
            self.assertIn("my.ini", content, f"{db_bat} must pass database\\my.ini to mysqld.exe")
            self.assertIn("/central", content, f"{db_bat} must open /central with Radar/Skins tabs")

    def test_all_seven_positioning_v4_and_shadow_env_vars_propagated(self):
        start_bat = (REPO_ROOT / "executaveis" / "start_cs2_ai_server.bat").read_text(encoding="utf-8", errors="replace")
        for var in REQUIRED_V4_SHADOW_ENV_VARS:
            self.assertRegex(
                start_bat,
                rf"(?im)set\s+\"?{re.escape(var)}\s*=\s*true\"?",
                f"start_cs2_ai_server.bat missing {var}=true",
            )

        ps_launchers = [
            SERVER_ROOT / "scripts" / "run_full_match.ps1",
            SERVER_ROOT / "scripts" / "run_debug_5.ps1",
            SERVER_ROOT / "scripts" / "run_debug_15.ps1",
        ]
        for ps_file in ps_launchers:
            self.assertTrue(ps_file.exists(), f"Missing launcher script: {ps_file}")
            text = ps_file.read_text(encoding="utf-8", errors="replace")
            for var in REQUIRED_V4_SHADOW_ENV_VARS:
                self.assertIn(var, text, f"{ps_file.name} missing {var}")

        start_human_debug = (REPO_ROOT / "tools" / "human_debug" / "start_human_debug.py").read_text(encoding="utf-8", errors="replace")
        for var in REQUIRED_V4_SHADOW_ENV_VARS:
            self.assertIn(var, start_human_debug, f"start_human_debug.py missing {var}")

    def test_no_forbidden_generic_cs2_process_commands(self):
        targets = [
            *(REPO_ROOT / "executaveis").glob("*.bat"),
            *(SERVER_ROOT / "executaveis").glob("*.bat"),
            *(SERVER_ROOT / "scripts").glob("*.ps1"),
            *(REPO_ROOT / "scripts").glob("*.ps1"),
            *(REPO_ROOT / "tools" / "human_debug").glob("*.py"),
        ]
        self.assertTrue(len(targets) > 0)
        for path in targets:
            text = path.read_text(encoding="utf-8", errors="replace")
            for pat in FORBIDDEN_PROCESS_PATTERNS:
                self.assertIsNone(
                    pat.search(text),
                    f"Forbidden generic CS2 process pattern {pat.pattern!r} found in {path}",
                )

    def test_protected_artifacts_sha256_unchanged(self):
        for name, paths, expected_hash in PROTECTED_ARTIFACTS:
            for p in paths:
                self.assertTrue(p.exists(), f"Protected artifact missing: {name} at {p}")
                actual_hash = _sha256(p)
                self.assertEqual(
                    actual_hash,
                    expected_hash,
                    f"Protected artifact {name} at {p} modified! expected={expected_hash}, actual={actual_hash}",
                )


if __name__ == "__main__":
    unittest.main()
