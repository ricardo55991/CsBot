using System.Text.Json;
using System.Text.Json.Serialization;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Tactics;

namespace CsBotManager.Utility;

public enum UtilityExecutionStage
{
    NavigateStandSpot = 1,
    WaitPreThrowAim = 2,
    ConfirmWeaponEquipped = 3,
    InjectThrow = 4,
    Complete = 5,
    Aborted = 6
}

public sealed class UtilityLineupEntry
{
    [JsonPropertyName("lineup_id")] public string LineupId { get; set; } = string.Empty;
    [JsonPropertyName("map_name")] public string MapName { get; set; } = "de_mirage";
    [JsonPropertyName("side")] public string Side { get; set; } = "CT";
    [JsonPropertyName("utility_kind")] public string UtilityKind { get; set; } = "smoke";
    [JsonPropertyName("target_sector_id")] public string TargetSectorId { get; set; } = string.Empty;
    [JsonPropertyName("target_site")] public string TargetSite { get; set; } = "A";
    [JsonPropertyName("throw_origin_x")] public float ThrowOriginX { get; set; }
    [JsonPropertyName("throw_origin_y")] public float ThrowOriginY { get; set; }
    [JsonPropertyName("throw_origin_z")] public float ThrowOriginZ { get; set; }
    [JsonPropertyName("throw_yaw")] public float ThrowYaw { get; set; }
    [JsonPropertyName("throw_pitch")] public float ThrowPitch { get; set; }
    [JsonPropertyName("origin_tolerance_units")] public float OriginToleranceUnits { get; set; } = 110f;
    [JsonPropertyName("throw_type")] public string ThrowType { get; set; } = "STAND";
    [JsonPropertyName("pre_throw_pause_seconds")] public float PreThrowPauseSeconds { get; set; } = 0.25f;
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    [JsonPropertyName("data_nature")] public string DataNature { get; set; } = "INFERRED";
    [JsonPropertyName("calibration_failure_reason")] public string CalibrationFailureReason { get; set; } = string.Empty;
    [JsonPropertyName("notes")] public string Notes { get; set; } = string.Empty;
}

public sealed class UtilityLineupFile
{
    [JsonPropertyName("map_name")] public string MapName { get; set; } = "de_mirage";
    [JsonPropertyName("schema")] public string Schema { get; set; } = "csbot.utility_lineups.v1";
    [JsonPropertyName("lineups")] public List<UtilityLineupEntry> Lineups { get; set; } = new();
}

/// <summary>
/// Token exclusivo de execução de arremesso por bot (Item 19).
/// Garante que apenas um controlador conduz o arremesso e confirma ActiveWeaponDef == ExpectedDefIndex
/// antes de acionar IN_ATTACK, evitando disparo acidental com rifle/faca ou timers cegos de "+attack".
/// </summary>
public sealed class UtilityThrowExecutionToken
{
    public string ReservationId { get; }
    public string? LineupId { get; }
    public int ThrowerSlot { get; }
    public int ExpectedDefIndex { get; }
    public UtilityExecutionStage Stage { get; private set; }
    public float StageStartedAt { get; private set; }
    public string AbortedReason { get; private set; } = string.Empty;

    public UtilityThrowExecutionToken(string reservationId, int throwerSlot, int expectedDefIndex, string? lineupId, float now)
    {
        ReservationId = reservationId;
        ThrowerSlot = throwerSlot;
        ExpectedDefIndex = expectedDefIndex;
        LineupId = lineupId;
        Stage = UtilityExecutionStage.WaitPreThrowAim;
        StageStartedAt = now;
    }

    public bool CanInjectAttack(int? activeWeaponDefIndex)
    {
        if (Stage == UtilityExecutionStage.Aborted || Stage == UtilityExecutionStage.Complete) return false;
        return UtilityLineupCatalog.IsWeaponDefMatchUtility(activeWeaponDefIndex, ExpectedDefIndex);
    }

    public void AdvanceTo(UtilityExecutionStage next, float now, string? reason = null)
    {
        Stage = next;
        StageStartedAt = now;
        if (!string.IsNullOrEmpty(reason)) AbortedReason = reason;
    }
}

/// <summary>
/// Catálogo estruturado de lineups por mapa/lado/setor com projeção vetorial de ThrowPitch/ThrowYaw (Item 19).
/// </summary>
public sealed class UtilityLineupCatalog
{
    private readonly List<UtilityLineupEntry> _entries = new();

    public IReadOnlyList<UtilityLineupEntry> Entries => _entries;

    public int LoadFromJsonFile(string filePath)
    {
        if (!File.Exists(filePath)) return 0;
        string raw = File.ReadAllText(filePath);
        var parsed = JsonSerializer.Deserialize<UtilityLineupFile>(raw);
        if (parsed?.Lineups == null) return 0;
        _entries.Clear();
        _entries.AddRange(parsed.Lineups);
        return _entries.Count;
    }

    public void LoadEntries(IEnumerable<UtilityLineupEntry> entries)
    {
        _entries.Clear();
        _entries.AddRange(entries);
    }

    public UtilityLineupEntry? FindBestLineup(
        string mapName,
        CsTeam team,
        string utilityKind,
        ResolvedSite site,
        string? sectorHint,
        float botX, float botY, float botZ,
        float maxOriginDistance = 550f)
    {
        string sideCode = team == CsTeam.CounterTerrorist ? "CT" : team == CsTeam.Terrorist ? "TR" : "";
        if (string.IsNullOrEmpty(sideCode)) return null;

        string kindNorm = UtilityLifecycleTracker.NormalizeUtilityKind(utilityKind);
        string hintNorm = MapSiteResolver.NormalizeToken(sectorHint);

        UtilityLineupEntry? best = null;
        float bestScore = float.MaxValue;

        foreach (var entry in _entries)
        {
            if (!entry.Enabled || !string.Equals(entry.DataNature, "REAL_VALIDATED", StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.Equals(entry.MapName, mapName, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.Equals(entry.Side, sideCode, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.Equals(UtilityLifecycleTracker.NormalizeUtilityKind(entry.UtilityKind), kindNorm, StringComparison.Ordinal)) continue;

            var entrySite = MapSiteResolver.ResolveSiteCodeOnly(entry.TargetSite);
            if (site != ResolvedSite.Unknown && entrySite != ResolvedSite.Unknown && entrySite != site) continue;

            float dx = entry.ThrowOriginX - botX;
            float dy = entry.ThrowOriginY - botY;
            float dz = entry.ThrowOriginZ - botZ;
            float dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            if (dist > maxOriginDistance) continue;

            float hintBonus = 0f;
            if (!string.IsNullOrEmpty(hintNorm) && MapSiteResolver.NormalizeToken(entry.TargetSectorId) == hintNorm)
            {
                hintBonus = -180f;
            }

            float score = dist + hintBonus;
            if (score < bestScore)
            {
                bestScore = score;
                best = entry;
            }
        }
        return best;
    }

    /// <summary>
    /// Converte ThrowOrigin + (ThrowPitch, ThrowYaw) em ponto 3D no mundo na distância fornecida (em graus Source2: pitch negativo = cima).
    /// </summary>
    public static (float LookX, float LookY, float LookZ) ComputeAimPointFromAngles(
        float eyeX, float eyeY, float eyeZ,
        float pitchDeg, float yawDeg,
        float projectionDistance = 600f)
    {
        float pitchRad = pitchDeg * MathF.PI / 180f;
        float yawRad = yawDeg * MathF.PI / 180f;
        float cp = MathF.Cos(pitchRad);
        float sp = MathF.Sin(pitchRad);
        float cy = MathF.Cos(yawRad);
        float sy = MathF.Sin(yawRad);

        // Em Source 2: forward = (cos(pitch)*cos(yaw), cos(pitch)*sin(yaw), -sin(pitch))
        float fx = cp * cy;
        float fy = cp * sy;
        float fz = -sp;

        return (
            eyeX + fx * projectionDistance,
            eyeY + fy * projectionDistance,
            eyeZ + fz * projectionDistance);
    }

    public static bool IsWeaponDefMatchUtility(int? activeDefIndex, int requestedDefIndex)
    {
        if (!activeDefIndex.HasValue) return false;
        if (activeDefIndex.Value == requestedDefIndex) return true;
        // Molotov (46) e Incendiary (48) são equivalentes no inventário CT/TR
        if ((requestedDefIndex == 46 || requestedDefIndex == 48) &&
            (activeDefIndex.Value == 46 || activeDefIndex.Value == 48))
        {
            return true;
        }
        return false;
    }
}
