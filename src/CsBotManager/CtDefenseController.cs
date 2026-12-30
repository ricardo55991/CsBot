using System.IO;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Tactics;
using CsBotManager.Utility;
using CsBotManager.Serialization;

using CsTimer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace CsBotManager;

public class CtDefenseController
{
    private readonly CsBotManagerPlugin _plugin;
    private readonly MapProfileManager _mapProfileManager;
    private readonly RoleManager _roleManager;
    private readonly BotLocomotionDriver _locomotionDriver;

    private AlertLevel _currentAlertLevel = AlertLevel.Level0_Default;
    private float _lastPressureTimeA = -100.0f;
    private float _lastPressureTimeB = -100.0f;
    private CsTimer? _duoTimer;

    /// <summary>
    /// CT-D3: Avaliacao pura e deterministica de pressao exclusiva em A ou B.
    /// Rejeita pressao simultanea ou sobreposta dentro da janela anti-fake.
    /// </summary>
    public static bool EvaluateExclusivePressureSite(
        AlertLevel alertLevel,
        float now,
        float lastPressureTimeA,
        float lastPressureTimeB,
        out string site,
        out float ageSeconds,
        float maxAgeSeconds = 12.0f,
        float antiFakeWindowSeconds = 5.0f)
    {
        site = string.Empty;
        ageSeconds = float.PositiveInfinity;
        if (alertLevel != AlertLevel.Level1_PressureNoBomb)
            return false;

        bool hasA = lastPressureTimeA > 0f && (now - lastPressureTimeA) >= 0f && (now - lastPressureTimeA) <= maxAgeSeconds;
        bool hasB = lastPressureTimeB > 0f && (now - lastPressureTimeB) >= 0f && (now - lastPressureTimeB) <= maxAgeSeconds;
        if (!hasA && !hasB)
            return false;

        if ((hasA && hasB) ||
            (lastPressureTimeA > 0f && lastPressureTimeB > 0f && Math.Abs(lastPressureTimeA - lastPressureTimeB) < antiFakeWindowSeconds))
            return false;

        if (hasA)
        {
            site = "A";
            ageSeconds = now - lastPressureTimeA;
            return true;
        }

        if (hasB)
        {
            site = "B";
            ageSeconds = now - lastPressureTimeB;
            return true;
        }

        return false;
    }

    /// <summary>
    /// TAC-06 / CT-D3: Consulta somente-leitura e zero-alloc para verificar se há pressão exclusiva
    /// confirmada (sem pressão simultânea em A e B dentro da janela anti-fake de Tuning) em A ou B.
    /// </summary>
    public bool TryGetExclusivePressureSite(float now, out string site, out float ageSeconds) =>
        EvaluateExclusivePressureSite(
            _currentAlertLevel,
            now,
            _lastPressureTimeA,
            _lastPressureTimeB,
            out site,
            out ageSeconds,
            maxAgeSeconds: 12.0f,
            antiFakeWindowSeconds: Tuning.FakeAntiRotateWindowSeconds);

    /// <summary>
    /// CT-D4: Resolucao multi-mapa de spot de reforco CT para o bombsite alvo (zero hardcodes de Mirage).
    /// </summary>
    public static TacticalSpot? ResolveReinforceSpotForSite(
        MapProfileManager? mapProfileManager,
        string targetSite,
        IReadOnlySet<string>? excludedSpotIds = null)
    {
        if (mapProfileManager == null) return null;
        var resolved = MapSiteResolver.ResolveSiteCodeOnly(targetSite);
        string targetSector = resolved == ResolvedSite.B ? "Bombsite B" : "Bombsite A";
        var ctSpots = mapProfileManager.GetSpotsForSector(targetSector, "CT");
        if (ctSpots.Count > 0)
        {
            return ctSpots.FirstOrDefault(s => (excludedSpotIds == null || !excludedSpotIds.Contains(s.Id)) && !s.IsOffAngle &&
                    ((s.Usage & SpotUsage.Hold) != 0 || (s.Usage & SpotUsage.Retake) != 0))
                ?? ctSpots.FirstOrDefault(s => (excludedSpotIds == null || !excludedSpotIds.Contains(s.Id)) && !s.IsOffAngle)
                ?? ctSpots.FirstOrDefault(s => excludedSpotIds == null || !excludedSpotIds.Contains(s.Id))
                ?? ctSpots.FirstOrDefault(s => !s.IsOffAngle)
                ?? ctSpots[0];
        }
        var anySpots = mapProfileManager.GetSpotsForSector(targetSector, "ANY");
        return anySpots.FirstOrDefault(s => (excludedSpotIds == null || !excludedSpotIds.Contains(s.Id)) && !s.IsOffAngle)
            ?? anySpots.FirstOrDefault(s => !s.IsOffAngle)
            ?? anySpots.FirstOrDefault();
    }

    public void SyncRotatedSlotOrder(CCSPlayerController bot, TacticalPlan? plan, string targetSite, TacticalSpot spot, string reason)
    {
        if (bot == null || !bot.IsValid || plan == null || spot == null) return;
        string targetSector = MapSiteResolver.ResolveSiteCodeOnly(targetSite) == ResolvedSite.B ? "Bombsite B" : "Bombsite A";
        UpdateBotOrderSpot(bot, plan, targetSector, spot, EngagementStance.PASSIVE_HOLD, reason);
    }

    /// <summary>
    /// CT-D5: Seleciona doador para cobrir baixa no Meio somente de um site (A ou B) com >= 2 defensores vivos.
    /// </summary>
    public static int SelectMidCoverDonorSlot(
        IReadOnlyList<(int Slot, string AssignedSite, bool HoldSiteLocked, bool IsAnchorRole)> aliveCts)
    {
        if (aliveCts == null || aliveCts.Count == 0) return -1;
        int countA = 0, countB = 0;
        for (int i = 0; i < aliveCts.Count; i++)
        {
            if (string.Equals(aliveCts[i].AssignedSite, "A", StringComparison.OrdinalIgnoreCase)) countA++;
            else if (string.Equals(aliveCts[i].AssignedSite, "B", StringComparison.OrdinalIgnoreCase)) countB++;
        }

        int bestSlot = -1;
        int bestRank = int.MaxValue;
        for (int i = 0; i < aliveCts.Count; i++)
        {
            var c = aliveCts[i];
            bool eligibleSite = (string.Equals(c.AssignedSite, "A", StringComparison.OrdinalIgnoreCase) && countA >= 2) ||
                                (string.Equals(c.AssignedSite, "B", StringComparison.OrdinalIgnoreCase) && countB >= 2);
            if (!eligibleSite) continue;
            int rank = (c.HoldSiteLocked ? 2 : 0) + (c.IsAnchorRole ? 1 : 0);
            if (rank < bestRank)
            {
                bestRank = rank;
                bestSlot = c.Slot;
            }
        }
        return bestSlot;
    }

    /// <summary>
    /// CT-D5: Seleciona rotator do site oposto em efeito domino (exige >= 2 defensores, preserva o ancora).
    /// </summary>
    public static int SelectDominoRotatorSlot(
        IReadOnlyList<(int Slot, bool HoldSiteLocked, bool IsAnchorRole)> oppositeSiteDefenders)
    {
        if (oppositeSiteDefenders == null || oppositeSiteDefenders.Count < 2) return -1;
        int bestSlot = -1;
        int bestRank = int.MaxValue;
        for (int i = 0; i < oppositeSiteDefenders.Count; i++)
        {
            var d = oppositeSiteDefenders[i];
            int rank = (d.HoldSiteLocked ? 2 : 0) + (d.IsAnchorRole ? 1 : 0);
            if (rank < bestRank)
            {
                bestRank = rank;
                bestSlot = d.Slot;
            }
        }
        return bestSlot;
    }

    /// <summary>
    /// CT-D5: Antes da C4 ser plantada, mesmo em colapso total de um bomb, preserva 1 ancora vivo no bomb oposto.
    /// </summary>
    public static bool ShouldKeepOppositeAnchorOnSiteCollapse(bool isBombPlanted, int aliveCtCount, int oppositeSiteAliveCount) =>
        !isBombPlanted && aliveCtCount >= 2 && oppositeSiteAliveCount >= 1;
    private readonly Random _random = new();
    public TacticalUtilityTuningConfig Tuning { get; set; } = TacticalUtilityTuningConfig.Default;
    private readonly Dictionary<string, CtContainmentDecision> _lastContainmentBySite = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, float> _lastContainmentUtilityBySite = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, float> _lastHeContainmentBySite = new(StringComparer.OrdinalIgnoreCase);
    public const float HeFollowUpCooldownSeconds = 10.0f;
    public const float HeAfterMolotovMinDelaySeconds = 3.0f;

    public static bool CanDispatchHeFollowUpAfterMolotov(
        float now,
        float lastPrimaryUtilityAt,
        float lastHeAt,
        AudioPressureLevel pressure,
        bool isEnemyVisibleOrSustained = false)
    {
        if ((now - lastHeAt) < HeFollowUpCooldownSeconds) return false;
        if ((now - lastPrimaryUtilityAt) < HeAfterMolotovMinDelaySeconds) return false;
        return isEnemyVisibleOrSustained || pressure is AudioPressureLevel.SustainedActivity
            or AudioPressureLevel.ProbablePressure
            or AudioPressureLevel.ConfirmedRush
            or AudioPressureLevel.VisualConfirmedContact;
    }
    private readonly object _auditGate = new();
    private readonly List<CtAudioDefenseAuditRecord> _audioDefenseAudit = new();
    private readonly Dictionary<string, long> _audioDefenseClassificationCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _audioDefensePressureCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _audioDefenseActionCounts = new(StringComparer.Ordinal);
    private readonly List<GrenadeAudioDiagnosticRecord> _grenadeAudioDiagnostics = new();
    private readonly Dictionary<string, long> _grenadeAudioStatusCounts = new(StringComparer.Ordinal);
    private int _currentRoundId;

    public enum GrenadeAudioCausalStatus
    {
        VALID_GRENADE_AUDIO = 0,
        NO_GRENADE_IN_RANGE = 1,
        OCCLUDED = 2,
        DEDUPLICATED = 3,
        EXPIRED = 4,
        OVERRIDDEN_BY_OTHER_CUE = 5,
        EVENT_NOT_REGISTERED = 6
    }

    public sealed record GrenadeAudioDiagnosticRecord(
        float ServerTime,
        int Tick,
        int RoundId,
        string Status,
        string GrenadeSubKind,
        string SectorId,
        string Site,
        int ListenerSlot,
        float Dist3D,
        float? NavDist,
        bool WallOccluded,
        string DecisionAction,
        string Detail);

    public void RecordGrenadeAudioDiagnostic(
        GrenadeAudioCausalStatus status,
        string grenadeSubKind,
        string sectorId,
        string site,
        int listenerSlot,
        float dist3D,
        float? navDist,
        bool wallOccluded,
        string decisionAction,
        string detail)
    {
        string key = status.ToString();
        lock (_auditGate)
        {
            _grenadeAudioStatusCounts[key] = _grenadeAudioStatusCounts.GetValueOrDefault(key) + 1;
            if (_grenadeAudioDiagnostics.Count < 256)
            {
                _grenadeAudioDiagnostics.Add(new GrenadeAudioDiagnosticRecord(
                    MathF.Round(Server.CurrentTime, 3),
                    Server.TickCount,
                    _currentRoundId,
                    key,
                    grenadeSubKind ?? string.Empty,
                    sectorId ?? string.Empty,
                    site ?? string.Empty,
                    listenerSlot,
                    float.IsFinite(dist3D) ? MathF.Round(dist3D, 1) : -1f,
                    navDist.HasValue && float.IsFinite(navDist.Value) ? MathF.Round(navDist.Value, 1) : null,
                    wallOccluded,
                    decisionAction ?? string.Empty,
                    detail ?? string.Empty));
            }
        }
    }

    public (Dictionary<string, long> StatusCounts, List<GrenadeAudioDiagnosticRecord> Records) GetGrenadeAudioDiagnosticsSnapshot()
    {
        lock (_auditGate)
        {
            return (
                new Dictionary<string, long>(_grenadeAudioStatusCounts, StringComparer.Ordinal),
                new List<GrenadeAudioDiagnosticRecord>(_grenadeAudioDiagnostics));
        }
    }

    public void ClearGrenadeAudioDiagnosticsForProbe()
    {
        lock (_auditGate)
        {
            _grenadeAudioDiagnostics.Clear();
            _grenadeAudioStatusCounts.Clear();
        }
    }

    public sealed record CtAudioCausalAction(
        string CueId,
        string ActionType,
        int TargetSlot,
        string Stage, // Requested -> Accepted -> Applied -> Observed | Rejected
        string Detail);

    public sealed record CtAudioDefenseAuditRecord(
        float ServerTime,
        int Tick,
        int RoundId,
        int ListenerSlot,
        string ListenerName,
        string PerceivedSectorId,
        string Site,
        string EventKind,
        float Confidence,
        int EstimatedDistinctSources,
        string PressureLevel,
        string DecisionAction,
        string DecisionReason,
        bool HasCoveringAlly,
        bool EnemyVisible,
        bool HasGrenadeEquipped,
        string UtilityAction,
        bool RotationAuthorized,
        string ObservedOutcome,
        string Classification,
        string CueId = "",
        IReadOnlyList<CtAudioCausalAction>? Actions = null);

    private long _audioCueSeq;

    public void SetCurrentRoundId(int roundId) => _currentRoundId = roundId;

    public CtContainmentDecision? GetLastContainmentDecision(string site) =>
        _lastContainmentBySite.TryGetValue(site, out var d) ? d : null;

    /// <summary>
    /// Avalia a cadeia completa auditiva CT: PerceptionAndIntelService -> cluster de pressão -> decisão de contenção
    /// (preservar em passo isolado / forçar arma em contato próximo / conter pressão multi-inimigo / anti-fake / preservar retake).
    /// </summary>
    public CtContainmentDecision EvaluateDefensiveAudioAndContainment(
        string sectorId,
        string? associatedBomb,
        TacticalPlan plan,
        List<CCSPlayerController> ctBots,
        CsBotManager.Perception.PerceptionAndIntelService? perception,
        bool isBombPlanted,
        int listenerSlot = -1,
        string listenerName = "",
        string eventKind = "AudioEvent",
        bool skipReportBombPressure = false,
        CsBotManager.Perception.GroundOrigin? sectorAnchorOverride = null,
        string? eventSubKind = null)
    {
        float now = Server.CurrentTime;
        var siteRes = !string.IsNullOrWhiteSpace(associatedBomb)
            ? MapSiteResolver.ResolveSiteCodeOnly(associatedBomb)
            : MapSiteResolver.Resolve(sectorId, _mapProfileManager).Site;
        string site = siteRes == ResolvedSite.B ? "B" : (siteRes == ResolvedSite.A ? "A" : "Unknown");

        var origins = new Dictionary<int, CsBotManager.Perception.GroundOrigin>();
        foreach (var b in ctBots)
        {
            var o = b?.PlayerPawn.Value?.AbsOrigin;
            if (b != null && b.IsValid && b.PawnIsAlive && o != null)
            {
                origins[b.Slot] = new CsBotManager.Perception.GroundOrigin(o.X, o.Y, o.Z);
            }
        }

        bool otherSiteRecent = site == "A"
            ? (_lastPressureTimeB > 0 && (now - _lastPressureTimeB) <= Tuning.FakeAntiRotateWindowSeconds)
            : (_lastPressureTimeA > 0 && (now - _lastPressureTimeA) <= Tuning.FakeAntiRotateWindowSeconds);

        var assessment = perception != null
            ? perception.EvaluateSectorAudioPressure(CsTeam.CounterTerrorist, sectorId, site, origins, now, otherSiteRecent, Tuning)
            : new SectorAudioPressureAssessment(sectorId, site, 0, 0, float.PositiveInfinity, false, false, 0f, AudioPressureLevel.None, "NoPerceptionService");

        var cp = _mapProfileManager.FindChokepointByNameOrSynonym(sectorId);
        float anchorX = cp?.X ?? sectorAnchorOverride?.X ?? 0f;
        float anchorY = cp?.Y ?? sectorAnchorOverride?.Y ?? 0f;
        float anchorZ = cp?.Z ?? sectorAnchorOverride?.Z ?? 0f;
        bool hasAnchor = cp != null || sectorAnchorOverride.HasValue;
        var defender = ctBots
            .Where(b => b != null && b.IsValid && b.PawnIsAlive && b.PlayerPawn.Value?.AbsOrigin != null)
            .OrderBy(b => !hasAnchor ? 0f : (b.PlayerPawn.Value!.AbsOrigin! - new Vector(anchorX, anchorY, anchorZ)).Length())
            .FirstOrDefault();

        bool enemyVisibleNow = defender?.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false;
        var activeWeaponName = defender?.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? string.Empty;
        bool hasGrenadeEquipped = BotLocomotionDriver.IsGrenadeWeapon(activeWeaponName);
        bool hasCoveringAlly = false;
        if (defender?.PlayerPawn.Value?.AbsOrigin != null)
        {
            var dOrg = defender.PlayerPawn.Value.AbsOrigin;
            hasCoveringAlly = ctBots.Any(other =>
                other != null && other.IsValid && other.PawnIsAlive && other.Slot != defender.Slot &&
                other.PlayerPawn.Value?.AbsOrigin != null &&
                (other.PlayerPawn.Value.AbsOrigin - dOrg).Length() <= Tuning.CoveringAllyMaxDistanceUnits);
        }

        bool isRetakePassive = string.Equals(plan.PlayId, "CT_RETAKE_PASSIVE_SETUP", StringComparison.OrdinalIgnoreCase);
        // UTL-02: Checa apenas smoke ativa no setor para não impedir Molotov/HE/Flash defensiva sob pressão real.
        bool hasActiveSmoke = cp != null && _locomotionDriver.UtilityLifecycle.IsSectorBlockedByOwnOrActiveUtility(cp.Id, CsTeam.CounterTerrorist, now, "smoke");
        bool hasActiveUtil = hasActiveSmoke && assessment.PressureLevel < AudioPressureLevel.ProbablePressure;

        var decision = CtDefensiveContainmentEvaluator.Evaluate(
            assessment,
            enemyVisibleNow,
            secondsSinceLastVisualThreat: -1f,
            hasGrenadeEquipped,
            hasCoveringAlly,
            isBombPlanted,
            isRetakePassive,
            hasActiveUtil,
            Tuning);

        _lastContainmentBySite[site] = decision;

        // T05: Lista causal de ações por CueId (Requested -> Accepted -> Applied -> Observed | Rejected)
        // Só promove a Observed mediante confirmação física real, sem sobrescrever outra ação do mesmo ciclo!
        string cueId = $"cue_{_currentRoundId}_{Interlocked.Increment(ref _audioCueSeq)}";
        var causalActions = new List<CtAudioCausalAction>();
        string utilityAction = (!decision.ShouldThrowUtility && !decision.ShouldCancelEquippedGrenade) ? "PRESERVED" : "NONE";
        string observedOutcome = "DecisionOnly";
        string classification = "DECISION_OBSERVED";

        if (decision.ShouldCancelEquippedGrenade && defender != null)
        {
            _locomotionDriver.CancelPendingUtilityForSlot(defender.Slot, "CloseThreatSurvivalFirearm");
            _locomotionDriver.ForceEquipBestFirearm(defender, "CT_DEFENSE_CONTROLLER", authorizationChecked: false);
            string afterWep = defender.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? string.Empty;
            bool confirmedFirearm = !string.IsNullOrEmpty(afterWep) && !BotLocomotionDriver.IsGrenadeWeapon(afterWep);
            string stage = confirmedFirearm ? "Observed" : "Applied";
            causalActions.Add(new CtAudioCausalAction(cueId, "CANCEL_UTILITY_EQUIP_FIREARM", defender.Slot, stage, $"afterWep={afterWep}"));
            utilityAction = "CANCELLED_FOR_FIREARM";
            observedOutcome = $"CancelledUtilityAndEquippedFirearm(slot={defender.Slot},stage={stage})";
            classification = confirmedFirearm ? "ACTION_OBSERVED" : "ACTION_APPLIED";
        }

        // Pressão real multi-fonte / rush: aciona ReportBombPressure (que já respeita trava de âncora oposta e anti-fake)
        if (decision.AllowMidSupportRotate && !isBombPlanted)
        {
            if (!skipReportBombPressure)
            {
                ReportBombPressure(sectorId, plan, ctBots);
            }
            bool hasMoveOrder = defender != null && _locomotionDriver.GetNavState(defender.Slot) != null;
            string rotStage = hasMoveOrder ? "Applied" : "Requested";
            string rotDetail = skipReportBombPressure ? $"site={site},alreadyReported=true" : $"site={site}";
            causalActions.Add(new CtAudioCausalAction(cueId, "MID_SUPPORT_ROTATE", defender?.Slot ?? -1, rotStage, rotDetail));
            observedOutcome = $"MidSupportRotateTriggered(site={site},stage={rotStage})";
            if (classification == "DECISION_OBSERVED") classification = "ACTION_APPLIED";
        }

        // Dispara no máximo 1 utilitária de contenção por setor/site com cooldown calibrável e alvo geométrico real;
        // HE possui cooldown próprio (_lastHeContainmentBySite) para permitir HE contextual após molotov sob pressão real.
        string cooldownKey = site == "A" ? "A" : (site == "B" ? "B" : "Mid");
        float lastSiteUtilAt = _lastContainmentUtilityBySite.TryGetValue(cooldownKey, out float prevAt) ? prevAt : -999f;
        float lastSiteHeAt = _lastHeContainmentBySite.TryGetValue(cooldownKey, out float prevHeAt) ? prevHeAt : -999f;
        bool primaryReady = (now - lastSiteUtilAt) >= Tuning.ContainmentUtilityCooldownSeconds;
        bool heFollowUpReady = !primaryReady && CanDispatchHeFollowUpAfterMolotov(now, lastSiteUtilAt, lastSiteHeAt, assessment.PressureLevel);
        if (decision.ShouldThrowUtility && defender != null && (primaryReady || heFollowUpReady))
        {
            float tgtX = anchorX, tgtY = anchorY, tgtZ = anchorZ;
            string tgtSector = cp?.Id ?? sectorId;
            bool hasTarget = hasAnchor;
            if (UtilityLineupTaskCoordinator.TryResolveTacticalUtilityTarget(sectorId, "hegrenade", out float rx, out float ry, out float rz, out string rSec))
            {
                tgtX = rx; tgtY = ry; tgtZ = rz; tgtSector = rSec; hasTarget = true;
            }
            if (!hasTarget)
            {
                causalActions.Add(new CtAudioCausalAction(cueId, "CONTAINMENT_UTILITY", defender.Slot, "Rejected", "NO_TARGET"));
                utilityAction = "NO_TARGET_GEOMETRY";
                observedOutcome = "BlockedNoTargetGeometry";
                classification = "BLOCKED";
            }
            else
            {
                bool defenderEnemyVisibleNow = defender.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false;
                var candidateThrowers = new List<CCSPlayerController> { defender };
                // Se o defensor mais próximo está em duelo visual direto, permite que um aliado coberto próximo contenha com HE/flash/smoke.
                foreach (var ally in ctBots)
                {
                    if (ally == null || !ally.IsValid || !ally.PawnIsAlive || ally.Slot == defender.Slot) continue;
                    var ao = ally.PlayerPawn.Value?.AbsOrigin;
                    if (ao == null) continue;
                    float ad = MathF.Sqrt((ao.X - tgtX) * (ao.X - tgtX) + (ao.Y - tgtY) * (ao.Y - tgtY));
                    if (ad <= 950.0f && !(ally.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false))
                    {
                        candidateThrowers.Add(ally);
                    }
                }

                int molDef = UtilityLineupTaskCoordinator.ResolveDefIndex("molotov", CsTeam.CounterTerrorist);
                bool dispatchedUtility = false;
                string blockReason = "NO_INVENTORY_FOR_CONTAINMENT";

                foreach (var thrower in candidateThrowers)
                {
                    if (dispatchedUtility) break;
                    bool tVis = thrower.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false;
                    if (tVis)
                    {
                        if (blockReason == "NO_INVENTORY_FOR_CONTAINMENT") blockReason = "ENEMY_VISIBLE_SURVIVAL";
                        continue;
                    }
                    if (_locomotionDriver.UtilityTaskCoordinator.IsSlotActive(thrower.Slot) ||
                        _locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(thrower.Slot, out _))
                    {
                        if (blockReason == "NO_INVENTORY_FOR_CONTAINMENT") blockReason = "SLOT_BUSY_OR_LOCKED";
                        continue;
                    }

                    var tOrg = thrower.PlayerPawn.Value?.AbsOrigin;
                    if (tOrg == null) continue;
                    float tDist2D = MathF.Sqrt((tgtX - tOrg.X) * (tgtX - tOrg.X) + (tgtY - tOrg.Y) * (tgtY - tOrg.Y));

                    bool hasMol = BotLocomotionDriver.HasUtilityDefIndexInInventory(thrower, molDef);
                    bool hasSmoke = BotLocomotionDriver.HasUtilityDefIndexInInventory(thrower, 45);
                    bool hasHe = BotLocomotionDriver.HasUtilityDefIndexInInventory(thrower, 44);
                    bool hasFlash = BotLocomotionDriver.HasUtilityDefIndexInInventory(thrower, 43);

                    if (!hasMol && !hasSmoke && !hasHe && !hasFlash) continue;

                    // 1) Molotov / Smoke se disponível e elegível (apenas quando cooldown primário liberado)
                    // UTL-02: se já há smoke ativa no setor, prioriza Incendiary (48) sem duplicar smoke.
                    bool smokeAllowedNow = !hasActiveSmoke;
                    int primaryDef = primaryReady
                        ? (hasMol ? molDef : (hasSmoke && smokeAllowedNow ? 45 : -1))
                        : -1;
                    if (primaryDef > 0 &&
                        _locomotionDriver.TryThrowUtility(thrower, primaryDef, tgtX, tgtY, tgtZ, "CtAudioContainUtility", out _, out _, out _, out _))
                    {
                        _lastContainmentUtilityBySite[cooldownKey] = now;
                        bool taskAccepted = _locomotionDriver.UtilityTaskCoordinator.IsSlotActive(thrower.Slot);
                        string uStage = taskAccepted ? "Accepted" : "Requested";
                        causalActions.Add(new CtAudioCausalAction(cueId, "CONTAINMENT_UTILITY", thrower.Slot, uStage, $"def={primaryDef},sector={tgtSector}"));
                        utilityAction = primaryDef == molDef ? "MOLOTOV_DISPATCHED" : "SMOKE_DISPATCHED";
                        observedOutcome = $"ContainmentUtilityDispatched(slot={thrower.Slot},def={primaryDef},sector={tgtSector},stage={uStage})";
                        if (classification == "DECISION_OBSERVED") classification = taskAccepted ? "ACTION_ACCEPTED" : "ACTION_REQUESTED";
                        dispatchedUtility = true;
                        continue;
                    }

                    // 2) HE (44) para contenção contextual (inclusive follow-up após molotov) sem atingir aliados (splash guard >= 280u)
                    if (hasHe && (now - lastSiteHeAt) >= HeFollowUpCooldownSeconds)
                    {
                        if (tDist2D < 260.0f || tDist2D > 980.0f)
                        {
                            blockReason = "OUT_OF_RANGE";
                        }
                        else
                        {
                            bool allyNearTgt = ctBots.Any(a =>
                                a != null && a.IsValid && a.PawnIsAlive && a.Slot != thrower.Slot &&
                                a.PlayerPawn.Value?.AbsOrigin != null &&
                                MathF.Sqrt(
                                    (a.PlayerPawn.Value.AbsOrigin.X - tgtX) * (a.PlayerPawn.Value.AbsOrigin.X - tgtX) +
                                    (a.PlayerPawn.Value.AbsOrigin.Y - tgtY) * (a.PlayerPawn.Value.AbsOrigin.Y - tgtY)) <= 280.0f);
                            if (allyNearTgt)
                            {
                                blockReason = "ALLY_NEAR_TARGET";
                            }
                            else if (_locomotionDriver.TryThrowUtility(thrower, 44, tgtX, tgtY, tgtZ, "CtAudioContainHE", out _, out _, out _, out _))
                            {
                                _lastHeContainmentBySite[cooldownKey] = now;
                                causalActions.Add(new CtAudioCausalAction(cueId, "CONTAINMENT_UTILITY", thrower.Slot, "Accepted", $"def=44,sector={tgtSector}"));
                                utilityAction = "HE_DISPATCHED";
                                observedOutcome = $"ContainmentUtilityDispatched(slot={thrower.Slot},def=44,sector={tgtSector},stage=Accepted)";
                                if (classification == "DECISION_OBSERVED") classification = "ACTION_ACCEPTED";
                                dispatchedUtility = true;
                                continue;
                            }
                        }
                    }

                    // 3) Flash (43) 100% submetida à FlashSafetyPolicy
                    if (!dispatchedUtility && primaryReady && hasFlash)
                    {
                        if (tDist2D < 260.0f || tDist2D > 820.0f)
                        {
                            if (blockReason == "NO_INVENTORY_FOR_CONTAINMENT") blockReason = "OUT_OF_RANGE";
                        }
                        else if (_locomotionDriver.TryThrowUtility(thrower, 43, tgtX, tgtY, tgtZ + 55f, "CtAudioContainFlash", out _, out _, out _, out _))
                        {
                            _lastContainmentUtilityBySite[cooldownKey] = now;
                            causalActions.Add(new CtAudioCausalAction(cueId, "CONTAINMENT_UTILITY", thrower.Slot, "Accepted", $"def=43,sector={tgtSector}"));
                            utilityAction = "FLASH_DISPATCHED";
                            observedOutcome = $"ContainmentUtilityDispatched(slot={thrower.Slot},def=43,sector={tgtSector},stage=Accepted)";
                            if (classification == "DECISION_OBSERVED") classification = "ACTION_ACCEPTED";
                            dispatchedUtility = true;
                            continue;
                        }
                        else if (blockReason == "NO_INVENTORY_FOR_CONTAINMENT")
                        {
                            blockReason = "FLASH_SAFETY_OR_REJECTED";
                        }
                    }
                }

                if (!dispatchedUtility)
                {
                    causalActions.Add(new CtAudioCausalAction(cueId, "CONTAINMENT_UTILITY", defender.Slot, "Rejected", blockReason));
                    utilityAction = blockReason;
                    observedOutcome = $"BlockedContainment({blockReason})";
                    classification = "BLOCKED";
                }
            }
        }
        else if (decision.ShouldThrowUtility && (now - lastSiteUtilAt) < Tuning.ContainmentUtilityCooldownSeconds)
        {
            causalActions.Add(new CtAudioCausalAction(cueId, "CONTAINMENT_UTILITY", defender?.Slot ?? -1, "Rejected", "COOLDOWN"));
            utilityAction = "COOLDOWN_BLOCKED";
            observedOutcome = "BlockedByContainmentCooldown";
            classification = "BLOCKED";
        }

        lock (_auditGate)
        {
            _audioDefenseClassificationCounts[classification] = _audioDefenseClassificationCounts.GetValueOrDefault(classification) + 1;
            string pKey = assessment.PressureLevel.ToString();
            _audioDefensePressureCounts[pKey] = _audioDefensePressureCounts.GetValueOrDefault(pKey) + 1;
            string aKey = decision.Action.ToString();
            _audioDefenseActionCounts[aKey] = _audioDefenseActionCounts.GetValueOrDefault(aKey) + 1;
            if (_audioDefenseAudit.Count < 512)
            {
                _audioDefenseAudit.Add(new CtAudioDefenseAuditRecord(
                    MathF.Round(now, 3),
                    Server.TickCount,
                    _currentRoundId,
                    listenerSlot >= 0 ? listenerSlot : (defender?.Slot ?? -1),
                    !string.IsNullOrEmpty(listenerName) ? listenerName : (defender?.PlayerName ?? ""),
                    sectorId,
                    site,
                    eventKind,
                    MathF.Round(assessment.Confidence, 3),
                    assessment.EstimatedDistinctSources,
                    pKey,
                    aKey,
                    decision.Reason,
                    hasCoveringAlly,
                    enemyVisibleNow,
                    hasGrenadeEquipped,
                    utilityAction,
                    decision.AllowMidSupportRotate && !isBombPlanted,
                    observedOutcome,
                    classification,
                    cueId,
                    causalActions));
            }
        }

        return decision;
    }

    public string ExportAuditJson(string outputDir = @"E:\CS2_AI_Server\debug_logs")
    {
        Directory.CreateDirectory(outputDir);
        string path = Path.Combine(outputDir, $"ct_audio_defense_audit_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
        lock (_auditGate)
        {
            var payload = new
            {
                schema = "csbot.ct_audio_defense_audit.v1",
                generated_at_utc = DateTime.UtcNow.ToString("O"),
                data_nature = "REAL",
                hidden_enemy_coordinates_exposed = false,
                total_evaluations = _audioDefenseClassificationCounts.Values.Sum(),
                counts_by_classification = _audioDefenseClassificationCounts,
                counts_by_pressure_level = _audioDefensePressureCounts,
                counts_by_decision_action = _audioDefenseActionCounts,
                records_count = _audioDefenseAudit.Count,
                records = _audioDefenseAudit,
                grenade_audio_diagnostics_by_status = _grenadeAudioStatusCounts,
                grenade_audio_records_count = _grenadeAudioDiagnostics.Count,
                grenade_audio_records = _grenadeAudioDiagnostics
            };
            File.WriteAllText(path, JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
        }
        return path;
    }

    public AlertLevel CurrentAlertLevel => _currentAlertLevel;

    public CtDefenseController(
        CsBotManagerPlugin plugin,
        MapProfileManager mapProfileManager,
        RoleManager roleManager,
        BotLocomotionDriver locomotionDriver)
    {
        _plugin = plugin;
        _mapProfileManager = mapProfileManager;
        _roleManager = roleManager;
        _locomotionDriver = locomotionDriver;
    }

    public void OnRoundStart(TacticalPlan plan, List<CCSPlayerController> ctBots)
    {
        _currentAlertLevel = AlertLevel.Level0_Default;
        plan.CurrentAlertLevel = AlertLevel.Level0_Default;
        _lastPressureTimeA = -100.0f;
        _lastPressureTimeB = -100.0f;
        _lastContainmentUtilityBySite.Clear();
        _lastHeContainmentBySite.Clear();
        _duoTimer?.Kill();
        _duoTimer = null;

        ApplyComplementaryCrossfire(plan, ctBots);
    }

    public void ApplyComplementaryCrossfire(TacticalPlan plan, List<CCSPlayerController> ctBots)
    {
        // Se o plano já foi materializado com as 5 formações pré-validadas do TacticalUtilityIglEngine,
        // preserva os 5 spots distintos e o HoldSiteLocked=true sem sobrescrever!
        if (plan.CtFormationAssignments.Count >= 5)
        {
            TacticalOrderMaterializer.MaterializeCt212Orders(plan, ctBots, _mapProfileManager);
            return;
        }

        var bBots = new List<CCSPlayerController>();
        var aBots = new List<CCSPlayerController>();

        foreach (var bot in ctBots)
        {
            var role = _roleManager.GetBotRole(bot);
            if (role == null) continue;

            string key = RoleManager.GetOrderKey(role.Value);
            if (plan.BotOrders.TryGetValue(key, out var order))
            {
                order.HoldSiteLocked = false;
                var resolvedArea = MapSiteResolver.Resolve(order.TargetArea, _mapProfileManager);
                if (resolvedArea.Site == ResolvedSite.B)
                    bBots.Add(bot);
                else if (resolvedArea.Site == ResolvedSite.A)
                    aBots.Add(bot);
            }
        }

        // Se houver 2 defensores no Bomb B: cria Fogo Cruzado Tapete x L/Mercado cravados no site
        if (bBots.Count >= 2)
        {
            var bot1 = bBots[0];
            var bot2 = bBots[1];
            var role1 = _roleManager.GetBotRole(bot1);
            var role2 = _roleManager.GetBotRole(bot2);

            if (role1 != null && plan.BotOrders.TryGetValue(RoleManager.GetOrderKey(role1.Value), out var order1))
            {
                order1.StagingSpotId = "b_van_behind_apps_hold"; // Spot 06: Marca saída dos apartamentos/tapete cravado
                order1.Stance = EngagementStance.PASSIVE_HOLD;
                order1.HoldSiteLocked = true;
            }
            if (role2 != null && plan.BotOrders.TryGetValue(RoleManager.GetOrderKey(role2.Value), out var order2))
            {
                order2.StagingSpotId = "b_short_pillar_hold_apps"; // Spot 01: Marca L/Short cruzando com a Van
                order2.Stance = EngagementStance.PASSIVE_HOLD;
                order2.HoldSiteLocked = true;
            }
            Server.PrintToConsole($"[CtDefenseController] Crossfire B armado e cravado: {bot1.PlayerName} (Van/Tapete #06) x {bot2.PlayerName} (Short/Pilar #01).");
        }

        // Se houver 2 defensores no Bomb A: cria Fogo Cruzado Degrau x Firebox
        if (aBots.Count >= 2)
        {
            var bot1 = aBots[0];
            var bot2 = aBots[1];
            var role1 = _roleManager.GetBotRole(bot1);
            var role2 = _roleManager.GetBotRole(bot2);

            if (role1 != null && plan.BotOrders.TryGetValue(RoleManager.GetOrderKey(role1.Value), out var order1))
            {
                order1.StagingSpotId = "ct_a_stairs_cross";
                order1.Stance = EngagementStance.PASSIVE_HOLD;
            }
            if (role2 != null && plan.BotOrders.TryGetValue(RoleManager.GetOrderKey(role2.Value), out var order2))
            {
                order2.StagingSpotId = "ct_a_firebox_oneanddone";
                order2.Stance = EngagementStance.ONE_AND_DONE;
            }
            Server.PrintToConsole($"[CtDefenseController] Crossfire A armado: {bot1.PlayerName} (Stairs) x {bot2.PlayerName} (Firebox).");
        }
    }

    public void OnRoundFreezeEnd(TacticalPlan plan, List<CCSPlayerController> ctBots)
    {
        if (plan.CtDuoPlay == CtDuoPlayType.None || ctBots.Count < 2) return;

        var supportBot = _roleManager.GetBotByRole(ctBots, BotRole.Rotator) ??
                         _roleManager.GetBotByRole(ctBots, BotRole.AWPer) ??
                         ctBots[0];

        var entryBot = _roleManager.GetBotByRole(ctBots, BotRole.EntryFragger) ??
                       ctBots.FirstOrDefault(b => b.Slot != supportBot.Slot) ??
                       ctBots[1];

        if (supportBot == null || entryBot == null) return;

        string duoName = plan.CtDuoPlay == CtDuoPlayType.DominioCavernaRamp ? "Caverna/Rampa A" : "Meio/Conector";
        MatchTelemetryLogger.SafePrintToConsole($"[CT Duo Play] Jogada ensaiada ativada: {duoName} ({supportBot.PlayerName} + {entryBot.PlayerName})");

        // 1.5s após freeze: Support prepara pop-flash somente com inventário, alvo geométrico e FlashSafetyPolicy (Frente 1 & 2)
        _duoTimer = _plugin.AddRoundTimer(1.5f, () =>
        {
            if (!supportBot.IsValid || !entryBot.IsValid || !supportBot.PawnIsAlive || !entryBot.PawnIsAlive) return;
            if (!BotLocomotionDriver.HasUtilityDefIndexInInventory(supportBot, 43)) return;

            string targetSector = plan.CtDuoPlay == CtDuoPlayType.DominioCavernaRamp ? "caverna" : "meio";
            RequestBotSupportFlash(entryBot, targetSector, ctBots);

            // 1.0s após a flash: Entry avança para o pixel agressivo via NavMesh (C-01C)
            _plugin.AddRoundTimer(1.0f, () =>
            {
                if (!entryBot.IsValid || !entryBot.PawnIsAlive) return;

                string aggressiveSpotId = plan.CtDuoPlay == CtDuoPlayType.DominioCavernaRamp
                    ? "ct_a_palace_close_poke"
                    : "ct_mid_short_catwalk";

                var spot = _mapProfileManager.GetSpotById(aggressiveSpotId);
                if (spot != null)
                {
                    if (_locomotionDriver.IsCtV4ControlledSlot?.Invoke(entryBot.Slot) == true)
                    {
                        return;
                    }
                    if (_locomotionDriver.IsOpeningCanaryActiveSlot?.Invoke(entryBot.Slot) == true)
                    {
                        int rnd = _locomotionDriver.GetCurrentRoundId?.Invoke() ?? 1;
                        if (_locomotionDriver.LeaseManager == null || !_locomotionDriver.LeaseManager.AllowCompetingWriter(rnd, entryBot.Slot, Server.TickCount, "CtDefenseController.DuoPlay", $"NavigateToSpot:{aggressiveSpotId}"))
                        {
                            return;
                        }
                    }

                    _locomotionDriver.NavigateToSpot(entryBot, spot, hurry: true, EngagementStance.ONE_AND_DONE);

                    var role = _roleManager.GetBotRole(entryBot);
                    if (role != null && plan.BotOrders.TryGetValue(RoleManager.GetOrderKey(role.Value), out var order))
                    {
                        order.Stance = EngagementStance.ONE_AND_DONE;
                    }

                    MatchTelemetryLogger.SafePrintToConsole($"[CtDefenseController] {entryBot.PlayerName} dominou o espaço em postura ONE_AND_DONE.");
                }
            });

            // 6.0s após o avanço: Support volta para sua posição segura via NavMesh (C-01C)
            _plugin.AddRoundTimer(6.0f, () =>
            {
                if (!supportBot.IsValid || !supportBot.PawnIsAlive) return;

                string fallbackId = plan.CtDuoPlay == CtDuoPlayType.DominioCavernaRamp
                    ? "ct_a_stairs_cross"
                    : "ct_jungle_safe";

                var safeSpot = _mapProfileManager.GetSpotById(fallbackId);
                if (safeSpot != null)
                {
                    _locomotionDriver.NavigateToSpot(supportBot, safeSpot, hurry: false, EngagementStance.PASSIVE_HOLD);
                    MatchTelemetryLogger.SafePrintToConsole($"[CtDefenseController] {supportBot.PlayerName} concluiu o suporte e retornou para reforçar o setor base.");
                }
            });
        });
    }

    public void ReportBombPressure(string sector, TacticalPlan plan, List<CCSPlayerController> ctBots)
    {
        if (_currentAlertLevel == AlertLevel.Level2_BombConfirmed) return;

        float now = Server.CurrentTime;
        var resolvedPressure = MapSiteResolver.Resolve(sector, _mapProfileManager);
        if (resolvedPressure.Site is not (ResolvedSite.A or ResolvedSite.B))
        {
            return; // Mid ou Unknown não confirma pressão exclusiva em Bomb A ou B
        }
        bool isBombA = resolvedPressure.Site == ResolvedSite.A;
        bool isBombB = resolvedPressure.Site == ResolvedSite.B;

        if (isBombA) _lastPressureTimeA = now;
        if (isBombB) _lastPressureTimeB = now;

        // Se houver barulho em ambos os bombs (janela anti-fake do Tuning ou pressão ainda ativa <= 12s), é suspeita de Split/Fake -> ninguém roda!
        float antiFakeWin = Tuning.FakeAntiRotateWindowSeconds;
        bool otherRecent = (isBombA && _lastPressureTimeB > 0f && (now - _lastPressureTimeB) <= 12.0f) ||
                           (isBombB && _lastPressureTimeA > 0f && (now - _lastPressureTimeA) <= 12.0f);
        if ((Math.Abs(_lastPressureTimeA - _lastPressureTimeB) < antiFakeWin && _lastPressureTimeA > 0 && _lastPressureTimeB > 0) || otherRecent)
        {
            _currentAlertLevel = AlertLevel.Level0_Default;
            plan.CurrentAlertLevel = AlertLevel.Level0_Default;
            MatchTelemetryLogger.SafePrintToConsole("[CT Defesa] Pressão simultânea detectada em A e B! ANTI-FAKE ATIVADO: todos os defensores mantêm posições.");
            return;
        }

        // Alerta Nível 1: Pressão em um bomb SEM a C4 confirmada
        _currentAlertLevel = AlertLevel.Level1_PressureNoBomb;
        plan.CurrentAlertLevel = AlertLevel.Level1_PressureNoBomb;

        if (isBombA)
        {
            MatchTelemetryLogger.SafePrintToConsole("[CT Defesa] Alerta Nível 1: Pressão no Bomb A sem C4 confirmada! Meio apoia Jungle; Âncora B travado no site.");

            // Se houver defensor avançado na A (ex: perto da Rampa/Palácio em AGGRESSIVE_POKE), recua para ângulo de crossfire seguro (Ticket / Stairs)
            foreach (var bot in ctBots.Where(b => b != null && b.IsValid && b.PawnIsAlive))
            {
                if (_locomotionDriver.IsCtV4ControlledSlot?.Invoke(bot.Slot) == true) continue;
                if (IsBotAssignedToSector(bot, plan, "A") && plan.TryGetOrderForBot(bot.Slot, _roleManager.GetBotRole(bot), out var aOrder))
                {
                    if (aOrder.Stance == EngagementStance.AGGRESSIVE_POKE || aOrder.StagingSpotId.Contains("ramp", StringComparison.OrdinalIgnoreCase) || aOrder.StagingSpotId.Contains("palace_close", StringComparison.OrdinalIgnoreCase))
                    {
                        var safeSpotA = _mapProfileManager.GetSpotById("ct_a_ticket")
                                     ?? _mapProfileManager.GetSpotById("ct_a_ticket_passive")
                                     ?? _mapProfileManager.GetSpotById("ct_a_stairs")
                                     ?? ResolveReinforceSpotForSite(_mapProfileManager, "A");
                        if (safeSpotA != null)
                        {
                            UpdateBotOrderSpot(bot, plan, "Bombsite A", safeSpotA, EngagementStance.PASSIVE_HOLD, "Recuo tático para crossfire seguro na A sob pressão");
                            _locomotionDriver.NavigateToSpot(bot, safeSpotA, hurry: true, EngagementStance.PASSIVE_HOLD);
                        }
                    }
                }
            }

            // Trava pelo menos 1 Âncora do Bomb B no site contra Fake
            var bAnchor = ctBots.FirstOrDefault(b => b != null && b.IsValid && b.PawnIsAlive && IsBotAssignedToSector(b, plan, "B"));
            if (bAnchor != null && plan.TryGetOrderForBot(bAnchor.Slot, _roleManager.GetBotRole(bAnchor), out var anchorOrd))
            {
                anchorOrd.HoldSiteLocked = true;
                if (_locomotionDriver.IsCtV4ControlledSlot?.Invoke(bAnchor.Slot) != true)
                {
                    _locomotionDriver.HoldPosition(bAnchor, 8.0f, false);
                }
            }

            // O defensor do Meio desce para a Jungle/Conector para ajudar a A
            var midBot = ctBots.FirstOrDefault(b => b != null && b.IsValid && b.PawnIsAlive && IsBotAssignedToSector(b, plan, "Mid"))
                      ?? _roleManager.GetBotByRole(ctBots, BotRole.Rotator);
            if (midBot != null && midBot.PawnIsAlive && _locomotionDriver.IsCtV4ControlledSlot?.Invoke(midBot.Slot) != true)
            {
                var spot = _mapProfileManager.GetSpotById("ct_a_jungle_support")
                        ?? _mapProfileManager.GetSpotById("ct_mid_connector")
                        ?? ResolveReinforceSpotForSite(_mapProfileManager, "A");
                if (spot != null)
                {
                    UpdateBotOrderSpot(midBot, plan, "Bombsite A", spot, EngagementStance.PASSIVE_HOLD, "Apoio do Meio na Jungle/Conector para o Bomb A");
                    _locomotionDriver.NavigateToSpot(midBot, spot, hurry: true, EngagementStance.PASSIVE_HOLD);
                }
            }
        }
        else if (isBombB)
        {
            MatchTelemetryLogger.SafePrintToConsole("[CT Defesa] Alerta Nível 1: Pressão no Bomb B sem C4 confirmada! Meio apoia Mercado/L; Âncora A travado no site.");

            // Trava pelo menos 1 Âncora do Bomb A no site contra Fake
            var aAnchor = ctBots.FirstOrDefault(b => b != null && b.IsValid && b.PawnIsAlive && IsBotAssignedToSector(b, plan, "A"));
            if (aAnchor != null && plan.TryGetOrderForBot(aAnchor.Slot, _roleManager.GetBotRole(aAnchor), out var anchorOrd))
            {
                anchorOrd.HoldSiteLocked = true;
                if (_locomotionDriver.IsCtV4ControlledSlot?.Invoke(aAnchor.Slot) != true)
                {
                    _locomotionDriver.HoldPosition(aAnchor, 8.0f, false);
                }
            }

            // O defensor do Meio puxa para o Mercado / Short B para apoiar a B
            var midBot = ctBots.FirstOrDefault(b => b != null && b.IsValid && b.PawnIsAlive && IsBotAssignedToSector(b, plan, "Mid"))
                      ?? _roleManager.GetBotByRole(ctBots, BotRole.Rotator);
            if (midBot != null && midBot.PawnIsAlive && _locomotionDriver.IsCtV4ControlledSlot?.Invoke(midBot.Slot) != true)
            {
                var spot = _mapProfileManager.GetSpotById("ct_b_market_door")
                        ?? _mapProfileManager.GetSpotById("ct_b_short_cat")
                        ?? ResolveReinforceSpotForSite(_mapProfileManager, "B");
                if (spot != null)
                {
                    UpdateBotOrderSpot(midBot, plan, "Bombsite B", spot, EngagementStance.PASSIVE_HOLD, "Apoio do Meio para o Bomb B");
                    _locomotionDriver.NavigateToSpot(midBot, spot, hurry: true, EngagementStance.PASSIVE_HOLD);
                }
            }
        }
    }

    /// <summary>
    /// Executa a Rotação em Cadeia Orgânica (Efeito Dominó) quando um defensor CT morre em A, B ou Meio:
    /// - Se morreu 1 no Bomb (resta 1 vivo no Bomb): o sobrevivente recua para ângulo de sobrevivência (Ticket/Mercado),
    ///   o bot do Meio assume o reforço direto no Bomb e 1 dos 2 bots do outro Bomb puxa para o Meio/Conector (mantendo 1 Âncora fixo no bomb oposto).
    /// - Se morreram TODOS os defensores do Bomb (0 vivos no Bomb): os sobreviventes que vêm do outro lado seguram
    ///   nas entradas de contenção (Jungle/CT ou Mercado/L) para reagrupar para o Retake em vez de entrarem de 1 em 1.
    /// </summary>
    public void HandleCtDefenderDeath(
        CCSPlayerController victim,
        string deathSector,
        TacticalPlan plan,
        List<CCSPlayerController> aliveCtBots)
    {
        if (victim == null || aliveCtBots == null || aliveCtBots.Count == 0) return;

        var deathSite = MapSiteResolver.Resolve(deathSector, _mapProfileManager).Site;
        bool diedInA = deathSite == ResolvedSite.A;
        bool diedInB = deathSite == ResolvedSite.B;

        if (!diedInA && !diedInB)
        {
            // Se morreu no Meio/Janela/Conector: seleciona doador apenas de site (A ou B) com >= 2 defensores vivos (CT-D5)
            var donorCandidates = new List<(int Slot, string AssignedSite, bool HoldSiteLocked, bool IsAnchorRole)>();
            foreach (var b in aliveCtBots)
            {
                if (b == null || !b.IsValid || !b.PawnIsAlive) continue;
                string site = IsBotAssignedToSector(b, plan, "A") ? "A" : (IsBotAssignedToSector(b, plan, "B") ? "B" : "Mid");
                bool locked = plan.TryGetOrderForBot(b.Slot, _roleManager.GetBotRole(b), out var ord) && ord.HoldSiteLocked;
                bool isAnchor = _roleManager.GetBotRole(b) == BotRole.Anchor;
                donorCandidates.Add((b.Slot, site, locked, isAnchor));
            }
            int donorSlot = SelectMidCoverDonorSlot(donorCandidates);
            var supportBot = donorSlot >= 0
                ? aliveCtBots.FirstOrDefault(b => b != null && b.IsValid && b.PawnIsAlive && b.Slot == donorSlot)
                : null;

            if (supportBot != null && _locomotionDriver.IsCtV4ControlledSlot?.Invoke(supportBot.Slot) != true)
            {
                var safeMidSpot = _mapProfileManager.GetSpotById("ct_a_jungle_support")
                               ?? _mapProfileManager.GetSpotById("ct_mid_connector")
                               ?? _mapProfileManager.GetSpotById("ct_mid_connector_headshot")
                               ?? _mapProfileManager.GetSpotsForSector("Mid", "CT").FirstOrDefault();
                if (safeMidSpot != null)
                {
                    UpdateBotOrderSpot(supportBot, plan, "Mid Connector", safeMidSpot, EngagementStance.PASSIVE_HOLD, "Cobrindo baixa no Meio a partir da Jungle/Conector");
                    _locomotionDriver.NavigateToSpot(supportBot, safeMidSpot, hurry: true, EngagementStance.PASSIVE_HOLD);
                }
            }
            return;
        }

        string attackedSite = diedInA ? "A" : "B";
        string otherSite = diedInA ? "B" : "A";

        var survivorsInAttackedSite = aliveCtBots
            .Where(b => b != null && b.IsValid && b.PawnIsAlive && IsBotAssignedToSector(b, plan, attackedSite))
            .ToList();

        var midDefenders = aliveCtBots
            .Where(b => b != null && b.IsValid && b.PawnIsAlive && IsBotAssignedToSector(b, plan, "Mid"))
            .ToList();

        var otherSiteDefenders = aliveCtBots
            .Where(b => b != null && b.IsValid && b.PawnIsAlive && IsBotAssignedToSector(b, plan, otherSite))
            .ToList();

        if (survivorsInAttackedSite.Count >= 1)
        {
            // CASO 1: Caiu 1 defensor no Bomb, mas ainda resta 1 vivo segurando o site!
            var loneSurvivor = survivorsInAttackedSite[0];
            TacticalSpot? survivalSpot = diedInA
                ? (_mapProfileManager.GetSpotById("ct_a_ticket") ?? _mapProfileManager.GetSpotById("ct_a_ticket_passive") ?? ResolveReinforceSpotForSite(_mapProfileManager, "A"))
                : (_mapProfileManager.GetSpotById("ct_b_bench") ?? _mapProfileManager.GetSpotById("ct_b_bench_deep") ?? ResolveReinforceSpotForSite(_mapProfileManager, "B"));

            if (survivalSpot != null && _locomotionDriver.IsCtV4ControlledSlot?.Invoke(loneSurvivor.Slot) != true)
            {
                UpdateBotOrderSpot(loneSurvivor, plan, $"Bombsite {attackedSite}", survivalSpot, EngagementStance.PASSIVE_HOLD, $"Sobrevivente único no Bomb {attackedSite} recuado em ângulo seguro aguardando reforço");
                _locomotionDriver.NavigateToSpot(loneSurvivor, survivalSpot, hurry: true, EngagementStance.PASSIVE_HOLD);
            }

            // O bot do Meio entra para recompor 2 jogadores no Bomb atacado
            var rotatorFromMid = midDefenders.FirstOrDefault();
            if (rotatorFromMid != null && _locomotionDriver.IsCtV4ControlledSlot?.Invoke(rotatorFromMid.Slot) != true)
            {
                TacticalSpot? reinforceSpot = diedInA
                    ? (_mapProfileManager.GetSpotById("ct_a_stairs") ?? _mapProfileManager.GetSpotById("ct_a_jungle_support") ?? ResolveReinforceSpotForSite(_mapProfileManager, "A"))
                    : (_mapProfileManager.GetSpotById("ct_b_short_cat") ?? _mapProfileManager.GetSpotById("ct_b_market_door") ?? ResolveReinforceSpotForSite(_mapProfileManager, "B"));

                if (reinforceSpot != null)
                {
                    UpdateBotOrderSpot(rotatorFromMid, plan, $"Bombsite {attackedSite}", reinforceSpot, EngagementStance.PASSIVE_HOLD, $"Rotação imediata do Meio para recompor dupla no Bomb {attackedSite}");
                    _locomotionDriver.NavigateToSpot(rotatorFromMid, reinforceSpot, hurry: true, EngagementStance.PASSIVE_HOLD);
                }
            }

            // Se houver 2 bots no outro Bomb, 1 deles puxa para o Meio/Conector (Efeito Dominó) preservando o Âncora fixo!
            if (otherSiteDefenders.Count >= 2)
            {
                var oppList = otherSiteDefenders
                    .Select(b =>
                    {
                        bool locked = plan.TryGetOrderForBot(b.Slot, _roleManager.GetBotRole(b), out var ord) && ord.HoldSiteLocked;
                        bool isAnchor = _roleManager.GetBotRole(b) == BotRole.Anchor;
                        return (b.Slot, locked, isAnchor);
                    })
                    .ToList();
                int rotSlot = SelectDominoRotatorSlot(oppList);
                var flexRotator = rotSlot >= 0 ? otherSiteDefenders.FirstOrDefault(b => b.Slot == rotSlot) : null;
                var trueAnchor = flexRotator != null ? otherSiteDefenders.FirstOrDefault(b => b.Slot != flexRotator.Slot) : otherSiteDefenders[0];

                var midCoverSpot = diedInA
                    ? (_mapProfileManager.GetSpotById("ct_a_jungle_support") ?? _mapProfileManager.GetSpotById("ct_mid_connector") ?? _mapProfileManager.GetSpotsForSector("Mid", "CT").FirstOrDefault())
                    : (_mapProfileManager.GetSpotById("ct_b_short_cat") ?? _mapProfileManager.GetSpotById("ct_mid_window") ?? _mapProfileManager.GetSpotsForSector("Mid", "CT").FirstOrDefault());

                if (flexRotator != null && midCoverSpot != null && _locomotionDriver.IsCtV4ControlledSlot?.Invoke(flexRotator.Slot) != true)
                {
                    UpdateBotOrderSpot(flexRotator, plan, "Mid", midCoverSpot, EngagementStance.PASSIVE_HOLD, $"Puxando do Bomb {otherSite} para cobrir Meio/Rotação rumo ao Bomb {attackedSite}");
                    _locomotionDriver.NavigateToSpot(flexRotator, midCoverSpot, hurry: true, EngagementStance.PASSIVE_HOLD);
                }

                if (trueAnchor != null && plan.TryGetOrderForBot(trueAnchor.Slot, _roleManager.GetBotRole(trueAnchor), out var anchorOrd))
                {
                    anchorOrd.HoldSiteLocked = true;
                }
            }

            MatchTelemetryLogger.SafePrintToConsole(
                $"[CT Defesa] {loneSurvivor.PlayerName}: Caiu um aqui no Bomb {attackedSite}! Recuei pro pixel seguro ({survivalSpot?.Name ?? attackedSite}), Meio encosta pra dobrar comigo!");
        }
        else
        {
            // CASO 2: Morreram TODOS os defensores do Bomb atacado (0 vivos no site)!
            // CT-D5: Sem C4 plantada, preserva 1 âncora vivo no site oposto contra fake; os demais reagrupam na contenção!
            CCSPlayerController? keptOppositeAnchor = null;
            if (ShouldKeepOppositeAnchorOnSiteCollapse(isBombPlanted: false, aliveCtBots.Count, otherSiteDefenders.Count))
            {
                keptOppositeAnchor = otherSiteDefenders.FirstOrDefault(b => plan.TryGetOrderForBot(b.Slot, _roleManager.GetBotRole(b), out var o) && o.HoldSiteLocked)
                                  ?? otherSiteDefenders.FirstOrDefault(b => _roleManager.GetBotRole(b) == BotRole.Anchor)
                                  ?? otherSiteDefenders[0];
                if (keptOppositeAnchor != null && plan.TryGetOrderForBot(keptOppositeAnchor.Slot, _roleManager.GetBotRole(keptOppositeAnchor), out var keepOrd))
                {
                    keepOrd.HoldSiteLocked = true;
                }
            }

            string[] stagingSpotIds = diedInA
                ? new[] { "ct_a_jungle_support", "ct_a_ct_spawn", "ct_mid_connector" }
                : new[] { "ct_b_market_window", "ct_b_market_door", "ct_b_short_cat" };

            int idx = 0;
            foreach (var bot in aliveCtBots.Where(b => b != null && b.IsValid && b.PawnIsAlive))
            {
                if (keptOppositeAnchor != null && bot.Slot == keptOppositeAnchor.Slot) continue;
                if (_locomotionDriver.IsCtV4ControlledSlot?.Invoke(bot.Slot) == true) continue;
                string spotId = stagingSpotIds[idx % stagingSpotIds.Length];
                var stagingSpot = _mapProfileManager.GetSpotById(spotId)
                               ?? ResolveReinforceSpotForSite(_mapProfileManager, attackedSite);
                if (stagingSpot != null)
                {
                    UpdateBotOrderSpot(bot, plan, $"Bombsite {attackedSite}", stagingSpot, EngagementStance.PASSIVE_HOLD, $"Reagrupando na contenção do Bomb {attackedSite} para Retake coordenado");
                    _locomotionDriver.NavigateToSpot(bot, stagingSpot, hurry: true, EngagementStance.PASSIVE_HOLD);
                }
                idx++;
            }

            var speaker = aliveCtBots.FirstOrDefault()?.PlayerName ?? "CT";
            MatchTelemetryLogger.SafePrintToConsole(
                $"[CT Defesa] {speaker}: Perdemos os defensores do Bomb {attackedSite}! Reagrupando na contenção para Retake.");
        }
    }

    private bool IsBotAssignedToSector(CCSPlayerController bot, TacticalPlan plan, string sectorKeyword)
    {
        var expected = MapSiteResolver.Resolve(sectorKeyword, _mapProfileManager).Site;
        if (expected == ResolvedSite.Unknown) return false;

        if (plan.CtFormationAssignments.TryGetValue(bot.Slot, out var assign))
        {
            return MapSiteResolver.Resolve(assign.AssignedSite, _mapProfileManager).Site == expected;
        }

        var role = _roleManager.GetBotRole(bot);
        if (plan.TryGetOrderForBot(bot.Slot, role, out var order))
        {
            return MapSiteResolver.Resolve(order.TargetArea, _mapProfileManager).Site == expected;
        }

        return false;
    }

    private void UpdateBotOrderSpot(
        CCSPlayerController bot,
        TacticalPlan plan,
        string newTargetArea,
        TacticalSpot newSpot,
        EngagementStance stance,
        string reason)
    {
        if (_locomotionDriver.IsCtV4ControlledSlot?.Invoke(bot.Slot) == true)
        {
            return;
        }
        if (_locomotionDriver.IsOpeningCanaryActiveSlot?.Invoke(bot.Slot) == true)
        {
            int rnd = _locomotionDriver.GetCurrentRoundId?.Invoke() ?? 1;
            if (_locomotionDriver.LeaseManager == null || !_locomotionDriver.LeaseManager.AllowCompetingWriter(rnd, bot.Slot, Server.TickCount, "CtDefenseController.UpdateBotOrderSpot", $"Spot:{newSpot.Id}"))
            {
                return;
            }
        }

        var role = _roleManager.GetBotRole(bot) ?? BotRole.Rotator;
        if (plan.TryGetOrderForBot(bot.Slot, role, out var order))
        {
            order.TargetArea = newTargetArea;
            order.StagingSpotId = newSpot.Id;
            order.ExecuteSpotId = newSpot.Id;
            order.Stance = stance;
            order.RoleAction = reason;
        }

        string slotKey = $"slot_{bot.Slot}";
        if (plan.BotOrders.TryGetValue(slotKey, out var slotOrd))
        {
            slotOrd.TargetArea = newTargetArea;
            slotOrd.StagingSpotId = newSpot.Id;
            slotOrd.ExecuteSpotId = newSpot.Id;
            slotOrd.Stance = stance;
            slotOrd.RoleAction = reason;
        }

        if (plan.CtFormationAssignments.TryGetValue(bot.Slot, out var assign))
        {
            var newSiteRes = MapSiteResolver.Resolve(newTargetArea, _mapProfileManager).Site;
            assign.AssignedSite = newSiteRes == ResolvedSite.A ? "A"
                : (newSiteRes == ResolvedSite.B ? "B" : "Mid");
            assign.InitialSpot = newSpot.Id;
            assign.ExecuteSpot = newSpot.Id;
        }
    }

    public void ReportBombConfirmed(string site, TacticalPlan plan, List<CCSPlayerController> ctBots)
    {
        _currentAlertLevel = AlertLevel.Level2_BombConfirmed;
        plan.CurrentAlertLevel = AlertLevel.Level2_BombConfirmed;

        MatchTelemetryLogger.SafePrintToConsole($"[CT Defesa] ALERTA NÍVEL 2: C4 CONFIRMADA NO BOMB {site.ToUpper()}! Rotação total para Retake.");

        string targetSector = MapSiteResolver.ResolveSiteCodeOnly(site) == ResolvedSite.A ? "Bombsite A" : "Bombsite B";
        var retakeSpots = _mapProfileManager.GetSpotsForSector(targetSector, "CT");

        int spotIdx = 0;
        foreach (var bot in ctBots)
        {
            if (!bot.IsValid || !bot.PawnIsAlive) continue;

            var role = _roleManager.GetBotRole(bot);
            if (role != null && plan.BotOrders.TryGetValue(RoleManager.GetOrderKey(role.Value), out var order))
            {
                order.HoldSiteLocked = false;
                order.Stance = EngagementStance.AGGRESSIVE_POKE;
            }
            if (plan.BotOrders.TryGetValue($"slot_{bot.Slot}", out var slotOrder))
            {
                slotOrder.HoldSiteLocked = false;
                slotOrder.Stance = EngagementStance.AGGRESSIVE_POKE;
            }

            if (retakeSpots.Count > 0)
            {
                var spot = retakeSpots[spotIdx % retakeSpots.Count];
                _locomotionDriver.NavigateToSpot(bot, spot, hurry: true, EngagementStance.AGGRESSIVE_POKE);
                spotIdx++;
            }
        }
    }

    /// <summary>
    /// A01: Fluxo unificado e validado de flash de suporte (funciona para CT e TR, humanos e bots).
    /// Substitui a chamada legada sem alvo em RequestHumanDuoFlash, exigindo alvo geométrico válido
    /// e aprovação preventiva da FlashSafetyPolicy (incluindo o jogador humano).
    /// </summary>
    public bool TryScheduleValidatedSupportFlash(
        CCSPlayerController requester,
        string sector,
        List<CCSPlayerController> teamBots,
        out string feedbackMessage)
    {
        feedbackMessage = string.Empty;
        if (requester == null || !requester.IsValid || !requester.PawnIsAlive || requester.PlayerPawn.Value?.AbsOrigin == null)
        {
            feedbackMessage = "Solicitante inválido.";
            return false;
        }
        if (teamBots == null || teamBots.Count == 0)
        {
            feedbackMessage = "Nenhum bot disponível no time.";
            return false;
        }

        var reqPos = requester.PlayerPawn.Value.AbsOrigin;
        var resolvedSite = MapSiteResolver.Resolve(sector, _mapProfileManager).Site;
        var cp = _mapProfileManager.FindChokepointByNameOrSynonym(sector)
                 ?? _mapProfileManager.FindChokepointAt(reqPos.X, reqPos.Y, reqPos.Z);
        if (cp == null)
        {
            feedbackMessage = $"Não há alvo geométrico confiável para flash em {sector.ToUpper()} agora; vou cobrir sua entrada.";
            UtilityAndClockCoordinator.PrintTeamChat(requester.Team, "CsBot", feedbackMessage);
            return false;
        }

        var candidates = teamBots
            .Where(b => b != null && b.IsValid && b.PawnIsAlive && b.Slot != requester.Slot &&
                        b.PlayerPawn.Value?.AbsOrigin != null &&
                        !_locomotionDriver.UtilityTaskCoordinator.IsSlotActive(b.Slot) &&
                        !_locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(b.Slot, out _))
            .Select(b =>
            {
                var p = b.PlayerPawn.Value!.AbsOrigin!;
                float d = (p - reqPos).Length();
                bool hasFlash = BotLocomotionDriver.HasUtilityDefIndexInInventory(b, 43);
                return new CsBotManager.Utility.FlashSupportCandidate(b.Slot, b.PlayerName, p.X, p.Y, p.Z, hasFlash, d);
            })
            .ToList();

        var chosen = CsBotManager.Utility.SupportFlashCoordinator.SelectEligibleThrower(candidates);
        if (chosen == null)
        {
            feedbackMessage = "Nenhum bot do seu time tem flashbang livre no inventário agora; vou cobrir sua entrada.";
            UtilityAndClockCoordinator.PrintTeamChat(requester.Team, "CsBot", feedbackMessage);
            return false;
        }

        var throwerBot = teamBots.FirstOrDefault(b => b != null && b.IsValid && b.PawnIsAlive && b.Slot == chosen.Slot);
        var throwerOrigin = throwerBot?.PlayerPawn.Value?.AbsOrigin;
        if (throwerBot == null || throwerOrigin == null)
        {
            feedbackMessage = "Lançador indisponível.";
            return false;
        }

        float dx = cp.X - throwerOrigin.X;
        float dy = cp.Y - throwerOrigin.Y;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        float estYaw = MathF.Atan2(dy, dx) * (180f / MathF.PI);
        float estPitch = -MathF.Atan2(Math.Clamp(dist2D * 0.40f, 160f, 650f) - 64f, MathF.Max(1f, dist2D)) * (180f / MathF.PI);

        var teammates = _locomotionDriver.UtilityTaskCoordinator.GetTeammatesFlashSnapshot?.Invoke(throwerBot.Slot, requester.Team)
                        ?? Array.Empty<FlashAllyStateSnapshot>();
        var safetyEval = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.Evaluate(
            throwerBot.Slot, requester.Team,
            hasValidGeometricTarget: true,
            throwerOrigin.X, throwerOrigin.Y, throwerOrigin.Z,
            estPitch, estYaw, "STAND", teammates,
            callerContext: "HumanDuoFlashRequest");

        if (!safetyEval.Approved)
        {
            feedbackMessage = $"Não consigo bangar com segurança em {sector.ToUpper()} ({safetyEval.ReasonCode}); vou cobrir sua entrada.";
            UtilityAndClockCoordinator.PrintTeamChat(requester.Team, throwerBot.PlayerName, feedbackMessage);
            return false;
        }

        var req = _locomotionDriver.SupportFlash.TryBeginSupportFlashWithTarget(
            _locomotionDriver.UtilityLifecycle,
            requester.Slot,
            requester.PlayerName,
            candidates,
            requester.Team,
            resolvedSite,
            sector,
            hasValidTarget: true,
            cp.X, cp.Y, cp.Z,
            friendlySafetyVerified: true,
            safetyEval.ReasonCode,
            Server.CurrentTime,
            out string rejectReason);

        if (req == null)
        {
            feedbackMessage = $"Não consegui agendar a flash em {sector.ToUpper()} ({rejectReason}); vou cobrir sua entrada.";
            UtilityAndClockCoordinator.PrintTeamChat(requester.Team, throwerBot.PlayerName, feedbackMessage);
            return false;
        }

        _locomotionDriver.ThrowUtility(throwerBot, 43, cp.X, cp.Y, cp.Z);
        feedbackMessage = $"Preparando POP-FLASH segura para {requester.PlayerName} ({sector.ToUpper()}) — aguarde detonação!";
        UtilityAndClockCoordinator.PrintTeamChat(requester.Team, throwerBot.PlayerName, feedbackMessage);
        return true;
    }

    public bool RequestHumanDuoFlash(CCSPlayerController human, string sector, List<CCSPlayerController> ctBots)
    {
        return TryScheduleValidatedSupportFlash(human, sector, ctBots, out _);
    }

    public void HandleWindowSmokeDetonation(List<CCSPlayerController> ctBots, TacticalPlan plan)
    {
        var windowBot = ctBots.FirstOrDefault(b =>
        {
            if (!b.PawnIsAlive) return false;
            var role = _roleManager.GetBotRole(b);
            if (role == null) return false;
            return plan.BotOrders.TryGetValue(RoleManager.GetOrderKey(role.Value), out var o) &&
                   o.TargetArea.Contains("Mid", StringComparison.OrdinalIgnoreCase);
        });

        if (windowBot == null || !windowBot.PawnIsAlive) return;

        int roll = _random.Next(100);
        if (roll < 35 && BotLocomotionDriver.HasUtilityDefIndexInInventory(windowBot, 44))
        {
            // 35%: Arremessa HE somente se possuir HE real e alvo geométrico do Meio
            var midCp = _mapProfileManager.FindChokepointByNameOrSynonym("janela") ??
                        _mapProfileManager.FindChokepointByNameOrSynonym("meio");
            if (midCp != null && !_locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(windowBot.Slot, out _))
            {
                _locomotionDriver.ThrowUtility(windowBot, 44, midCp.X, midCp.Y, midCp.Z); // 44 = HE
                return;
            }
        }
        {
            // 65%: Recuo inteligente via NavMesh para conector ou jungle (C-01C)
            var safeSpot = _mapProfileManager.GetSpotById("ct_mid_connector_headshot") ??
                           _mapProfileManager.GetSpotById("ct_jungle_safe");

            if (safeSpot != null && _locomotionDriver.IsCtV4ControlledSlot?.Invoke(windowBot.Slot) != true)
            {
                _locomotionDriver.NavigateToSpot(windowBot, safeSpot, hurry: true, EngagementStance.PASSIVE_HOLD);
                MatchTelemetryLogger.SafePrintToConsole($"[CT Defesa] {windowBot.PlayerName}: Smoke caiu na Janela! Recuou para Conector.");
            }
        }
    }

    public bool RequestBotSupportFlash(CCSPlayerController requester, string targetSector, List<CCSPlayerController> ctBots)
    {
        if (!requester.IsValid || !requester.PawnIsAlive || requester.PlayerPawn.Value == null || requester.PlayerPawn.Value.AbsOrigin == null) return false;

        var targetCp = _mapProfileManager.FindChokepointByNameOrSynonym(targetSector);
        if (targetCp == null) return false;

        var reqOrigin = requester.PlayerPawn.Value.AbsOrigin;
        var candidates = ctBots
            .Where(b => b != null && b.IsValid && b.PawnIsAlive && b.Slot != requester.Slot &&
                        b.PlayerPawn.Value?.AbsOrigin != null &&
                        !_locomotionDriver.UtilityTaskCoordinator.IsSlotActive(b.Slot) &&
                        !_locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(b.Slot, out _))
            .Select(b =>
            {
                var p = b.PlayerPawn.Value!.AbsOrigin!;
                float dist = (p - reqOrigin).Length();
                return new FlashSupportCandidate(b.Slot, b.PlayerName, p.X, p.Y, p.Z, BotLocomotionDriver.HasUtilityDefIndexInInventory(b, 43), dist);
            })
            .ToList();

        var chosen = SupportFlashCoordinator.SelectEligibleThrower(candidates);
        if (chosen == null) return false;

        float now = Server.CurrentTime;
        bool isSupporterSectorSafe = (now - _lastPressureTimeA > 5.0f) && (now - _lastPressureTimeB > 5.0f);
        if (!isSupporterSectorSafe) return false;

        var supporter = ctBots.FirstOrDefault(b => b.Slot == chosen.Slot && b.PawnIsAlive);
        if (supporter == null) return false;

        float dx = targetCp.X - chosen.X;
        float dy = targetCp.Y - chosen.Y;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        float estYaw = MathF.Atan2(dy, dx) * (180f / MathF.PI);
        float estPitch = -MathF.Atan2(Math.Clamp(dist2D * 0.40f, 160f, 650f) - 64f, MathF.Max(1f, dist2D)) * (180f / MathF.PI);

        var teammates = _locomotionDriver.UtilityTaskCoordinator.GetTeammatesFlashSnapshot?.Invoke(supporter.Slot, CsTeam.CounterTerrorist)
                        ?? Array.Empty<FlashAllyStateSnapshot>();
        var safetyEval = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.Evaluate(
            supporter.Slot, CsTeam.CounterTerrorist,
            hasValidGeometricTarget: true,
            chosen.X, chosen.Y, chosen.Z,
            estPitch, estYaw, "STAND", teammates);
        if (!safetyEval.Approved) return false;

        var req = _locomotionDriver.SupportFlash.TryBeginSupportFlashWithTarget(
            _locomotionDriver.UtilityLifecycle,
            requester.Slot,
            requester.PlayerName,
            candidates,
            CsTeam.CounterTerrorist,
            MapSiteResolver.ResolveSiteCodeOnly(targetCp.AssociatedBomb),
            targetSector,
            hasValidTarget: true,
            targetCp.X, targetCp.Y, targetCp.Z,
            friendlySafetyVerified: true,
            safetyEval.ReasonCode,
            now,
            out _);
        if (req == null) return false;

        // Chat tático "FLASH NO AR!" ocorre apenas após confirmação de EventGrenadeThrown.
        _locomotionDriver.ThrowUtility(supporter, 43, targetCp.X, targetCp.Y, targetCp.Z);
        return true;
    }
}
