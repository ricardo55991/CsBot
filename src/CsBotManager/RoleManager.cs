using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CsBotManager;

public sealed class BotRoleAssignmentState
{
    public int Slot { get; init; }
    public string PlayerName { get; set; } = string.Empty;
    public BotRole ProfileRole { get; set; } = BotRole.Rotator;
    public BotRole RoundRole { get; set; } = BotRole.Rotator;
    public BotRole AssignedWeaponRole { get; set; } = BotRole.Rotator;
    public string CurrentWeapon { get; set; } = "none";
    public string RoleAssignmentReason { get; set; } = "INITIAL_PROFILE_ROLE";
    public bool EconomyOverride { get; set; }
    public bool PickupOverride { get; set; }

    public string FormatRoleSummary()
    {
        if (ProfileRole == RoundRole && !EconomyOverride && !PickupOverride)
        {
            return $"{RoundRole}";
        }
        string flags = "";
        if (PickupOverride) flags += ",pickup_override=true";
        if (EconomyOverride) flags += ",econ_override=true";
        return $"{RoundRole} [perfil:{ProfileRole}, arma_role:{AssignedWeaponRole}, motivo:{RoleAssignmentReason}{flags}]";
    }
}

public class RoleManager
{
    private readonly Dictionary<int, BotRole> _botRoles = new();
    private readonly Dictionary<int, BotRoleAssignmentState> _roleStates = new();
    private readonly Dictionary<int, string> _claimedPositions = new();

    public string? GetClaimedPosition(int slot)
    {
        return _claimedPositions.TryGetValue(slot, out var pos) ? pos : null;
    }
    private readonly Dictionary<int, TacticalSpot> _enemyBotSpots = new();

    public bool IsHumanPositionLocked { get; private set; } = false;
    public string LockedSectorName { get; private set; } = string.Empty;

    public void LockHumanPosition(string sector)
    {
        IsHumanPositionLocked = true;
        LockedSectorName = sector;
    }

    public void UnlockHumanPosition()
    {
        IsHumanPositionLocked = false;
        LockedSectorName = string.Empty;
    }

    public void AssignRolesToBots(List<CCSPlayerController> bots, bool clearExisting = false)
    {
        if (clearExisting)
        {
            _botRoles.Clear();
            _roleStates.Clear();
        }

        var roles = new[] { BotRole.AWPer, BotRole.EntryFragger, BotRole.Rotator, BotRole.Anchor, BotRole.Rotator };
        var validBots = bots.Where(b => b != null && b.IsValid).OrderBy(b => b.Slot).ToList();

        int roleIdx = 0;
        foreach (var bot in validBots)
        {
            var assigned = roles[roleIdx % roles.Length];
            _botRoles[bot.Slot] = assigned;
            _roleStates[bot.Slot] = new BotRoleAssignmentState
            {
                Slot = bot.Slot,
                PlayerName = bot.PlayerName ?? $"Bot_{bot.Slot}",
                ProfileRole = assigned,
                RoundRole = assigned,
                AssignedWeaponRole = assigned,
                CurrentWeapon = "none",
                RoleAssignmentReason = "INITIAL_PROFILE_ROLE",
                EconomyOverride = false,
                PickupOverride = false
            };
            roleIdx++;
        }
    }

    public void AssignInitialRoleForSlot(int slot, string playerName, BotRole profileRole)
    {
        _botRoles[slot] = profileRole;
        _roleStates[slot] = new BotRoleAssignmentState
        {
            Slot = slot,
            PlayerName = playerName,
            ProfileRole = profileRole,
            RoundRole = profileRole,
            AssignedWeaponRole = profileRole,
            CurrentWeapon = "none",
            RoleAssignmentReason = "INITIAL_PROFILE_ROLE",
            EconomyOverride = false,
            PickupOverride = false
        };
    }

    public void ReconcileWeaponRoleOverride(
        int slot,
        string currentWeapon,
        bool hasSavedAwp,
        bool teamAlreadyHasSavedAwpOnTeammate,
        bool couldNotAffordAwp)
    {
        if (!_roleStates.TryGetValue(slot, out var state))
        {
            var baseRole = _botRoles.GetValueOrDefault(slot, BotRole.Rotator);
            state = new BotRoleAssignmentState
            {
                Slot = slot,
                ProfileRole = baseRole,
                RoundRole = baseRole,
                AssignedWeaponRole = baseRole
            };
            _roleStates[slot] = state;
        }

        state.CurrentWeapon = currentWeapon;
        bool holdingAwp = currentWeapon.Contains("awp", StringComparison.OrdinalIgnoreCase) || hasSavedAwp;

        if (holdingAwp && state.ProfileRole != BotRole.AWPer)
        {
            state.RoundRole = BotRole.AWPer;
            state.AssignedWeaponRole = BotRole.AWPer;
            state.PickupOverride = true;
            state.EconomyOverride = false;
            state.RoleAssignmentReason = "SAVED_AWP_PICKUP_OVERRIDE";
            _botRoles[slot] = BotRole.AWPer;
        }
        else if (!holdingAwp && state.ProfileRole == BotRole.AWPer)
        {
            if (teamAlreadyHasSavedAwpOnTeammate)
            {
                state.RoundRole = BotRole.Rotator;
                state.AssignedWeaponRole = BotRole.Rotator;
                state.PickupOverride = true;
                state.EconomyOverride = couldNotAffordAwp;
                state.RoleAssignmentReason = "TEAMMATE_SAVED_AWP_ROLE_SWAP";
                _botRoles[slot] = BotRole.Rotator;
            }
            else if (couldNotAffordAwp)
            {
                state.RoundRole = BotRole.Rotator;
                state.AssignedWeaponRole = BotRole.Rotator;
                state.EconomyOverride = true;
                state.RoleAssignmentReason = "ECONOMY_OVERRIDE_NO_AWP_FUNDS";
            }
        }
        else
        {
            state.RoundRole = state.ProfileRole;
            state.AssignedWeaponRole = holdingAwp ? BotRole.AWPer : state.ProfileRole;
            state.EconomyOverride = false;
            state.PickupOverride = false;
            state.RoleAssignmentReason = "PROFILE_MATCHED";
            _botRoles[slot] = state.RoundRole;
        }
    }

    public BotRoleAssignmentState? GetRoleAssignmentState(int slot)
    {
        return _roleStates.TryGetValue(slot, out var state) ? state : null;
    }

    public BotRole? GetBotRole(CCSPlayerController bot)
    {
        if (_roleStates.TryGetValue(bot.Slot, out var st))
        {
            return st.RoundRole;
        }
        if (_botRoles.TryGetValue(bot.Slot, out var role))
        {
            return role;
        }
        return null;
    }

    public BotRole? GetBotProfileRole(int slot)
    {
        if (_roleStates.TryGetValue(slot, out var st))
        {
            return st.ProfileRole;
        }
        return _botRoles.TryGetValue(slot, out var r) ? r : null;
    }

    public CCSPlayerController? GetBotByRole(List<CCSPlayerController> bots, BotRole role)
    {
        return bots.FirstOrDefault(b => _botRoles.TryGetValue(b.Slot, out var r) && r == role);
    }

    public void SetEnemyBotSpots(Dictionary<int, TacticalSpot> setup)
    {
        _enemyBotSpots.Clear();
        foreach (var kvp in setup)
        {
            _enemyBotSpots[kvp.Key] = kvp.Value;
        }
    }

    public TacticalSpot? GetEnemyBotSpot(int botSlot)
    {
        return _enemyBotSpots.TryGetValue(botSlot, out var spot) ? spot : null;
    }

    public bool ClaimPositionForPlayer(
        CCSPlayerController player,
        string sectorName,
        List<CCSPlayerController> teamBots,
        TacticalPlan plan,
        MapProfileManager mapProfileManager)
    {
        string resolvedTarget = mapProfileManager.ResolveVoiceSynonym(sectorName);
        var cp = mapProfileManager.FindChokepointByNameOrSynonym(resolvedTarget);
        if (cp != null)
        {
            resolvedTarget = cp.Name;
        }

        _claimedPositions[player.Slot] = resolvedTarget;

        var resolvedSite = CsBotManager.Tactics.MapSiteResolver.Resolve(resolvedTarget, mapProfileManager).Site;
        if (resolvedSite == CsBotManager.Domain.ResolvedSite.Unknown)
        {
            resolvedSite = CsBotManager.Tactics.MapSiteResolver.Resolve(sectorName, mapProfileManager).Site;
        }
        bool humanClaimedMid = resolvedSite == CsBotManager.Domain.ResolvedSite.Mid;
        bool humanClaimedB = resolvedSite == CsBotManager.Domain.ResolvedSite.B;
        bool humanClaimedA = resolvedSite == CsBotManager.Domain.ResolvedSite.A;

        // Item 14: Prioriza mover Rotator/Support antes de deslocar um Anchor explícito (HoldSiteLocked)
        var orderedBots = teamBots
            .OrderBy(b =>
            {
                var r = GetBotRole(b) ?? BotRole.Rotator;
                bool hasOrder = plan.TryGetOrderForBot(b.Slot, r, out var o);
                bool locked = hasOrder && o != null && o.HoldSiteLocked;
                return locked ? 1 : 0;
            })
            .ToList();

        foreach (var bot in orderedBots)
        {
            var role = GetBotRole(bot) ?? BotRole.Rotator;
            if (!plan.TryGetOrderForBot(bot.Slot, role, out var order))
            {
                continue;
            }

            var ordSite = CsBotManager.Tactics.MapSiteResolver.Resolve(order.TargetArea, mapProfileManager).Site;
            bool botIsInTarget = order.TargetArea.Equals(resolvedTarget, StringComparison.OrdinalIgnoreCase) ||
                                 (resolvedSite != CsBotManager.Domain.ResolvedSite.Unknown && ordSite == resolvedSite);

            if (!botIsInTarget) continue;

            string alternativeArea;
            if (player.Team == CsTeam.CounterTerrorist)
            {
                // Conta quantos OUTROS bots vivos estão atualmente no A, no Meio e no B para manter 2A - 1 Meio - 2B!
                int countA = 0, countMid = 0, countB = 0;
                foreach (var other in teamBots)
                {
                    if (other.Slot == bot.Slot) continue;
                    var otherRole = GetBotRole(other) ?? BotRole.Rotator;
                    if (plan.TryGetOrderForBot(other.Slot, otherRole, out var otherOrd))
                    {
                        var otherSite = CsBotManager.Tactics.MapSiteResolver.Resolve(otherOrd.TargetArea, mapProfileManager).Site;
                        if (otherSite == CsBotManager.Domain.ResolvedSite.Mid)
                            countMid++;
                        else if (otherSite == CsBotManager.Domain.ResolvedSite.B)
                            countB++;
                        else if (otherSite == CsBotManager.Domain.ResolvedSite.A)
                            countA++;
                    }
                }

                if (humanClaimedMid)
                {
                    // Se o humano foi para o Meio, os 4 bots devem fechar 2 no A e 2 no B!
                    alternativeArea = countB < 2 ? "Bombsite B" : "Bombsite A";
                }
                else if (humanClaimedA)
                {
                    // Se o humano foi para o A, garante que o Meio tenha 1 ou o B tenha 2
                    alternativeArea = countMid < 1 ? "Mid Window" : (countB < 2 ? "Bombsite B" : "Bombsite A");
                }
                else
                {
                    // Se o humano foi para o B, garante que o Meio tenha 1 ou o A tenha 2
                    alternativeArea = countMid < 1 ? "Mid Window" : (countA < 2 ? "Bombsite A" : "Bombsite B");
                }
            }
            else
            {
                var resTgt = CsBotManager.Tactics.MapSiteResolver.Resolve(resolvedTarget, mapProfileManager).Site;
                alternativeArea = resTgt == CsBotManager.Domain.ResolvedSite.A ? "Bombsite B" : "Top Mid";
            }

            // Escolhe um SpotId que ainda não esteja em uso por outro bot do time
            var usedSpots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var other in teamBots)
            {
                if (other.Slot == bot.Slot) continue;
                var otherRole = GetBotRole(other) ?? BotRole.Rotator;
                if (plan.TryGetOrderForBot(other.Slot, otherRole, out var otherOrd) && !string.IsNullOrEmpty(otherOrd.StagingSpotId))
                {
                    usedSpots.Add(otherOrd.StagingSpotId);
                }
            }

            string teamSideStr = player.Team == CsTeam.CounterTerrorist ? "CT" : "TR";
            var sectorSpots = mapProfileManager.GetSpotsForSector(alternativeArea, teamSideStr);
            var newStagingSpot = sectorSpots.FirstOrDefault(s => !usedSpots.Contains(s.Id))
                              ?? mapProfileManager.GetMatchingSpotForOrder(role, alternativeArea, player.Team, true);
            var newExecSpot = mapProfileManager.GetMatchingSpotForOrder(role, alternativeArea, player.Team, false) ?? newStagingSpot;

            string actionDesc = $"Cedendo {resolvedTarget} para {player.PlayerName}; recompondo formação em {alternativeArea}";

            // Atualiza tanto a ordem de slot (V4.3) quanto a ordem de role e CtFormationAssignments
            void ApplyUpdatedOrder(BotTacticalOrder targetOrd)
            {
                targetOrd.TargetArea = alternativeArea;
                targetOrd.RoleAction = actionDesc;
                if (newStagingSpot != null)
                {
                    targetOrd.StagingSpotId = newStagingSpot.Id;
                    targetOrd.Stance = newStagingSpot.RecommendedStance;
                    targetOrd.FallbackSpotId = newStagingSpot.FallbackSpotId ?? targetOrd.FallbackSpotId;
                }
                if (newExecSpot != null)
                {
                    targetOrd.ExecuteSpotId = newExecSpot.Id;
                }
            }

            ApplyUpdatedOrder(order);
            if (plan.BotOrders.TryGetValue($"slot_{bot.Slot}", out var slotOrder) && !ReferenceEquals(slotOrder, order))
            {
                ApplyUpdatedOrder(slotOrder);
            }
            if (plan.BotOrders.TryGetValue(GetOrderKey(role), out var roleOrder) && !ReferenceEquals(roleOrder, order))
            {
                ApplyUpdatedOrder(roleOrder);
            }

            if (player.Team == CsTeam.CounterTerrorist && newStagingSpot != null)
            {
                var altSite = CsBotManager.Tactics.MapSiteResolver.Resolve(alternativeArea, mapProfileManager).Site;
                plan.CtFormationAssignments[bot.Slot] = new CtFormationAssignment
                {
                    Slot = bot.Slot,
                    FormationRole = altSite == CsBotManager.Domain.ResolvedSite.B
                        ? CtFormationRole.B2_Support
                        : (altSite == CsBotManager.Domain.ResolvedSite.Mid ? CtFormationRole.Mid_Controller : CtFormationRole.A2_Support),
                    AssignedSite = altSite == CsBotManager.Domain.ResolvedSite.B
                        ? "B"
                        : (altSite == CsBotManager.Domain.ResolvedSite.Mid ? "Mid" : "A"),
                    InitialSpot = newStagingSpot.Id,
                    ExecuteSpot = newExecSpot?.Id ?? newStagingSpot.Id,
                    RotationPolicy = "HoldUntilTrigger",
                    HoldMinimumDuration = 22.0f
                };
            }

            return true;
        }

        return false;
    }

    // Ponto 4: "Vamos jogar respawn" com Consciência de Arma
    public void AssignPositionsBySpawn(List<CCSPlayerController> ctBots, TacticalPlan plan, MapProfileManager mapProfileManager)
    {
        var midChokepoint = mapProfileManager.FindChokepointByNameOrSynonym("meio") ?? mapProfileManager.FindChokepointByNameOrSynonym("janela");
        var bChokepoint = mapProfileManager.FindChokepointByNameOrSynonym("b") ?? mapProfileManager.FindChokepointByNameOrSynonym("tapete");
        var aChokepoint = mapProfileManager.FindChokepointByNameOrSynonym("a") ?? mapProfileManager.FindChokepointByNameOrSynonym("caverna");

        foreach (var bot in ctBots)
        {
            if (!bot.IsValid || bot.PlayerPawn.Value == null || bot.PlayerPawn.Value.AbsOrigin == null) continue;
            var pos = bot.PlayerPawn.Value.AbsOrigin;

            float distMid = midChokepoint != null ? (pos - new Vector(midChokepoint.X, midChokepoint.Y, midChokepoint.Z)).Length() : 99999f;
            float distB = bChokepoint != null ? (pos - new Vector(bChokepoint.X, bChokepoint.Y, bChokepoint.Z)).Length() : 99999f;
            float distA = aChokepoint != null ? (pos - new Vector(aChokepoint.X, aChokepoint.Y, aChokepoint.Z)).Length() : 99999f;

            var role = GetBotRole(bot) ?? BotRole.Rotator;
            string key = GetOrderKey(role);

            if (plan.BotOrders.TryGetValue(key, out var order))
            {
                if (distMid <= distB && distMid <= distA)
                {
                    // Spawn mais perto do Meio
                    order.TargetArea = "Mid Window";
                    if (role == BotRole.AWPer)
                    {
                        order.StagingSpotId = "ct_mid_window_deep_awp";
                        order.Stance = EngagementStance.PASSIVE_HOLD;
                    }
                    else
                    {
                        // Rifler no Meio: Consciência de Arma (Não dar a cara aberta; jiggle info e mira recuada)
                        order.StagingSpotId = "ct_mid_connector_headshot";
                        order.Stance = EngagementStance.JIGGLE_INFO;
                        order.RoleAction = "Marcando subida do L / Conector com Jiggle Peek de informação (sem trocação aberta com AWP)";
                    }
                }
                else if (distB <= distA)
                {
                    // Spawn mais perto do B
                    order.TargetArea = "Bombsite B";
                    order.StagingSpotId = "ct_b_bench_deep";
                    order.Stance = EngagementStance.PASSIVE_HOLD;
                }
                else
                {
                    // Spawn mais perto do A
                    order.TargetArea = "Bombsite A";
                    order.StagingSpotId = "ct_a_stairs_cross";
                    order.Stance = EngagementStance.PASSIVE_HOLD;
                }
            }
        }

        UtilityAndClockCoordinator.PrintTeamChat(CsTeam.CounterTerrorist, "IGL", "Ordem aceita: JOGANDO PELO RESPAWN! Cada um no pixel mais próximo sem se expor!");
    }

    // Módulo 1: Setup de "Double AWP" Rico no CT
    public void ConfigureDoubleAwpSetup(CCSPlayerController anchorBot, TacticalPlan plan)
    {
        var role = GetBotRole(anchorBot) ?? BotRole.Anchor;
        string key = GetOrderKey(role);

        if (plan.BotOrders.TryGetValue(key, out var order))
        {
            var ordSite = CsBotManager.Tactics.MapSiteResolver.Resolve(order.TargetArea).Site;
            if (ordSite == CsBotManager.Domain.ResolvedSite.A)
            {
                order.StagingSpotId = "ct_a_ticket_passive";
                order.Stance = EngagementStance.PASSIVE_HOLD;
                order.RoleAction = "Double AWP CT: Cravado de sniper longa distância no Ticket A";
            }
            else
            {
                order.StagingSpotId = "ct_b_van_peek";
                order.Stance = EngagementStance.PASSIVE_HOLD;
                order.RoleAction = "Double AWP CT: Cravado de sniper longa distância na Van B";
            }
        }
    }

    public static string GetOrderKey(BotRole role) => role switch
    {
        BotRole.AWPer => "bot_awper",
        BotRole.EntryFragger => "bot_entry",
        BotRole.Rotator => "bot_rotator",
        BotRole.Anchor => "bot_anchor",
        _ => "bot_rotator"
    };
}
