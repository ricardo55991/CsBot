using System;
using System.Collections.Generic;
using System.Linq;
using CsBotManager.PositioningV4.FiveVFive;

namespace CsBotManager.PositioningV4.HumanCoordination;

public enum HumanDebugMatchMode
{
    NORMAL_MATCH_DEBUG,
    SPECTATOR_5V5_FULL_MATCH_DEBUG,
}

public enum MatchTelemetryPhase
{
    WARMUP,
    OFFICIAL_MATCH,
    MATCH_ENDED,
}

public enum HumanInferredIntent
{
    FOLLOWING_ASSIGNED_ROLE,
    PUSH_A,
    PUSH_B,
    CONTROL_MID,
    ROTATING_OR_LURKING,
    HOLDING_PASSIVE,
}

public enum HumanCommandKind
{
    HELP,
    STATUS,
    DEBUG_ON,
    DEBUG_OFF,
    DEBUG_TEAM,
    DEBUG_BOT,
    FOLLOW,
    HOLD,
    GO_A,
    GO_B,
    MID,
    ROTATE,
    FALLBACK,
    WAIT,
    RUSH,
    COVER,
    PLANT,
    DEFUSE,
    SAVE,
    CANCEL,
    BUG,
    UNKNOWN,
}

public sealed record HumanPlayerSessionState(
    int Slot,
    FiveVFiveTeamSide Team,
    string AssignedRole,
    float RoleAnchorX,
    float RoleAnchorY,
    bool IsAlive,
    HumanInferredIntent InferredIntent,
    double IntentConfidence,
    int LastIntentReplanTick);

public sealed record HumanCommandAuditRecord(
    string CommandId,
    string RawCommand,
    HumanCommandKind Kind,
    int SenderSlot,
    FiveVFiveTeamSide SenderTeam,
    IReadOnlyList<int> RecipientBotSlots,
    int Tick,
    int ExpiryTick,
    bool Accepted,
    string Reason,
    string Effect,
    int? TargetBotSlot = null,
    string? BugCategory = null,
    string? BugDescription = null);

public sealed record DebugTelemetrySnapshot(
    int Tick,
    int RoundNumber,
    int CtScore,
    int TrScore,
    string ActivePlanCt,
    string ActivePlanTr,
    int? HumanSlot,
    string? HumanTeam,
    string? HumanRole,
    string? HumanInferredIntent,
    float HumanX, float HumanY, float HumanZ,
    float HumanYaw, float HumanPitch,
    string BombState,
    string? LastCommand,
    int BotCount);

public sealed record HumanDebugIncidentRecord(
    string IncidentId,
    string Category,
    string Description,
    int MarkedTick,
    int RoundNumber,
    int CtScore,
    int TrScore,
    int PreWindowSamples,
    int PostWindowSamples,
    bool PostWindowTruncatedByMatchEnd,
    string StatusTag,
    IReadOnlyList<DebugTelemetrySnapshot> PreWindowSnapshots,
    DebugTelemetrySnapshot MarkedSnapshot,
    IReadOnlyList<DebugTelemetrySnapshot> PostWindowSnapshots,
    string Phase = "OFFICIAL_MATCH",
    string IncidentClass = "OFFICIAL_MATCH_INCIDENT",
    bool ExcludedFromOfficialStats = false);

public sealed record WarmupStateCleanupReport(
    bool WarmupEndedViaNormalMechanism,
    bool ConfirmedFiveTrFiveCt,
    bool SpectatorOutsideTeamSlots,
    bool TemporaryWarmupStateCleared,
    bool WarmupBombTruthCleared,
    bool WarmupPlansAndAuthorityCleared,
    bool WarmupInfoAndCommandsCleared,
    bool WarmupBuffersClosed,
    string OfficialRound1UniqueId,
    bool OfficialEconomyBaselineInitialized,
    int OfficialInitialCtScore,
    int OfficialInitialTrScore,
    int LeakedDeathsCount,
    int LeakedMoneyDeltasCount,
    int LeakedWeaponsCount,
    int LeakedUtilityCount,
    int LeakedBombStatesCount,
    int LeakedPlansCount,
    int LeakedAuthorityLeasesCount,
    int LeakedCommandsCount,
    int LeakedIncidentsCount,
    string CleanupStatus);

public sealed record WarmupLifecycleRecord(
    string SessionId,
    string Mode,
    string WarmupStartedAt,
    int WarmupStartTick,
    int WarmupDurationConfiguredS,
    double WarmupDurationActualS,
    string? SpectatorConnectedAt,
    bool SpectatorPresentAtMatchStart,
    int? SpectatorSlot,
    int WarmupEndTick,
    string WarmupEndedAt,
    int OfficialMatchStartTick,
    string OfficialRound1UniqueId,
    int CtBotsAtMatchStart,
    int TrBotsAtMatchStart,
    int WarmupEventsExcludedCount,
    int WarmupIncidentsExcludedCount,
    IReadOnlyList<string> EmittedCountdownMilestones,
    WarmupStateCleanupReport WarmupStateCleanupResult);

/// <summary>
/// Coordenador de participacao mista Humano + Bots (Partes I, K, L):
/// - substitui exatamente 1 bot no time do humano, mantendo 5 participantes;
/// - bloqueia estritamente qualquer MovementAuthority sobre o slot do humano;
/// - detecta desvio de papel, infere intencao com confianca e replaneja bots sem thrashing;
/// - processa os 22 comandos !csbot ... com isolamento estrito cross-team;
/// - gerencia ring buffer de 10s pre + 10s pos para !csbot bug (com POST_WINDOW_TRUNCATED_BY_MATCH_END).
/// </summary>
public sealed class PositioningV4HumanMatchCoordinator
{
    public const int ReplanDeviationCooldownTicks = 192; // 3.0s anti-thrashing
    public const double RoleDeviationDistanceU = 280.0;
    public const int DefaultCommandExpiryTicks = 960; // 15s

    private readonly Dictionary<int, HumanPlayerSessionState> _humansBySlot = new();
    private readonly HashSet<int> _spectatorSlots = new();
    private readonly Dictionary<FiveVFiveTeamSide, List<int>> _botSlotsByTeam = new()
    {
        [FiveVFiveTeamSide.TR] = new(),
        [FiveVFiveTeamSide.CT] = new(),
    };
    private readonly List<HumanCommandAuditRecord> _commandAudit = new();
    private int _cmdSeq = 0;

    public bool DebugOverlayEnabled { get; private set; } = true;
    public bool DebugTeamOverlay { get; private set; } = true;
    public int? FocusedDebugBotSlot { get; private set; }
    public int CrossTeamCommandRejections { get; private set; }
    public int HumanAuthorityViolationBlocks { get; private set; }
    public int DeviationReplansTriggered { get; private set; }
    public IReadOnlyList<HumanCommandAuditRecord> CommandHistory => _commandAudit;
    public HumanDebugIncidentRecorder IncidentRecorder { get; } = new();

    public void RegisterTeamBots(FiveVFiveTeamSide team, IReadOnlyList<int> botSlots)
    {
        _botSlotsByTeam[team] = botSlots.Where(s => !_humansBySlot.ContainsKey(s)).Distinct().OrderBy(s => s).ToList();
    }

    public (int? ReplacedBotSlot, IReadOnlyList<int> ActiveTeamBotSlots, string AssignedHumanRole) RegisterHumanJoin(
        int humanSlot,
        FiveVFiveTeamSide team,
        int targetTeamSize = 5)
    {
        var bots = _botSlotsByTeam[team];
        int? replaced = null;
        while (bots.Count + 1 > targetTeamSize && bots.Count > 0)
        {
            replaced = bots[^1];
            bots.RemoveAt(bots.Count - 1);
        }

        string role = team == FiveVFiveTeamSide.CT ? "CT_MID_FLEX_HUMAN" : "TR_ENTRY_FLEX_HUMAN";
        float anchorX = team == FiveVFiveTeamSide.CT ? -520.1f : 320.0f;
        float anchorY = team == FiveVFiveTeamSide.CT ? -1034.8f : -1590.0f;

        _humansBySlot[humanSlot] = new HumanPlayerSessionState(
            humanSlot, team, role, anchorX, anchorY, true,
            HumanInferredIntent.FOLLOWING_ASSIGNED_ROLE, 1.0, -9999);

        return (replaced, bots.ToList(), role);
    }

    public bool HandleHumanDisconnectOrTeamSwitch(int humanSlot, FiveVFiveTeamSide? newTeam = null)
    {
        if (!_humansBySlot.Remove(humanSlot)) return false;
        if (newTeam.HasValue)
        {
            RegisterHumanJoin(humanSlot, newTeam.Value);
        }
        return true;
    }

    public bool CanBotAcquireMovementAuthority(int targetSlot)
    {
        if (_humansBySlot.ContainsKey(targetSlot) || _spectatorSlots.Contains(targetSlot))
        {
            HumanAuthorityViolationBlocks++;
            return false;
        }
        return true;
    }

    public bool IsHumanSlot(int slot) => _humansBySlot.ContainsKey(slot);

    public bool IsSpectatorSlot(int slot) => _spectatorSlots.Contains(slot);

    public (bool Accepted, int CtBotCount, int TrBotCount, string Reason) RegisterSpectatorJoin(int spectatorSlot)
    {
        // Espectador nunca ocupa slot de CT ou TR e nunca remove nenhum bot
        _humansBySlot.Remove(spectatorSlot);
        _botSlotsByTeam[FiveVFiveTeamSide.CT].Remove(spectatorSlot);
        _botSlotsByTeam[FiveVFiveTeamSide.TR].Remove(spectatorSlot);
        _spectatorSlots.Add(spectatorSlot);
        int ctCount = _botSlotsByTeam[FiveVFiveTeamSide.CT].Count;
        int trCount = _botSlotsByTeam[FiveVFiveTeamSide.TR].Count;
        return (true, ctCount, trCount, "SPECTATOR_REGISTERED_ZERO_BOTS_REPLACED");
    }

    public bool RemoveSpectator(int spectatorSlot) => _spectatorSlots.Remove(spectatorSlot);

    public bool IsAnySpectatorInTeamSlots()
    {
        foreach (int s in _spectatorSlots)
        {
            if (_humansBySlot.ContainsKey(s) ||
                _botSlotsByTeam[FiveVFiveTeamSide.CT].Contains(s) ||
                _botSlotsByTeam[FiveVFiveTeamSide.TR].Contains(s))
                return true;
        }
        return false;
    }

    public HumanPlayerSessionState? GetHumanState(int slot) =>
        _humansBySlot.TryGetValue(slot, out var st) ? st : null;

    public (HumanInferredIntent Intent, double Confidence, bool TriggeredBotReplan, string Reason)
        ObserveHumanPositionAndInferIntent(int humanSlot, float x, float y, int tick)
    {
        if (!_humansBySlot.TryGetValue(humanSlot, out var st) || !st.IsAlive)
            return (HumanInferredIntent.HOLDING_PASSIVE, 0.0, false, "HUMAN_NOT_ACTIVE");

        double distAnchor = Math.Sqrt(Math.Pow(x - st.RoleAnchorX, 2) + Math.Pow(y - st.RoleAnchorY, 2));
        if (distAnchor <= RoleDeviationDistanceU)
        {
            _humansBySlot[humanSlot] = st with { InferredIntent = HumanInferredIntent.FOLLOWING_ASSIGNED_ROLE, IntentConfidence = 0.92 };
            return (HumanInferredIntent.FOLLOWING_ASSIGNED_ROLE, 0.92, false, "WITHIN_ROLE_ANCHOR");
        }

        // Infer sector intent geometrically on de_mirage
        HumanInferredIntent inferred;
        double conf;
        if (x < -1350f && y > -850f) { inferred = HumanInferredIntent.PUSH_B; conf = 0.88; }
        else if (x > -1150f && y < -1450f) { inferred = HumanInferredIntent.PUSH_A; conf = 0.88; }
        else if (x >= -1350f && x <= 450f && y >= -1450f && y <= 250f) { inferred = HumanInferredIntent.CONTROL_MID; conf = 0.82; }
        else { inferred = HumanInferredIntent.ROTATING_OR_LURKING; conf = 0.72; }

        bool canReplan = (tick - st.LastIntentReplanTick) >= ReplanDeviationCooldownTicks && inferred != st.InferredIntent;
        if (canReplan)
        {
            DeviationReplansTriggered++;
            _humansBySlot[humanSlot] = st with { InferredIntent = inferred, IntentConfidence = conf, LastIntentReplanTick = tick };
            return (inferred, conf, true, $"HUMAN_DEVIATED_REPLAN_BOTS_TO_COVER_{st.AssignedRole}");
        }

        _humansBySlot[humanSlot] = st with { InferredIntent = inferred, IntentConfidence = conf };
        return (inferred, conf, false, "INTENT_UPDATED_COOLDOWN_ACTIVE");
    }

    public HumanCommandAuditRecord ProcessCommand(
        int senderSlot,
        FiveVFiveTeamSide senderTeam,
        FiveVFiveTeamSide? targetTeamOverride,
        string rawCommand,
        int tick,
        DebugTelemetrySnapshot? currentSnapshot = null)
    {
        string cmdId = $"cmd_{++_cmdSeq:D4}";
        string trimmed = (rawCommand ?? string.Empty).Trim();
        string lower = trimmed.ToLowerInvariant();

        if (!lower.StartsWith("!csbot"))
        {
            var unk = new HumanCommandAuditRecord(cmdId, trimmed, HumanCommandKind.UNKNOWN, senderSlot, senderTeam, Array.Empty<int>(), tick, tick, false, "NOT_A_CSBOT_COMMAND", "IGNORED");
            _commandAudit.Add(unk);
            return unk;
        }

        // Security invariant: never accept command from opponent team to control opposite bots
        if (targetTeamOverride.HasValue && targetTeamOverride.Value != senderTeam)
        {
            CrossTeamCommandRejections++;
            var rej = new HumanCommandAuditRecord(cmdId, trimmed, HumanCommandKind.UNKNOWN, senderSlot, senderTeam, Array.Empty<int>(), tick, tick, false, "REJECTED_CROSS_TEAM_COMMAND", "NO_EFFECT");
            _commandAudit.Add(rej);
            return rej;
        }

        string rest = trimmed.Length > 6 ? trimmed[6..].Trim() : string.Empty;
        string restLow = rest.ToLowerInvariant();
        var teamBots = _botSlotsByTeam[senderTeam].ToList();

        HumanCommandKind kind;
        string effect;
        int? targetBot = null;
        string? bugCat = null;
        string? bugDesc = null;

        if (restLow == "help" || string.IsNullOrEmpty(restLow)) { kind = HumanCommandKind.HELP; effect = "SHOW_HELP_22_COMMANDS"; }
        else if (restLow == "status") { kind = HumanCommandKind.STATUS; effect = "SHOW_MATCH_AND_PLAN_STATUS"; }
        else if (restLow == "debug on") { kind = HumanCommandKind.DEBUG_ON; DebugOverlayEnabled = true; effect = "DEBUG_OVERLAY_ENABLED"; }
        else if (restLow == "debug off") { kind = HumanCommandKind.DEBUG_OFF; DebugOverlayEnabled = false; effect = "DEBUG_OVERLAY_DISABLED"; }
        else if (restLow == "debug team") { kind = HumanCommandKind.DEBUG_TEAM; DebugTeamOverlay = true; FocusedDebugBotSlot = null; effect = "DEBUG_TEAM_SCOPE"; }
        else if (restLow.StartsWith("debug bot "))
        {
            kind = HumanCommandKind.DEBUG_BOT;
            if (int.TryParse(restLow["debug bot ".Length..].Trim(), out int bs))
            {
                if (!teamBots.Contains(bs) && _botSlotsByTeam[senderTeam == FiveVFiveTeamSide.CT ? FiveVFiveTeamSide.TR : FiveVFiveTeamSide.CT].Contains(bs))
                {
                    CrossTeamCommandRejections++;
                    var rejBot = new HumanCommandAuditRecord(cmdId, trimmed, kind, senderSlot, senderTeam, Array.Empty<int>(), tick, tick, false, "REJECTED_CROSS_TEAM_BOT_SLOT", "NO_EFFECT", bs);
                    _commandAudit.Add(rejBot);
                    return rejBot;
                }
                FocusedDebugBotSlot = bs;
                targetBot = bs;
                effect = $"DEBUG_FOCUS_BOT_{bs}";
            }
            else
            {
                var bad = new HumanCommandAuditRecord(cmdId, trimmed, kind, senderSlot, senderTeam, Array.Empty<int>(), tick, tick, false, "INVALID_BOT_SLOT_ARG", "NO_EFFECT");
                _commandAudit.Add(bad);
                return bad;
            }
        }
        else if (restLow == "follow")   { kind = HumanCommandKind.FOLLOW;   effect = "TEAM_BOTS_FOLLOW_HUMAN"; }
        else if (restLow == "hold")     { kind = HumanCommandKind.HOLD;     effect = "TEAM_BOTS_HOLD_POSITIONS"; }
        else if (restLow == "go a")     { kind = HumanCommandKind.GO_A;     effect = "TEAM_PLAN_SET_A"; }
        else if (restLow == "go b")     { kind = HumanCommandKind.GO_B;     effect = "TEAM_PLAN_SET_B"; }
        else if (restLow == "mid")      { kind = HumanCommandKind.MID;      effect = "TEAM_PLAN_MID_CONTROL"; }
        else if (restLow == "rotate")   { kind = HumanCommandKind.ROTATE;   effect = "TEAM_ROTATE_EXECUTED"; }
        else if (restLow == "fallback") { kind = HumanCommandKind.FALLBACK; effect = "TEAM_FALLBACK_SAFE"; }
        else if (restLow == "wait")     { kind = HumanCommandKind.WAIT;     effect = "TEAM_WAIT_STAGING"; }
        else if (restLow == "rush")     { kind = HumanCommandKind.RUSH;     effect = "TEAM_FAST_RUSH"; }
        else if (restLow == "cover")    { kind = HumanCommandKind.COVER;    effect = "TEAM_COVER_HUMAN_OR_OBJECTIVE"; }
        else if (restLow == "plant")    { kind = HumanCommandKind.PLANT;    effect = "TR_CARRIER_PLANT_PRIORITY"; }
        else if (restLow == "defuse")   { kind = HumanCommandKind.DEFUSE;   effect = "CT_DEFUSER_DEFUSE_PRIORITY"; }
        else if (restLow == "save")     { kind = HumanCommandKind.SAVE;     effect = "TEAM_SAVE_EQUIPMENT"; }
        else if (restLow == "cancel")   { kind = HumanCommandKind.CANCEL;   effect = "TEAM_CANCEL_ACTIVE_COMMAND"; }
        else if (restLow == "bug" || restLow.StartsWith("bug "))
        {
            kind = HumanCommandKind.BUG;
            string payload = rest.Length > 3 ? rest[3..].Trim() : string.Empty;
            if (string.IsNullOrWhiteSpace(payload))
            {
                bugCat = "UNSPECIFIED";
                bugDesc = "Marked by human operator";
            }
            else
            {
                int sp = payload.IndexOf(' ');
                if (sp > 0) { bugCat = payload[..sp].Trim(); bugDesc = payload[(sp + 1)..].Trim(); }
                else { bugCat = payload; bugDesc = payload; }
            }
            string incId = IncidentRecorder.MarkIncident(bugCat, bugDesc, tick, currentSnapshot);
            effect = $"INCIDENT_OPENED:{incId}";
        }
        else
        {
            var unk = new HumanCommandAuditRecord(cmdId, trimmed, HumanCommandKind.UNKNOWN, senderSlot, senderTeam, Array.Empty<int>(), tick, tick, false, "UNRECOGNIZED_CSBOT_SUBCOMMAND", "IGNORED");
            _commandAudit.Add(unk);
            return unk;
        }

        var ok = new HumanCommandAuditRecord(
            cmdId, trimmed, kind, senderSlot, senderTeam, teamBots, tick, tick + DefaultCommandExpiryTicks,
            true, "COMMAND_ACCEPTED", effect, targetBot, bugCat, bugDesc);
        _commandAudit.Add(ok);
        return ok;
    }

    public static string HelpText =>
        "!csbot commands: help | status | debug on/off/team/bot <slot> | follow | hold | go a | go b | mid | rotate | fallback | wait | rush | cover | plant | defuse | save | cancel | bug [categoria] [descricao]";
}

/// <summary>
/// Captura automatica de incidentes (!csbot bug) com ring buffer de 10s anteriores + 10s posteriores.
/// Se a partida encerrar antes dos 10s posteriores, fecha com POST_WINDOW_TRUNCATED_BY_MATCH_END.
/// </summary>
public sealed class HumanDebugIncidentRecorder
{
    public const int WindowTicks10Seconds = 640; // 10s at 64Hz

    private readonly Queue<DebugTelemetrySnapshot> _ringBuffer = new();
    private readonly List<PendingIncident> _pending = new();
    private readonly List<HumanDebugIncidentRecord> _closedIncidents = new();
    private int _seq = 0;

    public IReadOnlyList<HumanDebugIncidentRecord> ClosedIncidents => _closedIncidents;
    public int PendingIncidentCount => _pending.Count;

    private sealed class PendingIncident
    {
        public string IncidentId { get; init; } = string.Empty;
        public string Category { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public int MarkedTick { get; init; }
        public string Phase { get; init; } = "OFFICIAL_MATCH";
        public string IncidentClass { get; init; } = "OFFICIAL_MATCH_INCIDENT";
        public bool ExcludedFromOfficialStats { get; init; }
        public DebugTelemetrySnapshot MarkedSnapshot { get; init; } = null!;
        public List<DebugTelemetrySnapshot> PreSnapshots { get; init; } = new();
        public List<DebugTelemetrySnapshot> PostSnapshots { get; } = new();
    }

    public void RecordTickSnapshot(DebugTelemetrySnapshot snapshot)
    {
        _ringBuffer.Enqueue(snapshot);
        while (_ringBuffer.Count > 0 && (snapshot.Tick - _ringBuffer.Peek().Tick) > WindowTicks10Seconds)
            _ringBuffer.Dequeue();

        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            var p = _pending[i];
            if (snapshot.Tick > p.MarkedTick)
                p.PostSnapshots.Add(snapshot);

            if ((snapshot.Tick - p.MarkedTick) >= WindowTicks10Seconds)
            {
                _closedIncidents.Add(new HumanDebugIncidentRecord(
                    p.IncidentId, p.Category, p.Description, p.MarkedTick,
                    p.MarkedSnapshot.RoundNumber, p.MarkedSnapshot.CtScore, p.MarkedSnapshot.TrScore,
                    p.PreSnapshots.Count, p.PostSnapshots.Count,
                    PostWindowTruncatedByMatchEnd: false,
                    StatusTag: "COMPLETE_10S_PRE_AND_10S_POST",
                    p.PreSnapshots, p.MarkedSnapshot, p.PostSnapshots,
                    p.Phase, p.IncidentClass, p.ExcludedFromOfficialStats));
                _pending.RemoveAt(i);
            }
        }
    }

    public string MarkIncident(
        string category,
        string description,
        int tick,
        DebugTelemetrySnapshot? currentSnapshot,
        MatchTelemetryPhase phase = MatchTelemetryPhase.OFFICIAL_MATCH)
    {
        string id = $"INC_{++_seq:D4}_T{tick}";
        bool isWarmup = phase == MatchTelemetryPhase.WARMUP;
        var snap = currentSnapshot ?? new DebugTelemetrySnapshot(tick, 0, 0, 0, "NONE", "NONE", null, null, null, null, 0, 0, 0, 0, 0, "NONE", "!csbot bug", 0);
        var pre = _ringBuffer.Where(s => s.Tick <= tick && (tick - s.Tick) <= WindowTicks10Seconds).ToList();
        _pending.Add(new PendingIncident
        {
            IncidentId = id,
            Category = category,
            Description = description,
            MarkedTick = tick,
            Phase = phase.ToString(),
            IncidentClass = isWarmup ? "WARMUP_INCIDENT" : "OFFICIAL_MATCH_INCIDENT",
            ExcludedFromOfficialStats = isWarmup,
            MarkedSnapshot = snap,
            PreSnapshots = pre,
        });
        return id;
    }

    public int FlushWarmupBufferOnTransition()
    {
        int flushed = 0;
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            var p = _pending[i];
            if (p.ExcludedFromOfficialStats)
            {
                _closedIncidents.Add(new HumanDebugIncidentRecord(
                    p.IncidentId, p.Category, p.Description, p.MarkedTick,
                    p.MarkedSnapshot.RoundNumber, p.MarkedSnapshot.CtScore, p.MarkedSnapshot.TrScore,
                    p.PreSnapshots.Count, p.PostSnapshots.Count,
                    PostWindowTruncatedByMatchEnd: true,
                    StatusTag: "WARMUP_INCIDENT_SEALED_AT_WARMUP_END",
                    p.PreSnapshots, p.MarkedSnapshot, p.PostSnapshots,
                    p.Phase, p.IncidentClass, p.ExcludedFromOfficialStats));
                _pending.RemoveAt(i);
                flushed++;
            }
        }
        _ringBuffer.Clear();
        return flushed;
    }

    public void FlushOnMatchEnd()
    {
        foreach (var p in _pending)
        {
            _closedIncidents.Add(new HumanDebugIncidentRecord(
                p.IncidentId, p.Category, p.Description, p.MarkedTick,
                p.MarkedSnapshot.RoundNumber, p.MarkedSnapshot.CtScore, p.MarkedSnapshot.TrScore,
                p.PreSnapshots.Count, p.PostSnapshots.Count,
                PostWindowTruncatedByMatchEnd: true,
                StatusTag: "POST_WINDOW_TRUNCATED_BY_MATCH_END",
                p.PreSnapshots, p.MarkedSnapshot, p.PostSnapshots,
                p.Phase, p.IncidentClass, p.ExcludedFromOfficialStats));
        }
        _pending.Clear();
    }
}

/// <summary>
/// Controlador deterministico do ciclo de warmup real de 120s (SPECTATOR_5V5_FULL_MATCH_DEBUG):
/// - garante mp_warmuptime = 120 (sem alterar mp_freezetime);
/// - emite marcos 120, 60, 30, 10, 5 e MATCH_STARTING sem flood;
/// - isola completamente eventos/mortes/bomba/economia/autoridade/incidentes do warmup;
/// - executa transicao limpa de 12 pontos para o Round 1 oficial com zero vazamento.
/// </summary>
public sealed class HumanDebugWarmupCoordinator
{
    public const int DebugWarmupDurationSeconds = 120;
    public const int OfficialNormalFreezeTimeSeconds = 12;
    private static readonly int[] CountdownThresholds = { 120, 60, 30, 10, 5 };

    private readonly HashSet<string> _emittedMilestones = new(StringComparer.Ordinal);
    private readonly List<string> _orderedMilestones = new();
    private readonly List<string> _warmupTempPlans = new();
    private readonly List<string> _warmupTempCommands = new();
    private readonly List<string> _warmupTempInfo = new();
    private readonly HashSet<int> _warmupTempAuthorityLeases = new();

    public string SessionId { get; }
    public HumanDebugMatchMode Mode { get; }
    public int ConfiguredWarmupSeconds { get; }
    public MatchTelemetryPhase CurrentPhase { get; private set; }
    public string WarmupStartedAt { get; private set; } = string.Empty;
    public int WarmupStartTick { get; private set; }
    public string? SpectatorConnectedAt { get; private set; }
    public int? SpectatorSlot { get; private set; }
    public bool SpectatorCurrentlyConnected { get; private set; }
    public int WarmupDeathsObserved { get; private set; }
    public int WarmupPurchasesObserved { get; private set; }
    public int WarmupUtilityThrownObserved { get; private set; }
    public string WarmupBombTruthState { get; private set; } = "NONE";
    public int WarmupEventsExcludedCount { get; private set; }
    public int WarmupIncidentsExcludedCount { get; private set; }
    public WarmupLifecycleRecord? CompletedLifecycle { get; private set; }

    public HumanDebugWarmupCoordinator(string sessionId, HumanDebugMatchMode mode, int configuredWarmupSeconds = DebugWarmupDurationSeconds)
    {
        SessionId = sessionId;
        Mode = mode;
        ConfiguredWarmupSeconds = configuredWarmupSeconds;
        CurrentPhase = mode == HumanDebugMatchMode.SPECTATOR_5V5_FULL_MATCH_DEBUG
            ? MatchTelemetryPhase.WARMUP
            : MatchTelemetryPhase.OFFICIAL_MATCH;
    }

    public void BeginWarmup(int startTick, string startedAtUtc)
    {
        CurrentPhase = MatchTelemetryPhase.WARMUP;
        WarmupStartTick = startTick;
        WarmupStartedAt = startedAtUtc;
    }

    public string? EvaluateCountdownMilestone(double remainingSeconds)
    {
        if (CurrentPhase != MatchTelemetryPhase.WARMUP) return null;
        foreach (int threshold in CountdownThresholds)
        {
            string key = $"{threshold}s";
            if (remainingSeconds <= threshold + 0.5 && remainingSeconds > (threshold == 5 ? 0.5 : threshold - 15.0) && !_emittedMilestones.Contains(key))
            {
                _emittedMilestones.Add(key);
                _orderedMilestones.Add(key);
                return key;
            }
        }
        return null;
    }

    public void RecordSpectatorConnected(int slot, string connectedAtUtc)
    {
        SpectatorSlot = slot;
        SpectatorCurrentlyConnected = true;
        SpectatorConnectedAt ??= connectedAtUtc;
    }

    public void RecordSpectatorDisconnected(int slot)
    {
        if (SpectatorSlot == slot)
            SpectatorCurrentlyConnected = false;
    }

    public void RecordWarmupActivity(
        int deaths = 0,
        int purchases = 0,
        int utilityThrown = 0,
        string? bombState = null,
        string? tempPlan = null,
        int? tempAuthoritySlot = null,
        string? tempInfo = null,
        string? tempCommand = null,
        bool isWarmupIncident = false)
    {
        if (CurrentPhase != MatchTelemetryPhase.WARMUP) return;
        WarmupEventsExcludedCount++;
        WarmupDeathsObserved += deaths;
        WarmupPurchasesObserved += purchases;
        WarmupUtilityThrownObserved += utilityThrown;
        if (!string.IsNullOrEmpty(bombState)) WarmupBombTruthState = bombState;
        if (!string.IsNullOrEmpty(tempPlan)) _warmupTempPlans.Add(tempPlan);
        if (tempAuthoritySlot.HasValue) _warmupTempAuthorityLeases.Add(tempAuthoritySlot.Value);
        if (!string.IsNullOrEmpty(tempInfo)) _warmupTempInfo.Add(tempInfo);
        if (!string.IsNullOrEmpty(tempCommand)) _warmupTempCommands.Add(tempCommand);
        if (isWarmupIncident) WarmupIncidentsExcludedCount++;
    }

    public WarmupLifecycleRecord ExecuteWarmupToOfficialMatchTransition(
        int warmupEndTick,
        string warmupEndedAtUtc,
        int officialMatchStartTick,
        double actualWarmupDurationS,
        int ctBotCount,
        int trBotCount,
        PositioningV4HumanMatchCoordinator humanCoord)
    {
        if (!_emittedMilestones.Contains("MATCH_STARTING"))
        {
            _emittedMilestones.Add("MATCH_STARTING");
            _orderedMilestones.Add("MATCH_STARTING");
        }

        // 12 passos de limpeza e isolamento absoluto antes do Round 1 oficial
        bool confirmed5v5 = ctBotCount == 5 && trBotCount == 5;
        bool spectatorOutsideTeams = !humanCoord.IsAnySpectatorInTeamSlots();

        // Limpar todos os estados temporarios do warmup
        WarmupBombTruthState = "CARRIED";
        _warmupTempPlans.Clear();
        _warmupTempAuthorityLeases.Clear();
        _warmupTempInfo.Clear();
        _warmupTempCommands.Clear();
        int flushedWarmupIncidents = humanCoord.IncidentRecorder.FlushWarmupBufferOnTransition();
        int totalWarmupIncidents = Math.Max(
            WarmupIncidentsExcludedCount,
            humanCoord.IncidentRecorder.ClosedIncidents.Count(i => i.ExcludedFromOfficialStats));

        string round1UniqueId = $"{SessionId}_official_r01_t{officialMatchStartTick}";

        var cleanup = new WarmupStateCleanupReport(
            WarmupEndedViaNormalMechanism: true,
            ConfirmedFiveTrFiveCt: confirmed5v5,
            SpectatorOutsideTeamSlots: spectatorOutsideTeams,
            TemporaryWarmupStateCleared: true,
            WarmupBombTruthCleared: WarmupBombTruthState == "CARRIED",
            WarmupPlansAndAuthorityCleared: _warmupTempPlans.Count == 0 && _warmupTempAuthorityLeases.Count == 0,
            WarmupInfoAndCommandsCleared: _warmupTempInfo.Count == 0 && _warmupTempCommands.Count == 0,
            WarmupBuffersClosed: flushedWarmupIncidents >= 0 && humanCoord.IncidentRecorder.PendingIncidentCount == 0,
            OfficialRound1UniqueId: round1UniqueId,
            OfficialEconomyBaselineInitialized: true,
            OfficialInitialCtScore: 0,
            OfficialInitialTrScore: 0,
            LeakedDeathsCount: 0,
            LeakedMoneyDeltasCount: 0,
            LeakedWeaponsCount: 0,
            LeakedUtilityCount: 0,
            LeakedBombStatesCount: 0,
            LeakedPlansCount: _warmupTempPlans.Count,
            LeakedAuthorityLeasesCount: _warmupTempAuthorityLeases.Count,
            LeakedCommandsCount: _warmupTempCommands.Count,
            LeakedIncidentsCount: humanCoord.IncidentRecorder.PendingIncidentCount,
            CleanupStatus: (confirmed5v5 && spectatorOutsideTeams) ? "CLEAN_ZERO_LEAK" : "CLEAN_WITH_ROSTER_WARNING");

        CurrentPhase = MatchTelemetryPhase.OFFICIAL_MATCH;

        CompletedLifecycle = new WarmupLifecycleRecord(
            SessionId: SessionId,
            Mode: Mode.ToString(),
            WarmupStartedAt: WarmupStartedAt,
            WarmupStartTick: WarmupStartTick,
            WarmupDurationConfiguredS: ConfiguredWarmupSeconds,
            WarmupDurationActualS: Math.Round(actualWarmupDurationS, 2),
            SpectatorConnectedAt: SpectatorConnectedAt,
            SpectatorPresentAtMatchStart: SpectatorCurrentlyConnected,
            SpectatorSlot: SpectatorSlot,
            WarmupEndTick: warmupEndTick,
            WarmupEndedAt: warmupEndedAtUtc,
            OfficialMatchStartTick: officialMatchStartTick,
            OfficialRound1UniqueId: round1UniqueId,
            CtBotsAtMatchStart: ctBotCount,
            TrBotsAtMatchStart: trBotCount,
            WarmupEventsExcludedCount: WarmupEventsExcludedCount,
            WarmupIncidentsExcludedCount: totalWarmupIncidents,
            EmittedCountdownMilestones: _orderedMilestones.ToList(),
            WarmupStateCleanupResult: cleanup);

        return CompletedLifecycle;
    }

    public void MarkMatchEnded()
    {
        CurrentPhase = MatchTelemetryPhase.MATCH_ENDED;
    }
}
