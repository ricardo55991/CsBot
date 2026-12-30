using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CsBotManager;

public enum PlantCoverageVerdict
{
    Unsafe = 0,
    Covered = 1,
    UnknownCoverage = 2,
    ElapsedFallback = 3,
    ClockForced = 4
}

public sealed record PlantAllyCoverageCandidate(
    int Slot,
    float X,
    float Y,
    float Z,
    float EyeYawDeg,
    bool HasReadyFirearm,
    bool IsBlind,
    float DistanceToPlanterUnits);

public sealed record PlantSafetyEvaluation(
    bool CanPlant,
    PlantCoverageVerdict Verdict,
    int? CoveringAllySlot,
    float BestDotAlignment,
    string Reason);

public class SiteClearAndPlantController
{
    private readonly BasePlugin _plugin;
    private readonly MapProfileManager _mapProfileManager;
    private readonly RoleManager _roleManager;
    private readonly BotLocomotionDriver _locomotionDriver;

    private float _siteEntryTime = 0.0f;
    private int _lastCarrierSlot = -1;
    private float _lastDamageInSiteTime = -100.0f;
    private bool _hasAnnouncedPlant = false;
    private bool _isClearingActive = false;
    public PlantSafetyEvaluation? LastEvaluation { get; private set; }
    public const float MinCoveringAllyDistanceUnits = 140.0f;
    public const float MaxCoveringAllyDistanceUnits = 900.0f;
    public const float MinCoveringAngleCos = 0.819f; // cos(35°)

    public bool IsClearingActive => _isClearingActive;
    public bool HasAnnouncedPlant => _hasAnnouncedPlant;
    public TacticalCalloutSystem? CalloutSystem { get; set; }

    public SiteClearAndPlantController(
        BasePlugin plugin,
        MapProfileManager mapProfileManager,
        RoleManager roleManager,
        BotLocomotionDriver locomotionDriver)
    {
        _plugin = plugin;
        _mapProfileManager = mapProfileManager;
        _roleManager = roleManager;
        _locomotionDriver = locomotionDriver;
    }

    public void OnRoundStart()
    {
        _siteEntryTime = 0.0f;
        _lastCarrierSlot = -1;
        _lastDamageInSiteTime = -100.0f;
        _hasAnnouncedPlant = false;
        _isClearingActive = false;
        LastEvaluation = null;
    }

    public void OnPlayerHurt(EventPlayerHurt @event)
    {
        var victim = @event.Userid;
        if (victim == null || !victim.IsValid || victim.Team != CsTeam.Terrorist) return;

        // Se um aliado tomou dano dentro ou próximo do bombsite
        if (victim.PlayerPawn.Value?.AbsOrigin != null)
        {
            var pos = victim.PlayerPawn.Value.AbsOrigin;
            var cp = _mapProfileManager.FindChokepointAt(pos.X, pos.Y, pos.Z);
            if (cp != null && (cp.AssociatedBomb == "A" || cp.AssociatedBomb == "B"))
            {
                _lastDamageInSiteTime = Server.CurrentTime;
            }
        }
    }

    public static bool EvaluateAngularPlantSafety(
        bool recentSiteDamage,
        bool visibleEnemyInSite,
        bool hasCoveringAllyInAngle,
        float roundTimeRemaining,
        float dwellSeconds)
    {
        if (roundTimeRemaining <= 12.0f) return true;
        if (recentSiteDamage || visibleEnemyInSite) return false;
        return hasCoveringAllyInAngle || dwellSeconds >= 3.5f;
    }

    /// <summary>
    /// A03: Verifica cobertura angular real (distância 140–900u, arma pronta com munição, não cego,
    /// e direção de olhar do aliado alinhada para um ponto de ameaça/rotação do bombsite).
    /// Sem prova geométrica de linha limpa (RayTrace), distingue Covered de UnknownCoverage.
    /// </summary>
    public static PlantSafetyEvaluation EvaluateAngularPlantCoverage(
        IReadOnlyList<PlantAllyCoverageCandidate> allies,
        IReadOnlyList<(float X, float Y, float Z)> threatChokepoints,
        bool recentSiteDamage,
        bool visibleEnemyInSite,
        float roundTimeRemaining,
        float dwellSeconds,
        bool hasReliableOcclusionProof = false)
    {
        if (roundTimeRemaining <= 12.0f)
        {
            return new PlantSafetyEvaluation(true, PlantCoverageVerdict.ClockForced, null, 0f, "RoundTime<=12s");
        }
        if (recentSiteDamage || visibleEnemyInSite)
        {
            return new PlantSafetyEvaluation(false, PlantCoverageVerdict.Unsafe, null, 0f,
                visibleEnemyInSite ? "VisibleEnemyInSite" : "RecentDamageInSite");
        }

        int? bestSlot = null;
        float bestDot = -1f;
        foreach (var ally in allies)
        {
            if (!ally.HasReadyFirearm || ally.IsBlind) continue;
            if (ally.DistanceToPlanterUnits < MinCoveringAllyDistanceUnits || ally.DistanceToPlanterUnits > MaxCoveringAllyDistanceUnits) continue;

            float rad = ally.EyeYawDeg * (MathF.PI / 180f);
            float fx = MathF.Cos(rad);
            float fy = MathF.Sin(rad);
            foreach (var tp in threatChokepoints)
            {
                float tx = tp.X - ally.X;
                float ty = tp.Y - ally.Y;
                float len = MathF.Sqrt(tx * tx + ty * ty);
                if (len < 16f) continue;
                float dot = (fx * tx + fy * ty) / len;
                if (dot > bestDot)
                {
                    bestDot = dot;
                    if (dot >= MinCoveringAngleCos)
                    {
                        bestSlot = ally.Slot;
                    }
                }
            }
        }

        if (bestSlot.HasValue)
        {
            var verdict = hasReliableOcclusionProof ? PlantCoverageVerdict.Covered : PlantCoverageVerdict.UnknownCoverage;
            return new PlantSafetyEvaluation(true, verdict, bestSlot, MathF.Round(bestDot, 3),
                hasReliableOcclusionProof ? "AllyAlignedWithThreatAngle" : "AllyAlignedWithoutRayTraceOcclusionProof");
        }
        if (dwellSeconds >= 3.5f)
        {
            return new PlantSafetyEvaluation(true, PlantCoverageVerdict.ElapsedFallback, null, MathF.Round(MathF.Max(0f, bestDot), 3),
                $"DwellElapsedFallback({dwellSeconds:F1}s)");
        }
        return new PlantSafetyEvaluation(false, PlantCoverageVerdict.Unsafe, null, MathF.Round(MathF.Max(0f, bestDot), 3),
            "NoReadyAllyCoveringThreatAngle");
    }

    // ==============================================================================
    // Validação de Segurança para Plantar (IsSiteSafeToPlant)
    // ==============================================================================
    public bool IsSiteSafeToPlant(CCSPlayerController carrierBot, float roundTimeRemaining, List<CCSPlayerController> allPlayers)
    {
        if (carrierBot == null || !carrierBot.IsValid || !carrierBot.PawnIsAlive) return false;

        float now = Server.CurrentTime;
        if (roundTimeRemaining <= 12.0f)
        {
            LastEvaluation = new PlantSafetyEvaluation(true, PlantCoverageVerdict.ClockForced, null, 0f, "RoundTime<=12s");
            return true;
        }

        var botPawn = carrierBot.PlayerPawn.Value;
        if (botPawn?.AbsOrigin == null) return false;

        var botPos = botPawn.AbsOrigin;
        if (_siteEntryTime <= 0.0f || _lastCarrierSlot != carrierBot.Slot)
        {
            _siteEntryTime = now;
            _lastCarrierSlot = carrierBot.Slot;
            _isClearingActive = true;
        }

        bool recentDamage = (now - _lastDamageInSiteTime) < 2.0f;
        bool enemyInSite = allPlayers
            .Where(p => p != null && p.IsValid && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist)
            .Any(enemy => TacticalCalloutSystem.CanBotPerceiveEnemy(carrierBot, enemy, CalloutSystem, _mapProfileManager));

        var carrierCp = _mapProfileManager.FindChokepointAt(botPos.X, botPos.Y, botPos.Z);
        string siteCode = carrierCp?.AssociatedBomb ?? "A";
        var threats = _mapProfileManager.CurrentProfile?.Chokepoints?
            .Where(c => string.Equals(c.AssociatedBomb, siteCode, StringComparison.OrdinalIgnoreCase) && c.Id != carrierCp?.Id)
            .Select(c => (c.X, c.Y, c.Z))
            .ToList() ?? new List<(float X, float Y, float Z)>();
        if (threats.Count == 0 && siteCode == "A") threats.Add((100f, -2100f, -160f));
        else if (threats.Count == 0 && siteCode == "B") threats.Add((-1750f, -350f, -160f));

        var allyCands = new List<PlantAllyCoverageCandidate>();
        foreach (var p in allPlayers)
        {
            if (p == null || !p.IsValid || !p.PawnIsAlive || p.Team != CsTeam.Terrorist || p.Slot == carrierBot.Slot) continue;
            var ap = p.PlayerPawn.Value;
            if (ap?.AbsOrigin == null) continue;
            var activeWep = ap.WeaponServices?.ActiveWeapon.Value;
            string wn = activeWep?.DesignerName ?? string.Empty;
            bool readyFirearm = activeWep != null && activeWep.IsValid &&
                                !BotLocomotionDriver.IsGrenadeWeapon(wn) &&
                                !wn.Contains("knife", StringComparison.OrdinalIgnoreCase) &&
                                activeWep.Clip1 > 0;
            float flashProp = 0f;
            try { flashProp = ap.FlashDuration; } catch { }
            bool blind = _locomotionDriver.PerceptionService.IsObserverBlind(p.Slot, flashProp, now);
            float dist = (ap.AbsOrigin - botPos).Length();
            allyCands.Add(new PlantAllyCoverageCandidate(
                p.Slot, ap.AbsOrigin.X, ap.AbsOrigin.Y, ap.AbsOrigin.Z,
                ap.EyeAngles?.Y ?? 0f, readyFirearm, blind, dist));
        }

        bool directLosEnemy = botPawn.Bot?.IsEnemyVisible ?? false;
        bool calloutEnemy = !directLosEnemy && enemyInSite;
        float timeInSite = now - _siteEntryTime;
        var eval = EvaluateAngularPlantCoverage(
            allyCands,
            threats,
            recentDamage,
            visibleEnemyInSite: directLosEnemy || (calloutEnemy && timeInSite < 5.0f),
            roundTimeRemaining,
            timeInSite,
            hasReliableOcclusionProof: false);
        LastEvaluation = eval;
        return eval.CanPlant;
    }

    public void AssignPlantProtectionEscort(CCSPlayerController planter, string site, List<CCSPlayerController> trBots)
    {
        if (planter == null || !planter.IsValid || planter.PlayerPawn.Value?.AbsOrigin == null) return;
        string sector = site.Equals("B", StringComparison.OrdinalIgnoreCase) ? "Bombsite B" : "Bombsite A";
        var coverSpots = _mapProfileManager.GetSpotsForSector(sector, "TR");
        int idx = 0;
        foreach (var escort in trBots.Where(b => b.IsValid && b.PawnIsAlive && b.Slot != planter.Slot).Take(2))
        {
            if (coverSpots.Count > 0)
            {
                var spot = coverSpots[idx % coverSpots.Count];
                _locomotionDriver.NavigateToSpot(escort, spot, hurry: false, EngagementStance.AGGRESSIVE_POKE);
                idx++;
            }
        }
    }

    public CCSPlayerController? AssignBombDropRecovery(Vector? dropPos, List<CCSPlayerController> trBots)
    {
        var aliveTrs = trBots.Where(b => b.IsValid && b.PawnIsAlive && b.PlayerPawn.Value?.AbsOrigin != null).ToList();
        if (aliveTrs.Count == 0) return null;

        CCSPlayerController retriever = dropPos != null
            ? aliveTrs.OrderBy(b => (b.PlayerPawn.Value!.AbsOrigin! - dropPos).Length()).First()
            : aliveTrs.First();

        if (dropPos != null)
        {
            _locomotionDriver.NavigateToPosition(
                retriever,
                dropPos.X,
                dropPos.Y,
                dropPos.Z,
                null,
                null,
                null,
                hurry: true,
                stance: EngagementStance.AGGRESSIVE_POKE,
                priority: BotOrderPriority.Absolute_PlantOrDefuse);
        }
        return retriever;
    }

    // ==============================================================================
    // Escolha de Pixel de Plant (Safe vs. Aberto) & Execução
    // ==============================================================================
    public (Vector TargetPos, bool IsOpen, string DominantSector) GetPlantPosition(CCSPlayerController carrierBot, string bombId, int aliveTrs, int aliveCts)
    {
        var botPawn = carrierBot.PlayerPawn.Value;
        Vector fallbackPos = botPawn?.AbsOrigin != null
            ? new Vector(botPawn.AbsOrigin.X, botPawn.AbsOrigin.Y, botPawn.AbsOrigin.Z)
            : new Vector(-1750.0f, 300.0f, -160.0f);

        bool isBombA = bombId.Equals("A", StringComparison.OrdinalIgnoreCase);

        // Se paridade numérica ou desvantagem (TRs <= 2 ou CTs >= TRs): Plant Safe / Fechado
        bool chooseSafe = (aliveTrs <= 2) || (aliveCts >= aliveTrs);

        if (isBombA)
        {
            if (chooseSafe)
            {
                // Safe Default A (atrás da caixa tripla no Bomb A)
                return (new Vector(-400.0f, -2100.0f, -170.0f), false, "Caverna");
            }
            else
            {
                // Aberto pra Caverna e Palácio no Bomb A
                return (new Vector(-350.0f, -2180.0f, -170.0f), true, "Caverna e Palácio");
            }
        }
        else
        {
            if (chooseSafe)
            {
                // Safe Default B (colado na van / caixa no Bomb B)
                return (new Vector(-1850.0f, 300.0f, -160.0f), false, "Tapete");
            }
            else
            {
                // Aberto pros Tapetes e L no Bomb B
                return (new Vector(-1750.0f, 350.0f, -160.0f), true, "Tapetes e L");
            }
        }
    }

    public void AnnounceAndStartPlant(CCSPlayerController carrierBot, string bombId, int aliveTrs, int aliveCts)
    {
        if (_hasAnnouncedPlant) return;
        _hasAnnouncedPlant = true;
        _isClearingActive = false;

        var plantDecision = GetPlantPosition(carrierBot, bombId, aliveTrs, aliveCts);

        // Comunicação no chat de equipe
        if (plantDecision.IsOpen)
        {
            UtilityAndClockCoordinator.PrintTeamChatAndRadio(
                carrierBot,
                CsTeam.Terrorist,
                carrierBot.PlayerName,
                $"Bomb limpo! Plantando aberto pra {plantDecision.DominantSector}, me cobre!",
                "go");
        }
        else
        {
            UtilityAndClockCoordinator.PrintTeamChatAndRadio(
                carrierBot,
                CsTeam.Terrorist,
                carrierBot.PlayerName,
                $"Risco de retake! Plantando safe atrás da cobertura no Bomb {bombId}, segura a entrada!",
                "holdpos");
        }

        // Move fisicamente o bot até o pixel exato de plant
        _locomotionDriver.NavigateToPoint(carrierBot, plantDecision.TargetPos, hurry: true, EngagementStance.PASSIVE_HOLD);
    }
}
