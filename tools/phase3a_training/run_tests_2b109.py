"""
MARCO 2B.10.9 - Executor deterministico dos testes novos (24) e herdados (2B.10.5..2B.10.8).
Materializa `state_balance_v1/state_balance_test_result.json`.
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path
from typing import Any, Dict, List

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_state_balance_common_2b109 as S  # noqa: E402

SUITES = [
    ("2B.10.9", "tests", "test_state_balance_2b109.py"),
    ("2B.10.8", "tests", "test_v3_retrain_2b108.py"),
    ("2B.10.7", "tools/phase3a_training/tests", "test_retrain_preflight_2b107.py"),
    ("2B.10.6", "tools/phase3a_training/tests", "test_full_materialization_2b106.py"),
    ("2B.10.5.1", "tools/phase3a_training/tests", "test_preflight_seal_2b1051.py"),
    ("2B.10.5", "tools/phase3a_training/tests", "test_spot_target_v2.py"),
]


def main() -> int:
    results: List[Dict[str, Any]] = []
    total_tests = 0
    all_pass = True

    for marco, start_dir, pattern in SUITES:
        target = f"{start_dir}/{pattern}"
        cmd = [sys.executable, "-m", "pytest", target, "-q"]
        proc = subprocess.run(cmd, cwd=str(C.REPO), capture_output=True, text=True, encoding="utf-8", errors="replace")
        out = (proc.stdout or "") + "\n" + (proc.stderr or "")
        m = re.search(r"(\d+)\s+passed", out)
        ran = int(m.group(1)) if m else 0
        m_t = re.search(r"in\s+([0-9.]+)s", out)
        elapsed = float(m_t.group(1)) if m_t else 0.0
        ok = proc.returncode == 0 and ran > 0
        total_tests += ran
        if not ok:
            all_pass = False
        results.append(
            {
                "marco": marco,
                "path": f"{start_dir}/{pattern}",
                "tests_run": ran,
                "elapsed_seconds": elapsed,
                "passed": ok,
                "returncode": proc.returncode,
                "tail": out.strip().splitlines()[-4:] if not ok else [],
            }
        )
        print(f"[tests][{marco}] ran={ran} ok={ok} ({elapsed:.2f}s)")

    payload = {
        "artifact": "state_balance_test_result",
        "marco": S.MARCO_2B109,
        "nature": "REAL",
        "review_label": "AUTOMATED_CHECK_PASS" if all_pass else "AUTOMATED_CHECK_FAIL",
        "generated_at_utc": C.utcnow(),
        "total_tests_run": total_tests,
        "all_passed": all_pass,
        "suites": results,
    }
    sha = C.json_dump(S.SB_DIR / "state_balance_test_result.json", payload)
    print(f"[tests] total={total_tests} all_passed={all_pass} sha256={sha[:16]}")
    return 0 if all_pass else 1


if __name__ == "__main__":
    raise SystemExit(main())
