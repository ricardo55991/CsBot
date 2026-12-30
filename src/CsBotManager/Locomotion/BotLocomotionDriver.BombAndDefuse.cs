using System.Collections.Concurrent;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CsBotManager.Diagnostics;

namespace CsBotManager;

public partial class BotLocomotionDriver
{
    private readonly ConcurrentDictionary<int, int> _lastDefuseTraceTickBySlot = new();
    private readonly ConcurrentDictionary<int, string> _lastDefuseTraceStatusBySlot = new();
    public static readonly string DefuseTracePath = DefuseTraceWriter.DefaultTracePath;

    public static bool IsDefuseTraceEnabled() => DefuseTraceWriter.Default.IsEnabled();

    public void RecordDefuseTraceEvent(string status, CCSPlayerController? bot, string detail = "", bool? hasKitOverride = null)
    {
        if (!IsDefuseTraceEnabled()) return;
        try
        {
            var planted = Utilities.FindAllEntitiesByDesignerName<CPlantedC4>("planted_c4").FirstOrDefault(c => c.IsValid);
            int bombEntId = planted != null ? (int)planted.Index : -1;
            float bombTime = planted != null ? MathF.Max(0f, planted.C4Blow - Server.CurrentTime) : -1f;
            var bp = planted?.AbsOrigin ?? _bombPosition;
            int roundId = GetCurrentRoundId?.Invoke() ?? 0;
            int tick = Server.TickCount;
            float now = Server.CurrentTime;
            int slot = bot?.Slot ?? -1;
            string name = bot?.PlayerName ?? "NONE";
            var pawn = (bot != null && bot.IsValid) ? bot.PlayerPawn.Value : null;
            var pos = pawn?.AbsOrigin;
            float dist2D = (pos != null && bp != null)
                ? MathF.Sqrt((bp.X - pos.X) * (bp.X - pos.X) + (bp.Y - pos.Y) * (bp.Y - pos.Y))
                : -1f;
            bool hasKit = hasKitOverride ?? (bot != null && bot.IsValid && CtRetakeAndDefuseBrain.HasDefuser(bot));
            bool isDef = false;
            string activeWep = "";
            float pitch = 0f;
            float yaw = 0f;
            float spd = 0f;
            if (pawn != null && pawn.IsValid)
            {
                try { isDef = pawn.IsDefusing; } catch { }
                try { activeWep = pawn.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? ""; } catch { }
                try { pitch = pawn.EyeAngles?.X ?? 0f; yaw = pawn.EyeAngles?.Y ?? 0f; } catch { }
                try
                {
                    var v = pawn.AbsVelocity;
                    if (v != null) spd = MathF.Sqrt(v.X * v.X + v.Y * v.Y);
                }
                catch { }
            }
            float defRem = (planted != null && isDef) ? MathF.Max(0f, planted.DefuseCountDown - now) : -1f;
            var lastDec = slot >= 0 ? Arbitrator.GetLastDecision(slot) : null;
            var lastBtn = slot >= 0 ? Arbitrator.GetLastButtonsForSlot(slot) : null;
            var rec = new
            {
                status,
                round_id = roundId,
                tick,
                time = MathF.Round(now, 3),
                slot,
                name,
                bomb_ent = bombEntId,
                bomb_pos = bp != null ? new[] { MathF.Round(bp.X, 1), MathF.Round(bp.Y, 1), MathF.Round(bp.Z, 1) } : null,
                bot_pos = pos != null ? new[] { MathF.Round(pos.X, 1), MathF.Round(pos.Y, 1), MathF.Round(pos.Z, 1) } : null,
                dist2d = MathF.Round(dist2D, 1),
                dz = (pos != null && bp != null) ? MathF.Round(bp.Z - pos.Z, 1) : 0f,
                speed2d = MathF.Round(spd, 1),
                pitch = MathF.Round(pitch, 1),
                yaw = MathF.Round(yaw, 1),
                has_kit = hasKit,
                bomb_time = MathF.Round(bombTime, 2),
                defuse_rem = MathF.Round(defRem, 2),
                defuse_decision = RetakeBrain?.CurrentDefuseAction.ToString() ?? "None",
                defuse_owner = RetakeBrain?.DefusingBotSlot ?? -1,
                win_intent = lastDec != null ? $"{lastDec.WinningIntent.Source}:{lastDec.WinningIntent.Kind}({lastDec.WinningIntent.Reason})" : "None",
                req_btn = lastBtn?.Requested ?? 0UL,
                app_btn = lastBtn?.Applied ?? 0UL,
                btn_dur_ms = lastBtn?.DurMs ?? 0,
                active_wep = activeWep,
                is_defusing = isDef,
                detail
            };
            string line = System.Text.Json.JsonSerializer.Serialize(rec);
            DefuseTraceWriter.Default.EnqueueLine(line);
        }
        catch { }
    }

    private float GetBombTimeRemaining()
    {
        var planted = GetPlantedC4ForCurrentTick();
        if (planted != null && planted.IsValid)
        {
            try
            {
                return Math.Max(0.0f, planted.C4Blow - Server.CurrentTime);
            }
            catch { }
        }
        return 30.0f;
    }
}
