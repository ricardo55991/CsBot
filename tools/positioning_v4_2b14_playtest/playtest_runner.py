#!/usr/bin/env python3
"""
Runner externo de homologação humana da Macrofase 2B.14 (sem mudança na DLL R8).

Modos:
  preflight | start-session | monitor-session | abort-session |
  close-session | verify-cleanup | report-session

Toda operação mutável passa por RequireRuntimeAuthorization().
"""

from __future__ import annotations

import argparse
import json
import pathlib
import sys
from typing import Any, Dict, List, Optional, Sequence, Tuple

SCRIPT_DIR = pathlib.Path(__file__).resolve().parent
if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

from preflight_checks import (  # noqa: E402
    APPROVED_R8_DLL_SHA256,
    ClockAdapter,
    EnvironmentAdapter,
    EvidenceAdapter,
    FileSystemAdapter,
    PreflightConfig,
    ProcessAdapter,
    ServerControlAdapter,
    V4_FEATURE_FLAGS,
    default_real_preflight_config,
    run_preflight_checks,
    verify_post_session_cleanup,
)
from server_control import RealServerControlAdapter  # noqa: E402
from session_reporter import build_session_report  # noqa: E402

MUTABLE_MODES = ("start-session", "monitor-session", "abort-session", "close-session")


class RuntimeAuthorizationError(PermissionError):
    """Lançada quando uma operação mutável é chamada sem autorização humana completa."""


def RequireRuntimeAuthorization(
    human_runtime_authorization: bool,
    operator_present: bool,
    campaign: Optional[str],
    session: Optional[str],
    attempt: Optional[str],
) -> None:
    missing: List[str] = []
    if not human_runtime_authorization:
        missing.append("--human-runtime-authorization")
    if not operator_present:
        missing.append("--operator-present")
    if not (campaign and campaign.strip()):
        missing.append("--campaign")
    if not (session and session.strip()):
        missing.append("--session")
    if not (attempt and attempt.strip()):
        missing.append("--attempt")
    if missing:
        raise RuntimeAuthorizationError(
            f"RUNTIME_AUTHORIZATION_REQUIRED: faltam {', '.join(missing)}"
        )


class PlaytestRunner:
    def __init__(
        self,
        cfg: PreflightConfig,
        fs: FileSystemAdapter,
        proc: ProcessAdapter,
        env: EnvironmentAdapter,
        server: ServerControlAdapter,
        evidence: EvidenceAdapter,
        clock: ClockAdapter,
        data_nature: str = "REAL",
    ) -> None:
        self.cfg = cfg
        self.fs = fs
        self.proc = proc
        self.env = env
        self.server = server
        self.evidence = evidence
        self.clock = clock
        self.data_nature = data_nature

    def preflight(
        self,
        operator_present: bool,
        output_path: Optional[pathlib.Path] = None,
        matrix_output_path: Optional[pathlib.Path] = None,
        preparation_readonly: bool = False,
    ) -> Tuple[int, Dict[str, Any]]:
        result = run_preflight_checks(
            cfg=self.cfg,
            fs=self.fs,
            proc=self.proc,
            env=self.env,
            clock=self.clock,
            operator_present=operator_present,
            data_nature=self.data_nature,
            preparation_readonly=preparation_readonly,
        )
        if output_path is not None:
            self.fs.write_text(output_path, json.dumps(result, indent=2, ensure_ascii=False) + "\n")
        if matrix_output_path is not None:
            matrix_payload = {
                "schema_version": "2b14_preflight_16_matrix_v1",
                "generated_at_utc": result["generated_at_utc"],
                "data_nature": self.data_nature,
                "verdict": result["verdict"],
                "passed_checks": result["passed_checks"],
                "total_checks": result["total_checks"],
                "operator_contract_ready": result["operator_contract_ready"],
                "operator_runtime_present": result["operator_runtime_present"],
                "pilot_runtime_authorized": result["pilot_runtime_authorized"],
                "checks": result["matrix"],
            }
            self.fs.write_text(matrix_output_path, json.dumps(matrix_payload, indent=2, ensure_ascii=False) + "\n")
        exit_code = 0 if result["verdict"] == "HUMAN_PLAYTEST_PREFLIGHT_APPROVED" else 2
        return exit_code, result

    def start_session(
        self,
        campaign: str,
        session: str,
        attempt: str,
        human_runtime_authorization: bool,
        operator_present: bool,
        map_id: str = "de_mirage",
        max_rounds: int = 12,
        port: int = 27015,
    ) -> Tuple[int, Dict[str, Any]]:
        try:
            RequireRuntimeAuthorization(
                human_runtime_authorization=human_runtime_authorization,
                operator_present=operator_present,
                campaign=campaign,
                session=session,
                attempt=attempt,
            )
        except RuntimeAuthorizationError as exc:
            return 3, {"status": "RUNTIME_AUTHORIZATION_REQUIRED", "detail": str(exc)}

        code, pre = self.preflight(operator_present=operator_present, preparation_readonly=False)
        if code != 0:
            return code, {"status": "PREFLIGHT_FAILED", "preflight": pre}

        attempt_dir = self.cfg.evidence_attempt_dir
        if self.fs.exists(attempt_dir) and len(self.fs.list_dir(attempt_dir)) > 0:
            return 4, {"status": "ATTEMPT_DIR_NOT_EMPTY", "detail": "Sobrescrita proibida."}

        self.fs.mkdir(attempt_dir)
        self.fs.write_text(attempt_dir / "preflight_report.json", json.dumps(pre, indent=2, ensure_ascii=False) + "\n")

        start_utc = self.clock.now_utc_iso()
        run_id = f"{campaign}_{session}_{attempt}_{start_utc.replace(':', '').replace('-', '')}"
        match_id = f"match_{session}_{attempt}"
        env_overrides = {flag: "true" for flag in V4_FEATURE_FLAGS}

        session_meta = {
            "CampaignId": campaign,
            "SessionId": session,
            "AttemptId": attempt,
            "RunId": run_id,
            "MatchId": match_id,
            "MapId": map_id,
            "MaxRounds": max_rounds,
            "Port": port,
        }
        if isinstance(self.server, RealServerControlAdapter):
            proc_info = self.server.start_dedicated(
                env_overrides=env_overrides,
                session_meta=session_meta,
                authorized=human_runtime_authorization,
                operator_present=operator_present,
                attempt_dir=attempt_dir,
            )
        else:
            proc_info = self.server.start_dedicated(env_overrides=env_overrides, session_meta=session_meta)

        manifest = {
            "schema_version": "2b14_session_manifest_v1",
            "data_nature": self.data_nature,
            "CampaignId": campaign,
            "SessionId": session,
            "AttemptId": attempt,
            "MatchId": match_id,
            "RunId": run_id,
            "DllSha256": APPROVED_R8_DLL_SHA256,
            "Configuration": {
                "env_overrides": env_overrides,
                "persistent_flags_off": True,
                "map": map_id,
                "max_rounds": max_rounds,
                "port": port,
            },
            "MapId": map_id,
            "V4Slots": [],
            "StartUtc": start_utc,
            "EndUtc": None,
            "Pid": proc_info.get("pid"),
            "Demo": "PENDING",
            "Logs": [],
            "Observations": "PENDING_HUMAN_CAPTURE",
            "Occurrences": [],
            "Rollback": "PENDING",
            "PrePostHashes": {"pre_dll_sha256": pre["checks"]["dll_identity"]["server_sha256"]},
            "Result": "RUNNING",
        }
        self.fs.write_text(attempt_dir / "session_manifest.json", json.dumps(manifest, indent=2, ensure_ascii=False) + "\n")
        return 0, manifest

    def monitor_session(
        self,
        campaign: str,
        session: str,
        attempt: str,
        human_runtime_authorization: bool,
        operator_present: bool,
        raw_sources: Sequence[str | pathlib.Path] = (),
    ) -> Tuple[int, Dict[str, Any]]:
        try:
            RequireRuntimeAuthorization(
                human_runtime_authorization=human_runtime_authorization,
                operator_present=operator_present,
                campaign=campaign,
                session=session,
                attempt=attempt,
            )
        except RuntimeAuthorizationError as exc:
            return 3, {"status": "RUNTIME_AUTHORIZATION_REQUIRED", "detail": str(exc)}

        manifest_path = self.cfg.evidence_attempt_dir / "session_manifest.json"
        if not self.fs.is_file(manifest_path):
            return 5, {"status": "SESSION_IDENTITY_LOST", "detail": "session_manifest.json ausente."}

        manifest = json.loads(self.fs.read_text(manifest_path))
        if (
            manifest.get("CampaignId") != campaign
            or manifest.get("SessionId") != session
            or manifest.get("AttemptId") != attempt
            or not manifest.get("RunId")
        ):
            _, abort_res = self.abort_session(
                campaign=campaign,
                session=session,
                attempt=attempt,
                reason="SESSION_IDENTITY_LOST",
                human_runtime_authorization=human_runtime_authorization,
                operator_present=operator_present,
                raw_sources=raw_sources,
            )
            return 6, {"status": "ABORTED", "trigger": "SESSION_IDENTITY_LOST", "abort": abort_res}

        if self.fs.free_space_bytes(self.cfg.evidence_attempt_dir) < self.cfg.min_free_bytes:
            _, abort_res = self.abort_session(
                campaign=campaign,
                session=session,
                attempt=attempt,
                reason="DISK_FULL_BELOW_THRESHOLD",
                human_runtime_authorization=human_runtime_authorization,
                operator_present=operator_present,
                raw_sources=raw_sources,
            )
            return 6, {"status": "ABORTED", "trigger": "DISK_FULL_BELOW_THRESHOLD", "abort": abort_res}

        hb = self.server.heartbeat(manifest.get("Pid"))
        if not hb.get("alive", False):
            trigger = "TIMEOUT_EXCEEDED" if hb.get("timed_out") else "HEARTBEAT_LOST"
            _, abort_res = self.abort_session(
                campaign=campaign,
                session=session,
                attempt=attempt,
                reason=trigger,
                human_runtime_authorization=human_runtime_authorization,
                operator_present=operator_present,
                raw_sources=raw_sources,
            )
            return 6, {"status": "ABORTED", "trigger": trigger, "abort": abort_res}

        return 0, {"status": "HEALTHY", "heartbeat": hb, "RunId": manifest["RunId"]}

    def abort_session(
        self,
        campaign: str,
        session: str,
        attempt: str,
        reason: str,
        human_runtime_authorization: bool,
        operator_present: bool,
        raw_sources: Sequence[str | pathlib.Path] = (),
    ) -> Tuple[int, Dict[str, Any]]:
        try:
            RequireRuntimeAuthorization(
                human_runtime_authorization=human_runtime_authorization,
                operator_present=operator_present,
                campaign=campaign,
                session=session,
                attempt=attempt,
            )
        except RuntimeAuthorizationError as exc:
            return 3, {"status": "RUNTIME_AUTHORIZATION_REQUIRED", "detail": str(exc)}

        attempt_dir = self.cfg.evidence_attempt_dir
        manifest_path = attempt_dir / "session_manifest.json"
        if self.fs.is_file(manifest_path):
            manifest = json.loads(self.fs.read_text(manifest_path))
        else:
            manifest = {
                "CampaignId": campaign,
                "SessionId": session,
                "AttemptId": attempt,
                "RunId": "NOT_RECORDED",
                "DllSha256": APPROVED_R8_DLL_SHA256,
                "Result": "NOT_STARTED",
            }

        if manifest.get("Result") == "ABORTED":
            return 0, {
                "status": "ABORTED_IDEMPOTENT",
                "original_reason": manifest.get("AbortReason"),
                "preserved_logs_count": len(manifest.get("Logs", [])),
            }

        # Preservar evidências ANTES de encerrar o servidor
        preserved = self.evidence.preserve_files(raw_sources, attempt_dir / "raw", self.cfg.workspace_root)
        self.server.stop_dedicated(manifest.get("Pid"), reason=reason)
        manifest["EndUtc"] = self.clock.now_utc_iso()
        manifest["Result"] = "ABORTED"
        manifest["AbortReason"] = reason
        manifest["Logs"] = preserved
        self.fs.write_text(manifest_path, json.dumps(manifest, indent=2, ensure_ascii=False) + "\n")
        return 0, {"status": "ABORTED", "reason": reason, "preserved": preserved}

    def close_session(
        self,
        campaign: str,
        session: str,
        attempt: str,
        human_runtime_authorization: bool,
        operator_present: bool,
        raw_sources: Sequence[str | pathlib.Path] = (),
    ) -> Tuple[int, Dict[str, Any]]:
        try:
            RequireRuntimeAuthorization(
                human_runtime_authorization=human_runtime_authorization,
                operator_present=operator_present,
                campaign=campaign,
                session=session,
                attempt=attempt,
            )
        except RuntimeAuthorizationError as exc:
            return 3, {"status": "RUNTIME_AUTHORIZATION_REQUIRED", "detail": str(exc)}

        attempt_dir = self.cfg.evidence_attempt_dir
        manifest_path = attempt_dir / "session_manifest.json"
        if not self.fs.is_file(manifest_path):
            return 5, {"status": "SESSION_MANIFEST_MISSING"}

        manifest = json.loads(self.fs.read_text(manifest_path))
        if manifest.get("Result") == "CLOSED_PENDING_CLEANUP_VERIFICATION":
            return 0, {"status": "CLOSED_IDEMPOTENT", "preserved": manifest.get("Logs", [])}

        self.server.stop_dedicated(manifest.get("Pid"), reason="SESSION_COMPLETED")
        preserved = self.evidence.preserve_files(raw_sources, attempt_dir / "raw", self.cfg.workspace_root)
        manifest["EndUtc"] = self.clock.now_utc_iso()
        manifest["Logs"] = preserved
        manifest["Result"] = "CLOSED_PENDING_CLEANUP_VERIFICATION"
        self.fs.write_text(manifest_path, json.dumps(manifest, indent=2, ensure_ascii=False) + "\n")
        return 0, {"status": "CLOSED_PENDING_CLEANUP_VERIFICATION", "preserved": preserved}

    def verify_cleanup(self, write_to_attempt_dir: bool = True) -> Tuple[int, Dict[str, Any]]:
        res = verify_post_session_cleanup(
            cfg=self.cfg,
            fs=self.fs,
            proc=self.proc,
            env=self.env,
            clock=self.clock,
            data_nature=self.data_nature,
        )
        if write_to_attempt_dir and self.fs.is_dir(self.cfg.evidence_attempt_dir):
            self.fs.write_text(
                self.cfg.evidence_attempt_dir / "cleanup_verification.json",
                json.dumps(res, indent=2, ensure_ascii=False) + "\n",
            )
        return (0 if res["passed"] else 7), res

    def report_session(self) -> Tuple[int, Dict[str, Any]]:
        payload = build_session_report(
            attempt_dir=self.cfg.evidence_attempt_dir,
            workspace_root=self.cfg.workspace_root,
            fs=self.fs,
            clock=self.clock,
            data_nature=self.data_nature,
        )
        return 0, payload


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(description="Runner externo de homologação humana V4 (Macrofase 2B.14).")
    p.add_argument(
        "mode",
        choices=[
            "preflight",
            "start-session",
            "monitor-session",
            "abort-session",
            "close-session",
            "verify-cleanup",
            "report-session",
        ],
    )
    p.add_argument("--campaign", default="")
    p.add_argument("--session", default="")
    p.add_argument("--attempt", default="")
    p.add_argument("--operator-present", action="store_true")
    p.add_argument("--human-runtime-authorization", action="store_true")
    p.add_argument("--preparation-readonly", action="store_true")
    p.add_argument("--map", dest="map_id", default="de_mirage")
    p.add_argument("--max-rounds", type=int, default=12)
    p.add_argument("--port", type=int, default=27015)
    p.add_argument("--reason", default="OPERATOR_ABORT")
    p.add_argument("--output", default="")
    p.add_argument("--matrix-output", default="")
    p.add_argument("--workspace-root", default=".")
    return p


def main(argv: Optional[Sequence[str]] = None) -> int:
    args = build_parser().parse_args(argv)
    workspace_root = pathlib.Path(args.workspace_root).resolve()
    cfg = default_real_preflight_config(
        workspace_root=workspace_root,
        campaign=args.campaign or "UNSPECIFIED_CAMPAIGN",
        session=args.session or "UNSPECIFIED_SESSION",
        attempt=args.attempt or "A01",
    )
    fs = FileSystemAdapter()
    proc = ProcessAdapter()
    env = EnvironmentAdapter()
    clock = ClockAdapter()
    server = RealServerControlAdapter(fs=fs, proc=proc, env=env, clock=clock)
    runner = PlaytestRunner(
        cfg=cfg,
        fs=fs,
        proc=proc,
        env=env,
        server=server,
        evidence=EvidenceAdapter(fs),
        clock=clock,
        data_nature="REAL",
    )

    if args.mode == "preflight":
        out_p = pathlib.Path(args.output) if args.output else None
        mat_p = pathlib.Path(args.matrix_output) if args.matrix_output else None
        code, res = runner.preflight(
            operator_present=args.operator_present,
            output_path=out_p,
            matrix_output_path=mat_p,
            preparation_readonly=args.preparation_readonly,
        )
    elif args.mode == "start-session":
        code, res = runner.start_session(
            campaign=args.campaign,
            session=args.session,
            attempt=args.attempt,
            human_runtime_authorization=args.human_runtime_authorization,
            operator_present=args.operator_present,
            map_id=args.map_id,
            max_rounds=args.max_rounds,
            port=args.port,
        )
    elif args.mode == "monitor-session":
        code, res = runner.monitor_session(
            campaign=args.campaign,
            session=args.session,
            attempt=args.attempt,
            human_runtime_authorization=args.human_runtime_authorization,
            operator_present=args.operator_present,
        )
    elif args.mode == "abort-session":
        code, res = runner.abort_session(
            campaign=args.campaign,
            session=args.session,
            attempt=args.attempt,
            reason=args.reason,
            human_runtime_authorization=args.human_runtime_authorization,
            operator_present=args.operator_present,
        )
    elif args.mode == "close-session":
        code, res = runner.close_session(
            campaign=args.campaign,
            session=args.session,
            attempt=args.attempt,
            human_runtime_authorization=args.human_runtime_authorization,
            operator_present=args.operator_present,
        )
    elif args.mode == "verify-cleanup":
        code, res = runner.verify_cleanup()
    else:
        code, res = runner.report_session()

    print(json.dumps({"mode": args.mode, "exit_code": code, "verdict": res.get("verdict", res.get("status", "OK"))}, ensure_ascii=False))
    return code


if __name__ == "__main__":
    sys.exit(main())
