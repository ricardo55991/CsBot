using System.Text.Json;
using System.Text.Json.Serialization;
using CounterStrikeSharp.API.Modules.Utils;

namespace CsBotManager.Utility;

public sealed class FlashBallisticModel
{
    [JsonPropertyName("schema")] public string Schema { get; set; } = "csbot.flash_ballistics.v1";
    [JsonPropertyName("data_nature")] public string DataNature { get; set; } = "INITIAL_ESTIMATE";
    [JsonPropertyName("initial_speed_stand")] public float InitialSpeedStand { get; set; } = 750.0f;
    [JsonPropertyName("initial_speed_crouch")] public float InitialSpeedCrouch { get; set; } = 750.0f;
    [JsonPropertyName("gravity")] public float Gravity { get; set; } = 320.0f;
    [JsonPropertyName("fuse_seconds")] public float FuseSeconds { get; set; } = 1.45f;
    [JsonPropertyName("launch_pitch_bias_deg")] public float LaunchPitchBiasDeg { get; set; } = -10.0f;
    [JsonPropertyName("launch_up_velocity_bonus")] public float LaunchUpVelocityBonus { get; set; } = 0.0f;
    [JsonPropertyName("sample_count")] public int SampleCount { get; set; }
    [JsonPropertyName("mean_error_3d")] public float MeanError3D { get; set; }
    [JsonPropertyName("max_error_3d")] public float MaxError3D { get; set; }
    [JsonPropertyName("mean_fuse_error_s")] public float MeanFuseErrorSeconds { get; set; }
    [JsonPropertyName("calibrated_at_utc")] public string CalibratedAtUtc { get; set; } = string.Empty;

    public bool IsCalibratedFromServer =>
        string.Equals(DataNature, "REAL_CALIBRATED", StringComparison.OrdinalIgnoreCase) && SampleCount >= 4;

    public static FlashBallisticModel LoadOrDefault(string? filePath)
    {
        if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<FlashBallisticModel>(File.ReadAllText(filePath));
                if (parsed != null && parsed.InitialSpeedStand > 200f && parsed.FuseSeconds > 0.5f)
                {
                    return parsed;
                }
            }
            catch { }
        }
        return new FlashBallisticModel();
    }
}

public readonly record struct FlashAllyStateSnapshot(
    int Slot,
    string Name,
    CsTeam Team,
    float OriginX,
    float OriginY,
    float OriginZ,
    float VelX,
    float VelY,
    float VelZ,
    float EyeYawDeg,
    float EyePitchDeg,
    bool IsDucked,
    bool StateReliable);

public readonly record struct FlashPredictedPop(
    float X,
    float Y,
    float Z,
    float FuseSeconds,
    string ModelDataNature,
    float UncertaintyRadiusUnits);

public sealed record FlashDecisionDiagSample(
    string CallerContext,
    string? LineupId,
    int ThrowerSlot,
    string Side,
    bool Approved,
    string ReasonCode,
    float ClosestAllyDist3D,
    float MaxAllyFacingDot,
    int ExposedAllyCount,
    bool CloseRisk,
    bool ConeRisk,
    bool AdvancingRisk,
    bool OcclusionProofBound,
    bool HasAllyWithinMaxDist);

public sealed record FlashSafetyEvaluation(
    bool Approved,
    string ReasonCode,
    string Detail,
    FlashPredictedPop PredictedPop,
    IReadOnlyList<int> PotentiallyExposedAllySlots,
    float ClosestAllyDist3D,
    float MaxAllyFacingDot,
    bool OcclusionProofAvailable);

public sealed class FlashSafetyAuditRecord
{
    public string TaskId { get; init; } = string.Empty;
    public string? LineupId { get; init; }
    public string CallerSource { get; init; } = string.Empty;
    public int ThrowerSlot { get; init; }
    public string Side { get; init; } = string.Empty;
    public float ThrowOriginX { get; init; }
    public float ThrowOriginY { get; init; }
    public float ThrowOriginZ { get; init; }
    public float ThrowYaw { get; init; }
    public float ThrowPitch { get; init; }
    public string ThrowType { get; init; } = "STAND";
    public float ThrownAt { get; init; }
    public string ModelDataNature { get; init; } = "INITIAL_ESTIMATE";
    public bool Approved { get; init; }
    public string DecisionReason { get; init; } = string.Empty;
    public float[] PredictedPop { get; init; } = Array.Empty<float>();
    public float PredictedFuseSeconds { get; init; }
    public float[]? ObservedPop { get; set; }
    public float? ObservedFuseSeconds { get; set; }
    public float? PredictionError3D { get; set; }
    public float? PredictionError2D { get; set; }
    public float? PredictionDz { get; set; }
    public float? FuseErrorSeconds { get; set; }
    public int[] PotentiallyExposedAllies { get; init; } = Array.Empty<int>();
    public List<int> ActuallyBlindedAllies { get; init; } = new();
    public Dictionary<int, float> AllyBlindDurationsBySlot { get; init; } = new();
    public Dictionary<int, float> EnemyBlindDurationsBySlot { get; init; } = new();
    public int EnemiesBlindedCount { get; set; }
    public float MaxEnemyBlindDuration { get; set; }
    public float MaxAllyBlindDuration { get; set; }
    public bool PolicyFalseNegative { get; set; }
}

/// <summary>
/// Política preventiva comum para TODOS os caminhos de flashbang (lineups, contextuais e suporte).
/// Invariantes obrigatórios:
/// 1) Nunca permite arremesso sem alvo geométrico válido (elimina fallback aimX == null);
/// 2) Nunca usa posição oculta de inimigos;
/// 3) Nunca usa NavMesh como prova suficiente de ausência de paredes;
/// 4) Sem prova confiável de oclusão, qualquer aliado dentro da zona de exposição aplica fail-safe (cancela);
/// 5) Registra previsão vs. observação real e falsos negativos pós-EventPlayerBlind.
/// </summary>
public sealed class FlashSafetyPolicy
{
    public const float MaxSafeAllyBlindDurationSeconds = 0.75f;
    public const float BlindMaxCheckDistanceUnits = 1650.0f;
    public const float HardCloseProximityUnits = 300.0f;
    public const float ExposedForwardDotThreshold = -0.08f;
    public const float ApproachingAllySpeedThreshold = 110.0f;
    public const float ApproachingAllyDistThreshold = 780.0f;
    public const float ApproachingAllyDotThreshold = -0.22f;

    private readonly object _gate = new();
    private readonly List<FlashSafetyAuditRecord> _auditRecords = new();
    private long _evaluationsTotal;
    private long _approvedTotal;
    private long _blockedTotal;
    private long _falseNegativesTotal;
    private readonly Dictionary<string, long> _blocksByReason = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _diagBreakdown = new(StringComparer.Ordinal);
    private readonly List<FlashDecisionDiagSample> _decisionSamples = new();

    public FlashBallisticModel Model { get; private set; }

    /// <summary>
    /// Delegate opcional de prova física confiável de oclusão (raytrace real do motor).
    /// Enquanto RayTrace nativo não estiver disponível/verificado, permanece null e a política opera em fail-safe conservador.
    /// </summary>
    public Func<float, float, float, float, float, float, bool?>? TryCheckReliableWallOcclusion { get; set; }

    public FlashSafetyPolicy(FlashBallisticModel? initialModel = null)
    {
        Model = initialModel ?? new FlashBallisticModel();
    }

    public void SetModel(FlashBallisticModel model)
    {
        lock (_gate)
        {
            Model = model ?? new FlashBallisticModel();
        }
    }

    public void ResetMetrics()
    {
        lock (_gate)
        {
            _auditRecords.Clear();
            _evaluationsTotal = 0;
            _approvedTotal = 0;
            _blockedTotal = 0;
            _falseNegativesTotal = 0;
            _blocksByReason.Clear();
            _diagBreakdown.Clear();
            _decisionSamples.Clear();
        }
    }

    private readonly record struct FlashBallisticParams(
        float StartX,
        float StartY,
        float StartZ,
        float Vx,
        float Vy,
        float Vz,
        float Gravity,
        FlashPredictedPop Pop);

    private FlashBallisticParams ComputeBallisticParams(
        float throwOriginX,
        float throwOriginY,
        float throwOriginZ,
        float throwPitchDeg,
        float throwYawDeg,
        string throwType,
        float throwerVelX = 0f,
        float throwerVelY = 0f,
        float throwerVelZ = 0f)
    {
        FlashBallisticModel m;
        lock (_gate) { m = Model; }

        bool isCrouch = string.Equals(throwType, "CROUCH", StringComparison.OrdinalIgnoreCase);
        float eyeZOffset = isCrouch ? 46.0f : 64.0f;
        float startX = throwOriginX;
        float startY = throwOriginY;
        float startZ = throwOriginZ + eyeZOffset;

        // CS2 adiciona viés vertical para cima no pitch efetivo de arremesso (~-10°), calibrável com amostras reais do servidor
        float effectivePitch = Math.Clamp(throwPitchDeg + m.LaunchPitchBiasDeg, -89.0f, 89.0f);
        float pitchRad = effectivePitch * (MathF.PI / 180.0f);
        float yawRad = throwYawDeg * (MathF.PI / 180.0f);

        float speed = isCrouch ? m.InitialSpeedCrouch : m.InitialSpeedStand;
        float cosPitch = MathF.Cos(pitchRad);
        float vx = MathF.Cos(yawRad) * cosPitch * speed + throwerVelX * 1.25f;
        float vy = MathF.Sin(yawRad) * cosPitch * speed + throwerVelY * 1.25f;
        float vz = -MathF.Sin(pitchRad) * speed + throwerVelZ * 1.25f + m.LaunchUpVelocityBonus;

        float t = Math.Max(0.4f, m.FuseSeconds);
        float popX = startX + vx * t;
        float popY = startY + vy * t;
        float popZ = startZ + vz * t - 0.5f * m.Gravity * t * t;

        // Sem raytrace real de paredes/piso, ampliamos o raio de incerteza quando o modelo ainda não está calibrado no servidor
        float uncertainty = m.IsCalibratedFromServer
            ? Math.Clamp(m.MeanError3D * 1.5f + 60.0f, 90.0f, 260.0f)
            : 200.0f;

        var pop = new FlashPredictedPop(popX, popY, popZ, t, m.DataNature, uncertainty);
        return new FlashBallisticParams(startX, startY, startZ, vx, vy, vz, m.Gravity, pop);
    }

    public FlashPredictedPop PredictFlashPop(
        float throwOriginX,
        float throwOriginY,
        float throwOriginZ,
        float throwPitchDeg,
        float throwYawDeg,
        string throwType,
        float throwerVelX = 0f,
        float throwerVelY = 0f,
        float throwerVelZ = 0f)
    {
        return ComputeBallisticParams(
            throwOriginX, throwOriginY, throwOriginZ,
            throwPitchDeg, throwYawDeg, throwType,
            throwerVelX, throwerVelY, throwerVelZ).Pop;
    }

    public FlashSafetyEvaluation Evaluate(
        int throwerSlot,
        CsTeam throwerTeam,
        bool hasValidGeometricTarget,
        float throwOriginX,
        float throwOriginY,
        float throwOriginZ,
        float throwPitchDeg,
        float throwYawDeg,
        string throwType,
        IReadOnlyList<FlashAllyStateSnapshot> teammates,
        float throwerVelX = 0f,
        float throwerVelY = 0f,
        float throwerVelZ = 0f,
        bool isPreValidatedLineup = false,
        string callerContext = "Unspecified",
        string? lineupId = null)
    {
        var bp = ComputeBallisticParams(
            throwOriginX, throwOriginY, throwOriginZ,
            throwPitchDeg, throwYawDeg, throwType,
            throwerVelX, throwerVelY, throwerVelZ);
        var pop = bp.Pop;

        bool occlusionVerifierBound = TryCheckReliableWallOcclusion != null;
        string sideLabel = throwerTeam == CsTeam.CounterTerrorist ? "CT" : "TR";

        bool flightPathVerifiedClear = false;
        bool earlyFlightWallHit = false;
        if (occlusionVerifierBound && hasValidGeometricTarget)
        {
            float t1 = pop.FuseSeconds * 0.333f;
            float t2 = pop.FuseSeconds * 0.667f;
            float p1x = bp.StartX + bp.Vx * t1;
            float p1y = bp.StartY + bp.Vy * t1;
            float p1z = bp.StartZ + bp.Vz * t1 - 0.5f * bp.Gravity * t1 * t1;
            float p2x = bp.StartX + bp.Vx * t2;
            float p2y = bp.StartY + bp.Vy * t2;
            float p2z = bp.StartZ + bp.Vz * t2 - 0.5f * bp.Gravity * t2 * t2;

            bool? s1 = TryCheckReliableWallOcclusion!(bp.StartX, bp.StartY, bp.StartZ, p1x, p1y, p1z);
            earlyFlightWallHit = s1 == true;
            bool? s2 = s1 == false ? TryCheckReliableWallOcclusion!(p1x, p1y, p1z, p2x, p2y, p2z) : s1;
            bool? s3 = s2 == false ? TryCheckReliableWallOcclusion!(p2x, p2y, p2z, pop.X, pop.Y, pop.Z) : s2;
            flightPathVerifiedClear = s1 == false && s2 == false && s3 == false;
        }

        if (!hasValidGeometricTarget)
        {
            return RecordDecision(false, "FLASH_MISSING_GEOMETRIC_TARGET",
                "Flash sem alvo geométrico explícito (fallback aimX==null proibido).",
                pop, Array.Empty<int>(), float.PositiveInfinity, -1f, occlusionVerifierBound,
                callerContext, lineupId, throwerSlot, sideLabel, false, false, false, false);
        }

        if (teammates == null)
        {
            return RecordDecision(false, "FLASH_UNRELIABLE_ALLY_STATE",
                "Lista de aliados indisponível (fail-safe).",
                pop, Array.Empty<int>(), float.PositiveInfinity, -1f, occlusionVerifierBound,
                callerContext, lineupId, throwerSlot, sideLabel, false, false, false, false);
        }

        var exposedSlots = new List<int>();
        float closestDist = float.PositiveInfinity;
        float maxDot = -1.0f;
        bool hadUnreliableAlly = false;
        bool hadUnprovenOcclusionRisk = false;
        bool hadSelfRisk = false;
        bool anyCloseRisk = false;
        bool anyConeRisk = false;
        bool anyAdvancingRisk = false;
        bool anyAllyWithinMaxDist = false;

        // Otimização conservadora: para lineups pré-validados com o modelo calibrado, ainda verificamos todos os aliados vivos com a mesma política
        float effCloseDist = HardCloseProximityUnits + (isPreValidatedLineup ? 0f : pop.UncertaintyRadiusUnits * 0.25f);
        float effMaxDist = BlindMaxCheckDistanceUnits + pop.UncertaintyRadiusUnits;

        foreach (var ally in teammates)
        {
            if (ally.Team != throwerTeam) continue;
            if (!ally.StateReliable)
            {
                hadUnreliableAlly = true;
                exposedSlots.Add(ally.Slot);
                continue;
            }

            bool isThrower = ally.Slot == throwerSlot;
            float eyeZ = ally.OriginZ + (ally.IsDucked ? 46.0f : 64.0f);

            // Projeção multi-amostra ao longo do fusível: t0 (agora), t1 (~60% do fusível), t2 (~95% próximo ao pop).
            float t1 = Math.Clamp(pop.FuseSeconds * 0.60f, 0.25f, 1.00f);
            float t2 = Math.Clamp(pop.FuseSeconds * 0.95f, 0.50f, 1.65f);
            float f1X = ally.OriginX + ally.VelX * t1;
            float f1Y = ally.OriginY + ally.VelY * t1;
            float f1Z = eyeZ + ally.VelZ * Math.Clamp(t1, 0f, 0.25f);
            float f2X = ally.OriginX + ally.VelX * t2;
            float f2Y = ally.OriginY + ally.VelY * t2;
            float f2Z = eyeZ + ally.VelZ * Math.Clamp(t2, 0f, 0.25f);

            float dx0 = pop.X - ally.OriginX;
            float dy0 = pop.Y - ally.OriginY;
            float dz0 = pop.Z - eyeZ;
            float dist0 = MathF.Sqrt(dx0 * dx0 + dy0 * dy0 + dz0 * dz0);

            float dx1 = pop.X - f1X;
            float dy1 = pop.Y - f1Y;
            float dz1 = pop.Z - f1Z;
            float dist1 = MathF.Sqrt(dx1 * dx1 + dy1 * dy1 + dz1 * dz1);

            float dx2 = pop.X - f2X;
            float dy2 = pop.Y - f2Y;
            float dz2 = pop.Z - f2Z;
            float dist2 = MathF.Sqrt(dx2 * dx2 + dy2 * dy2 + dz2 * dz2);

            float minDist = MathF.Min(dist0, MathF.Min(dist1, dist2));

            if (isThrower)
            {
                // Previne auto-cegueira do lançador quando o estouro previsto é perto demais, há parede no 1º terço do voo ou < 420u sem oclusão comprovada.
                if (minDist < 240.0f ||
                    (!isPreValidatedLineup && earlyFlightWallHit) ||
                    (!isPreValidatedLineup && minDist < 420.0f && !flightPathVerifiedClear))
                {
                    hadSelfRisk = true;
                    exposedSlots.Add(ally.Slot);
                    closestDist = MathF.Min(closestDist, minDist);
                }
                continue;
            }

            if (minDist < closestDist) closestDist = minDist;
            if (minDist > effMaxDist) continue;
            anyAllyWithinMaxDist = true;

            float yawRad = ally.EyeYawDeg * (MathF.PI / 180.0f);
            float pitchRad = ally.EyePitchDeg * (MathF.PI / 180.0f);
            float cosP = MathF.Cos(pitchRad);
            float fwdX = MathF.Cos(yawRad) * cosP;
            float fwdY = MathF.Sin(yawRad) * cosP;
            float fwdZ = -MathF.Sin(pitchRad);

            float inv0 = dist0 > 1e-3f ? 1.0f / dist0 : 0f;
            float dot0 = fwdX * (dx0 * inv0) + fwdY * (dy0 * inv0) + fwdZ * (dz0 * inv0);
            float inv2 = dist2 > 1e-3f ? 1.0f / dist2 : 0f;
            float dot2 = fwdX * (dx2 * inv2) + fwdY * (dy2 * inv2) + fwdZ * (dz2 * inv2);
            float facingDot = MathF.Max(dot0, dot2);
            if (facingDot > maxDot) maxDot = facingDot;

            float allySpeed2D = MathF.Sqrt(ally.VelX * ally.VelX + ally.VelY * ally.VelY);
            // Fail-safe físico (comprovado em partida real):
            // 1) A <= 415u sem oclusão comprovada, fade radial de costas no CS2 excede 0.75s mesmo com facingDot < -0.35;
            // 2) Aliado em movimento (>= 15 u/s) a <= 850u pode girar a mira durante o fusível de 1.625s e tomar flash >= 0.75s.
            bool closeRisk = (minDist <= effCloseDist && facingDot > -0.35f) ||
                             (!occlusionVerifierBound && minDist <= 415.0f);
            bool coneRisk = minDist <= effMaxDist && facingDot > ExposedForwardDotThreshold;
            bool advancingRisk = (allySpeed2D >= ApproachingAllySpeedThreshold &&
                                  minDist <= (ApproachingAllyDistThreshold + pop.UncertaintyRadiusUnits * 0.5f) &&
                                  facingDot > ApproachingAllyDotThreshold) ||
                                 (!occlusionVerifierBound && allySpeed2D >= 15.0f && minDist <= 850.0f);

            if (!closeRisk && !coneRisk && !advancingRisk)
            {
                continue;
            }
            if (closeRisk) anyCloseRisk = true;
            if (coneRisk) anyConeRisk = true;
            if (advancingRisk) anyAdvancingRisk = true;

            // Oclusão dupla: NUNCA usar NavMesh como prova!
            // Exige voo parabólico livre até pop E parede sólida em AMBOS (posição atual -> pop) e (posição prevista no pop -> pop).
            bool? wallOccludedNow = flightPathVerifiedClear
                ? TryCheckReliableWallOcclusion?.Invoke(ally.OriginX, ally.OriginY, eyeZ, pop.X, pop.Y, pop.Z)
                : null;
            bool? wallOccludedAtPop = (flightPathVerifiedClear && wallOccludedNow == true)
                ? TryCheckReliableWallOcclusion?.Invoke(f2X, f2Y, f2Z, pop.X, pop.Y, pop.Z)
                : wallOccludedNow;

            if (wallOccludedNow == true && wallOccludedAtPop == true)
            {
                continue;
            }

            if (wallOccludedNow == null || wallOccludedAtPop == null)
            {
                hadUnprovenOcclusionRisk = true;
            }

            exposedSlots.Add(ally.Slot);
        }

        if (hadUnreliableAlly)
        {
            return RecordDecision(false, "FLASH_UNRELIABLE_ALLY_STATE",
                "Estado de aliado não confiável na avaliação preventiva (fail-safe).",
                pop, exposedSlots, closestDist, maxDot, occlusionVerifierBound,
                callerContext, lineupId, throwerSlot, sideLabel, anyCloseRisk, anyConeRisk, anyAdvancingRisk, anyAllyWithinMaxDist);
        }

        if (hadSelfRisk)
        {
            return RecordDecision(false, "FLASH_SELF_BLIND_RISK",
                $"Estouro previsto próximo demais do lançador (minDist={closestDist:F0}u).",
                pop, exposedSlots, closestDist, maxDot, occlusionVerifierBound,
                callerContext, lineupId, throwerSlot, sideLabel, anyCloseRisk, anyConeRisk, anyAdvancingRisk, anyAllyWithinMaxDist);
        }

        if (exposedSlots.Count > 0)
        {
            string code = hadUnprovenOcclusionRisk
                ? "FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE"
                : "FLASH_ALLY_EXPOSED_PREVENTED";
            return RecordDecision(false, code,
                $"Aliado(s) [{string.Join(",", exposedSlots)}] exposto(s) (closest={closestDist:F0}u, maxDot={maxDot:F2}, occlProof={occlusionVerifierBound}, model={pop.ModelDataNature}).",
                pop, exposedSlots, closestDist, maxDot, occlusionVerifierBound,
                callerContext, lineupId, throwerSlot, sideLabel, anyCloseRisk, anyConeRisk, anyAdvancingRisk, anyAllyWithinMaxDist);
        }

        return RecordDecision(true, "APPROVED_SAFE",
            $"Nenhum aliado exposto (closest={(float.IsInfinity(closestDist) ? -1f : closestDist):F0}u, maxDot={maxDot:F2}, model={pop.ModelDataNature}).",
            pop, Array.Empty<int>(), closestDist, maxDot, occlusionVerifierBound,
            callerContext, lineupId, throwerSlot, sideLabel, anyCloseRisk, anyConeRisk, anyAdvancingRisk, anyAllyWithinMaxDist);
    }

    public FlashSafetyAuditRecord CreateAuditRecord(
        string taskId,
        string? lineupId,
        string callerSource,
        int throwerSlot,
        CsTeam team,
        float originX,
        float originY,
        float originZ,
        float yaw,
        float pitch,
        string throwType,
        float thrownAt,
        FlashSafetyEvaluation eval)
    {
        var rec = new FlashSafetyAuditRecord
        {
            TaskId = taskId,
            LineupId = lineupId,
            CallerSource = callerSource,
            ThrowerSlot = throwerSlot,
            Side = team == CsTeam.CounterTerrorist ? "CT" : "TR",
            ThrowOriginX = MathF.Round(originX, 1),
            ThrowOriginY = MathF.Round(originY, 1),
            ThrowOriginZ = MathF.Round(originZ, 1),
            ThrowYaw = MathF.Round(yaw, 1),
            ThrowPitch = MathF.Round(pitch, 1),
            ThrowType = throwType,
            ThrownAt = MathF.Round(thrownAt, 3),
            ModelDataNature = eval.PredictedPop.ModelDataNature,
            Approved = eval.Approved,
            DecisionReason = eval.ReasonCode,
            PredictedPop = new[] { MathF.Round(eval.PredictedPop.X, 1), MathF.Round(eval.PredictedPop.Y, 1), MathF.Round(eval.PredictedPop.Z, 1) },
            PredictedFuseSeconds = MathF.Round(eval.PredictedPop.FuseSeconds, 3),
            PotentiallyExposedAllies = eval.PotentiallyExposedAllySlots.ToArray()
        };

        lock (_gate)
        {
            _auditRecords.Add(rec);
            while (_auditRecords.Count > 256) _auditRecords.RemoveAt(0);
        }
        return rec;
    }

    public void RecordObservedDetonation(FlashSafetyAuditRecord? rec, float obsX, float obsY, float obsZ, float obsTime)
    {
        if (rec == null || rec.PredictedPop.Length < 3) return;
        float dx = obsX - rec.PredictedPop[0];
        float dy = obsY - rec.PredictedPop[1];
        float dz = obsZ - rec.PredictedPop[2];
        float err2D = MathF.Sqrt(dx * dx + dy * dy);
        float err3D = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        float obsFuse = obsTime - rec.ThrownAt;
        lock (_gate)
        {
            rec.ObservedPop = new[] { MathF.Round(obsX, 1), MathF.Round(obsY, 1), MathF.Round(obsZ, 1) };
            rec.ObservedFuseSeconds = MathF.Round(obsFuse, 3);
            rec.PredictionError2D = MathF.Round(err2D, 1);
            rec.PredictionError3D = MathF.Round(err3D, 1);
            rec.PredictionDz = MathF.Round(dz, 1);
            rec.FuseErrorSeconds = MathF.Round(obsFuse - rec.PredictedFuseSeconds, 3);
        }
    }

    public void RecordObservedAllyBlind(FlashSafetyAuditRecord? rec, int victimSlot, float blindDuration)
    {
        if (rec == null) return;
        lock (_gate)
        {
            if (!rec.ActuallyBlindedAllies.Contains(victimSlot))
            {
                rec.ActuallyBlindedAllies.Add(victimSlot);
            }
            float rounded = MathF.Round(blindDuration, 2);
            if (!rec.AllyBlindDurationsBySlot.TryGetValue(victimSlot, out float prevDur) || rounded > prevDur)
            {
                rec.AllyBlindDurationsBySlot[victimSlot] = rounded;
            }
            if (blindDuration > rec.MaxAllyBlindDuration)
            {
                rec.MaxAllyBlindDuration = rounded;
            }
            if (rec.Approved && blindDuration >= MaxSafeAllyBlindDurationSeconds && !rec.PolicyFalseNegative)
            {
                rec.PolicyFalseNegative = true;
                _falseNegativesTotal++;
            }
        }
    }

    public void RecordObservedEnemyBlind(FlashSafetyAuditRecord? rec, int victimSlot, float blindDuration)
    {
        if (rec == null) return;
        lock (_gate)
        {
            float rounded = MathF.Round(blindDuration, 2);
            bool isNew = !rec.EnemyBlindDurationsBySlot.ContainsKey(victimSlot);
            if (isNew || rounded > rec.EnemyBlindDurationsBySlot[victimSlot])
            {
                rec.EnemyBlindDurationsBySlot[victimSlot] = rounded;
            }
            if (isNew) rec.EnemiesBlindedCount++;
            if (rounded > rec.MaxEnemyBlindDuration) rec.MaxEnemyBlindDuration = rounded;
        }
    }

    internal IReadOnlyList<FlashSafetyAuditRecord> GetAuditRecordsSnapshot()
    {
        lock (_gate)
        {
            return _auditRecords.ToList();
        }
    }

    public object ExportTelemetrySnapshot()
    {
        lock (_gate)
        {
            var errSamples = _auditRecords.Where(r => r.PredictionError3D.HasValue).Select(r => r.PredictionError3D!.Value).ToList();
            return new
            {
                model_data_nature = Model.DataNature,
                model_calibrated_from_server = Model.IsCalibratedFromServer,
                model_sample_count = Model.SampleCount,
                evaluations_total = _evaluationsTotal,
                approved_total = _approvedTotal,
                blocked_total = _blockedTotal,
                false_negatives_total = _falseNegativesTotal,
                blocks_by_reason = new Dictionary<string, long>(_blocksByReason),
                diagnostic_breakdown = new Dictionary<string, long>(_diagBreakdown),
                decision_samples_count = _decisionSamples.Count,
                decision_samples = _decisionSamples.ToList(),
                observed_detonation_samples = errSamples.Count,
                mean_prediction_error_3d = errSamples.Count > 0 ? MathF.Round(errSamples.Average(), 1) : (float?)null,
                max_prediction_error_3d = errSamples.Count > 0 ? MathF.Round(errSamples.Max(), 1) : (float?)null,
                records = _auditRecords.ToList()
            };
        }
    }

    private FlashSafetyEvaluation RecordDecision(
        bool approved,
        string code,
        string detail,
        FlashPredictedPop pop,
        IReadOnlyList<int> exposed,
        float closestDist,
        float maxDot,
        bool occlusionProofAvailable,
        string callerContext,
        string? lineupId,
        int throwerSlot,
        string sideLabel,
        bool closeRisk,
        bool coneRisk,
        bool advancingRisk,
        bool hasAllyWithinMaxDist)
    {
        lock (_gate)
        {
            _evaluationsTotal++;
            if (approved)
            {
                _approvedTotal++;
                string appBucket = hasAllyWithinMaxDist ? "approved_ally_facing_away" : "approved_no_ally_in_range";
                _diagBreakdown[appBucket] = _diagBreakdown.TryGetValue(appBucket, out long ac) ? ac + 1 : 1;
            }
            else
            {
                _blockedTotal++;
                _blocksByReason[code] = _blocksByReason.TryGetValue(code, out long c) ? c + 1 : 1;
                int riskFlags = (closeRisk ? 1 : 0) + (coneRisk ? 1 : 0) + (advancingRisk ? 1 : 0);
                if (code == "FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE")
                {
                    string occBucket = occlusionProofAvailable
                        ? "blocked_occlusion_returned_null_or_unproven"
                        : "blocked_no_raytrace_verifier_bound";
                    _diagBreakdown[occBucket] = _diagBreakdown.TryGetValue(occBucket, out long oc) ? oc + 1 : 1;
                }
                string geomBucket = riskFlags switch
                {
                    0 => "blocked_non_geometry_reason",
                    1 when closeRisk => "blocked_close_proximity_only",
                    1 when coneRisk => "blocked_front_cone_only",
                    1 when advancingRisk => "blocked_advancing_ally_only",
                    _ => "blocked_multi_risk_geometry"
                };
                _diagBreakdown[geomBucket] = _diagBreakdown.TryGetValue(geomBucket, out long gc) ? gc + 1 : 1;
                if (closeRisk) _diagBreakdown["risk_flag_close"] = _diagBreakdown.TryGetValue("risk_flag_close", out long r1) ? r1 + 1 : 1;
                if (coneRisk) _diagBreakdown["risk_flag_cone"] = _diagBreakdown.TryGetValue("risk_flag_cone", out long r2) ? r2 + 1 : 1;
                if (advancingRisk) _diagBreakdown["risk_flag_advancing"] = _diagBreakdown.TryGetValue("risk_flag_advancing", out long r3) ? r3 + 1 : 1;
            }

            string callerBucket = $"caller_{callerContext}_{(approved ? "approved" : "blocked")}";
            _diagBreakdown[callerBucket] = _diagBreakdown.TryGetValue(callerBucket, out long cb) ? cb + 1 : 1;

            _decisionSamples.Add(new FlashDecisionDiagSample(
                CallerContext: callerContext,
                LineupId: lineupId,
                ThrowerSlot: throwerSlot,
                Side: sideLabel,
                Approved: approved,
                ReasonCode: code,
                ClosestAllyDist3D: float.IsInfinity(closestDist) ? -1f : MathF.Round(closestDist, 1),
                MaxAllyFacingDot: MathF.Round(maxDot, 3),
                ExposedAllyCount: exposed.Count,
                CloseRisk: closeRisk,
                ConeRisk: coneRisk,
                AdvancingRisk: advancingRisk,
                OcclusionProofBound: occlusionProofAvailable,
                HasAllyWithinMaxDist: hasAllyWithinMaxDist));
            while (_decisionSamples.Count > 128) _decisionSamples.RemoveAt(0);
        }
        return new FlashSafetyEvaluation(approved, code, detail, pop, exposed, closestDist, maxDot, occlusionProofAvailable);
    }
}
