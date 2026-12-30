using System.Text.Json;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.PositioningV4;

namespace CsBotManager.Utility;

public partial class UtilityCoordinationScenarioRunner
{
    private bool _wave4_3NavigationMode;
    private readonly List<object> _w43Records = new();
    private bool _w43Started;
    private int _w43UnrecoveredBefore;
    private int _w43InitialNavIdx;
    private int _w43MaxNavIdx;
    private string _w43PlanId = string.Empty;
    private float _w43MaxZ = -9999f;
    private float _w43StartZ;
    private bool _w43SawTargetOrBeyond;

    private void EnqueueWave4_3NavigationSuite()
    {
        _queue.Enqueue(new ScenarioStep("W43_PORTAL_389_504",
            "MOV-01: TR V4 em 389->504 (B Apps) cruza sem loop de salto nem RECOVERY_EXHAUSTED",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("W43_PORTAL_611_693",
            "MOV-01: TR V4 em 611->693 (B Apps) cruza sem loop de salto nem RECOVERY_EXHAUSTED",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("W43_PORTAL_541_540",
            "MOV-01: TR V4 em 541->540 (T-Spawn->B Apps) com parceiro na escada cruza sem esgotar budget",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("W43_PORTAL_1216_1133",
            "MOV-01: TR V4 em 1216->1133 (Rampa A) contorna quina norte sem loop nem RECOVERY_EXHAUSTED",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("W43_PORTAL_757_981",
            "MOV-01: TR V4 em 757->981 (T-Spawn->A) contorna Y=-391.7 sem loop nem RECOVERY_EXHAUSTED",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("W43_MATCH_END_FLAG",
            "MatchEnd: escrita atomica UTF-8 sem BOM de match_completed.flag com match_id e rounds_oficiais validos",
            null, CsTeam.Terrorist));
    }

    private void BeginWave4_3NavigationScenario(ScenarioStep step, float now)
    {
        _w43Started = false;
        _w43UnrecoveredBefore = 0;
        _w43InitialNavIdx = 0;
        _w43MaxNavIdx = 0;
        _w43PlanId = string.Empty;
        _w43MaxZ = -9999f;
        _w43StartZ = 0f;
        _w43SawTargetOrBeyond = false;

        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
        _plugin.CancelActivePositioningV4ForControlledScenario($"W43:{step.Id}");
        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"W43:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        _locomotionDriver.ResetRound();
        Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1;");

        if (step.Id == "W43_MATCH_END_FLAG")
        {
            _actorSlot = -1;
            return;
        }

        var trs = Utilities.GetPlayers()
            .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist)
            .OrderBy(p => p.Slot)
            .ToList();
        if (trs.Count < 2)
        {
            RecordW43(step.Id, false, $"InsufficientTrBots(tr={trs.Count})", now, null);
            CompleteScenario(false, $"InsufficientTrBots(tr={trs.Count})", now);
            return;
        }

        ParkTeamFarAway(CsTeam.CounterTerrorist, new Vector(-1623.0f, -2220.5f, -251.0f));
        ParkTeamFarAway(CsTeam.Terrorist, new Vector(1185.5f, -135.6f, -162.5f));

        var trNoC4 = trs.Where(b => !BotLocomotionDriver.HasC4(b)).ToList();
        var botA = trNoC4.Count >= 2 ? trNoC4[0] : trs[0];
        var botB = trNoC4.Count >= 2 ? trNoC4[1] : trs[1];
        _actorSlot = botA.Slot;
        _secondarySlot = botB.Slot;

        switch (step.Id)
        {
            case "W43_PORTAL_389_504":
                botA.PlayerPawn.Value?.Teleport(new Vector(-580.5f, 579.8f, -80.8f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(887.3f, 576.1f, -189.5f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                break;
            case "W43_PORTAL_611_693":
                botA.PlayerPawn.Value?.Teleport(new Vector(-865.4f, 574.9f, -81.8f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(887.3f, 576.1f, -189.5f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                break;
            case "W43_PORTAL_541_540":
                botA.PlayerPawn.Value?.Teleport(new Vector(887.3f, 576.1f, -189.5f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(840.0f, 582.0f, -193.0f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                break;
            case "W43_PORTAL_1216_1133":
                botA.PlayerPawn.Value?.Teleport(new Vector(441.6f, -1573.0f, -232.7f), new QAngle(0f, 175f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(510.0f, -1575.0f, -255.0f), new QAngle(0f, 175f, 0f), new Vector(0f, 0f, 0f));
                break;
            case "W43_PORTAL_757_981":
                botA.PlayerPawn.Value?.Teleport(new Vector(1239.4f, -347.0f, -163.9f), new QAngle(0f, -45f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(1216.0f, -160.0f, -164.0f), new QAngle(0f, -90f, 0f), new Vector(0f, 0f, 0f));
                break;
        }
    }

    private void TickWave4_3NavigationScenario(ScenarioStep step, float now, float elapsed)
    {
        if (step.Id == "W43_MATCH_END_FLAG")
        {
            string tmpFlag = @"E:\CS2_AI_Server\debug_logs\match_completed_w43_smoke.flag";
            try
            {
                string payload = CsBotManagerPlugin.BuildMatchCompletedFlagPayload("W43_CONTROLLED_SMOKE", "w43_smoke_match", 13, 9, 22, "debug_match_w43_smoke.md");
                CsBotManagerPlugin.WriteMatchCompletedFlagAtomic(tmpFlag, payload);
                byte[] rawBytes = File.ReadAllBytes(tmpFlag);
                bool hasBom = rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF;
                string txt = System.Text.Encoding.UTF8.GetString(rawBytes);
                using var doc = JsonDocument.Parse(txt);
                var root = doc.RootElement;
                bool validFields = root.TryGetProperty("match_id", out var mid) && mid.GetString() == "w43_smoke_match"
                    && root.TryGetProperty("official_rounds", out var rds) && rds.GetInt32() == 22
                    && root.TryGetProperty("ct_score", out var ct) && ct.GetInt32() == 13
                    && root.TryGetProperty("tr_score", out var tr) && tr.GetInt32() == 9;
                bool pass = !hasBom && validFields;
                string det = $"hasBom={hasBom} validFields={validFields} bytes={rawBytes.Length}";
                RecordW43(step.Id, pass, det, now, new { has_bom = hasBom, valid_fields = validFields, bytes = rawBytes.Length });
                CompleteScenario(pass, det, now);
            }
            catch (Exception ex)
            {
                RecordW43(step.Id, false, $"Exception:{ex.Message}", now, null);
                CompleteScenario(false, $"Exception:{ex.Message}", now);
            }
            finally
            {
                try { if (File.Exists(tmpFlag)) File.Delete(tmpFlag); } catch { }
            }
            return;
        }

        if (elapsed < 0.25f) return;

        var a = Utilities.GetPlayerFromSlot(_actorSlot);
        var b = Utilities.GetPlayerFromSlot(_secondarySlot);
        if (a == null || b == null)
        {
            RecordW43(step.Id, false, "ActorMissing", now, null);
            CompleteScenario(false, "ActorMissing", now);
            return;
        }

        if (!_w43Started)
        {
            _w43Started = true;
            var (site, spotA, spotB) = step.Id switch
            {
                "W43_PORTAL_389_504" => ("B", "tr_b_tapete_window_market_awp", "tr_b_apps_house_staging"),
                "W43_PORTAL_611_693" => ("B", "tr_b_tapete_window_market_awp", "tr_b_apps_house_staging"),
                "W43_PORTAL_541_540" => ("B", "tr_b_tapete_window_market_awp", "tr_b_apps_house_staging"),
                "W43_PORTAL_1216_1133" => ("A", "a_tetris_corner_ramp_palace", "a_palace_deep_room"),
                _ => ("A", "a_tetris_corner_ramp_palace", "a_palace_deep_room"),
            };
            _w43UnrecoveredBefore = _plugin.GetControlledTrV4BotState(_actorSlot).UnrecoveredStuck;
            bool ok = _plugin.TryStartControlledTrV4Scenario(a, b, site, spotA, spotB, out _w43PlanId, out _, out string err);
            if (!ok)
            {
                RecordW43(step.Id, false, $"StartTrV4Failed:{err}", now, null);
                CompleteScenario(false, $"StartTrV4Failed:{err}", now);
                return;
            }
            var st0 = _plugin.GetControlledTrV4BotState(_actorSlot);
            _w43InitialNavIdx = st0.NavAreaIdx;
            _w43MaxNavIdx = st0.NavAreaIdx;
            var p0 = a.PlayerPawn.Value?.AbsOrigin;
            _w43StartZ = p0?.Z ?? 0f;
            _w43MaxZ = _w43StartZ;
            return;
        }

        _plugin.TickControlledTrV4ForScenario();
        var st = _plugin.GetControlledTrV4BotState(_actorSlot);
        if (st.NavAreaIdx > _w43MaxNavIdx) _w43MaxNavIdx = st.NavAreaIdx;
        var pos = a.PlayerPawn.Value?.AbsOrigin;
        if (pos != null && pos.Z > _w43MaxZ) _w43MaxZ = pos.Z;

        bool exhausted = st.UnrecoveredStuck > _w43UnrecoveredBefore
            || st.LastReason.Contains("EXHAUSTED", StringComparison.OrdinalIgnoreCase);

        bool crossedTarget = step.Id switch
        {
            "W43_PORTAL_389_504" => pos != null && pos.X <= -720.0f || st.CurrentNavArea == 504 || st.CurrentNavArea == 524,
            "W43_PORTAL_611_693" => pos != null && pos.X <= -962.0f || st.CurrentNavArea == 693 || st.CurrentNavArea == 704,
            "W43_PORTAL_541_540" => pos != null && pos.X <= 712.0f || st.CurrentNavArea == 540 || st.CurrentNavArea == 523,
            "W43_PORTAL_1216_1133" => pos != null && pos.X <= 342.0f || st.CurrentNavArea == 1133 || st.CurrentNavArea == 1132,
            "W43_PORTAL_757_981" => pos != null && pos.Y <= -445.0f || st.CurrentNavArea == 981,
            _ => false,
        };
        if (crossedTarget) _w43SawTargetOrBeyond = true;

        // 541->540 / 1216->1133 sao escadas/rampas ascendentes; 611->693 possui degrau fisico real em X=-936 (1 step-up -> ~53u).
        float maxDzAllowed = step.Id is "W43_PORTAL_541_540" or "W43_PORTAL_1216_1133" ? 85.0f
            : (step.Id == "W43_PORTAL_611_693" ? 65.0f : 35.0f);
        bool noSkyJumpLoop = (_w43MaxZ - _w43StartZ) <= maxDzAllowed;

        if (_w43SawTargetOrBeyond || exhausted || elapsed >= 12.0f)
        {
            bool pass = !exhausted && _w43SawTargetOrBeyond && noSkyJumpLoop;
            string det = $"plan={_w43PlanId} crossed={_w43SawTargetOrBeyond} navIdx={_w43InitialNavIdx}->{_w43MaxNavIdx} curArea={st.CurrentNavArea} pos=({pos?.X:F1},{pos?.Y:F1},{pos?.Z:F1}) maxDz={_w43MaxZ - _w43StartZ:F1} noSkyLoop={noSkyJumpLoop} unrecDelta={st.UnrecoveredStuck - _w43UnrecoveredBefore} lastReason={st.LastReason}";
            RecordW43(step.Id, pass, det, now, new
            {
                plan_id = _w43PlanId,
                crossed = _w43SawTargetOrBeyond,
                initial_nav_idx = _w43InitialNavIdx,
                max_nav_idx = _w43MaxNavIdx,
                current_area = st.CurrentNavArea,
                final_pos = pos != null ? new[] { MathF.Round(pos.X, 1), MathF.Round(pos.Y, 1), MathF.Round(pos.Z, 1) } : null,
                start_z = MathF.Round(_w43StartZ, 1),
                max_z = MathF.Round(_w43MaxZ, 1),
                no_sky_jump_loop = noSkyJumpLoop,
                exhausted,
                last_reason = st.LastReason,
            });
            CompleteScenario(pass, det, now);
        }
    }

    private void RecordW43(string id, bool pass, string detail, float now, object? extra)
    {
        _w43Records.Add(new
        {
            id,
            passed = pass,
            detail,
            timestamp = now,
            data_nature = "CONTROLLED_SERVER_SCENARIO",
            extra,
        });
    }
}
