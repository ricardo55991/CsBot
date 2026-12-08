#!/usr/bin/env python3
"""
RealServerControlAdapter para a Macrofase 2B.14.
Regras inegociáveis:
- Nenhuma operação mutável fora de autorização runtime explícita.
- Nenhuma inicialização automática após construção.
- Flags V4 exclusivamente no dicionário de ambiente do processo filho (nunca em os.environ).
- Nunca tocar em DLL, configuração persistente ou processos alheios.
- Nunca reutilizar PID sem validar identidade, criação e vínculo com RunId.
"""

from __future__ import annotations

import json
import pathlib
import subprocess
from dataclasses import dataclass, field
from typing import Any, Callable, Dict, List, Optional, Sequence

from preflight_checks import (
    ClockAdapter,
    EnvironmentAdapter,
    FileSystemAdapter,
    ProcessAdapter,
    ServerControlAdapter,
    V4_FEATURE_FLAGS,
)


@dataclass
class ManagedSessionProcess:
    pid: int
    run_id: str
    campaign_id: str
    session_id: str
    attempt_id: str
    created_at_utc: str
    started_monotonic: float
    command: List[str]
    port: int
    map_id: str
    max_rounds: int
    handle: Any = None
    closed: bool = False
    aborted: bool = False
    stdout_path: Optional[pathlib.Path] = None
    stderr_path: Optional[pathlib.Path] = None
    child_env_keys: List[str] = field(default_factory=list)


class RealServerControlAdapter(ServerControlAdapter):
    """Controlador isolado de processo dedicado CS2, travado atrás de autorização runtime."""

    def __init__(
        self,
        fs: FileSystemAdapter,
        proc: ProcessAdapter,
        env: EnvironmentAdapter,
        clock: ClockAdapter,
        executable_path: pathlib.Path = pathlib.Path(r"H:\CS2_AI_Server\game\bin\win64\cs2.exe"),
        working_dir: pathlib.Path = pathlib.Path(r"H:\CS2_AI_Server\game\bin\win64"),
        timeout_seconds: float = 3600.0,
        popen_factory: Optional[Callable[..., Any]] = None,
    ) -> None:
        self.fs = fs
        self.proc = proc
        self.env = env
        self.clock = clock
        self.executable_path = executable_path
        self.working_dir = working_dir
        self.timeout_seconds = timeout_seconds
        self._popen_factory = popen_factory or subprocess.Popen
        self._managed: Optional[ManagedSessionProcess] = None
        self.command_audit_log: List[Dict[str, Any]] = []

    @staticmethod
    def validate_port(port: int) -> None:
        if not isinstance(port, int) or port < 1024 or port > 65535:
            raise ValueError(f"INVALID_PORT: {port}")

    @staticmethod
    def validate_session_meta(session_meta: Dict[str, Any]) -> None:
        for req in ("CampaignId", "SessionId", "AttemptId", "RunId", "MapId"):
            if not str(session_meta.get(req, "")).strip():
                raise ValueError(f"INVALID_SESSION_IDENTITY: campo {req} ausente")

    @staticmethod
    def build_command(
        executable_path: pathlib.Path,
        map_id: str = "de_mirage",
        port: int = 27015,
        max_rounds: int = 12,
    ) -> List[str]:
        RealServerControlAdapter.validate_port(port)
        return [
            str(executable_path),
            "-dedicated",
            "-usercon",
            "-port",
            str(port),
            "+game_type",
            "0",
            "+game_mode",
            "1",
            "+map",
            map_id,
            "+tv_enable",
            "1",
            "+tv_autorecord",
            "1",
            "+mp_autoteambalance",
            "0",
            "+mp_limitteams",
            "0",
            "+bot_quota",
            "10",
            "+bot_quota_mode",
            "normal",
            "+mp_ignore_round_win_conditions",
            "0",
            "+mp_halftime",
            "0",
            "+mp_match_end_restart",
            "0",
            "+mp_maxrounds",
            str(max_rounds),
            "+mp_warmup_end",
        ]

    def build_child_env(self, env_overrides: Dict[str, str]) -> Dict[str, str]:
        """Constrói cópia isolada do ambiente filho sem nunca mutar o ambiente global."""
        child_env = dict(self.env.snapshot())
        for flag in V4_FEATURE_FLAGS:
            child_env[flag] = "true"
        child_env.update(env_overrides)
        return child_env

    def start_dedicated(
        self,
        env_overrides: Dict[str, str],
        session_meta: Dict[str, Any],
        authorized: bool = False,
        operator_present: bool = False,
        attempt_dir: Optional[pathlib.Path] = None,
    ) -> Dict[str, Any]:
        if not authorized or not operator_present:
            raise PermissionError("RUNTIME_AUTHORIZATION_REQUIRED")

        self.validate_session_meta(session_meta)
        port = int(session_meta.get("Port", 27015))
        map_id = str(session_meta.get("MapId", "de_mirage"))
        max_rounds = int(session_meta.get("MaxRounds", 12))
        self.validate_port(port)

        if self.proc.count_processes("cs2") > 0:
            raise RuntimeError("ACTIVE_CS2_PROCESS_DETECTED")
        if not self.fs.is_file(self.executable_path):
            raise FileNotFoundError(f"EXECUTABLE_NOT_FOUND: {self.executable_path}")
        if not self.fs.is_dir(self.working_dir):
            raise FileNotFoundError(f"WORKING_DIR_NOT_FOUND: {self.working_dir}")

        cmd = self.build_command(self.executable_path, map_id=map_id, port=port, max_rounds=max_rounds)
        child_env = self.build_child_env(env_overrides)
        now_utc = self.clock.now_utc_iso()

        # Registrar comando e argumentos ANTES da execução
        audit_entry = {
            "recorded_at_utc": now_utc,
            "run_id": session_meta["RunId"],
            "command": cmd,
            "working_dir": str(self.working_dir),
            "port": port,
            "map_id": map_id,
            "max_rounds": max_rounds,
            "child_v4_flags": {k: child_env.get(k) for k in V4_FEATURE_FLAGS},
        }
        self.command_audit_log.append(audit_entry)
        if attempt_dir is not None:
            self.fs.write_text(
                attempt_dir / "server_launch_command.json",
                json.dumps(audit_entry, indent=2, ensure_ascii=False) + "\n",
            )

        stdout_p = (attempt_dir / "server_stdout.log") if attempt_dir is not None else None
        stderr_p = (attempt_dir / "server_stderr.log") if attempt_dir is not None else None

        handle = self._popen_factory(
            cmd,
            cwd=str(self.working_dir),
            env=child_env,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
        )
        pid = int(getattr(handle, "pid", 0))
        if pid <= 0:
            raise RuntimeError("INVALID_SPAWNED_PID")

        self._managed = ManagedSessionProcess(
            pid=pid,
            run_id=str(session_meta["RunId"]),
            campaign_id=str(session_meta["CampaignId"]),
            session_id=str(session_meta["SessionId"]),
            attempt_id=str(session_meta["AttemptId"]),
            created_at_utc=now_utc,
            started_monotonic=self.clock.monotonic(),
            command=cmd,
            port=port,
            map_id=map_id,
            max_rounds=max_rounds,
            handle=handle,
            stdout_path=stdout_p,
            stderr_path=stderr_p,
            child_env_keys=sorted(V4_FEATURE_FLAGS),
        )
        return {
            "pid": pid,
            "run_id": self._managed.run_id,
            "created_at_utc": now_utc,
            "command": cmd,
            "port": port,
            "map_id": map_id,
            "max_rounds": max_rounds,
            "status": "STARTED",
        }

    def _validate_owned_process(self, pid: Optional[int], run_id: Optional[str]) -> ManagedSessionProcess:
        if self._managed is None:
            raise PermissionError("NO_MANAGED_SESSION_PROCESS")
        if pid is None or pid != self._managed.pid:
            raise PermissionError("PROCESS_NOT_OWNED_BY_SESSION")
        if run_id is not None and run_id != self._managed.run_id:
            raise PermissionError("RUN_ID_MISMATCH_FOR_PROCESS")

        proc_id = self.proc.get_process_identity(pid)
        if proc_id is not None:
            if proc_id.get("run_id") != self._managed.run_id or proc_id.get("created_at_utc") != self._managed.created_at_utc:
                raise PermissionError("PID_REUSED_OR_FOREIGN_PROCESS")
        return self._managed

    def heartbeat(self, pid: Optional[int], run_id: Optional[str] = None) -> Dict[str, Any]:
        managed = self._validate_owned_process(pid, run_id)
        elapsed = self.clock.monotonic() - managed.started_monotonic
        if elapsed > self.timeout_seconds:
            return {"pid": pid, "run_id": managed.run_id, "alive": False, "timed_out": True, "elapsed_s": elapsed}
        poll_val = managed.handle.poll() if hasattr(managed.handle, "poll") else None
        alive = (poll_val is None) and (not managed.closed)
        return {"pid": pid, "run_id": managed.run_id, "alive": alive, "timed_out": False, "elapsed_s": elapsed}

    def verify_capture_growth(
        self,
        demo_path: Optional[pathlib.Path],
        demo_prev_bytes: int,
        log_paths: Sequence[pathlib.Path],
        log_prev_bytes: Dict[str, int],
        known_previous_files: Sequence[str] = (),
    ) -> Dict[str, Any]:
        """Valida criação e crescimento real de .dem e logs sem reutilizar arquivo anterior."""
        issues: List[str] = []
        demo_bytes = 0
        if demo_path is None or not self.fs.is_file(demo_path):
            issues.append("DEMO_NOT_CREATED")
        else:
            if demo_path.name in set(known_previous_files):
                issues.append("DEMO_REUSED_FROM_PREVIOUS_RUN")
            demo_bytes = self.fs.file_size(demo_path)
            if demo_bytes <= 0 or demo_bytes <= demo_prev_bytes:
                issues.append("DEMO_NOT_GROWING")

        log_bytes_now: Dict[str, int] = {}
        any_log_grew = False
        for lp in log_paths:
            if self.fs.is_file(lp):
                sz = self.fs.file_size(lp)
                log_bytes_now[lp.name] = sz
                if sz > log_prev_bytes.get(lp.name, 0):
                    any_log_grew = True
        if not any_log_grew:
            issues.append("LOGS_NOT_GROWING")

        return {
            "passed": len(issues) == 0,
            "issues": issues,
            "demo_bytes": demo_bytes,
            "log_bytes": log_bytes_now,
        }

    def stop_dedicated(
        self,
        pid: Optional[int],
        reason: str,
        run_id: Optional[str] = None,
        authorized: bool = True,
        operator_present: bool = True,
    ) -> Dict[str, Any]:
        if not authorized or not operator_present:
            raise PermissionError("RUNTIME_AUTHORIZATION_REQUIRED")

        managed = self._validate_owned_process(pid, run_id)
        if managed.closed:
            return {"pid": pid, "run_id": managed.run_id, "reason": reason, "status": "ALREADY_STOPPED_IDEMPOTENT"}

        if hasattr(managed.handle, "terminate"):
            managed.handle.terminate()
        if hasattr(managed.handle, "communicate"):
            try:
                out_b, err_b = managed.handle.communicate(timeout=10)
                if managed.stdout_path is not None and out_b is not None:
                    self.fs.write_text(managed.stdout_path, out_b.decode("utf-8", errors="replace") if isinstance(out_b, bytes) else str(out_b))
                if managed.stderr_path is not None and err_b is not None:
                    self.fs.write_text(managed.stderr_path, err_b.decode("utf-8", errors="replace") if isinstance(err_b, bytes) else str(err_b))
            except Exception:
                if hasattr(managed.handle, "kill"):
                    managed.handle.kill()

        managed.closed = True
        if "ABORT" in reason.upper():
            managed.aborted = True
        return {"pid": pid, "run_id": managed.run_id, "reason": reason, "status": "STOPPED"}
