using System.Collections.Concurrent;
using System.Text.Json;
using BotControllerApi;
using CsBotManager.Serialization;

namespace CsBotManager.Combat;

public enum DuelWeaponClass
{
    Rifle = 1,
    Smg = 2,
    Sniper = 3,
    Pistol = 4,
    Other = 5
}

public enum DuelOutcome
{
    Active = 0,
    Win = 1,
    Loss = 2,
    Disengage = 3,
    DisengageThirdParty = 4
}

public enum CounterStrafeOutcome
{
    NoShot = 0,
    AlreadyStable = 1,
    BrakedBeforeShot = 2,
    ShotWhileMoving = 3,
    InterruptedByObjective = 4,
    ReacceleratedBeforeShot = 5,
    NonFirearmEvent = 6,
    SpeedUnavailable = 7
}

public enum CombatActorPopulation
{
    UnknownActor = 0,
    ControlledBot = 1,
    NativeBot = 2,
    HumanPlayer = 3
}

public enum DamageSourceCategory
{
    Unknown = 0,
    Firearm = 1,
    HeGrenade = 2,
    MolotovOrIncendiary = 3,
    Knife = 4,
    WorldOrOther = 5
}

public enum DamageAttributionStatus
{
    AttributedToShot = 0,
    UnattributedNoRecentShot = 1,
    AmbiguousMultipleShots = 2,
    NonFirearmSource = 3,
    FriendlyFireExcluded = 4
}

public enum KillClassificationType
{
    FirearmHeadshot = 0,
    FirearmBody = 1,
    NonFirearm = 2,
    UnknownWeapon = 3,
    FriendlyFireExcluded = 4
}

public sealed record SampleStorageMetadata(
    long TotalEvents,
    int StoredSamples,
    long DroppedSamples,
    string SamplingPolicy);

public sealed record CombatDamageEventRecord(
    long EventId,
    int AttackerSlot,
    int VictimSlot,
    CombatActorPopulation AttackerPopulation,
    CombatActorPopulation VictimPopulation,
    string Weapon,
    float? Distance,
    int? ContactTick,
    int? ShotTick,
    int DamageTick,
    float ServerTime,
    int Damage,
    int Hitgroup,
    DamageSourceCategory DamageSource,
    DamageAttributionStatus AttributionStatus,
    long? MatchedShotEventId,
    bool IsCollateralVictim);

public sealed record CombatKillEventRecord(
    long EventId,
    int KillerSlot,
    int VictimSlot,
    CombatActorPopulation KillerPopulation,
    CombatActorPopulation VictimPopulation,
    string Weapon,
    float? Distance,
    int KillTick,
    float ServerTime,
    bool IsHeadshot,
    DamageSourceCategory DamageSource,
    KillClassificationType KillType);

public sealed record FiredShotRecord(
    long ShotEventId,
    int AttackerSlot,
    CombatActorPopulation ActorPopulation,
    int LifeId,
    string WeaponName,
    bool IsFirearm,
    int ShotSequence,
    int Tick,
    float ServerTime,
    float Speed2D,
    float? AimErrorAtShotDeg,
    bool ExternalLookAtActive,
    long? EncounterId,
    int? TargetEnemySlot);

public sealed record PreAimSample(
    float AimErrorBeforeContactDeg,
    float HorizontalErrorDeg,
    float HeightErrorDeg,
    float AngularVelocityDegPerSec,
    float AngularAccelDegPerSec2);

public sealed record DuelWeaponBehaviorProfile(
    DuelWeaponClass WeaponClass,
    float MaxSafeShotSpeedUnitsPerSec,
    int RecommendedBurstMs,
    bool AllowCloseRunAndGun);

public sealed record DuelEncounterRecord
{
    public long EncounterId { get; init; }
    public int BotSlot { get; init; }
    public string BotName { get; init; } = string.Empty;
    public int LifeId { get; init; }
    public bool BotControlledByCsBot { get; init; } = true;
    public CombatActorPopulation ActorPopulation { get; init; } = CombatActorPopulation.ControlledBot;
    public int EnemySlot { get; init; }
    public string WeaponName { get; init; } = string.Empty;
    public DuelWeaponClass WeaponClass { get; init; }
    public float MaxSafeShotSpeed { get; init; }
    public float StartedAt { get; init; }
    public int ContactTick { get; init; }
    public float LastSeenAt { get; set; }
    public float InitialDistanceUnits { get; init; }
    public float InitialAngularErrorDeg { get; init; }
    public int? PreContactSampleTick { get; init; }
    public float? SampleAgeMs { get; init; }
    public string PreContactSampleStatus { get; init; } = "MISSING";
    public string Stance { get; init; } = "Unknown";
    public float? AimErrorBeforeContactDeg { get; init; }
    public float? AimHorizontalErrorBeforeContactDeg { get; init; }
    public float? AimHeightErrorBeforeContactDeg { get; init; }
    public bool PreAlignedAtTick0 { get; init; }
    public float? AcquiredAt { get; set; }
    public float? FirstShotAt { get; set; }
    public int? FirstShotTick { get; set; }
    public float? FirstShotSpeedUnitsPerSec { get; set; }
    public string WeaponAtFirstShot { get; set; } = string.Empty;
    public float? FirstShotMaxSafeSpeed { get; set; }
    public bool WeaponSwitchedBeforeFirstShot { get; set; }
    public int NonFirearmEventCount { get; set; }
    public float? FirstHitAt { get; set; }
    public float BestAngularErrorDeg { get; set; } = 180f;
    public float LastAngularErrorDeg { get; set; } = 180f;
    public int Samples { get; set; }
    public int ShotCount { get; set; }
    public int FirearmShotCount { get; set; }
    public int MovingShotCount { get; set; }
    public int ExternalLookAtInterferenceShots { get; set; }
    public double ShotAngularErrorSumDeg { get; set; }
    public int ShotAngularErrorSamples { get; set; }
    public int HitCount { get; set; }
    public int UniqueShotsWithDamage { get; set; }
    public int MultipleVictimsSameShotCount { get; set; }
    public int HeadshotHits { get; set; }
    public int TotalDamageDealt { get; set; }
    public bool CounterStrafeBraked { get; set; }
    public float SpeedAtContactUnitsPerSec { get; init; }
    public float LowestSpeedBeforeShotUnitsPerSec { get; set; }
    public bool BrakeRequested { get; set; }
    public string BrakeWinningIntentSource { get; set; } = string.Empty;
    public float? FirstSafeSpeedAt { get; set; }
    public bool ReturnToCoverTriggered { get; set; }
    public CounterStrafeOutcome StrafeOutcome { get; set; } = CounterStrafeOutcome.NoShot;
    public bool WasMultiEnemyCrossfire { get; set; }
    public int BotProfileDifficulty { get; set; } = -1;
    public float BotProfileReactionTime { get; set; } = -1f;
    public float BotProfileSkill { get; set; } = -1f;
    public DuelOutcome Outcome { get; set; } = DuelOutcome.Active;
    public float EndedAt { get; set; }

    // Aliases semânticos M1 / M4
    public float ContactSpeed => SpeedAtContactUnitsPerSec;
    public string WinningBrakeIntent => BrakeWinningIntentSource;
    public float LowestSpeedBeforeShot => LowestSpeedBeforeShotUnitsPerSec;
    public float? SpeedAtFirstShot => FirstShotSpeedUnitsPerSec;
    public float? AimYawError => AimHorizontalErrorBeforeContactDeg;
    public float? AimPitchError => AimHeightErrorBeforeContactDeg;
    public float MovementSpeed => SpeedAtContactUnitsPerSec;
}

public sealed record PreAimCandidate(
    string Id,
    string Sector,
    float X,
    float Y,
    float Z,
    float? NavPathDistanceUnits = null,
    bool? HasClearLineOfSight = null);

public sealed record TeammateCoverageSample(
    int Slot,
    float X,
    float Y,
    float Z,
    float EyeYawDeg,
    string? CoveredSector = null);

public sealed record LegitimateIntelHint(
    string Sector,
    float X,
    float Y,
    float Z,
    float AgeSeconds,
    float Confidence);

public sealed record PreAimSelectionState(
    string? SelectedCandidateId,
    float SelectedAtTime,
    float SelectedScore,
    float LastSelectedYawDeg);

public sealed record PreAimSelectionResult(
    PreAimCandidate? Selected,
    string Reason,
    float Score,
    bool KeptPreviousByHysteresis,
    bool WasAimReversal,
    PreAimSelectionState? NextState);

public sealed record PendingSniperRetreatState(
    int LifeId,
    string WeaponName,
    float ShotAt,
    int ShotTick,
    float ExpiresAt,
    bool Consumed,
    float? ShotOriginX,
    float? ShotOriginY,
    bool LosBrokenRecorded);

public sealed record SniperRetreatEvaluation(
    bool ShouldRetreat,
    bool ShouldInvalidate,
    string Reason,
    int ShotTick,
    float ElapsedSinceShotSeconds);

/// <summary>
/// Planejador puro de pré-mira contextual (M02 / V3-M2):
/// seleciona ponto estático de ameaça, aplica offset de altura do piso de destino uma única vez
/// e limita velocidade/aceleração angular sem nunca ler posições de inimigos ocultos.
/// </summary>
public static class ContextualPreAimPlanner
{
    public const float DefaultMaxYawSpeedDegPerSec = 260.0f;
    public const float DefaultMaxPitchSpeedDegPerSec = 140.0f;
    public const float DefaultMaxAngularAccelDegPerSec2 = 1200.0f;

    /// <summary>Altura da cabeça em pé no CS2 (consistente com GroundOrigin.ToEnemyAimPoint).</summary>
    public const float DefaultStandingHeadOffset = 62.0f;
    /// <summary>Altura da cabeça agachada no CS2 (consistente com GroundOrigin.ToEnemyAimPoint).</summary>
    public const float DefaultCrouchedHeadOffset = 42.0f;
    /// <summary>Distância horizontal mínima ao projetar mira no horizonte para manter crosshair nivelada.</summary>
    public const float DefaultHorizonLookProjectionUnits = 320.0f;

    public static (float YawDeg, float PitchDeg, float AppliedSpeedDegPerSec, float AppliedAccelDegPerSec2) ApplyAngularSlewLimit(
        float currentYawDeg,
        float currentPitchDeg,
        float desiredYawDeg,
        float desiredPitchDeg,
        float previousYawSpeedDegPerSec,
        float dtSeconds,
        float maxYawSpeedDegPerSec = DefaultMaxYawSpeedDegPerSec,
        float maxPitchSpeedDegPerSec = DefaultMaxPitchSpeedDegPerSec,
        float maxAccelDegPerSec2 = DefaultMaxAngularAccelDegPerSec2)
    {
        float dt = Math.Clamp(dtSeconds, 0.001f, 0.25f);
        float dYaw = ProDuelAndPreAimController.NormalizeAngle180Static(desiredYawDeg - currentYawDeg);
        float dPitch = Math.Clamp(desiredPitchDeg, -89f, 89f) - Math.Clamp(currentPitchDeg, -89f, 89f);

        float targetYawSpeed = Math.Clamp(dYaw / dt, -maxYawSpeedDegPerSec, maxYawSpeedDegPerSec);
        float maxDeltaSpeed = maxAccelDegPerSec2 * dt;
        float limitedYawSpeed = Math.Clamp(targetYawSpeed, previousYawSpeedDegPerSec - maxDeltaSpeed, previousYawSpeedDegPerSec + maxDeltaSpeed);
        float stepYaw = limitedYawSpeed * dt;
        if (MathF.Abs(stepYaw) > MathF.Abs(dYaw))
        {
            stepYaw = dYaw;
            limitedYawSpeed = dYaw / dt;
        }

        float maxStepPitch = maxPitchSpeedDegPerSec * dt;
        float stepPitch = Math.Clamp(dPitch, -maxStepPitch, maxStepPitch);

        float nextYaw = ProDuelAndPreAimController.NormalizeAngle180Static(currentYawDeg + stepYaw);
        float nextPitch = Math.Clamp(currentPitchDeg + stepPitch, -89f, 89f);
        float accel = (limitedYawSpeed - previousYawSpeedDegPerSec) / dt;
        return (nextYaw, nextPitch, limitedYawSpeed, accel);
    }

    public static (float LookX, float LookY, float LookZ)? ComputeFloorAnchoredThreatAim(
        float eyeX, float eyeY, float eyeZ,
        float floorTargetX, float floorTargetY, float floorTargetZ,
        bool isAlreadyResolvedWorldAimPoint,
        bool targetExpectedCrouched = false)
    {
        float dx = floorTargetX - eyeX;
        float dy = floorTargetY - eyeY;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        if (dist2D < 24.0f) return null;

        float aimZ = isAlreadyResolvedWorldAimPoint
            ? floorTargetZ
            : floorTargetZ + (targetExpectedCrouched ? DefaultCrouchedHeadOffset : DefaultStandingHeadOffset);
        float dz = aimZ - eyeZ;
        float maxDz = MathF.Tan(25f * MathF.PI / 180f) * dist2D;
        aimZ = eyeZ + Math.Clamp(dz, -maxDz, maxDz);
        return (floorTargetX, floorTargetY, aimZ);
    }

    /// <summary>
    /// Calcula ponto de pré-mira na altura da cabeça ao andar (zero uso de inimigo oculto).
    /// Respeita o desnível real do piso à frente (subidas/descidas/rampas) e projeta o alvo
    /// no horizonte quando o portal está muito próximo em terreno plano para evitar inclinar para baixo.
    /// </summary>
    public static (float LookX, float LookY, float LookZ)? ComputeWalkHeadHeightLookPoint(
        float observerFloorX, float observerFloorY, float observerFloorZ,
        float targetX, float targetY, float targetFloorZ,
        bool observerDucked = false,
        float maxPitchDeg = 22.0f)
    {
        float dx = targetX - observerFloorX;
        float dy = targetY - observerFloorY;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        if (dist2D < 12.0f || float.IsNaN(dist2D)) return null;

        float eyeZ = observerFloorZ + (observerDucked ? 46.0f : 64.0f);
        float floorDelta = targetFloorZ - observerFloorZ;
        float lookX = targetX;
        float lookY = targetY;
        float effectiveDist2D = dist2D;

        // Em terreno praticamente plano com portal muito próximo, projeta para frente mantendo pitch ~0° na altura da cabeça.
        if (dist2D < 180.0f && MathF.Abs(floorDelta) <= 18.0f)
        {
            float inv = 1.0f / dist2D;
            lookX = observerFloorX + dx * inv * DefaultHorizonLookProjectionUnits;
            lookY = observerFloorY + dy * inv * DefaultHorizonLookProjectionUnits;
            effectiveDist2D = DefaultHorizonLookProjectionUnits;
        }

        float headZ = targetFloorZ + DefaultStandingHeadOffset;
        float maxDz = MathF.Tan(maxPitchDeg * MathF.PI / 180.0f) * effectiveDist2D;
        float clampedAimZ = eyeZ + Math.Clamp(headZ - eyeZ, -maxDz, maxDz);
        return (lookX, lookY, clampedAimZ);
    }

    /// <summary>
    /// V3-M2: Seleciona contextualmente a melhor abertura/chokepoint para pré-mira em trânsito.
    /// Usa exclusivamente geometria conhecida, distância navegável (NavMesh), cobertura dos aliados
    /// e pistas auditivas/relatos legítimos — nunca posições de inimigos ocultos.
    /// </summary>
    public static PreAimSelectionResult SelectBestOpeningPreAimCandidate(
        float curX,
        float curY,
        float curZ,
        float goalX,
        float goalY,
        float currentYawDeg,
        IReadOnlyList<PreAimCandidate>? candidates,
        IReadOnlyList<TeammateCoverageSample>? teammates,
        IReadOnlyList<LegitimateIntelHint>? legitimateIntel,
        PreAimSelectionState? previousState,
        float now,
        float minHoldSeconds = 0.65f,
        float switchMarginScore = 18.0f,
        float teammateProximityUnits = 420.0f,
        float teammateOverlapConeDeg = 28.0f)
    {
        if (candidates == null || candidates.Count == 0)
        {
            return new PreAimSelectionResult(null, "NoCandidates", 0f, false, false, null);
        }

        float dxGoal = goalX - curX;
        float dyGoal = goalY - curY;
        float dist2DToGoal = MathF.Sqrt(dxGoal * dxGoal + dyGoal * dyGoal);

        var scored = new List<(PreAimCandidate Cand, float Score, float YawDeg, float DetourRatio, bool OccludedByNav, bool CoveredByAlly, bool BoostedByIntel)>();
        int anyInRange = 0;
        int explicitlyOccludedCount = 0;

        foreach (var cand in candidates)
        {
            if (cand == null) continue;
            float ddx = cand.X - curX;
            float ddy = cand.Y - curY;
            float d2D = MathF.Sqrt(ddx * ddx + ddy * ddy);
            if (d2D < 160f || d2D > 1150f) continue;

            float toGoalDot = 1.0f;
            if (dist2DToGoal > 80f)
            {
                toGoalDot = (ddx * dxGoal + ddy * dyGoal) / (d2D * dist2DToGoal);
                if (toGoalDot < 0.40f) continue;
            }
            anyInRange++;

            if (cand.HasClearLineOfSight == false)
            {
                explicitlyOccludedCount++;
                continue;
            }

            float score = 100f + (toGoalDot * 30f) - (d2D * 0.03f);
            float detourRatio = 1.0f;
            bool occludedByNav = false;

            if (cand.NavPathDistanceUnits.HasValue && cand.NavPathDistanceUnits.Value > 0f)
            {
                detourRatio = cand.NavPathDistanceUnits.Value / MathF.Max(1f, d2D);
                if (detourRatio > 1.50f)
                {
                    score -= MathF.Min(90f, (detourRatio - 1.35f) * 85f);
                    occludedByNav = detourRatio > 1.85f;
                }
            }

            bool coveredByAlly = false;
            if (teammates != null && teammates.Count > 0)
            {
                foreach (var ally in teammates)
                {
                    float adx = ally.X - curX;
                    float ady = ally.Y - curY;
                    float allyDist = MathF.Sqrt(adx * adx + ady * ady);
                    if (allyDist > teammateProximityUnits) continue;

                    bool sameSector = !string.IsNullOrEmpty(ally.CoveredSector) &&
                                      !string.IsNullOrEmpty(cand.Sector) &&
                                      string.Equals(ally.CoveredSector, cand.Sector, StringComparison.OrdinalIgnoreCase);

                    float cdx = cand.X - ally.X;
                    float cdy = cand.Y - ally.Y;
                    float yawFromAllyToCand = MathF.Atan2(cdy, cdx) * (180f / MathF.PI);
                    bool inAllyCone = MathF.Abs(ProDuelAndPreAimController.NormalizeAngle180Static(ally.EyeYawDeg - yawFromAllyToCand)) <= teammateOverlapConeDeg;

                    if (sameSector || inAllyCone)
                    {
                        coveredByAlly = true;
                        score -= 50f;
                        break;
                    }
                }
            }

            bool boostedByIntel = false;
            if (legitimateIntel != null && legitimateIntel.Count > 0)
            {
                float bestBonus = 0f;
                foreach (var hint in legitimateIntel)
                {
                    if (hint == null || hint.AgeSeconds < 0f || hint.AgeSeconds > 4.0f) continue;
                    bool sameSector = !string.IsNullOrEmpty(hint.Sector) &&
                                      !string.IsNullOrEmpty(cand.Sector) &&
                                      string.Equals(hint.Sector, cand.Sector, StringComparison.OrdinalIgnoreCase);
                    float hdx = hint.X - cand.X;
                    float hdy = hint.Y - cand.Y;
                    float hintDist2D = MathF.Sqrt(hdx * hdx + hdy * hdy);
                    if (sameSector || hintDist2D <= 450f)
                    {
                        float bonus = Math.Clamp(hint.Confidence, 0.2f, 1.0f) * (1f - (hint.AgeSeconds / 5.0f)) * 35f;
                        if (bonus > bestBonus) bestBonus = bonus;
                    }
                }
                if (bestBonus > 0f)
                {
                    score += bestBonus;
                    boostedByIntel = true;
                }
            }

            float candYaw = MathF.Atan2(ddy, ddx) * (180f / MathF.PI);
            scored.Add((cand, score, candYaw, detourRatio, occludedByNav, coveredByAlly, boostedByIntel));
        }

        if (scored.Count == 0)
        {
            string reason = (anyInRange > 0 && explicitlyOccludedCount == anyInRange)
                ? "AllCandidatesOccluded"
                : "NoEligibleCandidates";
            return new PreAimSelectionResult(null, reason, 0f, false, false, null);
        }

        var best = scored.OrderByDescending(x => x.Score).First();
        var chosen = best;
        bool keptPrev = false;
        string pickReason = best.BoostedByIntel
            ? "LegitimateIntelPriority"
            : best.CoveredByAlly
                ? "AllExposedCoveredFallback"
                : best.OccludedByNav
                    ? "NavDetourFallback"
                    : "BestExposedOpening";

        if (previousState != null && !string.IsNullOrEmpty(previousState.SelectedCandidateId))
        {
            var prevMatch = scored.FirstOrDefault(x => string.Equals(x.Cand.Id, previousState.SelectedCandidateId, StringComparison.Ordinal));
            if (prevMatch.Cand != null && !prevMatch.OccludedByNav)
            {
                bool withinHold = (now - previousState.SelectedAtTime) < minHoldSeconds;
                bool belowMargin = best.Score < (prevMatch.Score + switchMarginScore);
                if (!string.Equals(best.Cand.Id, prevMatch.Cand.Id, StringComparison.Ordinal) && (withinHold || belowMargin))
                {
                    chosen = prevMatch;
                    keptPrev = true;
                    pickReason = withinHold ? "KeptPreviousHoldWindow" : "KeptPreviousSwitchMargin";
                }
            }
        }

        bool wasReversal = false;
        if (!keptPrev && previousState != null && !string.IsNullOrEmpty(previousState.SelectedCandidateId) &&
            !string.Equals(previousState.SelectedCandidateId, chosen.Cand.Id, StringComparison.Ordinal))
        {
            float elapsedSinceSwitch = now - previousState.SelectedAtTime;
            float yawDelta = MathF.Abs(ProDuelAndPreAimController.NormalizeAngle180Static(chosen.YawDeg - previousState.LastSelectedYawDeg));
            if (elapsedSinceSwitch >= 0f && elapsedSinceSwitch < 0.50f && yawDelta >= 60f)
            {
                wasReversal = true;
            }
        }

        float selectedAt = keptPrev && previousState != null ? previousState.SelectedAtTime : now;
        var nextState = new PreAimSelectionState(chosen.Cand.Id, selectedAt, chosen.Score, chosen.YawDeg);
        return new PreAimSelectionResult(chosen.Cand, pickReason, chosen.Score, keptPrev, wasReversal, nextState);
    }
}

/// <summary>
/// Controlador de pré-mira geométrica, perfis de frenagem por arma e telemetria causal de duelos v3 (Item 06 / M01-M03).
/// Correlaciona WeaponFire -> PlayerHurt -> PlayerDeath por (attackerSlot, lifeId, weapon, tick, shotSequence),
/// separa tiros eficazes únicos de dano colateral/perfuração/não-arma, e registra counter-strafe causal antes do disparo.
/// </summary>
public sealed class ProDuelAndPreAimController
{
    public const float AcquisitionThresholdDeg = 3.5f;
    public const float StaleDisengageSeconds = 1.5f;
    public const float ActiveCrossfireWindowSeconds = 0.8f;
    public const int MaxShotCorrelationTicks = 4;
    public const float MaxShotCorrelationSeconds = 0.08f;
    public const float PreContactMaxAgeSeconds = 0.35f;
    public const int MaxStoredFinishedSamples = 256;
    public const int MaxStoredDamageEvents = 512;
    public const int MaxStoredKillEvents = 256;
    public const int MaxStoredVectorSamples = 4096;

    private sealed class PopulationAccumulator
    {
        public long FirearmShotsFired;
        public long UniqueShotsWithDamage;
        public long DamageEventsTotal;
        public long DamageEventsFirearm;
        public long DamageEventsNonFirearm;
        public long DamageEventsUnattributed;
        public long DamageEventsAmbiguous;
        public long DamageEventsFriendlyFireExcluded;
        public long MultipleVictimsSameShot;
        public long KillsTotal;
        public long KillsFirearm;
        public long KillsNonFirearm;
        public long KillsUnknownWeapon;
        public long KillsFriendlyFireExcluded;
        public long HeadshotKillsFirearm;
    }

    private sealed record PreContactSampleRecord(
        float Yaw,
        float Pitch,
        float Time,
        int Tick,
        float YawSpeed,
        string Stance,
        float MovementSpeed);

    private readonly object _gate = new();
    private readonly string _sessionId = Guid.NewGuid().ToString("N");
    private int _roundResetCount;
    private int _exportSequence;
    private long _seq;
    private long _shotSeq;
    private long _damageEventSeq;
    private long _killEventSeq;
    private readonly Dictionary<(int BotSlot, int EnemySlot), DuelEncounterRecord> _active = new();
    private readonly List<DuelEncounterRecord> _completed = new();
    private readonly ConcurrentDictionary<int, (int Difficulty, float ReactionTime, float Skill)> _cachedProfiles = new();
    private readonly Dictionary<int, int> _lifeIdBySlot = new();
    private readonly Dictionary<int, int> _shotCountBySlotLife = new();
    private readonly Dictionary<int, Queue<FiredShotRecord>> _recentShotsBySlot = new();
    private readonly Dictionary<long, HashSet<int>> _hitVictimsByShotEventId = new();
    private readonly HashSet<long> _uniqueDamageShotEventIds = new();
    private readonly Dictionary<int, PreContactSampleRecord> _lastPreContactAimBySlot = new();
    private readonly List<float> _observedAngularVelocities = new();
    private long _totalAngularVelocitySamples;
    private readonly List<float> _observedAngularAccels = new();
    private long _totalAngularAccelSamples;
    private readonly List<float> _aimBeforeContactErrors = new();
    private readonly List<float> _aimHorizBeforeContactErrors = new();
    private readonly List<float> _aimHeightBeforeContactErrors = new();
    private long _totalPreContactErrorSamples;
    private readonly List<CombatDamageEventRecord> _damageEventSamples = new();
    private long _totalDamageEventRecords;
    private readonly List<CombatKillEventRecord> _killEventSamples = new();
    private long _totalKillEventRecords;
    private readonly Dictionary<CombatActorPopulation, PopulationAccumulator> _popStats = new()
    {
        [CombatActorPopulation.ControlledBot] = new(),
        [CombatActorPopulation.NativeBot] = new(),
        [CombatActorPopulation.HumanPlayer] = new(),
        [CombatActorPopulation.UnknownActor] = new()
    };
    private int _flankOrUnseenKillsCount;
    private long _firearmShotsFired;
    private long _nonFirearmDamageEvents;
    private long _unattributedDamageEvents;
    private long _ambiguousDamageAssociations;
    private long _friendlyFireDamageEventsExcluded;
    private long _multipleVictimsSameShotEvents;
    private long _totalDamageEvents;
    private long _totalFirearmDamageEvents;
    private long _totalKills;
    private long _totalFirearmKills;
    private long _totalHeadshotKills;
    private long _totalNonFirearmKills;
    private long _totalUnknownWeaponKills;
    private long _friendlyFireKillsExcluded;
    private readonly Dictionary<int, PendingSniperRetreatState> _pendingSniperRetreatBySlot = new();
    private long _sniperShotsTotal;
    private long _sniperShotsEligibleWithCover;
    private long _sniperRetreatsTriggered;
    private long _sniperRetreatsLosBrokenObserved;
    private long _preAimSelectionsTotal;
    private long _preAimKeptByHysteresis;
    private long _preAimAimReversals;
    // F4: Acumuladores forenses de headshot, hitgroup, distância, postura, elevação, wallbang e viés de pitch vs cabeça.
    private readonly Dictionary<string, long> _hitgroupCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _firearmHitsByWeaponClass = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _firearmHeadHitsByWeaponClass = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _firearmStomachHitsByWeaponClass = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _killsByWeaponClass = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _hsKillsByWeaponClass = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _firearmHitsByDistance = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _firearmHeadHitsByDistance = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _killsByDistance = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _hsKillsByDistance = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _firearmHitsByStance = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _firearmHeadHitsByStance = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _firearmHitsByElevation = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _firearmHeadHitsByElevation = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _killsByReason = new(StringComparer.Ordinal);
    private readonly List<float> _signedPitchVsHeadSamples = new();
    private long _wallbangPenetratedKills;
    private long _firearmHeadDamageHits;
    private long _firearmStomachDamageHits;
    private long _firearmTotalHitsForensic;

    public static float ComputeSignedPitchErrorVsHeadDeg(
        float eyePitchDeg,
        float eyeX, float eyeY, float eyeZ,
        float enemyFloorX, float enemyFloorY, float enemyFloorZ,
        bool enemyDucked)
    {
        float headZ = enemyFloorZ + (enemyDucked
            ? ContextualPreAimPlanner.DefaultCrouchedHeadOffset
            : ContextualPreAimPlanner.DefaultStandingHeadOffset);
        float dx = enemyFloorX - eyeX;
        float dy = enemyFloorY - eyeY;
        float dz = headZ - eyeZ;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        if (dist2D < 1e-3f && MathF.Abs(dz) < 1e-3f) return 0f;
        // Em Source 2, pitch positivo = olhando para BAIXO; logo (eyePitchDeg - desiredHeadPitch) > 0 significa mirando ABAIXO da cabeça (ex.: estômago).
        float desiredHeadPitch = -MathF.Atan2(dz, MathF.Max(1e-3f, dist2D)) * 180f / MathF.PI;
        return NormalizeAngle180(eyePitchDeg - desiredHeadPitch);
    }

    public static string ClassifyDetailedWeaponCategory(string? weaponName)
    {
        string w = NormalizeWeaponName(weaponName);
        if (string.IsNullOrEmpty(w)) return "Other";
        if (w.Contains("hegrenade")) return "HeGrenade";
        if (w.Contains("molotov") || w.Contains("incgrenade") || w.Contains("inferno")) return "Molotov";
        if (w is "awp" or "ssg08" or "scar20" or "g3sg1") return "Sniper";
        if (w is "ak47" or "m4a1" or "m4a1_silencer" or "famas" or "galilar" or "aug" or "sg556") return "Rifle";
        if (w is "mp9" or "mac10" or "mp7" or "mp5sd" or "ump45" or "p90" or "bizon") return "SMG";
        if (w is "nova" or "xm1014" or "mag7" or "sawedoff" or "m249" or "negev") return "Shotgun";
        if (w is "glock" or "hkp2000" or "usp_silencer" or "p250" or "deagle" or "fiveseven" or "tec9" or "cz75a" or "revolver" or "elite") return "Pistol";
        return "Other";
    }

    public static string ClassifyDistanceBucket(float? dist)
    {
        if (!dist.HasValue || !float.IsFinite(dist.Value) || dist.Value < 0f) return "Unknown";
        if (dist.Value < 400f) return "Close_<400u";
        if (dist.Value <= 900f) return "Mid_400_900u";
        return "Long_>900u";
    }

    public static string ClassifyElevationDelta(float? dz)
    {
        if (!dz.HasValue || !float.IsFinite(dz.Value)) return "Unknown";
        if (dz.Value > 32f) return "TargetHigher";
        if (dz.Value < -32f) return "TargetLower";
        return "SameLevel";
    }

    public static string MapHitgroupName(int hitgroup) => hitgroup switch
    {
        0 => "Generic",
        1 => "Head",
        2 => "Chest",
        3 => "Stomach",
        4 => "LeftArm",
        5 => "RightArm",
        6 => "LeftLeg",
        7 => "RightLeg",
        _ => $"Other_{hitgroup}"
    };

    private static void IncDict(Dictionary<string, long> dict, string key) =>
        dict[key] = dict.GetValueOrDefault(key) + 1;

    public static float GetSniperCycleWindowSeconds(string? weaponName)
    {
        string w = NormalizeWeaponName(weaponName);
        if (w.Contains("awp")) return 1.45f;
        if (w.Contains("ssg08")) return 1.25f;
        if (w.Contains("scar20") || w.Contains("g3sg1")) return 0.55f;
        return 1.20f;
    }

    public static string ToCanonicalStrafeOutcomeLabel(CounterStrafeOutcome outcome) => outcome switch
    {
        CounterStrafeOutcome.AlreadyStable => "ALREADY_STABLE",
        CounterStrafeOutcome.BrakedBeforeShot => "BRAKED_BEFORE_SHOT",
        CounterStrafeOutcome.ReacceleratedBeforeShot => "REACCELERATED_BEFORE_SHOT",
        CounterStrafeOutcome.ShotWhileMoving => "SHOT_WHILE_MOVING",
        CounterStrafeOutcome.NoShot => "NO_SHOT",
        CounterStrafeOutcome.NonFirearmEvent => "NON_FIREARM_EVENT",
        CounterStrafeOutcome.SpeedUnavailable => "SPEED_UNAVAILABLE",
        CounterStrafeOutcome.InterruptedByObjective => "INTERRUPTED_BY_OBJECTIVE",
        _ => outcome.ToString().ToUpperInvariant()
    };

    public static DamageSourceCategory ClassifyDamageSource(string? designerName)
    {
        string w = NormalizeWeaponName(designerName);
        if (string.IsNullOrEmpty(w)) return DamageSourceCategory.Unknown;
        if (w.Contains("hegrenade")) return DamageSourceCategory.HeGrenade;
        if (w.Contains("molotov") || w.Contains("incgrenade") || w.Contains("inferno")) return DamageSourceCategory.MolotovOrIncendiary;
        if (w.Contains("knife") || w.Contains("bayonet")) return DamageSourceCategory.Knife;
        if (w is "world" or "worldspawn" or "c4" or "planted_c4" or "flashbang" or "smokegrenade" or "decoy" || w.Contains("grenade") || w.Contains("flash"))
            return DamageSourceCategory.WorldOrOther;
        return IsFirearmWeapon(w) ? DamageSourceCategory.Firearm : DamageSourceCategory.Unknown;
    }

    private static bool IsKnownNonFirearmWeapon(string norm)
    {
        if (string.IsNullOrEmpty(norm)) return false;
        return !IsFirearmWeapon(norm);
    }

    public static bool IsFirearmWeapon(string? designerName)
    {
        if (string.IsNullOrWhiteSpace(designerName)) return false;
        string w = NormalizeWeaponName(designerName);
        if (w is "hegrenade" or "molotov" or "incgrenade" or "inferno" or "flashbang" or "smokegrenade" or "decoy"
            or "knife" or "knife_t" or "bayonet" or "world" or "worldspawn" or "c4" or "planted_c4")
            return false;
        if (w.Contains("knife") || w.Contains("grenade") || w.Contains("inferno") || w.Contains("molotov") || w.Contains("flash"))
            return false;
        return w.Length >= 2;
    }

    public static string NormalizeWeaponName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string w = raw.Trim().ToLowerInvariant();
        if (w.StartsWith("weapon_", StringComparison.Ordinal)) w = w["weapon_".Length..];
        if (w == "m4a1_silencer_off") w = "m4a1_silencer";
        if (w == "usp_silencer_off") w = "usp_silencer";
        return w;
    }

    public static float NormalizeAngle180Static(float deg) => NormalizeAngle180(deg);

    public int NotifyPlayerSpawn(int slot)
    {
        lock (_gate)
        {
            int next = _lifeIdBySlot.GetValueOrDefault(slot) + 1;
            _lifeIdBySlot[slot] = next;
            _shotCountBySlotLife[slot] = 0;
            _recentShotsBySlot.Remove(slot);
            _lastPreContactAimBySlot.Remove(slot);
            _pendingSniperRetreatBySlot.Remove(slot);
            return next;
        }
    }

    public void RecordPreContactAimTick(
        int slot,
        float eyeYawDeg,
        float eyePitchDeg,
        float now,
        float maxAllowedYawSpeed = 260f,
        int tick = 0,
        string stance = "Transit",
        float movementSpeed = 0f)
    {
        lock (_gate)
        {
            if (_lastPreContactAimBySlot.TryGetValue(slot, out var prev))
            {
                float dt = now - prev.Time;
                if (dt >= 0.005f && dt <= 0.5f)
                {
                    float dYaw = MathF.Abs(NormalizeAngle180(eyeYawDeg - prev.Yaw));
                    float speed = dYaw / dt;
                    float accel = MathF.Abs(speed - prev.YawSpeed) / dt;
                    _totalAngularVelocitySamples++;
                    _totalAngularAccelSamples++;
                    if (_observedAngularVelocities.Count < MaxStoredVectorSamples) _observedAngularVelocities.Add(speed);
                    if (_observedAngularAccels.Count < MaxStoredVectorSamples) _observedAngularAccels.Add(accel);
                    _lastPreContactAimBySlot[slot] = new PreContactSampleRecord(eyeYawDeg, eyePitchDeg, now, tick, speed, stance, movementSpeed);
                    return;
                }
            }
            _lastPreContactAimBySlot[slot] = new PreContactSampleRecord(eyeYawDeg, eyePitchDeg, now, tick, 0f, stance, movementSpeed);
        }
    }

    public void RecordBrakeRequested(int botSlot, string winningIntentSource, float now)
    {
        lock (_gate)
        {
            foreach (var rec in _active.Values.Where(r => r.BotSlot == botSlot && (now - r.LastSeenAt) <= StaleDisengageSeconds))
            {
                rec.BrakeRequested = true;
                if (!string.IsNullOrEmpty(winningIntentSource) && string.IsNullOrEmpty(rec.BrakeWinningIntentSource))
                {
                    rec.BrakeWinningIntentSource = winningIntentSource;
                }
            }
        }
    }

    /// <summary>
    /// M1: Registra o vencedor REAL pós-arbitragem (não o pedido anterior à arbitragem).
    /// </summary>
    public void RecordWinningBrakeIntent(int botSlot, string winningIntentSource, float now)
    {
        if (string.IsNullOrWhiteSpace(winningIntentSource)) return;
        lock (_gate)
        {
            foreach (var rec in _active.Values.Where(r => r.BotSlot == botSlot && !r.FirstShotAt.HasValue && (now - r.LastSeenAt) <= StaleDisengageSeconds))
            {
                if (rec.BrakeRequested)
                {
                    rec.BrakeWinningIntentSource = winningIntentSource;
                }
            }
        }
    }

    public void RecordReturnToCoverTriggered(int botSlot, float now)
    {
        lock (_gate)
        {
            foreach (var rec in _active.Values.Where(r => r.BotSlot == botSlot && (now - r.LastSeenAt) <= StaleDisengageSeconds))
            {
                rec.ReturnToCoverTriggered = true;
            }
        }
    }

    public void InvalidatePendingSniperRetreat(int botSlot, string reason = "")
    {
        lock (_gate)
        {
            _pendingSniperRetreatBySlot.Remove(botSlot);
        }
    }

    public SniperRetreatEvaluation EvaluatePendingSniperRetreat(
        int botSlot,
        string? activeWeaponName,
        bool hasValidFallbackCover,
        bool isCriticalOrObjectiveLocked,
        float now)
    {
        lock (_gate)
        {
            if (!_pendingSniperRetreatBySlot.TryGetValue(botSlot, out var pending))
            {
                return new SniperRetreatEvaluation(false, false, "NoConfirmedSniperShot", 0, 0f);
            }

            float elapsed = MathF.Max(0f, now - pending.ShotAt);
            int curLife = _lifeIdBySlot.GetValueOrDefault(botSlot);
            if (pending.LifeId != curLife)
            {
                _pendingSniperRetreatBySlot.Remove(botSlot);
                return new SniperRetreatEvaluation(false, true, "LifeChanged", pending.ShotTick, elapsed);
            }
            if (now > pending.ExpiresAt)
            {
                _pendingSniperRetreatBySlot.Remove(botSlot);
                return new SniperRetreatEvaluation(false, true, "CycleExpired", pending.ShotTick, elapsed);
            }
            if (pending.Consumed)
            {
                return new SniperRetreatEvaluation(false, false, "AlreadyConsumed", pending.ShotTick, elapsed);
            }
            if (isCriticalOrObjectiveLocked)
            {
                _pendingSniperRetreatBySlot.Remove(botSlot);
                return new SniperRetreatEvaluation(false, true, "CriticalObjectivePriority", pending.ShotTick, elapsed);
            }
            if (ClassifyWeaponProfile(activeWeaponName).WeaponClass != DuelWeaponClass.Sniper)
            {
                _pendingSniperRetreatBySlot.Remove(botSlot);
                return new SniperRetreatEvaluation(false, true, "WeaponChanged", pending.ShotTick, elapsed);
            }
            if (!hasValidFallbackCover)
            {
                return new SniperRetreatEvaluation(false, false, "NoValidFallbackCover", pending.ShotTick, elapsed);
            }
            return new SniperRetreatEvaluation(true, false, "ConfirmedSniperShotWithValidCover", pending.ShotTick, elapsed);
        }
    }

    public bool ConsumePendingSniperRetreat(int botSlot, float now, float? originX = null, float? originY = null)
    {
        lock (_gate)
        {
            if (!_pendingSniperRetreatBySlot.TryGetValue(botSlot, out var pending) || pending.Consumed)
            {
                return false;
            }
            _pendingSniperRetreatBySlot[botSlot] = pending with
            {
                Consumed = true,
                ShotOriginX = originX,
                ShotOriginY = originY
            };
            _sniperShotsEligibleWithCover++;
            _sniperRetreatsTriggered++;
            foreach (var rec in _active.Values.Where(r => r.BotSlot == botSlot && (now - r.LastSeenAt) <= StaleDisengageSeconds))
            {
                rec.ReturnToCoverTriggered = true;
            }
            return true;
        }
    }

    public void RecordSniperRetreatLosObservation(
        int botSlot,
        bool enemyVisible,
        float curX,
        float curY,
        float now,
        float minCoverDisplacementUnits = 48f)
    {
        lock (_gate)
        {
            if (!_pendingSniperRetreatBySlot.TryGetValue(botSlot, out var pending)) return;
            if (!pending.Consumed || pending.LosBrokenRecorded) return;
            if (now > pending.ExpiresAt)
            {
                _pendingSniperRetreatBySlot.Remove(botSlot);
                return;
            }
            if (enemyVisible || !pending.ShotOriginX.HasValue || !pending.ShotOriginY.HasValue) return;
            float dx = curX - pending.ShotOriginX.Value;
            float dy = curY - pending.ShotOriginY.Value;
            float disp2D = MathF.Sqrt(dx * dx + dy * dy);
            if (disp2D >= minCoverDisplacementUnits)
            {
                _pendingSniperRetreatBySlot[botSlot] = pending with { LosBrokenRecorded = true };
                _sniperRetreatsLosBrokenObserved++;
            }
        }
    }

    public void RecordPreAimSelectionDecision(bool keptByHysteresis, bool wasReversal)
    {
        lock (_gate)
        {
            _preAimSelectionsTotal++;
            if (keptByHysteresis) _preAimKeptByHysteresis++;
            if (wasReversal) _preAimAimReversals++;
        }
    }

    public void RecordInterruptedByObjective(int botSlot, float now)
    {
        lock (_gate)
        {
            foreach (var rec in _active.Values.Where(r => r.BotSlot == botSlot && (now - r.LastSeenAt) <= StaleDisengageSeconds))
            {
                if (!rec.FirstShotAt.HasValue)
                {
                    rec.StrafeOutcome = CounterStrafeOutcome.InterruptedByObjective;
                }
            }
        }
    }

    public void ResetForRound()
    {
        lock (_gate)
        {
            _roundResetCount++;
            foreach (var rec in _active.Values)
            {
                rec.Outcome = DuelOutcome.Disengage;
                rec.EndedAt = rec.LastSeenAt;
                _completed.Add(rec);
            }
            _active.Clear();
            _recentShotsBySlot.Clear();
            _lastPreContactAimBySlot.Clear();
            _pendingSniperRetreatBySlot.Clear();
            foreach (var s in _lifeIdBySlot.Keys.ToList())
            {
                _lifeIdBySlot[s]++;
                _shotCountBySlotLife[s] = 0;
            }
        }
    }

    public static DuelWeaponBehaviorProfile ClassifyWeaponProfile(string? designerName, float distanceUnits = 600f)
    {
        string w = (designerName ?? string.Empty).ToLowerInvariant();
        if (w.Contains("awp") || w.Contains("ssg08") || w.Contains("scar20") || w.Contains("g3sg1"))
        {
            return new DuelWeaponBehaviorProfile(DuelWeaponClass.Sniper, 38f, 120, false);
        }
        if (w.Contains("mp9") || w.Contains("mac10") || w.Contains("mp7") || w.Contains("mp5") || w.Contains("p90") || w.Contains("ump") || w.Contains("bizon"))
        {
            bool runGun = distanceUnits < 550f;
            return new DuelWeaponBehaviorProfile(DuelWeaponClass.Smg, runGun ? 215f : 110f, 260, runGun);
        }
        if (w.Contains("glock") || w.Contains("usp") || w.Contains("hkp2000") || w.Contains("p250") || w.Contains("deagle") || w.Contains("fiveseven") || w.Contains("tec9") || w.Contains("cz75") || w.Contains("revolver") || w.Contains("elite"))
        {
            float safeSpeed = w.Contains("deagle") ? 85f : 135f;
            return new DuelWeaponBehaviorProfile(DuelWeaponClass.Pistol, safeSpeed, 150, distanceUnits < 320f && !w.Contains("deagle"));
        }
        if (w.Contains("ak47") || w.Contains("m4a1") || w.Contains("m4a4") || w.Contains("galilar") || w.Contains("famas") || w.Contains("aug") || w.Contains("sg55"))
        {
            return new DuelWeaponBehaviorProfile(DuelWeaponClass.Rifle, 78f, 220, false);
        }
        return new DuelWeaponBehaviorProfile(DuelWeaponClass.Other, 95f, 180, false);
    }

    public static (float LookX, float LookY, float LookZ) ComputePreAimLookPoint(
        float eyeX, float eyeY, float eyeZ,
        float waypointX, float waypointY, float waypointZ)
    {
        float dx = waypointX - eyeX;
        float dy = waypointY - eyeY;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        if (dist2D < 1f)
        {
            return (eyeX + 200f, eyeY, eyeZ);
        }

        float scale = MathF.Max(1f, 240f / dist2D);
        float px = eyeX + dx * scale;
        float py = eyeY + dy * scale;
        float targetEyeZ = waypointZ + 60.0f;
        float dz = targetEyeZ - eyeZ;
        float maxDz = MathF.Tan(25f * MathF.PI / 180f) * MathF.Sqrt((px - eyeX) * (px - eyeX) + (py - eyeY) * (py - eyeY));
        targetEyeZ = eyeZ + Math.Clamp(dz, -maxDz, maxDz);
        return (px, py, targetEyeZ);
    }

    public static float ComputeAngularErrorDegrees(
        float eyePitchDeg, float eyeYawDeg,
        float eyeX, float eyeY, float eyeZ,
        float targetX, float targetY, float targetZ)
    {
        float dx = targetX - eyeX;
        float dy = targetY - eyeY;
        float dz = targetZ - eyeZ;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        if (dist2D < 1e-3f && MathF.Abs(dz) < 1e-3f) return 0f;

        float desiredYaw = MathF.Atan2(dy, dx) * 180f / MathF.PI;
        float desiredPitch = -MathF.Atan2(dz, MathF.Max(1e-3f, dist2D)) * 180f / MathF.PI;

        float dYaw = NormalizeAngle180(desiredYaw - eyeYawDeg);
        float dPitch = NormalizeAngle180(desiredPitch - eyePitchDeg);
        return MathF.Sqrt(dYaw * dYaw + dPitch * dPitch);
    }

    private static float NormalizeAngle180(float deg)
    {
        deg %= 360f;
        if (deg > 180f) deg -= 360f;
        if (deg < -180f) deg += 360f;
        return deg;
    }

    public void TickExpireStale(float now)
    {
        lock (_gate)
        {
            foreach (var kvp in _active.Where(k => (now - k.Value.LastSeenAt) > StaleDisengageSeconds).ToList())
            {
                var rec = kvp.Value;
                rec.Outcome = DuelOutcome.Disengage;
                rec.EndedAt = now;
                _completed.Add(rec);
                _active.Remove(kvp.Key);
            }
        }
    }

    public void RecordVisualEncounterTick(
        int botSlot,
        string botName,
        int enemySlot,
        string weaponName,
        float eyePitchDeg, float eyeYawDeg,
        float eyeX, float eyeY, float eyeZ,
        float targetX, float targetY, float targetZ,
        float botSpeed2D,
        float now,
        IBotControllerApi? botApi = null,
        bool botControlledByCsBot = true,
        int tick = 0,
        string stance = "Standing",
        CombatActorPopulation? actorPopulation = null,
        float? enemyFloorZ = null,
        bool? enemyDucked = null)
    {
        float dx = targetX - eyeX;
        float dy = targetY - eyeY;
        float dz = targetZ - eyeZ;
        float dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        float angErr = ComputeAngularErrorDegrees(eyePitchDeg, eyeYawDeg, eyeX, eyeY, eyeZ, targetX, targetY, targetZ);
        var profileInfo = ClassifyWeaponProfile(weaponName, dist);
        var resolvedPop = actorPopulation ?? (botControlledByCsBot ? CombatActorPopulation.ControlledBot : CombatActorPopulation.NativeBot);

        var prof = GetOrCacheProfile(botSlot, botApi);

        lock (_gate)
        {
            if (enemyFloorZ.HasValue && _signedPitchVsHeadSamples.Count < MaxStoredVectorSamples)
            {
                float signedPitchVsHead = ComputeSignedPitchErrorVsHeadDeg(
                    eyePitchDeg, eyeX, eyeY, eyeZ,
                    targetX, targetY, enemyFloorZ.Value,
                    enemyDucked ?? false);
                _signedPitchVsHeadSamples.Add(signedPitchVsHead);
            }
            var key = (botSlot, enemySlot);
            if (_active.TryGetValue(key, out var existing) && (now - existing.LastSeenAt) > StaleDisengageSeconds)
            {
                existing.Outcome = DuelOutcome.Disengage;
                existing.EndedAt = existing.LastSeenAt;
                _completed.Add(existing);
                _active.Remove(key);
            }

            if (!_active.TryGetValue(key, out var rec))
            {
                bool preAligned = angErr <= AcquisitionThresholdDeg;
                float? beforeErr = null;
                float? beforeHoriz = null;
                float? beforeHeight = null;
                int? preSampleTick = null;
                float? sampleAgeMs = null;
                string preSampleStatus = "MISSING";
                string preStance = stance;

                if (_lastPreContactAimBySlot.TryGetValue(botSlot, out var preAim))
                {
                    float ageSec = now - preAim.Time;
                    sampleAgeMs = MathF.Round(MathF.Max(0f, ageSec) * 1000f, 1);
                    preSampleTick = preAim.Tick > 0 ? preAim.Tick : null;
                    if (!string.IsNullOrEmpty(preAim.Stance)) preStance = preAim.Stance;

                    if (ageSec >= 0f && ageSec <= PreContactMaxAgeSeconds)
                    {
                        float desiredYaw = MathF.Atan2(dy, dx) * 180f / MathF.PI;
                        float desiredPitch = -MathF.Atan2(dz, MathF.Max(1e-3f, MathF.Sqrt(dx * dx + dy * dy))) * 180f / MathF.PI;
                        beforeHoriz = MathF.Abs(NormalizeAngle180(desiredYaw - preAim.Yaw));
                        beforeHeight = MathF.Abs(NormalizeAngle180(desiredPitch - preAim.Pitch));
                        beforeErr = MathF.Sqrt(beforeHoriz.Value * beforeHoriz.Value + beforeHeight.Value * beforeHeight.Value);
                        preSampleStatus = "VALID";
                        _totalPreContactErrorSamples++;
                        if (_aimBeforeContactErrors.Count < MaxStoredVectorSamples) _aimBeforeContactErrors.Add(beforeErr.Value);
                        if (_aimHorizBeforeContactErrors.Count < MaxStoredVectorSamples) _aimHorizBeforeContactErrors.Add(beforeHoriz.Value);
                        if (_aimHeightBeforeContactErrors.Count < MaxStoredVectorSamples) _aimHeightBeforeContactErrors.Add(beforeHeight.Value);
                    }
                    else
                    {
                        // Nunca converte amostra expirada/inválida em erro zero!
                        preSampleStatus = "STALE_EXPIRED";
                    }
                }

                int lifeId = _lifeIdBySlot.GetValueOrDefault(botSlot);
                rec = new DuelEncounterRecord
                {
                    EncounterId = Interlocked.Increment(ref _seq),
                    BotSlot = botSlot,
                    BotName = botName,
                    LifeId = lifeId,
                    BotControlledByCsBot = botControlledByCsBot,
                    ActorPopulation = resolvedPop,
                    EnemySlot = enemySlot,
                    WeaponName = NormalizeWeaponName(weaponName),
                    WeaponClass = profileInfo.WeaponClass,
                    MaxSafeShotSpeed = profileInfo.MaxSafeShotSpeedUnitsPerSec,
                    StartedAt = now,
                    ContactTick = tick,
                    LastSeenAt = now,
                    InitialDistanceUnits = dist,
                    InitialAngularErrorDeg = angErr,
                    PreContactSampleTick = preSampleTick,
                    SampleAgeMs = sampleAgeMs,
                    PreContactSampleStatus = preSampleStatus,
                    Stance = preStance,
                    AimErrorBeforeContactDeg = beforeErr,
                    AimHorizontalErrorBeforeContactDeg = beforeHoriz,
                    AimHeightErrorBeforeContactDeg = beforeHeight,
                    PreAlignedAtTick0 = preAligned,
                    AcquiredAt = preAligned ? now : null,
                    BestAngularErrorDeg = angErr,
                    LastAngularErrorDeg = angErr,
                    SpeedAtContactUnitsPerSec = botSpeed2D,
                    LowestSpeedBeforeShotUnitsPerSec = botSpeed2D,
                    FirstSafeSpeedAt = botSpeed2D <= profileInfo.MaxSafeShotSpeedUnitsPerSec ? now : null,
                    CounterStrafeBraked = false,
                    BotProfileDifficulty = prof.Difficulty,
                    BotProfileReactionTime = prof.ReactionTime,
                    BotProfileSkill = prof.Skill
                };
                _active[key] = rec;
            }

            rec.LastSeenAt = now;
            rec.LastAngularErrorDeg = angErr;
            rec.Samples++;
            if (angErr < rec.BestAngularErrorDeg) rec.BestAngularErrorDeg = angErr;
            if (!rec.AcquiredAt.HasValue && angErr <= AcquisitionThresholdDeg)
            {
                rec.AcquiredAt = now;
            }
            if (!rec.FirstShotAt.HasValue)
            {
                if (botSpeed2D < rec.LowestSpeedBeforeShotUnitsPerSec)
                {
                    rec.LowestSpeedBeforeShotUnitsPerSec = botSpeed2D;
                }
                string normTickWeapon = NormalizeWeaponName(weaponName);
                if (!string.IsNullOrEmpty(normTickWeapon) && !string.IsNullOrEmpty(rec.WeaponName) &&
                    !string.Equals(normTickWeapon, rec.WeaponName, StringComparison.Ordinal))
                {
                    rec.WeaponSwitchedBeforeFirstShot = true;
                }
                if (!rec.FirstSafeSpeedAt.HasValue && botSpeed2D <= profileInfo.MaxSafeShotSpeedUnitsPerSec)
                {
                    rec.FirstSafeSpeedAt = now;
                }
            }
        }
    }

    public void RecordShotFired(
        int botSlot,
        float speed2D,
        float now,
        float? shotAngularErrorDeg = null,
        bool externalLookAtActive = false,
        string? weaponName = null,
        int tick = 0,
        CombatActorPopulation? actorPopulation = null,
        bool speedValid = true)
    {
        lock (_gate)
        {
            string normWeapon = NormalizeWeaponName(weaponName);
            bool explicitNonFirearm = !string.IsNullOrEmpty(normWeapon) && IsKnownNonFirearmWeapon(normWeapon);
            bool isFirearm = !explicitNonFirearm && (string.IsNullOrEmpty(normWeapon) || IsFirearmWeapon(normWeapon));

            // Associa o tiro apenas ao encontro MAIS recente/alinhado desse bot (não multiplica por 3 encontros!)
            var primary = _active
                .Where(kvp => kvp.Key.BotSlot == botSlot && (now - kvp.Value.LastSeenAt) <= StaleDisengageSeconds)
                .Select(kvp => kvp.Value)
                .OrderByDescending(r => r.LastSeenAt)
                .ThenBy(r => r.LastAngularErrorDeg)
                .FirstOrDefault();

            if (string.IsNullOrEmpty(normWeapon) && primary != null)
            {
                normWeapon = primary.WeaponName;
                isFirearm = string.IsNullOrEmpty(normWeapon) || IsFirearmWeapon(normWeapon);
            }

            var resolvedPop = actorPopulation
                ?? (primary != null
                    ? primary.ActorPopulation
                    : CombatActorPopulation.UnknownActor);

            if (isFirearm)
            {
                _firearmShotsFired++;
                _popStats[resolvedPop].FirearmShotsFired++;
            }

            int lifeId = _lifeIdBySlot.GetValueOrDefault(botSlot);
            int seqInLife = _shotCountBySlotLife.GetValueOrDefault(botSlot) + 1;
            _shotCountBySlotLife[botSlot] = seqInLife;
            long shotEventId = Interlocked.Increment(ref _shotSeq);

            float? errToRecord = shotAngularErrorDeg ?? primary?.LastAngularErrorDeg;
            var shotRec = new FiredShotRecord(
                shotEventId, botSlot, resolvedPop, lifeId, normWeapon, isFirearm, seqInLife, tick, now,
                speed2D, errToRecord, externalLookAtActive, primary?.EncounterId, primary?.EnemySlot);

            if (isFirearm)
            {
                if (!_recentShotsBySlot.TryGetValue(botSlot, out var q))
                {
                    q = new Queue<FiredShotRecord>();
                    _recentShotsBySlot[botSlot] = q;
                }
                q.Enqueue(shotRec);
                while (q.Count > 24) q.Dequeue();

                // V3-M3: Registra disparo de sniper confirmado vinculado à vida atual (mesmo se alvo sumiu no tick do tiro!)
                if (ClassifyWeaponProfile(normWeapon).WeaponClass == DuelWeaponClass.Sniper)
                {
                    _sniperShotsTotal++;
                    _pendingSniperRetreatBySlot[botSlot] = new PendingSniperRetreatState(
                        LifeId: lifeId,
                        WeaponName: normWeapon,
                        ShotAt: now,
                        ShotTick: tick,
                        ExpiresAt: now + GetSniperCycleWindowSeconds(normWeapon),
                        Consumed: false,
                        ShotOriginX: null,
                        ShotOriginY: null,
                        LosBrokenRecorded: false);
                }
            }

            if (primary == null) return;

            // M1: Eventos não balísticos (HE, molotov, knife, flash, smoke, decoy) NUNCA preenchem FirstShotAt nem contam como tiro de arma de fogo!
            if (!isFirearm)
            {
                primary.NonFirearmEventCount++;
                if (!primary.FirstShotAt.HasValue && primary.StrafeOutcome == CounterStrafeOutcome.NoShot)
                {
                    primary.StrafeOutcome = CounterStrafeOutcome.NonFirearmEvent;
                }
                return;
            }

            primary.ShotCount++;
            primary.FirearmShotCount++;

            string effectiveWeapon = !string.IsNullOrEmpty(normWeapon) ? normWeapon : primary.WeaponName;
            var shotWeaponProfile = ClassifyWeaponProfile(effectiveWeapon, primary.InitialDistanceUnits);
            float effectiveSafeSpeed = shotWeaponProfile.MaxSafeShotSpeedUnitsPerSec;

            if (!primary.FirstShotAt.HasValue)
            {
                primary.FirstShotAt = now;
                primary.FirstShotTick = tick > 0 ? tick : null;
                primary.WeaponAtFirstShot = effectiveWeapon;
                primary.FirstShotMaxSafeSpeed = effectiveSafeSpeed;
                if (!string.IsNullOrEmpty(effectiveWeapon) && !string.IsNullOrEmpty(primary.WeaponName) &&
                    !string.Equals(effectiveWeapon, primary.WeaponName, StringComparison.Ordinal))
                {
                    primary.WeaponSwitchedBeforeFirstShot = true;
                }

                // M1 (Adendo 23/12): velocidade indisponível (vel == null) nunca vira 0f estável nem entra no denominador!
                if (!speedValid)
                {
                    primary.FirstShotSpeedUnitsPerSec = null;
                    primary.CounterStrafeBraked = false;
                    primary.StrafeOutcome = CounterStrafeOutcome.SpeedUnavailable;
                }
                else
                {
                    primary.FirstShotSpeedUnitsPerSec = speed2D;
                    bool hadDroppedToSafeBeforeShot =
                        primary.LowestSpeedBeforeShotUnitsPerSec <= effectiveSafeSpeed ||
                        (primary.FirstSafeSpeedAt.HasValue && primary.FirstSafeSpeedAt.Value <= now) ||
                        primary.SpeedAtContactUnitsPerSec <= effectiveSafeSpeed;

                    if (speed2D < primary.LowestSpeedBeforeShotUnitsPerSec)
                    {
                        primary.LowestSpeedBeforeShotUnitsPerSec = speed2D;
                    }

                    // GATE M1: Classificação estritamente pela velocidade REAL no evento do primeiro tiro de arma de fogo!
                    // Nenhum disparo acima de effectiveSafeSpeed pode receber BrakedBeforeShot.
                    if (speed2D <= effectiveSafeSpeed)
                    {
                        if (primary.SpeedAtContactUnitsPerSec <= effectiveSafeSpeed)
                        {
                            primary.StrafeOutcome = CounterStrafeOutcome.AlreadyStable;
                            primary.CounterStrafeBraked = false;
                        }
                        else
                        {
                            primary.StrafeOutcome = CounterStrafeOutcome.BrakedBeforeShot;
                            primary.CounterStrafeBraked = true;
                        }
                    }
                    else
                    {
                        // Estava acima do limite seguro no momento do disparo!
                        primary.CounterStrafeBraked = false;
                        primary.StrafeOutcome = hadDroppedToSafeBeforeShot
                            ? CounterStrafeOutcome.ReacceleratedBeforeShot
                            : CounterStrafeOutcome.ShotWhileMoving;
                    }
                }
            }
            if (speedValid && speed2D > effectiveSafeSpeed)
            {
                primary.MovingShotCount++;
            }
            if (externalLookAtActive)
            {
                primary.ExternalLookAtInterferenceShots++;
            }
            if (errToRecord.HasValue)
            {
                primary.ShotAngularErrorSumDeg += errToRecord.Value;
                primary.ShotAngularErrorSamples++;
            }
        }
    }

    public void RecordDamageHit(
        int attackerSlot,
        int victimSlot,
        int damage,
        int hitgroup,
        float now,
        string? weaponName = null,
        int tick = 0,
        CombatActorPopulation? attackerPopulation = null,
        CombatActorPopulation victimPopulation = CombatActorPopulation.UnknownActor,
        bool isFriendlyFire = false,
        float? distanceUnits = null,
        string? targetStance = null,
        float? targetDeltaZ = null)
    {
        lock (_gate)
        {
            string normWeapon = NormalizeWeaponName(weaponName);
            bool hasWeaponName = !string.IsNullOrEmpty(normWeapon);
            var sourceCat = hasWeaponName ? ClassifyDamageSource(normWeapon) : DamageSourceCategory.Firearm;
            bool isFirearm = !hasWeaponName || sourceCat == DamageSourceCategory.Firearm;

            _active.TryGetValue((attackerSlot, victimSlot), out var activeRec);
            var resolvedAttackerPop = attackerPopulation
                ?? (activeRec != null ? activeRec.ActorPopulation : CombatActorPopulation.UnknownActor);
            var popAcc = _popStats[resolvedAttackerPop];

            if (isFriendlyFire)
            {
                _friendlyFireDamageEventsExcluded++;
                popAcc.DamageEventsFriendlyFireExcluded++;
                RecordDamageEventSampleLocked(new CombatDamageEventRecord(
                    EventId: Interlocked.Increment(ref _damageEventSeq),
                    AttackerSlot: attackerSlot,
                    VictimSlot: victimSlot,
                    AttackerPopulation: resolvedAttackerPop,
                    VictimPopulation: victimPopulation,
                    Weapon: hasWeaponName ? normWeapon : "unknown",
                    Distance: distanceUnits,
                    ContactTick: activeRec?.ContactTick,
                    ShotTick: null,
                    DamageTick: tick,
                    ServerTime: now,
                    Damage: Math.Max(0, damage),
                    Hitgroup: hitgroup,
                    DamageSource: sourceCat,
                    AttributionStatus: DamageAttributionStatus.FriendlyFireExcluded,
                    MatchedShotEventId: null,
                    IsCollateralVictim: false));
                return;
            }

            _totalDamageEvents++;
            popAcc.DamageEventsTotal++;

            if (!isFirearm)
            {
                _nonFirearmDamageEvents++;
                popAcc.DamageEventsNonFirearm++;
                RecordDamageEventSampleLocked(new CombatDamageEventRecord(
                    EventId: Interlocked.Increment(ref _damageEventSeq),
                    AttackerSlot: attackerSlot,
                    VictimSlot: victimSlot,
                    AttackerPopulation: resolvedAttackerPop,
                    VictimPopulation: victimPopulation,
                    Weapon: normWeapon,
                    Distance: distanceUnits,
                    ContactTick: activeRec?.ContactTick,
                    ShotTick: null,
                    DamageTick: tick,
                    ServerTime: now,
                    Damage: Math.Max(0, damage),
                    Hitgroup: hitgroup,
                    DamageSource: sourceCat,
                    AttributionStatus: DamageAttributionStatus.NonFirearmSource,
                    MatchedShotEventId: null,
                    IsCollateralVictim: false));
                return;
            }
            _totalFirearmDamageEvents++;
            popAcc.DamageEventsFirearm++;
            string hgName = MapHitgroupName(hitgroup);
            string wClass = ClassifyDetailedWeaponCategory(normWeapon);
            string distBucket = ClassifyDistanceBucket(distanceUnits ?? activeRec?.InitialDistanceUnits);
            string stanceKey = string.IsNullOrWhiteSpace(targetStance) ? "Unknown" : targetStance;
            string elevKey = ClassifyElevationDelta(targetDeltaZ);
            _firearmTotalHitsForensic++;
            IncDict(_hitgroupCounts, hgName);
            IncDict(_firearmHitsByWeaponClass, wClass);
            IncDict(_firearmHitsByDistance, distBucket);
            IncDict(_firearmHitsByStance, stanceKey);
            IncDict(_firearmHitsByElevation, elevKey);
            if (hitgroup == 1)
            {
                _firearmHeadDamageHits++;
                IncDict(_firearmHeadHitsByWeaponClass, wClass);
                IncDict(_firearmHeadHitsByDistance, distBucket);
                IncDict(_firearmHeadHitsByStance, stanceKey);
                IncDict(_firearmHeadHitsByElevation, elevKey);
            }
            else if (hitgroup == 3)
            {
                _firearmStomachDamageHits++;
                IncDict(_firearmStomachHitsByWeaponClass, wClass);
            }

            // M01 / M4: Correlaciona dano com tiro compatível (attackerSlot, lifeId, weapon, tick/janela)
            FiredShotRecord? matchedShot = null;
            DamageAttributionStatus attributionStatus = DamageAttributionStatus.UnattributedNoRecentShot;
            int attackerLife = _lifeIdBySlot.GetValueOrDefault(attackerSlot);
            if (_recentShotsBySlot.TryGetValue(attackerSlot, out var q) && q.Count > 0)
            {
                var candidates = q.Where(s =>
                    s.IsFirearm &&
                    s.LifeId == attackerLife &&
                    (!hasWeaponName || string.IsNullOrEmpty(s.WeaponName) || string.Equals(s.WeaponName, normWeapon, StringComparison.Ordinal)) &&
                    (tick > 0 && s.Tick > 0
                        ? (tick >= s.Tick && (tick - s.Tick) <= MaxShotCorrelationTicks)
                        : (now >= s.ServerTime && (now - s.ServerTime) <= MaxShotCorrelationSeconds)))
                    .ToList();

                if (candidates.Count == 1)
                {
                    matchedShot = candidates[0];
                    attributionStatus = DamageAttributionStatus.AttributedToShot;
                }
                else if (candidates.Count > 1)
                {
                    var sameTick = candidates.Where(c => tick > 0 && c.Tick == tick).ToList();
                    if (sameTick.Count == 1)
                    {
                        matchedShot = sameTick[0];
                        attributionStatus = DamageAttributionStatus.AttributedToShot;
                    }
                    else
                    {
                        _ambiguousDamageAssociations++;
                        popAcc.DamageEventsAmbiguous++;
                        attributionStatus = DamageAttributionStatus.AmbiguousMultipleShots;
                    }
                }
                else
                {
                    _unattributedDamageEvents++;
                    popAcc.DamageEventsUnattributed++;
                    attributionStatus = DamageAttributionStatus.UnattributedNoRecentShot;
                }
            }
            else if (hasWeaponName)
            {
                _unattributedDamageEvents++;
                popAcc.DamageEventsUnattributed++;
                attributionStatus = DamageAttributionStatus.UnattributedNoRecentShot;
            }

            bool isNewUniqueShot = false;
            bool isCollateralVictim = false;
            if (matchedShot != null)
            {
                // Se o tiro tinha população mais específica (ex.: HumanPlayer / ControlledBot), herda-a se não especificada
                if (!attackerPopulation.HasValue && matchedShot.ActorPopulation != CombatActorPopulation.UnknownActor &&
                    resolvedAttackerPop == CombatActorPopulation.UnknownActor)
                {
                    resolvedAttackerPop = matchedShot.ActorPopulation;
                    popAcc = _popStats[resolvedAttackerPop];
                }

                isNewUniqueShot = _uniqueDamageShotEventIds.Add(matchedShot.ShotEventId);
                if (isNewUniqueShot)
                {
                    popAcc.UniqueShotsWithDamage++;
                }
                if (!_hitVictimsByShotEventId.TryGetValue(matchedShot.ShotEventId, out var victims))
                {
                    victims = new HashSet<int>();
                    _hitVictimsByShotEventId[matchedShot.ShotEventId] = victims;
                }
                if (victims.Add(victimSlot) && victims.Count > 1)
                {
                    isCollateralVictim = true;
                    _multipleVictimsSameShotEvents++;
                    popAcc.MultipleVictimsSameShot++;
                }
            }

            RecordDamageEventSampleLocked(new CombatDamageEventRecord(
                EventId: Interlocked.Increment(ref _damageEventSeq),
                AttackerSlot: attackerSlot,
                VictimSlot: victimSlot,
                AttackerPopulation: resolvedAttackerPop,
                VictimPopulation: victimPopulation,
                Weapon: hasWeaponName ? normWeapon : (matchedShot?.WeaponName ?? "unknown"),
                Distance: distanceUnits ?? activeRec?.InitialDistanceUnits,
                ContactTick: activeRec?.ContactTick,
                ShotTick: matchedShot?.Tick > 0 ? matchedShot.Tick : null,
                DamageTick: tick,
                ServerTime: now,
                Damage: Math.Max(0, damage),
                Hitgroup: hitgroup,
                DamageSource: sourceCat,
                AttributionStatus: attributionStatus,
                MatchedShotEventId: matchedShot?.ShotEventId,
                IsCollateralVictim: isCollateralVictim));

            if (activeRec != null && (now - activeRec.LastSeenAt) <= StaleDisengageSeconds)
            {
                activeRec.HitCount++;
                if (isNewUniqueShot) activeRec.UniqueShotsWithDamage++;
                if (isCollateralVictim) activeRec.MultipleVictimsSameShotCount++;
                activeRec.TotalDamageDealt += Math.Max(0, damage);
                if (hitgroup == 1) activeRec.HeadshotHits++;
                if (!activeRec.FirstHitAt.HasValue) activeRec.FirstHitAt = now;
            }
        }
    }

    public void RecordDeathOutcome(
        int killerSlot,
        int victimSlot,
        float now,
        string? weaponName = null,
        bool isHeadshot = false,
        int tick = 0,
        CombatActorPopulation? killerPopulation = null,
        CombatActorPopulation victimPopulation = CombatActorPopulation.UnknownActor,
        bool isFriendlyFire = false,
        float? distanceUnits = null,
        int penetrated = 0)
    {
        lock (_gate)
        {
            string normWeapon = NormalizeWeaponName(weaponName);
            bool hasWeaponName = !string.IsNullOrEmpty(normWeapon);
            var sourceCat = hasWeaponName ? ClassifyDamageSource(normWeapon) : DamageSourceCategory.Unknown;

            // Primeiro expira encontros já obsoletos
            foreach (var kvp in _active.Where(k => (now - k.Value.LastSeenAt) > StaleDisengageSeconds).ToList())
            {
                kvp.Value.Outcome = DuelOutcome.Disengage;
                kvp.Value.EndedAt = kvp.Value.LastSeenAt;
                _completed.Add(kvp.Value);
                _active.Remove(kvp.Key);
            }

            // Detecta crossfire real (vítima tinha outro inimigo ativo em visão nos últimos 0.8s além do killer)
            var victimThirdParties = _active
                .Where(kvp => kvp.Key.BotSlot == victimSlot &&
                              kvp.Key.EnemySlot != killerSlot &&
                              (now - kvp.Value.LastSeenAt) <= ActiveCrossfireWindowSeconds)
                .ToList();
            bool isCrossfire = victimThirdParties.Count > 0;

            bool killerHadEncounter = _active.Remove((killerSlot, victimSlot), out var killerRec);
            var resolvedKillerPop = killerPopulation
                ?? (killerRec != null ? killerRec.ActorPopulation : CombatActorPopulation.UnknownActor);
            var popAcc = _popStats[resolvedKillerPop];

            if (isFriendlyFire)
            {
                _friendlyFireKillsExcluded++;
                popAcc.KillsFriendlyFireExcluded++;
                RecordKillEventSampleLocked(new CombatKillEventRecord(
                    EventId: Interlocked.Increment(ref _killEventSeq),
                    KillerSlot: killerSlot,
                    VictimSlot: victimSlot,
                    KillerPopulation: resolvedKillerPop,
                    VictimPopulation: victimPopulation,
                    Weapon: hasWeaponName ? normWeapon : "unknown",
                    Distance: distanceUnits,
                    KillTick: tick,
                    ServerTime: now,
                    IsHeadshot: isHeadshot,
                    DamageSource: sourceCat,
                    KillType: KillClassificationType.FriendlyFireExcluded));
            }
            else
            {
                _totalKills++;
                popAcc.KillsTotal++;

                KillClassificationType killType;
                if (!hasWeaponName)
                {
                    _totalUnknownWeaponKills++;
                    popAcc.KillsUnknownWeapon++;
                    // Compatibilidade retroativa: sem nome de arma, não inflaciona headshot rate nem assume arma de fogo quando explicitamente ausente
                    // Exceto se killer tinha encontro ativo com arma de fogo registrada
                    if (killerRec != null && !string.IsNullOrEmpty(killerRec.WeaponName) && IsFirearmWeapon(killerRec.WeaponName))
                    {
                        _totalFirearmKills++;
                        popAcc.KillsFirearm++;
                        if (isHeadshot)
                        {
                            _totalHeadshotKills++;
                            popAcc.HeadshotKillsFirearm++;
                        }
                        killType = isHeadshot ? KillClassificationType.FirearmHeadshot : KillClassificationType.FirearmBody;
                    }
                    else
                    {
                        killType = KillClassificationType.UnknownWeapon;
                    }
                }
                else if (sourceCat == DamageSourceCategory.Firearm)
                {
                    _totalFirearmKills++;
                    popAcc.KillsFirearm++;
                    string kwClass = ClassifyDetailedWeaponCategory(normWeapon);
                    string kDistBucket = ClassifyDistanceBucket(distanceUnits ?? killerRec?.InitialDistanceUnits);
                    IncDict(_killsByWeaponClass, kwClass);
                    IncDict(_killsByDistance, kDistBucket);
                    if (penetrated > 0) _wallbangPenetratedKills++;
                    if (isHeadshot)
                    {
                        _totalHeadshotKills++;
                        popAcc.HeadshotKillsFirearm++;
                        IncDict(_hsKillsByWeaponClass, kwClass);
                        IncDict(_hsKillsByDistance, kDistBucket);
                    }
                    killType = isHeadshot ? KillClassificationType.FirearmHeadshot : KillClassificationType.FirearmBody;
                    IncDict(_killsByReason, penetrated > 0 ? "FirearmWallbang" : (isHeadshot ? "FirearmHeadshot" : "FirearmBody"));
                }
                else
                {
                    _totalNonFirearmKills++;
                    popAcc.KillsNonFirearm++;
                    IncDict(_killsByWeaponClass, ClassifyDetailedWeaponCategory(normWeapon));
                    IncDict(_killsByReason, "NonFirearmUtility");
                    killType = KillClassificationType.NonFirearm;
                }

                RecordKillEventSampleLocked(new CombatKillEventRecord(
                    EventId: Interlocked.Increment(ref _killEventSeq),
                    KillerSlot: killerSlot,
                    VictimSlot: victimSlot,
                    KillerPopulation: resolvedKillerPop,
                    VictimPopulation: victimPopulation,
                    Weapon: hasWeaponName ? normWeapon : (killerRec?.WeaponName ?? "unknown"),
                    Distance: distanceUnits ?? killerRec?.InitialDistanceUnits,
                    KillTick: tick,
                    ServerTime: now,
                    IsHeadshot: isHeadshot,
                    DamageSource: sourceCat,
                    KillType: killType));
            }

            if (killerHadEncounter && killerRec != null)
            {
                killerRec.Outcome = DuelOutcome.Win;
                killerRec.WasMultiEnemyCrossfire = isCrossfire;
                killerRec.EndedAt = now;
                _completed.Add(killerRec);
            }

            bool victimHadEncounter = _active.Remove((victimSlot, killerSlot), out var victimRec);
            if (victimHadEncounter && victimRec != null)
            {
                victimRec.Outcome = DuelOutcome.Loss;
                victimRec.WasMultiEnemyCrossfire = isCrossfire;
                victimRec.EndedAt = now;
                _completed.Add(victimRec);
            }
            else if (killerHadEncounter)
            {
                _flankOrUnseenKillsCount++;
            }

            // Quaisquer outros encontros do victimSlot fecham como DisengageThirdParty (NUNCA inflacionando Losses!)
            foreach (var kvp in _active.Where(k => k.Key.BotSlot == victimSlot || k.Key.EnemySlot == victimSlot).ToList())
            {
                var other = kvp.Value;
                other.Outcome = kvp.Key.BotSlot == victimSlot ? DuelOutcome.DisengageThirdParty : DuelOutcome.Disengage;
                other.EndedAt = now;
                _completed.Add(other);
                _active.Remove(kvp.Key);
            }
        }
    }

    private void RecordDamageEventSampleLocked(CombatDamageEventRecord rec)
    {
        _totalDamageEventRecords++;
        _damageEventSamples.Add(rec);
        while (_damageEventSamples.Count > MaxStoredDamageEvents)
        {
            _damageEventSamples.RemoveAt(0);
        }
    }

    private void RecordKillEventSampleLocked(CombatKillEventRecord rec)
    {
        _totalKillEventRecords++;
        _killEventSamples.Add(rec);
        while (_killEventSamples.Count > MaxStoredKillEvents)
        {
            _killEventSamples.RemoveAt(0);
        }
    }

    public IReadOnlyList<DuelEncounterRecord> GetAllEncounterSnapshots()
    {
        lock (_gate)
        {
            return _completed.Concat(_active.Values).ToList();
        }
    }

    public IReadOnlyList<CombatDamageEventRecord> GetDamageEventSamples()
    {
        lock (_gate)
        {
            return _damageEventSamples.ToList();
        }
    }

    public IReadOnlyList<CombatKillEventRecord> GetKillEventSamples()
    {
        lock (_gate)
        {
            return _killEventSamples.ToList();
        }
    }

    private (int Difficulty, float ReactionTime, float Skill) GetOrCacheProfile(int slot, IBotControllerApi? botApi)
    {
        if (_cachedProfiles.TryGetValue(slot, out var cached)) return cached;
        if (botApi != null)
        {
            try
            {
                if (botApi.GetBotProfile(slot, out var data))
                {
                    var val = (data.Difficulty, data.ReactionTime, data.Skill);
                    _cachedProfiles[slot] = val;
                    return val;
                }
            }
            catch { }
        }
        return (-1, -1f, -1f);
    }

    public object BuildSummarySnapshot()
    {
        lock (_gate)
        {
            var allRecs = _completed.Concat(_active.Values).ToList();
            var finished = _completed.Where(r => r.Outcome is DuelOutcome.Win or DuelOutcome.Loss).ToList();
            var pure1v1 = finished.Where(r => !r.WasMultiEnemyCrossfire).ToList();
            var crossfire = finished.Where(r => r.WasMultiEnemyCrossfire).ToList();

            int wins = finished.Count(r => r.Outcome == DuelOutcome.Win);
            int losses = finished.Count(r => r.Outcome == DuelOutcome.Loss);
            int pureWins = pure1v1.Count(r => r.Outcome == DuelOutcome.Win);
            int pureLosses = pure1v1.Count(r => r.Outcome == DuelOutcome.Loss);
            int thirdPartyDisengages = _completed.Count(r => r.Outcome == DuelOutcome.DisengageThirdParty);
            int disengages = _completed.Count(r => r.Outcome == DuelOutcome.Disengage);

            var preAligned = allRecs.Where(r => r.PreAlignedAtTick0).ToList();
            var flickRequired = allRecs.Where(r => !r.PreAlignedAtTick0).ToList();
            var flickAcqMs = flickRequired
                .Where(r => r.AcquiredAt.HasValue)
                .Select(r => MathF.Max(0f, (r.AcquiredAt!.Value - r.StartedAt) * 1000f))
                .OrderBy(x => x)
                .ToList();

            var firstHitMs = allRecs
                .Where(r => r.FirstHitAt.HasValue)
                .Select(r => MathF.Max(0f, (r.FirstHitAt!.Value - r.StartedAt) * 1000f))
                .OrderBy(x => x)
                .ToList();

            var initErrors = allRecs.Select(r => r.InitialAngularErrorDeg).ToList();
            var shotSpeeds = allRecs.Where(r => r.FirstShotSpeedUnitsPerSec.HasValue).Select(r => r.FirstShotSpeedUnitsPerSec!.Value).ToList();

            int totalShots = allRecs.Sum(r => r.ShotCount);
            int totalMovingShots = allRecs.Sum(r => r.MovingShotCount);
            int totalExternalInterferenceShots = allRecs.Sum(r => r.ExternalLookAtInterferenceShots);
            int totalHits = allRecs.Sum(r => r.HitCount);
            int totalHsHits = allRecs.Sum(r => r.HeadshotHits);
            int totalDamage = allRecs.Sum(r => r.TotalDamageDealt);
            double totalShotErrSum = allRecs.Sum(r => r.ShotAngularErrorSumDeg);
            int totalShotErrSamples = allRecs.Sum(r => r.ShotAngularErrorSamples);

            float meanInitErr = initErrors.Count > 0 ? initErrors.Average() : 0f;
            float meanShotErr = totalShotErrSamples > 0 ? (float)(totalShotErrSum / totalShotErrSamples) : 0f;
            float p50FlickAcqMs = flickAcqMs.Count > 0 ? flickAcqMs[flickAcqMs.Count / 2] : 0f;
            float p50FirstHitMs = firstHitMs.Count > 0 ? firstHitMs[firstHitMs.Count / 2] : 0f;
            float meanShotSpeed = shotSpeeds.Count > 0 ? shotSpeeds.Average() : 0f;
            float movingShotRatio = totalShots > 0 ? (float)totalMovingShots / totalShots : 0f;
            float interferenceRatio = totalShots > 0 ? (float)totalExternalInterferenceShots / totalShots : 0f;
            float hitRate = totalShots > 0 ? (float)totalHits / totalShots : 0f;
            float winRate = finished.Count > 0 ? (float)wins / finished.Count : 0f;
            float pure1v1WinRate = pure1v1.Count > 0 ? (float)pureWins / pure1v1.Count : 0f;

            // Diagnóstico honesto: só aponta gargalo de mira nativa se não houver interferência de controladores nem excesso de tiro em movimento
            bool bottleneckDetected = finished.Count >= 3 &&
                                      interferenceRatio < 0.05f &&
                                      (meanInitErr > 12.0f || meanShotSpeed > 135.0f || (totalShots >= 10 && hitRate < 0.22f) || (pure1v1.Count >= 3 && pure1v1WinRate < 0.35f));

            var csbotDuels = finished.Where(r => r.BotControlledByCsBot).ToList();
            var nativeDuels = finished.Where(r => !r.BotControlledByCsBot).ToList();
            var strafeCounts = Enum.GetValues<CounterStrafeOutcome>()
                .ToDictionary(o => o.ToString(), o => allRecs.Count(r => r.StrafeOutcome == o));
            var strafeCountsCanonical = Enum.GetValues<CounterStrafeOutcome>()
                .ToDictionary(o => ToCanonicalStrafeOutcomeLabel(o), o => allRecs.Count(r => r.StrafeOutcome == o));
            int neededBrakeWithShot = allRecs.Count(r => r.StrafeOutcome is
                CounterStrafeOutcome.BrakedBeforeShot or
                CounterStrafeOutcome.ReacceleratedBeforeShot or
                CounterStrafeOutcome.ShotWhileMoving);
            int brakedBeforeShotCount = allRecs.Count(r => r.StrafeOutcome == CounterStrafeOutcome.BrakedBeforeShot);
            int reacceleratedBeforeShotCount = allRecs.Count(r => r.StrafeOutcome == CounterStrafeOutcome.ReacceleratedBeforeShot);
            long uniqueShotsDmg = _uniqueDamageShotEventIds.Count;
            float? uniqueShotHitRate = _firearmShotsFired > 0 ? MathF.Round((float)uniqueShotsDmg / _firearmShotsFired, 4) : (float?)null;
            float? headshotKillRatio = _totalFirearmKills > 0 ? MathF.Round((float)_totalHeadshotKills / _totalFirearmKills, 4) : (float?)null;
            float? meanAimBeforeContact = _aimBeforeContactErrors.Count > 0 ? MathF.Round(_aimBeforeContactErrors.Average(), 2) : (float?)null;
            float? meanAimHorizBeforeContact = _aimHorizBeforeContactErrors.Count > 0 ? MathF.Round(_aimHorizBeforeContactErrors.Average(), 2) : (float?)null;
            float? meanAimHeightBeforeContact = _aimHeightBeforeContactErrors.Count > 0 ? MathF.Round(_aimHeightBeforeContactErrors.Average(), 2) : (float?)null;
            var sortedAngVel = _observedAngularVelocities.OrderBy(x => x).ToList();
            var sortedAngAcc = _observedAngularAccels.OrderBy(x => x).ToList();

            int preContactValidCount = allRecs.Count(r => r.PreContactSampleStatus == "VALID");
            int preContactMissingCount = allRecs.Count(r => r.PreContactSampleStatus == "MISSING");
            int preContactStaleCount = allRecs.Count(r => r.PreContactSampleStatus == "STALE_EXPIRED");

            var populationBreakdown = Enum.GetValues<CombatActorPopulation>()
                .ToDictionary(
                    pop => pop.ToString(),
                    pop =>
                    {
                        var acc = _popStats[pop];
                        var popAll = allRecs.Where(r => r.ActorPopulation == pop).ToList();
                        var popFinished = finished.Where(r => r.ActorPopulation == pop).ToList();
                        int popPreValid = popAll.Count(r => r.PreContactSampleStatus == "VALID");
                        int popPreMissing = popAll.Count(r => r.PreContactSampleStatus == "MISSING");
                        int popPreStale = popAll.Count(r => r.PreContactSampleStatus == "STALE_EXPIRED");
                        return new
                        {
                            population = pop.ToString(),
                            encounters_total = popAll.Count,
                            finished_duels = popFinished.Count,
                            wins = popFinished.Count(r => r.Outcome == DuelOutcome.Win),
                            losses = popFinished.Count(r => r.Outcome == DuelOutcome.Loss),
                            firearm_shots_fired = acc.FirearmShotsFired,
                            unique_shots_with_damage = acc.UniqueShotsWithDamage,
                            unique_shot_damage_ratio = acc.FirearmShotsFired > 0
                                ? MathF.Round((float)acc.UniqueShotsWithDamage / acc.FirearmShotsFired, 4)
                                : (float?)null,
                            damage_events_total = acc.DamageEventsTotal,
                            damage_events_firearm = acc.DamageEventsFirearm,
                            damage_events_non_firearm = acc.DamageEventsNonFirearm,
                            damage_events_unattributed = acc.DamageEventsUnattributed,
                            damage_events_ambiguous = acc.DamageEventsAmbiguous,
                            damage_events_friendly_fire_excluded = acc.DamageEventsFriendlyFireExcluded,
                            multiple_victims_same_shot = acc.MultipleVictimsSameShot,
                            kills_total = acc.KillsTotal,
                            kills_firearm = acc.KillsFirearm,
                            kills_non_firearm = acc.KillsNonFirearm,
                            kills_unknown_weapon = acc.KillsUnknownWeapon,
                            kills_friendly_fire_excluded = acc.KillsFriendlyFireExcluded,
                            headshot_kills_firearm = acc.HeadshotKillsFirearm,
                            headshot_kill_ratio = acc.KillsFirearm > 0
                                ? MathF.Round((float)acc.HeadshotKillsFirearm / acc.KillsFirearm, 4)
                                : (float?)null,
                            pre_contact_valid_samples = popPreValid,
                            pre_contact_missing_samples = popPreMissing,
                            pre_contact_stale_samples = popPreStale,
                            pre_contact_coverage_ratio = popAll.Count > 0
                                ? MathF.Round((float)popPreValid / popAll.Count, 4)
                                : (float?)null
                        };
                    });

            var storedFinished = finished.Count > MaxStoredFinishedSamples
                ? finished.Skip(finished.Count - MaxStoredFinishedSamples).ToList()
                : finished;
            var finishedStorage = new SampleStorageMetadata(
                TotalEvents: finished.Count,
                StoredSamples: storedFinished.Count,
                DroppedSamples: Math.Max(0L, finished.Count - storedFinished.Count),
                SamplingPolicy: $"RECENT_BOUNDED_MAX_{MaxStoredFinishedSamples}");
            var damageStorage = new SampleStorageMetadata(
                TotalEvents: _totalDamageEventRecords,
                StoredSamples: _damageEventSamples.Count,
                DroppedSamples: Math.Max(0L, _totalDamageEventRecords - _damageEventSamples.Count),
                SamplingPolicy: $"RECENT_BOUNDED_MAX_{MaxStoredDamageEvents}");
            var killStorage = new SampleStorageMetadata(
                TotalEvents: _totalKillEventRecords,
                StoredSamples: _killEventSamples.Count,
                DroppedSamples: Math.Max(0L, _totalKillEventRecords - _killEventSamples.Count),
                SamplingPolicy: $"RECENT_BOUNDED_MAX_{MaxStoredKillEvents}");
            var preContactStorage = new SampleStorageMetadata(
                TotalEvents: _totalPreContactErrorSamples,
                StoredSamples: _aimBeforeContactErrors.Count,
                DroppedSamples: Math.Max(0L, _totalPreContactErrorSamples - _aimBeforeContactErrors.Count),
                SamplingPolicy: $"FIRST_BOUNDED_MAX_{MaxStoredVectorSamples}");
            var angVelStorage = new SampleStorageMetadata(
                TotalEvents: _totalAngularVelocitySamples,
                StoredSamples: _observedAngularVelocities.Count,
                DroppedSamples: Math.Max(0L, _totalAngularVelocitySamples - _observedAngularVelocities.Count),
                SamplingPolicy: $"FIRST_BOUNDED_MAX_{MaxStoredVectorSamples}");

            int currentExportSeq = Interlocked.Increment(ref _exportSequence);

            return new
            {
                schema = "csbot.duel_telemetry.v4",
                generated_at_utc = DateTime.UtcNow.ToString("O"),
                data_nature = "REAL",
                snapshot_metadata = new
                {
                    session_id = _sessionId,
                    snapshot_scope = "cumulative_session_since_startup",
                    do_not_sum_across_exports = true,
                    round_resets_observed = _roundResetCount,
                    export_sequence = currentExportSeq
                },
                population_breakdown = populationBreakdown,
                sample_storage = new
                {
                    finished_events = finishedStorage,
                    damage_events = damageStorage,
                    kill_events = killStorage,
                    pre_contact_errors = preContactStorage,
                    angular_velocity = angVelStorage
                },
                total_encounters = allRecs.Count,
                finished_duels = finished.Count,
                wins,
                losses,
                win_rate = MathF.Round(winRate, 4),
                pure_1v1 = new
                {
                    total = pure1v1.Count,
                    wins = pureWins,
                    losses = pureLosses,
                    win_rate = pure1v1.Count > 0 ? MathF.Round(pure1v1WinRate, 4) : (float?)null
                },
                crossfire_duels = new
                {
                    total = crossfire.Count,
                    wins = crossfire.Count(r => r.Outcome == DuelOutcome.Win),
                    losses = crossfire.Count(r => r.Outcome == DuelOutcome.Loss),
                    third_party_disengages = thirdPartyDisengages
                },
                disengages_timeout = disengages,
                flank_or_unseen_kills = _flankOrUnseenKillsCount,
                causal_firearm_metrics = new
                {
                    firearm_shots_fired = _firearmShotsFired,
                    unique_shots_with_damage = uniqueShotsDmg,
                    unique_shot_damage_ratio = uniqueShotHitRate,
                    damage_events_total = _totalDamageEvents,
                    damage_events_firearm = _totalFirearmDamageEvents,
                    damage_events_non_firearm = _nonFirearmDamageEvents,
                    damage_events_unattributed = _unattributedDamageEvents,
                    damage_events_ambiguous = _ambiguousDamageAssociations,
                    damage_events_friendly_fire_excluded = _friendlyFireDamageEventsExcluded,
                    multiple_victims_same_shot = _multipleVictimsSameShotEvents,
                    kills_total = _totalKills,
                    kills_firearm = _totalFirearmKills,
                    kills_non_firearm = _totalNonFirearmKills,
                    kills_unknown_weapon = _totalUnknownWeaponKills,
                    kills_friendly_fire_excluded = _friendlyFireKillsExcluded,
                    headshot_kills_firearm = _totalHeadshotKills,
                    headshot_kill_ratio = headshotKillRatio,
                    aim_error_before_contact_deg_mean = meanAimBeforeContact,
                    aim_horizontal_error_before_contact_deg_mean = meanAimHorizBeforeContact,
                    aim_height_error_before_contact_deg_mean = meanAimHeightBeforeContact,
                    pre_contact_samples = _aimBeforeContactErrors.Count,
                    pre_contact_valid_encounters = preContactValidCount,
                    pre_contact_missing_encounters = preContactMissingCount,
                    pre_contact_stale_encounters = preContactStaleCount,
                    pre_contact_coverage_ratio = allRecs.Count > 0 ? MathF.Round((float)preContactValidCount / allRecs.Count, 4) : (float?)null,
                    angular_velocity_p50_deg_s = sortedAngVel.Count > 0 ? MathF.Round(sortedAngVel[sortedAngVel.Count / 2], 1) : (float?)null,
                    angular_velocity_p95_deg_s = sortedAngVel.Count > 0 ? MathF.Round(sortedAngVel[(int)((sortedAngVel.Count - 1) * 0.95f)], 1) : (float?)null,
                    angular_accel_p95_deg_s2 = sortedAngAcc.Count > 0 ? MathF.Round(sortedAngAcc[(int)((sortedAngAcc.Count - 1) * 0.95f)], 1) : (float?)null
                },
                counter_strafe_causal = new
                {
                    counts_by_outcome = strafeCounts,
                    counts_by_canonical_outcome = strafeCountsCanonical,
                    needed_brake_and_fired = neededBrakeWithShot,
                    braked_before_shot = brakedBeforeShotCount,
                    reaccelerated_before_shot = reacceleratedBeforeShotCount,
                    braked_before_shot_ratio = neededBrakeWithShot > 0 ? MathF.Round((float)brakedBeforeShotCount / neededBrakeWithShot, 4) : (float?)null,
                    brake_requests = allRecs.Count(r => r.BrakeRequested),
                    return_to_cover_triggered = allRecs.Count(r => r.ReturnToCoverTriggered)
                },
                sniper_retreat_metrics = new
                {
                    sniper_shots_total = _sniperShotsTotal,
                    eligible_shots_with_cover = _sniperShotsEligibleWithCover,
                    retreats_triggered = _sniperRetreatsTriggered,
                    los_broken_observed = _sniperRetreatsLosBrokenObserved,
                    los_broken_ratio = _sniperShotsEligibleWithCover > 0
                        ? MathF.Round((float)_sniperRetreatsLosBrokenObserved / _sniperShotsEligibleWithCover, 4)
                        : (float?)null
                },
                pre_aim_selection_metrics = new
                {
                    selections_total = _preAimSelectionsTotal,
                    kept_by_hysteresis = _preAimKeptByHysteresis,
                    aim_reversals = _preAimAimReversals,
                    reversal_ratio = _preAimSelectionsTotal > 0
                        ? MathF.Round((float)_preAimAimReversals / _preAimSelectionsTotal, 4)
                        : (float?)null
                },
                headshot_and_aim_forensics = new
                {
                    firearm_hits_total = _firearmTotalHitsForensic,
                    headshot_damage_hits_firearm = _firearmHeadDamageHits,
                    headshot_damage_hit_ratio = _firearmTotalHitsForensic > 0
                        ? MathF.Round((float)_firearmHeadDamageHits / _firearmTotalHitsForensic, 4)
                        : (float?)null,
                    stomach_damage_hits_firearm = _firearmStomachDamageHits,
                    stomach_damage_hit_ratio = _firearmTotalHitsForensic > 0
                        ? MathF.Round((float)_firearmStomachDamageHits / _firearmTotalHitsForensic, 4)
                        : (float?)null,
                    headshot_kills_firearm = _totalHeadshotKills,
                    kills_firearm = _totalFirearmKills,
                    headshot_kill_ratio = headshotKillRatio,
                    wallbang_penetrated_kills = _wallbangPenetratedKills,
                    signed_pitch_error_vs_head_samples = _signedPitchVsHeadSamples.Count,
                    signed_pitch_error_vs_head_deg_mean = _signedPitchVsHeadSamples.Count > 0
                        ? MathF.Round(_signedPitchVsHeadSamples.Average(), 2)
                        : (float?)null,
                    native_stomach_aim_bias_detected = _firearmTotalHitsForensic >= 10 &&
                        ((float)_firearmStomachDamageHits / _firearmTotalHitsForensic) >= 0.50f &&
                        ((float)_firearmHeadDamageHits / _firearmTotalHitsForensic) < 0.10f,
                    hitgroup_breakdown = _hitgroupCounts.ToDictionary(k => k.Key, v => v.Value),
                    by_weapon_class = _firearmHitsByWeaponClass.Keys
                        .Union(_killsByWeaponClass.Keys)
                        .OrderBy(k => k)
                        .ToDictionary(k => k, k => new
                        {
                            hits = _firearmHitsByWeaponClass.GetValueOrDefault(k),
                            head_hits = _firearmHeadHitsByWeaponClass.GetValueOrDefault(k),
                            stomach_hits = _firearmStomachHitsByWeaponClass.GetValueOrDefault(k),
                            kills = _killsByWeaponClass.GetValueOrDefault(k),
                            headshot_kills = _hsKillsByWeaponClass.GetValueOrDefault(k)
                        }),
                    by_distance_bucket = _firearmHitsByDistance.Keys
                        .Union(_killsByDistance.Keys)
                        .OrderBy(k => k)
                        .ToDictionary(k => k, k => new
                        {
                            hits = _firearmHitsByDistance.GetValueOrDefault(k),
                            head_hits = _firearmHeadHitsByDistance.GetValueOrDefault(k),
                            kills = _killsByDistance.GetValueOrDefault(k),
                            headshot_kills = _hsKillsByDistance.GetValueOrDefault(k)
                        }),
                    by_target_stance = _firearmHitsByStance.ToDictionary(k => k.Key, k => new
                    {
                        hits = k.Value,
                        head_hits = _firearmHeadHitsByStance.GetValueOrDefault(k.Key)
                    }),
                    by_elevation = _firearmHitsByElevation.ToDictionary(k => k.Key, k => new
                    {
                        hits = k.Value,
                        head_hits = _firearmHeadHitsByElevation.GetValueOrDefault(k.Key)
                    }),
                    kills_by_reason = _killsByReason.ToDictionary(k => k.Key, v => v.Value)
                },
                acquisition = new
                {
                    threshold_deg = AcquisitionThresholdDeg,
                    pre_aligned_at_tick0_count = preAligned.Count,
                    flick_required_count = flickRequired.Count,
                    flick_acquired_count = flickAcqMs.Count,
                    p50_flick_acquisition_ms = flickAcqMs.Count > 0 ? MathF.Round(p50FlickAcqMs, 1) : (float?)null,
                    mean_initial_angular_error_deg = MathF.Round(meanInitErr, 2)
                },
                firing_and_tracking = new
                {
                    total_shots = totalShots,
                    total_hits = totalHits,
                    headshot_hits = totalHsHits,
                    total_damage = totalDamage,
                    hit_rate = totalShots > 0 ? MathF.Round(hitRate, 4) : (float?)null,
                    p50_time_to_first_hit_ms = firstHitMs.Count > 0 ? MathF.Round(p50FirstHitMs, 1) : (float?)null,
                    mean_shot_angular_error_deg = totalShotErrSamples > 0 ? MathF.Round(meanShotErr, 2) : (float?)null,
                    mean_first_shot_speed_u_s = MathF.Round(meanShotSpeed, 1),
                    moving_shots = totalMovingShots,
                    moving_shot_ratio = totalShots > 0 ? MathF.Round(movingShotRatio, 4) : (float?)null,
                    external_lookat_interference_shots = totalExternalInterferenceShots,
                    external_lookat_interference_ratio = totalShots > 0 ? MathF.Round(interferenceRatio, 4) : (float?)null
                },
                side_breakdown = new
                {
                    csbot_controlled = new
                    {
                        finished = csbotDuels.Count,
                        wins = csbotDuels.Count(r => r.Outcome == DuelOutcome.Win),
                        losses = csbotDuels.Count(r => r.Outcome == DuelOutcome.Loss)
                    },
                    native_opponent = new
                    {
                        finished = nativeDuels.Count,
                        wins = nativeDuels.Count(r => r.Outcome == DuelOutcome.Win),
                        losses = nativeDuels.Count(r => r.Outcome == DuelOutcome.Loss)
                    }
                },
                counter_strafe_braked_ratio = neededBrakeWithShot > 0
                    ? MathF.Round((float)brakedBeforeShotCount / neededBrakeWithShot, 4)
                    : (float?)null,
                native_aim_bottleneck_detected = bottleneckDetected,
                // Compatibilidade com leitores antigos
                mean_initial_angular_error_deg = MathF.Round(meanInitErr, 2),
                p50_acquisition_ms = MathF.Round(p50FlickAcqMs, 1),
                mean_first_shot_speed_u_s = MathF.Round(meanShotSpeed, 1),
                sample_finished_events = storedFinished.Select(r => new
                {
                    id = r.EncounterId,
                    bot = r.BotName,
                    population = r.ActorPopulation.ToString(),
                    csbot = r.BotControlledByCsBot,
                    weapon = r.WeaponName,
                    weapon_at_first_shot = r.WeaponAtFirstShot,
                    distance = MathF.Round(r.InitialDistanceUnits, 1),
                    contact_tick = r.ContactTick,
                    pre_contact_sample_tick = r.PreContactSampleTick,
                    sample_age_ms = r.SampleAgeMs,
                    pre_contact_status = r.PreContactSampleStatus,
                    stance = r.Stance,
                    outcome = r.Outcome.ToString(),
                    strafe_outcome = r.StrafeOutcome.ToString(),
                    canonical_strafe_outcome = ToCanonicalStrafeOutcomeLabel(r.StrafeOutcome),
                    crossfire = r.WasMultiEnemyCrossfire,
                    pre_aligned = r.PreAlignedAtTick0,
                    init_err = MathF.Round(r.InitialAngularErrorDeg, 2),
                    before_contact_err = r.AimErrorBeforeContactDeg.HasValue ? MathF.Round(r.AimErrorBeforeContactDeg.Value, 2) : (float?)null,
                    aim_yaw_error = r.AimHorizontalErrorBeforeContactDeg.HasValue ? MathF.Round(r.AimHorizontalErrorBeforeContactDeg.Value, 2) : (float?)null,
                    aim_pitch_error = r.AimHeightErrorBeforeContactDeg.HasValue ? MathF.Round(r.AimHeightErrorBeforeContactDeg.Value, 2) : (float?)null,
                    best_err = MathF.Round(r.BestAngularErrorDeg, 2),
                    shots = r.ShotCount,
                    firearm_shots = r.FirearmShotCount,
                    non_firearm_events = r.NonFirearmEventCount,
                    unique_dmg_shots = r.UniqueShotsWithDamage,
                    hits = r.HitCount,
                    dmg = r.TotalDamageDealt,
                    contact_speed = MathF.Round(r.SpeedAtContactUnitsPerSec, 1),
                    lowest_speed_before_shot = MathF.Round(r.LowestSpeedBeforeShotUnitsPerSec, 1),
                    speed_at_first_shot = r.FirstShotSpeedUnitsPerSec.HasValue ? MathF.Round(r.FirstShotSpeedUnitsPerSec.Value, 1) : (float?)null,
                    first_shot_tick = r.FirstShotTick,
                    first_shot_max_safe_speed = r.FirstShotMaxSafeSpeed,
                    brake_requested = r.BrakeRequested,
                    winning_brake_intent = r.BrakeWinningIntentSource,
                    speed_at_contact = MathF.Round(r.SpeedAtContactUnitsPerSec, 1),
                    shot_speed = r.FirstShotSpeedUnitsPerSec.HasValue ? MathF.Round(r.FirstShotSpeedUnitsPerSec.Value, 1) : (float?)null,
                    return_cover = r.ReturnToCoverTriggered,
                    lookat_interf = r.ExternalLookAtInterferenceShots
                }).ToList(),
                sample_damage_events = _damageEventSamples.Select(d => new
                {
                    id = d.EventId,
                    attacker_slot = d.AttackerSlot,
                    victim_slot = d.VictimSlot,
                    attacker_population = d.AttackerPopulation.ToString(),
                    victim_population = d.VictimPopulation.ToString(),
                    weapon = d.Weapon,
                    distance = d.Distance.HasValue ? MathF.Round(d.Distance.Value, 1) : (float?)null,
                    contact_tick = d.ContactTick,
                    shot_tick = d.ShotTick,
                    damage_tick = d.DamageTick,
                    damage = d.Damage,
                    hitgroup = d.Hitgroup,
                    damage_source = d.DamageSource.ToString(),
                    attribution_status = d.AttributionStatus.ToString(),
                    matched_shot_id = d.MatchedShotEventId,
                    collateral = d.IsCollateralVictim
                }).ToList(),
                sample_kill_events = _killEventSamples.Select(k => new
                {
                    id = k.EventId,
                    killer_slot = k.KillerSlot,
                    victim_slot = k.VictimSlot,
                    killer_population = k.KillerPopulation.ToString(),
                    victim_population = k.VictimPopulation.ToString(),
                    weapon = k.Weapon,
                    distance = k.Distance.HasValue ? MathF.Round(k.Distance.Value, 1) : (float?)null,
                    kill_tick = k.KillTick,
                    headshot = k.IsHeadshot,
                    damage_source = k.DamageSource.ToString(),
                    kill_type = k.KillType.ToString()
                }).ToList()
            };
        }
    }

    public string ExportAuditJson(string outputDir = @"E:\CS2_AI_Server\debug_logs")
    {
        Directory.CreateDirectory(outputDir);
        string path = Path.Combine(outputDir, $"duel_telemetry_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
        var summary = BuildSummarySnapshot();
        File.WriteAllText(path, JsonSerializer.Serialize(summary, CsBotJsonOptions.Indented));
        return path;
    }
}
