#!/usr/bin/env python3
"""
Suíte offline SYNTHETIC (32 cenários) para o runner externo da Macrofase 2B.14.
Nenhum teste acessa H:, R:, servidor real, cs2.exe, RCON, rede ou relógio real.
"""

from __future__ import annotations

import hashlib
import json
import pathlib
import sys
import unittest
from typing import Any, Dict, List, Optional, Tuple

REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
TOOLS_DIR = REPO_ROOT / "tools/positioning_v4_2b14_playtest"
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

from playtest_runner import PlaytestRunner, RequireRuntimeAuthorization, RuntimeAuthorizationError  # noqa: E402
from preflight_checks import (  # noqa: E402
    APPROVED_R8_BACKUPS,
    APPROVED_R8_DLL_SHA256,
    ClockAdapter,
    DEFAULT_ALLOWED_PLUGINS,
    EnvironmentAdapter,
    EvidenceAdapter,
    FileSystemAdapter,
    PreflightConfig,
    ProcessAdapter,
    ServerControlAdapter,
)
from session_reporter import summarize_homologation_matrix  # noqa: E402


class FakeFileSystemAdapter(FileSystemAdapter):
    """Filesystem totalmente em memória (SYNTHETIC)."""

    def __init__(self) -> None:
        self.files: Dict[str, bytes] = {}
        self.dirs: set[str] = set()
        self.sha_overrides: Dict[str, str] = {}
        self.free_bytes: int = 20 * 1024 * 1024 * 1024
        self.unwritable_dirs: set[str] = set()

    @staticmethod
    def _norm(p: str | pathlib.Path) -> str:
        return pathlib.PurePosixPath(str(p).replace("\\", "/")).as_posix().rstrip("/") or "/"

    def add_dir(self, p: str | pathlib.Path) -> None:
        cur = self._norm(p)
        self.dirs.add(cur)
        parts = cur.split("/")
        for i in range(1, len(parts)):
            parent = "/".join(parts[:i])
            if parent:
                self.dirs.add(parent)

    def add_file(self, p: str | pathlib.Path, content: str | bytes = b"synthetic", sha_override: Optional[str] = None) -> None:
        np = self._norm(p)
        raw = content.encode("utf-8") if isinstance(content, str) else content
        self.files[np] = raw
        if sha_override is not None:
            self.sha_overrides[np] = sha_override
        parent = "/".join(np.split("/")[:-1])
        if parent:
            self.add_dir(parent)

    def remove_file(self, p: str | pathlib.Path) -> None:
        np = self._norm(p)
        self.files.pop(np, None)
        self.sha_overrides.pop(np, None)

    def exists(self, path: str | pathlib.Path) -> bool:
        np = self._norm(path)
        return np in self.files or np in self.dirs

    def is_file(self, path: str | pathlib.Path) -> bool:
        return self._norm(path) in self.files

    def is_dir(self, path: str | pathlib.Path) -> bool:
        return self._norm(path) in self.dirs

    def list_dir(self, path: str | pathlib.Path) -> List[str]:
        np = self._norm(path)
        prefix = np + "/"
        names = set()
        for k in list(self.files.keys()) + list(self.dirs):
            if k.startswith(prefix):
                rem = k[len(prefix):]
                if rem:
                    names.add(rem.split("/")[0])
        return sorted(names)

    def list_subdirs(self, path: str | pathlib.Path) -> List[str]:
        np = self._norm(path)
        prefix = np + "/"
        names = set()
        for k in self.dirs:
            if k.startswith(prefix):
                rem = k[len(prefix):]
                if rem and "/" not in rem:
                    names.add(rem)
        return sorted(names)

    def read_text(self, path: str | pathlib.Path) -> str:
        return self.files[self._norm(path)].decode("utf-8")

    def write_text(self, path: str | pathlib.Path, content: str) -> None:
        self.add_file(path, content)

    def mkdir(self, path: str | pathlib.Path) -> None:
        self.add_dir(path)

    def copy_file(self, src: str | pathlib.Path, dst: str | pathlib.Path) -> None:
        src_n = self._norm(src)
        self.add_file(dst, self.files[src_n])

    def file_size(self, path: str | pathlib.Path) -> int:
        return len(self.files[self._norm(path)])

    def sha256(self, path: str | pathlib.Path) -> str:
        np = self._norm(path)
        if np in self.sha_overrides:
            return self.sha_overrides[np]
        return hashlib.sha256(self.files[np]).hexdigest()

    def free_space_bytes(self, path: str | pathlib.Path) -> int:
        return self.free_bytes

    def is_writable_dir(self, path: str | pathlib.Path) -> bool:
        return self._norm(path) not in self.unwritable_dirs


class FakeProcessAdapter(ProcessAdapter):
    def __init__(self, cs2_count: int = 0) -> None:
        self.cs2_count = cs2_count

    def count_processes(self, name: str) -> int:
        return self.cs2_count if name == "cs2" else 0


class FakeEnvironmentAdapter(EnvironmentAdapter):
    def __init__(self, values: Optional[Dict[str, str]] = None) -> None:
        self.values: Dict[str, str] = dict(values or {})

    def get(self, key: str, default: Optional[str] = None) -> Optional[str]:
        return self.values.get(key, default)


class FakeServerControlAdapter(ServerControlAdapter):
    def __init__(self) -> None:
        self.started_calls: List[Tuple[Dict[str, str], Dict[str, Any]]] = []
        self.stopped_calls: List[Tuple[Optional[int], str]] = []
        self.alive: bool = True

    def start_dedicated(self, env_overrides: Dict[str, str], session_meta: Dict[str, Any]) -> Dict[str, Any]:
        self.started_calls.append((dict(env_overrides), dict(session_meta)))
        return {"pid": 4242, "status": "STARTED_FAKE"}

    def stop_dedicated(self, pid: Optional[int], reason: str) -> Dict[str, Any]:
        self.stopped_calls.append((pid, reason))
        self.alive = False
        return {"pid": pid, "reason": reason, "status": "STOPPED_FAKE"}

    def heartbeat(self, pid: Optional[int]) -> Dict[str, Any]:
        return {"pid": pid, "alive": self.alive}


class FakeClockAdapter(ClockAdapter):
    def __init__(self) -> None:
        self._tick = 0

    def now_utc_iso(self) -> str:
        self._tick += 1
        return f"2026-12-06T00:00:{self._tick:02d}+00:00"

    def monotonic(self) -> float:
        return float(1000 + self._tick)


def build_synthetic_harness(
    campaign: str = "2B14_SYNTH_CAMP",
    session: str = "S00_PILOT",
    attempt: str = "A01",
) -> Tuple[PlaytestRunner, PreflightConfig, FakeFileSystemAdapter, FakeProcessAdapter, FakeEnvironmentAdapter, FakeServerControlAdapter, FakeClockAdapter]:
    fs = FakeFileSystemAdapter()
    ws = pathlib.Path("/fake_ws")
    srv = pathlib.Path("/fake_srv")

    cfg = PreflightConfig(
        workspace_root=ws,
        repo_dll_path=ws / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll",
        server_dll_path=srv / "plugins/CsBotManager/CsBotManager.dll",
        plugins_dir=srv / "plugins",
        server_cfg_dir=srv / "cfg",
        server_logs_dir=srv / "plugins/CsBotManager/logs",
        navmesh_path=srv / "plugins/CsBotManager/MapProfiles/de_mirage_nav_graph.json",
        repo_map_profile_path=ws / "src/CsBotManager/MapProfiles/de_mirage.json",
        server_map_profile_path=srv / "plugins/CsBotManager/MapProfiles/de_mirage.json",
        onnx_paths=(
            srv / "plugins/CsBotManager/models/positioning/v2.onnx",
            srv / "plugins/CsBotManager/models/positioning/v3_tr.onnx",
        ),
        rollback_doc_path=ws / "training_runs/positioning_v4_2b14_human_playtest/rollback_procedure.md",
        evidence_attempt_dir=ws / f"training_runs/positioning_v4_2b14_human_playtest/sessions/{campaign}/{session}/{attempt}",
    )

    fs.add_file(cfg.repo_dll_path, b"dll", sha_override=APPROVED_R8_DLL_SHA256)
    fs.add_file(cfg.server_dll_path, b"dll", sha_override=APPROVED_R8_DLL_SHA256)
    for rel, sha in APPROVED_R8_BACKUPS.items():
        fs.add_file(ws / rel, b"bak", sha_override=sha)
    for plg in DEFAULT_ALLOWED_PLUGINS:
        fs.add_dir(cfg.plugins_dir / plg)
    fs.add_file(cfg.navmesh_path, b"nav")
    fs.add_file(cfg.repo_map_profile_path, b"mp")
    fs.add_file(cfg.server_map_profile_path, b"mp")
    for op in cfg.onnx_paths:
        fs.add_file(op, b"onnx")
    fs.add_file(cfg.rollback_doc_path, "# Rollback SYNTHETIC")
    fs.add_file(cfg.server_cfg_dir / "server.cfg", "tv_enable 1\ntv_autorecord 1\n")
    fs.add_dir(cfg.server_logs_dir)
    fs.add_dir(ws / "training_runs/positioning_v4_2b14_human_playtest/sessions")

    proc = FakeProcessAdapter(cs2_count=0)
    env = FakeEnvironmentAdapter({})
    server = FakeServerControlAdapter()
    clock = FakeClockAdapter()
    runner = PlaytestRunner(
        cfg=cfg,
        fs=fs,
        proc=proc,
        env=env,
        server=server,
        evidence=EvidenceAdapter(fs),
        clock=clock,
        data_nature="SYNTHETIC",
    )
    return runner, cfg, fs, proc, env, server, clock


class TestPlaytestRunnerOfflineSynthetic(unittest.TestCase):
    """32 cenários offline SYNTHETIC."""

    def test_01_preflight_green(self) -> None:
        runner, _, _, _, _, _, _ = build_synthetic_harness()
        code, res = runner.preflight(operator_present=True)
        self.assertEqual(code, 0)
        self.assertEqual(res["verdict"], "HUMAN_PLAYTEST_PREFLIGHT_APPROVED")
        self.assertEqual(res["demo_capture_classification"], "DEMO_CAPTURE_CONFIGURED")
        self.assertEqual(res["log_capture_classification"], "LOG_CAPTURE_CONFIGURED")

    def test_02_preflight_fails_when_cs2_active(self) -> None:
        runner, _, _, proc, _, server, _ = build_synthetic_harness()
        proc.cs2_count = 1
        code, res = runner.preflight(operator_present=True)
        self.assertNotEqual(code, 0)
        self.assertEqual(res["verdict"], "PREFLIGHT_BLOCKED_ACTIVE_PROCESS")
        self.assertEqual(len(server.stopped_calls), 0)

    def test_03_preflight_fails_on_dll_divergent(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        fs.add_file(cfg.server_dll_path, b"bad_dll", sha_override="0" * 64)
        code, res = runner.preflight(operator_present=True)
        self.assertNotEqual(code, 0)
        self.assertIn("DLL_HASH_MISMATCH_OR_MISSING", res["blocking_reasons"])

    def test_04_preflight_fails_on_missing_backup(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        first_bak = next(iter(APPROVED_R8_BACKUPS.keys()))
        fs.remove_file(cfg.workspace_root / first_bak)
        code, res = runner.preflight(operator_present=True)
        self.assertNotEqual(code, 0)
        self.assertIn("BACKUP_MISSING_OR_DIVERGENT", res["blocking_reasons"])

    def test_05_preflight_fails_on_temporary_plugin(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        fs.add_dir(cfg.plugins_dir / "CsBotManager_temp")
        code, res = runner.preflight(operator_present=True)
        self.assertNotEqual(code, 0)
        self.assertIn("TEMPORARY_OR_DUPLICATE_PLUGIN", res["blocking_reasons"])

    def test_06_preflight_fails_on_persistent_flags_on(self) -> None:
        runner, _, _, _, env, _, _ = build_synthetic_harness()
        env.values["CSBOT_POSITIONING_V4_ENABLED"] = "true"
        code, res = runner.preflight(operator_present=True)
        self.assertNotEqual(code, 0)
        self.assertIn("PERSISTENT_V4_FLAGS_ON", res["blocking_reasons"])

    def test_07_preflight_fails_on_attempt_dir_occupied(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        fs.add_file(cfg.evidence_attempt_dir / "old.json", "{}")
        code, res = runner.preflight(operator_present=True)
        self.assertNotEqual(code, 0)
        self.assertIn("ATTEMPT_DIR_OCCUPIED_OR_NOT_WRITABLE", res["blocking_reasons"])

    def test_08_preflight_fails_when_demo_unavailable(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        fs.add_file(cfg.server_cfg_dir / "server.cfg", "hostname test\n")
        code, res = runner.preflight(operator_present=True)
        self.assertNotEqual(code, 0)
        self.assertEqual(res["demo_capture_classification"], "DEMO_CAPTURE_NOT_PROVEN")

    def test_09_preflight_fails_when_logs_unavailable(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        fs.unwritable_dirs.add(fs._norm(cfg.server_logs_dir))
        code, res = runner.preflight(operator_present=True)
        self.assertNotEqual(code, 0)
        self.assertEqual(res["log_capture_classification"], "LOG_CAPTURE_NOT_PROVEN")

    def test_10_preflight_fails_on_insufficient_disk(self) -> None:
        runner, _, fs, _, _, _, _ = build_synthetic_harness()
        fs.free_bytes = 1024
        code, res = runner.preflight(operator_present=True)
        self.assertNotEqual(code, 0)
        self.assertIn("INSUFFICIENT_DISK_SPACE", res["blocking_reasons"])

    def test_11_preflight_fails_when_operator_absent(self) -> None:
        runner, _, _, _, _, _, _ = build_synthetic_harness()
        code, res = runner.preflight(operator_present=False)
        self.assertNotEqual(code, 0)
        self.assertIn("OPERATOR_NOT_PRESENT", res["blocking_reasons"])

    def test_12_preflight_fails_on_missing_navmesh(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        fs.remove_file(cfg.navmesh_path)
        code, res = runner.preflight(operator_present=True)
        self.assertNotEqual(code, 0)
        self.assertIn("NAVMESH_MISSING", res["blocking_reasons"])

    def test_13_preflight_fails_on_missing_map_profile(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        fs.remove_file(cfg.repo_map_profile_path)
        code, res = runner.preflight(operator_present=True)
        self.assertNotEqual(code, 0)
        self.assertIn("MAP_PROFILE_MISSING", res["blocking_reasons"])

    def test_14_preflight_fails_on_missing_onnx(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        fs.remove_file(cfg.onnx_paths[0])
        code, res = runner.preflight(operator_present=True)
        self.assertNotEqual(code, 0)
        self.assertIn("ONNX_MISSING", res["blocking_reasons"])

    def test_15_preflight_fails_on_missing_rollback_doc(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        fs.remove_file(cfg.rollback_doc_path)
        code, res = runner.preflight(operator_present=True)
        self.assertNotEqual(code, 0)
        self.assertIn("ROLLBACK_PROCEDURE_MISSING", res["blocking_reasons"])

    def test_16_start_without_runtime_authorization_rejected(self) -> None:
        runner, cfg, fs, _, _, server, _ = build_synthetic_harness()
        code, res = runner.start_session("C1", "S00", "A01", human_runtime_authorization=False, operator_present=True)
        self.assertNotEqual(code, 0)
        self.assertEqual(res["status"], "RUNTIME_AUTHORIZATION_REQUIRED")
        self.assertEqual(len(server.started_calls), 0)
        self.assertFalse(fs.exists(cfg.evidence_attempt_dir))

    def test_17_require_runtime_authorization_missing_fields(self) -> None:
        with self.assertRaises(RuntimeAuthorizationError):
            RequireRuntimeAuthorization(True, True, "", "S00", "A01")

    def test_18_start_authorized_only_in_fake(self) -> None:
        runner, cfg, fs, _, _, server, _ = build_synthetic_harness()
        code, res = runner.start_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", human_runtime_authorization=True, operator_present=True)
        self.assertEqual(code, 0)
        self.assertEqual(len(server.started_calls), 1)
        self.assertTrue(fs.is_file(cfg.evidence_attempt_dir / "session_manifest.json"))
        self.assertEqual(res["Result"], "RUNNING")

    def test_19_monitor_detects_heartbeat_loss_and_aborts(self) -> None:
        runner, _, _, _, _, server, _ = build_synthetic_harness()
        runner.start_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", True, True)
        server.alive = False
        code, res = runner.monitor_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", True, True)
        self.assertNotEqual(code, 0)
        self.assertEqual(res["trigger"], "HEARTBEAT_LOST")

    def test_20_monitor_detects_disk_full_and_aborts(self) -> None:
        runner, _, fs, _, _, _, _ = build_synthetic_harness()
        runner.start_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", True, True)
        fs.free_bytes = 512
        code, res = runner.monitor_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", True, True)
        self.assertNotEqual(code, 0)
        self.assertEqual(res["trigger"], "DISK_FULL_BELOW_THRESHOLD")

    def test_21_monitor_detects_identity_loss_and_aborts(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        runner.start_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", True, True)
        manifest = json.loads(fs.read_text(cfg.evidence_attempt_dir / "session_manifest.json"))
        manifest["RunId"] = ""
        fs.write_text(cfg.evidence_attempt_dir / "session_manifest.json", json.dumps(manifest))
        code, res = runner.monitor_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", True, True)
        self.assertNotEqual(code, 0)
        self.assertEqual(res["trigger"], "SESSION_IDENTITY_LOST")

    def test_22_abort_is_idempotent(self) -> None:
        runner, _, _, _, _, server, _ = build_synthetic_harness()
        runner.start_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", True, True)
        c1, r1 = runner.abort_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", "OPERATOR_ABORT", True, True)
        c2, r2 = runner.abort_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", "SECOND_CALL", True, True)
        self.assertEqual(c1, 0)
        self.assertEqual(c2, 0)
        self.assertEqual(r1["status"], "ABORTED")
        self.assertEqual(r2["status"], "ABORTED_IDEMPOTENT")
        self.assertEqual(len(server.stopped_calls), 1)

    def test_23_close_preserves_evidence(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        runner.start_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", True, True)
        src_log = cfg.server_logs_dir / "positioning_v4_full_route_events.jsonl"
        fs.add_file(src_log, '{"event":"synthetic"}\n')
        code, res = runner.close_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", True, True, raw_sources=[src_log])
        self.assertEqual(code, 0)
        self.assertEqual(len(res["preserved"]), 1)
        self.assertTrue(fs.is_file(cfg.evidence_attempt_dir / "raw/positioning_v4_full_route_events.jsonl"))

    def test_24_cleanup_fails_when_flags_not_restored_off(self) -> None:
        runner, _, _, _, env, _, _ = build_synthetic_harness()
        env.values["CSBOT_POSITIONING_V4_TR_TWO_BOT_ENABLED"] = "true"
        code, res = runner.verify_cleanup(write_to_attempt_dir=False)
        self.assertNotEqual(code, 0)
        self.assertIn("V4_FLAGS_NOT_RESTORED_OFF", res["issues"])

    def test_25_cleanup_fails_when_dll_divergent(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        fs.add_file(cfg.server_dll_path, b"corrupted", sha_override="f" * 64)
        code, res = runner.verify_cleanup(write_to_attempt_dir=False)
        self.assertNotEqual(code, 0)
        self.assertIn("DLL_HASH_DIVERGENT_POST_SESSION", res["issues"])

    def test_26_cleanup_fails_when_extra_plugin_present(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        fs.add_dir(cfg.plugins_dir / "RoguePlugin")
        code, res = runner.verify_cleanup(write_to_attempt_dir=False)
        self.assertNotEqual(code, 0)
        self.assertIn("EXTRA_PLUGIN_DETECTED_POST_SESSION", res["issues"])

    def test_27_report_records_missing_fields_honestly(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        fs.write_text(cfg.evidence_attempt_dir / "session_manifest.json", json.dumps({"CampaignId": "C1", "SessionId": "S00"}))
        code, rep = runner.report_session()
        self.assertEqual(code, 0)
        self.assertIn("AttemptId", rep["missing_fields"])
        self.assertIn("RunId", rep["missing_fields"])

    def test_28_not_observed_preserved_not_converted_to_approved(self) -> None:
        summary = summarize_homologation_matrix({"Movimento": {"spawn": "APPROVED", "palace": "NOT_OBSERVED"}})
        self.assertEqual(summary["Movimento"]["not_observed"], 1)
        self.assertEqual(summary["Movimento"]["observed_support"], 1)
        self.assertEqual(summary["Movimento"]["formula"], "1/1")

    def test_29_zero_support_reported_as_na(self) -> None:
        summary = summarize_homologation_matrix({"Mira": {"pre_aim": "NOT_OBSERVED", "recoil": "NOT_OBSERVED"}})
        self.assertEqual(summary["Mira"]["observed_support"], 0)
        self.assertEqual(summary["Mira"]["acceptance_rate"], "N/A")

    def test_30_new_attempt_generates_new_run_id_and_zero_overwrite(self) -> None:
        r1, _, _, _, _, _, _ = build_synthetic_harness(attempt="A01")
        r2, _, _, _, _, _, _ = build_synthetic_harness(attempt="A02")
        _, m1 = r1.start_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", True, True)
        _, m2 = r2.start_session("2B14_SYNTH_CAMP", "S00_PILOT", "A02", True, True)
        self.assertNotEqual(m1["AttemptId"], m2["AttemptId"])
        self.assertNotEqual(m1["RunId"], m2["RunId"])

    def test_31_report_uses_relative_paths_and_recomputes_hashes_and_bytes(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        runner.start_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", True, True)
        code, rep = runner.report_session()
        self.assertEqual(code, 0)
        self.assertGreater(len(rep["artifacts"]), 0)
        for art in rep["artifacts"]:
            self.assertFalse(art["path"].startswith("/"))
            self.assertEqual(len(art["sha256"]), 64)
            self.assertGreater(art["bytes"], 0)

    def test_32_zero_real_server_action_on_default_adapter(self) -> None:
        from preflight_checks import ServerControlAdapter as RealGuard

        guard = RealGuard()
        with self.assertRaises(RuntimeError):
            guard.start_dedicated({}, {})


class FakePopenHandle:
    def __init__(self, pid: int = 7777, stdout_bytes: bytes = b"server out\n", stderr_bytes: bytes = b"") -> None:
        self.pid = pid
        self._stdout = stdout_bytes
        self._stderr = stderr_bytes
        self.terminated = False
        self.killed = False

    def poll(self) -> Optional[int]:
        return 0 if (self.terminated or self.killed) else None

    def terminate(self) -> None:
        self.terminated = True

    def kill(self) -> None:
        self.killed = True

    def communicate(self, timeout: float = 10.0) -> Tuple[bytes, bytes]:
        return self._stdout, self._stderr


class FakeProcessWithIdentity(FakeProcessAdapter):
    def __init__(self, cs2_count: int = 0, identities: Optional[Dict[int, Dict[str, Any]]] = None) -> None:
        super().__init__(cs2_count=cs2_count)
        self.identities: Dict[int, Dict[str, Any]] = dict(identities or {})

    def get_process_identity(self, pid: int) -> Optional[Dict[str, Any]]:
        return self.identities.get(pid)


class TestRealServerControlAdapterAnd16Checks(unittest.TestCase):
    """22 cenários SYNTHETIC para contrato 16/16 e RealServerControlAdapter."""

    def _build_adapter(self, cs2_count: int = 0, timeout_seconds: float = 60.0):
        from server_control import RealServerControlAdapter

        fs = FakeFileSystemAdapter()
        exe = pathlib.Path("/fake_srv/bin/win64/cs2.exe")
        cwd = pathlib.Path("/fake_srv/bin/win64")
        fs.add_file(exe, b"fake_exe")
        fs.add_dir(cwd)
        proc = FakeProcessWithIdentity(cs2_count=cs2_count)
        env = FakeEnvironmentAdapter({"PATH": "/usr/bin"})
        clock = FakeClockAdapter()
        spawned: List[Dict[str, Any]] = []

        def fake_popen(cmd, cwd=None, env=None, stdout=None, stderr=None):
            h = FakePopenHandle(pid=8888)
            spawned.append({"cmd": cmd, "cwd": cwd, "env": dict(env or {}), "handle": h})
            return h

        adapter = RealServerControlAdapter(
            fs=fs, proc=proc, env=env, clock=clock,
            executable_path=exe, working_dir=cwd,
            timeout_seconds=timeout_seconds, popen_factory=fake_popen,
        )
        return adapter, fs, proc, env, clock, spawned

    def _valid_meta(self, port: int = 27015) -> Dict[str, Any]:
        return {
            "CampaignId": "2B14_V4_MIRAGE_2BOT_HUMAN_V1",
            "SessionId": "S00_PILOT",
            "AttemptId": "A01",
            "RunId": "RUN_001",
            "MapId": "de_mirage",
            "MaxRounds": 12,
            "Port": port,
        }

    def test_33_preflight_16_of_16_matrix_and_readonly_operator_flag(self) -> None:
        runner, _, _, _, _, _, _ = build_synthetic_harness()
        code, res = runner.preflight(operator_present=False, preparation_readonly=True)
        self.assertEqual(code, 0)
        self.assertEqual(res["total_checks"], 16)
        self.assertEqual(res["passed_checks"], 16)
        self.assertTrue(res["operator_contract_ready"])
        self.assertFalse(res["operator_runtime_present"])
        self.assertFalse(res["pilot_runtime_authorized"])

    def test_34_preflight_check_10_previous_config_snapshot_fails_when_cfg_missing(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        fs.remove_file(cfg.server_cfg_dir / "server.cfg")
        code, res = runner.preflight(operator_present=True)
        self.assertNotEqual(code, 0)
        self.assertIn("PREVIOUS_CONFIG_SNAPSHOT_NOT_PRESERVABLE", res["blocking_reasons"])

    def test_35_adapter_rejects_missing_authorization(self) -> None:
        adapter, _, _, _, _, spawned = self._build_adapter()
        with self.assertRaises(PermissionError):
            adapter.start_dedicated({}, self._valid_meta(), authorized=False, operator_present=True)
        self.assertEqual(len(spawned), 0)

    def test_36_adapter_rejects_missing_operator(self) -> None:
        adapter, _, _, _, _, spawned = self._build_adapter()
        with self.assertRaises(PermissionError):
            adapter.start_dedicated({}, self._valid_meta(), authorized=True, operator_present=False)
        self.assertEqual(len(spawned), 0)

    def test_37_adapter_rejects_invalid_identity(self) -> None:
        adapter, _, _, _, _, _ = self._build_adapter()
        bad = self._valid_meta()
        bad["RunId"] = ""
        with self.assertRaises(ValueError):
            adapter.start_dedicated({}, bad, authorized=True, operator_present=True)

    def test_38_adapter_rejects_invalid_port(self) -> None:
        adapter, _, _, _, _, _ = self._build_adapter()
        with self.assertRaises(ValueError):
            adapter.start_dedicated({}, self._valid_meta(port=80), authorized=True, operator_present=True)

    def test_39_adapter_rejects_active_cs2_process(self) -> None:
        adapter, _, _, _, _, spawned = self._build_adapter(cs2_count=1)
        with self.assertRaises(RuntimeError):
            adapter.start_dedicated({}, self._valid_meta(), authorized=True, operator_present=True)
        self.assertEqual(len(spawned), 0)

    def test_40_adapter_never_terminates_foreign_process(self) -> None:
        adapter, _, _, _, _, _ = self._build_adapter()
        with self.assertRaises(PermissionError):
            adapter.stop_dedicated(9999, reason="TEST")

    def test_41_child_env_has_flags_on_and_global_env_remains_off(self) -> None:
        adapter, _, _, env, _, spawned = self._build_adapter()
        adapter.start_dedicated({}, self._valid_meta(), authorized=True, operator_present=True)
        child_env = spawned[0]["env"]
        self.assertEqual(child_env["CSBOT_POSITIONING_V4_ENABLED"], "true")
        self.assertEqual(child_env["CSBOT_POSITIONING_V4_FULL_ROUTE_ENABLED"], "true")
        self.assertEqual(child_env["CSBOT_POSITIONING_V4_TR_TWO_BOT_ENABLED"], "true")
        self.assertIsNone(env.get("CSBOT_POSITIONING_V4_ENABLED"))

    def test_42_cstv_arguments_and_map_port_maxrounds_correct(self) -> None:
        adapter, _, _, _, _, spawned = self._build_adapter()
        adapter.start_dedicated({}, self._valid_meta(port=27015), authorized=True, operator_present=True)
        cmd = spawned[0]["cmd"]
        self.assertIn("+map", cmd)
        self.assertIn("de_mirage", cmd)
        self.assertIn("-port", cmd)
        self.assertIn("27015", cmd)
        self.assertIn("+tv_enable", cmd)
        self.assertIn("+tv_autorecord", cmd)
        self.assertIn("+mp_maxrounds", cmd)
        self.assertIn("12", cmd)

    def test_43_capture_fails_when_demo_not_created(self) -> None:
        adapter, fs, _, _, _, _ = self._build_adapter()
        log_p = pathlib.Path("/fake_srv/logs/v4.jsonl")
        fs.add_file(log_p, b"line1\n")
        res = adapter.verify_capture_growth(pathlib.Path("/fake_srv/demo.dem"), 0, [log_p], {})
        self.assertFalse(res["passed"])
        self.assertIn("DEMO_NOT_CREATED", res["issues"])

    def test_44_capture_fails_when_demo_not_growing(self) -> None:
        adapter, fs, _, _, _, _ = self._build_adapter()
        demo_p = pathlib.Path("/fake_srv/demo.dem")
        log_p = pathlib.Path("/fake_srv/logs/v4.jsonl")
        fs.add_file(demo_p, b"1234")
        fs.add_file(log_p, b"line1\n")
        res = adapter.verify_capture_growth(demo_p, 4, [log_p], {})
        self.assertFalse(res["passed"])
        self.assertIn("DEMO_NOT_GROWING", res["issues"])

    def test_45_capture_fails_when_logs_not_growing(self) -> None:
        adapter, fs, _, _, _, _ = self._build_adapter()
        demo_p = pathlib.Path("/fake_srv/demo.dem")
        log_p = pathlib.Path("/fake_srv/logs/v4.jsonl")
        fs.add_file(demo_p, b"12345678")
        fs.add_file(log_p, b"line1\n")
        res = adapter.verify_capture_growth(demo_p, 4, [log_p], {"v4.jsonl": 6})
        self.assertFalse(res["passed"])
        self.assertIn("LOGS_NOT_GROWING", res["issues"])

    def test_46_heartbeat_detects_operational_timeout(self) -> None:
        adapter, _, _, _, clock, _ = self._build_adapter(timeout_seconds=1.0)
        info = adapter.start_dedicated({}, self._valid_meta(), authorized=True, operator_present=True)
        clock._tick += 10
        hb = adapter.heartbeat(info["pid"], run_id="RUN_001")
        self.assertFalse(hb["alive"])
        self.assertTrue(hb["timed_out"])

    def test_47_stop_and_abort_idempotent_preserve_stdout_stderr(self) -> None:
        adapter, fs, _, _, _, _ = self._build_adapter()
        att = pathlib.Path("/fake_ws/att")
        info = adapter.start_dedicated({}, self._valid_meta(), authorized=True, operator_present=True, attempt_dir=att)
        r1 = adapter.stop_dedicated(info["pid"], reason="OPERATOR_ABORT", run_id="RUN_001")
        r2 = adapter.stop_dedicated(info["pid"], reason="OPERATOR_ABORT", run_id="RUN_001")
        self.assertEqual(r1["status"], "STOPPED")
        self.assertEqual(r2["status"], "ALREADY_STOPPED_IDEMPOTENT")
        self.assertTrue(fs.is_file(att / "server_stdout.log"))

    def test_48_close_session_is_idempotent(self) -> None:
        runner, _, _, _, _, _, _ = build_synthetic_harness()
        runner.start_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", True, True)
        c1, r1 = runner.close_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", True, True)
        c2, r2 = runner.close_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", True, True)
        self.assertEqual(c1, 0)
        self.assertEqual(c2, 0)
        self.assertEqual(r1["status"], "CLOSED_PENDING_CLEANUP_VERIFICATION")
        self.assertEqual(r2["status"], "CLOSED_IDEMPOTENT")

    def test_49_adapter_rejects_reused_pid(self) -> None:
        adapter, _, proc, _, _, _ = self._build_adapter()
        info = adapter.start_dedicated({}, self._valid_meta(), authorized=True, operator_present=True)
        proc.identities[info["pid"]] = {"run_id": "OTHER_RUN", "created_at_utc": "1999-01-01T00:00:00Z"}
        with self.assertRaises(PermissionError):
            adapter.stop_dedicated(info["pid"], reason="CLOSE", run_id="RUN_001")

    def test_50_adapter_rejects_wrong_run_id_for_pid(self) -> None:
        adapter, _, _, _, _, _ = self._build_adapter()
        info = adapter.start_dedicated({}, self._valid_meta(), authorized=True, operator_present=True)
        with self.assertRaises(PermissionError):
            adapter.stop_dedicated(info["pid"], reason="CLOSE", run_id="WRONG_RUN")

    def test_51_partial_cleanup_detected_when_cs2_still_active(self) -> None:
        runner, _, _, proc, _, _, _ = build_synthetic_harness()
        proc.cs2_count = 1
        code, res = runner.verify_cleanup(write_to_attempt_dir=False)
        self.assertNotEqual(code, 0)
        self.assertIn("CS2_STILL_ACTIVE", res["issues"])

    def test_52_abort_preserves_evidence_before_stop(self) -> None:
        runner, cfg, fs, _, _, _, _ = build_synthetic_harness()
        runner.start_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", True, True)
        src = cfg.server_logs_dir / "v4_events.jsonl"
        fs.add_file(src, b'{"e":1}\n')
        code, res = runner.abort_session("2B14_SYNTH_CAMP", "S00_PILOT", "A01", "TEST_ABORT", True, True, raw_sources=[src])
        self.assertEqual(code, 0)
        self.assertEqual(len(res["preserved"]), 1)
        self.assertTrue(fs.is_file(cfg.evidence_attempt_dir / "raw/v4_events.jsonl"))

    def test_53_capture_rejects_reused_demo_from_previous_run(self) -> None:
        adapter, fs, _, _, _, _ = self._build_adapter()
        demo_p = pathlib.Path("/fake_srv/old_demo.dem")
        log_p = pathlib.Path("/fake_srv/logs/v4.jsonl")
        fs.add_file(demo_p, b"123456")
        fs.add_file(log_p, b"log123")
        res = adapter.verify_capture_growth(demo_p, 0, [log_p], {}, known_previous_files=["old_demo.dem"])
        self.assertFalse(res["passed"])
        self.assertIn("DEMO_REUSED_FROM_PREVIOUS_RUN", res["issues"])

    def test_54_cli_parser_accepts_exact_future_pilot_command(self) -> None:
        from playtest_runner import build_parser

        args = build_parser().parse_args([
            "start-session",
            "--campaign", "2B14_V4_MIRAGE_2BOT_HUMAN_V1",
            "--session", "S00_PILOT",
            "--attempt", "A01",
            "--operator-present",
            "--human-runtime-authorization",
            "--map", "de_mirage",
            "--max-rounds", "12",
            "--port", "27015",
        ])
        self.assertEqual(args.mode, "start-session")
        self.assertEqual(args.map_id, "de_mirage")
        self.assertEqual(args.max_rounds, 12)
        self.assertEqual(args.port, 27015)
        self.assertTrue(args.operator_present)
        self.assertTrue(args.human_runtime_authorization)


if __name__ == "__main__":
    unittest.main(verbosity=2)
