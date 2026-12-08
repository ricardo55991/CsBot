"""MARCO 2B.10.6 - verificacao de autoconsistencia do deliverable_evidence.

Recomputa o SHA-256 de cada artefato indexado, confere o JUnit registrado em
targeted_test_result.json e reavalia os gates declarados em findings.json.

Uso:
    python tools/phase3a_training/verify_full_2b106_evidence.py           # somente leitura
    python tools/phase3a_training/verify_full_2b106_evidence.py --write   # grava evidence_selfcheck.json
"""
from __future__ import annotations

import hashlib
import json
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
RUN = REPO / "training_runs/positioning_v2_real_temporal/spot_target_repair_v1"
OUT = RUN / "full_materialization_v1"
SELF = "evidence_selfcheck.json"


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with Path(p).open("rb") as f:
        for c in iter(lambda: f.read(1 << 20), b""):
            h.update(c)
    return h.hexdigest()


def load(p: Path):
    return json.loads(Path(p).read_text(encoding="utf-8"))


def main() -> int:
    write = "--write" in sys.argv[1:]
    ev = load(OUT / "deliverable_evidence.json")
    findings = load(OUT / "findings.json")
    tests = load(OUT / "targeted_test_result.json")

    problems: list[str] = []
    targets = [a for a in ev["artifacts"] if not a["path"].endswith(SELF)]

    for a in targets:
        p = REPO / a["path"]
        if not p.exists():
            problems.append(f"MISSING {a['path']}")
            continue
        if sha256_file(p) != a["sha256"]:
            problems.append(f"HASH_MISMATCH {a['path']}")
        if len(a["sha256"]) != 64:
            problems.append(f"NOT_64_HEX {a['path']}")
        if p.stat().st_size != a["bytes"]:
            problems.append(f"BYTES_MISMATCH {a['path']}")

    jp = REPO / tests["junit_xml"]["path"]
    if not jp.exists():
        problems.append(f"MISSING_JUNIT {tests['junit_xml']['path']}")
    else:
        if sha256_file(jp) != tests["junit_xml"]["sha256"]:
            problems.append("JUNIT_HASH_MISMATCH")
        if jp.stat().st_size != tests["junit_xml"]["bytes"]:
            problems.append("JUNIT_BYTES_MISMATCH")

    if findings["gates_failed"]:
        problems.append(f"GATES_FAILED {findings['gates_failed']}")
    if findings["verdict"] != ev["verdict"]:
        problems.append("VERDICT_DIVERGENCE findings vs evidence")
    if tests["classification"] != "AUTOMATED_CHECK_PASS":
        problems.append(f"TESTS {tests['classification']}")
    if ev["missing"]:
        problems.append(f"DECLARED_MISSING {ev['missing']}")

    out = {
        "artifact": "evidence_selfcheck",
        "marco": "2B.10.6",
        "nature": "REAL",
        "review_label": "AUTOMATED_CHECK_PASS" if not problems else "AUTOMATED_CHECK_FAIL",
        "artifacts_checked": len(targets),
        "indexed_total": len(ev["artifacts"]),
        "excluded_from_recount": ["deliverable_evidence.json", SELF],
        "groups": {g: sum(1 for a in targets if a["group"] == g)
                   for g in sorted({a["group"] for a in targets})},
        "junit_checked": tests["junit_xml"]["path"],
        "verdict": findings["verdict"],
        "problems": problems,
        "pass": not problems,
    }
    print(json.dumps(out, indent=1, ensure_ascii=False))
    if write:
        (OUT / SELF).write_text(json.dumps(out, indent=2, ensure_ascii=False) + "\n",
                                encoding="utf-8")
        print(f"escrito: {OUT / SELF}")
    return 0 if not problems else 1


if __name__ == "__main__":
    sys.exit(main())
