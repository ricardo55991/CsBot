using System.Text.Json;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;

namespace CsBotManager.Utility;

public partial class UtilityCoordinationScenarioRunner
{
    private bool _postLoopClosureMode;
    private readonly List<object> _plcRecords = new();
    private Vector? _plcStartPos;
    private Vector? _plcGoalPos;
    private float _plcMaxMoved2D;
    private float _plcBestDist2D;
    private double _plcInitNavDist;
    private double _plcBestNavDist;
    private bool _plcEnteredCrouchVent;
    private string _plcActiveTaskId = string.Empty;
    private bool _plcSubPhaseDone;
    private long _plcPhysInconsStart;
    private bool _plcHeDetonated;
    private bool _plcFlashDetonated;
    private float _plcDuelStartTime;
    private int _plcBaselineHits;

    private void EnqueuePostLoopClosureSuite()
    {
        _queue.Enqueue(new ScenarioStep("F1_CrouchVentReject_And_CleanStandThrow", "F1: Rejeita contextual em Vents (flags=0x10000) e confirma smoke limpa em chao aberto", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F2_Nav_CtSpawnToA", "F2: CT Spawn -> A sem entrar em Vents flags=0x10000", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F2_Nav_CtSpawnToB", "F2: CT Spawn -> B progresso navegavel real", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F2_Nav_JungleToCt", "F2: Jungle -> CT Spawn sem travar ou pular em parede", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F2_Nav_JungleToConnector", "F2: Jungle -> Conector progresso navegavel real", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F2_Nav_MercadoToB", "F2: Mercado sliver 1449 -> B progresso navegavel real", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F2_Nav_CatwalkToMid", "F2: Catwalk -> Meio progresso navegavel real", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("F2_Nav_RotationWithAlly", "F2: 2 CTs rotacionando juntos CT Spawn -> A sem deadlock", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F3_SafeFlash_AnchorOrSupport", "F3: Flash contextual segura com aliados afastados/atras -> FlashSafetyPolicy aprova e detona", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F3_FlashSafety_BlocksExposedAlly", "F3: Flash contextual bloqueada quando aliado esta exposto a frente", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F3_SafeHe_CtContainment", "F3: HE (44) CT contencao fisica em tapete_b sem aliado proximo -> detona", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F4_AimTelemetry_LiveDuelForensics", "F4: Duelo real registra hitgroup, arma, distancia, postura e pitch vs cabeca", null, CsTeam.CounterTerrorist));
    }

    private void ParkOtherBots(int keepSlot1, int keepSlot2 = -1)
    {
        int idx = 0;
        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || !p.IsBot || !p.PawnIsAlive) continue;
            if (p.Slot == keepSlot1 || p.Slot == keepSlot2) continue;
            var pp = p.PlayerPawn.Value;
            if (pp == null || !pp.IsValid) continue;
            try { _locomotionDriver.BotApi?.Unlock(p.Slot, LockKind.All); } catch { }
            // Estaciona fora de zonas de risco em T Spawn (CT) / Palace (TR) bem longe (> 1600u)
            var park = p.Team == CsTeam.Terrorist
                ? new Vector(1220f + (idx % 3) * 60f, -250f + (idx / 3) * 60f, -158f)
                : new Vector(-1050f + (idx % 3) * 60f, -2450f + (idx / 3) * 60f, -168f);
            pp.Teleport(park, new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
            idx++;
        }
    }

    private void BeginPostLoopClosureScenario(ScenarioStep step, float now)
    {
        _plcStartPos = null;
        _plcGoalPos = null;
        _plcMaxMoved2D = 0f;
        _plcBestDist2D = float.MaxValue;
        _plcInitNavDist = -1.0;
        _plcBestNavDist = double.MaxValue;
        _plcEnteredCrouchVent = false;
        _plcActiveTaskId = string.Empty;
        _plcSubPhaseDone = false;
        _plcHeDetonated = false;
        _plcFlashDetonated = false;
        _plcDuelStartTime = now;
        _plcPhysInconsStart = _locomotionDriver.UtilityThrowCoordinator.ExportAuditSnapshot().PhysicalInconsistencyCount;
        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"PLC:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_dont_shoot 1;");

        var teamBots = Utilities.GetPlayers()
            .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == step.Side)
            .OrderBy(p => p.Slot)
            .ToList();
        var enemyBots = Utilities.GetPlayers()
            .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team != step.Side &&
                        (p.Team == CsTeam.CounterTerrorist || p.Team == CsTeam.Terrorist))
            .OrderBy(p => p.Slot)
            .ToList();
        if (teamBots.Count == 0)
        {
            CompletePlc(step.Id, false, "NoAliveTeamBot", now);
            return;
        }

        var actor = teamBots[0];
        _actorSlot = actor.Slot;
        var ap = actor.PlayerPawn.Value;
        if (ap == null || !ap.IsValid)
        {
            CompletePlc(step.Id, false, "InvalidActorPawn", now);
            return;
        }
        try { _locomotionDriver.BotApi?.Unlock(actor.Slot, LockKind.All); } catch { }

        if (step.Id == "F1_CrouchVentReject_And_CleanStandThrow")
        {
            ParkOtherBots(actor.Slot);
            ap.Teleport(new Vector(-1340.4f, -964.7f, -168f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
            try { actor.GiveNamedItem("weapon_smokegrenade"); } catch { }
            return;
        }

        if (step.Id.StartsWith("F2_Nav_", StringComparison.Ordinal))
        {
            (Vector Start, Vector Goal) route = step.Id switch
            {
                "F2_Nav_CtSpawnToA" => (new Vector(-1580f, -820f, -168f), new Vector(-550f, -2100f, -180f)),
                "F2_Nav_CtSpawnToB" => (new Vector(-1550f, -1600f, -260f), new Vector(-1980f, 150f, -168f)),
                "F2_Nav_JungleToCt" => (new Vector(-959f, -1428f, -168f), new Vector(-1450f, -1800f, -250f)),
                "F2_Nav_JungleToConnector" => (new Vector(-959f, -1428f, -168f), new Vector(-650f, -1100f, -168f)),
                "F2_Nav_MercadoToB" => (new Vector(-1623f, -703f, -168f), new Vector(-1960f, 100f, -168f)),
                "F2_Nav_CatwalkToMid" => (new Vector(-625f, -467f, -167f), new Vector(-250f, -450f, -168f)),
                _ => (new Vector(-1580f, -820f, -168f), new Vector(-550f, -2100f, -180f))
            };

            int allySlot = (step.Id == "F2_Nav_RotationWithAlly" && teamBots.Count >= 2) ? teamBots[1].Slot : -1;
            _secondarySlot = allySlot;
            ParkOtherBots(actor.Slot, allySlot);
            ap.Teleport(route.Start, new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
            _plcStartPos = new Vector(route.Start.X, route.Start.Y, route.Start.Z);
            _plcGoalPos = new Vector(route.Goal.X, route.Goal.Y, route.Goal.Z);
            _plcBestDist2D = MathF.Sqrt((route.Goal.X - route.Start.X) * (route.Goal.X - route.Start.X) + (route.Goal.Y - route.Start.Y) * (route.Goal.Y - route.Start.Y));
            _plcInitNavDist = NavMeshGraph.Default?.GetNavDistance(
                route.Start.X, route.Start.Y, route.Start.Z,
                route.Goal.X, route.Goal.Y, route.Goal.Z,
                maxSnapUnits: 96f) ?? -1.0;
            _plcBestNavDist = _plcInitNavDist > 0 ? _plcInitNavDist : double.MaxValue;

            var navSpot = new TacticalSpot
            {
                Id = step.Id,
                Sector = step.Id,
                X = route.Goal.X,
                Y = route.Goal.Y,
                Z = route.Goal.Z
            };
            _locomotionDriver.NavigateToSpot(actor, navSpot, hurry: true, EngagementStance.PASSIVE_HOLD, BotOrderPriority.High_CombatFallback);
            if (allySlot >= 0)
            {
                var ally = teamBots[1];
                try { _locomotionDriver.BotApi?.Unlock(ally.Slot, LockKind.All); } catch { }
                ally.PlayerPawn.Value?.Teleport(new Vector(route.Start.X + 48f, route.Start.Y - 40f, route.Start.Z), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
                _locomotionDriver.NavigateToSpot(ally, navSpot, hurry: true, EngagementStance.PASSIVE_HOLD, BotOrderPriority.High_CombatFallback);
            }
            return;
        }

        if (step.Id == "F3_SafeFlash_AnchorOrSupport")
        {
            ParkOtherBots(actor.Slot);
            ap.Teleport(new Vector(-1960f, 260f, -165f), new QAngle(0f, 70f, 0f), new Vector(0f, 0f, 0f));
            try { actor.GiveNamedItem("weapon_flashbang"); } catch { }
            return;
        }

        if (step.Id == "F3_FlashSafety_BlocksExposedAlly" && teamBots.Count >= 2)
        {
            var ally = teamBots[1];
            _secondarySlot = ally.Slot;
            ParkOtherBots(actor.Slot, ally.Slot);
            ap.Teleport(new Vector(-1960f, 260f, -165f), new QAngle(0f, 70f, 0f), new Vector(0f, 0f, 0f));
            ally.PlayerPawn.Value?.Teleport(new Vector(-1840f, 520f, -165f), new QAngle(0f, -110f, 0f), new Vector(0f, 0f, 0f));
            try { actor.GiveNamedItem("weapon_flashbang"); } catch { }
            return;
        }

        if (step.Id == "F3_SafeHe_CtContainment")
        {
            ParkOtherBots(actor.Slot);
            ap.Teleport(new Vector(-1960f, 260f, -165f), new QAngle(0f, 70f, 0f), new Vector(0f, 0f, 0f));
            try { actor.GiveNamedItem("weapon_hegrenade"); } catch { }
            return;
        }

        if (step.Id == "F4_AimTelemetry_LiveDuelForensics" && enemyBots.Count > 0)
        {
            var enemy = enemyBots[0];
            _secondarySlot = enemy.Slot;
            ParkOtherBots(actor.Slot, enemy.Slot);
            ap.Teleport(new Vector(-1220f, -1100f, -168f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
            enemy.PlayerPawn.Value?.Teleport(new Vector(-680f, -1100f, -168f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
            try { actor.GiveNamedItem("weapon_ak47"); enemy.GiveNamedItem("weapon_m4a1"); } catch { }
            _plcBaselineHits = _locomotionDriver.ProDuelController.GetDamageEventSamples().Count;
            Server.ExecuteCommand("bot_dont_shoot 0;");
            return;
        }

        CompletePlc(step.Id, false, "SetupPreconditionMissing", now);
    }

    private void TickPostLoopClosureScenario(ScenarioStep step, float now, float elapsed)
    {
        var actor = Utilities.GetPlayerFromSlot(_actorSlot);
        var ap = actor?.PlayerPawn.Value;
        if (actor == null || !actor.IsValid || ap == null || !ap.IsValid)
        {
            CompletePlc(step.Id, false, "ActorLost", now);
            return;
        }

        if (step.Id == "F1_CrouchVentReject_And_CleanStandThrow")
        {
            if (!_plcSubPhaseDone && elapsed >= 0.35f)
            {
                bool ventRejected = !_locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    actor.Slot, 45, -950f, -1050f, -140f, "PLC_F1_Vent", out _, out var rejCat, out string rejDet);
                if (!ventRejected || rejCat != UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID || rejDet != "ContextualThrowInCrouchNavArea")
                {
                    CompletePlc(step.Id, false, $"VentNotRejected(ok={!ventRejected},cat={rejCat},det={rejDet})", now);
                    return;
                }
                _plcSubPhaseDone = true;
                ap.Teleport(new Vector(-1234f, -1240f, -168f), new QAngle(0f, 90f, 0f), new Vector(0f, 0f, 0f));
                _phaseStartedAt = now;
                return;
            }
            if (_plcSubPhaseDone && string.IsNullOrEmpty(_plcActiveTaskId) && (now - _phaseStartedAt) >= 0.45f)
            {
                bool enq = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    actor.Slot, 45, -820f, -840f, -160f, "PLC_F1_Open", out _plcActiveTaskId, out var cat, out string det);
                if (!enq)
                {
                    CompletePlc(step.Id, false, $"OpenStandEnqueueFailed({cat}:{det})", now);
                    return;
                }
            }
            if (!string.IsNullOrEmpty(_plcActiveTaskId))
            {
                var tr = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_plcActiveTaskId);
                if (tr != null && tr.GrenadeThrownConfirmed)
                {
                    long deltaIncons = _locomotionDriver.UtilityThrowCoordinator.ExportAuditSnapshot().PhysicalInconsistencyCount - _plcPhysInconsStart;
                    CompletePlc(step.Id, deltaIncons == 0, $"ventRejected=True openThrowConfirmed=True physInconsDelta={deltaIncons}", now);
                    return;
                }
                if (tr != null && tr.FinalStage == "Cancelled")
                {
                    CompletePlc(step.Id, false, $"OpenThrowCancelled({tr.CancelOrRejectCategory}:{tr.CancelOrRejectDetail})", now);
                    return;
                }
            }
            if (elapsed >= 12.0f) CompletePlc(step.Id, false, "TimeoutF1", now);
            return;
        }

        if (step.Id.StartsWith("F2_Nav_", StringComparison.Ordinal))
        {
            if (ap.AbsOrigin != null && _plcStartPos != null && _plcGoalPos != null)
            {
                float moved = MathF.Sqrt(
                    (ap.AbsOrigin.X - _plcStartPos.X) * (ap.AbsOrigin.X - _plcStartPos.X) +
                    (ap.AbsOrigin.Y - _plcStartPos.Y) * (ap.AbsOrigin.Y - _plcStartPos.Y));
                if (moved > _plcMaxMoved2D) _plcMaxMoved2D = moved;
                float distGoal = MathF.Sqrt(
                    (_plcGoalPos.X - ap.AbsOrigin.X) * (_plcGoalPos.X - ap.AbsOrigin.X) +
                    (_plcGoalPos.Y - ap.AbsOrigin.Y) * (_plcGoalPos.Y - ap.AbsOrigin.Y));
                if (distGoal < _plcBestDist2D) _plcBestDist2D = distGoal;
                if (step.Id == "F2_Nav_CtSpawnToA" &&
                    NavMeshGraph.Default?.IsPointInCrouchNavArea(ap.AbsOrigin.X, ap.AbsOrigin.Y, ap.AbsOrigin.Z) == true)
                {
                    _plcEnteredCrouchVent = true;
                }

                float initDist = MathF.Sqrt(
                    (_plcGoalPos.X - _plcStartPos.X) * (_plcGoalPos.X - _plcStartPos.X) +
                    (_plcGoalPos.Y - _plcStartPos.Y) * (_plcGoalPos.Y - _plcStartPos.Y));
                float progress = initDist - _plcBestDist2D;
                double navProgress = -1.0;
                if (_plcInitNavDist > 0)
                {
                    double? curNavDist = NavMeshGraph.Default?.GetNavDistance(
                        ap.AbsOrigin.X, ap.AbsOrigin.Y, ap.AbsOrigin.Z,
                        _plcGoalPos.X, _plcGoalPos.Y, _plcGoalPos.Z,
                        maxSnapUnits: 96f);
                    if (curNavDist.HasValue && curNavDist.Value < _plcBestNavDist)
                    {
                        _plcBestNavDist = curNavDist.Value;
                    }
                    navProgress = _plcInitNavDist - _plcBestNavDist;
                }
                bool reachedProgress = (_plcInitNavDist > 0 ? navProgress >= 190.0 : progress >= 190f) || _plcBestDist2D <= 95f;
                if (reachedProgress)
                {
                    bool pass = !_plcEnteredCrouchVent;
                    CompletePlc(step.Id, pass, $"moved={_plcMaxMoved2D:F0}u progress={progress:F0}u navProgress={navProgress:F0}u bestGoalDist={_plcBestDist2D:F0}u enteredVent={_plcEnteredCrouchVent}", now);
                    return;
                }
            }
            if (elapsed >= 7.5f)
            {
                double navProgress = _plcInitNavDist > 0 ? (_plcInitNavDist - _plcBestNavDist) : -1.0;
                CompletePlc(step.Id, false, $"NavTimeout moved={_plcMaxMoved2D:F0}u navProgress={navProgress:F0}u bestGoalDist={_plcBestDist2D:F0}u enteredVent={_plcEnteredCrouchVent}", now);
            }
            return;
        }

        if (step.Id == "F3_SafeFlash_AnchorOrSupport")
        {
            if (!_enqueued && elapsed >= 0.45f)
            {
                _enqueued = true;
                bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    actor.Slot, 43, -1820f, 620f, -150f, "PLC_F3_SafeFlash", out _plcActiveTaskId, out var cat, out string det);
                if (!ok)
                {
                    CompletePlc(step.Id, false, $"SafeFlashRejected({cat}:{det})", now);
                    return;
                }
            }
            if (!string.IsNullOrEmpty(_plcActiveTaskId))
            {
                var tr = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_plcActiveTaskId);
                if (tr != null && tr.DetonationConfirmed) _plcFlashDetonated = true;
                if (tr != null && tr.GrenadeThrownConfirmed && _plcFlashDetonated)
                {
                    bool pass = tr.AlliesBlindedCount == 0 && tr.MaxAllyBlindDuration < 0.75f;
                    CompletePlc(step.Id, pass, $"thrown=True det=True blinded={tr.AlliesBlindedCount} maxBlind={tr.MaxAllyBlindDuration:F2}s", now);
                    return;
                }
                if (tr != null && tr.FinalStage == "Cancelled")
                {
                    CompletePlc(step.Id, false, $"SafeFlashCancelled({tr.CancelOrRejectCategory}:{tr.CancelOrRejectDetail})", now);
                    return;
                }
            }
            if (elapsed >= 11.0f) CompletePlc(step.Id, false, $"SafeFlashTimeout det={_plcFlashDetonated}", now);
            return;
        }

        if (step.Id == "F3_FlashSafety_BlocksExposedAlly")
        {
            if (elapsed >= 0.45f)
            {
                bool enq = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    actor.Slot, 43, -1820f, 620f, -150f, "PLC_F3_BlockExposed", out _, out var cat, out string det);
                bool isFlashSafetyBlock = !enq &&
                    cat != UtilityThrowRejectionReason.OBJECTIVE_LOCK &&
                    (det.Contains("FLASH", StringComparison.OrdinalIgnoreCase) ||
                     det.Contains("Ally", StringComparison.OrdinalIgnoreCase));
                CompletePlc(step.Id, isFlashSafetyBlock, $"blocked={!enq} flashSafetyBlock={isFlashSafetyBlock} cat={cat} det={det}", now);
            }
            return;
        }

        if (step.Id == "F3_SafeHe_CtContainment")
        {
            if (!_enqueued && elapsed >= 0.45f)
            {
                _enqueued = true;
                bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    actor.Slot, 44, -1820f, 620f, -150f, "PLC_F3_SafeHe", out _plcActiveTaskId, out var cat, out string det);
                if (!ok)
                {
                    CompletePlc(step.Id, false, $"SafeHeRejected({cat}:{det})", now);
                    return;
                }
            }
            if (!string.IsNullOrEmpty(_plcActiveTaskId))
            {
                var tr = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_plcActiveTaskId);
                if (tr != null && tr.DetonationConfirmed) _plcHeDetonated = true;
                if (tr != null && tr.GrenadeThrownConfirmed && _plcHeDetonated)
                {
                    CompletePlc(step.Id, true, $"thrown=True det=True landErr={tr.LandingError2D:F1}u", now);
                    return;
                }
                if (tr != null && tr.FinalStage == "Cancelled")
                {
                    CompletePlc(step.Id, false, $"SafeHeCancelled({tr.CancelOrRejectCategory}:{tr.CancelOrRejectDetail})", now);
                    return;
                }
            }
            if (elapsed >= 11.0f) CompletePlc(step.Id, false, $"SafeHeTimeout det={_plcHeDetonated}", now);
            return;
        }

        if (step.Id == "F4_AimTelemetry_LiveDuelForensics")
        {
            int hitsNow = _locomotionDriver.ProDuelController.GetDamageEventSamples().Count;
            if ((hitsNow - _plcBaselineHits) >= 2 || elapsed >= 6.5f)
            {
                Server.ExecuteCommand("bot_dont_shoot 1;");
                string duelPath = _locomotionDriver.ProDuelController.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs");
                using var doc = JsonDocument.Parse(File.ReadAllText(duelPath));
                var f = doc.RootElement.GetProperty("headshot_and_aim_forensics");
                long totalHits = f.GetProperty("firearm_hits_total").GetInt64();
                long pitchSamples = f.GetProperty("signed_pitch_error_vs_head_samples").GetInt64();
                bool pass = totalHits > 0 && pitchSamples > 0;
                CompletePlc(step.Id, pass, $"firearmHits={totalHits} pitchSamples={pitchSamples} duelJson={Path.GetFileName(duelPath)}", now);
            }
        }
    }

    private void CompletePlc(string id, bool passed, string summary, float now)
    {
        _plcRecords.Add(new { id, passed, summary, duration = MathF.Round(now - _scenarioStartedAt, 2) });
        CompleteScenario(passed, summary, now);
    }
}
