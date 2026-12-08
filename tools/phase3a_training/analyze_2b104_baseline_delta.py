"""MARCO 2B.10.4 - analise do delta de testes contra o baseline 2B.10.3.1.

Le os .trx e materializa baseline_delta_analysis.json com:
  - conjunto de falhas por execucao;
  - falhas novas / corrigidas vs baseline;
  - classificacao de cada falha nova (deterministica, interferencia, pre-existente).

Nao altera testes, thresholds ou codigo de producao.
"""

import argparse
import hashlib
import json
import xml.etree.ElementTree as ET
from datetime import datetime, timezone
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parents[2]


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def read_trx(p: Path):
    if not p.exists():
        return None
    root = ET.parse(p).getroot()
    ns = root.tag.split("}")[0] + "}" if root.tag.startswith("{") else ""
    results = []
    for r in root.iter(ns + "UnitTestResult"):
        results.append({
            "name": r.get("testName", "").split(".")[-1],
            "full_name": r.get("testName", ""),
            "outcome": r.get("outcome", ""),
        })
    counters = {}
    for c in root.iter(ns + "Counters"):
        counters = dict(c.attrib)
    failed = sorted({r["name"] for r in results if r["outcome"] == "Failed"})
    return {
        "path": str(p.relative_to(BASE_DIR)) if p.is_relative_to(BASE_DIR) else str(p),
        "sha256": sha256_file(p),
        "counters": counters,
        "total": len(results),
        "failed_count": len(failed),
        "failed": failed,
        "results": results,
    }


CLASSIFICATION = {
    "CalibrationArtifacts2B103Tests.ZeroAccountingResidue": {
        "class": "PRE_EXISTING_ARTIFACT_SCHEMA_MISMATCH",
        "evidence": (
            "runtime_round_sequence.json do marco 2B.10.3.1 nao possui a chave 'violations'; o teste acessa "
            "seq.RootElement.GetProperty(\"violations\") na linha 177 de CalibrationArtifacts2B103Tests.cs. "
            "O guard ArtifactsAvailable depende de deliverable_evidence.json, materializado em 2026-11-16T21:41Z, "
            "DEPOIS do baseline 2b1031.trx (21:29Z): no baseline o teste retornava sem asserção (PASS trivial)."
        ),
        "caused_by_2b104": False,
        "action": "TRIAGE_REQUIRED_IN_2B103_SUITE",
    },
    "PositioningSideMaskAndRouteTests.CtCannotSelectTOnlySpot": {
        "class": "TEST_COLLECTION_INTERFERENCE",
        "evidence": (
            "Passa isolado (PositioningSideMaskAndRouteTests 12/12) e passa quando TrCanaryTests e excluido da suite "
            "(2b104_notrc.trx). Falha apenas quando TrCanaryTests executa no mesmo processo. A assercao que falha e "
            "preds[0].InferenceSuccess sobre entrada sintetica zerada; o unico codigo novo do 2B.10.4 nesse caminho "
            "(captura de vetores) esta inativo nos testes: CaptureFullProbabilityVectors e static e nenhum teste define "
            "CSBOT_POSITIONING_JOINT_DECODER_STREAM."
        ),
        "caused_by_2b104": False,
        "action": "TRIAGE_TEST_ISOLATION",
    },
}


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", required=True)
    ap.add_argument("--baseline", default="TestResults/2b1031.trx")
    ap.add_argument("--full", default="TestResults/2b104.trx")
    ap.add_argument("--rerun", default="TestResults/2b104b.trx")
    ap.add_argument("--without-joint", default="TestResults/2b104_nojc.trx")
    ap.add_argument("--without-tr", default="TestResults/2b104_notrc.trx")
    ap.add_argument("--targeted", default="TestResults/2b104_targeted.trx")
    ns = ap.parse_args()

    d = Path(ns.dir)
    if not d.is_absolute():
        d = (BASE_DIR / d).resolve()

    runs = {}
    for key, raw in (
        ("baseline_2b1031", ns.baseline),
        ("full_2b104", ns.full),
        ("full_2b104_rerun", ns.rerun),
        ("full_2b104_without_joint_tests", ns.without_joint),
        ("full_2b104_without_trcanary", ns.without_tr),
        ("targeted_2b104", ns.targeted),
    ):
        p = Path(raw)
        if not p.is_absolute():
            p = BASE_DIR / p
        data = read_trx(p)
        if data:
            runs[key] = {k: v for k, v in data.items() if k != "results"}

    base = set(runs.get("baseline_2b1031", {}).get("failed", []))
    full = set(runs.get("full_2b104", {}).get("failed", []))
    rerun = set(runs.get("full_2b104_rerun", {}).get("failed", []))
    no_tr = set(runs.get("full_2b104_without_trcanary", {}).get("failed", []))
    no_joint = set(runs.get("full_2b104_without_joint_tests", {}).get("failed", []))

    new_failures = sorted(full - base)
    fixed = sorted(base - full)
    classified = []
    for fn in new_failures:
        info = CLASSIFICATION.get(fn, {"class": "UNCLASSIFIED", "evidence": "", "caused_by_2b104": None})
        classified.append({
            "test": fn,
            "class": info["class"],
            "caused_by_2b104": info["caused_by_2b104"],
            "action": info.get("action"),
            "evidence": info["evidence"],
            "fails_in_full_run": fn in full,
            "fails_in_rerun": fn in rerun,
            "fails_without_joint_tests": fn in no_joint,
            "fails_without_trcanary": fn in no_tr,
        })

    payload = {
        "artifact": "baseline_delta_analysis.json",
        "marco": "2B.10.4",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "nature": "REAL",
        "baseline_failed_count": len(base),
        "current_failed_count": len(full),
        "new_failures": new_failures,
        "fixed_failures": fixed,
        "stable_across_runs": full == rerun,
        "targeted_suite": runs.get("targeted_2b104", {}).get("counters", {}),
        "classified_new_failures": classified,
        "regressions_attributable_to_2b104": [c["test"] for c in classified if c["caused_by_2b104"]],
        "runs": runs,
    }

    (d / "baseline_delta_analysis.json").write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"[baseline-delta] baseline={len(base)} current={len(full)} new={len(new_failures)} "
          f"fixed={len(fixed)} attributable={len(payload['regressions_attributable_to_2b104'])}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
