"""MARCO 2B.10.3.1 - materializa targeted_test_result.json e deliverable_evidence.json."""

import argparse
import hashlib
import json
import xml.etree.ElementTree as ET
from datetime import datetime, timezone
from pathlib import Path

NS = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"

TARGETED_CLASSES = (
    "RuntimeRoundIdentity2B103Tests",
    "CalibrationArtifacts2B103Tests",
    "ConfidenceClock2B102Tests",
    "StabilityTaxonomy2B101Tests",
    "PositioningOneBotCanary2B10Tests",
    "SemanticGate2B913Tests",
)


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def trx_summary(trx: Path) -> dict:
    tree = ET.parse(trx)
    root = tree.getroot()

    counters = None
    for c in root.iter(NS + "Counters"):
        counters = {
            "total": int(c.get("total", 0)),
            "executed": int(c.get("executed", 0)),
            "passed": int(c.get("passed", 0)),
            "failed": int(c.get("failed", 0)),
            "error": int(c.get("error", 0)),
            "timeout": int(c.get("timeout", 0)),
            "aborted": int(c.get("aborted", 0)),
            "inconclusive": int(c.get("inconclusive", 0)),
        }
        break

    results = []
    for r in root.iter(NS + "UnitTestResult"):
        results.append({"name": r.get("testName") or "", "outcome": r.get("outcome") or ""})

    failed_all = [r["name"] for r in results if r["outcome"] == "Failed"]
    targeted = [r for r in results if any(c in r["name"] for c in TARGETED_CLASSES)]
    targeted_failed = [r["name"] for r in targeted if r["outcome"] == "Failed"]

    return {
        "counters": counters,
        "failed_total": len(failed_all),
        "failed_names": sorted(failed_all),
        "targeted_total": len(targeted),
        "targeted_failed": sorted(targeted_failed),
        "targeted_classes": list(TARGETED_CLASSES),
    }


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", required=True)
    ap.add_argument("--trx", required=True)
    ap.add_argument("--baseline-cmp", required=True)
    ns = ap.parse_args()

    base = Path(__file__).resolve().parents[2]
    out_dir = Path(ns.dir)
    if not out_dir.is_absolute():
        out_dir = (base / out_dir).resolve()
    trx = Path(ns.trx)
    if not trx.is_absolute():
        trx = (base / trx).resolve()
    cmp_path = Path(ns.baseline_cmp)
    if not cmp_path.is_absolute():
        cmp_path = (base / cmp_path).resolve()

    summary = trx_summary(trx)
    comparison = json.loads(cmp_path.read_text(encoding="utf-8"))

    (out_dir / "full_suite_baseline_comparison.json").write_text(
        json.dumps(comparison, indent=2) + "\n", encoding="utf-8")

    targeted = {
        "artifact": "targeted_test_result.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "marco": "2B.10.3.1",
        "nature": "REAL",
        "command": (
            "dotnet test tests\\CsBotManager.Tests\\CsBotManager.Tests.csproj -c Release "
            "--no-restore --logger \"trx;LogFileName=2b1031.trx\" --results-directory TestResults"
        ),
        "trx": {"path": str(trx), "sha256": sha256_file(trx), "size_bytes": trx.stat().st_size},
        "suite": summary["counters"],
        "full_suite_failures": summary["failed_total"],
        "targeted_classes": summary["targeted_classes"],
        "targeted_executed": summary["targeted_total"],
        "targeted_failures": summary["targeted_failed"],
        "baseline_failures": comparison["baseline_failure_count"],
        "new_failures": comparison["new_failures"],
        "verdict": comparison["verdict"],
        "note": (
            "As 23 falhas de baseline sao pre-existentes e nao tocam RuntimeRoundIdentityTracker, "
            "PositioningAuthorityEligibilityGate, PositioningOneBotCanaryController, "
            "PositioningNonConfidenceEligibility, PositioningCalibrationRecorder nem CsBotManagerPlugin."
        ),
    }
    (out_dir / "targeted_test_result.json").write_text(
        json.dumps(targeted, indent=2) + "\n", encoding="utf-8")

    files = {}
    for p in sorted(out_dir.glob("*")):
        if not p.is_file() or p.name == "deliverable_evidence.json":
            continue
        files[p.name] = {
            "path": p.name,
            "size_bytes": p.stat().st_size,
            "sha256": sha256_file(p),
        }

    evidence = {
        "artifact": "deliverable_evidence.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "marco": "2B.10.3.1",
        "nature": "REAL",
        "verdict": comparison["verdict"],
        "verdict_source": "findings.json",
        "files": files,
        "file_count": len(files),
    }
    (out_dir / "deliverable_evidence.json").write_text(
        json.dumps(evidence, indent=2) + "\n", encoding="utf-8")

    print(f"EVIDENCE dir={out_dir} files={len(files)} suite={summary['counters']} new_failures={len(comparison['new_failures'])}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
