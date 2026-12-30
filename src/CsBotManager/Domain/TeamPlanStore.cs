using CounterStrikeSharp.API.Modules.Utils;

namespace CsBotManager.Domain;

/// <summary>
/// Armazenamento autoritativo e estritamente isolado por time (CT vs TR)
/// com versionamento monotônico por (partida, round interno, lado, domínio).
/// Impede vazamento de planos entre times e corridas entre chamadas léxicas/LLM.
/// </summary>
public sealed class TeamPlanStore
{
    private readonly object _gate = new();
    private readonly Dictionary<(CsTeam Team, CommandDomain Domain), long> _sequences = new();
    private readonly Dictionary<CsTeam, TacticalPlan> _activePlans = new();
    private readonly Dictionary<CsTeam, PlanVersionTicket> _activeTickets = new();
    private long _currentRoundId;
    private string _matchId = Guid.NewGuid().ToString("N");

    public long CurrentRoundId
    {
        get { lock (_gate) return _currentRoundId; }
    }

    public string MatchId
    {
        get { lock (_gate) return _matchId; }
    }

    public void ResetForMatch(string? matchId = null)
    {
        lock (_gate)
        {
            _matchId = string.IsNullOrWhiteSpace(matchId) ? Guid.NewGuid().ToString("N") : matchId;
            _currentRoundId = 0;
            _sequences.Clear();
            _activePlans.Clear();
            _activeTickets.Clear();
        }
    }

    public void ResetForRound(long internalRoundId)
    {
        lock (_gate)
        {
            _currentRoundId = internalRoundId;
            _sequences.Clear();
            _activePlans.Clear();
            _activeTickets.Clear();
        }
    }

    public PlanVersionTicket BeginTicket(
        CsTeam team,
        CommandDomain domain,
        ulong authorSteamId,
        int authorSlot,
        int issuedAtTick)
    {
        lock (_gate)
        {
            var key = (team, domain);
            long next = _sequences.TryGetValue(key, out long cur) ? cur + 1 : 1;
            _sequences[key] = next;
            return new PlanVersionTicket(
                _matchId,
                _currentRoundId,
                team,
                domain,
                next,
                authorSteamId,
                authorSlot,
                issuedAtTick);
        }
    }

    public bool IsCurrentTicket(PlanVersionTicket ticket, out string rejectReason)
    {
        lock (_gate)
        {
            if (ticket.Team != CsTeam.CounterTerrorist && ticket.Team != CsTeam.Terrorist)
            {
                rejectReason = $"InvalidTeam({ticket.Team})";
                return false;
            }
            if (!string.Equals(ticket.MatchId, _matchId, StringComparison.Ordinal))
            {
                rejectReason = $"StaleMatch({ticket.MatchId}!={_matchId})";
                return false;
            }
            if (ticket.InternalRoundId != _currentRoundId)
            {
                rejectReason = $"StaleRound({ticket.InternalRoundId}!={_currentRoundId})";
                return false;
            }
            var key = (ticket.Team, ticket.Domain);
            if (!_sequences.TryGetValue(key, out long latest) || ticket.Sequence != latest)
            {
                rejectReason = $"SupersededTicket({ticket.Sequence}!={( _sequences.TryGetValue(key, out long l) ? l : 0 )})";
                return false;
            }
            rejectReason = string.Empty;
            return true;
        }
    }

    public bool TryCommitPlan(PlanVersionTicket ticket, TacticalPlan plan, out string rejectReason)
    {
        if (plan == null)
        {
            rejectReason = "NullPlan";
            return false;
        }
        if (ticket.Domain != CommandDomain.Plan)
        {
            rejectReason = $"WrongDomain({ticket.Domain})";
            return false;
        }

        lock (_gate)
        {
            if (!IsCurrentTicket(ticket, out rejectReason))
            {
                return false;
            }
            _activePlans[ticket.Team] = plan;
            _activeTickets[ticket.Team] = ticket;
            rejectReason = string.Empty;
            return true;
        }
    }

    public void SetSystemPlan(CsTeam team, TacticalPlan plan)
    {
        if (plan == null) return;
        if (team != CsTeam.CounterTerrorist && team != CsTeam.Terrorist) return;

        lock (_gate)
        {
            var ticket = BeginTicket(team, CommandDomain.Plan, 0UL, -1, 0);
            _activePlans[team] = plan;
            _activeTickets[team] = ticket;
        }
    }

    public TacticalPlan? GetPlanForTeam(CsTeam team)
    {
        lock (_gate)
        {
            return _activePlans.TryGetValue(team, out var p) ? p : null;
        }
    }

    public PlanVersionTicket? GetActiveTicketForTeam(CsTeam team)
    {
        lock (_gate)
        {
            return _activeTickets.TryGetValue(team, out var t) ? t : null;
        }
    }
}
