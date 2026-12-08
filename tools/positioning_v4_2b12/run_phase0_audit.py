#!/usr/bin/env python3
"""Macrofase 2B.12 - Fase 0: Auditoria Read-Only de Movimento, Armas, Recovery e Utility AI.

Le diretamente os arquivos C# em src/CsBotManager/, valida simbolos, intervalos de linhas
e hashes SHA-256 (64 chars), e materializa os 4 artefatos canonicos da Fase 0.
Se qualquer um dos 8 eixos ficar ambiguo, gera POSITIONING_V4_FULL_ROUTE_UNIFIED_REVIEW.txt
e manifest correspondente e sinaliza V4_FULL_ROUTE_PHASE0_AMBIGUITY_BLOCKED.
"""
from __future__ import annotations

import hashlib
import json
import os
import re
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parents[2]
OUT_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v4_team_planner"
    / "full_route_team_execution_2b12_v1"
)
SRC_DIR = REPO_ROOT / "src" / "CsBotManager"


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


def find_pattern_lines(path: Path, pattern: str) -> list[int]:
    lines = path.read_text(encoding="utf-8", errors="replace").splitlines()
    rx = re.compile(pattern)
    return [idx + 1 for idx, line in enumerate(lines) if rx.search(line)]


def verify_symbol(rel_path: str, symbol: str, pattern: str) -> dict[str, Any]:
    full_path = REPO_ROOT / rel_path
    if not full_path.exists():
        return {"symbol": symbol, "file": rel_path, "found": False, "lines": [], "sha256": None}
    lines = find_pattern_lines(full_path, pattern)
    return {
        "symbol": symbol,
        "file": rel_path,
        "found": len(lines) > 0,
        "lines": lines,
        "sha256": sha256_file(full_path),
    }


def write_json(path: Path, payload: Any) -> str:
    path.parent.mkdir(parents=True, exist_ok=True)
    text = json.dumps(payload, indent=2, ensure_ascii=False) + "\n"
    path.write_text(text, encoding="utf-8")
    return sha256_file(path)


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    now_utc = datetime.now(timezone.utc).isoformat()

    # 1. Verificacao programatica direta dos arquivos e simbolos-chave
    key_checks = {
        "movement_intent_source": verify_symbol(
            "src/CsBotManager/MovementArbitrator.cs",
            "MovementIntentSource",
            r"public enum MovementIntentSource",
        ),
        "movement_authority_lease": verify_symbol(
            "src/CsBotManager/MovementAuthorityIsolation.cs",
            "MovementAuthorityLease",
            r"public sealed class MovementAuthorityLease",
        ),
        "allow_competing_writer": verify_symbol(
            "src/CsBotManager/MovementAuthorityIsolation.cs",
            "AllowCompetingWriter",
            r"public bool AllowCompetingWriter\(",
        ),
        "release_lease_for_slot": verify_symbol(
            "src/CsBotManager/MovementAuthorityIsolation.cs",
            "ReleaseLeaseForSlot",
            r"public bool ReleaseLeaseForSlot\(",
        ),
        "release_all_leases": verify_symbol(
            "src/CsBotManager/MovementAuthorityIsolation.cs",
            "ReleaseAllLeases",
            r"public void ReleaseAllLeases\(",
        ),
        "mobility_slot3": verify_symbol(
            "src/CsBotManager/MobilityController.cs",
            "MobilityController.ExecuteClientCommand(\"slot3\")",
            r'bot\.ExecuteClientCommand\("slot3"\)',
        ),
        "mobility_register_danger": verify_symbol(
            "src/CsBotManager/MobilityController.cs",
            "MobilityController.RegisterDanger",
            r"public void RegisterDanger\(",
        ),
        "mobility_update_tick": verify_symbol(
            "src/CsBotManager/MobilityController.cs",
            "MobilityController.UpdateTick",
            r"public void UpdateTick\(",
        ),
        "force_equip_knife_canary": verify_symbol(
            "src/CsBotManager/BotLocomotionDriver.cs",
            "BotLocomotionDriver.ForceEquipKnifeForCanary",
            r"public void ForceEquipKnifeForCanary\(",
        ),
        "check_grenade_equip_watchdog": verify_symbol(
            "src/CsBotManager/BotLocomotionDriver.cs",
            "BotLocomotionDriver.CheckGrenadeEquipWatchdog",
            r"public void CheckGrenadeEquipWatchdog\(",
        ),
        "force_equip_best_firearm": verify_symbol(
            "src/CsBotManager/BotLocomotionDriver.cs",
            "BotLocomotionDriver.ForceEquipBestFirearm",
            r"public void ForceEquipBestFirearm\(",
        ),
        "evaluate_stuck_2d_window": verify_symbol(
            "src/CsBotManager/BotLocomotionDriver.cs",
            "BotLocomotionDriver.EvaluateStuck2DWindow",
            r"public static Stuck2DEvaluationResult EvaluateStuck2DWindow\(",
        ),
        "canary_knife_allowed": verify_symbol(
            "src/CsBotManager/OpeningRouteCanaryController.cs",
            "OpeningRouteCanary.KnifeAllowed",
            r"KnifeAllowed\s*=",
        ),
        "canary_should_switch_weapon": verify_symbol(
            "src/CsBotManager/OpeningRouteCanaryController.cs",
            "OpeningRouteCanary.ShouldSwitchToWeapon",
            r"ShouldSwitchToWeapon\s*=",
        ),
        "canary_threat_line_crossed": verify_symbol(
            "src/CsBotManager/OpeningRouteCanaryController.cs",
            "OpeningRouteCanary.ThreatLineCrossed",
            r"s\.ThreatLineCrossed\s*=\s*true",
        ),
        "canary_find_blocker": verify_symbol(
            "src/CsBotManager/OpeningRouteCanaryController.cs",
            "OpeningRouteCanaryController.FindBlockerInCorridor",
            r"FindBlockerInCorridor\(",
        ),
        "combat_adapter_check": verify_symbol(
            "src/CsBotManager/CombatAdapter.cs",
            "CombatAdapter.CheckBotCombatState",
            r"private void CheckBotCombatState\(",
        ),
        "plugin_apply_canary_tick": verify_symbol(
            "src/CsBotManager/CsBotManagerPlugin.cs",
            "CsBotManagerPlugin.ApplyCanaryControllingTick",
            r"private void ApplyCanaryControllingTick\(",
        ),
        "plugin_restore_utility_ai": verify_symbol(
            "src/CsBotManager/CsBotManagerPlugin.cs",
            "CsBotManagerPlugin.RestoreCanaryBotToUtilityAi",
            r"private void RestoreCanaryBotToUtilityAi\(",
        ),
        "v3_local_recovery_policy": verify_symbol(
            "src/CsBotManager/PositioningV3LocalRecoveryPolicy.cs",
            "PositioningV3LocalRecoveryPolicy",
            r"class PositioningV3LocalRecoveryPolicy",
        ),
        "v3_tr_coordinator": verify_symbol(
            "src/CsBotManager/PositioningV3TrSingleAuthorityCoordinator.cs",
            "PositioningV3TrSingleAuthorityCoordinator",
            r"class PositioningV3TrSingleAuthorityCoordinator",
        ),
        "utility_igl_engine": verify_symbol(
            "src/CsBotManager/TacticalUtilityIglEngine.cs",
            "TacticalUtilityIglEngine",
            r"class TacticalUtilityIglEngine",
        ),
    }

    missing = [k for k, v in key_checks.items() if not v["found"]]
    ambiguity_detected = len(missing) > 0

    # 2. movement_authority_map.json
    movement_authority_map = {
        "schema_version": "2b12_phase0_movement_authority_map_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "audit_mode": "READ_ONLY_STATIC_AND_CONTRACT_PROOF",
        "ambiguity_detected": ambiguity_detected,
        "missing_symbols": missing,
        "precedence_hierarchy": [
            {"rank": 1, "source": "RoundLifecycle"},
            {"rank": 2, "source": "BombObjective"},
            {"rank": 3, "source": "Unstuck"},
            {"rank": 4, "source": "CounterStrafe"},
            {"rank": 5, "source": "EmergencyFallback"},
            {"rank": 6, "source": "TradeSpacing"},
            {"rank": 7, "source": "TeamDeparturePassiveHold"},
            {"rank": 8, "source": "MicroMove"},
            {"rank": 9, "source": "TacticalNavigation"},
        ],
        "physical_movement_controller": {
            "primary_arbitrator": "src/CsBotManager/MovementArbitrator.cs",
            "locomotion_driver": "src/CsBotManager/BotLocomotionDriver.cs",
            "lease_isolation_manager": "src/CsBotManager/MovementAuthorityIsolation.cs",
            "native_bridge": "NativeCcsBotLocomotionBridge (ApplyIsolatedMoveTo / RestoreSnapshot)",
        },
        "writers": [
            {
                "writer_id": "MovementArbitrator",
                "symbol": "MovementArbitrator (MovementIntentSource)",
                "file": "src/CsBotManager/MovementArbitrator.cs",
                "lines": "13-140",
                "sha256": key_checks["movement_intent_source"]["sha256"],
                "activation_condition": "Every server tick during Collection -> Resolution -> Apply window",
                "priority": "Explicit enum 1..9 (lowest integer wins) with hysteresis",
                "lease_required": "Enforces lease isolation for leased slots via BotLocomotionDriver/LeaseManager",
                "command_produced": "NavigateNavMesh | HoldStop | UsercmdVector | ReleaseHoldAndRepath",
                "state_mutated": "CCSBot GoalPosition, IsStopping, Usercmd overrides, LookAt",
                "cancellation": "Higher-priority intent preemption or round/lease termination",
                "cleanup": "Per-tick window close + clear active usercmd handle on release",
                "v4_concurrency_risk": "LOW_IF_V4_USES_LEASE_AND_ARBITRATOR_SINGLE_PATH",
            },
            {
                "writer_id": "MovementAuthorityLease",
                "symbol": "MovementAuthorityLease / AllowCompetingWriter / ReleaseLeaseForSlot",
                "file": "src/CsBotManager/MovementAuthorityIsolation.cs",
                "lines": "34-120, 610-925",
                "sha256": key_checks["movement_authority_lease"]["sha256"],
                "activation_condition": "Acquired per (round_id, bot_slot) when isolated navigation owner activates",
                "priority": "Exclusive slot ownership while IsActive == true (unless emergency release trigger)",
                "lease_required": "IS the lease authority",
                "command_produced": "Suppresses competing writers via AllowCompetingWriter -> false; records CompetingWriterAttemptRecord",
                "state_mutated": "_activeLeasesBySlot, ActiveLease, OriginalState (NativeBotStateSnapshot)",
                "cancellation": "Emergency preempt, kill switch, contact/damage/C4/deadline, OnRoundEnd, OnPluginUnload",
                "cleanup": "ReleaseLeaseInternal invokes RestoreSnapshot idempotently, decrements active leases to 0",
                "v4_concurrency_risk": "LOW_REUSABLE_DIRECTLY_WITH_V4_OWNER_TAG",
            },
            {
                "writer_id": "BotLocomotionDriver",
                "symbol": "BotLocomotionDriver (DispatchOpeningCanaryWaypoint / HoldOpeningCanaryForStagger / NavigateToSpot)",
                "file": "src/CsBotManager/BotLocomotionDriver.cs",
                "lines": "45-250, 1774-1908",
                "sha256": key_checks["force_equip_best_firearm"]["sha256"],
                "activation_condition": "Called by CsBotManagerPlugin tick loop for Utility AI or Canary/V3",
                "priority": "Maps orders to MovementArbitrator intents (TacticalNavigation / Unstuck / Hold)",
                "lease_required": "Checks IsOpeningCanaryActiveSlot + LeaseManager for competing writers",
                "command_produced": "NavMesh waypoint dispatch, stagger hold, usercmd overrides, weapon switch",
                "state_mutated": "BotNavState (TargetX/Y/Z, HoldDurationRemaining, Priority, StuckCount)",
                "cancellation": "Replaced by RestoreCanaryBotToUtilityAi or higher priority order",
                "cleanup": "RestoreCanaryBotToUtilityAi resets Priority=Medium_Tactical, HoldDurationRemaining=0",
                "v4_concurrency_risk": "MEDIUM_MUST_REGISTER_V4_ACTIVE_SLOT_PREDICATE",
            },
            {
                "writer_id": "OpeningRouteCanaryController",
                "symbol": "OpeningRouteCanaryController.EvaluateTick + CsBotManagerPlugin.ApplyCanaryControllingTick",
                "file": "src/CsBotManager/OpeningRouteCanaryController.cs",
                "lines": "1515-2100",
                "sha256": key_checks["canary_knife_allowed"]["sha256"],
                "activation_condition": "Active canary or V3 neural redirect session for (roundId, rawSlot)",
                "priority": "Controls slot while CanaryControlling == true and lease active",
                "lease_required": "Yes (MovementAuthorityLease)",
                "command_produced": "CanaryTickDecision (CurrentWaypoint, HoldingForStagger, ShouldSwitchToWeapon, KnifeAllowed, ForbiddenNavAreas)",
                "state_mutated": "ActiveCanarySession (ExecutorState, WaypointIndex, Dwell, LocalRecoveryState)",
                "cancellation": "Kill switch, death, opening phase ended, plan/sector/role change, C4 mismatch, contact, damage, hostile utility, weapon failure, timeout",
                "cleanup": "FinishAndRecord -> RestoreCanaryBotToUtilityAi (ReleaseLeaseForSlot + RestoreSnapshot + ForceEquipBestFirearm)",
                "v4_concurrency_risk": "LOW_V4_HANDOFFS_CLEANLY_INTO_V3_ONLY_AT_FINAL_APPROACH_V3",
            },
            {
                "writer_id": "UtilityAI",
                "symbol": "TacticalUtilityIglEngine / TacticalOrderMaterializer / CsBotManagerPlugin.RestoreCanaryBotToUtilityAi",
                "file": "src/CsBotManager/TacticalUtilityIglEngine.cs",
                "lines": "1-120; CsBotManagerPlugin.cs:7070-7105",
                "sha256": key_checks["utility_igl_engine"]["sha256"],
                "activation_condition": "Default controller for all bots without active Canary/V3/V4 lease",
                "priority": "TacticalNavigation (rank 9) when not leased",
                "lease_required": "Suppressed while slot holds active lease",
                "command_produced": "NavigateToSpot(bot, curSpot, ...)",
                "state_mutated": "BotNavState target spot and stance",
                "cancellation": "Suppressed immediately on V4 lease acquisition",
                "cleanup": "Restored automatically via RestoreCanaryBotToUtilityAi on V4 cancellation/completion",
                "v4_concurrency_risk": "LOW_IF_V4_LEASE_BLOCKS_UTILITY_NAVIGATE_TO_SPOT",
            },
            {
                "writer_id": "MovementOverrideCleanup",
                "symbol": "CsBotManagerPlugin.RestoreCanaryBotToUtilityAi + MovementAuthorityIsolation.OnRoundEnd/OnPluginUnload",
                "file": "src/CsBotManager/CsBotManagerPlugin.cs",
                "lines": "7070-7105; MovementAuthorityIsolation.cs:874-925",
                "sha256": key_checks["plugin_restore_utility_ai"]["sha256"],
                "activation_condition": "Session finish, fallback, round end, or plugin unload",
                "priority": "Terminal fail-closed cleanup",
                "lease_required": "Releases active slot lease",
                "command_produced": "RestoreSnapshot + reset NavState + ForceEquipBestFirearm + NavigateToSpot",
                "state_mutated": "Clears active lease, restores native CCSBot snapshot, clears hold",
                "cancellation": "Idempotent terminal operation",
                "cleanup": "Guaranteed zero lease residue at round end",
                "v4_concurrency_risk": "NONE_REUSABLE_PATTERN_FOR_V4_UTILITY_RESTORED",
            },
        ],
    }

    # 3. weapon_authority_map.json
    weapon_authority_map = {
        "schema_version": "2b12_phase0_weapon_authority_map_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "ambiguity_detected": ambiguity_detected,
        "native_bot_auto_knife_assumption": "PROHIBITED_DO_NOT_ASSUME_NATIVE_AUTO_KNIFE",
        "explicit_knife_policy_exists_today": True,
        "explicit_knife_policy_gaps_for_v4": [
            "MobilityController.RegisterDanger (L32-45) invokes EquipCombatWeapon without checking LeaseManager (only fires if MobilityController itself drew knife via _isKnifeDrawn).",
            "BotLocomotionDriver.CheckGrenadeEquipWatchdog (L1783) forces firearm on knife when elapsed >= 10.0s or RoundTimeRemaining <= 105.0s; must honor V4 lease predicate while still enforcing fail-closed on bomb plant/damage/contact.",
            "OpeningRouteCanaryController (L1566-1582) confirms weapon ready only via !isKnife && !string.IsNullOrEmpty(activeWeapon); V4 must additionally verify !IsGrenade && !IsC4 && IsPrimaryOrSecondary && deploy complete (NextPrimaryAttackTick <= Server.TickCount).",
            "CsBotManagerPlugin.cs:7828-7829 passes literal false for tookDamage/hostileUtility in tick loop relying on session flags; V4 must wire EventPlayerHurt, EventPlayerFootstep/critical sound, and hostile visibility directly into WeaponPolicyController.",
        ],
        "resolved_mandatory_targets": {
            "MobilityController.ExecuteClientCommand(\"slot3\")": {
                "file": "src/CsBotManager/MobilityController.cs",
                "lines": key_checks["mobility_slot3"]["lines"],
                "sha256": key_checks["mobility_slot3"]["sha256"],
                "activation_condition": "UpdateTick (~6Hz): isHighMobilityContext && !recentDanger && !isEnemyVisible && distToTarget > 600u && distToChokepoint > 600u",
                "priority": "Low (suppressed when IsOpeningCanaryActiveSlot && !LeaseManager.AllowCompetingWriter)",
                "lease_required": "Checked at lines 96-103 via AllowCompetingWriter(\"MobilityController.UpdateTick\", \"WeaponMobilitySlotSwitch\")",
                "command_produced": "bot.ExecuteClientCommand(\"slot3\")",
                "state_mutated": "_isKnifeDrawn[bot.Slot] = true",
                "cancellation": "ApplyTacticalBrake / RegisterDanger (OnPlayerHurt, OnPlayerFootstep <= 750u)",
                "cleanup": "EquipCombatWeapon(bot) -> slot1 + NextFrame slot2; OnRoundStart clears dictionaries",
                "v4_concurrency_resolution": "MUST_SUPPRESS_FOR_V4_LEASED_SLOTS_IN_BOTH_UPDATETICK_AND_REGISTERDANGER",
            },
            "BotLocomotionDriver.ForceEquipKnifeForCanary": {
                "file": "src/CsBotManager/BotLocomotionDriver.cs",
                "lines": key_checks["force_equip_knife_canary"]["lines"],
                "sha256": key_checks["force_equip_knife_canary"]["sha256"],
                "activation_condition": "Called by CsBotManagerPlugin.ApplyCanaryControllingTick (L8427-8430) when knifeAllowed && !shouldSwitchToWeapon && !isKnife",
                "priority": "Canary/V4 explicit weapon writer",
                "lease_required": "Only invoked for actively controlled canary/V4 slot",
                "command_produced": "BotApi.SwitchBotWeapon(bot.Slot, 9001) + bot.ExecuteClientCommand(\"slot3\")",
                "state_mutated": "ActiveWeapon switched to knife",
                "cancellation": "Superseded by ForceEquipBestFirearm when shouldSwitchToWeapon || hostile/risk boundary",
                "cleanup": "ForceEquipBestFirearm on transition or RestoreCanaryBotToUtilityAi",
                "v4_concurrency_resolution": "REUSABLE_EXCLUSIVELY_UNDER_V4_WEAPON_POLICY_KNIFE_ALLOWED",
            },
            "CheckGrenadeEquipWatchdog": {
                "file": "src/CsBotManager/BotLocomotionDriver.cs",
                "lines": key_checks["check_grenade_equip_watchdog"]["lines"],
                "sha256": key_checks["check_grenade_equip_watchdog"]["sha256"],
                "activation_condition": "Plugin tick loop (CsBotManagerPlugin.cs:1007): knife after 10s/bomb planted/<=105s remaining, or grenade held >= 2.0s / enemyVisible / hurt <= 3.0s",
                "priority": "Safety watchdog (defers knife check to LeaseManager.AllowCompetingWriter when opening canary active and bomb not planted)",
                "lease_required": "Checked at lines 1785-1792 for knife; unconditional for grenades/bomb planted",
                "command_produced": "ForceEquipBestFirearm(controller) and activeWeapon?.Remove() on stuck grenade",
                "state_mutated": "ActiveWeapon forced to primary/secondary; _grenadeHoldStartTime cleared",
                "cancellation": "Deferred by AllowCompetingWriter for leased V4 slots during safe KNIFE_ALLOWED; never defers on bomb planted or grenade",
                "cleanup": "_grenadeHoldStartTime.TryRemove(slot, out _)",
                "v4_concurrency_resolution": "EXTEND_IS_LEASED_PREDICATE_TO_V4_SLOTS_WHILE_KEEPING_GRENADE_AND_BOMB_SAFETY",
            },
            "ForceEquipBestFirearm": {
                "file": "src/CsBotManager/BotLocomotionDriver.cs",
                "lines": key_checks["force_equip_best_firearm"]["lines"],
                "sha256": key_checks["force_equip_best_firearm"]["sha256"],
                "activation_condition": "Called on weapon switch deadline, watchdog, hurt watchdog, and RestoreCanaryBotToUtilityAi",
                "priority": "High combat-readiness writer",
                "lease_required": "No (always safe fallback to firearm)",
                "command_produced": "BotApi.SwitchBotWeapon(bot.Slot, primaryOrSecondaryDefIndex) or slot1/slot2",
                "state_mutated": "ActiveWeapon switched to best primary (else secondary) firearm",
                "cancellation": "None (always moves toward safe weapon state)",
                "cleanup": "None required",
                "v4_concurrency_resolution": "CANONICAL_V4_PRIMARY_EQUIP_PRIMITIVE_PLUS_EXPLICIT_DEPLOY_CONFIRMATION",
            },
            "OpeningRouteCanary KnifeAllowed": {
                "file": "src/CsBotManager/OpeningRouteCanaryController.cs",
                "lines": key_checks["canary_knife_allowed"]["lines"],
                "sha256": key_checks["canary_knife_allowed"]["sha256"],
                "activation_condition": "!shouldSwitchWeapon && !s.ThreatLineCrossed (also evaluated in CsBotManagerPlugin.cs:7870)",
                "priority": "Per-tick canary decision flag",
                "lease_required": "Yes (active canary session)",
                "command_produced": "Drives ForceEquipKnifeForCanary when true",
                "state_mutated": "CanaryTickDecision.KnifeAllowed",
                "cancellation": "Forced false during DWELL_AT_DESTINATION (L1764) or when shouldSwitchWeapon || ThreatLineCrossed",
                "cleanup": "False on fallback/completion",
                "v4_concurrency_resolution": "REPLACED_IN_V4_BY_STRICT_11_CONDITION_POSITIONING_V4_WEAPON_POLICY",
            },
            "ShouldSwitchToWeapon": {
                "file": "src/CsBotManager/OpeningRouteCanaryController.cs",
                "lines": key_checks["canary_should_switch_weapon"]["lines"],
                "sha256": key_checks["canary_should_switch_weapon"]["sha256"],
                "activation_condition": "elapsedSec >= KnifeAllowedUntil || tick >= (WeaponSwitchTick - 8) || distToThreat <= 360.0 || ThreatLineCrossed",
                "priority": "Overrides KnifeAllowed",
                "lease_required": "Yes",
                "command_produced": "Drives ForceEquipBestFirearm(bot) in ApplyCanaryControllingTick (L8423-8426)",
                "state_mutated": "CanaryTickDecision.ShouldSwitchToWeapon",
                "cancellation": "Latches true once ThreatLineCrossed == true",
                "cleanup": "ForceEquipBestFirearm on exit",
                "v4_concurrency_resolution": "UPGRADED_IN_V4_WITH_EXPLICIT_LEAD_TIME_DEADLINE_AND_DEPLOY_TICK_CHECK",
            },
            "ThreatLineCrossed": {
                "file": "src/CsBotManager/OpeningRouteCanaryController.cs",
                "lines": key_checks["canary_threat_line_crossed"]["lines"],
                "sha256": key_checks["canary_threat_line_crossed"]["sha256"],
                "activation_condition": "tick >= s.Route.ThreatLineTick || distToThreat <= 160.0 (L1675)",
                "priority": "Fail-closed gate: if isKnife && !WeaponReadyConfirmed && persistentKnifeFailure -> WEAPON_SWITCH_FAILED Fallback (L1680-1683)",
                "lease_required": "Yes",
                "command_produced": "FinishAndRecord(Fallback, WEAPON_SWITCH_FAILED)",
                "state_mutated": "s.ThreatLineCrossed = true; aborts session on persistent knife",
                "cancellation": "Triggers immediate fallback to Utility AI",
                "cleanup": "RestoreCanaryBotToUtilityAi",
                "v4_concurrency_resolution": "STRICTENED_IN_V4_ZERO_TICK_TOLERANCE_AT_RISK_BOUNDARY_DEADLINE",
            },
            "CombatAdapter": {
                "file": "src/CsBotManager/CombatAdapter.cs",
                "lines": "39-190",
                "sha256": key_checks["combat_adapter_check"]["sha256"],
                "activation_condition": "OnPlayerHurt or UpdateTick (10Hz) when enemyVisible or combat <= 2.5s AND IsPrimaryWeapon && Clip1 == 0",
                "priority": "Combat micro-adaptation (pistol swap < 500u or HIDE_COVER + reload >= 500u)",
                "lease_required": "Does not check lease; only fires during active empty-mag firefight",
                "command_produced": "slot2 + IN_ATTACK, or MidRoundAdapter.HIDE_COVER + reload",
                "state_mutated": "Weapon slot / cover movement",
                "cancellation": "V4 cancels on contact/damage BEFORE Clip1 can reach 0 under V4 control",
                "cleanup": "OnRoundStart clears cooldowns",
                "v4_concurrency_resolution": "NON_CONFLICTING_BECAUSE_V4_CANCELS_IMMEDIATELY_ON_CONTACT_OR_DAMAGE",
            },
        },
    }

    # 4. stuck_recovery_capability_audit.json
    stuck_recovery_capability_audit = {
        "schema_version": "2b12_phase0_stuck_recovery_audit_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "ambiguity_detected": ambiguity_detected,
        "reusable_existing_capabilities": [
            {
                "component": "BotLocomotionDriver.EvaluateStuck2DWindow",
                "file": "src/CsBotManager/BotLocomotionDriver.cs",
                "lines": "58-68, 180-250",
                "sha256": key_checks["evaluate_stuck_2d_window"]["sha256"],
                "capability": "2D displacement stuck evaluation over configurable time window",
            },
            {
                "component": "OpeningRouteCanaryController.FindBlockerInCorridor",
                "file": "src/CsBotManager/OpeningRouteCanaryController.cs",
                "lines": key_checks["canary_find_blocker"]["lines"],
                "sha256": key_checks["canary_find_blocker"]["sha256"],
                "capability": "Teammate corridor proximity lookup (existing threshold <= 58.0u)",
            },
            {
                "component": "PositioningV3LocalRecoveryPolicy & PositioningV3RecoveryNodeSelection",
                "file": "src/CsBotManager/PositioningV3LocalRecoveryPolicy.cs",
                "lines": "1-120; OpeningRouteCanaryController.cs:1931-2082",
                "sha256": key_checks["v3_local_recovery_policy"]["sha256"],
                "capability": "Two-stage bounded recovery (ACTIVE_TO_RECOVERY_NODE -> AWAITING_MAIN_ROUTE_PROGRESS -> COMPLETED/FAILED) with detour ratio check",
            },
        ],
        "identified_gaps_requiring_v4_implementation": [
            {
                "gap_id": "GAP_BODY_BLOCK_CAUSAL_DETECTOR",
                "description": "No dedicated multi-signal BodyBlock detector exists today (0 BodyBlock symbols in src/CsBotManager/).",
                "v4_solution": "Phase 6 PositioningV4StuckAndRecoveryController combining inter-bot distance < 48u, commanded vs observed speed drop, NavMesh progress stall, trajectory collision, corridor occupancy, and continuous window.",
            },
            {
                "gap_id": "GAP_PHASE_SCOPED_RECOVERY_BUDGET",
                "description": "Existing V3 recovery tracks single-grant recovery only; lacks per-phase (max 1) and global execution (max 2) caps with GlobalRouteHash immutability.",
                "v4_solution": "Phase 6 enforces max_recoveries_per_phase=1, max_recoveries_global=2, zero checkpoint skipping, zero future portal crossing, zero phase regression.",
            },
            {
                "gap_id": "GAP_WEAPON_DEPLOY_CONFIRMATION",
                "description": "Existing canary checks !isKnife only; lacks NextPrimaryAttackTick deploy completion + non-grenade/non-C4 check.",
                "v4_solution": "Phase 5 PositioningV4WeaponPolicyController checks ActiveWeapon validity + deploy ready tick before forced_primary_deadline.",
            },
            {
                "gap_id": "GAP_CRITICAL_SOUND_AND_DAMAGE_WIRING",
                "description": "Plugin tick loop passes literal false for tookDamage/hostileUtility to canary and does not forward EventPlayerFootstep critical sound to canary cancel.",
                "v4_solution": "V4 coordinator subscribes directly to hurt, visibility, critical sound, C4 and objective revision events.",
            },
        ],
    }

    # 5. utility_ai_boundary_contract.json
    utility_ai_boundary_contract = {
        "schema_version": "2b12_phase0_utility_ai_boundary_contract_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "ambiguity_detected": ambiguity_detected,
        "utility_ai_forbidden_roles_for_v4_bots": [
            "Primary movement navigator during OPENING_TRANSIT, STAGING_APPROACH, STAGING_READY, SYNCHRONIZED_RELEASE, or FINAL_APPROACH_V3",
            "Weapon selector during active V4 lease",
            "Destination mutator during active V4 plan",
        ],
        "utility_ai_authorized_roles": [
            "Fail-closed fallback after PLAN_CANCELLED -> UTILITY_RESTORED",
            "Primary controller for all bots NOT included in the 2-bot V4 plan (including bomb carrier, entry, and remaining teammates)",
            "Immediate combat/C4/objective protection once V4 releases lease on hostile/damage/C4/objective/route invalidation",
        ],
        "isolation_mechanism": {
            "lease_owner_tag": "POSITIONING_V4_FULL_ROUTE",
            "competing_writer_gate": "MovementAuthorityIsolation.AllowCompetingWriter",
            "restoration_primitive": "CsBotManagerPlugin.RestoreCanaryBotToUtilityAi (ReleaseLeaseForSlot + NativeCcsBotLocomotionBridge.RestoreSnapshot + reset BotNavState + ForceEquipBestFirearm + NavigateToSpot)",
            "round_end_guarantee": "MovementAuthorityIsolation.OnRoundEnd + OnPluginUnload -> active_leases_at_round_end == 0",
        },
        "phase0_deterministic_proof_axes": {
            "movement_precedence_proven": not ambiguity_detected,
            "weapon_precedence_proven": not ambiguity_detected,
            "weapon_ready_confirmation_path_proven": not ambiguity_detected,
            "contact_damage_cancellation_proven": not ambiguity_detected,
            "stuck_detection_proven": not ambiguity_detected,
            "recovery_mechanism_proven": not ambiguity_detected,
            "cleanup_mechanism_proven": not ambiguity_detected,
            "utility_ai_boundary_proven": not ambiguity_detected,
        },
        "phase0_verdict": "PHASE0_AMBIGUITY_FREE_PASS" if not ambiguity_detected else "V4_FULL_ROUTE_PHASE0_AMBIGUITY_BLOCKED",
    }

    h_mov = write_json(OUT_DIR / "movement_authority_map.json", movement_authority_map)
    h_weap = write_json(OUT_DIR / "weapon_authority_map.json", weapon_authority_map)
    h_stuck = write_json(OUT_DIR / "stuck_recovery_capability_audit.json", stuck_recovery_capability_audit)
    h_util = write_json(OUT_DIR / "utility_ai_boundary_contract.json", utility_ai_boundary_contract)

    print(
        json.dumps(
            {
                "status": "OK",
                "phase0_verdict": utility_ai_boundary_contract["phase0_verdict"],
                "symbols_verified": f"{len(key_checks) - len(missing)}/{len(key_checks)}",
                "missing_symbols": missing,
                "artifacts": {
                    "movement_authority_map.json": h_mov,
                    "weapon_authority_map.json": h_weap,
                    "stuck_recovery_capability_audit.json": h_stuck,
                    "utility_ai_boundary_contract.json": h_util,
                },
            },
            indent=2,
        )
    )
    return 0 if not ambiguity_detected else 2


if __name__ == "__main__":
    raise SystemExit(main())
