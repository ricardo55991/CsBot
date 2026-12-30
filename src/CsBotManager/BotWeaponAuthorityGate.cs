using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace CsBotManager;

public sealed record BotWeaponSuppressionEvent(
    int BotSlot,
    int Tick,
    string WriterId,
    string Reason,
    bool IsCombatEmergency,
    string Detail);

public sealed record BotWeaponAuthorityAuditSnapshot(
    long ReadOnlyQueriesTotal,
    long WriteAttemptsAuthorized,
    long WriteAttemptsSuppressed,
    long CombatEmergenciesAuthorized,
    Dictionary<string, long> AuthorizedByWriter,
    Dictionary<string, long> SuppressedByWriter,
    IReadOnlyList<BotWeaponSuppressionEvent>? RecentSuppressions = null);

/// <summary>
/// AUTH-03: Fachada única de autorização de escrita de arma sobre os coordenadores existentes
/// (PositioningV4 TR, PositioningV4 CT e estado de utilitária/objetivo).
/// NÃO cria um segundo gerenciador de leases — apenas separa queries puras read-only
/// (CanExternalWriterModify) de tentativas reais de escrita (TryAuthorizeWrite) e consolida telemetria.
/// </summary>
public sealed class BotWeaponAuthorityGate
{
    public const int MaxRecentSuppressionEvents = 64;

    public Func<int, bool, bool>? CanTrV4ExternalWrite { get; set; }
    public Func<int, bool, bool>? CanCtV4ExternalWrite { get; set; }
    public Func<int, string, bool, bool>? TryAuthorizeV4ExternalWrite { get; set; }
    public Func<int, bool>? IsUtilityThrowOrBrakeLocked { get; set; }

    private long _readOnlyQueriesTotal;
    private long _writeAttemptsAuthorized;
    private long _writeAttemptsSuppressed;
    private long _combatEmergenciesAuthorized;
    private readonly ConcurrentDictionary<string, long> _authorizedByWriter = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _suppressedByWriter = new(StringComparer.Ordinal);
    private readonly object _suppressionLogGate = new();
    private readonly Queue<BotWeaponSuppressionEvent> _recentSuppressions = new();

    private void RecordSuppression(int botSlot, int tick, string writerId, string reason, bool isCombatEmergency, string detail)
    {
        lock (_suppressionLogGate)
        {
            while (_recentSuppressions.Count >= MaxRecentSuppressionEvents)
                _recentSuppressions.Dequeue();
            _recentSuppressions.Enqueue(new BotWeaponSuppressionEvent(
                botSlot, tick, writerId, reason, isCombatEmergency, detail ?? string.Empty));
        }
    }

    /// <summary>
    /// Consulta pura (sem efeitos colaterais, NÃO incrementa contadores de supressão nos leases V4).
    /// Sempre retorna true em emergência de combate (isCombatEmergency == true).
    /// </summary>
    public bool CanExternalWriterModify(int botSlot, string writerId, bool isCombatEmergency)
    {
        Interlocked.Increment(ref _readOnlyQueriesTotal);
        if (isCombatEmergency)
            return true;

        if (IsUtilityThrowOrBrakeLocked?.Invoke(botSlot) == true)
            return false;

        bool trOk = CanTrV4ExternalWrite == null || CanTrV4ExternalWrite(botSlot, false);
        if (!trOk) return false;

        bool ctOk = CanCtV4ExternalWrite == null || CanCtV4ExternalWrite(botSlot, false);
        return ctOk;
    }

    /// <summary>
    /// Autoriza uma tentativa REAL de escrita de arma (chamada imediatamente antes do comando).
    /// Preserva integralmente o contrato de SuppressedWeaponWritesCount dos coordenadores V4.
    /// </summary>
    public bool TryAuthorizeWrite(int botSlot, string writerId, bool isCombatEmergency, int tick = 0, string detail = "")
    {
        string key = string.IsNullOrWhiteSpace(writerId) ? "UNKNOWN_WRITER" : writerId;
        if (isCombatEmergency)
        {
            // Permite preempção imediata e notifica coordenadores V4 conforme contrato existente
            if (TryAuthorizeV4ExternalWrite != null)
            {
                TryAuthorizeV4ExternalWrite(botSlot, key, true);
            }
            Interlocked.Increment(ref _combatEmergenciesAuthorized);
            Interlocked.Increment(ref _writeAttemptsAuthorized);
            _authorizedByWriter.AddOrUpdate(key, 1, (_, c) => c + 1);
            return true;
        }

        if (IsUtilityThrowOrBrakeLocked?.Invoke(botSlot) == true)
        {
            Interlocked.Increment(ref _writeAttemptsSuppressed);
            _suppressedByWriter.AddOrUpdate(key, 1, (_, c) => c + 1);
            RecordSuppression(botSlot, tick, key, "UTILITY_THROW_OR_BRAKE_LOCKED", false, detail);
            return false;
        }

        bool allowed = TryAuthorizeV4ExternalWrite == null || TryAuthorizeV4ExternalWrite(botSlot, key, false);
        if (allowed)
        {
            Interlocked.Increment(ref _writeAttemptsAuthorized);
            _authorizedByWriter.AddOrUpdate(key, 1, (_, c) => c + 1);
        }
        else
        {
            Interlocked.Increment(ref _writeAttemptsSuppressed);
            _suppressedByWriter.AddOrUpdate(key, 1, (_, c) => c + 1);
            RecordSuppression(botSlot, tick, key, "V4_WEAPON_AUTHORITY_LEASE", false, detail);
        }
        return allowed;
    }

    public BotWeaponAuthorityAuditSnapshot GetAuditSnapshot()
    {
        List<BotWeaponSuppressionEvent> supCopy;
        lock (_suppressionLogGate)
        {
            supCopy = new List<BotWeaponSuppressionEvent>(_recentSuppressions);
        }
        return new(
            Interlocked.Read(ref _readOnlyQueriesTotal),
            Interlocked.Read(ref _writeAttemptsAuthorized),
            Interlocked.Read(ref _writeAttemptsSuppressed),
            Interlocked.Read(ref _combatEmergenciesAuthorized),
            new Dictionary<string, long>(_authorizedByWriter, StringComparer.Ordinal),
            new Dictionary<string, long>(_suppressedByWriter, StringComparer.Ordinal),
            supCopy);
    }

    public void ResetStats()
    {
        Interlocked.Exchange(ref _readOnlyQueriesTotal, 0);
        Interlocked.Exchange(ref _writeAttemptsAuthorized, 0);
        Interlocked.Exchange(ref _writeAttemptsSuppressed, 0);
        Interlocked.Exchange(ref _combatEmergenciesAuthorized, 0);
        _authorizedByWriter.Clear();
        _suppressedByWriter.Clear();
        lock (_suppressionLogGate)
        {
            _recentSuppressions.Clear();
        }
    }
}
