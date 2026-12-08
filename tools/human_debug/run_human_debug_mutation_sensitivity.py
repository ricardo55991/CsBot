from __future__ import annotations

import json
import shutil
import subprocess
import tempfile
from pathlib import Path

from common import PREP_OUT_DIR, REPO_ROOT, atomic_write_json, utc_now_iso

MUTANTS = [
    {
        "id": "M01_allow_bot_movement_authority_over_human",
        "file": "src/CsBotManager/PositioningV4/HumanCoordination/PositioningV4HumanMatchCoordination.cs",
        "find": "if (_humansBySlot.ContainsKey(targetSlot) || _spectatorSlots.Contains(targetSlot))\n        {\n            HumanAuthorityViolationBlocks++;\n            return false;\n        }",
        "replace": "if (false && _humansBySlot.ContainsKey(targetSlot))\n        {\n            HumanAuthorityViolationBlocks++;\n            return false;\n        }",
        "filter": "FullyQualifiedName~PositioningV4HumanDebugAndNamingTests",
    },
    {
        "id": "M02_allow_cross_team_command_override",
        "file": "src/CsBotManager/PositioningV4/HumanCoordination/PositioningV4HumanMatchCoordination.cs",
        "find": "if (targetTeamOverride.HasValue && targetTeamOverride.Value != senderTeam)",
        "replace": "if (false && targetTeamOverride.HasValue && targetTeamOverride.Value != senderTeam)",
        "filter": "FullyQualifiedName~PositioningV4HumanDebugAndNamingTests",
    },
    {
        "id": "M03_allow_cross_team_debug_bot_slot",
        "file": "src/CsBotManager/PositioningV4/HumanCoordination/PositioningV4HumanMatchCoordination.cs",
        "find": "if (!teamBots.Contains(bs) && _botSlotsByTeam[senderTeam == FiveVFiveTeamSide.CT ? FiveVFiveTeamSide.TR : FiveVFiveTeamSide.CT].Contains(bs))",
        "replace": "if (false && !teamBots.Contains(bs))",
        "filter": "FullyQualifiedName~PositioningV4HumanDebugAndNamingTests",
    },
    {
        "id": "M04_skip_bot_slot_replacement_on_human_join",
        "file": "src/CsBotManager/PositioningV4/HumanCoordination/PositioningV4HumanMatchCoordination.cs",
        "find": "while (bots.Count + 1 > targetTeamSize && bots.Count > 0)",
        "replace": "while (false && bots.Count + 1 > targetTeamSize && bots.Count > 0)",
        "filter": "FullyQualifiedName~PositioningV4HumanDebugAndNamingTests",
    },
    {
        "id": "M05_disable_role_deviation_anti_thrashing_cooldown",
        "file": "src/CsBotManager/PositioningV4/HumanCoordination/PositioningV4HumanMatchCoordination.cs",
        "find": "bool canReplan = (tick - st.LastIntentReplanTick) >= ReplanDeviationCooldownTicks && inferred != st.InferredIntent;",
        "replace": "bool canReplan = inferred != st.InferredIntent;",
        "filter": "FullyQualifiedName~PositioningV4HumanDebugAndNamingTests",
    },
    {
        "id": "M06_omit_post_window_truncated_by_match_end_tag",
        "file": "src/CsBotManager/PositioningV4/HumanCoordination/PositioningV4HumanMatchCoordination.cs",
        "find": 'StatusTag: "POST_WINDOW_TRUNCATED_BY_MATCH_END",',
        "replace": 'StatusTag: "COMPLETE_10S_PRE_AND_10S_POST",',
        "filter": "FullyQualifiedName~PositioningV4HumanDebugAndNamingTests",
    },
    {
        "id": "M07_inject_stage9_class_into_src_for_naming_guard",
        "file": "src/CsBotManager/PositioningV4/HumanCoordination/PositioningV4HumanMatchCoordination.cs",
        "find": "public enum HumanInferredIntent",
        "replace": "public sealed class Stage9ForbiddenCouplingLeak { }\npublic enum HumanInferredIntent",
        "filter": "FullyQualifiedName~PositioningV4HumanDebugAndNamingTests",
    },
    {
        "id": "M08_allow_unapproved_production_promotion_in_global_round",
        "file": "src/CsBotManager/PositioningV4/GlobalRound/PositioningV4GlobalRoundCoordinator.cs",
        "find": 'reason = "PRODUCTION_PROMOTION_NOT_AUTHORIZED";\n        return false;',
        "replace": 'reason = "PRODUCTION_PROMOTION_ALLOWED";\n        return true;',
        "filter": "FullyQualifiedName~PositioningV4GlobalRoundTests",
    },
    {
        "id": "M09_allow_bot_movement_authority_over_spectator",
        "file": "src/CsBotManager/PositioningV4/HumanCoordination/PositioningV4HumanMatchCoordination.cs",
        "find": "if (_humansBySlot.ContainsKey(targetSlot) || _spectatorSlots.Contains(targetSlot))",
        "replace": "if (_humansBySlot.ContainsKey(targetSlot))",
        "filter": "FullyQualifiedName~PositioningV4HumanDebugAndNamingTests",
    },
    {
        "id": "M10_allow_countdown_milestone_flood_duplicate",
        "file": "src/CsBotManager/PositioningV4/HumanCoordination/PositioningV4HumanMatchCoordination.cs",
        "find": "if (remainingSeconds <= threshold + 0.5 && remainingSeconds > (threshold == 5 ? 0.5 : threshold - 15.0) && !_emittedMilestones.Contains(key))",
        "replace": "if (remainingSeconds <= threshold + 0.5 && remainingSeconds > (threshold == 5 ? 0.5 : threshold - 15.0))",
        "filter": "FullyQualifiedName~PositioningV4HumanDebugAndNamingTests",
    },
    {
        "id": "M11_mark_warmup_incident_as_official_not_excluded",
        "file": "src/CsBotManager/PositioningV4/HumanCoordination/PositioningV4HumanMatchCoordination.cs",
        "find": 'IncidentClass = isWarmup ? "WARMUP_INCIDENT" : "OFFICIAL_MATCH_INCIDENT",\n            ExcludedFromOfficialStats = isWarmup,',
        "replace": 'IncidentClass = "OFFICIAL_MATCH_INCIDENT",\n            ExcludedFromOfficialStats = false,',
        "filter": "FullyQualifiedName~PositioningV4HumanDebugAndNamingTests",
    },
    {
        "id": "M12_skip_clearing_warmup_temp_plans_on_transition",
        "file": "src/CsBotManager/PositioningV4/HumanCoordination/PositioningV4HumanMatchCoordination.cs",
        "find": "_warmupTempPlans.Clear();",
        "replace": "// mutated: leaked warmup plans",
        "filter": "FullyQualifiedName~PositioningV4HumanDebugAndNamingTests",
    },
]


def main() -> int:
    results = []
    with tempfile.TemporaryDirectory(prefix="csbot_hd_mut_") as tmp_dir:
        sb = Path(tmp_dir) / "repo"
        shutil.copytree(REPO_ROOT / "src", sb / "src", ignore=shutil.ignore_patterns("bin", "obj"))
        shutil.copytree(REPO_ROOT / "tests" / "CsBotManager.Tests", sb / "tests" / "CsBotManager.Tests", ignore=shutil.ignore_patterns("bin", "obj"))
        shutil.copy2(REPO_ROOT / "AGENTS.md", sb / "AGENTS.md")

        # Baseline build & test in sandbox
        base_run = subprocess.run(
            ["dotnet", "test", str(sb / "tests" / "CsBotManager.Tests" / "CsBotManager.Tests.csproj"),
             "-c", "Release", "/p:SkipCsBotDeploy=true", "--nologo", "--verbosity", "minimal",
             "--filter", "FullyQualifiedName~PositioningV4HumanDebugAndNamingTests|FullyQualifiedName~PositioningV4GlobalRoundTests"],
            capture_output=True, text=True, check=False
        )
        if base_run.returncode != 0:
            raise RuntimeError(f"Sandbox baseline failed: {base_run.stdout}\n{base_run.stderr}")

        for m in MUTANTS:
            target = sb / m["file"]
            orig = target.read_text(encoding="utf-8")
            norm_orig = orig.replace("\r\n", "\n")
            if m["find"] not in norm_orig:
                raise RuntimeError(f"Mutant anchor not found for {m['id']} in {m['file']}")
            mutated = norm_orig.replace(m["find"], m["replace"], 1)
            target.write_text(mutated, encoding="utf-8")
            try:
                r = subprocess.run(
                    ["dotnet", "test", str(sb / "tests" / "CsBotManager.Tests" / "CsBotManager.Tests.csproj"),
                     "-c", "Release", "/p:SkipCsBotDeploy=true", "--nologo", "--verbosity", "minimal",
                     "--filter", m["filter"]],
                    capture_output=True, text=True, check=False
                )
                killed = r.returncode != 0
                results.append({
                    "mutant_id": m["id"],
                    "file": m["file"],
                    "status": "KILLED" if killed else "SURVIVED",
                    "exit_code": r.returncode,
                })
            finally:
                target.write_text(orig, encoding="utf-8")

    killed_n = sum(1 for x in results if x["status"] == "KILLED")
    total_n = len(results)
    payload = {
        "schema_version": "human_debug_mutation_sensitivity_v1",
        "generated_at_utc": utc_now_iso(),
        "data_classification": "REAL",
        "sandbox_isolated": True,
        "killed_count": killed_n,
        "total_mutants": total_n,
        "kill_rate_fraction": f"{killed_n}/{total_n}",
        "status": "PASS" if killed_n == total_n else "FAIL",
        "mutants": results,
    }
    out = PREP_OUT_DIR / "debug_mutation_sensitivity.json"
    atomic_write_json(out, payload)
    print(json.dumps({"killed": killed_n, "total": total_n, "status": payload["status"], "out": str(out.relative_to(REPO_ROOT))}))
    return 0 if killed_n == total_n else 1


if __name__ == "__main__":
    raise SystemExit(main())
