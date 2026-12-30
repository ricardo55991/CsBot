using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CsBotManager.Utility;

public sealed partial class UtilityCoordinationScenarioRunner
{
    private bool _residualClosureMode;
    private readonly List<object> _rcDetailedRecords = new();
    private readonly Dictionary<string, UtilityLineupEntry> _rcCandidateMap = new(StringComparer.OrdinalIgnoreCase);
    private bool _rcEnqueued;
    private float _rcReadyAt = -1f;
    private float _rcStartX, _rcStartY, _rcStartZ;
    private bool _rcThrowSeen;
    private float _rcThrowSeenAt = -1f;
    private bool _rcWithAllyNearby;

    private void EnqueueResidualClosureProbe()
    {
        _rcCandidateMap.Clear();
        // Bloco 2 — Gate A: 5 candidatos de stand-spot / angulo para tr_b_market_smoke_from_apps (2 tentativas cada)
        AddRcSmokeCandidate("RC_S0_Current_A1", -2080f, -544f, -164f, -14.4f, -10.0f, 160f, "S0 atual (-2080,-544) tent 1");
        AddRcSmokeCandidate("RC_S0_Current_A2", -2080f, -544f, -164f, -14.4f, -10.0f, 160f, "S0 atual (-2080,-544) tent 2");
        AddRcSmokeCandidate("RC_S1_Minus14X_A1", -2094f, -544f, -164f, -14.4f, -10.0f, 120f, "S1 -14u X (-2094,-544) tent 1");
        AddRcSmokeCandidate("RC_S1_Minus14X_A2", -2094f, -544f, -164f, -14.4f, -10.0f, 120f, "S1 -14u X (-2094,-544) tent 2");
        AddRcSmokeCandidate("RC_S2_Minus24X_A1", -2104f, -544f, -164f, -14.4f, -10.0f, 120f, "S2 -24u X (-2104,-544) tent 1");
        AddRcSmokeCandidate("RC_S2_Minus24X_A2", -2104f, -544f, -164f, -14.4f, -10.0f, 120f, "S2 -24u X (-2104,-544) tent 2");
        AddRcSmokeCandidate("RC_S3_Minus24X_M10Y_A1", -2104f, -554f, -164f, -14.4f, -10.0f, 120f, "S3 -24X -10Y (-2104,-554) tent 1");
        AddRcSmokeCandidate("RC_S3_Minus24X_M10Y_A2", -2104f, -554f, -164f, -14.4f, -10.0f, 120f, "S3 -24X -10Y (-2104,-554) tent 2");
        AddRcSmokeCandidate("RC_S4_Minus24X_AngAdj_A1", -2104f, -544f, -164f, -12.5f, -12.0f, 120f, "S4 -24X yaw=-12.5 pitch=-12 tent 1");
        AddRcSmokeCandidate("RC_S4_Minus24X_AngAdj_A2", -2104f, -544f, -164f, -12.5f, -12.0f, 120f, "S4 -24X yaw=-12.5 pitch=-12 tent 2");

        // Bloco 2 — Gate B (sem teleporte ao StandSpot): 3 aproximacoes + 1 com aliado TR proximo sobre S2 (-2104,-544)
        AddRcSmokeCandidate("RC_S2_GateB_Front", -2104f, -544f, -164f, -14.4f, -10.0f, 120f, "S2 GateB Frontal (-2104,-340)");
        AddRcSmokeCandidate("RC_S2_GateB_East", -2104f, -544f, -164f, -14.4f, -10.0f, 120f, "S2 GateB Leste (-1920,-520)");
        AddRcSmokeCandidate("RC_S2_GateB_NW", -2104f, -544f, -164f, -14.4f, -10.0f, 120f, "S2 GateB Noroeste (-2180,-430)");
        AddRcSmokeCandidate("RC_S2_GateB_WithAlly", -2104f, -544f, -164f, -14.4f, -10.0f, 120f, "S2 GateB com aliado TR proximo");

        // Bloco 1 — Diagnostico Flash TR A: avaliacao legitima FlashSafetyPolicy + Gate A caso aprovado
        AddRcFlashCandidate("RC_F0_Original_Diag", -120f, -1660f, -168f, 12.0f, -59.5f, "F0 original (para Leste)");
        AddRcFlashCandidate("RC_F1_West_A1", 140f, -1635f, -168f, -165.0f, -24.0f, "F1 RampStaging->Oeste tent 1");
        AddRcFlashCandidate("RC_F1_West_A2", 140f, -1635f, -168f, -165.0f, -24.0f, "F1 RampStaging->Oeste tent 2");
        AddRcFlashCandidate("RC_F2_West_A1", 120f, -1645f, -168f, -155.0f, -32.0f, "F2 Ramp->Oeste alta tent 1");
        AddRcFlashCandidate("RC_F2_West_A2", 120f, -1645f, -168f, -155.0f, -32.0f, "F2 Ramp->Oeste alta tent 2");
        AddRcFlashCandidate("RC_F3_West_A1", -60f, -1650f, -168f, -150.0f, -28.0f, "F3 Rampa->Oeste tent 1");
        AddRcFlashCandidate("RC_F3_West_A2", -60f, -1650f, -168f, -150.0f, -28.0f, "F3 Rampa->Oeste tent 2");
    }

    private void AddRcSmokeCandidate(string id, float x, float y, float z, float yaw, float pitch, float tol, string desc)
    {
        _rcCandidateMap[id] = new UtilityLineupEntry
        {
            LineupId = id,
            MapName = "de_mirage",
            Side = "TR",
            UtilityKind = "smoke",
            TargetSectorId = "mercado",
            TargetSite = "B",
            ThrowOriginX = x,
            ThrowOriginY = y,
            ThrowOriginZ = z,
            ThrowYaw = yaw,
            ThrowPitch = pitch,
            OriginToleranceUnits = tol,
            ThrowType = "STAND",
            PreThrowPauseSeconds = 1.15f,
            DataNature = "REAL_VALIDATED",
            Enabled = true
        };
        _queue.Enqueue(new ScenarioStep(id, desc, id, CsTeam.Terrorist));
    }

    private void AddRcFlashCandidate(string id, float x, float y, float z, float yaw, float pitch, string desc)
    {
        _rcCandidateMap[id] = new UtilityLineupEntry
        {
            LineupId = id,
            MapName = "de_mirage",
            Side = "TR",
            UtilityKind = "flashbang",
            TargetSectorId = "caverna",
            TargetSite = "A",
            ThrowOriginX = x,
            ThrowOriginY = y,
            ThrowOriginZ = z,
            ThrowYaw = yaw,
            ThrowPitch = pitch,
            OriginToleranceUnits = 120f,
            ThrowType = "STAND",
            PreThrowPauseSeconds = 0.85f,
            DataNature = "REAL_VALIDATED",
            Enabled = true
        };
        _queue.Enqueue(new ScenarioStep(id, desc, id, CsTeam.Terrorist));
    }

    private void BeginResidualClosureScenario(ScenarioStep step, float now)
    {
        _rcEnqueued = false;
        _rcThrowSeen = false;
        _rcThrowSeenAt = -1f;
        _activeTaskId = string.Empty;
        _actorSlot = -1;
        _rcWithAllyNearby = step.Id == "RC_S2_GateB_WithAlly";

        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"RC:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        _locomotionDriver.SupportFlash.ResetForRound();
        _locomotionDriver.PlayScheduler.ResetForRound();
        _locomotionDriver.UtilityLifecycle.ResetForRound(Math.Max(1, _plugin.LifecycleManager.CurrentInternalRoundId));
        _locomotionDriver.PerceptionService.ResetForRound(Math.Max(1, _plugin.LifecycleManager.CurrentInternalRoundId));

        if (!_rcCandidateMap.TryGetValue(step.Id, out var cand))
        {
            CompleteRc(false, "CandidateMissing", new { step.Id }, now);
            return;
        }

        var allBots = Utilities.GetPlayers()
            .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.PlayerPawn.Value != null && p.PlayerPawn.Value.Health > 0 && p.PlayerPawn.Value.LifeState == (byte)LifeState_t.LIFE_ALIVE)
            .ToList();
        var ctBots = allBots.Where(p => p.Team == CsTeam.CounterTerrorist).ToList();
        var trBots = allBots.Where(p => p.Team == CsTeam.Terrorist)
            .OrderBy(p => BotLocomotionDriver.HasC4(p) ? 1 : 0)
            .ThenBy(p => !_locomotionDriver.CanExternalWriterModifyWeapon(p.Slot, "UTILITY_TASK_COORDINATOR", false) ? 1 : 0)
            .ThenBy(p => _locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(p.Slot, out _) ? 1 : 0)
            .ToList();

        if (trBots.Count < 3 || ctBots.Count < 1)
        {
            CompleteRc(false, $"InsufficientBots(TR={trBots.Count},CT={ctBots.Count})", new { tr = trBots.Count, ct = ctBots.Count }, now);
            return;
        }

        // Isola CTs longe (Bombsite A para smoke B; Mercado B para flash A) sem LOS
        bool isFlash = cand.UtilityKind == "flashbang";
        int ctIdx = 0;
        foreach (var c in ctBots)
        {
            if (isFlash)
                c.PlayerPawn.Value?.Teleport(new Vector(-2080f - ctIdx * 48f, -544f + (ctIdx % 2) * 48f, -164f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
            else
                c.PlayerPawn.Value?.Teleport(new Vector(-632f - ctIdx * 48f, -2183f + (ctIdx % 2) * 48f, -180f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
            try { _locomotionDriver.BotApi?.Lock(c.Slot, LockKind.All); } catch { }
            ctIdx++;
        }

        var actor = trBots[0];
        _actorSlot = actor.Slot;
        _currentResult!.ThrowerSlot = actor.Slot;
        _currentResult.LineupId = cand.LineupId;

        // Isola demais TRs longe (ou em posicoes realistas Entry/Trader para Flash!)
        for (int i = 1; i < trBots.Count; i++)
        {
            var tb = trBots[i];
            if (isFlash && i == 1)
            {
                // Entry realista na boca da Rampa A olhando para o Site A (Oeste)
                tb.PlayerPawn.Value?.Teleport(new Vector(-120f, -1660f, -168f), new QAngle(0f, -165f, 0f), new Vector(0f, 0f, 0f));
            }
            else if (isFlash && i == 2)
            {
                // Trader realista atras no Staging olhando para o Site A (Oeste)
                tb.PlayerPawn.Value?.Teleport(new Vector(140f, -1580f, -168f), new QAngle(0f, -165f, 0f), new Vector(0f, 0f, 0f));
            }
            else if (_rcWithAllyNearby && i == 1)
            {
                // Aliado TR proximo mas fora da linha de tiro do thrower (-2104, -544 -> leste)
                tb.PlayerPawn.Value?.Teleport(new Vector(-2104f, -380f, -164f), new QAngle(0f, -90f, 0f), new Vector(0f, 0f, 0f));
            }
            else
            {
                tb.PlayerPawn.Value?.Teleport(new Vector(1216f - (i * 48f), -120f + ((i % 2) * 48f), -168f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
            }
            try { _locomotionDriver.BotApi?.Lock(tb.Slot, LockKind.All); } catch { }
        }

        // Posicao inicial do lancador (Gate A = StandSpot; Gate B = ponto de aproximacao sem teleporte ao StandSpot!)
        (_rcStartX, _rcStartY, _rcStartZ) = step.Id switch
        {
            "RC_S2_GateB_Front" => (-2104f, -340f, -164f),
            "RC_S2_GateB_East" => (-1920f, -520f, -164f),
            "RC_S2_GateB_NW" => (-2180f, -430f, -164f),
            "RC_S2_GateB_WithAlly" => (-2180f, -540f, -164f),
            _ => (cand.ThrowOriginX, cand.ThrowOriginY, cand.ThrowOriginZ)
        };

        try { _locomotionDriver.BotApi?.Unlock(actor.Slot, LockKind.All); } catch { }
        actor.RemoveWeapons();
        actor.GiveNamedItem("weapon_knife");
        actor.GiveNamedItem("weapon_ak47");
        actor.GiveNamedItem(isFlash ? "weapon_flashbang" : "weapon_smokegrenade");
        actor.PlayerPawn.Value?.Teleport(new Vector(_rcStartX, _rcStartY, _rcStartZ), new QAngle(0f, cand.ThrowYaw, 0f), new Vector(0f, 0f, 0f));

        // Para Flash: avalia FlashSafetyPolicy legitimamente SEM relaxar nada!
        if (isFlash)
        {
            var allies = new List<FlashAllyStateSnapshot>
            {
                new(actor.Slot, actor.PlayerName ?? "Thrower", CsTeam.Terrorist, cand.ThrowOriginX, cand.ThrowOriginY, cand.ThrowOriginZ, 0f, 0f, 0f, cand.ThrowYaw, cand.ThrowPitch, false, true),
                new(trBots[1].Slot, trBots[1].PlayerName ?? "Entry", CsTeam.Terrorist, -120f, -1660f, -168f, 0f, 0f, 0f, -165f, 0f, false, true),
                new(trBots[2].Slot, trBots[2].PlayerName ?? "Trader", CsTeam.Terrorist, 140f, -1580f, -168f, 0f, 0f, 0f, -165f, 0f, false, true)
            };
            var pol = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.Evaluate(
                actor.Slot, CsTeam.Terrorist, hasValidGeometricTarget: true,
                cand.ThrowOriginX, cand.ThrowOriginY, cand.ThrowOriginZ,
                cand.ThrowPitch, cand.ThrowYaw, "STAND", allies,
                isPreValidatedLineup: true, callerContext: $"RC_{step.Id}", lineupId: cand.LineupId);
            if (!pol.Approved)
            {
                CompleteRc(false, $"PolicyRejected:{pol.ReasonCode}", new
                {
                    candidate_id = step.Id,
                    kind = "flashbang",
                    origin = new[] { cand.ThrowOriginX, cand.ThrowOriginY, cand.ThrowOriginZ },
                    yaw = cand.ThrowYaw,
                    pitch = cand.ThrowPitch,
                    policy_approved = false,
                    policy_reason = pol.ReasonCode,
                    policy_detail = pol.Detail,
                    predicted_pop = new[] { MathF.Round(pol.PredictedPop.X, 1), MathF.Round(pol.PredictedPop.Y, 1), MathF.Round(pol.PredictedPop.Z, 1) },
                    exposed_ally_slots = pol.PotentiallyExposedAllySlots,
                    closest_ally_dist_3d = MathF.Round(pol.ClosestAllyDist3D, 1),
                    occlusion_proof_available = pol.OcclusionProofAvailable
                }, now);
                return;
            }
        }

        _rcReadyAt = now + 0.40f;
    }

    private void TickResidualClosureScenario(ScenarioStep step, float now, float elapsed)
    {
        if (!_rcCandidateMap.TryGetValue(step.Id, out var cand)) return;

        if (!_rcEnqueued)
        {
            if (now < _rcReadyAt) return;
            _rcEnqueued = true;
            bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueLineupTask(
                _actorSlot, cand, $"RC:{step.Id}", out string taskId, out var cat, out string det,
                navigationTimeoutSeconds: 12.0f, ignoreSectorCooldown: true);
            _activeTaskId = taskId;
            _currentResult!.TaskEnqueued = ok;
            if (!ok)
            {
                CompleteRc(false, $"EnqueueFailed:{cat}:{det}", new
                {
                    candidate_id = step.Id,
                    origin = new[] { cand.ThrowOriginX, cand.ThrowOriginY, cand.ThrowOriginZ },
                    yaw = cand.ThrowYaw,
                    pitch = cand.ThrowPitch,
                    cat = cat.ToString(),
                    det
                }, now);
            }
            return;
        }

        var trace = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_activeTaskId);
        if (trace == null)
        {
            if (elapsed >= 4.0f) CompleteRc(false, "TraceNotFound", new { task = _activeTaskId }, now);
            return;
        }

        if (!_rcThrowSeen && trace.GrenadeThrownConfirmed)
        {
            _rcThrowSeen = true;
            _rcThrowSeenAt = now;
        }

        bool isCancelled = trace.FinalStage == "Cancelled" || trace.FinalStage == "Rejected";
        bool detReady = trace.DetonationConfirmed && (cand.UtilityKind != "flashbang" || (now - _rcThrowSeenAt) >= 2.2f);
        bool waitedLongEnough = _rcThrowSeen && (now - _rcThrowSeenAt) >= 6.0f;

        if (isCancelled || detReady || waitedLongEnough || elapsed >= 18.0f)
        {
            bool pass = trace.GrenadeThrownConfirmed
                && trace.DetonationConfirmed
                && trace.TacticalEffectVerified
                && (cand.UtilityKind != "flashbang" || trace.MaxAllyBlindDuration < 0.75f);
            bool isReplaying = false;
            try { isReplaying = _locomotionDriver.BotApi?.IsReplaying(_actorSlot) ?? false; } catch { }
            CompleteRc(pass,
                $"stage={trace.FinalStage} thrown={trace.GrenadeThrownConfirmed} det={trace.DetonationConfirmed} eff={trace.TacticalEffectVerified} blind={trace.AlliesBlindedCount}({trace.MaxAllyBlindDuration:F2}s) detail={trace.TacticalEffectDetail}",
                new
                {
                    candidate_id = step.Id,
                    kind = cand.UtilityKind,
                    start_origin = new[] { _rcStartX, _rcStartY, _rcStartZ },
                    stand_spot = new[] { cand.ThrowOriginX, cand.ThrowOriginY, cand.ThrowOriginZ },
                    origin_tolerance_units = cand.OriginToleranceUnits,
                    yaw = cand.ThrowYaw,
                    pitch = cand.ThrowPitch,
                    final_stage = trace.FinalStage,
                    arrived_at_stand_spot = trace.ArrivedAtStandSpot,
                    arrival_error_2d = trace.ArrivalError2D,
                    throw_confirmed = trace.GrenadeThrownConfirmed,
                    detonation_confirmed = trace.DetonationConfirmed,
                    tactical_effect_verified = trace.TacticalEffectVerified,
                    tactical_effect_detail = trace.TacticalEffectDetail,
                    release_delta_from_stand_spot = trace.ReleaseDeltaFromStandSpot,
                    release_velocity = trace.ReleaseVelocity,
                    release_pitch = trace.ReleasePitch,
                    release_posture = trace.ReleasePosture,
                    nearest_ally_dist_at_release = trace.NearestAllyDistAtRelease,
                    landing_position = trace.LandingPosition,
                    landing_error_2d = trace.LandingError2D,
                    allies_blinded_count = trace.AlliesBlindedCount,
                    max_ally_blind_duration = trace.MaxAllyBlindDuration,
                    is_replaying_at_end = isReplaying,
                    cancel_category = trace.CancelOrRejectCategory,
                    cancel_detail = trace.CancelOrRejectDetail
                }, now);
        }
    }

    private void CompleteRc(bool passed, string summary, object detail, float now)
    {
        _rcDetailedRecords.Add(new
        {
            scenario_id = _current?.Id ?? "unknown",
            passed,
            summary,
            data_nature = "CONTROLLED_SERVER_SCENARIO",
            detail
        });
        CompleteScenario(passed, summary, now);
    }
}
