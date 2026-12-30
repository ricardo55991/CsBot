using System.Collections.Concurrent;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Utility;
using CsBotManager.Serialization;

namespace CsBotManager.Perception;

public enum AudioCueKind
{
    Footstep = 1,
    WeaponFire = 2,
    DamageHeard = 3,
    GrenadeDetonation = 4
}

public readonly record struct AudioCue(
    long RoundId,
    int ListenerSlot,
    CsTeam ListenerTeam,
    CsTeam SourceTeam,
    string HeardSectorId,
    GroundOrigin EstimatedOrigin,
    AudioCueKind Kind,
    float HeardAt,
    float ExpiresAt,
    float Confidence,
    bool IsSharedCallout);

public readonly record struct VisualContactRecord(
    long RoundId,
    int ObserverSlot,
    int TargetSlot,
    WorldAimPoint AimPoint,
    GroundOrigin TargetGround,
    string SectorId,
    int ObservedAtTick,
    float ObservedAtTime);

public readonly record struct SmokeCloudSnapshot(
    int EntityId,
    float X,
    float Y,
    float Z,
    float Radius,
    float ExpiresAt);

public enum PerceptionOutcomeKind
{
    None = 0,
    VisualConfirmed = 1,
    YieldToNativeCombat = 2,
    AudioInvestigation = 3
}

public readonly record struct PerObserverPerceptionSample(
    int ObserverSlot,
    int CandidateSlot,
    bool ObserverBlind,
    bool VisualConfirmed,
    bool SpottedBySlotBit,
    bool SpottedByIndexMinusOneBit,
    bool OccludedBySmoke,
    float YawDiffDeg,
    float Distance3D,
    PerceptionOutcomeKind Decision,
    WorldAimPoint? ResolvedAimPoint,
    AudioCue? AudioFallbackCue);

/// <summary>
/// Memória sensorial e de inteligência isolada por (round, observador/ouvinte, time).
/// Implementa os Itens 01, 03 e 04 e o Ajuste Obrigatório: PERCEPÇÃO.
/// </summary>
public sealed class PerceptionAndIntelService
{
    public const float DefaultSmokeRadiusUnits = 144.0f;
    public const float FootstepAudibleRangeUnits = 1100.0f;
    public const float LoudFireAudibleRangeUnits = 2500.0f;
    public const float SuppressedFireAudibleRangeUnits = 950.0f;
    public const float VisualFovHalfAngleDeg = 55.0f;

    private readonly object _gate = new();
    private long _roundId = 1;
    private readonly Dictionary<int, float> _blindUntilBySlot = new();
    private readonly Dictionary<(int ObserverSlot, int TargetSlot), VisualContactRecord> _lastVisualByObserver = new();
    private readonly Dictionary<int, List<AudioCue>> _audioCuesByListener = new();
    private readonly Dictionary<int, SmokeCloudSnapshot> _activeSmokes = new();
    private readonly Dictionary<int, (CsTeam Team, string Name)> _slotOwnerBySlot = new();
    private readonly Dictionary<int, int> _observerLifeIdBySlot = new();
    private readonly Dictionary<(int ObserverSlot, int LifeId), int> _lastConfirmedVisualTargetByObserver = new();
    private readonly Dictionary<int, (int AttackerSlot, float Time)> _recentAttackerByVictim = new();
    private long _targetSwitchesTotal;
    private long _targetSwitchesHysteresisPrevented;
    public const float SwitchHysteresisMargin = 140.0f;
    public const float UrgentAttackerWindowSeconds = 0.60f;
    public const float AudioDedupeWindowSeconds = 0.35f;

    public int NotifyObserverSpawn(int slot)
    {
        lock (_gate)
        {
            int next = _observerLifeIdBySlot.GetValueOrDefault(slot) + 1;
            _observerLifeIdBySlot[slot] = next;
            _lastConfirmedVisualTargetByObserver.Remove((slot, next - 1));
            _recentAttackerByVictim.Remove(slot);
            return next;
        }
    }

    public void RecordRecentAttackerDamage(int victimSlot, int attackerSlot, float now)
    {
        lock (_gate)
        {
            _recentAttackerByVictim[victimSlot] = (attackerSlot, now);
        }
    }

    public static int SelectTargetWithHysteresis(
        IReadOnlyList<(int TargetSlot, float Score)> confirmedCandidates,
        int? previousTargetSlot,
        int? urgentAttackerSlot,
        out bool switchPreventedByHysteresis,
        float switchMargin = SwitchHysteresisMargin)
    {
        switchPreventedByHysteresis = false;
        if (confirmedCandidates.Count == 0) return -1;

        var best = confirmedCandidates[0];
        for (int i = 1; i < confirmedCandidates.Count; i++)
        {
            if (confirmedCandidates[i].Score < best.Score)
                best = confirmedCandidates[i];
        }
        if (urgentAttackerSlot.HasValue)
        {
            var urgent = confirmedCandidates.FirstOrDefault(c => c.TargetSlot == urgentAttackerSlot.Value);
            if (urgent.TargetSlot == urgentAttackerSlot.Value)
            {
                return urgent.TargetSlot;
            }
        }

        if (previousTargetSlot.HasValue)
        {
            int idx = -1;
            for (int i = 0; i < confirmedCandidates.Count; i++)
            {
                if (confirmedCandidates[i].TargetSlot == previousTargetSlot.Value) { idx = i; break; }
            }
            if (idx >= 0)
            {
                var current = confirmedCandidates[idx];
                if (best.TargetSlot != current.TargetSlot && (best.Score + switchMargin) >= current.Score)
                {
                    switchPreventedByHysteresis = true;
                    return current.TargetSlot;
                }
            }
        }

        return best.TargetSlot;
    }

    // Instrumentação real de SpottedByMask em CS2
    private long _maskCheckedSamples;
    private long _maskSlotBitHits;
    private long _maskIndexMinusOneBitHits;
    private long _maskBothMismatchHits;
    private long _nativeVisibleYieldCount;
    private long _visualConfirmedCount;
    private long _smokeOccludedCount;
    private long _blindBlockedCount;

    public void ResetForRound(long roundId)
    {
        lock (_gate)
        {
            _roundId = roundId;
            _blindUntilBySlot.Clear();
            _lastVisualByObserver.Clear();
            _audioCuesByListener.Clear();
            _activeSmokes.Clear();
            _slotOwnerBySlot.Clear();
            _lastConfirmedVisualTargetByObserver.Clear();
            _recentAttackerByVictim.Clear();
            foreach (var s in _observerLifeIdBySlot.Keys.ToList()) _observerLifeIdBySlot[s]++;
        }
    }

    public void EnsureSlotIdentity(int slot, CsTeam team, string name)
    {
        lock (_gate)
        {
            if (_slotOwnerBySlot.TryGetValue(slot, out var prev) &&
                (prev.Team != team || !string.Equals(prev.Name, name, StringComparison.Ordinal)))
            {
                _blindUntilBySlot.Remove(slot);
                _audioCuesByListener.Remove(slot);
                foreach (var k in _lastVisualByObserver.Keys.Where(k => k.ObserverSlot == slot || k.TargetSlot == slot).ToList())
                {
                    _lastVisualByObserver.Remove(k);
                }
            }
            _slotOwnerBySlot[slot] = (team, name);
        }
    }

    public void RecordBlind(int victimSlot, float durationSeconds, float now)
    {
        if (durationSeconds <= 0.1f) return;
        lock (_gate)
        {
            float until = now + Math.Min(durationSeconds, 6.0f);
            if (!_blindUntilBySlot.TryGetValue(victimSlot, out float cur) || until > cur)
            {
                _blindUntilBySlot[victimSlot] = until;
            }
        }
    }

    public void RegisterSmokeDetonated(int entityId, float x, float y, float z, float now, float durationSeconds = 18.0f)
    {
        lock (_gate)
        {
            _activeSmokes[entityId] = new SmokeCloudSnapshot(entityId, x, y, z, DefaultSmokeRadiusUnits, now + durationSeconds);
        }
    }

    public void RegisterSmokeExpired(int entityId)
    {
        lock (_gate)
        {
            _activeSmokes.Remove(entityId);
        }
    }

    public bool IsObserverBlind(int slot, float flashDurationProp, float now)
    {
        if (flashDurationProp > 0.35f) return true;
        lock (_gate)
        {
            return _blindUntilBySlot.TryGetValue(slot, out float until) && now < until;
        }
    }

    /// <summary>
    /// Registra um evento sonoro apenas para os ouvintes elegíveis no raio audível no instante do evento.
    /// Nunca revela o jogador que emitiu o som para quem está fora do alcance ou do time sem ouvir.
    /// </summary>
    public void RecordSoundForEligibleListeners(
        int sourceSlot,
        CsTeam sourceTeam,
        GroundOrigin sourceOrigin,
        string sectorId,
        AudioCueKind kind,
        float audibleRangeUnits,
        float now,
        IEnumerable<(int Slot, CsTeam Team, GroundOrigin Origin)> aliveListeners,
        float ttlSeconds = 3.5f,
        GroundOrigin? storedAnchorOrigin = null)
    {
        if (sourceTeam != CsTeam.CounterTerrorist && sourceTeam != CsTeam.Terrorist) return;
        var cueOrigin = storedAnchorOrigin ?? sourceOrigin;

        lock (_gate)
        {
            long rId = _roundId;
            float rangeSq = audibleRangeUnits * audibleRangeUnits;
            foreach (var listener in aliveListeners)
            {
                if (listener.Slot == sourceSlot) continue;
                float dx = sourceOrigin.X - listener.Origin.X;
                float dy = sourceOrigin.Y - listener.Origin.Y;
                float dz = sourceOrigin.Z - listener.Origin.Z;
                float distSq = dx * dx + dy * dy + dz * dz;
                if (distSq > rangeSq) continue;

                float dist = MathF.Sqrt(distSq);
                float conf = Math.Clamp(1.0f - (dist / Math.Max(1.0f, audibleRangeUnits)) * 0.65f, 0.25f, 0.95f);

                if (!_audioCuesByListener.TryGetValue(listener.Slot, out var list))
                {
                    list = new List<AudioCue>(16);
                    _audioCuesByListener[listener.Slot] = list;
                }
                list.RemoveAll(c => c.ExpiresAt <= now);
                list.Add(new AudioCue(
                    rId,
                    listener.Slot,
                    listener.Team,
                    sourceTeam,
                    sectorId,
                    cueOrigin,
                    kind,
                    now,
                    now + ttlSeconds,
                    conf,
                    IsSharedCallout: false));
            }
        }
    }

    /// <summary>
    /// Propaga uma informação legítima (visual confirmada ou sonora) para aliados no mesmo time
    /// com atraso humano plausível, sem atualizar posição após a fonte sair.
    /// </summary>
    public void RecordTeamAudioCueDirect(AudioCue cue)
    {
        lock (_gate)
        {
            if (!_audioCuesByListener.TryGetValue(cue.ListenerSlot, out var list))
            {
                list = new List<AudioCue>(16);
                _audioCuesByListener[cue.ListenerSlot] = list;
            }
            list.Add(cue);
        }
    }

    public IReadOnlyList<AudioCue> GetFreshHostileAudioCues(int listenerSlot, CsTeam listenerTeam, float now)
    {
        lock (_gate)
        {
            if (!_audioCuesByListener.TryGetValue(listenerSlot, out var list))
                return Array.Empty<AudioCue>();
            list.RemoveAll(c => c.ExpiresAt <= now || c.RoundId != _roundId);
            var result = new List<AudioCue>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                var c = list[i];
                if (c.SourceTeam != listenerTeam && c.HeardAt <= now)
                {
                    result.Add(c);
                }
            }
            // Insertion sort estável em ordem decrescente de HeardAt (preserva ordem original em empates)
            for (int i = 1; i < result.Count; i++)
            {
                var key = result[i];
                int j = i - 1;
                while (j >= 0 && result[j].HeardAt < key.HeardAt)
                {
                    result[j + 1] = result[j];
                    j--;
                }
                result[j + 1] = key;
            }
            return result;
        }
    }

    /// <summary>
    /// Propaga um callout compartilhado DE SETOR (sem posição exata do inimigo) para aliados no mesmo time
    /// com atraso humano calibrável (Frente D / Ajuste B).
    /// </summary>
    public void PropagateDelayedSectorCallout(
        int callerSlot,
        CsTeam callerTeam,
        CsTeam sourceTeam,
        string sectorId,
        GroundOrigin sectorAnchorOnly,
        AudioCueKind kind,
        IEnumerable<int> teammateSlots,
        float now,
        TacticalUtilityTuningConfig? tuning = null)
    {
        var cfg = tuning ?? TacticalUtilityTuningConfig.Default;
        float delayedAt = now + cfg.AudioSharedCalloutDelaySeconds;
        lock (_gate)
        {
            foreach (int slot in teammateSlots)
            {
                if (slot == callerSlot) continue;
                if (!_audioCuesByListener.TryGetValue(slot, out var list))
                {
                    list = new List<AudioCue>(16);
                    _audioCuesByListener[slot] = list;
                }
                list.RemoveAll(c => c.ExpiresAt <= now || c.RoundId != _roundId);
                list.Add(new AudioCue(
                    _roundId,
                    slot,
                    callerTeam,
                    sourceTeam,
                    sectorId,
                    sectorAnchorOnly,
                    kind,
                    delayedAt,
                    delayedAt + cfg.AudioClusterWindowSeconds,
                    Confidence: 0.55f,
                    IsSharedCallout: true));
            }
        }
    }

    /// <summary>
    /// Agrega evidências sonoras e visuais LEGÍTIMAS de um setor (sem wallhack e sem vazar coordenadas ocultas).
    /// NÃO trata múltiplos passos como prova automática de múltiplos adversários (Ajuste B).
    /// </summary>
    public SectorAudioPressureAssessment EvaluateSectorAudioPressure(
        CsTeam observerTeam,
        string sectorId,
        string site,
        IReadOnlyDictionary<int, GroundOrigin> listenerOriginsBySlot,
        float now,
        bool hasOtherSitePressureRecent,
        TacticalUtilityTuningConfig? tuning = null)
    {
        var cfg = tuning ?? TacticalUtilityTuningConfig.Default;
        var relevantCues = new List<AudioCue>();
        bool hasVisual = false;

        lock (_gate)
        {
            foreach (var kvp in _audioCuesByListener)
            {
                if (!listenerOriginsBySlot.ContainsKey(kvp.Key)) continue;
                kvp.Value.RemoveAll(c => c.ExpiresAt <= now || c.RoundId != _roundId);
                foreach (var c in kvp.Value)
                {
                    if (c.ListenerTeam != observerTeam || c.SourceTeam == observerTeam) continue;
                    if (c.HeardAt > now || (now - c.HeardAt) > cfg.AudioClusterWindowSeconds) continue;
                    if (!string.Equals(c.HeardSectorId, sectorId, StringComparison.OrdinalIgnoreCase)) continue;
                    relevantCues.Add(c);
                }
            }

            foreach (var kvp in _lastVisualByObserver)
            {
                if (!listenerOriginsBySlot.ContainsKey(kvp.Key.ObserverSlot)) continue;
                var rec = kvp.Value;
                if (rec.RoundId != _roundId) continue;
                if ((now - rec.ObservedAtTime) > cfg.RecentVisualThreatSeconds) continue;
                if (string.Equals(rec.SectorId, sectorId, StringComparison.OrdinalIgnoreCase))
                {
                    hasVisual = true;
                    break;
                }
            }
        }

        if (relevantCues.Count == 0 && !hasVisual)
        {
            return new SectorAudioPressureAssessment(
                sectorId, site, 0, 0, float.PositiveInfinity, false, false, 0f,
                AudioPressureLevel.None, "NoLegitimateEvidence");
        }

        // Estimativa conservadora de fontes distintas apenas por separação espaço-temporal real (sem ler sourceSlot!)
        var directCues = new List<AudioCue>(relevantCues.Count);
        bool hasUtilitySound = false;
        for (int i = 0; i < relevantCues.Count; i++)
        {
            var c = relevantCues[i];
            if (c.IsSharedCallout) continue;
            directCues.Add(c);
            if (c.Kind == AudioCueKind.GrenadeDetonation) hasUtilitySound = true;
        }
        // Insertion sort estável em ordem crescente de HeardAt (uma única ordenação, preservando empates)
        for (int i = 1; i < directCues.Count; i++)
        {
            var key = directCues[i];
            int j = i - 1;
            while (j >= 0 && directCues[j].HeardAt > key.HeardAt)
            {
                directCues[j + 1] = directCues[j];
                j--;
            }
            directCues[j + 1] = key;
        }
        var clusters = new List<(float X, float Y, float LastAt)>();
        float closestDist = float.PositiveInfinity;

        // T05: Deduplica cópias do mesmo evento sonoro ouvidas por múltiplos colegas em <= 0.35s
        // (1 atacante ouvido por 3 CTs conta como 1 fonte estimada, não 3!)
        var dedupedCues = new List<AudioCue>(directCues.Count);
        for (int i = 0; i < directCues.Count; i++)
        {
            var cue = directCues[i];
            if (listenerOriginsBySlot.TryGetValue(cue.ListenerSlot, out var lOrg))
            {
                float ddx = cue.EstimatedOrigin.X - lOrg.X;
                float ddy = cue.EstimatedOrigin.Y - lOrg.Y;
                float d = MathF.Sqrt(ddx * ddx + ddy * ddy);
                if (d < closestDist) closestDist = d;
            }

            bool isDuplicateFromOtherListener = false;
            for (int k = 0; k < dedupedCues.Count; k++)
            {
                var d = dedupedCues[k];
                if (MathF.Abs(cue.HeardAt - d.HeardAt) <= AudioDedupeWindowSeconds &&
                    string.Equals(cue.HeardSectorId, d.HeardSectorId, StringComparison.OrdinalIgnoreCase) &&
                    MathF.Sqrt(
                        (cue.EstimatedOrigin.X - d.EstimatedOrigin.X) * (cue.EstimatedOrigin.X - d.EstimatedOrigin.X) +
                        (cue.EstimatedOrigin.Y - d.EstimatedOrigin.Y) * (cue.EstimatedOrigin.Y - d.EstimatedOrigin.Y)) <= cfg.AudioDistinctSourceMinSepUnits)
                {
                    isDuplicateFromOtherListener = true;
                    break;
                }
            }
            if (!isDuplicateFromOtherListener)
            {
                dedupedCues.Add(cue);
            }
        }

        foreach (var cue in dedupedCues)
        {
            bool matchedExisting = false;
            for (int i = 0; i < clusters.Count; i++)
            {
                var cl = clusters[i];
                float dx = cue.EstimatedOrigin.X - cl.X;
                float dy = cue.EstimatedOrigin.Y - cl.Y;
                float sep = MathF.Sqrt(dx * dx + dy * dy);
                float dt = MathF.Abs(cue.HeardAt - cl.LastAt);
                // Agrupamento cinemático: 1 jogador a 250 u/s cobre no máximo MinSep + 250*dt;
                // fontes além desse envelope físico permanecem clusters distintos mesmo com dt > 0.5s.
                float maxSingleSourceReach = cfg.AudioDistinctSourceMinSepUnits + dt * 250.0f;
                if (sep <= maxSingleSourceReach)
                {
                    clusters[i] = (cue.EstimatedOrigin.X, cue.EstimatedOrigin.Y, MathF.Max(cl.LastAt, cue.HeardAt));
                    matchedExisting = true;
                    break;
                }
            }
            if (!matchedExisting)
            {
                clusters.Add((cue.EstimatedOrigin.X, cue.EstimatedOrigin.Y, cue.HeardAt));
            }
        }

        int estSources = Math.Max(dedupedCues.Count > 0 ? 1 : 0, clusters.Count);
        int cueCount = dedupedCues.Count;
        float avgConf = relevantCues.Count > 0 ? relevantCues.Average(c => c.Confidence) : (hasVisual ? 0.95f : 0f);

        AudioPressureLevel level;
        string reason;
        if (hasOtherSitePressureRecent && (estSources >= 2 || hasUtilitySound || hasVisual))
        {
            level = AudioPressureLevel.SuspectedFake;
            reason = "PressureDetectedOnBothSitesWithinAntiFakeWindow";
        }
        else if (estSources >= cfg.RushConfirmedDistinctSources || (hasVisual && estSources >= 2 && hasUtilitySound))
        {
            level = AudioPressureLevel.ConfirmedRush;
            reason = $"MultiEvidenceRush(estSrc={estSources},util={hasUtilitySound},vis={hasVisual})";
        }
        else if (hasVisual)
        {
            level = AudioPressureLevel.VisualConfirmedContact;
            reason = $"VisualContactConfirmed(estSrc={estSources})";
        }
        else if (estSources >= 2 && hasUtilitySound)
        {
            level = AudioPressureLevel.ProbablePressure;
            reason = $"MultiSourceAndUtility(estSrc={estSources})";
        }
        else if (estSources >= 2)
        {
            level = AudioPressureLevel.EstimatedMultiSource;
            reason = $"EstimatedDistinctClusters(estSrc={estSources})";
        }
        else if (cueCount >= cfg.SustainedSingleMinCueCount)
        {
            level = AudioPressureLevel.SustainedActivity;
            reason = $"SustainedActivitySingleCluster(cues={cueCount})";
        }
        else
        {
            level = AudioPressureLevel.IsolatedStep;
            reason = $"IsolatedCue(cues={cueCount})";
        }

        return new SectorAudioPressureAssessment(
            sectorId, site, cueCount, estSources, closestDist, hasUtilitySound, hasVisual,
            MathF.Round(avgConf, 2), level, reason);
    }

    public VisualContactRecord? GetLastVisualContact(int observerSlot, int targetSlot, float maxAgeSeconds, float now)
    {
        lock (_gate)
        {
            if (_lastVisualByObserver.TryGetValue((observerSlot, targetSlot), out var rec) &&
                rec.RoundId == _roundId &&
                (now - rec.ObservedAtTime) <= maxAgeSeconds)
            {
                return rec;
            }
            return null;
        }
    }

    public readonly record struct KnownLegitimateThreat(
        int TargetSlot,
        float X,
        float Y,
        float Z,
        string SectorId,
        float AgeSeconds);

    /// <summary>
    /// UTL-03: Retorna apenas ameaças inimigas legitimamente observadas visualmente por membros vivos
    /// da equipe dentro da janela maxAgeSeconds no round atual. Zero acesso a posições ocultas.
    /// </summary>
    public IReadOnlyList<KnownLegitimateThreat> GetTeamRecentLegitimateThreats(
        IReadOnlyCollection<int> aliveTeamSlots,
        float maxAgeSeconds,
        float now)
    {
        if (aliveTeamSlots == null || aliveTeamSlots.Count == 0)
            return Array.Empty<KnownLegitimateThreat>();

        lock (_gate)
        {
            Dictionary<int, VisualContactRecord>? bestByTarget = null;
            foreach (var kvp in _lastVisualByObserver)
            {
                if (!aliveTeamSlots.Contains(kvp.Key.ObserverSlot)) continue;
                var rec = kvp.Value;
                if (rec.RoundId != _roundId) continue;
                float age = now - rec.ObservedAtTime;
                if (age < -0.05f || age > maxAgeSeconds) continue;
                bestByTarget ??= new Dictionary<int, VisualContactRecord>();
                if (!bestByTarget.TryGetValue(rec.TargetSlot, out var prev) ||
                    rec.ObservedAtTime > prev.ObservedAtTime)
                {
                    bestByTarget[rec.TargetSlot] = rec;
                }
            }

            if (bestByTarget == null || bestByTarget.Count == 0)
                return Array.Empty<KnownLegitimateThreat>();

            var result = new List<KnownLegitimateThreat>(bestByTarget.Count);
            foreach (var rec in bestByTarget.Values)
            {
                result.Add(new KnownLegitimateThreat(
                    rec.TargetSlot,
                    rec.TargetGround.X,
                    rec.TargetGround.Y,
                    rec.TargetGround.Z,
                    rec.SectorId,
                    MathF.Max(0f, now - rec.ObservedAtTime)));
            }
            return result;
        }
    }

    public VisualContactRecord? GetMostRecentVisualContactByObserver(int observerSlot, float maxAgeSeconds, float now)
    {
        lock (_gate)
        {
            VisualContactRecord? best = null;
            foreach (var kvp in _lastVisualByObserver)
            {
                if (kvp.Key.ObserverSlot != observerSlot) continue;
                var rec = kvp.Value;
                if (rec.RoundId != _roundId) continue;
                if ((now - rec.ObservedAtTime) > maxAgeSeconds) continue;
                if (best == null || rec.ObservedAtTime > best.Value.ObservedAtTime)
                {
                    best = rec;
                }
            }
            return best;
        }
    }

    public void RecordVisualObservation(
        int observerSlot,
        int targetSlot,
        WorldAimPoint aimPoint,
        GroundOrigin targetGround,
        string sectorId,
        int tick,
        float now)
    {
        lock (_gate)
        {
            _lastVisualByObserver[(observerSlot, targetSlot)] = new VisualContactRecord(
                _roundId,
                observerSlot,
                targetSlot,
                aimPoint,
                targetGround,
                sectorId,
                tick,
                now);
        }
    }

    public bool IsSegmentOccludedByAnySmoke(
        float x1, float y1, float z1,
        float x2, float y2, float z2,
        float now)
    {
        float midZ = (z1 + z2) * 0.5f;
        lock (_gate)
        {
            if (_activeSmokes.Count == 0) return false;
            foreach (var s in _activeSmokes.Values)
            {
                if (s.ExpiresAt <= now) continue;
                if (MathF.Abs(s.Z - midZ) > 190.0f) continue;
                if (DistancePointToSegment2D(s.X, s.Y, x1, y1, x2, y2) <= s.Radius)
                {
                    return true;
                }
            }
        }
        return false;
    }

    public static float DistancePointToSegment2D(float px, float py, float x1, float y1, float x2, float y2)
    {
        float vx = x2 - x1;
        float vy = y2 - y1;
        float lenSq = vx * vx + vy * vy;
        if (lenSq <= 1e-4f)
        {
            float dx0 = px - x1;
            float dy0 = py - y1;
            return MathF.Sqrt(dx0 * dx0 + dy0 * dy0);
        }
        float t = Math.Clamp(((px - x1) * vx + (py - y1) * vy) / lenSq, 0.0f, 1.0f);
        float projX = x1 + t * vx;
        float projY = y1 + t * vy;
        float dx = px - projX;
        float dy = py - projY;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    public static bool IsBitSet(ReadOnlySpan<uint> mask, int bitIndex)
    {
        if (mask.IsEmpty || bitIndex < 0) return false;
        int idx = bitIndex / 32;
        int bit = bitIndex % 32;
        if (idx < 0 || idx >= mask.Length) return false;
        return (mask[idx] & (1u << bit)) != 0;
    }

    /// <summary>
    /// Função pura e determinística para avaliar UM candidato por UM observador (Item 01 + 02 + 04).
    /// Nunca aceita nativeVisible global como confirmação para todos os candidatos.
    /// </summary>
    public PerObserverPerceptionSample EvaluateCandidatePure(
        int observerSlot,
        CsTeam observerTeam,
        GroundOrigin observerOrigin,
        float observerYawDeg,
        bool observerBlind,
        int candidateSlot,
        GroundOrigin candidateOrigin,
        bool candidateDucked,
        bool spottedBySlotBit,
        bool spottedByIndexMinusOneBit,
        bool occludedBySmoke,
        string candidateSectorId,
        float now,
        int currentTick,
        bool preferHead = false)
    {
        float dx = candidateOrigin.X - observerOrigin.X;
        float dy = candidateOrigin.Y - observerOrigin.Y;
        float dz = candidateOrigin.Z - observerOrigin.Z;
        float dist3D = MathF.Sqrt(dx * dx + dy * dy + dz * dz);

        float targetYaw = MathF.Atan2(dy, dx) * (180.0f / MathF.PI);
        float diff = ((targetYaw - observerYawDeg + 540.0f) % 360.0f) - 180.0f;
        float absYawDiff = MathF.Abs(diff);

        Interlocked.Increment(ref _maskCheckedSamples);
        if (spottedBySlotBit) Interlocked.Increment(ref _maskSlotBitHits);
        if (spottedByIndexMinusOneBit) Interlocked.Increment(ref _maskIndexMinusOneBitHits);
        if (spottedBySlotBit != spottedByIndexMinusOneBit) Interlocked.Increment(ref _maskBothMismatchHits);

        if (observerBlind)
        {
            Interlocked.Increment(ref _blindBlockedCount);
        }
        if (occludedBySmoke)
        {
            Interlocked.Increment(ref _smokeOccludedCount);
        }

        // Apenas SpottedByMask confirmado no indivíduo (sem promover proximidade ou setor adjacente a visão!)
        bool hasSpotMask = spottedBySlotBit || spottedByIndexMinusOneBit;
        bool visualConfirmed = !observerBlind && !occludedBySmoke && hasSpotMask && absYawDiff <= VisualFovHalfAngleDeg && dist3D <= 3200.0f;

        if (visualConfirmed)
        {
            Interlocked.Increment(ref _visualConfirmedCount);
            WorldAimPoint aim = candidateOrigin.ToEnemyAimPoint(candidateDucked, preferHead);
            RecordVisualObservation(observerSlot, candidateSlot, aim, candidateOrigin, candidateSectorId, currentTick, now);
            return new PerObserverPerceptionSample(
                observerSlot,
                candidateSlot,
                observerBlind,
                true,
                spottedBySlotBit,
                spottedByIndexMinusOneBit,
                occludedBySmoke,
                absYawDiff,
                dist3D,
                PerceptionOutcomeKind.VisualConfirmed,
                aim,
                null);
        }

        return new PerObserverPerceptionSample(
            observerSlot,
            candidateSlot,
            observerBlind,
            false,
            spottedBySlotBit,
            spottedByIndexMinusOneBit,
            occludedBySmoke,
            absYawDiff,
            dist3D,
            PerceptionOutcomeKind.None,
            null,
            null);
    }

    /// <summary>
    /// Verifica de forma pura (sem mutar contadores, histórico visual ou histerese) se o observador possui
    /// confirmação visual legítima de algum inimigo via SpottedByMask, sem cegueira, sem oclusão por smoke
    /// e dentro do FOV visual configurado (zero conhecimento privilegiado).
    /// </summary>
    public bool HasConfirmedVisualEnemyThreatPure(
        CCSPlayerController observer,
        IReadOnlyList<CCSPlayerController> players,
        float now)
    {
        if (observer == null || !observer.IsValid || !observer.PawnIsAlive)
            return false;

        var obsPawn = observer.PlayerPawn.Value;
        var obsOriginRaw = obsPawn?.AbsOrigin;
        if (obsPawn == null || !obsPawn.IsValid || obsOriginRaw == null)
            return false;

        float flashProp = 0f;
        try { flashProp = obsPawn.FlashDuration; } catch { }
        if (IsObserverBlind(observer.Slot, flashProp, now))
            return false;

        float obsX = obsOriginRaw.X;
        float obsY = obsOriginRaw.Y;
        float obsZ = obsOriginRaw.Z;
        float obsYaw = obsPawn.EyeAngles?.Y ?? 0f;
        int idxMinusOne = (int)observer.Index - 1;

        for (int i = 0; i < players.Count; i++)
        {
            var cand = players[i];
            if (cand == null || !cand.IsValid || !cand.PawnIsAlive) continue;
            if (cand.Team == observer.Team) continue;
            if (cand.Team != CsTeam.CounterTerrorist && cand.Team != CsTeam.Terrorist) continue;

            var candPawn = cand.PlayerPawn.Value;
            var candOriginRaw = candPawn?.AbsOrigin;
            if (candPawn == null || !candPawn.IsValid || candOriginRaw == null) continue;

            bool hasSpotMask = false;
            try
            {
                var mask = candPawn.EntitySpottedState.SpottedByMask;
                hasSpotMask = IsBitSet(mask, observer.Slot) || (idxMinusOne >= 0 && IsBitSet(mask, idxMinusOne));
            }
            catch { }
            if (!hasSpotMask) continue;

            float dx = candOriginRaw.X - obsX;
            float dy = candOriginRaw.Y - obsY;
            float dz = candOriginRaw.Z - obsZ;
            float dist3D = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            if (dist3D > 3200.0f) continue;

            float targetYaw = MathF.Atan2(dy, dx) * (180.0f / MathF.PI);
            float diff = ((targetYaw - obsYaw + 540.0f) % 360.0f) - 180.0f;
            if (MathF.Abs(diff) > VisualFovHalfAngleDeg) continue;

            if (IsSegmentOccludedByAnySmoke(
                    obsX, obsY, obsZ + 64f,
                    candOriginRaw.X, candOriginRaw.Y, candOriginRaw.Z + 52f,
                    now))
                continue;

            return true;
        }

        return false;
    }

    public PerceptionOutcomeKind EvaluateObserverDecision(
        CCSPlayerController observer,
        IEnumerable<CCSPlayerController> players,
        MapProfileManager? mapProfile,
        float now,
        int currentTick,
        out PerObserverPerceptionSample? bestVisualSample,
        out AudioCue? bestAudioCue)
    {
        bestVisualSample = null;
        bestAudioCue = null;

        if (observer == null || !observer.IsValid || !observer.PawnIsAlive)
            return PerceptionOutcomeKind.None;

        var obsPawn = observer.PlayerPawn.Value;
        if (obsPawn?.AbsOrigin == null)
            return PerceptionOutcomeKind.None;

        EnsureSlotIdentity(observer.Slot, observer.Team, observer.PlayerName);

        float flashProp = 0f;
        try { flashProp = obsPawn.FlashDuration; } catch { }
        bool blind = IsObserverBlind(observer.Slot, flashProp, now);
        var obsOrigin = new GroundOrigin(obsPawn.AbsOrigin.X, obsPawn.AbsOrigin.Y, obsPawn.AbsOrigin.Z);
        float obsYaw = obsPawn.EyeAngles?.Y ?? 0f;
        bool nativeVisible = obsPawn.Bot?.IsEnemyVisible ?? false;

        var confirmedList = new List<(PerObserverPerceptionSample Sample, float Score)>();
        foreach (var cand in players)
        {
            if (cand == null || !cand.IsValid || !cand.PawnIsAlive) continue;
            if (cand.Team == observer.Team) continue;
            if (cand.Team != CsTeam.CounterTerrorist && cand.Team != CsTeam.Terrorist) continue;

            var candPawn = cand.PlayerPawn.Value;
            if (candPawn?.AbsOrigin == null) continue;

            EnsureSlotIdentity(cand.Slot, cand.Team, cand.PlayerName);
            var candOrigin = new GroundOrigin(candPawn.AbsOrigin.X, candPawn.AbsOrigin.Y, candPawn.AbsOrigin.Z);

            bool bitSlot = false;
            bool bitIdxMinusOne = false;
            try
            {
                var mask = candPawn.EntitySpottedState.SpottedByMask;
                bitSlot = IsBitSet(mask, observer.Slot);
                int idxMinusOne = (int)observer.Index - 1;
                bitIdxMinusOne = idxMinusOne >= 0 && IsBitSet(mask, idxMinusOne);
            }
            catch { }

            bool occluded = IsSegmentOccludedByAnySmoke(
                obsOrigin.X, obsOrigin.Y, obsOrigin.Z + 64f,
                candOrigin.X, candOrigin.Y, candOrigin.Z + 52f,
                now);

            bool candDucked = false;
            try { candDucked = (candPawn.Flags & 2u) != 0u; } catch { }

            string candSector = mapProfile?.FindChokepointAt(candOrigin.X, candOrigin.Y, candOrigin.Z)?.Id ?? string.Empty;

            var sample = EvaluateCandidatePure(
                observer.Slot,
                observer.Team,
                obsOrigin,
                obsYaw,
                blind,
                cand.Slot,
                candOrigin,
                candDucked,
                bitSlot,
                bitIdxMinusOne,
                occluded,
                candSector,
                now,
                currentTick);

            if (sample.VisualConfirmed)
            {
                float exposurePenalty = sample.Distance3D + sample.YawDiffDeg * 8.0f;
                confirmedList.Add((sample, exposurePenalty));
            }
        }

        if (confirmedList.Count > 0)
        {
            int chosenSlot;
            bool prevented;
            int? prevSlot = null;
            int? urgentSlot = null;
            lock (_gate)
            {
                int lifeId = _observerLifeIdBySlot.GetValueOrDefault(observer.Slot);
                if (_lastConfirmedVisualTargetByObserver.TryGetValue((observer.Slot, lifeId), out int p)) prevSlot = p;
                if (_recentAttackerByVictim.TryGetValue(observer.Slot, out var atk) && (now - atk.Time) <= UrgentAttackerWindowSeconds)
                {
                    urgentSlot = atk.AttackerSlot;
                }
                chosenSlot = SelectTargetWithHysteresis(
                    confirmedList.Select(x => (x.Sample.CandidateSlot, x.Score)).ToList(),
                    prevSlot, urgentSlot, out prevented);
                if (prevented) Interlocked.Increment(ref _targetSwitchesHysteresisPrevented);
                if (prevSlot.HasValue && prevSlot.Value != chosenSlot) Interlocked.Increment(ref _targetSwitchesTotal);
                _lastConfirmedVisualTargetByObserver[(observer.Slot, lifeId)] = chosenSlot;
            }
            bestVisualSample = confirmedList.First(x => x.Sample.CandidateSlot == chosenSlot).Sample;
            return PerceptionOutcomeKind.VisualConfirmed;
        }
        else
        {
            lock (_gate)
            {
                int lifeId = _observerLifeIdBySlot.GetValueOrDefault(observer.Slot);
                _lastConfirmedVisualTargetByObserver.Remove((observer.Slot, lifeId));
            }
        }

        // Invariante do Item 01: se IsEnemyVisible é true, mas SpottedByMask individual não confirmou quem,
        // NÃO escolhe inimigo atrás da parede — cede para a IA nativa conduzir o reflexo de combate.
        if (nativeVisible && !blind)
        {
            Interlocked.Increment(ref _nativeVisibleYieldCount);
            return PerceptionOutcomeKind.YieldToNativeCombat;
        }

        var cues = GetFreshHostileAudioCues(observer.Slot, observer.Team, now);
        if (cues.Count > 0)
        {
            bestAudioCue = cues[0];
            return PerceptionOutcomeKind.AudioInvestigation;
        }

        return PerceptionOutcomeKind.None;
    }

    public string ExportAuditJson(string outputDir = @"E:\CS2_AI_Server\debug_logs")
    {
        Directory.CreateDirectory(outputDir);
        string path = Path.Combine(outputDir, $"perception_audit_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
        var payload = new
        {
            schema = "csbot.perception_audit.v1",
            generated_at_utc = DateTime.UtcNow.ToString("O"),
            data_nature = "REAL",
            spotted_by_mask_checked_samples = Interlocked.Read(ref _maskCheckedSamples),
            spotted_by_slot_hits = Interlocked.Read(ref _maskSlotBitHits),
            spotted_by_index_minus_one_hits = Interlocked.Read(ref _maskIndexMinusOneBitHits),
            spotted_mask_slot_vs_index_mismatches = Interlocked.Read(ref _maskBothMismatchHits),
            visual_confirmed_count = Interlocked.Read(ref _visualConfirmedCount),
            native_visible_yield_count = Interlocked.Read(ref _nativeVisibleYieldCount),
            smoke_occluded_count = Interlocked.Read(ref _smokeOccludedCount),
            blind_blocked_count = Interlocked.Read(ref _blindBlockedCount),
            target_switches_total = Interlocked.Read(ref _targetSwitchesTotal),
            target_switches_hysteresis_prevented = Interlocked.Read(ref _targetSwitchesHysteresisPrevented)
        };
        File.WriteAllText(path, JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
        return path;
    }
}
