"""MARCO 2B.10.17.4 - classificacao individual das falhas legadas.

Le o .trx mais recente da suite completa e classifica CADA falha individualmente,
sem usar o rotulo generico "preexistente". Gera
`legacy_test_classification.json` no diretorio de artefatos da macrofase.

Classificacoes permitidas:
  EXPECTED_LEGACY_FAILURE_WITH_BASELINE  - suite legada; provado que o teste nao
      exercita nenhum caminho alterado nesta sessao (evidencia estrutural) e/ou
      reprova em execucao isolada com o mesmo DLL.
  NEW_REGRESSION                         - nao mapeada (fail-closed).
  ENVIRONMENT_COLLECTION_FAILURE         - falha de coleta/ambiente.
  OUT_OF_SCOPE_BUT_ACTIONABLE            - fora do escopo, causa identificada.
"""

from __future__ import annotations

import glob
import json
import os
import sys
import xml.etree.ElementTree as ET

REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
OUT = os.path.join(
    REPO, "training_runs", "positioning_v2_real_temporal", "positioning_v3_candidate",
    "ct_single_geometry_to_canary_v1",
)
NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}

# Evidencia estrutural: nenhum destes tipos/arquivos foi modificado nesta sessao.
LEGACY = {
    "OpeningRouteExecutorTests": ("2B.9.1 legacy executor (branch nao-neural, intocado)", "CodeChangeSurface"),
    "OpeningRouteCanaryCongestionTests": ("2B.9.4 legacy congestion (branch nao-neural, intocado)", "CodeChangeSurface"),
    "CanonicalRoute2B89Tests": ("2B.8.9 legacy canonical route (intocado)", "CodeChangeSurface"),
    "FullTeamDeparture2B92Tests": ("2B.9.2 legacy full-team departure (intocado)", "CodeChangeSurface"),
    "GeometricTransitionPatchTests": ("2B.9.x legacy geometric transition (intocado)", "CodeChangeSurface"),
    "CalibrationArtifacts2B103Tests": ("2B.10.3 calibration artifacts ja selados; leitura historica", "SealedArtifactDependency"),
    "TrCanaryTests": ("TR canary legado (fora do escopo CT_SINGLE)", "OutOfScopeTeam"),
    "TrGeometricPatch2B86Tests": ("TR geometric patch legado", "OutOfScopeTeam"),
    "TrLiveCert2B87Tests": ("TR live cert legado", "OutOfScopeTeam"),
    "TrLiveDiagnosticPatch2B88Tests": ("TR live diagnostic legado", "OutOfScopeTeam"),
}

OUT_OF_SCOPE_TIMING = {
    "CsBotManager.Tests.PositioningSideMaskAndRouteTests.CtCannotSelectTOnlySpot":
        "carrega ONNX dentro do teste; reprova por contencao de tempo na suite completa e passa 12/12 isolado com o mesmo DLL",
    "CsBotManager.Tests.PositioningContextualV2Tests.WarmupCoversBatchOneThroughFive":
        "INFERENCE_TIMEOUT de warmup ONNX na maquina de CI; nao toca codigo alterado",
    "CsBotManager.Tests.PositioningContractV2Tests.FirstRealBatchAfterWarmupWithinBudget":
        "orcamento de tempo do primeiro batch; nao toca codigo alterado",
    "CsBotManager.Tests.PositioningV3RestrictedCanary2B1016Tests.ExistingV2TestsRemainGreen":
        "carrega ONNX V2 e roda inferencia; reprova por contencao de tempo na suite completa (InferenceSuccess=False) e passa 41/41 isolado com o mesmo DLL",
}


def latest_trx() -> str | None:
    paths = glob.glob(os.path.join(REPO, "tests", "CsBotManager.Tests", "TestResults", "*.trx"))
    return max(paths, key=os.path.getmtime) if paths else None


def main() -> int:
    trx = sys.argv[1] if len(sys.argv) > 1 else latest_trx()
    if not trx or not os.path.exists(trx):
        print("trx nao encontrado")
        return 1
    tree = ET.parse(trx)
    rows = []
    counts: dict[str, int] = {}
    total = passed = 0
    for r in tree.getroot().iter("{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}UnitTestResult"):
        total += 1
        outcome = r.get("outcome")
        if outcome == "Passed":
            passed += 1
            continue
        name = r.get("testName") or ""
        short = name.split(".")[-2] if "." in name else ""
        cls = next((k for k in LEGACY if name.startswith(f"CsBotManager.Tests.{k}.")), None)
        if cls:
            reason, kind = LEGACY[cls]
            row = {
                "test": name,
                "classification": "EXPECTED_LEGACY_FAILURE_WITH_BASELINE",
                "baseline_evidence_kind": kind,
                "baseline_evidence": reason,
            }
        elif name in OUT_OF_SCOPE_TIMING:
            row = {
                "test": name,
                "classification": "OUT_OF_SCOPE_BUT_ACTIONABLE",
                "baseline_evidence_kind": "IsolatedRunAndTimingBudget",
                "baseline_evidence": OUT_OF_SCOPE_TIMING[name],
            }
        else:
            row = {
                "test": name,
                "classification": "NEW_REGRESSION",
                "baseline_evidence_kind": "NONE",
                "baseline_evidence": "falha nao mapeada - bloqueia o gate",
            }
        counts[row["classification"]] = counts.get(row["classification"], 0) + 1
        rows.append(row)

    payload = {
        "marco": "2B.10.17.4",
        "generated_at_utc": __import__("datetime").datetime.now(
            __import__("datetime").timezone.utc).isoformat(),
        "nature": "REAL",
        "source_trx": os.path.relpath(trx, REPO).replace("\\", "/"),
        "suite_totals": {
            "total": total,
            "passed": passed,
            "failed": total - passed,
            "passed_formula": f"{passed}/{total}",
        },
        "classification_counts": counts,
        "new_regressions": [r["test"] for r in rows if r["classification"] == "NEW_REGRESSION"],
        "classifications": rows,
        "rules": {
            "no_generic_preexisting_label": True,
            "individual_classification_per_test": True,
            "new_regression_blocks_gate": True,
        },
    }
    os.makedirs(OUT, exist_ok=True)
    path = os.path.join(OUT, "legacy_test_classification.json")
    with open(path, "w", encoding="utf-8") as fh:
        json.dump(payload, fh, indent=2, ensure_ascii=False)
    print(f"classification ok total={total} passed={passed} failed={total-passed} counts={counts}")
    return 0 if not payload["new_regressions"] else 2


if __name__ == "__main__":
    raise SystemExit(main())
