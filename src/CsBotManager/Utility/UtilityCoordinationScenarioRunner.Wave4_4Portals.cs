using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.PositioningV4;

namespace CsBotManager.Utility;

public partial class UtilityCoordinationScenarioRunner
{
    private bool _wave4_4PortalMode;
    private readonly List<object> _w44Records = new();
    private bool _w44Started;
    private int _w44UnrecoveredBefore;
    private int _w44InitialNavIdx;
    private int _w44MaxNavIdx;
    private string _w44PlanId = string.Empty;
    private int _w44BlockerSlot = -1;
    private bool _w44Crossed;
    private float _w44StartX;
    private float _w44StartY;
    private float _w44StartZ;
    private float _w44MaxZ = -9999f;
    private bool _w44SawRecovery;
    private string _w44RecoveryStrategy = "NONE";

    private void EnqueueWave4_4PortalSuite()
    {
        _queue.Enqueue(new ScenarioStep("W44_PORTAL_611_693",
            "MOV-01 R05: TR V4 em 611->693 com aliado lento a frente em (-936,563,-82) contorna/atravessa sem esgotar budget",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("W44_PORTAL_960_962",
            "MOV-01 R06: TR V4 saindo da quina travada (750.1,-1146.8,-258.2) cruza 960->962 sem autodestruir recovery",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("W44_PORTAL_743_783",
            "MOV-01 R17: TR V4 em 743->783 com aliado parado em (1142,275,-250) desvia lateralmente e cruza sem esgotar budget",
            null, CsTeam.Terrorist));
    }

    private void BeginWave4_4PortalScenario(ScenarioStep step, float now)
    {
        _w44Started = false;
        _w44UnrecoveredBefore = 0;
        _w44InitialNavIdx = 0;
        _w44MaxNavIdx = 0;
        _w44PlanId = string.Empty;
        _w44BlockerSlot = -1;
        _w44Crossed = false;
        _w44StartX = 0f;
        _w44StartY = 0f;
        _w44StartZ = 0f;
        _w44MaxZ = -9999f;
        _w44SawRecovery = false;
        _w44RecoveryStrategy = "NONE";

        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
        _plugin.CancelActivePositioningV4ForControlledScenario($"W44:{step.Id}");
        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"W44:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        _locomotionDriver.ResetRound();
        Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1;");

        var trs = Utilities.GetPlayers()
            .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist)
            .OrderBy(p => p.Slot)
            .ToList();
        if (trs.Count < 3)
        {
            RecordW44(step.Id, false, $"InsufficientTrBots(tr={trs.Count})", "BLOCKED", now, null);
            CompleteScenario(false, $"InsufficientTrBots(tr={trs.Count})", now);
            return;
        }

        ParkTeamFarAway(CsTeam.CounterTerrorist, new Vector(-1623.0f, -2220.5f, -251.0f));
        ParkTeamFarAway(CsTeam.Terrorist, new Vector(1185.5f, -135.6f, -162.5f));

        var trNoC4 = trs.Where(b => !BotLocomotionDriver.HasC4(b)).ToList();
        var botA = trNoC4.Count >= 3 ? trNoC4[0] : trs[0];
        var botB = trNoC4.Count >= 3 ? trNoC4[1] : trs[1];
        var blocker = trNoC4.Count >= 3 ? trNoC4[2] : trs[2];
        _actorSlot = botA.Slot;
        _secondarySlot = botB.Slot;

        switch (step.Id)
        {
            case "W44_PORTAL_611_693":
                // Reproduz R05: slot 6 em 611->693 com Kragor lento em (-936,563,-82) por ~1.35s
                // Aplica IsStopping=true imediatamente no spawn para evitar drift inicial de 16 ticks ate X=-968.
                botA.PlayerPawn.Value?.Teleport(new Vector(-887.5f, 581.4f, -81.7f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(887.3f, 576.1f, -189.5f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                blocker.PlayerPawn.Value?.Teleport(new Vector(-936.0f, 563.0f, -82.0f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
                if (blocker.PlayerPawn.Value?.Bot != null) blocker.PlayerPawn.Value.Bot.IsStopping = true;
                _w44BlockerSlot = blocker.Slot;
                break;
            case "W44_PORTAL_960_962":
                // Reproduz R06: exata coordenada travada (750.1,-1146.8,-258.2) sem aliado proximo
                botA.PlayerPawn.Value?.Teleport(new Vector(750.1f, -1146.8f, -258.2f), new QAngle(0f, -135f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(1216.0f, -211.0f, -164.0f), new QAngle(0f, -135f, 0f), new Vector(0f, 0f, 0f));
                break;
            case "W44_PORTAL_743_783":
                // Reproduz R17: slot 9 descendo rampa 743->783 com aliado parado em (1142,275,-250)
                // botB posicionado em (887.3,576.1,-189.5) para nao colidir com os TRs estacionados em (1185.5,-135.6).
                botA.PlayerPawn.Value?.Teleport(new Vector(1142.5f, 212.6f, -188.9f), new QAngle(0f, 90f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(887.3f, 576.1f, -189.5f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                blocker.PlayerPawn.Value?.Teleport(new Vector(1142.0f, 275.0f, -250.0f), new QAngle(0f, 90f, 0f), new Vector(0f, 0f, 0f));
                if (blocker.PlayerPawn.Value?.Bot != null) blocker.PlayerPawn.Value.Bot.IsStopping = true;
                _w44BlockerSlot = blocker.Slot;
                break;
        }
    }

    private void TickWave4_4PortalScenario(ScenarioStep step, float now, float elapsed)
    {
        // Mantem apenas o aliado NAO-V4 bloqueador parado DESDE O TICK 0 (antes de elapsed < 0.25f) para impedir drift inicial
        // em R05 (-936 -> -968 tamponando a porta 693) e R17; botA nunca e teleportado!
        if (_w44BlockerSlot >= 0)
        {
            float holdLimit = step.Id == "W44_PORTAL_611_693" ? 1.35f : 5.0f;
            var blk = Utilities.GetPlayerFromSlot(_w44BlockerSlot);
            var blkPawn = blk?.PlayerPawn.Value;
            if (blkPawn != null && blkPawn.IsValid)
            {
                if (elapsed < holdLimit)
                {
                    if (blkPawn.Bot != null) blkPawn.Bot.IsStopping = true;
                    blkPawn.Teleport(null, null, new Vector(0f, 0f, blkPawn.AbsVelocity?.Z ?? 0f));
                }
                else
                {
                    if (blkPawn.Bot != null) blkPawn.Bot.IsStopping = false;
                    // Em R05, apos atrasar na entrada, Kragor continua seu avanco para oeste dentro de B Apps.
                    if (step.Id == "W44_PORTAL_611_693" && blkPawn.Bot != null && (blkPawn.AbsOrigin?.X ?? -9999f) > -1040.0f)
                    {
                        NativeCcsBotLocomotionBridge.ApplyIsolatedMoveTo(
                            blk, blkPawn.Bot, _w44BlockerSlot, Server.TickCount,
                            -1080.0f, 563.0f, -76.0f,
                            forceRepath: false, isolateExternalBotState: false,
                            applyStepUpJumpImpulse: false, useInternalNavSteerFallback: true);
                    }
                }
            }
        }

        if (elapsed < 0.25f) return;

        var a = Utilities.GetPlayerFromSlot(_actorSlot);
        var b = Utilities.GetPlayerFromSlot(_secondarySlot);
        if (a == null || b == null)
        {
            RecordW44(step.Id, false, "ActorMissing", "BLOCKED", now, null);
            CompleteScenario(false, "ActorMissing", now);
            return;
        }

        if (!_w44Started)
        {
            _w44Started = true;
            var (site, spotA, spotB) = step.Id switch
            {
                "W44_PORTAL_611_693" => ("B", "tr_b_tapete_window_market_awp", "tr_b_apps_house_staging"),
                "W44_PORTAL_960_962" => ("A", "a_tetris_corner_ramp_palace", "a_palace_deep_room"),
                _ => ("B", "tr_b_apps_house_staging", "tr_b_tapete_window_market_awp"),
            };
            _w44UnrecoveredBefore = _plugin.GetControlledTrV4BotState(_actorSlot).UnrecoveredStuck;
            bool ok = _plugin.TryStartControlledTrV4Scenario(a, b, site, spotA, spotB, out _w44PlanId, out _, out string err);
            if (!ok)
            {
                RecordW44(step.Id, false, $"StartTrV4Failed:{err}", "BLOCKED", now, null);
                CompleteScenario(false, $"StartTrV4Failed:{err}", now);
                return;
            }
            var st0 = _plugin.GetControlledTrV4BotState(_actorSlot);
            _w44InitialNavIdx = st0.NavAreaIdx;
            _w44MaxNavIdx = st0.NavAreaIdx;
            var p0 = a.PlayerPawn.Value?.AbsOrigin;
            _w44StartX = p0?.X ?? 0f;
            _w44StartY = p0?.Y ?? 0f;
            _w44StartZ = p0?.Z ?? 0f;
            _w44MaxZ = _w44StartZ;
            return;
        }

        _plugin.TickControlledTrV4ForScenario();
        var st = _plugin.GetControlledTrV4BotState(_actorSlot);
        if (st.NavAreaIdx > _w44MaxNavIdx) _w44MaxNavIdx = st.NavAreaIdx;
        if (st.ActiveRecoveryUntilTick >= Server.TickCount)
        {
            _w44SawRecovery = true;
            _w44RecoveryStrategy = "ACTIVE_BOUNDED_RECOVERY";
        }
        var pos = a.PlayerPawn.Value?.AbsOrigin;
        if (pos != null && pos.Z > _w44MaxZ) _w44MaxZ = pos.Z;

        bool exhausted = st.UnrecoveredStuck > _w44UnrecoveredBefore
            || st.LastReason.Contains("EXHAUSTED", StringComparison.OrdinalIgnoreCase);

        bool crossedPortal = step.Id switch
        {
            "W44_PORTAL_611_693" => (pos != null && pos.X <= -962.0f) || st.CurrentNavArea == 693 || st.CurrentNavArea == 704,
            "W44_PORTAL_960_962" => (pos != null && (pos.X <= 742.5f && pos.Y <= -1153.5f)) || st.CurrentNavArea == 962 || st.CurrentNavArea == 1068,
            "W44_PORTAL_743_783" => (pos != null && pos.Y >= 251.0f) || st.CurrentNavArea == 783 || st.CurrentNavArea == 789,
            _ => false,
        };
        if (crossedPortal) _w44Crossed = true;

        float maxDzAllowed = step.Id == "W44_PORTAL_611_693" ? 65.0f : 35.0f;
        bool noSkyLoop = (_w44MaxZ - _w44StartZ) <= maxDzAllowed;

        if (_w44Crossed || exhausted || elapsed >= 12.0f)
        {
            if (_w44BlockerSlot >= 0)
            {
                var blkDone = Utilities.GetPlayerFromSlot(_w44BlockerSlot)?.PlayerPawn.Value?.Bot;
                if (blkDone != null) blkDone.IsStopping = false;
            }
            bool pass = !exhausted && _w44Crossed && noSkyLoop;
            string cls = pass ? "CROSSING_CONFIRMED" : (exhausted ? "V4_RECOVERY_BUDGET_EXHAUSTED" : "TIMEOUT_NOT_CROSSED");
            float moved = pos != null ? MathF.Sqrt((pos.X - _w44StartX) * (pos.X - _w44StartX) + (pos.Y - _w44StartY) * (pos.Y - _w44StartY)) : 0f;
            string det = $"class={cls} plan={_w44PlanId} crossed={_w44Crossed} moved={moved:F1}u navIdx={_w44InitialNavIdx}->{_w44MaxNavIdx} curArea={st.CurrentNavArea} pos=({pos?.X:F1},{pos?.Y:F1},{pos?.Z:F1}) maxDz={_w44MaxZ - _w44StartZ:F1} noSkyLoop={noSkyLoop} sawRec={_w44SawRecovery} unrecDelta={st.UnrecoveredStuck - _w44UnrecoveredBefore} lastReason={st.LastReason}";
            RecordW44(step.Id, pass, det, cls, now, new
            {
                classification = cls,
                plan_id = _w44PlanId,
                start_pos = new[] { MathF.Round(_w44StartX, 1), MathF.Round(_w44StartY, 1), MathF.Round(_w44StartZ, 1) },
                final_pos = pos != null ? new[] { MathF.Round(pos.X, 1), MathF.Round(pos.Y, 1), MathF.Round(pos.Z, 1) } : null,
                moved_2d = MathF.Round(moved, 1),
                initial_nav_idx = _w44InitialNavIdx,
                max_nav_idx = _w44MaxNavIdx,
                current_area = st.CurrentNavArea,
                max_dz = MathF.Round(_w44MaxZ - _w44StartZ, 1),
                no_sky_loop = noSkyLoop,
                saw_recovery = _w44SawRecovery,
                recovery_note = _w44RecoveryStrategy,
                exhausted,
                unrec_delta = st.UnrecoveredStuck - _w44UnrecoveredBefore,
                last_reason = st.LastReason,
            });
            CompleteScenario(pass, det, now);
        }
    }

    private void RecordW44(string id, bool pass, string detail, string classification, float now, object? extra)
    {
        _w44Records.Add(new
        {
            id,
            passed = pass,
            classification,
            detail,
            timestamp = now,
            data_nature = "CONTROLLED_SERVER_SCENARIO",
            extra,
        });
    }
}
