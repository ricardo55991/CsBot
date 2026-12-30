using System.Text.Json;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Tactics;
using CsBotManager.Serialization;

namespace CsBotManager.Utility;

public enum UtilityLifecycleState
{
    Reserved = 1,
    Equipped = 2,
    Released = 3,
    Detonated = 4,
    Expired = 5,
    Cancelled = 6,
    Unknown = 7
}

public sealed record UtilityReservation(
    string ReservationId,
    long RoundId,
    int ThrowerSlot,
    CsTeam ThrowerTeam,
    string UtilityKind,
    string TargetSectorId,
    float CreatedAt,
    float ExpiresAt,
    UtilityLifecycleState State,
    string CancelReason = "");

public sealed record ActiveUtilityEffect(
    int EntityId,
    long RoundId,
    string UtilityKind,
    CsTeam? OwnerTeam,
    int? OwnerSlot,
    float X,
    float Y,
    float Z,
    ResolvedSite ObservedSite,
    string SectorId,
    float DetonatedAt,
    float ExpectedExpiresAt,
    string? ReservationId = null,
    string? AttributionStatus = "EXACT_OWNER");

public readonly record struct UtilityTacticalReadout(
    bool UpdatePhysicalOcclusion,
    bool TriggersEnemyPressure,
    ResolvedSite Site,
    string Reason);

/// <summary>
/// Rastreia utilitárias pelo ciclo real CS2: Reserved -> Equipped -> Released -> Detonated -> Expired/Cancelled.
/// Reserva evita plano duplicado, mas NUNCA cria efeito espacial nem oclusão antes da detonação real observada (Item 17).
/// Smoke da própria equipe nunca dispara pressão falsa CT nem pivô TR (Item 20).
/// </summary>
public sealed class UtilityLifecycleTracker
{
    private readonly object _gate = new();
    private long _roundId = 1;
    private long _seq;
    private readonly Dictionary<string, UtilityReservation> _reservations = new(StringComparer.Ordinal);
    private readonly List<UtilityReservation> _releasedUnmatched = new();
    private readonly Dictionary<(string Kind, int EntityId), ActiveUtilityEffect> _activeEffects = new();
    private readonly HashSet<(string Kind, int EntityId)> _seenDetonations = new();

    public long TotalReservations { get; private set; }
    public long TotalReleased { get; private set; }
    public long TotalDetonated { get; private set; }
    public long TotalCancelled { get; private set; }

    public void ResetForRound(long roundId)
    {
        lock (_gate)
        {
            _roundId = roundId;
            _reservations.Clear();
            _releasedUnmatched.Clear();
            _activeEffects.Clear();
            _seenDetonations.Clear();
        }
    }

    public UtilityReservation? TryClaimReservation(
        int throwerSlot,
        CsTeam team,
        string utilityKind,
        string targetSectorId,
        float now,
        float ttlSeconds = 3.5f)
    {
        lock (_gate)
        {
            ExpireStaleLocked(now);
            bool alreadyReserved = _reservations.Values.Any(r =>
                r.RoundId == _roundId &&
                r.ThrowerTeam == team &&
                string.Equals(r.UtilityKind, utilityKind, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.TargetSectorId, targetSectorId, StringComparison.OrdinalIgnoreCase) &&
                r.State is UtilityLifecycleState.Reserved or UtilityLifecycleState.Equipped);

            if (alreadyReserved) return null;

            string id = $"util_{_roundId}_{Interlocked.Increment(ref _seq)}";
            var res = new UtilityReservation(
                id, _roundId, throwerSlot, team, utilityKind, targetSectorId, now, now + ttlSeconds, UtilityLifecycleState.Reserved);
            _reservations[id] = res;
            TotalReservations++;
            return res;
        }
    }

    public void MarkEquipped(string reservationId)
    {
        lock (_gate)
        {
            if (_reservations.TryGetValue(reservationId, out var cur) && cur.State == UtilityLifecycleState.Reserved)
            {
                _reservations[reservationId] = cur with { State = UtilityLifecycleState.Equipped };
            }
        }
    }

    public void CancelReservation(string reservationId, string reason)
    {
        lock (_gate)
        {
            if (_reservations.TryGetValue(reservationId, out var cur) &&
                cur.State is UtilityLifecycleState.Reserved or UtilityLifecycleState.Equipped)
            {
                _reservations[reservationId] = cur with { State = UtilityLifecycleState.Cancelled, CancelReason = reason };
                TotalCancelled++;
            }
        }
    }

    public void CancelPendingByThrower(int throwerSlot, string reason)
    {
        lock (_gate)
        {
            foreach (var kvp in _reservations.Where(k =>
                         k.Value.ThrowerSlot == throwerSlot &&
                         k.Value.State is UtilityLifecycleState.Reserved or UtilityLifecycleState.Equipped).ToList())
            {
                _reservations[kvp.Key] = kvp.Value with { State = UtilityLifecycleState.Cancelled, CancelReason = reason };
                TotalCancelled++;
            }
        }
    }

    public UtilityReservation? RecordGrenadeReleased(int throwerSlot, CsTeam throwerTeam, string weaponName, float now)
    {
        string kind = NormalizeUtilityKind(weaponName);
        lock (_gate)
        {
            ExpireStaleLocked(now);
            TotalReleased++;

            var match = _reservations.Values
                .Where(r => r.ThrowerSlot == throwerSlot &&
                            string.Equals(r.UtilityKind, kind, StringComparison.OrdinalIgnoreCase) &&
                            r.State is UtilityLifecycleState.Reserved or UtilityLifecycleState.Equipped)
                .OrderByDescending(r => r.CreatedAt)
                .FirstOrDefault();

            if (match != null)
            {
                var released = match with { State = UtilityLifecycleState.Released, ExpiresAt = now + 8.0f };
                _reservations[match.ReservationId] = released;
                _releasedUnmatched.Add(released);
                return released;
            }

            // Granada lançada por IA nativa / humano sem reserva prévia do plugin
            var adhoc = new UtilityReservation(
                $"adhoc_{_roundId}_{Interlocked.Increment(ref _seq)}",
                _roundId,
                throwerSlot,
                throwerTeam,
                kind,
                string.Empty,
                now,
                now + 8.0f,
                UtilityLifecycleState.Released);
            _releasedUnmatched.Add(adhoc);
            return adhoc;
        }
    }

    public ActiveUtilityEffect? RecordDetonated(
        int entityId,
        string utilityKind,
        int? ownerSlot,
        CsTeam? ownerTeam,
        float x, float y, float z,
        MapProfileManager? profile,
        float now,
        float defaultDurationSeconds = 18.0f)
    {
        string kind = NormalizeUtilityKind(utilityKind);
        lock (_gate)
        {
            var dedupKey = (kind, entityId);
            if (entityId > 0 && !_seenDetonations.Add(dedupKey))
            {
                return _activeEffects.TryGetValue(dedupKey, out var existing) ? existing : null;
            }

            // Associação segura apenas quando não há ambiguidade (ex: EventInfernoStartburn sem Userid)
            CsTeam? resolvedTeam = ownerTeam;
            int? resolvedSlot = ownerSlot;
            string? resolvedReservationId = null;
            string attributionStatus = (ownerTeam.HasValue && ownerSlot.HasValue) ? "EXACT_OWNER" : "UNATTRIBUTED";
            if (!resolvedTeam.HasValue || !resolvedSlot.HasValue)
            {
                var candidates = _releasedUnmatched
                    .Where(r => string.Equals(r.UtilityKind, kind, StringComparison.OrdinalIgnoreCase) &&
                                (now - r.CreatedAt) <= 6.0f &&
                                (!resolvedSlot.HasValue || r.ThrowerSlot == resolvedSlot.Value))
                    .ToList();
                if (candidates.Count == 1)
                {
                    resolvedTeam ??= candidates[0].ThrowerTeam;
                    resolvedSlot ??= candidates[0].ThrowerSlot;
                    resolvedReservationId = candidates[0].ReservationId;
                    attributionStatus = "UNIQUE_UNOWNED_CANDIDATE";
                    _releasedUnmatched.Remove(candidates[0]);
                }
                else
                {
                    attributionStatus = candidates.Count > 1 ? "AMBIGUOUS_MULTIPLE_CANDIDATES" : "UNATTRIBUTED_NO_CANDIDATE";
                }
            }
            else
            {
                var exact = _releasedUnmatched.FirstOrDefault(r =>
                    r.ThrowerSlot == resolvedSlot.Value &&
                    string.Equals(r.UtilityKind, kind, StringComparison.OrdinalIgnoreCase));
                if (exact != null)
                {
                    resolvedReservationId = exact.ReservationId;
                    _releasedUnmatched.Remove(exact);
                }
            }

            string sectorId = string.Empty;
            ResolvedSite site = ResolvedSite.Unknown;
            if (profile != null && profile.TryResolveAudioSectorAt(x, y, z, out var resolvedSector))
            {
                sectorId = resolvedSector.SectorId;
                site = MapSiteResolver.ResolveSiteCodeOnly(resolvedSector.AssociatedBomb);
            }

            var eff = new ActiveUtilityEffect(
                entityId, _roundId, kind, resolvedTeam, resolvedSlot,
                x, y, z, site, sectorId, now, now + defaultDurationSeconds,
                resolvedReservationId, attributionStatus);

            _activeEffects[(kind, entityId)] = eff;
            TotalDetonated++;
            return eff;
        }
    }

    public void RecordExpired(int entityId, string utilityKind)
    {
        string kind = NormalizeUtilityKind(utilityKind);
        lock (_gate)
        {
            _activeEffects.Remove((kind, entityId));
        }
    }

    public IReadOnlyList<ActiveUtilityEffect> GetActiveEffects(float now, string? kindFilter = null)
    {
        lock (_gate)
        {
            foreach (var k in _activeEffects.Where(kvp => kvp.Value.ExpectedExpiresAt <= now).Select(kvp => kvp.Key).ToList())
            {
                _activeEffects.Remove(k);
            }
            return _activeEffects.Values
                .Where(e => kindFilter == null || string.Equals(e.UtilityKind, kindFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    public bool IsSectorBlockedByOwnOrActiveUtility(string sectorId, CsTeam observerTeam, float now, string? utilityKind = null)
    {
        if (string.IsNullOrEmpty(sectorId)) return false;
        string? normKind = string.IsNullOrWhiteSpace(utilityKind) ? null : NormalizeUtilityKind(utilityKind);
        // UTL-02: Smoke ou molotov ativa no setor não bloqueia HE ou flashbang defensiva/ofensiva.
        if (normKind is "hegrenade" or "flashbang") return false;

        lock (_gate)
        {
            return _activeEffects.Values.Any(e =>
                e.ExpectedExpiresAt > now &&
                string.Equals(e.SectorId, sectorId, StringComparison.OrdinalIgnoreCase) &&
                (normKind == null || string.Equals(NormalizeUtilityKind(e.UtilityKind), normKind, StringComparison.OrdinalIgnoreCase)));
        }
    }

    /// <summary>
    /// Item 20: Separa oclusão física (afeta ambos os lados) de evidência tática.
    /// Smoke da própria equipe nunca confirma ataque inimigo; origem desconhecida não força "Meio".
    /// </summary>
    public static UtilityTacticalReadout EvaluateSmokeTacticalImpact(ActiveUtilityEffect effect, CsTeam observerTeam)
    {
        if (effect.OwnerTeam.HasValue && effect.OwnerTeam.Value == observerTeam)
        {
            return new UtilityTacticalReadout(true, false, effect.ObservedSite, "OwnTeamUtility_PhysicalOnly");
        }
        if (!effect.OwnerTeam.HasValue)
        {
            return new UtilityTacticalReadout(true, false, effect.ObservedSite, "UnknownOrigin_PhysicalOnly");
        }
        if (effect.ObservedSite is not (ResolvedSite.A or ResolvedSite.B))
        {
            return new UtilityTacticalReadout(true, false, effect.ObservedSite, $"NonBombSector({effect.ObservedSite})");
        }
        return new UtilityTacticalReadout(true, true, effect.ObservedSite, "HostileBombUtility");
    }

    private void ExpireStaleLocked(float now)
    {
        foreach (var kvp in _reservations.Where(k =>
                     k.Value.ExpiresAt <= now &&
                     k.Value.State is UtilityLifecycleState.Reserved or UtilityLifecycleState.Equipped).ToList())
        {
            _reservations[kvp.Key] = kvp.Value with { State = UtilityLifecycleState.Expired };
        }
        _releasedUnmatched.RemoveAll(r => r.ExpiresAt <= now);
    }

    public static string NormalizeUtilityKind(string? raw)
    {
        string s = (raw ?? string.Empty).Trim().ToLowerInvariant();
        if (s.Contains("smoke")) return "smoke";
        if (s.Contains("flash")) return "flashbang";
        if (s.Contains("molotov") || s.Contains("incgrenade") || s.Contains("inferno")) return "molotov";
        if (s.Contains("hegrenade")) return "hegrenade";
        if (s.Contains("decoy")) return "decoy";
        return s;
    }

    public string ExportAuditJson(string outputDir = @"E:\CS2_AI_Server\debug_logs")
    {
        Directory.CreateDirectory(outputDir);
        string path = Path.Combine(outputDir, $"utility_lifecycle_audit_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
        lock (_gate)
        {
            var payload = new
            {
                schema = "csbot.utility_lifecycle_audit.v1",
                generated_at_utc = DateTime.UtcNow.ToString("O"),
                data_nature = "REAL",
                round_id = _roundId,
                total_reservations = TotalReservations,
                total_released = TotalReleased,
                total_detonated = TotalDetonated,
                total_cancelled = TotalCancelled,
                active_effects_count = _activeEffects.Count
            };
            File.WriteAllText(path, JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
        }
        return path;
    }
}
