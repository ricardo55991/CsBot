#!/usr/bin/env python3
"""
Adapters explícitos e verificação de preflight (contrato 16/16) e cleanup da Macrofase 2B.14.
Nenhuma mutação no servidor ou em src/CsBotManager é permitida neste módulo.
"""

from __future__ import annotations

import datetime
import hashlib
import os
import pathlib
import re
import shutil
import subprocess
from dataclasses import dataclass
from typing import Any, Dict, List, Optional, Sequence, Tuple

APPROVED_R8_DLL_SHA256 = "1bb4645085ce2f350e3b20214bbf442d6114e83133f6d313f9ab7e71f2b86626"

V4_FEATURE_FLAGS: Tuple[str, ...] = (
    "CSBOT_POSITIONING_V4_ENABLED",
    "CSBOT_POSITIONING_V4_FULL_ROUTE_ENABLED",
    "CSBOT_POSITIONING_V4_TR_TWO_BOT_ENABLED",
)

APPROVED_R8_BACKUPS: Dict[str, str] = {
    "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/native_ccsbot_suppression_2b12_r8_v1/backups/CsBotManager.dll.r7_deployed.bak": "d87c957fd9c77701a7029a9596d635929d9bde0031a2a2991d0947318d926e50",
    "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_exclusive_locomotion_2b12_r7_v1/backups/CsBotManager.dll.r6_deployed.bak": "0382be85d41f667a4050a1ae544fdeb8ec04976d3ac601f419125b30419aefbe",
    "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_opening_navsteer_2b12_r6_v1/backups/CsBotManager.dll.r5_deployed.bak": "b1b27b134357e21055f575096c7a546430d43358dcbf51381f393c60f52d2f6b",
    "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_tspawn_fix_2b12_r5_v1/backups/CsBotManager.dll.r4_deployed.bak": "fc5b38a4ff7d38dfa17c635b242553b2ccc6b5ed2c66376b44f287a18c117234",
    "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_breakthrough_2b12_r4_v1/backups/CsBotManager.dll.r3_deployed.bak": "71d78b90f327047c5a3719cef5617343172517fe528e29c00fe1d2133bab9113",
    "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/handoff_completion_2b12_r3_v1/backups/CsBotManager.dll.r2_deployed.bak": "c3607374bf8bfc6ca0d8c3bd930c63bb8df550454de427093970b7bb9dc874ca",
    "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/runtime_stabilization_2b12_r2_v1/backups/CsBotManager.dll.r1_deployed.bak": "f8933e6fa0f1e6c1dd1b9966a598c006eb0d9276bcb52fa3de293a8b8aab3b27",
    "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/b_apps_corridor_certification_2b12_r1_v1/backups/CsBotManager.dll.r2_baseline.bak": "7f7268b237911dc7ef18e3ba646719525cc2524e823557efde7d40714c69b47d",
}

DEFAULT_ALLOWED_PLUGINS: Tuple[str, ...] = (
    "BotAI.disabled",
    "BotAimImprover",
    "BotControllerImpl",
    "BotHiderImpl",
    "BotRandomizer",
    "BotState",
    "CsBotManager",
    "MenuManagerCore",
    "NadeSystem.disabled",
    "PlayerSettings",
    "RoundDamageRecap",
    "WeaponPaints",
)

TEMP_PLUGIN_MARKERS: Tuple[str, ...] = (".tmp", ".temp", ".bak", "_temp", "_test", "debug_tmp", "copy", "dup")


class FileSystemAdapter:
    """Abstração de sistema de arquivos para permitir testes 100% offline com fakes."""

    def exists(self, path: str | pathlib.Path) -> bool:
        return pathlib.Path(path).exists()

    def is_file(self, path: str | pathlib.Path) -> bool:
        return pathlib.Path(path).is_file()

    def is_dir(self, path: str | pathlib.Path) -> bool:
        return pathlib.Path(path).is_dir()

    def list_dir(self, path: str | pathlib.Path) -> List[str]:
        p = pathlib.Path(path)
        if not p.is_dir():
            return []
        return sorted(item.name for item in p.iterdir())

    def list_subdirs(self, path: str | pathlib.Path) -> List[str]:
        p = pathlib.Path(path)
        if not p.is_dir():
            return []
        return sorted(item.name for item in p.iterdir() if item.is_dir())

    def read_text(self, path: str | pathlib.Path) -> str:
        return pathlib.Path(path).read_text(encoding="utf-8", errors="replace")

    def write_text(self, path: str | pathlib.Path, content: str) -> None:
        p = pathlib.Path(path)
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(content, encoding="utf-8")

    def mkdir(self, path: str | pathlib.Path) -> None:
        pathlib.Path(path).mkdir(parents=True, exist_ok=True)

    def copy_file(self, src: str | pathlib.Path, dst: str | pathlib.Path) -> None:
        dst_p = pathlib.Path(dst)
        dst_p.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(src, dst_p)

    def file_size(self, path: str | pathlib.Path) -> int:
        return pathlib.Path(path).stat().st_size

    def sha256(self, path: str | pathlib.Path) -> str:
        h = hashlib.sha256()
        with pathlib.Path(path).open("rb") as f:
            for chunk in iter(lambda: f.read(1048576), b""):
                h.update(chunk)
        return h.hexdigest()

    def free_space_bytes(self, path: str | pathlib.Path) -> int:
        p = pathlib.Path(path)
        probe = p if p.exists() else p.parent
        while not probe.exists() and probe != probe.parent:
            probe = probe.parent
        return shutil.disk_usage(probe).free

    def is_writable_dir(self, path: str | pathlib.Path) -> bool:
        p = pathlib.Path(path)
        probe = p if p.exists() else p.parent
        while not probe.exists() and probe != probe.parent:
            probe = probe.parent
        return os.access(probe, os.W_OK)


class ProcessAdapter:
    """Abstração de inspeção de processos (read-only em preflight)."""

    def count_processes(self, name: str) -> int:
        if os.name == "nt":
            proc = subprocess.run(
                ["powershell", "-NoProfile", "-Command", f"(Get-Process {name} -ErrorAction SilentlyContinue | Measure-Object).Count"],
                capture_output=True,
                text=True,
                check=False,
            )
            try:
                return int(proc.stdout.strip() or "0")
            except ValueError:
                return 0
        return 0

    def is_alive(self, pid: int) -> bool:
        return False

    def get_process_identity(self, pid: int) -> Optional[Dict[str, Any]]:
        return None


class EnvironmentAdapter:
    """Abstração de leitura de variáveis de ambiente persistentes/processo."""

    def get(self, key: str, default: Optional[str] = None) -> Optional[str]:
        return os.environ.get(key, default)

    def snapshot(self) -> Dict[str, str]:
        return dict(os.environ)


class ServerControlAdapter:
    """Abstração base de ciclo de vida do servidor (bloqueada por padrão sem autorização)."""

    def start_dedicated(self, env_overrides: Dict[str, str], session_meta: Dict[str, Any]) -> Dict[str, Any]:
        raise RuntimeError("REAL_SERVER_CONTROL_DISABLED_IN_PREPARATION_PHASE")

    def stop_dedicated(self, pid: Optional[int], reason: str) -> Dict[str, Any]:
        raise RuntimeError("REAL_SERVER_CONTROL_DISABLED_IN_PREPARATION_PHASE")

    def heartbeat(self, pid: Optional[int]) -> Dict[str, Any]:
        raise RuntimeError("REAL_SERVER_CONTROL_DISABLED_IN_PREPARATION_PHASE")


class EvidenceAdapter:
    """Abstração de coleta/preservação de evidências por tentativa."""

    def __init__(self, fs: FileSystemAdapter) -> None:
        self.fs = fs

    def preserve_files(self, sources: Sequence[str | pathlib.Path], dst_dir: str | pathlib.Path, workspace_root: pathlib.Path) -> List[Dict[str, Any]]:
        preserved: List[Dict[str, Any]] = []
        dst_root = pathlib.Path(dst_dir)
        self.fs.mkdir(dst_root)
        for src in sources:
            src_p = pathlib.Path(src)
            if not self.fs.is_file(src_p):
                continue
            dst_p = dst_root / src_p.name
            self.fs.copy_file(src_p, dst_p)
            rel = _to_rel_posix(dst_p, workspace_root)
            preserved.append(
                {
                    "path": rel,
                    "bytes": self.fs.file_size(dst_p),
                    "sha256": self.fs.sha256(dst_p),
                }
            )
        return preserved


class ClockAdapter:
    """Abstração de relógio UTC e monotônico."""

    def now_utc_iso(self) -> str:
        return datetime.datetime.now(datetime.timezone.utc).isoformat()

    def monotonic(self) -> float:
        return datetime.datetime.now(datetime.timezone.utc).timestamp()


@dataclass
class PreflightConfig:
    workspace_root: pathlib.Path
    repo_dll_path: pathlib.Path
    server_dll_path: pathlib.Path
    plugins_dir: pathlib.Path
    server_cfg_dir: pathlib.Path
    server_logs_dir: pathlib.Path
    navmesh_path: pathlib.Path
    repo_map_profile_path: pathlib.Path
    server_map_profile_path: pathlib.Path
    onnx_paths: Tuple[pathlib.Path, ...]
    rollback_doc_path: pathlib.Path
    evidence_attempt_dir: pathlib.Path
    allowed_plugins: Tuple[str, ...] = DEFAULT_ALLOWED_PLUGINS
    approved_dll_sha256: str = APPROVED_R8_DLL_SHA256
    backups_expected: Dict[str, str] = None  # type: ignore[assignment]
    min_free_bytes: int = 5 * 1024 * 1024 * 1024

    def __post_init__(self) -> None:
        if self.backups_expected is None:
            self.backups_expected = dict(APPROVED_R8_BACKUPS)


def _to_rel_posix(path: pathlib.Path, workspace_root: pathlib.Path) -> str:
    try:
        return path.resolve().relative_to(workspace_root.resolve()).as_posix()
    except Exception:
        return path.as_posix()


def _is_flag_truthy(val: Optional[str]) -> bool:
    if val is None:
        return False
    return val.strip().lower() in ("1", "true", "yes", "on")


def default_real_preflight_config(
    workspace_root: pathlib.Path,
    campaign: str,
    session: str,
    attempt: str,
) -> PreflightConfig:
    server_root = pathlib.Path(r"H:\CS2_AI_Server\game\csgo")
    plugin_root = server_root / "addons/counterstrikesharp/plugins/CsBotManager"
    return PreflightConfig(
        workspace_root=workspace_root,
        repo_dll_path=workspace_root / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll",
        server_dll_path=plugin_root / "CsBotManager.dll",
        plugins_dir=server_root / "addons/counterstrikesharp/plugins",
        server_cfg_dir=server_root / "cfg",
        server_logs_dir=plugin_root / "logs",
        navmesh_path=plugin_root / "MapProfiles/de_mirage_nav_graph.json",
        repo_map_profile_path=workspace_root / "src/CsBotManager/MapProfiles/de_mirage.json",
        server_map_profile_path=plugin_root / "MapProfiles/de_mirage.json",
        onnx_paths=(
            plugin_root / "models/positioning/de_mirage_positioning_hybrid_v2.onnx",
            plugin_root / "models/positioning/de_mirage_positioning_hybrid_v3_2_tr_candidate.onnx",
            plugin_root / "models/positioning/de_mirage_positioning_hybrid_v3_candidate.onnx",
        ),
        rollback_doc_path=workspace_root / "training_runs/positioning_v4_2b14_human_playtest/rollback_procedure.md",
        evidence_attempt_dir=workspace_root / f"training_runs/positioning_v4_2b14_human_playtest/sessions/{campaign}/{session}/{attempt}",
    )


def _matrix_row(
    check_id: str,
    name: str,
    source: str,
    expected: Any,
    actual: Any,
    passed: bool,
    blocking_reason: Optional[str],
    required: bool = True,
    observed: bool = True,
) -> Dict[str, Any]:
    return {
        "check_id": check_id,
        "name": name,
        "required": required,
        "observed": observed,
        "source": source,
        "expected": expected,
        "actual": actual,
        "pass": passed,
        "blocking_reason": None if passed else blocking_reason,
    }


def run_preflight_checks(
    cfg: PreflightConfig,
    fs: FileSystemAdapter,
    proc: ProcessAdapter,
    env: EnvironmentAdapter,
    clock: ClockAdapter,
    operator_present: bool,
    data_nature: str = "REAL",
    preparation_readonly: bool = False,
) -> Dict[str, Any]:
    """Executa exatamente os 16 checks contratuais sem agregações silenciosas."""
    matrix: List[Dict[str, Any]] = []
    checks: Dict[str, Dict[str, Any]] = {}
    blocking_reasons: List[str] = []

    def record(key: str, row: Dict[str, Any], extra: Optional[Dict[str, Any]] = None) -> None:
        matrix.append(row)
        entry = {"passed": row["pass"], "check_id": row["check_id"], "actual": row["actual"]}
        if extra:
            entry.update(extra)
        checks[key] = entry
        if not row["pass"] and row["blocking_reason"]:
            blocking_reasons.append(row["blocking_reason"])

    # 1. cs2.exe = 0
    cs2_count = proc.count_processes("cs2")
    cs2_ok = cs2_count == 0
    record(
        "cs2_exe_zero",
        _matrix_row("CHK_01", "cs2_exe_zero", "ProcessAdapter.count_processes('cs2')", 0, cs2_count, cs2_ok, "PREFLIGHT_BLOCKED_ACTIVE_PROCESS"),
        {"cs2_count": cs2_count},
    )

    # 2. DLL repo == DLL server == approved R8 SHA-256
    repo_exists = fs.is_file(cfg.repo_dll_path)
    srv_exists = fs.is_file(cfg.server_dll_path)
    repo_sha = fs.sha256(cfg.repo_dll_path) if repo_exists else None
    srv_sha = fs.sha256(cfg.server_dll_path) if srv_exists else None
    dll_ok = repo_exists and srv_exists and repo_sha == cfg.approved_dll_sha256 and srv_sha == cfg.approved_dll_sha256
    record(
        "dll_identity",
        _matrix_row("CHK_02", "dll_identity", "repo_dll + server_dll SHA-256", cfg.approved_dll_sha256, {"repo": repo_sha, "server": srv_sha}, dll_ok, "DLL_HASH_MISMATCH_OR_MISSING"),
        {"approved_sha256": cfg.approved_dll_sha256, "repo_sha256": repo_sha, "server_sha256": srv_sha},
    )

    # 3. 8/8 backups válidos
    backup_details: Dict[str, Any] = {}
    backups_matched = 0
    for rel_path, expected_sha in cfg.backups_expected.items():
        full_p = cfg.workspace_root / rel_path
        exists = fs.is_file(full_p)
        actual_sha = fs.sha256(full_p) if exists else None
        ok = exists and actual_sha == expected_sha
        if ok:
            backups_matched += 1
        backup_details[rel_path] = {"exists": exists, "expected_sha256": expected_sha, "actual_sha256": actual_sha, "match": ok}
    backups_ok = backups_matched == len(cfg.backups_expected) and len(cfg.backups_expected) == 8
    record(
        "backups_intact",
        _matrix_row("CHK_03", "backups_intact", "8 historical R8 backups", "8/8", f"{backups_matched}/{len(cfg.backups_expected)}", backups_ok, "BACKUP_MISSING_OR_DIVERGENT"),
        {"matched": backups_matched, "total": len(cfg.backups_expected), "details": backup_details},
    )

    # 4. Inventário de plugins permitido (separado do #5)
    plugins_dir_ok = fs.is_dir(cfg.plugins_dir)
    installed_plugins = fs.list_subdirs(cfg.plugins_dir) if plugins_dir_ok else []
    allowed_set = set(cfg.allowed_plugins)
    unexpected_plugins = [p for p in installed_plugins if p not in allowed_set]
    allowed_ok = plugins_dir_ok and len(unexpected_plugins) == 0
    record(
        "allowed_plugin_inventory",
        _matrix_row("CHK_04", "allowed_plugin_inventory", str(cfg.plugins_dir), sorted(allowed_set), installed_plugins, allowed_ok, "UNEXPECTED_PLUGIN_IN_INVENTORY"),
        {"installed": installed_plugins, "unexpected": unexpected_plugins},
    )

    # 5. Zero plugin temporário, duplicado ou não autorizado (separado do #4)
    temp_plugins = [p for p in installed_plugins if any(marker in p.lower() for marker in TEMP_PLUGIN_MARKERS)]
    norm_names = [p.lower().replace(".disabled", "") for p in installed_plugins]
    duplicate_plugins = sorted({n for n in norm_names if norm_names.count(n) > 1})
    no_temp_dup_ok = plugins_dir_ok and len(temp_plugins) == 0 and len(duplicate_plugins) == 0 and len(unexpected_plugins) == 0
    record(
        "no_temp_or_duplicate_plugins",
        _matrix_row("CHK_05", "no_temp_or_duplicate_plugins", str(cfg.plugins_dir), {"temp": 0, "duplicates": 0, "unauthorized": 0}, {"temp": temp_plugins, "duplicates": duplicate_plugins, "unauthorized": unexpected_plugins}, no_temp_dup_ok, "TEMPORARY_OR_DUPLICATE_PLUGIN"),
        {"temporary": temp_plugins, "duplicates": duplicate_plugins},
    )

    # 6. NavMesh íntegro
    nav_ok = fs.is_file(cfg.navmesh_path)
    nav_sha = fs.sha256(cfg.navmesh_path) if nav_ok else None
    record(
        "navmesh_intact",
        _matrix_row("CHK_06", "navmesh_intact", str(cfg.navmesh_path), "file exists with valid SHA-256", nav_sha, nav_ok, "NAVMESH_MISSING"),
        {"sha256": nav_sha, "bytes": fs.file_size(cfg.navmesh_path) if nav_ok else 0},
    )

    # 7. MapProfile íntegro
    mp_repo_ok = fs.is_file(cfg.repo_map_profile_path)
    mp_srv_ok = fs.is_file(cfg.server_map_profile_path)
    mp_ok = mp_repo_ok and mp_srv_ok
    mp_actual = {"repo_sha256": fs.sha256(cfg.repo_map_profile_path) if mp_repo_ok else None, "server_sha256": fs.sha256(cfg.server_map_profile_path) if mp_srv_ok else None}
    record(
        "map_profile_intact",
        _matrix_row("CHK_07", "map_profile_intact", "repo + server de_mirage.json", "both exist", mp_actual, mp_ok, "MAP_PROFILE_MISSING"),
        mp_actual,
    )

    # 8. ONNX íntegros
    onnx_items = []
    onnx_all_ok = len(cfg.onnx_paths) > 0
    for op in cfg.onnx_paths:
        ex = fs.is_file(op)
        if not ex:
            onnx_all_ok = False
        onnx_items.append({"name": op.name, "exists": ex, "sha256": fs.sha256(op) if ex else None})
    record(
        "onnx_intact",
        _matrix_row("CHK_08", "onnx_intact", "positioning ONNX models", f"{len(cfg.onnx_paths)}/{len(cfg.onnx_paths)}", f"{sum(1 for i in onnx_items if i['exists'])}/{len(onnx_items)}", onnx_all_ok, "ONNX_MISSING"),
        {"models": onnx_items},
    )

    # 9. Três flags V4 persistentes em OFF
    flag_values = {k: env.get(k) for k in V4_FEATURE_FLAGS}
    flags_off_ok = all(not _is_flag_truthy(v) for v in flag_values.values())
    record(
        "feature_flags_default_off",
        _matrix_row("CHK_09", "feature_flags_default_off", "EnvironmentAdapter (3 V4 flags)", "all OFF/unset", flag_values, flags_off_ok, "PERSISTENT_V4_FLAGS_ON"),
        {"values": flag_values},
    )

    # 10. Snapshot da configuração anterior preservável (novo check explícito)
    cfg_dir_ok = fs.is_dir(cfg.server_cfg_dir)
    cfg_files = [f for f in fs.list_dir(cfg.server_cfg_dir) if f.lower().endswith(".cfg")] if cfg_dir_ok else []
    snap_parent_writable = fs.is_writable_dir(cfg.evidence_attempt_dir)
    snap_ok = cfg_dir_ok and len(cfg_files) > 0 and snap_parent_writable
    record(
        "previous_config_snapshot_preservable",
        _matrix_row("CHK_10", "previous_config_snapshot_preservable", str(cfg.server_cfg_dir), "cfg dir readable & snapshot destination writable", {"cfg_count": len(cfg_files), "dest_writable": snap_parent_writable}, snap_ok, "PREVIOUS_CONFIG_SNAPSHOT_NOT_PRESERVABLE"),
        {"cfg_files_count": len(cfg_files), "dest_writable": snap_parent_writable},
    )

    # 11. Espaço em disco suficiente
    free_bytes = fs.free_space_bytes(cfg.evidence_attempt_dir)
    disk_ok = free_bytes >= cfg.min_free_bytes
    record(
        "disk_space",
        _matrix_row("CHK_11", "disk_space", str(cfg.evidence_attempt_dir), f">= {cfg.min_free_bytes} bytes", free_bytes, disk_ok, "INSUFFICIENT_DISK_SPACE"),
        {"free_bytes": free_bytes, "min_required_bytes": cfg.min_free_bytes},
    )

    # 12. Diretório de evidência exclusivo
    attempt_exists = fs.exists(cfg.evidence_attempt_dir)
    attempt_entries = fs.list_dir(cfg.evidence_attempt_dir) if attempt_exists else []
    attempt_empty_ok = (not attempt_exists) or len(attempt_entries) == 0
    attempt_writable = fs.is_writable_dir(cfg.evidence_attempt_dir)
    evidence_dir_ok = attempt_empty_ok and attempt_writable
    record(
        "evidence_attempt_dir",
        _matrix_row("CHK_12", "evidence_attempt_dir", _to_rel_posix(cfg.evidence_attempt_dir, cfg.workspace_root), "nonexistent/empty & writable", {"empty_or_new": attempt_empty_ok, "writable": attempt_writable}, evidence_dir_ok, "ATTEMPT_DIR_OCCUPIED_OR_NOT_WRITABLE"),
        {"path": _to_rel_posix(cfg.evidence_attempt_dir, cfg.workspace_root), "empty_or_new": attempt_empty_ok, "writable": attempt_writable},
    )

    # 13. Demo configurada
    demo_hits: List[str] = []
    if cfg_dir_ok:
        for fname in cfg_files:
            txt = fs.read_text(cfg.server_cfg_dir / fname)
            for m in re.finditer(r"(?im)^\s*(tv_enable\s+1|tv_autorecord\s+1|tv_record\b.*)$", txt):
                demo_hits.append(f"{fname}: {m.group(1).strip()}")
    demo_configured = len(demo_hits) > 0
    demo_status = "DEMO_CAPTURE_CONFIGURED" if demo_configured else "DEMO_CAPTURE_NOT_PROVEN"
    record(
        "demo_capture_config",
        _matrix_row("CHK_13", "demo_capture_config", str(cfg.server_cfg_dir), "DEMO_CAPTURE_CONFIGURED (tv_enable/tv_autorecord)", {"classification": demo_status, "hits": demo_hits}, demo_configured, "DEMO_CAPTURE_NOT_PROVEN"),
        {"classification": demo_status, "hits": demo_hits, "note": "Configuração não equivale a captura real; piloto exige +tv_enable 1 +tv_autorecord 1 e crescimento real do .dem."},
    )

    # 14. Logs configurados e graváveis
    logs_dir_ok = fs.is_dir(cfg.server_logs_dir) and fs.is_writable_dir(cfg.server_logs_dir)
    log_status = "LOG_CAPTURE_CONFIGURED" if logs_dir_ok else "LOG_CAPTURE_NOT_PROVEN"
    record(
        "log_capture_config",
        _matrix_row("CHK_14", "log_capture_config", str(cfg.server_logs_dir), "LOG_CAPTURE_CONFIGURED", log_status, logs_dir_ok, "LOG_CAPTURE_NOT_PROVEN"),
        {"classification": log_status, "note": "Configuração não equivale a captura real."},
    )

    # 15. Rollback disponível
    rollback_ok = fs.is_file(cfg.rollback_doc_path)
    record(
        "rollback_available",
        _matrix_row("CHK_15", "rollback_available", _to_rel_posix(cfg.rollback_doc_path, cfg.workspace_root), "file exists", rollback_ok, rollback_ok, "ROLLBACK_PROCEDURE_MISSING"),
        {"path": _to_rel_posix(cfg.rollback_doc_path, cfg.workspace_root)},
    )

    # 16. Operador presente (em preparação read-only: valida contrato sem alegar presença em runtime)
    if preparation_readonly:
        op_pass = True
        op_actual: Any = {"operator_contract_ready": True, "operator_runtime_present": False, "pilot_runtime_authorized": False}
        op_expected: Any = "CLI contract --operator-present validated; runtime presence deferred to pilot start"
    else:
        op_pass = bool(operator_present)
        op_actual = {"operator_contract_ready": True, "operator_runtime_present": bool(operator_present)}
        op_expected = "--operator-present true at runtime"
    record(
        "operator_present",
        _matrix_row("CHK_16", "operator_present", "CLI --operator-present", op_expected, op_actual, op_pass, "OPERATOR_NOT_PRESENT"),
        {"operator_contract_ready": True, "operator_runtime_present": False if preparation_readonly else bool(operator_present), "pilot_runtime_authorized": False},
    )

    passed_count = sum(1 for row in matrix if row["pass"])
    total_count = len(matrix)
    all_passed = len(blocking_reasons) == 0

    if not cs2_ok:
        verdict = "PREFLIGHT_BLOCKED_ACTIVE_PROCESS"
    elif all_passed:
        verdict = "HUMAN_PLAYTEST_PREFLIGHT_APPROVED"
    else:
        verdict = "HUMAN_PLAYTEST_BLOCKED"

    return {
        "schema_version": "2b14_preflight_16_v2",
        "generated_at_utc": clock.now_utc_iso(),
        "data_nature": data_nature,
        "review_label": "AUTOMATED_CHECK_PASS" if all_passed else "AGENT_REVIEWED",
        "verdict": verdict,
        "passed_checks": passed_count,
        "total_checks": total_count,
        "blocking_reasons": blocking_reasons,
        "demo_capture_classification": demo_status,
        "log_capture_classification": log_status,
        "operator_contract_ready": True,
        "operator_runtime_present": False if preparation_readonly else bool(operator_present),
        "pilot_runtime_authorized": False,
        "matrix": matrix,
        "checks": checks,
    }


def verify_post_session_cleanup(
    cfg: PreflightConfig,
    fs: FileSystemAdapter,
    proc: ProcessAdapter,
    env: EnvironmentAdapter,
    clock: ClockAdapter,
    data_nature: str = "REAL",
) -> Dict[str, Any]:
    """Verifica pós-sessão: flags OFF, DLL intacta, plugins inalterados e cs2.exe = 0."""
    issues: List[str] = []
    cs2_count = proc.count_processes("cs2")
    if cs2_count != 0:
        issues.append("CS2_STILL_ACTIVE")

    flag_values = {k: env.get(k) for k in V4_FEATURE_FLAGS}
    flags_off = all(not _is_flag_truthy(v) for v in flag_values.values())
    if not flags_off:
        issues.append("V4_FLAGS_NOT_RESTORED_OFF")

    repo_sha = fs.sha256(cfg.repo_dll_path) if fs.is_file(cfg.repo_dll_path) else None
    srv_sha = fs.sha256(cfg.server_dll_path) if fs.is_file(cfg.server_dll_path) else None
    dll_ok = repo_sha == cfg.approved_dll_sha256 and srv_sha == cfg.approved_dll_sha256
    if not dll_ok:
        issues.append("DLL_HASH_DIVERGENT_POST_SESSION")

    installed_plugins = fs.list_subdirs(cfg.plugins_dir) if fs.is_dir(cfg.plugins_dir) else []
    unexpected = [p for p in installed_plugins if p not in set(cfg.allowed_plugins)]
    if unexpected:
        issues.append("EXTRA_PLUGIN_DETECTED_POST_SESSION")

    passed = len(issues) == 0
    return {
        "schema_version": "2b14_cleanup_verification_v1",
        "generated_at_utc": clock.now_utc_iso(),
        "data_nature": data_nature,
        "review_label": "AUTOMATED_CHECK_PASS" if passed else "AGENT_REVIEWED",
        "passed": passed,
        "issues": issues,
        "cs2_exe_count": cs2_count,
        "flags_off": flags_off,
        "dll_ok": dll_ok,
        "unexpected_plugins": unexpected,
        "note": "Verificação externa pós-sessão não substitui accounting interno por round.",
    }
