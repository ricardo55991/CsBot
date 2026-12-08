#!/usr/bin/env python3
"""
Executor canônico de py_compile + unittest (Fase 2R-A).
Captura stdout, stderr e exit_code diretamente do processo Python (sem 2>&1 do PowerShell),
preserva a execução histórica #1 como canonical_candidate=false e materializa o ledger.
"""

from __future__ import annotations

import datetime
import hashlib
import json
import pathlib
import re
import subprocess
import sys
from typing import Any, Dict, List

REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
OUT_DIR = REPO_ROOT / "training_runs/positioning_v4_2b14_human_playtest"

SOURCE_FILES = [
    "tools/positioning_v4_2b14_playtest/preflight_checks.py",
    "tools/positioning_v4_2b14_playtest/server_control.py",
    "tools/positioning_v4_2b14_playtest/session_reporter.py",
    "tools/positioning_v4_2b14_playtest/playtest_runner.py",
    "tools/positioning_v4_2b14_playtest/run_canonical_tests.py",
    "tests/positioning_v4_2b14_playtest/test_playtest_runner.py",
]


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def sha256_file(p: pathlib.Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1048576), b""):
            h.update(chunk)
    return h.hexdigest()


def compute_source_revision_digest() -> str:
    h = hashlib.sha256()
    for rel in sorted(SOURCE_FILES):
        fp = REPO_ROOT / rel
        h.update(f"{rel}:{sha256_file(fp)}\n".encode("utf-8"))
    return h.hexdigest()


def parse_unittest_counts(stderr_text: str) -> Dict[str, int]:
    m_ran = re.search(r"Ran\s+(\d+)\s+tests?\s+in", stderr_text)
    discovered = int(m_ran.group(1)) if m_ran else 0
    failed = 0
    errors = 0
    skipped = 0
    m_fail = re.search(r"failures=(\d+)", stderr_text)
    m_err = re.search(r"errors=(\d+)", stderr_text)
    m_skip = re.search(r"skipped=(\d+)", stderr_text)
    if m_fail:
        failed = int(m_fail.group(1))
    if m_err:
        errors = int(m_err.group(1))
    if m_skip:
        skipped = int(m_skip.group(1))
    passed = max(0, discovered - failed - errors - skipped)
    return {
        "discovered": discovered,
        "passed": passed,
        "failed": failed,
        "errors": errors,
        "skipped": skipped,
    }


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    source_digest = compute_source_revision_digest()

    # 1. Preservar execução histórica #1 (PowerShell 2>&1 | Tee-Object)
    hist_stdout_path = OUT_DIR / "offline_tests_stdout.txt"
    hist_stdout_sha = sha256_file(hist_stdout_path) if hist_stdout_path.is_file() else None
    exec_1 = {
        "execution_id": "EXEC_001_HISTORICAL_PS_2TO1_TEE",
        "command": 'python -m unittest discover -s tests/positioning_v4_2b14_playtest -p "test_*.py" -v 2>&1 | Tee-Object -FilePath training_runs/positioning_v4_2b14_human_playtest/offline_tests_stdout.txt',
        "working_directory": ".",
        "python_executable": sys.executable,
        "python_version": sys.version.split()[0],
        "start_utc": "2026-12-05T23:15:48-03:00",
        "end_utc": "2026-12-05T23:15:51-03:00",
        "exit_code": 1,
        "discovered": 32,
        "passed": 32,
        "failed": 0,
        "skipped": 0,
        "errors": 0,
        "stdout_sha256": hist_stdout_sha,
        "stderr_sha256": None,
        "source_revision_digest": "PRE_2R_REVISION",
        "root_cause": "PowerShell 5.1 redirecionou stderr do unittest via 2>&1 para Tee-Object gerando NativeCommandError (exit code 1) apesar de Ran 32 tests / OK.",
        "canonical_candidate": False,
    }

    # 2. Executar py_compile com stdout/stderr separados
    py_compile_cmd = [sys.executable, "-m", "py_compile"] + SOURCE_FILES
    t0_pc = datetime.datetime.now(datetime.timezone.utc).isoformat()
    pc_res = subprocess.run(py_compile_cmd, cwd=str(REPO_ROOT), capture_output=True, check=False)
    t1_pc = datetime.datetime.now(datetime.timezone.utc).isoformat()
    (OUT_DIR / "py_compile_stdout.txt").write_bytes(pc_res.stdout)
    (OUT_DIR / "py_compile_stderr.txt").write_bytes(pc_res.stderr)

    # 3. Executar unittest discover com stdout/stderr separados diretamente do Python
    unittest_cmd = [sys.executable, "-m", "unittest", "discover", "-s", "tests/positioning_v4_2b14_playtest", "-p", "test_*.py", "-v"]
    t0_ut = datetime.datetime.now(datetime.timezone.utc).isoformat()
    ut_res = subprocess.run(unittest_cmd, cwd=str(REPO_ROOT), capture_output=True, check=False)
    t1_ut = datetime.datetime.now(datetime.timezone.utc).isoformat()
    (OUT_DIR / "unittest_canonical_stdout.txt").write_bytes(ut_res.stdout)
    (OUT_DIR / "unittest_canonical_stderr.txt").write_bytes(ut_res.stderr)

    counts = parse_unittest_counts(ut_res.stderr.decode("utf-8", errors="replace"))
    is_canonical = (
        pc_res.returncode == 0
        and ut_res.returncode == 0
        and counts["discovered"] >= 30
        and counts["passed"] == counts["discovered"]
        and counts["failed"] == 0
        and counts["errors"] == 0
        and counts["skipped"] == 0
    )

    exec_2 = {
        "execution_id": "EXEC_002_CANONICAL_DIRECT_PYTHON",
        "command": " ".join(unittest_cmd),
        "py_compile_command": " ".join(py_compile_cmd),
        "py_compile_exit_code": pc_res.returncode,
        "working_directory": ".",
        "python_executable": sys.executable,
        "python_version": sys.version.split()[0],
        "start_utc": t0_ut,
        "end_utc": t1_ut,
        "exit_code": ut_res.returncode,
        "discovered": counts["discovered"],
        "passed": counts["passed"],
        "failed": counts["failed"],
        "skipped": counts["skipped"],
        "errors": counts["errors"],
        "stdout_sha256": sha256_bytes(ut_res.stdout),
        "stderr_sha256": sha256_bytes(ut_res.stderr),
        "py_compile_stdout_sha256": sha256_bytes(pc_res.stdout),
        "py_compile_stderr_sha256": sha256_bytes(pc_res.stderr),
        "source_revision_digest": source_digest,
        "canonical_candidate": is_canonical,
    }

    ledger = {
        "schema_version": "2b14_test_execution_ledger_v1",
        "generated_at_utc": t1_ut,
        "data_nature": "SYNTHETIC",
        "executions": [exec_1, exec_2],
        "canonical_execution_id": exec_2["execution_id"] if is_canonical else None,
    }
    (OUT_DIR / "preparation_test_execution_ledger.json").write_text(
        json.dumps(ledger, indent=2, ensure_ascii=False) + "\n", encoding="utf-8"
    )

    reconciliation = {
        "schema_version": "2b14_test_reconciliation_v1",
        "generated_at_utc": t1_ut,
        "data_nature": "SYNTHETIC",
        "review_label": "AUTOMATED_CHECK_PASS" if is_canonical else "AGENT_REVIEWED",
        "historical_exit_code_1_explained": True,
        "historical_exit_code_1_cause": exec_1["root_cause"],
        "historical_execution_canonical": False,
        "canonical_execution_id": exec_2["execution_id"] if is_canonical else None,
        "canonical_exit_code": ut_res.returncode,
        "py_compile_exit_code": pc_res.returncode,
        "discovered": counts["discovered"],
        "passed": counts["passed"],
        "failed": counts["failed"],
        "errors": counts["errors"],
        "skipped": counts["skipped"],
        "source_revision_digest": source_digest,
        "reconciled": is_canonical,
    }
    (OUT_DIR / "preparation_test_reconciliation.json").write_text(
        json.dumps(reconciliation, indent=2, ensure_ascii=False) + "\n", encoding="utf-8"
    )

    # Atualizar offline_tests_result.json para refletir a execução canônica limpa
    (OUT_DIR / "offline_tests_result.json").write_text(
        json.dumps(
            {
                "schema_version": "2b14_offline_tests_v2",
                "generated_at_utc": t1_ut,
                "data_nature": "SYNTHETIC",
                "review_label": "AUTOMATED_CHECK_PASS" if is_canonical else "AGENT_REVIEWED",
                "execution_id": exec_2["execution_id"],
                "command": exec_2["command"],
                "exit_code": ut_res.returncode,
                "py_compile_exit_code": pc_res.returncode,
                "total_scenarios": counts["discovered"],
                "passed": counts["passed"],
                "failed": counts["failed"],
                "errors": counts["errors"],
                "skipped": counts["skipped"],
                "pass_rate_formula": f"{counts['passed']}/{counts['discovered']} (100.0%)" if is_canonical else f"{counts['passed']}/{counts['discovered']}",
                "external_connections": 0,
                "real_processes_started": 0,
                "source_revision_digest": source_digest,
                "stdout_log": "training_runs/positioning_v4_2b14_human_playtest/unittest_canonical_stdout.txt",
                "stderr_log": "training_runs/positioning_v4_2b14_human_playtest/unittest_canonical_stderr.txt",
            },
            indent=2,
            ensure_ascii=False,
        )
        + "\n",
        encoding="utf-8",
    )

    print(json.dumps({"reconciled": is_canonical, "py_compile_exit": pc_res.returncode, "unittest_exit": ut_res.returncode, "counts": counts}))
    return 0 if is_canonical else 1


if __name__ == "__main__":
    sys.exit(main())
