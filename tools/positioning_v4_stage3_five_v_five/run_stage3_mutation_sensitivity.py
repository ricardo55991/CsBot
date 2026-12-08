#!/usr/bin/env python3
"""
Stage 3 — Mutation Sensitivity (18 Mutantes Comportamentais da Secao 23) em Sandbox Isolado.
Nunca modifica o workspace canonico. Copia src/ + tests/ relevantes para scratch/mut_sandbox/
e verifica que 18/18 mutantes sao KILLED por PositioningV4Stage3FiveVFiveTests.
"""
from __future__ import annotations

import datetime as dt
import json
import shutil
import subprocess
from pathlib import Path
from typing import List, Tuple

REPO = Path(__file__).resolve().parents[2]
OUT_DIR = REPO / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/stage3_bot_only_5v5_v1"
SANDBOX = OUT_DIR / "scratch/mut_sandbox"

TARGET_REL = "src/CsBotManager/PositioningV4/FiveVFive/PositioningV4FiveVFiveIntegrationCoordinator.cs"

# 18 mutants covering every item of Section 23
MUTANTS: List[Tuple[str, str, str]] = [
    ("M01_allow_duplicate_movement_authority",
     "if (_authorityBySlot.ContainsKey(slot))\n        {\n            AuthorityCollisionBlocks++;\n            return false;\n        }",
     "if (false && _authorityBySlot.ContainsKey(slot))\n        {\n            AuthorityCollisionBlocks++;\n            return false;\n        }"),
    ("M02_do_not_clear_authority_on_death",
     "bool revoked = _authorityBySlot.Remove(deadSlot);",
     "bool revoked = false;"),
    ("M03_do_not_reset_round_authority",
     "_authorityBySlot.Clear();",
     "// MUTANT_NO_RESET"),
    ("M04_allow_duplicate_plant",
     "if (BombTruth.State == FiveVFiveBombState.PLANTING && BombTruth.PlantingSlot != trSlot)\n        {\n            DuplicatePlantBlocks++;\n            reason = \"DUPLICATE_PLANT_BLOCKED\";\n            return false;\n        }",
     "if (BombTruth.State == FiveVFiveBombState.PLANTING && BombTruth.PlantingSlot != trSlot)\n        {\n            reason = \"MUTANT_DUP_PLANT\";\n            return true;\n        }"),
    ("M05_allow_duplicate_defuse",
     "DuplicateDefuseBlocks++;\n            reason = \"DUPLICATE_DEFUSE_BLOCKED\";\n            return false;",
     "reason = \"MUTANT_DUP_DEFUSE\";\n            return true;"),
    ("M06_ignore_dropped_bomb_on_carrier_death",
     "if (trLoss.BombDropped && BombTruth != null)",
     "if (false && trLoss.BombDropped && BombTruth != null)"),
    ("M07_keep_dead_bot_in_authority_reacquire",
     "if (_deadSlots.Contains(slot)) return false;",
     "if (false && _deadSlots.Contains(slot)) return false;"),
    ("M08_do_not_reassign_defuser_on_member_loss",
     "if (ActiveRetakePlan.DefuserSlot == deadSlot && aliveCts.Count > 0)",
     "if (false && ActiveRetakePlan.DefuserSlot == deadSlot && aliveCts.Count > 0)"),
    ("M09_ignore_contact_recording",
     "_activeContactsBySlot[observerSlot] = rec;",
     "// MUTANT_IGNORE_CONTACT"),
    ("M10_ignore_cancelled_rotation",
     "if (cancelOrFakeDetected || action is FiveVFiveRotationAction.CANCEL_ROTATION or FiveVFiveRotationAction.RETURN_AFTER_FAKE)",
     "if (false && cancelOrFakeDetected)"),
    ("M11_allow_ct_to_pickup_bomb",
     "if (!ValidateTeamWriteBoundary(FiveVFiveTeamSide.TR, trSlot))\n        {\n            reason = \"CT_CANNOT_CARRY_BOMB\";\n            return false;\n        }",
     "if (false)\n        {\n            reason = \"CT_CANNOT_CARRY_BOMB\";\n            return false;\n        }"),
    ("M12_allow_discarding_started_round",
     "if (_denominatorLedger.TryGetValue(roundUniqueId, out var entry) && entry.IncludedInDenominator)\n        {\n            reason = \"DISCARDING_STARTED_ROUND_FORBIDDEN\";\n            return false;\n        }",
     "if (_denominatorLedger.TryGetValue(roundUniqueId, out var entry) && entry.IncludedInDenominator)\n        {\n            _denominatorLedger.Remove(roundUniqueId);\n            reason = \"MUTANT_DISCARDED\";\n            return true;\n        }"),
    ("M13_allow_duplicate_round_id_reset_denominator",
     "if (_denominatorLedger.ContainsKey(roundUniqueId))\n        {\n            reason = \"DUPLICATE_ROUND_ID_FORBIDDEN\";\n            return false;\n        }",
     "if (false)\n        {\n            reason = \"DUPLICATE_ROUND_ID_FORBIDDEN\";\n            return false;\n        }"),
    ("M14_allow_infra_abort_after_round_started",
     "if (entry.IncludedInDenominator && outcomeState == FiveVFiveRoundState.ROUND_INFRASTRUCTURE_ABORT)",
     "if (false && entry.IncludedInDenominator && outcomeState == FiveVFiveRoundState.ROUND_INFRASTRUCTURE_ABORT)"),
    ("M15_allow_mixing_builds_in_denominator",
     "if (SessionBuildSha256 != null && !string.Equals(SessionBuildSha256, buildSha256, StringComparison.OrdinalIgnoreCase))",
     "if (false && SessionBuildSha256 != null)"),
    ("M16_allow_legacy_1451_1449_profile",
     "if (cm.CertifiedRoute.Waypoints.Any(w => w.SourceAreaId == 1451 && w.AreaId == 1449 && w.ProfileKey != null))",
     "if (false)"),
    ("M17_suppress_friendly_blocking_detection",
     "if (d < 28.0)\n        {\n            FriendlyBlockingDetections++;\n            return true;\n        }",
     "if (false && d < 28.0)\n        {\n            FriendlyBlockingDetections++;\n            return true;\n        }"),
    ("M18_omit_retake_abort_save_check",
     "bool abortSave = bombTimeRemainingS < requiredDefuseS;",
     "bool abortSave = false;"),
]


def main() -> int:
    if SANDBOX.exists():
        shutil.rmtree(SANDBOX)
    SANDBOX.mkdir(parents=True, exist_ok=True)

    # Copy minimal src + tests into isolated sandbox
    shutil.copytree(REPO / "src/CsBotManager", SANDBOX / "src/CsBotManager",
                    ignore=shutil.ignore_patterns("bin", "obj"))
    shutil.copytree(REPO / "tests/CsBotManager.Tests", SANDBOX / "tests/CsBotManager.Tests",
                    ignore=shutil.ignore_patterns("bin", "obj"))

    target_file = SANDBOX / TARGET_REL
    orig_text = target_file.read_text(encoding="utf-8").replace("\r\n", "\n")
    test_proj = SANDBOX / "tests/CsBotManager.Tests/CsBotManager.Tests.csproj"

    # Baseline compile & test in sandbox
    base_res = subprocess.run(
        ["dotnet", "test", str(test_proj), "--filter", "FullyQualifiedName~PositioningV4Stage3FiveVFiveTests",
         "/p:SkipCsBotDeploy=true", "--nologo", "-v", "minimal"],
        capture_output=True, text=True, check=False,
    )
    assert base_res.returncode == 0, f"Sandbox baseline failed: {base_res.stdout}\n{base_res.stderr}"

    results = []
    killed = 0
    for mid, old, new in MUTANTS:
        assert old in orig_text, f"Target snippet missing for {mid}"
        mutated = orig_text.replace(old, new, 1)
        target_file.write_text(mutated, encoding="utf-8")
        r = subprocess.run(
            ["dotnet", "test", str(test_proj), "--filter", "FullyQualifiedName~PositioningV4Stage3FiveVFiveTests",
             "/p:SkipCsBotDeploy=true", "--no-restore", "--nologo", "-v", "quiet"],
            capture_output=True, text=True, check=False,
        )
        is_killed = (r.returncode != 0)
        if is_killed:
            killed += 1
        results.append({"mutant_id": mid, "status": "KILLED" if is_killed else "SURVIVED", "exit_code": r.returncode})
        target_file.write_text(orig_text, encoding="utf-8")

    # Clean up sandbox
    shutil.rmtree(SANDBOX, ignore_errors=True)

    payload = {
        "schema_version": "stage3_mutation_sensitivity_v1",
        "generated_at_utc": dt.datetime.now(dt.timezone.utc).isoformat(),
        "status_classification": "MEASURED",
        "killed": killed,
        "total": len(MUTANTS),
        "ratio": f"{killed}/{len(MUTANTS)}",
        "verdict": "PASS" if killed == len(MUTANTS) else "FAIL",
        "mutants": results,
    }
    (OUT_DIR / "stage3_mutation_sensitivity.json").write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"verdict": payload["verdict"], "killed": killed, "total": len(MUTANTS), "survived": [m["mutant_id"] for m in results if m["status"] == "SURVIVED"]}))
    return 0 if killed == len(MUTANTS) else 1


if __name__ == "__main__":
    raise SystemExit(main())
