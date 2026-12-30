using System.Globalization;
using CsBotManager.Perception;

namespace CsBotManager.Utility;

public sealed record LineupTargetReference(
    string SectorId,
    float TargetX, float TargetY, float TargetZ,
    float MaxRadius2D,
    float SightlineFromX, float SightlineFromY, float SightlineFromZ,
    float SightlineToX, float SightlineToY, float SightlineToZ);

public sealed record FlashAllyObserverReference(
    float X, float Y, float Z, float Yaw, float Pitch);

public readonly record struct TacticalEffectEvaluation(
    bool Verified,
    string Detail);

/// <summary>
/// Avaliador canônico compartilhado entre calibração isolada e execução em partida real
/// para validar efeito tático de Smoke, Molotov/Incendiary e Flashbang (incluindo segurança de aliados).
/// </summary>
public static class UtilityLineupTacticalEvaluator
{
    public const float MaxSafeAllyBlindDurationSeconds = 0.75f;

    public static readonly IReadOnlyDictionary<string, LineupTargetReference> MirageTargets =
        new Dictionary<string, LineupTargetReference>(StringComparer.OrdinalIgnoreCase)
        {
            // Escada A (-540, -1443, -74) — bloqueia visão Escada/Jungle para Default A
            ["escada_a"] = new("escada_a", -540.6f, -1443.6f, -73.9f, 240f, -540f, -1300f, -10f, -632f, -2183f, -116f),
            // CT / Ticket A (-1020, -2489, -168) — bloqueia visão Ticket para Default A
            ["ct_a"] = new("ct_a", -1020.9f, -2489.1f, -168.0f, 260f, -1200f, -2550f, -104f, -632f, -2183f, -116f),
            // Caverna / Rampa A (-120, -1680, -168) — boca da rampa saindo para o bomb A
            ["caverna"] = new("caverna", -120.0f, -1680.0f, -168.0f, 320f, 200f, -1620f, -104f, -632f, -2183f, -116f),
            // Tapete / Apartamentos B (-1551, 697, -48) — janela/saída do tapete para o bomb B
            ["tapete_b"] = new("tapete_b", -1551.6f, 697.6f, -48.0f, 320f, -1350f, 700f, 16f, -1980f, 700f, 16f),
            // Mercado / Janela B (-1776, -622, -168) — bloqueia visão Mercado para Bomb B
            ["mercado"] = new("mercado", -1776.2f, -622.2f, -168.0f, 280f, -1820f, -780f, -104f, -1956f, 311f, -96f),
        };

    public static readonly IReadOnlyDictionary<string, FlashAllyObserverReference> MirageFlashObservers =
        new Dictionary<string, FlashAllyObserverReference>(StringComparer.OrdinalIgnoreCase)
        {
            ["tr_a_entry_flash_over_ramp"] = new(140f, -1580f, -168f, -168f, 0f),
            ["ct_a_support_flash_from_stairs"] = new(-480f, -2060f, -180f, 62f, 0f),
            ["ct_b_retake_flash_from_market"] = new(-1480f, 180f, -167f, 102f, 0f),
        };

    public static LineupTargetReference ResolveTarget(UtilityLineupEntry entry, MapProfileManager? mapProfileManager)
    {
        if (!string.IsNullOrWhiteSpace(entry.TargetSectorId) &&
            MirageTargets.TryGetValue(entry.TargetSectorId, out var r))
        {
            return r;
        }

        var cp = mapProfileManager?.FindChokepointByNameOrSynonym(entry.TargetSectorId);
        if (cp != null)
        {
            return new LineupTargetReference(
                cp.Id,
                cp.X, cp.Y, cp.Z,
                MathF.Max(220f, cp.Radius),
                cp.X - 200f, cp.Y, cp.Z + 64f,
                cp.X + 200f, cp.Y, cp.Z + 64f);
        }

        return new LineupTargetReference(
            entry.TargetSectorId,
            entry.ThrowOriginX, entry.ThrowOriginY, entry.ThrowOriginZ,
            260f,
            entry.ThrowOriginX, entry.ThrowOriginY, entry.ThrowOriginZ + 64f,
            entry.ThrowOriginX + 300f, entry.ThrowOriginY, entry.ThrowOriginZ + 64f);
    }

    public static TacticalEffectEvaluation EvaluateTacticalEffect(
        string kind,
        float x, float y, float z,
        float err2D, float dz, float distThrower2D,
        LineupTargetReference target,
        int alliesBlindedCount,
        float maxAllyBlindDuration)
    {
        string normKind = UtilityLifecycleTracker.NormalizeUtilityKind(kind);

        if (normKind == "smoke")
        {
            float segDist = PerceptionAndIntelService.DistancePointToSegment2D(
                x, y, target.SightlineFromX, target.SightlineFromY, target.SightlineToX, target.SightlineToY);
            bool blocksSightline = segDist <= 144.0f;
            bool withinRadius = err2D <= target.MaxRadius2D && MathF.Abs(dz) <= 130.0f;
            bool ok = withinRadius && blocksSightline;
            return new TacticalEffectEvaluation(
                ok,
                string.Create(CultureInfo.InvariantCulture, $"withinRadius={withinRadius}(err2D={err2D:F0}u/{target.MaxRadius2D:F0}u,dz={dz:F0}u), blocksSightline={blocksSightline}(segDist={segDist:F0}u)"));
        }

        if (normKind == "molotov")
        {
            bool withinFloor = err2D <= target.MaxRadius2D && MathF.Abs(dz) <= 110.0f;
            return new TacticalEffectEvaluation(
                withinFloor,
                string.Create(CultureInfo.InvariantCulture, $"floorFireInChokepoint={withinFloor}(err2D={err2D:F0}u/{target.MaxRadius2D:F0}u,dz={dz:F0}u)"));
        }

        if (normKind == "flashbang")
        {
            bool airPop = z >= target.TargetZ + 35.0f;
            bool inArea = err2D <= 480.0f;
            bool notSelfPop = distThrower2D >= 180.0f;
            bool allySafe = maxAllyBlindDuration < MaxSafeAllyBlindDurationSeconds;
            bool ok = airPop && inArea && notSelfPop && allySafe;
            return new TacticalEffectEvaluation(
                ok,
                string.Create(CultureInfo.InvariantCulture, $"airPop={airPop}(z={z:F0} vs floor={target.TargetZ:F0}), inArea={inArea}(err2D={err2D:F0}u), safeFromThrower={notSelfPop}(dist={distThrower2D:F0}u), allySafe={allySafe}(alliesBlinded={alliesBlindedCount},maxAllyBlind={maxAllyBlindDuration:F2}s)"));
        }

        bool fallbackInArea = err2D <= 400.0f;
        return new TacticalEffectEvaluation(fallbackInArea, string.Create(CultureInfo.InvariantCulture, $"genericArea={fallbackInArea}(err2D={err2D:F0}u)"));
    }
}
