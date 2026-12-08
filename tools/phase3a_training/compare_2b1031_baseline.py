"""Compara nomes de testes com falha entre dois TRX e exige zero falha nova."""

import json
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}

BASELINE_2B103 = [
    "CanonicalRoute2B89Tests.ProjectionSynchronizesOrderedAndTransitionWaypoints",
    "FullTeamDeparture2B92Tests.RootBlockCauseIsPreservedAfterRepath",
    "GeometricTransitionPatchTests.FailedStepUpReturnsAuthority",
    "OpeningRouteCanaryCongestionTests.DeadlineIncludesOnlyVerifiedDelay",
    "OpeningRouteCanaryCongestionTests.RecoveryAttemptIsLimitedToOne",
    "OpeningRouteCanaryCongestionTests.RecoveryUsesValidatedLateralWaypoint",
    "OpeningRouteCanaryCongestionTests.TimeoutCannotBeHiddenByUnlimitedExtension",
    "OpeningRouteCanaryCongestionTests.WeaponIsReadyBeforeContact",
    "OpeningRouteExecutorTests.FalseTeammateBlockIsRejected",
    "OpeningRouteExecutorTests.RealTeammateBlockerRequiresAllConditions",
    "OpeningRouteExecutorTests.ValidRepathRecoveryStaysWithinCorridor",
    "OpeningRouteExecutorTests.WeaponIsReadyBeforeContact",
    "PositioningContextualV2Tests.WarmupCoversBatchOneThroughFive",
    "TrCanaryTests.PlannerCannotChangeBombsite",
    "TrCanaryTests.RouteAndAuthorityAccountingClose",
    "TrCanaryTests.TrGeometricHarnessSimulationPassesGates",
    "TrCanaryTests.TrGeometricTransitionsProjectToNavMesh",
    "TrGeometricPatch2B86Tests.BKitchenUsesHouseAndAppsHall",
    "TrGeometricPatch2B86Tests.ContinuousJumpIsImpossible",
    "TrGeometricPatch2B86Tests.GeometricHarness2B86Passes40Repetitions",
    "TrLiveCert2B87Tests.ContinuousJumpIsImpossible",
    "TrLiveDiagnosticPatch2B88Tests.ContinuousJumpIsImpossible",
    "TrLiveDiagnosticPatch2B88Tests.WaypointCannotAdvanceBeforePortalCrossing",
]


def failed_names(trx: Path):
    tree = ET.parse(trx)
    root = tree.getroot()
    out = []
    for r in root.iter("{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}UnitTestResult"):
        if r.get("outcome") != "Failed":
            continue
        name = r.get("testName") or ""
        if "." in name:
            name = ".".join(name.split(".")[-2:])
        out.append(name)
    return sorted(set(out))


def main() -> int:
    if len(sys.argv) < 4:
        print("uso: compare_2b1031_baseline.py <baseline.trx|-> <current.trx> <out.json>")
        return 2
    baseline_arg, current, out = sys.argv[1], Path(sys.argv[2]), Path(sys.argv[3])

    baseline = set(BASELINE_2B103)
    if baseline_arg != "-":
        baseline = set(failed_names(Path(baseline_arg)))

    current_failures = set(failed_names(current))
    new_failures = sorted(current_failures - baseline)
    fixed = sorted(baseline - current_failures)

    payload = {
        "artifact": "full_suite_baseline_comparison.json",
        "marco": "2B.10.3.1",
        "baseline_source": baseline_arg,
        "current_trx": str(current),
        "baseline_failure_count": len(baseline),
        "current_failure_count": len(current_failures),
        "baseline_failures": sorted(baseline),
        "current_failures": sorted(current_failures),
        "new_failures": new_failures,
        "fixed_since_baseline": fixed,
        "verdict": "POSITIONING_2B103_REGRESSION_DETECTED" if new_failures else "NO_NEW_TEST_FAILURE",
        "nature": "REAL",
        "formula": {
            "new_failures": f"({len(new_failures)}/{len(current_failures)}) falhas correntes ausentes na baseline",
        },
    }
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
    print(
        f"BASELINE_CMP baseline={len(baseline)} current={len(current_failures)} "
        f"new={len(new_failures)} fixed={len(fixed)} verdict={payload['verdict']}"
    )
    for n in new_failures[:10]:
        print("  NEW:", n)
    return 1 if new_failures else 0


if __name__ == "__main__":
    raise SystemExit(main())
