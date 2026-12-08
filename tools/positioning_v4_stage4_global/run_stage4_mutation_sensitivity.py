#!/usr/bin/env python3
"""
Stage 4 — Mutation Sensitivity (20 Mutantes Comportamentais exatos da Secao 23) em Sandbox Isolado.
Nunca modifica o workspace canonico.
"""
from __future__ import annotations

import datetime as dt
import json
import shutil
import subprocess
from pathlib import Path
from typing import List, Tuple

REPO = Path(__file__).resolve().parents[2]
OUT_DIR = REPO / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/stage4_global_coordination_v1"
SANDBOX = OUT_DIR / "scratch/mut_sandbox_s4"

F_ECON = "src/CsBotManager/PositioningV4/Stage4Global/PositioningV4Stage4EconomyAndBuyPolicy.cs"
F_INFO = "src/CsBotManager/PositioningV4/Stage4Global/PositioningV4Stage4InfoCommsAndUtility.cs"
F_GLOB = "src/CsBotManager/PositioningV4/Stage4Global/PositioningV4Stage4GlobalCoordinator.cs"

# 20 mutants matching every item in Section 23
MUTANTS: List[Tuple[str, str, str, str]] = [
    ("M01_spend_nonexistent_money", F_ECON,
     "if (cost <= 0 || money < cost) return false;",
     "if (cost <= 0) return false;"),
    ("M02_buy_after_window_closed", F_ECON,
     "if (!buyWindowOpen)",
     "if (false && !buyWindowOpen)"),
    ("M03_ignore_ct_defuse_kit", F_ECON,
     "if (p.Team == FiveVFiveTeamSide.CT && !kit && kitsNeeded > 0 && TrySpend(CostDefuseKit, \"defuse_kit\"))",
     "if (false)"),
    ("M04_select_execute_without_smoke", F_GLOB,
     "if (econClass == Stage4EconomyClass.ECO || totalSmokes == 0)",
     "if (false && econClass == Stage4EconomyClass.ECO)"),
    ("M05_do_not_expire_information", F_INFO,
     ".Where(i => i.ExpiryTick > currentTick)",
     ".Where(i => true)"),
    ("M06_allow_cross_team_info_sharing", F_INFO,
     "if (requesterTeam != targetTeamStore)",
     "if (false && requesterTeam != targetTeamStore)"),
    ("M07_accept_invalid_confidence", F_INFO,
     "if (item == null || double.IsNaN(item.Confidence) || item.Confidence < 0.0 || item.Confidence > 1.0)",
     "if (item == null)"),
    ("M08_replan_without_cooldown", F_GLOB,
     "if (!bombDroppedEmergencyOverride && (tick - lastTick) < DefaultReplanCooldownTicks)",
     "if (false)"),
    ("M09_replan_after_irreversible_state", F_GLOB,
     "if (cur.IsIrreversible && !bombDroppedEmergencyOverride)",
     "if (false && cur.IsIrreversible)"),
    ("M10_keep_old_plan_after_bomb_dropped", F_GLOB,
     "\"RECOVER_DROPPED_BOMB\",",
     "cur.PlanName,"),
    ("M11_allow_two_active_plan_versions", F_GLOB,
     "if (_activePlanByTeam.ContainsKey(team))",
     "if (false && _activePlanByTeam.ContainsKey(team))"),
    ("M12_allow_duplicate_comm_message", F_INFO,
     "if (_dedupeExpiryByKey.TryGetValue(msg.DedupeKey, out int exp) && exp > msg.Tick)",
     "if (false)"),
    ("M13_ignore_structural_handoff_failure", F_GLOB,
     "if (!structuralHandoffOk)\n        {\n            reason = \"STRUCTURAL_HANDOFF_FAILED\";\n            return false;\n        }",
     "if (false)\n        {\n            reason = \"STRUCTURAL_HANDOFF_FAILED\";\n            return false;\n        }"),
    ("M14_hide_utility_failure", F_INFO,
     "UtilityFailureCount++;",
     "// MUTANT_HIDE_UTIL_FAIL"),
    ("M15_allow_reset_denominator_duplicate_round", F_GLOB,
     "if (_denominatorRounds.ContainsKey(roundId))",
     "if (false && _denominatorRounds.ContainsKey(roundId))"),
    ("M16_allow_discarding_failed_round", F_GLOB,
     "if (_denominatorRounds.TryGetValue(roundId, out var r) && r.Started)\n        {\n            reason = \"DISCARDING_STARTED_ROUND_FORBIDDEN\";\n            return false;\n        }",
     "if (_denominatorRounds.TryGetValue(roundId, out var r) && r.Started)\n        {\n            _denominatorRounds.Remove(roundId);\n            reason = \"MUTANT_DISCARDED\";\n            return true;\n        }"),
    ("M17_allow_mixing_builds", F_GLOB,
     "if (LockedBuildSha != null && !string.Equals(LockedBuildSha, buildSha, StringComparison.OrdinalIgnoreCase))",
     "if (false && LockedBuildSha != null)"),
    ("M18_do_not_reset_economy_carryover", F_GLOB,
     "if (resetEconomyCarryover)\n        {\n            _economyBySlot.Clear();",
     "if (false && resetEconomyCarryover)\n        {\n            _economyBySlot.Clear();"),
    ("M19_allow_difficulty_override_security_contract", F_GLOB,
     "if (profile.AllowsUnauthorizedSpecialMovement || profile.AllowsCrossTeamInformationAccess || profile.OverridesMovementAuthority)",
     "if (false)"),
    ("M20_allow_stage5_activation", F_GLOB,
     "Stage5ActivationBlocks++;\n        reason = \"STAGE_5_NOT_AUTHORIZED_IN_STAGE_4\";\n        return false;",
     "reason = \"MUTANT_STAGE5_ON\";\n        return true;"),
]


def main() -> int:
    if SANDBOX.exists():
        shutil.rmtree(SANDBOX)
    SANDBOX.mkdir(parents=True, exist_ok=True)

    shutil.copytree(REPO / "src/CsBotManager", SANDBOX / "src/CsBotManager", ignore=shutil.ignore_patterns("bin", "obj"))
    shutil.copytree(REPO / "tests/CsBotManager.Tests", SANDBOX / "tests/CsBotManager.Tests", ignore=shutil.ignore_patterns("bin", "obj"))

    test_proj = SANDBOX / "tests/CsBotManager.Tests/CsBotManager.Tests.csproj"
    base_r = subprocess.run(
        ["dotnet", "test", str(test_proj), "--filter", "FullyQualifiedName~PositioningV4Stage4GlobalTests",
         "/p:SkipCsBotDeploy=true", "--nologo", "-v", "minimal"],
        capture_output=True, text=True, check=False,
    )
    assert base_r.returncode == 0, f"Baseline failed: {base_r.stdout}\n{base_r.stderr}"

    results = []
    killed = 0
    for mid, rel_file, old, new in MUTANTS:
        tf = SANDBOX / rel_file
        orig = tf.read_text(encoding="utf-8").replace("\r\n", "\n")
        assert old in orig, f"Snippet missing for {mid} in {rel_file}"
        tf.write_text(orig.replace(old, new, 1), encoding="utf-8")
        r = subprocess.run(
            ["dotnet", "test", str(test_proj), "--filter", "FullyQualifiedName~PositioningV4Stage4GlobalTests",
             "/p:SkipCsBotDeploy=true", "--no-restore", "--nologo", "-v", "quiet"],
            capture_output=True, text=True, check=False,
        )
        is_killed = (r.returncode != 0)
        if is_killed:
            killed += 1
        results.append({"mutant_id": mid, "status": "KILLED" if is_killed else "SURVIVED", "exit_code": r.returncode})
        tf.write_text(orig, encoding="utf-8")

    shutil.rmtree(SANDBOX, ignore_errors=True)
    payload = {
        "schema_version": "stage4_mutation_sensitivity_v1",
        "generated_at_utc": dt.datetime.now(dt.timezone.utc).isoformat(),
        "status_classification": "MEASURED",
        "killed": killed,
        "total": len(MUTANTS),
        "ratio": f"{killed}/{len(MUTANTS)}",
        "verdict": "PASS" if killed == len(MUTANTS) else "FAIL",
        "mutants": results,
    }
    (OUT_DIR / "stage4_mutation_sensitivity.json").write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"verdict": payload["verdict"], "killed": killed, "total": len(MUTANTS), "survived": [m["mutant_id"] for m in results if m["status"] == "SURVIVED"]}))
    return 0 if killed == len(MUTANTS) else 1


if __name__ == "__main__":
    raise SystemExit(main())
