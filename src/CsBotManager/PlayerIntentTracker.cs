using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;

using CsTimer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace CsBotManager;

public class PlayerIntentTracker
{
    private readonly CsBotManagerPlugin _plugin;
    private readonly RoleManager _roleManager;
    private readonly MapProfileManager _mapProfileManager;

    private CsTimer? _trackingTimer;
    private float _roundStartTime = 0.0f;
    private bool _hasSwappedThisRound = false;
    private string? _candidateSectorId;
    private float _candidateDwellStartTime;
    public const float RequiredIntentDwellSeconds = 2.0f;

    public PlayerIntentTracker(CsBotManagerPlugin plugin, RoleManager roleManager, MapProfileManager mapProfileManager)
    {
        _plugin = plugin;
        _roleManager = roleManager;
        _mapProfileManager = mapProfileManager;
    }

    public static bool HasSustainedDwell(string? currentCandidateId, string? observedSectorId, float dwellStartTime, float now, float requiredSeconds = RequiredIntentDwellSeconds)
    {
        if (string.IsNullOrEmpty(observedSectorId)) return false;
        if (!string.Equals(currentCandidateId, observedSectorId, StringComparison.OrdinalIgnoreCase)) return false;
        return (now - dwellStartTime) >= requiredSeconds;
    }

    public void OnRoundStart()
    {
        _trackingTimer?.Kill();
        _trackingTimer = null;
        _hasSwappedThisRound = false;
        _roundStartTime = 0.0f;
        _candidateSectorId = null;
        _candidateDwellStartTime = 0.0f;
    }

    public void OnRoundFreezeEnd(TacticalPlan plan, CCSPlayerController? human, List<CCSPlayerController> teamBots)
    {
        _roundStartTime = Server.CurrentTime;
        _hasSwappedThisRound = false;
        _candidateSectorId = null;
        _candidateDwellStartTime = 0.0f;

        if (human == null || !human.IsValid) return;

        // Item 14: Monitora por até 10s, exigindo permanência contínua >= 2.0s no setor antes de trocar o bot
        _trackingTimer = _plugin.AddRoundTimer(0.4f, () =>
        {
            if (_hasSwappedThisRound || human == null || !human.IsValid || human.PlayerPawn.Value == null)
            {
                return;
            }

            float now = Server.CurrentTime;
            float elapsed = now - _roundStartTime;
            if (elapsed > 10.0f)
            {
                _trackingTimer?.Kill();
                _trackingTimer = null;
                return;
            }

            var playerPos = human.PlayerPawn.Value.AbsOrigin;
            if (playerPos == null) return;

            var matchedCp = _mapProfileManager.CurrentProfile.Chokepoints
                .FirstOrDefault(cp => (playerPos - new Vector(cp.X, cp.Y, cp.Z)).Length() <= cp.Radius + 150.0f);

            if (matchedCp == null)
            {
                _candidateSectorId = null;
                _candidateDwellStartTime = 0.0f;
                return;
            }

            if (!string.Equals(_candidateSectorId, matchedCp.Id, StringComparison.OrdinalIgnoreCase))
            {
                _candidateSectorId = matchedCp.Id;
                _candidateDwellStartTime = now;
                return;
            }

            if (!HasSustainedDwell(_candidateSectorId, matchedCp.Id, _candidateDwellStartTime, now))
            {
                return;
            }

            var chokepoint = matchedCp;
            bool swapped = _roleManager.ClaimPositionForPlayer(human, chokepoint.Name, teamBots, plan, _mapProfileManager);
            if (swapped)
            {
                _hasSwappedThisRound = true;
                _trackingTimer?.Kill();
                _trackingTimer = null;

                // V3-T1: Remove eventual atribuição residual do humano em CtFormationAssignments e garante zero spot duplicado entre bots vivos
                plan.CtFormationAssignments.Remove(human.Slot);
                var usedSpots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var bot in teamBots)
                {
                    if (!bot.IsValid || !bot.PawnIsAlive) continue;
                    var role = _roleManager.GetBotRole(bot);
                    if (plan.TryGetOrderForBot(bot.Slot, role, out var order))
                    {
                        var spot = _mapProfileManager.GetSpotById(order.StagingSpotId);
                        if (spot != null && usedSpots.Contains(spot.Id))
                        {
                            string sideStr = bot.Team == CsTeam.CounterTerrorist ? "CT" : "TR";
                            var alt = _mapProfileManager.GetSpotsForSector(order.TargetArea, sideStr)
                                .FirstOrDefault(s => !usedSpots.Contains(s.Id));
                            if (alt != null)
                            {
                                spot = alt;
                                order.StagingSpotId = alt.Id;
                                if (plan.CtFormationAssignments.TryGetValue(bot.Slot, out var ca))
                                {
                                    ca.InitialSpot = alt.Id;
                                }
                            }
                        }
                        if (spot != null)
                        {
                            usedSpots.Add(spot.Id);
                            _plugin.LocomotionDriver?.NavigateToSpot(bot, spot, hurry: false, order.Stance);
                        }
                    }
                }

                HumanCommunicationLogger.RecordCommunication(
                    "AUTO_INTENT",
                    human.Team,
                    Math.Max(1, plan.RoundId),
                    $"Movimento detectado para {chokepoint.Name}",
                    "PLAYER_INTENT_TRACKER",
                    $"ClaimPosition({chokepoint.Name}, swapped=true)",
                    0.01);

                UtilityAndClockCoordinator.PrintTeamChat(human.Team, human.PlayerName, $"Assumiu {chokepoint.Name.ToUpper()}. Bots reorganizados!");
                human.PrintToCenterHtml($"<font color='#00FFCC' size='4'><b>🔄 [Swap Automático] Assumiu: {chokepoint.Name.ToUpper()}!</b></font>");
            }
        }, TimerFlags.REPEAT);
    }
}
