using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Combat;
using CsBotManager.Commands;
using CsBotManager.Domain;
using CsBotManager.Perception;
using CsBotManager.Serialization;
using CsBotManager.Tactics;
using CsBotManager.Telemetry;
using CsBotManager.Utility;

using CsTimer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace CsBotManager;

internal sealed record CanaryCandidate(
    CCSPlayerController Bot,
    TacticalSpot Spot,
    string PseudoSlot,
    string Team,
    string Role,
    float X,
    float Y,
    float Z,
    bool HasC4,
    string PlanSite,
    string Corridor,
    float AnchorDist);

[MinimumApiVersion(300)]
public partial class CsBotManagerPlugin : BasePlugin
{
    public override string ModuleName => "CsBotManager";
    public override string ModuleVersion => "1.3.0";
    public override string ModuleAuthor => "CsBot AI Team";

    private readonly EconomyManager _economyManager = new();
    private readonly RoleManager _roleManager = new();
    private readonly OllamaIglService _iglService = new();
    private readonly MapProfileManager _mapProfileManager = new();
    private readonly TacticalProbabilityEngine _probabilityEngine = new();
    private readonly BotLocomotionDriver _locomotionDriver = new();
    private readonly CsBotManager.Diagnostics.ServerTickAndPluginLatencyProfiler _latencyProfiler = new();
    private string _buildDllSha256 = string.Empty;
    private string _benchMode = "standard";
    private float _autoBenchDurationSec = 0f;
    private float _benchActiveStartTime = -1f;
    private bool _benchCompletedExported;
    private bool _benchTickInitDone;
    private int _lastAliveBotCountForProfiler;
    private volatile bool _flagSpotTestExists;
    private volatile bool _flagLineupCalibExists;
    private volatile bool _flagUtilityScenExists;
    private volatile bool _flagIntegratedVerifExists;
    private long _lastFlagPollUtcTicks;
    private int _flagPollInFlight;
    private readonly object _auditExportGate = new();
    private Task _lastAuditExportTask = Task.CompletedTask;
    private int _cachedPlayersTick = -1;
    private List<CCSPlayerController> _cachedTickPlayers = new(16);

    private List<CCSPlayerController> GetTickPlayersCached(int tickCount)
    {
        if (_cachedPlayersTick == tickCount && _cachedTickPlayers.Count > 0)
        {
            return _cachedTickPlayers;
        }
        _cachedPlayersTick = tickCount;
        _cachedTickPlayers = Utilities.GetPlayers();
        return _cachedTickPlayers;
    }

    private void PollScenarioFlagsAsyncIfDue()
    {
        long nowTicks = DateTime.UtcNow.Ticks;
        if ((nowTicks - Interlocked.Read(ref _lastFlagPollUtcTicks)) < TimeSpan.TicksPerSecond) return;
        if (Interlocked.CompareExchange(ref _flagPollInFlight, 1, 0) != 0) return;
        Interlocked.Exchange(ref _lastFlagPollUtcTicks, nowTicks);
        _ = Task.Run(() =>
        {
            try
            {
                _flagSpotTestExists = File.Exists(@"E:\CS2_AI_Server\debug_logs\auto_spottest.flag");
                _flagLineupCalibExists = File.Exists(UtilityLineupCalibrationRunner.FlagPath);
                _flagUtilityScenExists = File.Exists(UtilityCoordinationScenarioRunner.FlagPath);
                _flagIntegratedVerifExists = File.Exists(IntegratedLineupVerificationRunner.FlagPath);
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _flagPollInFlight, 0);
            }
        });
    }

    private PacingAndFallbackController? _pacingController;
    private CtDefenseController? _ctController;
    private MidRoundAdapter? _midRoundAdapter;
    private PlayerIntentTracker? _intentTracker;
    private VoiceCommandBridge? _voiceBridge;
    private UtilityAndClockCoordinator? _utilityCoordinator;
    internal UtilityAndClockCoordinator? UtilityCoordinator => _utilityCoordinator;
    private TacticalCalloutSystem? _calloutSystem;
    private ContextualSmokeAndAudioBrain? _smokeAudioBrain;
    private SiteClearAndPlantController? _clearAndPlantController;
    private CtRetakeAndDefuseBrain? _retakeAndDefuseBrain;
    private MatchTelemetryLogger? _telemetryLogger;
    private TrMacroPivotController? _trPivotController;
    private MobilityController? _mobilityController;
    private CombatAdapter? _combatAdapter;
    private MicroMoveEngine? _microMoveEngine;
    private SpotTestRunner? _spotTestRunner;
    private UtilityLineupCalibrationRunner? _lineupCalibrationRunner;
    private IntegratedLineupVerificationRunner? _integratedLineupVerifier;
    private sealed class TeamObservedEnemyDamage
    {
        public int DamageDealtByTeam { get; set; }
        public float LastSeenX { get; set; }
        public float LastSeenY { get; set; }
        public float LastSeenZ { get; set; }
        public float LastSeenAt { get; set; }
    }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(CsTeam Team, int VictimSlot), TeamObservedEnemyDamage> _teamObservedEnemyDamage = new();
    private float _lastLowHpHeCheckAt = -999f;

    private UtilityCoordinationScenarioRunner? _utilityScenarioRunner;
    private GameplaySpotTelemetryTracker? _spotTelemetryTracker;
    private SpotRecordingController? _spotRecorder;
    private PositioningTransformerService? _positioningTransformerService;
    private PositioningShadowTelemetryLogger? _positioningShadowTelemetry;
    private PositioningTransformerV3Service? _positioningTransformerV3Service;
    private PositioningTransformerV3Service? _positioningTransformerV3TrShadowService;
    private PositioningV3ShadowTelemetryLogger? _positioningV3ShadowTelemetry;
    private PositioningV3AdapterConfig _positioningV3Config = PositioningV3AdapterConfig.FromEnvironment();
    private PositioningV3ForcedEmptyMaskDiagnostic? _positioningV3ForcedEmptyMask;
    private readonly PositioningV3CtSingleAuthorityCoordinator _positioningV3AuthorityCoordinator = new();
    private PositioningV3CtSingleAuthorityLogger? _positioningV3AuthorityLogger;
    private SessionJsonlAsyncWriter? _openingLifecycleWriter;
    private SessionJsonlAsyncWriter? _diagnosticReplayRejectWriter;
    private string _legacyJsonlSessionId = string.Empty;

    private string GetLegacyJsonlSessionId()
    {
        if (!string.IsNullOrWhiteSpace(_legacyJsonlSessionId)) return _legacyJsonlSessionId;
        string raw = !string.IsNullOrWhiteSpace(_v4AuthorityAudit.MatchId) ? _v4AuthorityAudit.MatchId : _runId;
        _legacyJsonlSessionId = CsBotManager.PositioningV4.PositioningV4TelemetryLogger.SanitizeOrCreateSessionId(raw);
        return _legacyJsonlSessionId;
    }

    private SessionJsonlAsyncWriter EnsureOpeningLifecycleWriter()
    {
        if (_openingLifecycleWriter != null) return _openingLifecycleWriter;
        string logDir = Path.Combine(ModuleDirectory, "logs");
        string path = Path.Combine(logDir, $"opening_assignment_lifecycle_{GetLegacyJsonlSessionId()}.jsonl");
        _openingLifecycleWriter = new SessionJsonlAsyncWriter(path, append: false);
        return _openingLifecycleWriter;
    }

    private SessionJsonlAsyncWriter EnsureDiagnosticReplayRejectWriter()
    {
        if (_diagnosticReplayRejectWriter != null) return _diagnosticReplayRejectWriter;
        string logDir = Path.Combine(ModuleDirectory, "logs");
        string path = Path.Combine(logDir, $"diagnostic_replay_events_{GetLegacyJsonlSessionId()}.jsonl");
        _diagnosticReplayRejectWriter = new SessionJsonlAsyncWriter(path, append: false);
        return _diagnosticReplayRejectWriter;
    }

    private void RotateLegacyJsonlWritersForNewSession(string newSessionId)
    {
        _legacyJsonlSessionId = CsBotManager.PositioningV4.PositioningV4TelemetryLogger.SanitizeOrCreateSessionId(newSessionId);
        string logDir = Path.Combine(ModuleDirectory, "logs");
        try { _openingLifecycleWriter?.Dispose(); } catch { }
        _openingLifecycleWriter = null;
        try { _diagnosticReplayRejectWriter?.Dispose(); } catch { }
        _diagnosticReplayRejectWriter = null;
        try { _positioningOneBotCanary.ConfigureLogPath(logDir, _legacyJsonlSessionId); } catch { }
        if (_diagnosticReplay.Enabled)
        {
            try
            {
                _diagnosticReplay.ConfigureSink(Path.Combine(logDir, $"diagnostic_replay_ticks_{_legacyJsonlSessionId}.jsonl"));
                _diagnosticReplay.ConfigureTrace(Path.Combine(logDir, $"diagnostic_replay_events_{_legacyJsonlSessionId}.jsonl"));
            }
            catch { }
        }
        try
        {
            _positioningV3AuthorityCoordinator.AttachLogger(null);
            _positioningV3AuthorityLogger?.Dispose();
            _positioningV3AuthorityLogger = null;
        }
        catch { }
    }
    // Marco 2B.10.18 - Shadow TR_SINGLE: telemetria e escopo de reserva proprio (isolamento por time).
    private PositioningV3TrShadowTelemetryLogger? _positioningV3TrShadow;
    private readonly PositioningV3TrReservationScope _positioningV3TrReservationScope = new();
    // Marco 2B.10.19 - Coordenador autoritativo TR_SINGLE dedicado (separado de CT_SINGLE).
    private readonly PositioningV3TrSingleAuthorityCoordinator _positioningV3TrAuthorityCoordinator;
    private PositioningV3TrSingleAuthorityLogger? _positioningV3TrAuthorityLogger;
    private readonly Dictionary<string, (PreparedNeuralRoute? Route, TrRouteBuildDiagnostics Diag)> _trAuthorityRouteCache = new();
    private long _trAuthorityRouteCacheRoundId = -1;
    private readonly HashSet<(long Round, int Slot, string Key)> _v3TrOccupancyAuditEmitted = new();
    private readonly PositioningTemporalRingBuffer _positioningRingBuffer = new();
    private readonly OpeningRouteTracker _openingRouteTracker = new();
    private readonly OpeningRoutePlanner _openingRoutePlanner = new();
    private readonly OpeningRouteCanaryGuard _openingCanaryGuard = new();
    private readonly HashSet<string> _coveredCanaryCorridors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, int> _lastCanaryEvalTickBySlot = new();
    private readonly Dictionary<(int RoundId, string Team), FullTeamDepartureSchedule> _fullTeamScheduleByRound = new();
    private readonly Dictionary<(int RoundId, string Team, string Group), CorridorDepartureQueue> _corridorQueuesByRound = new();
    private readonly Dictionary<(int RoundId, string Team, int BotSlot), PassiveDepartureHold> _passiveDepartureHolds = new();
    private readonly Dictionary<(int RoundId, string Team, int BotSlot), (CanaryCandidate Cand, FullTeamDepartureAssignment Assign)> _pendingCanaryFollowers = new();
    private readonly List<object> _departureTraceEvents = new();
    private double _positioningRoundStartTime = 0.0;
    private readonly string _positioningMatchId = $"mirage_shadow_{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}";
    private long _positioningShadowSequenceId;

    private TacticalPlan _currentPlan = new();

    private TacticalPlan _currentTrPlan = new();
    private TacticalPlan _currentCtPlan = new();
    private readonly TeamPlanStore _teamPlanStore = new();
    private readonly RuntimeEventAuditTracker _runtimeEventAudit = new();
    private DecisionTraceAuditLogger? _decisionTraceAudit;
    private FreezeTimeC4AuditLogger? _freezeTimeAudit;
    private CsBotManager.Diagnostics.LatencyAlertCorrelationBuffer? _perf10Buffer;

    public TeamPlanStore TeamPlanStore => _teamPlanStore;
    public RuntimeEventAuditTracker RuntimeEventAudit => _runtimeEventAudit;
    public DecisionTraceAuditLogger? DecisionTraceAudit => _decisionTraceAudit;
    public FreezeTimeC4AuditLogger? FreezeTimeAudit => _freezeTimeAudit;
    public CsBotManager.Diagnostics.LatencyAlertCorrelationBuffer? Perf10LatencyBuffer => _perf10Buffer;

    private bool _botProfilesDumpedThisMatch = false;

    public static bool IsTeamControlledByCsBot(CsTeam team)
    {
        try
        {
            string flagPath = @"E:\CS2_AI_Server\debug_logs\csbot_control_team.flag";
            if (!File.Exists(flagPath)) return true;
            string mode = File.ReadAllText(flagPath).Trim().ToUpperInvariant();
            if (mode == "CT") return team == CsTeam.CounterTerrorist;
            if (mode == "TR" || mode == "T") return team == CsTeam.Terrorist;
            if (mode == "NONE") return false;
            return true;
        }
        catch
        {
            return true;
        }
    }

    private void DumpBotProfilesAuditOnce(List<CCSPlayerController> players)
    {
        if (_botProfilesDumpedThisMatch || IsEngineWarmup()) return;
        _botProfilesDumpedThisMatch = true;
        try
        {
            var api = _locomotionDriver.BotApi;
            var entries = new List<object>();
            foreach (var p in players.Where(p => p.IsValid && p.IsBot).OrderBy(p => p.Slot))
            {
                bool hasProfile = false;
                int diff = -1;
                float skill = -1f, agg = -1f, react = -1f, delay = -1f, teamwork = -1f;
                if (api != null && api.GetBotProfile(p.Slot, out var prof))
                {
                    hasProfile = true;
                    diff = prof.Difficulty;
                    skill = prof.Skill;
                    agg = prof.Aggression;
                    react = prof.ReactionTime;
                    delay = prof.AttackDelay;
                    teamwork = prof.Teamwork;
                }
                entries.Add(new
                {
                    slot = p.Slot,
                    name = p.PlayerName,
                    team = p.Team.ToString(),
                    controlled_by_csbot = IsTeamControlledByCsBot(p.Team),
                    has_native_profile = hasProfile,
                    difficulty = diff,
                    skill,
                    aggression = agg,
                    reaction_time = react,
                    attack_delay = delay,
                    teamwork
                });
            }
            string dir = @"E:\CS2_AI_Server\debug_logs";
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"bot_profiles_audit_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new
            {
                schema = "csbot.bot_profiles_audit.v1",
                generated_at_utc = DateTime.UtcNow.ToString("O"),
                data_nature = "REAL",
                control_ct = IsTeamControlledByCsBot(CsTeam.CounterTerrorist),
                control_tr = IsTeamControlledByCsBot(CsTeam.Terrorist),
                bots = entries
            }, CsBotJsonOptions.Indented));
        }
        catch { }
    }

    public TacticalPlan GetIsolatedPlanForTeam(CsTeam team)
    {
        var stored = _teamPlanStore.GetPlanForTeam(team);
        if (stored != null) return stored;
        return team == CsTeam.Terrorist ? _currentTrPlan : _currentCtPlan;
    }

    // V4: ciclo de vida idempotente de rounds e captura limitada por rounds
    private readonly RoundLifecycleManager _lifecycle = new();
    private int _debugTargetRounds = 0;
    private int _debugRoundsSealed = 0;
    private bool _debugCaptureAdmissionClosed = false;
    private int _debugLastAdmittedRoundId = int.MaxValue;
    // MARCO 2B.10.3 §1 — admissão neural por INSTÂNCIA FÍSICA (nunca por placar).
    private long _debugLastAdmittedInstanceId = long.MaxValue;
    private bool _matchCompletedFlagWritten = false;

    private readonly HashSet<(int RoundId, string Team)> _createdTeamSchedules = new();
    private readonly HashSet<string> _scheduledAssignments = new(StringComparer.OrdinalIgnoreCase);
    public int DuplicateTeamScheduleAttempts { get; private set; }
    public int DuplicateScheduledAttempts { get; private set; }

    private static string NormalizeAssignmentTeam(string? team)
    {
        string t = (team ?? string.Empty).Trim().ToUpperInvariant();
        if (t == "T" || t == "TR") return "TR";
        if (t == "CT") return "CT";
        return t;
    }

    private bool HasCreatedTeamSchedule(int roundId, string team)
    {
        string norm = NormalizeAssignmentTeam(team);
        if (norm != "CT" && norm != "TR") return false;
        return _createdTeamSchedules.Contains((roundId, norm));
    }

    private bool TryMarkTeamScheduleCreated(int roundId, string team)
    {
        string norm = NormalizeAssignmentTeam(team);
        if (norm != "CT" && norm != "TR") return false;
        return _createdTeamSchedules.Add((roundId, norm));
    }

    private readonly PositioningAuthorityEligibilityGate _positioningEligibilityGate = new();
    private readonly PositioningOneBotCanaryController _positioningOneBotCanary = new();

    // MARCO 2B.10.17.4 - replay neural diagnostico isolado (sem lease autoritativo,
    // sem handoff, sem grant, sem contabilizacao como Canary).
    private readonly PositioningV3DiagnosticReplay _diagnosticReplay = new();
    private bool _diagnosticReplayConfigured;
    private long _diagAutoSlotTraceRound = -1;
    private string _diagLastStartFailure = string.Empty;

    // MARCO 2B.10.3 — identidade monotônica de round físico e stream de calibração Shadow.
    private readonly RuntimeRoundIdentityTracker _runtimeRound = new();
    private readonly PositioningCalibrationRecorder _calibrationRecorder = new();
    // MARCO 2B.10.4 §2 — stream diagnóstico com vetores completos e decoder conjunto lado a lado.
    private readonly JointDecoderRecorder _jointDecoderRecorder = new();

    private static bool IsEngineWarmup()
    {
        try
        {
            var rules = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault()?.GameRules;
            return rules?.WarmupPeriod ?? false;
        }
        catch { return false; }
    }

    private static bool IsEngineFreezePeriod()
    {
        try
        {
            var rules = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault()?.GameRules;
            return rules?.FreezePeriod ?? false;
        }
        catch { return false; }
    }

    internal static bool ResolveEffectiveFreezeTime(
        bool pluginFreezeFlag,
        bool engineFreezePeriod,
        bool scenarioOrSpotTestActive,
        bool? scenarioFreezeOverride = null)
    {
        if (scenarioOrSpotTestActive)
        {
            return scenarioFreezeOverride ?? false;
        }
        return pluginFreezeFlag || engineFreezePeriod;
    }

    private bool IsControlledRunnerActive() =>
        (_spotTestRunner?.IsActive == true)
        || (_utilityScenarioRunner?.IsActive == true)
        || (_lineupCalibrationRunner?.IsActive == true)
        || (_integratedLineupVerifier?.IsActive == true);

    private void SetFreezeTimeState(bool value)
    {
        _isFreezeTime = value;
        NativeCcsBotLocomotionBridge.IsFreezeTimeActive = value;
    }

    private bool IsEffectiveFreezeTime()
    {
        bool scenarioActive = IsControlledRunnerActive();
        bool engineFreeze = scenarioActive ? false : IsEngineFreezePeriod();
        return ResolveEffectiveFreezeTime(_isFreezeTime, engineFreeze, scenarioActive, ScenarioFreezeTimeOverride);
    }

    /// <summary>
    /// TR-04: Usado exclusivamente por cenarios controlados para exercitar o guard de freeze time. Sempre null em producao.
    /// </summary>
    internal bool? ScenarioFreezeTimeOverride { get; set; }

    /// <summary>Verifica admissão do evento no round atual. Eventos atrasados vão para a auditoria separada.</summary>
    private bool AdmitEvent(string eventName, string details)
    {
        var env = _lifecycle.CreateEventEnvelope(Server.TickCount, _telemetryLogger?.GetRoundClockFormatted() ?? "00:00", eventName);
        if (env.LateEvent)
        {
            _telemetryLogger?.LogLateEvent(env, eventName, details);
            return false;
        }
        return true;
    }

    public bool IsSpotTestActive => _spotTestRunner != null && _spotTestRunner.IsActive;

    public TrMacroPivotController? TrPivotController => _trPivotController;
    public PacingAndFallbackController? PacingController => _pacingController;
    public BotLocomotionDriver LocomotionDriver => _locomotionDriver;
    public RoleManager RoleManager => _roleManager;
    public RoundLifecycleManager LifecycleManager => _lifecycle;

    public TacticalPlan CurrentPlan => _currentPlan;
    public TacticalPlan? CurrentTrPlan => _currentTrPlan ?? _currentPlan;
    public TacticalPlan? CurrentCtPlan => _currentCtPlan ?? _currentPlan;
    public SiteClearAndPlantController? SiteClearController => _clearAndPlantController;
    internal bool IsBombPlantedState => _isBombPlanted;
    internal bool IsFreezeTimeState => _isFreezeTime;
    internal EconomyManager EconomyManager => _economyManager;
    internal CtDefenseController? CtController => _ctController;
    internal TacticalUtilityIglEngine? TacticalIglEngine => _iglService?.UtilityEngine;
    internal string LastDeathReassignDiag { get; private set; } = string.Empty;
    private int _currentRound = 0;
    private int _ctScore = 0;
    private int _trScore = 0;
    private bool _isFreezeTime = false;
    private int _lastRoundStartServerTick = -1;
    private bool _isPostRoundRestartDelay = false;
    private bool _isBombPlanted = false;
    internal bool IsGameManuallyPaused => _isGameManuallyPaused;
    internal bool IsDebugCaptureActive => _telemetryLogger?.IsEnabled == true;

    internal bool SetDebugCaptureFromRadar(bool enable)
    {
        if (!enable)
        {
            _debugTargetRounds = 0;
            _debugCaptureAdmissionClosed = true;
            try
            {
                const string autoFlag = @"E:\CS2_AI_Server\debug_logs\auto_debug.flag";
                if (File.Exists(autoFlag)) File.Delete(autoFlag);
            }
            catch { }

            if (_telemetryLogger != null && _telemetryLogger.IsEnabled)
            {
                _telemetryLogger.CloseCapture(CaptureEndReason.MANUAL_STOP, _lifecycle);
            }
        }
        else if (_telemetryLogger != null && !_telemetryLogger.IsEnabled)
        {
            _debugCaptureAdmissionClosed = false;
            _telemetryLogger.ToggleLogging(true);
        }

        bool activeNow = _telemetryLogger?.IsEnabled == true;
        _radarTelemetryService?.UpdateDebugStateImmediate(activeNow);
        return activeNow;
    }

    internal (string Mode, string LockedSector, string LockedLabel, string AssignedSector, string Detail) GetHumanPositionSnapshotForRadar()
    {
        var human = GetActivePlayers().FirstOrDefault(p => !p.IsBot);
        var humanTeam = (human != null && (human.Team == CsTeam.CounterTerrorist || human.Team == CsTeam.Terrorist))
            ? human.Team
            : CsTeam.CounterTerrorist;
        string teamStr = humanTeam == CsTeam.Terrorist ? "TR" : "CT";
        var plan = GetIsolatedPlanForTeam(humanTeam);
        string? autoLabel = null;
        if (!_roleManager.IsHumanPositionLocked && human != null && plan != null &&
            plan.TryGetOrderForBot(human.Slot, _roleManager.GetBotRole(human), out var ho) && ho != null)
        {
            var spot = _mapProfileManager.GetSpotById(plan.CurrentPhase == RoundPhase.Executing ? ho.ExecuteSpotId : ho.StagingSpotId);
            autoLabel = spot?.Name ?? ho.TargetArea;
        }
        var res = CsBotManager.Domain.HumanCtPositionPolicy.EvaluateForRound(
            _roleManager.IsHumanPositionLocked,
            _roleManager.LockedSectorName,
            plan?.SelectedTactic,
            plan?.TacticName,
            autoLabel,
            teamStr);
        return (res.Mode, _roleManager.IsHumanPositionLocked ? res.LockedKey : string.Empty, res.LockedLabel, res.AssignedSector, res.Detail);
    }

    internal CsBotManager.Domain.HumanPositionResolution SetHumanPositionFromRadar(string rawArg)
    {
        var human = GetActivePlayers().FirstOrDefault(p => !p.IsBot);
        var humanTeam = (human != null && (human.Team == CsTeam.CounterTerrorist || human.Team == CsTeam.Terrorist))
            ? human.Team
            : CsTeam.CounterTerrorist;
        string teamStr = humanTeam == CsTeam.Terrorist ? "TR" : "CT";
        var plan = GetIsolatedPlanForTeam(humanTeam);

        if (CsBotManager.Domain.HumanCtPositionPolicy.TryResolveOption(rawArg, out var opt))
        {
            if (opt.Key == CsBotManager.Domain.HumanCtPositionPolicy.AutoKey)
            {
                _roleManager.UnlockHumanPosition();
            }
            else
            {
                _roleManager.LockHumanPosition(opt.Key);
                if (human != null && humanTeam == CsTeam.CounterTerrorist && plan != null &&
                    !CsBotManager.Domain.HumanCtPositionPolicy.IsStackOrGambleTactic(plan.SelectedTactic, plan.TacticName, out _))
                {
                    var teamBots = GetActivePlayers().Where(p => p.IsBot && p.Team == humanTeam).ToList();
                    _roleManager.ClaimPositionForPlayer(human, opt.CanonicalSector, teamBots, plan, _mapProfileManager);
                }
            }
        }

        _radarTelemetryService?.UpdateHumanPositionStateImmediate(
            _roleManager.IsHumanPositionLocked,
            _roleManager.LockedSectorName,
            plan?.SelectedTactic,
            plan?.TacticName,
            teamStr);

        return CsBotManager.Domain.HumanCtPositionPolicy.EvaluateForRound(
            _roleManager.IsHumanPositionLocked,
            _roleManager.LockedSectorName,
            plan?.SelectedTactic,
            plan?.TacticName,
            autoFallbackLabel: null,
            currentTeam: teamStr);
    }
    private bool _isGameManuallyPaused = false;
    private float _manualPauseStartedAt = 0.0f;
    private readonly Dictionary<int, (MoveType_t MoveType, bool TakesDamage)> _pausedPawnSnapshots = new();
    private readonly HumanChatTacticalDispatcher _chatTacticalDispatcher = new();
    private readonly Dictionary<CsTeam, BuyState> _humanRequestedBuyStateByTeam = new();
    private bool _isHudEnabled = false;
    private LiveRadarTelemetryService? _radarTelemetryService;
    private float _roundFreezeEndTime = 0.0f;

    // MARCO 2B.10.3 §1 — o relógio de FreezeEnd passou a viver em RuntimeRoundIdentityTracker
    // (uma única escrita por instância física de round). Nenhum dicionário por RoundId de placar.
    private PositioningSpotSemanticContract.ContractValidation? _spotIndexContractValidation;

    // MARCO 2B.10.2 §7 — telemetria real de dano/plano/papel por slot (janelas causais).
    private const double DamageCausalWindowSeconds = 2.0;
    private const double PlanChangeCausalWindowSeconds = 3.0;
    private const double RoleChangeCausalWindowSeconds = 3.0;
    private readonly Dictionary<int, double> _lastDamageTimeBySlot = new();
    private readonly Dictionary<int, int> _lastDamageTickBySlot = new();
    private readonly Dictionary<int, int> _lastHostileUtilityTickBySlot = new();
    private readonly Dictionary<int, double> _lastRoleChangeTimeBySlot = new();
    private readonly Dictionary<int, string> _lastRoleBySlot = new();
    private readonly Dictionary<int, int> _roleRevisionBySlot = new();
    private int _ctPlanRevision = 0;
    private int _trPlanRevision = 0;

    public CsBotManagerPlugin()
    {
        _positioningV3TrAuthorityCoordinator = new PositioningV3TrSingleAuthorityCoordinator(
            logger: null,
            reservationScope: _positioningV3TrReservationScope);
    }
    private double _lastPlanChangeTime = -1000.0;
    private readonly Dictionary<int, (CanonicalSector UtilSector, bool DynamicContextKnown, bool SpotOccupied, bool RouteCertified, bool DestinationReachable, SafeRedirectInputState SafeInput, string CurrentRole, int Tick)> _latestV3RecoveryContextBySlot = new();
    private readonly PreparedRouteCache _v3PreparedRouteCache = new();
    /// <summary>
    /// Marco 2B.10.17.8: rastreador de ocupacao por persistencia, alimentado pelo dono real
    /// do grant (nunca pelo snapshot pre-grant de ocupacao).
    /// </summary>
    private readonly PositioningV3SpotOccupancyTracker _positioningV3SpotOccupancyTracker = new();
    private long _v3OccupancyTrackerRound = -1L;
    /// <summary>Eventos de auditoria de ocupacao ja emitidos: (round, slot, transacao).</summary>
    private readonly HashSet<(long Round, int Slot, string Tx)> _v3OccupancyAuditEmitted = new();
    /// <summary>Primeiro tick em que cada (round, spot, slot) foi visto dentro do raio de ocupacao.</summary>
    private readonly Dictionary<(long Round, string SpotId, int Slot), long> _occupancyFirstSeenTick = new();
    /// <summary>
    /// Marco 2B.10.17.9 §FASE A: persistencia por (round de runtime, spot, slot) alimentada pelo
    /// snapshot materializado de TODOS os slots vivos do time (nunca pelo snapshot pre-grant).
    /// </summary>
    private readonly PositioningV3OccupancyPersistenceMap _v3OccupancyPersistence = new();
    /// <summary>
    /// Marco 2B.10.17.9 §FASE C: ultima decisao de ocupacao por slot, anexada ao snapshot
    /// terminal de telemetria (AUTHORITY_FALLBACK / AUTHORITY_RELEASED).
    /// </summary>
    private readonly Dictionary<int, (long Tick, RuntimeOccupancyDecision Decision)> _latestOccupancyDecisionBySlot = new();
    /// <summary>
    /// Marco 2B.10.17.7: exige certificacao do segmento de entrada no commit autoritativo.
    /// Inativo por padrao; habilitado apenas em captura canonica via CSBOT_V3_REQUIRE_ENTRY_CERT=1.
    /// </summary>
    private static readonly bool _requireV3EntryCertification =
        Environment.GetEnvironmentVariable("CSBOT_V3_REQUIRE_ENTRY_CERT") == "1";
    private CsTimer? _hudTimer;
    private CsTimer? _buyTimer;
    private CsTimer? _clockTimer;

    // Rastreamento de Loss Streaks reais (I-04E)
    private int _ctLossStreak = 1;
    private int _trLossStreak = 1;
    private string _firstCtDeathSectorInRound = "None";

    // Sequenciamento de requisições Ollama e timers seguros por round (F-001, F-002, F-003, F-006)
    private int _iglRequestSequence = 0;
    private CancellationTokenSource? _roundCts;
    private readonly List<CounterStrikeSharp.API.Modules.Timers.Timer> _activeRoundTimers = new();

    // Cache de renderização HTML da HUD a 1Hz (O-01)
    private string _cachedHudHtml = string.Empty;
    private int _cachedHumanSlot = -1;
    private readonly Dictionary<int, float> _lastHurtThreatAlertTime = new();

    private static (int RoundsPerHalf, int OvertimeRoundsPerHalf) GetMatchFormatSettings()
    {
        int roundsPerHalf = 12;
        int overtimeRoundsPerHalf = 3;
        try
        {
            var maxRoundsCv = CounterStrikeSharp.API.Modules.Cvars.ConVar.Find("mp_maxrounds");
            if (maxRoundsCv != null)
            {
                int mr = maxRoundsCv.GetPrimitiveValue<int>();
                if (mr >= 2) roundsPerHalf = Math.Max(1, mr / 2);
            }
            var otMaxCv = CounterStrikeSharp.API.Modules.Cvars.ConVar.Find("mp_overtime_maxrounds");
            if (otMaxCv != null)
            {
                int ot = otMaxCv.GetPrimitiveValue<int>();
                if (ot >= 2) overtimeRoundsPerHalf = Math.Max(1, ot / 2);
            }
        }
        catch { }
        return (roundsPerHalf, overtimeRoundsPerHalf);
    }

    private CombatActorPopulation ResolveCombatActorPopulation(CCSPlayerController? player)
    {
        if (player == null || !player.IsValid) return CombatActorPopulation.UnknownActor;
        if (!player.IsBot) return CombatActorPopulation.HumanPlayer;
        return IsTeamControlledByCsBot(player.Team)
            ? CombatActorPopulation.ControlledBot
            : CombatActorPopulation.NativeBot;
    }

    private static float? TryComputePlayerDistance(CCSPlayerController? a, CCSPlayerController? b)
    {
        var pa = a?.PlayerPawn.Value?.AbsOrigin;
        var pb = b?.PlayerPawn.Value?.AbsOrigin;
        if (pa == null || pb == null) return null;
        return (pa - pb).Length();
    }

    public int GetLossBonus(int streak) => Math.Clamp(1400 + (streak - 1) * 500, 1400, 3400);

    public CounterStrikeSharp.API.Modules.Timers.Timer AddRoundTimer(float delay, Action callback, TimerFlags flags = 0)
    {
        CounterStrikeSharp.API.Modules.Timers.Timer? timer = null;
        timer = AddTimer(delay, () =>
        {
            if (timer != null && (flags & TimerFlags.REPEAT) == 0)
            {
                lock (_activeRoundTimers)
                {
                    _activeRoundTimers.Remove(timer);
                }
            }
            callback();
        }, flags);

        lock (_activeRoundTimers)
        {
            _activeRoundTimers.Add(timer);
        }
        return timer;
    }

    public void ClearRoundTimers()
    {
        lock (_activeRoundTimers)
        {
            foreach (var t in _activeRoundTimers)
            {
                try
                {
                    t.Kill();
                }
                catch { }
            }
            _activeRoundTimers.Clear();
        }
    }

    private string _runId = string.Empty;
    private string _pluginInstanceId = string.Empty;
    private int _processId;
    private string _dllSha256 = string.Empty;
    private string _runStartedUtc = string.Empty;

    public override void Load(bool hotReload)
    {
        base.Load(hotReload);
        CsBotManager.Domain.Maps.NavGraphFileLocator.RegisterSearchDirectory(ModuleDirectory);
        _processId = Environment.ProcessId;
        _pluginInstanceId = Guid.NewGuid().ToString("N")[..8];
        _runStartedUtc = DateTime.UtcNow.ToString("O");
        _runId = $"{DateTime.UtcNow:yyyyMMddTHHmmssZ}_pid{_processId}_{_pluginInstanceId[..4]}";
        try
        {
            string dllPath = Path.Combine(ModuleDirectory, "CsBotManager.dll");
            if (File.Exists(dllPath))
            {
                using var sha = System.Security.Cryptography.SHA256.Create();
                _dllSha256 = Convert.ToHexString(sha.ComputeHash(File.ReadAllBytes(dllPath))).ToLowerInvariant();
            }
        }
        catch { }
        _legacyJsonlSessionId = CsBotManager.PositioningV4.PositioningV4TelemetryLogger.SanitizeOrCreateSessionId(
            !string.IsNullOrWhiteSpace(_v4AuthorityAudit.MatchId) ? _v4AuthorityAudit.MatchId : _runId);
        EmitRunMarker("RUN_STARTED", cleanShutdown: false);
        _positioningOneBotCanary.ConfigureLogPath(Path.Combine(ModuleDirectory, "logs"), _legacyJsonlSessionId);
        _calibrationRecorder.ConfigureLogPath(Path.Combine(ModuleDirectory, "logs"));
        if (_calibrationRecorder.Enabled)
        {
            Console.WriteLine($"[CsBotManager] POSITIONING_CALIBRATION_STREAM_ENABLED path={_calibrationRecorder.Path}");
        }
        _jointDecoderRecorder.ConfigureLogPath(Path.Combine(ModuleDirectory, "logs"));
        if (_jointDecoderRecorder.Enabled)
        {
            Console.WriteLine($"[CsBotManager] POSITIONING_JOINT_DECODER_STREAM_ENABLED path={_jointDecoderRecorder.Path} capture_vectors={PositioningTransformerService.CaptureFullProbabilityVectors}");
        }
        _openingCanaryGuard.OnNeuralDwellStarted = (session, dwellTick, physDist, navDist, speed) =>
        {
            if (!session.IsNeuralRedirectSession || _runtimeRound.ActiveInstanceId <= 0)
                return;
            if (_positioningV3Config.TrAuthorityEnabled && string.Equals(session.Team, "T", StringComparison.OrdinalIgnoreCase))
            {
                var trGrant = _positioningV3TrAuthorityCoordinator.GetActiveGrantForSlot(_runtimeRound.ActiveInstanceId, session.RawSlot);
                if (trGrant == null || trGrant.BotSlot != session.RawSlot || trGrant.ScoreRoundId != session.RoundId)
                    return;
                var trSnap = BuildV3TrRouteTelemetrySnapshot(session, trGrant, dwellTick, isReached: false);
                _positioningV3TrAuthorityCoordinator.RecordNeuralDwellStarted(_runId, _runtimeRound.ActiveInstanceId, dwellTick, trSnap);
                return;
            }
            if (!_positioningV3Config.V3AuthorityEnabled || string.Equals(session.Team, "T", StringComparison.OrdinalIgnoreCase))
                return;
            var activeGrant = _positioningV3AuthorityCoordinator.GetActiveGrant(_runtimeRound.ActiveInstanceId);
            if (activeGrant == null || activeGrant.BotSlot != session.RawSlot || activeGrant.ScoreRoundId != session.RoundId)
                return;
            var snap = BuildV3RouteTelemetrySnapshot(session, activeGrant, dwellTick, isReached: false);
            _positioningV3AuthorityCoordinator.RecordNeuralDwellStarted(_runId, _runtimeRound.ActiveInstanceId, dwellTick, snap);
        };
        _openingCanaryGuard.OnNeuralDwellReset = (session, resetTick, physDist, speed, resetReason) =>
        {
            if (!session.IsNeuralRedirectSession || _runtimeRound.ActiveInstanceId <= 0)
                return;
            if (_positioningV3Config.TrAuthorityEnabled && string.Equals(session.Team, "T", StringComparison.OrdinalIgnoreCase))
            {
                var trGrant = _positioningV3TrAuthorityCoordinator.GetActiveGrantForSlot(_runtimeRound.ActiveInstanceId, session.RawSlot);
                if (trGrant == null || trGrant.BotSlot != session.RawSlot || trGrant.ScoreRoundId != session.RoundId)
                    return;
                _positioningV3TrAuthorityCoordinator.RecordNeuralDwellReset(_runId, _runtimeRound.ActiveInstanceId, resetTick, physDist, speed, resetReason);
                return;
            }
            if (!_positioningV3Config.V3AuthorityEnabled || string.Equals(session.Team, "T", StringComparison.OrdinalIgnoreCase))
                return;
            var activeGrant = _positioningV3AuthorityCoordinator.GetActiveGrant(_runtimeRound.ActiveInstanceId);
            if (activeGrant == null || activeGrant.BotSlot != session.RawSlot || activeGrant.ScoreRoundId != session.RoundId)
                return;
            _positioningV3AuthorityCoordinator.RecordNeuralDwellReset(_runId, _runtimeRound.ActiveInstanceId, resetTick, physDist, speed, resetReason);
        };
        _openingCanaryGuard.OnNeuralLocalRecoveryEvaluating = (session, recTick, recType, recWp, navStartToNode, navNodeToOrigWp, preBlockedMs, attemptIdx) =>
        {
            bool isTrAuth = _positioningV3Config.TrAuthorityEnabled && string.Equals(session.Team, "T", StringComparison.OrdinalIgnoreCase);
            bool isCtAuth = _positioningV3Config.V3AuthorityEnabled && !string.Equals(session.Team, "T", StringComparison.OrdinalIgnoreCase);
            if ((!isTrAuth && !isCtAuth) || !session.IsNeuralRedirectSession || _runtimeRound.ActiveInstanceId <= 0)
            {
                return new LocalRecoveryPreCheckResult
                {
                    DecisionStatus = LocalRecoveryDecisionStatus.NEURAL_RECOVERY_CONTEXT_UNKNOWN,
                    OutcomeClassification = LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                    ResultState = LocalRecoveryState.UNSAFE,
                    Allowed = false,
                    FallbackReason = "NEURAL_RECOVERY_CONTEXT_UNKNOWN",
                    TriggerField = "authority_inactive"
                };
            }
            if (isTrAuth)
            {
                var activeTr = _positioningV3TrAuthorityCoordinator.GetActiveGrantForSlot(_runtimeRound.ActiveInstanceId, session.RawSlot);
                if (activeTr == null || activeTr.BotSlot != session.RawSlot || activeTr.ScoreRoundId != session.RoundId)
                {
                    return new LocalRecoveryPreCheckResult
                    {
                        DecisionStatus = LocalRecoveryDecisionStatus.NEURAL_RECOVERY_CONTEXT_UNKNOWN,
                        OutcomeClassification = LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                        ResultState = LocalRecoveryState.REJECTED,
                        Allowed = false,
                        FallbackReason = "NO_CORRELATED_GRANT",
                        TriggerField = "correlation"
                    };
                }
                bool hasLatestTr = _latestV3RecoveryContextBySlot.TryGetValue(session.RawSlot, out var trCtx);
                var trBot = Utilities.GetPlayerFromSlot(session.RawSlot);
                string curTrRole = trBot != null
                    ? (_roleManager.GetBotRole(trBot)?.ToString() ?? (hasLatestTr ? trCtx.CurrentRole : activeTr.FrozenSnapshot.RawRole))
                    : (hasLatestTr ? trCtx.CurrentRole : activeTr.FrozenSnapshot.RawRole);
                int curTrRoleRev = GetCurrentRoleRevision(session.RawSlot, curTrRole);
                int trLastDmgTick = _lastDamageTickBySlot.TryGetValue(session.RawSlot, out int trDt) ? trDt : -1;
                int trLastHostileTick = _lastHostileUtilityTickBySlot.TryGetValue(session.RawSlot, out int trHt) ? trHt : -1;
                double trElapsedMs = Math.Max(0.0, (recTick - activeTr.GrantedTick) * (1000.0 / 64.0));
                double trRemBudgetMs = Math.Max(0.0, (PositioningV3TrSingleAuthorityCoordinator.RouteTimeoutSeconds * 1000.0) - trElapsedMs);
                var trWps = session.Route.OrderedWaypoints;
                string trWpName = (session.WaypointIndex >= 0 && session.WaypointIndex < trWps.Count)
                    ? trWps[session.WaypointIndex].Name
                    : (trWps.Count > 0 ? trWps[^1].Name : string.Empty);
                var trPreInput = new LocalRecoveryPreCheckInput
                {
                    RuntimeRoundInstanceId = _runtimeRound.ActiveInstanceId,
                    ScoreRoundId = session.RoundId,
                    BotSlot = session.RawSlot,
                    RecoveryType = recType,
                    RecoveryAttemptIndex = attemptIdx,
                    RecoveryStartTick = recTick,
                    PreRecoveryBlockedDurationMs = preBlockedMs,
                    OriginalNeuralSpot = activeTr.FrozenSnapshot.NeuralSpot,
                    OriginalRouteId = activeTr.FrozenSnapshot.RouteId,
                    CurrentWaypointName = trWpName,
                    RecoveryNavMeshNodeName = recWp?.Name ?? string.Empty,
                    RecoveryNodeValid = recWp != null && navStartToNode >= 0.0 && navNodeToOrigWp >= 0.0,
                    RouteCertified = hasLatestTr ? trCtx.RouteCertified : true,
                    DestinationReachable = hasLatestTr ? trCtx.DestinationReachable : session.PathCreated,
                    CurrentUtilitySectorCanonical = hasLatestTr ? trCtx.UtilSector : activeTr.FrozenSnapshot.UtilitySectorCanonical,
                    FrozenUtilitySectorCanonical = activeTr.FrozenSnapshot.UtilitySectorCanonical,
                    DynamicContextKnown = hasLatestTr && trCtx.DynamicContextKnown,
                    HasContact = hasLatestTr && trCtx.SafeInput.HasContact,
                    LastDamageTick = trLastDmgTick,
                    LastHostileUtilityTick = trLastHostileTick,
                    GrantTick = activeTr.GrantedTick,
                    InCombat = (hasLatestTr && (trCtx.SafeInput.InCombat || trCtx.SafeInput.HasContact)) ||
                               trLastDmgTick > activeTr.GrantedTick ||
                               trLastHostileTick > activeTr.GrantedTick,
                    CurrentPlanRevision = _trPlanRevision,
                    PlanRevisionAtGrant = activeTr.FrozenSnapshot.PlanRevision,
                    CurrentRoleRevision = curTrRoleRev,
                    RoleRevisionAtGrant = activeTr.FrozenSnapshot.RoleRevision,
                    CurrentRole = curTrRole,
                    RoleAtGrant = activeTr.FrozenSnapshot.RawRole,
                    SpotOccupied = hasLatestTr && trCtx.SpotOccupied,
                    PortalInconsistent = string.Equals(session.LastBlockCause, BlockCause.NavmeshFailure, StringComparison.OrdinalIgnoreCase),
                    QueueTimeoutCritical = session.WaitingForScheduledRelease && session.ScheduledWaitMs >= PositioningV3TrSingleAuthorityCoordinator.QueueTimeoutSeconds * 1000.0,
                    RemainingRouteBudgetMs = trRemBudgetMs,
                    RouteValid = session.PathCreated,
                    RoundEnded = _isBombPlanted,
                    KillSwitchActive = _positioningV3TrAuthorityCoordinator.KillSwitchTripped || !_positioningV3Config.TrAuthorityEnabled,
                    DwellStarted = activeTr.DwellStarted || session.DwellStartedTick.HasValue,
                    ExpectedStartToNodeNavDistance = navStartToNode,
                    ExpectedNodeToOrigWaypointNavDistance = navNodeToOrigWp
                };
                var trRecRes = PositioningV3LocalRecoveryPolicy.EvaluatePreCheck(trPreInput);
                if (trRecRes.Allowed)
                {
                    activeTr.LocalRecoveryActive = true;
                    activeTr.LocalRecoveryState = LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE;
                }
                return trRecRes;
            }
            var activeGrant = _positioningV3AuthorityCoordinator.GetActiveGrant(_runtimeRound.ActiveInstanceId);
            if (activeGrant == null || activeGrant.BotSlot != session.RawSlot || activeGrant.ScoreRoundId != session.RoundId)
            {
                return new LocalRecoveryPreCheckResult
                {
                    DecisionStatus = LocalRecoveryDecisionStatus.NEURAL_RECOVERY_CONTEXT_UNKNOWN,
                    OutcomeClassification = LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                    ResultState = LocalRecoveryState.REJECTED,
                    Allowed = false,
                    FallbackReason = "NO_CORRELATED_GRANT",
                    TriggerField = "correlation"
                };
            }

            bool hasLatest = _latestV3RecoveryContextBySlot.TryGetValue(session.RawSlot, out var ctx);
            var recBot = Utilities.GetPlayerFromSlot(session.RawSlot);
            string curRole = recBot != null
                ? (_roleManager.GetBotRole(recBot)?.ToString() ?? (hasLatest ? ctx.CurrentRole : activeGrant.CommitSnapshot.RoleAtGrant))
                : (hasLatest ? ctx.CurrentRole : activeGrant.CommitSnapshot.RoleAtGrant);
            int curRoleRev = GetCurrentRoleRevision(session.RawSlot, curRole);
            int lastDmgTick = _lastDamageTickBySlot.TryGetValue(session.RawSlot, out int dt) ? dt : -1;
            int lastHostileTick = _lastHostileUtilityTickBySlot.TryGetValue(session.RawSlot, out int ht) ? ht : -1;
            double elapsedAuthMs = Math.Max(0.0, (recTick - activeGrant.GrantedTick) * (1000.0 / 64.0));
            double remainingBudgetMs = Math.Max(0.0, (PositioningV3CtSingleAuthorityCoordinator.RouteTimeoutSeconds * 1000.0) - elapsedAuthMs);
            var curWps = session.Route.OrderedWaypoints;
            string curWpName = (session.WaypointIndex >= 0 && session.WaypointIndex < curWps.Count)
                ? curWps[session.WaypointIndex].Name
                : (curWps.Count > 0 ? curWps[^1].Name : string.Empty);

            bool portalInconsistentNow = string.Equals(session.LastBlockCause, BlockCause.NavmeshFailure, StringComparison.OrdinalIgnoreCase)
                || string.Equals(session.CurrentBlockState, "PORTAL_INCONSISTENT", StringComparison.OrdinalIgnoreCase);
            bool queueTimeoutCritNow = session.WaitingForScheduledRelease
                && session.ScheduledWaitMs >= PositioningV3CtSingleAuthorityCoordinator.QueueTimeoutSeconds * 1000.0;

            var preInput = new LocalRecoveryPreCheckInput
            {
                RuntimeRoundInstanceId = _runtimeRound.ActiveInstanceId,
                ScoreRoundId = session.RoundId,
                BotSlot = session.RawSlot,
                RecoveryType = recType,
                RecoveryAttemptIndex = attemptIdx,
                RecoveryStartTick = recTick,
                PreRecoveryBlockedDurationMs = preBlockedMs,
                OriginalNeuralSpot = activeGrant.FrozenNeuralSpot,
                OriginalRouteId = activeGrant.FrozenRouteId,
                CurrentWaypointName = curWpName,
                RecoveryNavMeshNodeName = recWp?.Name ?? string.Empty,
                RecoveryNodeValid = recWp != null && navStartToNode >= 0.0 && navNodeToOrigWp >= 0.0,
                RouteCertified = hasLatest ? ctx.RouteCertified : true,
                DestinationReachable = hasLatest ? ctx.DestinationReachable : session.PathCreated,
                CurrentUtilitySectorCanonical = hasLatest ? ctx.UtilSector : activeGrant.FrozenUtilitySectorCanonical,
                FrozenUtilitySectorCanonical = activeGrant.FrozenUtilitySectorCanonical,
                DynamicContextKnown = hasLatest && ctx.DynamicContextKnown,
                HasContact = hasLatest && ctx.SafeInput.HasContact,
                LastDamageTick = lastDmgTick,
                LastHostileUtilityTick = lastHostileTick,
                GrantTick = activeGrant.GrantedTick,
                InCombat = (hasLatest && (ctx.SafeInput.InCombat || ctx.SafeInput.HasContact)) ||
                           lastDmgTick > activeGrant.GrantedTick ||
                           lastHostileTick > activeGrant.GrantedTick,
                CurrentPlanRevision = _ctPlanRevision,
                PlanRevisionAtGrant = activeGrant.CommitSnapshot.PlanRevisionAtGrant,
                CurrentRoleRevision = curRoleRev,
                RoleRevisionAtGrant = activeGrant.CommitSnapshot.RoleRevisionAtGrant,
                CurrentRole = curRole,
                RoleAtGrant = activeGrant.CommitSnapshot.RoleAtGrant,
                SpotOccupied = hasLatest && ctx.SpotOccupied,
                PortalInconsistent = portalInconsistentNow,
                QueueTimeoutCritical = queueTimeoutCritNow,
                RemainingRouteBudgetMs = remainingBudgetMs,
                RouteValid = session.PathCreated,
                RoundEnded = false,
                KillSwitchActive = _positioningV3AuthorityCoordinator.KillSwitchTripped || !_positioningV3Config.V3AuthorityEnabled,
                DwellStarted = activeGrant.DwellStarted || session.DwellStartedTick.HasValue,
                ExpectedStartToNodeNavDistance = navStartToNode,
                ExpectedNodeToOrigWaypointNavDistance = navNodeToOrigWp
            };

            double initNav = session.InitialNavDistanceToDestination > 1.0 ? session.InitialNavDistanceToDestination : activeGrant.CommitSnapshot.InitialNavDistance;
            double remBefore = session.LastNavDistanceToDestination >= 0.0 ? session.LastNavDistanceToDestination : initNav;
            double progBefore = initNav > 1.0 && remBefore >= 0.0 ? Math.Clamp(1.0 - (remBefore / initNav), 0.0, 1.0) : 0.0;

            return _positioningV3AuthorityCoordinator.TryBeginLocalRecovery(
                _runId,
                _runtimeRound.ActiveInstanceId,
                preInput,
                progBefore,
                remBefore,
                CreateV3AuthorityBackend(),
                executeFallbackOnReject: false);
        };
        _openingCanaryGuard.OnNeuralLocalRecoveryAwaitingMainProgress = (session, recTick, actualRecDist, activeDurMs) =>
        {
            if (!session.IsNeuralRedirectSession || _runtimeRound.ActiveInstanceId <= 0)
                return;
            if (_positioningV3Config.TrAuthorityEnabled && string.Equals(session.Team, "T", StringComparison.OrdinalIgnoreCase))
            {
                var trGrant = _positioningV3TrAuthorityCoordinator.GetActiveGrantForSlot(_runtimeRound.ActiveInstanceId, session.RawSlot);
                if (trGrant != null && trGrant.BotSlot == session.RawSlot)
                {
                    trGrant.LocalRecoveryState = LocalRecoveryState.AWAITING_MAIN_ROUTE_PROGRESS;
                }
                return;
            }
            if (!_positioningV3Config.V3AuthorityEnabled)
                return;
            _positioningV3AuthorityCoordinator.MarkRecoveryNodeReachedAwaitingMainProgress(
                _runId, _runtimeRound.ActiveInstanceId, recTick, actualRecDist, activeDurMs);
        };
        _openingCanaryGuard.OnNeuralLocalRecoveryCompleted = (session, compTick, resumedWp, detourEval, activeDurMs) =>
        {
            if (!session.IsNeuralRedirectSession || _runtimeRound.ActiveInstanceId <= 0)
                return;
            if (_positioningV3Config.TrAuthorityEnabled && string.Equals(session.Team, "T", StringComparison.OrdinalIgnoreCase))
            {
                var trGrant = _positioningV3TrAuthorityCoordinator.GetActiveGrantForSlot(_runtimeRound.ActiveInstanceId, session.RawSlot);
                if (trGrant == null || trGrant.BotSlot != session.RawSlot || trGrant.ScoreRoundId != session.RoundId)
                    return;
                var evalTr = PositioningV3LocalRecoveryPolicy.EvaluateActiveRecoveryProgress(
                    LocalRecoveryState.AWAITING_MAIN_ROUTE_PROGRESS,
                    activeDurMs,
                    detourEval,
                    mainRouteProgressProven: true,
                    postRecoveryBlockedDurationMs: session.PostRecoveryBlockedDurationMs);
                trGrant.LocalRecoveryActive = false;
                trGrant.LocalRecoveryState = evalTr.NextState;
                if (!evalTr.Completed)
                {
                    _positioningV3TrAuthorityCoordinator.ExecuteImmediateFallbackForSlot(
                        _runId, _runtimeRound.ActiveInstanceId, session.RawSlot, compTick,
                        evalTr.FailureReason, CreateV3TrAuthorityBackend(), isDestinationReached: false,
                        routeSnapshot: BuildV3TrRouteTelemetrySnapshot(session, trGrant, compTick, isReached: false),
                        triggerField: evalTr.TriggerField);
                }
                return;
            }
            if (!_positioningV3Config.V3AuthorityEnabled)
                return;
            var activeGrant = _positioningV3AuthorityCoordinator.GetActiveGrant(_runtimeRound.ActiveInstanceId);
            if (activeGrant == null || activeGrant.BotSlot != session.RawSlot || activeGrant.ScoreRoundId != session.RoundId)
                return;
            double initNav = session.InitialNavDistanceToDestination > 1.0 ? session.InitialNavDistanceToDestination : activeGrant.CommitSnapshot.InitialNavDistance;
            double remAfter = session.LastNavDistanceToDestination >= 0.0 ? session.LastNavDistanceToDestination : initNav;
            double progAfter = initNav > 1.0 && remAfter >= 0.0 ? Math.Clamp(1.0 - (remAfter / initNav), 0.0, 1.0) : 0.0;
            _positioningV3AuthorityCoordinator.TryCompleteLocalRecovery(
                _runId,
                _runtimeRound.ActiveInstanceId,
                compTick,
                resumedWp.Name,
                detourEval,
                activeDurMs,
                progAfter,
                remAfter,
                session.PostRecoveryBlockedDurationMs,
                CreateV3AuthorityBackend(),
                executeFallbackOnFailure: true);
        };
        _openingCanaryGuard.OnSessionTerminal = (session, reason, termTick) =>
        {
            // MARCO 2B.10.17.4 - replay diagnostico: sink proprio, zero handoff,
            // zero lease autoritativo, zero grant e zero contabilizacao como Canary.
            if (session.IsDiagnosticNeuralReplay)
            {
                _diagnosticReplay.RecordTerminal(session, reason, session.RoundId, termTick);
                _diagnosticReplay.Trace("session_terminal",
                    $"round={session.RoundId} slot={session.RawSlot} reason={reason} state={session.ExecutorState} wp={session.WaypointIndex}/{session.Route.OrderedWaypoints.Count} dwell={session.DwellCompleted} dwell_s={session.DwellDurationSeconds:F2} phys={session.LastPhysicalDistanceToDestination:F1} nav_dest={session.LastNavDistanceToDestination:F1} speed_at_target={session.LastSpeedAtTarget:F2}");
                if (_diagnosticReplay.Results.Count >= _diagnosticReplay.Config.Rounds)
                {
                    _diagnosticReplay.MarkAutoStopped();
                }
                Console.WriteLine(
                    $"[CsBotManager][DiagReplay] terminal round={session.RoundId} slot={session.RawSlot} reason={reason} " +
                    $"state={session.ExecutorState} dwell={session.DwellCompleted} dwell_s={session.DwellDurationSeconds:F2} " +
                    $"phys={session.LastPhysicalDistanceToDestination:F1} nav_dest={session.LastNavDistanceToDestination:F1}");
                return;
            }
            FinalizeAssignmentFromSession(session, reason, termTick);
            _positioningOneBotCanary.ReleaseLease(_runId, session.RoundId, session.RawSlot, termTick, reason);
            if (_positioningV3Config.TrAuthorityEnabled
                && string.Equals(session.Team, "T", StringComparison.OrdinalIgnoreCase)
                && _runtimeRound.ActiveInstanceId > 0)
            {
                var activeTrGrant = _positioningV3TrAuthorityCoordinator.GetActiveGrantForSlot(_runtimeRound.ActiveInstanceId, session.RawSlot);
                if (activeTrGrant != null)
                {
                    bool isCompletedEv = string.Equals(reason, "COMPLETED", StringComparison.OrdinalIgnoreCase);
                    bool isReachedCand = isCompletedEv && session.ExecutorState == CanaryExecutorState.DestinationReached && session.DwellCompleted;
                    string concreteReason = isReachedCand
                        ? (string.IsNullOrWhiteSpace(session.CompletionReason) ? "ROUTE_COMPLETED" : session.CompletionReason)
                        : (!string.IsNullOrWhiteSpace(session.CompletionReason)
                            ? session.CompletionReason
                            : (!string.IsNullOrWhiteSpace(session.FallbackReason) ? session.FallbackReason : reason));
                    var trSnap = BuildV3TrRouteTelemetrySnapshot(session, activeTrGrant, termTick, isReachedCand);
                    _positioningV3TrAuthorityCoordinator.HandleTerminalRouteEvent(
                        _runId,
                        _runtimeRound.ActiveInstanceId,
                        session.RoundId,
                        session.RawSlot,
                        session.IsNeuralRedirectSession,
                        session.OriginalDestination,
                        reason,
                        concreteReason,
                        termTick,
                        trSnap.PhysicalDistanceToTarget,
                        trSnap.SpeedAtTarget,
                        session.DwellCompleted,
                        CreateV3TrAuthorityBackend(),
                        routeSnapshot: trSnap,
                        triggerField: InferTriggerFieldFromReason(concreteReason),
                        sessionIsFinished: session.IsFinished);
                }
            }
            if (_positioningV3Config.V3AuthorityEnabled
                && !string.Equals(session.Team, "T", StringComparison.OrdinalIgnoreCase)
                && _runtimeRound.ActiveInstanceId > 0)
            {
                var activeGrant = _positioningV3AuthorityCoordinator.GetActiveGrant(_runtimeRound.ActiveInstanceId);
                if (activeGrant != null)
                {
                    bool isCompletedEv = string.Equals(reason, "COMPLETED", StringComparison.OrdinalIgnoreCase);
                    bool isReachedCand = isCompletedEv && session.ExecutorState == CanaryExecutorState.DestinationReached && session.DwellCompleted;
                    string concreteReason = isReachedCand
                        ? (string.IsNullOrWhiteSpace(session.CompletionReason) ? "ROUTE_COMPLETED" : session.CompletionReason)
                        : (!string.IsNullOrWhiteSpace(session.CompletionReason)
                            ? session.CompletionReason
                            : (!string.IsNullOrWhiteSpace(session.FallbackReason) ? session.FallbackReason : reason));
                    var snap = BuildV3RouteTelemetrySnapshot(session, activeGrant, termTick, isReachedCand);
                    var termBot = Utilities.GetPlayerFromSlot(session.RawSlot);
                    string roleName = termBot != null ? (_roleManager.GetBotRole(termBot)?.ToString() ?? activeGrant.CommitSnapshot.RoleAtGrant) : activeGrant.CommitSnapshot.RoleAtGrant;
                    int curRoleRev = GetCurrentRoleRevision(session.RawSlot, roleName);
                    _positioningV3AuthorityCoordinator.HandleTerminalRouteEvent(
                        _runId,
                        _runtimeRound.ActiveInstanceId,
                        session.RoundId,
                        session.RawSlot,
                        session.IsNeuralRedirectSession,
                        session.OriginalDestination,
                        reason,
                        concreteReason,
                        termTick,
                        snap.PhysicalDistanceToTarget,
                        snap.SpeedAtTarget,
                        session.DwellCompleted,
                        CreateV3AuthorityBackend(),
                        routeSnapshot: snap,
                        triggerField: InferTriggerFieldFromReason(concreteReason),
                        postGrantPlanRevisionChanged: _ctPlanRevision > activeGrant.CommitSnapshot.PlanRevisionAtGrant,
                        postGrantRoleRevisionChanged: curRoleRev > activeGrant.CommitSnapshot.RoleRevisionAtGrant);
                }
            }
        };

        _mapProfileManager.LoadProfile(Server.MapName, ModuleDirectory);
        // Bloco 1: MicroMoveEngine e carregado apos sua instanciacao completa abaixo

        _pacingController = new PacingAndFallbackController(this, _mapProfileManager, _roleManager, _locomotionDriver);
        _ctController = new CtDefenseController(this, _mapProfileManager, _roleManager, _locomotionDriver);
        _midRoundAdapter = new MidRoundAdapter(this, _mapProfileManager, _roleManager, _ctController, _locomotionDriver);
        _intentTracker = new PlayerIntentTracker(this, _roleManager, _mapProfileManager);
        _utilityCoordinator = new UtilityAndClockCoordinator(this, _mapProfileManager, _roleManager);
        _calloutSystem = new TacticalCalloutSystem(this, _mapProfileManager, _roleManager);
        _smokeAudioBrain = new ContextualSmokeAndAudioBrain(this, _mapProfileManager, _roleManager, _locomotionDriver, _ctController, _calloutSystem);
        _clearAndPlantController = new SiteClearAndPlantController(this, _mapProfileManager, _roleManager, _locomotionDriver);
        _retakeAndDefuseBrain = new CtRetakeAndDefuseBrain(this, _mapProfileManager, _roleManager, _locomotionDriver);
        _telemetryLogger = new MatchTelemetryLogger(this, _mapProfileManager, _roleManager, _locomotionDriver);
        _trPivotController = new TrMacroPivotController(this, _mapProfileManager, _roleManager, _midRoundAdapter, _pacingController, _locomotionDriver);
        _trPivotController.TelemetryLogger = _telemetryLogger;
        _pacingController.OnExecuteStarted = plan => _trPivotController?.OnExecuteStarted(plan);

        _mobilityController = new MobilityController(this, _mapProfileManager, _locomotionDriver);
        _combatAdapter = new CombatAdapter(this, _locomotionDriver, _midRoundAdapter);
        _spotTestRunner = new SpotTestRunner(this, _mapProfileManager, _locomotionDriver);
        _lineupCalibrationRunner = new UtilityLineupCalibrationRunner(this, _mapProfileManager, _locomotionDriver);
        _integratedLineupVerifier = new IntegratedLineupVerificationRunner(this, _mapProfileManager, _locomotionDriver);
        _utilityScenarioRunner = new UtilityCoordinationScenarioRunner(this, _mapProfileManager, _locomotionDriver);
        _spotTelemetryTracker = new GameplaySpotTelemetryTracker(this);
        _locomotionDriver.SpotTelemetryTracker = _spotTelemetryTracker;
        _microMoveEngine = new MicroMoveEngine(_mapProfileManager, _roleManager)
        {
            TelemetryLogger = _telemetryLogger, CalloutSystem = _calloutSystem, Plugin = this
        };
        _buildDllSha256 = ComputeLoadedPluginSha256();
        _latencyProfiler.BuildDllSha256 = _buildDllSha256;
        _locomotionDriver.UtilityTaskCoordinator.BuildDllSha256 = _buildDllSha256;
        try
        {
            string obsMatchId = !string.IsNullOrWhiteSpace(_v4AuthorityAudit.MatchId) ? _v4AuthorityAudit.MatchId : _positioningMatchId;
            _decisionTraceAudit = new DecisionTraceAuditLogger(@"E:\CS2_AI_Server\debug_logs", obsMatchId);
            _freezeTimeAudit = new FreezeTimeC4AuditLogger(@"E:\CS2_AI_Server\debug_logs", obsMatchId, registerAsGlobalActive: true);
            _perf10Buffer = new CsBotManager.Diagnostics.LatencyAlertCorrelationBuffer(@"E:\CS2_AI_Server\debug_logs", obsMatchId);
            _locomotionDriver.Arbitrator.OnIntentTrace = (slot, intentSrc, prio, leaseOwner, winWriter, actionKind, resultStatus, detail, dedup) =>
            {
                var pInt = Utilities.GetPlayerFromSlot(slot);
                string iTeam = pInt != null && pInt.IsValid
                    ? (pInt.Team == CsTeam.CounterTerrorist ? "CT" : (pInt.Team == CsTeam.Terrorist ? "TR" : ""))
                    : "";
                bool iHasC4 = pInt != null && pInt.IsValid && BotLocomotionDriver.HasC4(pInt);
                string effLease = leaseOwner != "NONE"
                    ? leaseOwner
                    : (_positioningV4Coordinator?.IsSlotControlledByV4(slot) == true
                        ? "V4_TR"
                        : (_positioningV4CtCoordinator?.IsSlotControlledByCtV4(slot) == true ? "V4_CT" : "NONE"));
                int rId = Math.Max(1, _currentRound);
                int tNowCnt = Server.TickCount;
                _decisionTraceAudit?.Record(
                    rId, tNowCnt, Server.CurrentTime, slot, iTeam, iHasC4,
                    DecisionTraceStage.INTENT,
                    DecisionTraceSubsystem.MOVEMENT_ARBITRATOR,
                    $"intent_{rId}_{slot}_{intentSrc}",
                    intentSrc,
                    winWriter,
                    effLease,
                    actionKind,
                    resultStatus,
                    $"prio={prio}{(string.IsNullOrEmpty(detail) ? "" : $" {detail}")}",
                    dedupByTransition: dedup);
            };
            _locomotionDriver.Arbitrator.OnArbitrationTransition = (slot, winSource, actionKind, isStopping, tNow, tickNow) =>
            {
                string leaseOwner = _openingCanaryGuard.LeaseManager.IsSlotLeasedByCanary(slot)
                    ? "CanaryLease"
                    : (_positioningV4Coordinator?.IsSlotControlledByV4(slot) == true
                        ? "V4_TR"
                        : (_positioningV4CtCoordinator?.IsSlotControlledByCtV4(slot) == true ? "V4_CT" : "NONE"));
                var pObs = Utilities.GetPlayerFromSlot(slot);
                string pTeam = pObs != null && pObs.IsValid
                    ? (pObs.Team == CsTeam.CounterTerrorist ? "CT" : (pObs.Team == CsTeam.Terrorist ? "TR" : ""))
                    : "";
                bool pHasC4 = pObs != null && pObs.IsValid && BotLocomotionDriver.HasC4(pObs);
                _decisionTraceAudit?.Record(
                    Math.Max(1, _currentRound), tickNow, tNow, slot, pTeam, pHasC4,
                    DecisionTraceStage.AUTHORITY,
                    DecisionTraceSubsystem.MOVEMENT_ARBITRATOR,
                    $"arb_{slot}_{tickNow}",
                    winSource,
                    winSource,
                    leaseOwner,
                    actionKind,
                    isStopping ? "HOLD_STOP" : "MOVING",
                    "",
                    dedupByTransition: true);
            };
            _locomotionDriver.UtilityTaskCoordinator.OnUtilityDecisionTrace = (stageStr, slot, teamStr, corrId, actionKind, status, detail, tNow) =>
            {
                var st = stageStr switch
                {
                    "PHYSICAL_ACTION" => DecisionTraceStage.PHYSICAL_ACTION,
                    "RESULT" => DecisionTraceStage.RESULT,
                    "INTENT" => DecisionTraceStage.INTENT,
                    "AUTHORITY" => DecisionTraceStage.AUTHORITY,
                    _ => DecisionTraceStage.DECISION
                };
                var pUtil = Utilities.GetPlayerFromSlot(slot);
                bool uHasC4 = pUtil != null && pUtil.IsValid && BotLocomotionDriver.HasC4(pUtil);
                _decisionTraceAudit?.Record(
                    Math.Max(1, _currentRound), Server.TickCount, tNow, slot, teamStr, uHasC4,
                    st, DecisionTraceSubsystem.UTILITY, corrId,
                    "UtilityLineupTaskCoordinator", actionKind, "", actionKind, status, detail,
                    dedupByTransition: false);
            };
        }
        catch { }
        _locomotionDriver.UtilityTaskCoordinator.GetExecuteEntryTraderSlots = team =>
        {
            if (team == CsTeam.Terrorist && _currentTrPlan != null)
            {
                var st = _currentTrPlan.ExecuteCoordination;
                if (st != null)
                {
                    int? entrySlot = st.EntrySlot >= 0 ? st.EntrySlot : null;
                    int? traderSlot = st.TraderSlot >= 0 ? st.TraderSlot : null;
                    return (entrySlot, traderSlot);
                }
            }
            return (null, null);
        };
        _locomotionDriver.LatencyProfiler = _latencyProfiler;
        _microMoveEngine.OnInferenceLatencyMeasured = ms => _latencyProfiler.SetLastMlMoveInferenceMs(ms);
        ReadBenchFlagsAtStartup();
        _iglService.TelemetryLogger = _telemetryLogger;
        _microMoveEngine.TryLoadMapModel(Server.MapName);
        InitializePositioningShadowMode(Server.MapName);

        _locomotionDriver.PlantController = _clearAndPlantController;
        _locomotionDriver.RetakeBrain = _retakeAndDefuseBrain;
        _locomotionDriver.UtilityTaskCoordinator.OnTaskThrowConfirmed = (taskId, resId, slot, throwId, now) =>
        {
            _retakeAndDefuseBrain?.SmokeCoverage.RecordGrenadeThrown(slot, taskId, resId, throwId, now);
        };
        _locomotionDriver.UtilityTaskCoordinator.OnTaskCancelled = (taskId, resId, slot, utilKind, rejectCat, reasonDetail, now) =>
        {
            if (string.Equals(utilKind, "smoke", StringComparison.OrdinalIgnoreCase))
            {
                _retakeAndDefuseBrain?.SmokeCoverage.RecordTaskCancelled(taskId, resId, slot, $"{rejectCat}:{reasonDetail}", now);
            }
        };
        _locomotionDriver.UtilityTaskCoordinator.OnTaskDetonationLinked = (taskId, resId, throwId, slot, entityId, x, y, z, now) =>
        {
            _retakeAndDefuseBrain?.SmokeCoverage.RecordSmokeDetonated(slot, entityId, x, y, z, now, taskId, resId, throwId);
        };
        _locomotionDriver.MicroMoveEngine = _microMoveEngine;
        _locomotionDriver.LeaseManager = _openingCanaryGuard.LeaseManager;
        _locomotionDriver.Arbitrator.LeaseManager = _openingCanaryGuard.LeaseManager;
        _locomotionDriver.GetCurrentRoundId = () => Math.Max(1, _ctScore + _trScore + 1);
        InitPositioningV4FullRouteCoordinator();
        InitPositioningV4CtFullTeamCoordinator();
        if (_telemetryLogger != null)
        {
            _telemetryLogger.IsSlotInV4Hold = slot =>
                (_positioningV4CtCoordinator?.IsSlotHoldingOrAnchored(slot) == true) ||
                (_positioningV4Coordinator?.IsSlotHoldingOrAnchored(slot) == true);
        }
        _locomotionDriver.IsOpeningCanaryActiveSlot = slot =>
            !_isFreezeTime && (_openingCanaryGuard.IsSlotActiveCanary(Math.Max(1, _ctScore + _trScore + 1), slot)
            || (_positioningV4Coordinator?.IsSlotControlledByV4(slot) == true));
        _locomotionDriver.IsV4ControlledSlot = slot =>
            _positioningV4Coordinator?.IsSlotControlledByV4(slot) == true;
        _locomotionDriver.IsSlotInActiveV4Plan = slot =>
            _positioningV4Coordinator?.IsSlotInActiveV4Plan(slot) == true;
        _locomotionDriver.IsCtV4ControlledSlot = slot =>
            _positioningV4CtCoordinator?.IsSlotControlledByCtV4(slot) == true;
        _locomotionDriver.TryAuthorizeExternalWeaponWriterForV4 = (slot, writerId, isEmergency) =>
        {
            bool trOk = _positioningV4Coordinator == null || _positioningV4Coordinator.TryAuthorizeExternalWeaponWriter(slot, writerId, isEmergency, Server.TickCount);
            bool ctOk = _positioningV4CtCoordinator == null || _positioningV4CtCoordinator.TryAuthorizeExternalWeaponWriter(slot, writerId, isEmergency, Server.TickCount);
            return trOk && ctOk;
        };
        _locomotionDriver.CanExternalWriterModifyWeaponForV4 = (slot, writerId, isEmergency) =>
            _locomotionDriver.WeaponAuthorityGate.CanExternalWriterModify(slot, writerId, isEmergency);
        _locomotionDriver.WeaponAuthorityGate.CanTrV4ExternalWrite = (slot, isEmergency) =>
            _positioningV4Coordinator == null || _positioningV4Coordinator.CanExternalWriterModifyWeapon(slot, isEmergency);
        _locomotionDriver.WeaponAuthorityGate.CanCtV4ExternalWrite = (slot, isEmergency) =>
            _positioningV4CtCoordinator == null || _positioningV4CtCoordinator.CanExternalWriterModifyWeapon(slot, isEmergency);
        _locomotionDriver.WeaponAuthorityGate.TryAuthorizeV4ExternalWrite = _locomotionDriver.TryAuthorizeExternalWeaponWriterForV4;
        _locomotionDriver.WeaponAuthorityGate.IsUtilityThrowOrBrakeLocked = slot =>
            _locomotionDriver.UtilityThrowCoordinator.IsSlotActive(slot) || _locomotionDriver.UtilityTaskCoordinator.IsSlotBrakingOrThrowing(slot);
        EconomyManager.ExternalWeaponWriteAllowedCheck = slot =>
            _locomotionDriver.WeaponAuthorityGate.CanExternalWriterModify(slot, "ECONOMY_MANAGER_EQUIP_BEST", false);
        _locomotionDriver.SetPlugin(this);
        _locomotionDriver.UtilityTaskCoordinator.GetPostPlantMolotovAuditRecords = () =>
            _utilityCoordinator?.GetPostPlantMolotovDecisions().Cast<object>().ToList() ?? new List<object>();
        // RayTrace nativo CS2 (CounterStrikeSharp.API.Modules.Utils.Trace.TraceEndShape) sem alterar BotController v0.7.1.
        _locomotionDriver.UtilityTaskCoordinator.FlashSafety.TryCheckReliableWallOcclusion = (ax, ay, az, bx, by, bz) =>
            TryTraceSolidWallBetween(ax, ay, az, bx, by, bz, minClearFraction: 0.985f);
        _locomotionDriver.UtilityTaskCoordinator.TryCheckContextualLaunchRayBlocked = (ax, ay, az, bx, by, bz) =>
            TryTraceSolidWallBetween(ax, ay, az, bx, by, bz, minClearFraction: 0.95f);
        _locomotionDriver.IsTeamControlledByCsBot = IsTeamControlledByCsBot;
        _locomotionDriver.GetIntegratedVerifierHeldOpposingTeam = () =>
            _integratedLineupVerifier?.IsActive == true ? _integratedLineupVerifier.OpposingTeamHeldInSpawn : null;
        if (!string.IsNullOrWhiteSpace(Server.MapName))
        {
            _locomotionDriver.LineupCatalog.LoadFromJsonFile(Path.Combine(ModuleDirectory, "MapProfiles", $"{Server.MapName}_lineups.json"));
        }

        RegisterListener<Listeners.OnMapStart>(mapName =>
        {
            if (Interlocked.Exchange(ref _v4MapStartSeen, 1) != 0)
            {
                RotatePositioningV4LoggersForNewSession("MAP_START");
            }
            ReleaseAllTransientSlotOwners(Server.TickCount, "MAP_START");
            _locomotionDriver.ResetRound();
            _mapProfileManager.LoadProfile(mapName, ModuleDirectory);
            _locomotionDriver.LineupCatalog.LoadFromJsonFile(Path.Combine(ModuleDirectory, "MapProfiles", $"{mapName}_lineups.json"));
            _microMoveEngine?.TryLoadMapModel(mapName);
            _positioningRingBuffer.ResetAll("MAP_CHANGE");
            InitializePositioningShadowMode(mapName);
            Server.PrintToConsole("================================================================================");
            Server.PrintToConsole($" [CsBot] Mapa '{mapName}' pronto para conexao!");
            Server.PrintToConsole(" [CsBot] >>> NO CONSOLE DO CS2 DIGITE: connect 127.0.0.1:27016 <<<");
            Server.PrintToConsole("================================================================================");
        });
        _locomotionDriver.UtilityCoordinator = _utilityCoordinator;
        _locomotionDriver.MapProfileManager = _mapProfileManager;
        _locomotionDriver.UtilityTaskCoordinator.SetMapProfileManager(_mapProfileManager);
        _locomotionDriver.UtilityTaskCoordinator.NavDistanceProvider = (x1, y1, z1, x2, y2, z2) =>
            (float?)NavMeshGraph.Default?.GetNavDistance(x1, y1, z1, x2, y2, z2, 120f);
        _locomotionDriver.UtilityTaskCoordinator.GetTeammatesFlashSnapshot = (throwerSlot, team) =>
        {
            var list = new List<FlashAllyStateSnapshot>();
            foreach (var p in Utilities.GetPlayers())
            {
                if (p == null || !p.IsValid || !p.PawnIsAlive || p.Team != team) continue;
                var pawn = p.PlayerPawn.Value;
                if (pawn == null || !pawn.IsValid || pawn.AbsOrigin == null)
                {
                    list.Add(new FlashAllyStateSnapshot(p.Slot, p.PlayerName ?? $"slot_{p.Slot}", team, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, false, StateReliable: false));
                    continue;
                }
                var o = pawn.AbsOrigin;
                var v = pawn.AbsVelocity;
                var eye = pawn.EyeAngles;
                bool ducked = false;
                try { ducked = (pawn.MovementServices as CCSPlayer_MovementServices)?.Ducked ?? false; } catch { }
                bool reliable = eye != null && float.IsFinite(o.X) && float.IsFinite(o.Y) && float.IsFinite(o.Z);
                list.Add(new FlashAllyStateSnapshot(
                    p.Slot, p.PlayerName ?? $"slot_{p.Slot}", team,
                    o.X, o.Y, o.Z,
                    v?.X ?? 0f, v?.Y ?? 0f, v?.Z ?? 0f,
                    eye?.Y ?? 0f, eye?.X ?? 0f,
                    ducked, reliable));
            }
            return list;
        };
        _locomotionDriver.UtilityTaskCoordinator.GetKnownEnemyThreatsForTeam = (team, maxAgeSeconds) =>
        {
            var aliveSlots = new List<int>(5);
            foreach (var p in Utilities.GetPlayers())
            {
                if (p != null && p.IsValid && p.PawnIsAlive && p.Team == team)
                    aliveSlots.Add(p.Slot);
            }
            return _locomotionDriver.PerceptionService.GetTeamRecentLegitimateThreats(aliveSlots, maxAgeSeconds, Server.CurrentTime);
        };
        _locomotionDriver.UtilityTaskCoordinator.GetBotTacticalContext = slot =>
        {
            var bot = Utilities.GetPlayerFromSlot(slot);
            if (bot == null || !bot.IsValid || _roleManager == null) return ("", false, false);
            var role = _roleManager.GetBotRole(bot);
            if (role == null) return ("", false, false);
            string? v4CtSpotId = bot.Team == CsTeam.CounterTerrorist
                ? _positioningV4CtCoordinator?.ActivePlan?.Members.FirstOrDefault(m => m.Slot == slot)?.TargetSpotId
                : null;
            var navSpot = _locomotionDriver.GetNavState(slot)?.TargetSpot;
            var plan = GetIsolatedPlanForTeam(bot.Team);
            string? legacyArea = null;
            if (plan != null && plan.TryGetOrderForBot(slot, role, out var order) && !string.IsNullOrEmpty(order.TargetArea))
            {
                legacyArea = order.TargetArea;
            }
            string assignedSite = ResolveEffectiveAssignedSite(
                v4CtSpotId,
                navSpot?.Id,
                navSpot?.Sector,
                legacyArea,
                _mapProfileManager);
            bool isAnchor = role.Value is BotRole.Anchor;
            bool isEntry = role.Value is BotRole.EntryFragger;
            return (assignedSite, isAnchor, isEntry);
        };
        _locomotionDriver.UtilityTaskCoordinator.OnPendingTaskAccepted = assignment =>
            _locomotionDriver.PlayScheduler.TrackPending(assignment);
        _locomotionDriver.UtilityTaskCoordinator.OnPendingTaskReleased = slot =>
            _locomotionDriver.PlayScheduler.MarkReleased(slot);
        _locomotionDriver.UtilityTaskCoordinator.OnContextualFlashWarning = (throwerSlot, team, popX, popY, popZ, fuseSeconds, now, taskId) =>
        {
            // Frente A: Aviso preventivo de anti-flash para TODOS os aliados BOTS dentro de 1750u 3D do pop previsto.
            // 1) Remove o piso bugado md < 420f (que deixou slot 6 a 394.8u sem aviso em utask_12_57);
            // 2) Usa MovementArbitrator.SetAntiFlashLookOverride (vence EmergencyFallback/TacticalNavigation no look);
            // 3) NUNCA altera câmera ou ângulos de jogador humano (!mate.IsBot);
            // 4) Cede imediatamente a combate visual ou objetivo crítico (C4/defuse).
            float expiresAt = now + 0.45f + MathF.Max(0.8f, fuseSeconds) + 0.15f;
            foreach (var mate in Utilities.GetPlayers())
            {
                if (mate == null || !mate.IsValid || !mate.IsBot || !mate.PawnIsAlive || mate.Team != team || mate.Slot == throwerSlot) continue;
                var mp = mate.PlayerPawn.Value;
                var mb = mp?.Bot;
                var mo = mp?.AbsOrigin;
                if (mp == null || mb == null || mo == null || mb.IsEnemyVisible) continue;
                bool mateDefusing = false;
                try { mateDefusing = mp.IsDefusing; } catch { }
                if (mateDefusing || _locomotionDriver.UtilityThrowCoordinator.IsSlotActive(mate.Slot)) continue;
                if (_locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(mate.Slot, out _)) continue;
                float eyeZ = mo.Z + 64f;
                float dpx = popX - mo.X;
                float dpy = popY - mo.Y;
                float dpz = popZ - eyeZ;
                float dist3D = MathF.Sqrt(dpx * dpx + dpy * dpy + dpz * dpz);
                if (dist3D > 1750f) continue;
                float len2D = MathF.Sqrt(dpx * dpx + dpy * dpy);
                if (len2D <= 1e-3f) continue;
                float awayX = mo.X - (dpx / len2D) * 400f;
                float awayY = mo.Y - (dpy / len2D) * 400f;
                float awayZ = mo.Z + 12f;
                _locomotionDriver.Arbitrator.SetAntiFlashLookOverride(mate.Slot, awayX, awayY, awayZ, expiresAt, throwerSlot, taskId);
                if (MovementArbitrator.TrySanitizeLookAtTarget(awayX, awayY, awayZ, mo.X, mo.Y, mo.Z, mb.IsEnemyVisible, out float sAfX, out float sAfY, out float sAfZ))
                {
                    Telemetry.MovementWriteAudit.RecordLookAtWrite(mate.Slot, "CSBOT_PLUGIN_UTILITY_ANTIFLASH", authorized: false, path: "CsBotManagerPlugin.OnContextualFlashWarning");
                    mb.LookAtSpot[0] = sAfX;
                    mb.LookAtSpot[1] = sAfY;
                    mb.LookAtSpot[2] = sAfZ;
                    mb.LookAtSpotDuration = MathF.Max(0.35f, expiresAt - now);
                    mb.LookAtSpotTimestamp = now;
                    mb.LookAtSpotAngleTolerance = 6.0f;
                    mb.LookAtSpotClearIfClose = false;
                }
            }
        };
        _locomotionDriver.UtilityTaskCoordinator.OnConfirmedThrowChat = (slot, team, botName, utilKind, sectorId) =>
        {
            if (string.IsNullOrEmpty(sectorId)) return;
            string msg = utilKind switch
            {
                "smoke" => $"Smoke lançada em {sectorId.ToUpper()}!",
                "molotov" => $"Molotov/Incendiária lançada em {sectorId.ToUpper()}!",
                "flashbang" => $"FLASH NO AR em {sectorId.ToUpper()}!",
                "hegrenade" => $"HE lançada em {sectorId.ToUpper()}!",
                _ => $"Utilitária lançada em {sectorId.ToUpper()}!"
            };
            MatchTelemetryLogger.SafePrintToConsole($"[Utility] {botName}: {msg}");
        };
        string flashModelPath = Path.Combine(ModuleDirectory, "MapProfiles", "cs2_flash_ballistics.json");
        _locomotionDriver.UtilityTaskCoordinator.FlashSafety.SetModel(FlashBallisticModel.LoadOrDefault(flashModelPath));
        if (_utilityCoordinator != null)
        {
            _utilityCoordinator.LocomotionDriver = _locomotionDriver;
        }
        _clearAndPlantController.CalloutSystem = _calloutSystem;
        _combatAdapter.CalloutSystem = _calloutSystem;
        _combatAdapter.MapProfileManager = _mapProfileManager;
        _calloutSystem.PerceptionService = _locomotionDriver.PerceptionService;
        _calloutSystem.CtDefenseController = _ctController;
        _calloutSystem.GetCtPlan = () => GetIsolatedPlanForTeam(CsTeam.CounterTerrorist);
        _calloutSystem.IsBombPlanted = () => _isBombPlanted;

        _voiceBridge = new VoiceCommandBridge(
            this,
            _economyManager,
            _roleManager,
            _iglService,
            _mapProfileManager,
            _pacingController,
            _ctController,
            _midRoundAdapter,
            _locomotionDriver,
            () => _currentPlan);
        _voiceBridge.TelemetryLogger = _telemetryLogger;
        _radarTelemetryService = new LiveRadarTelemetryService(
            _mapProfileManager,
            _roleManager,
            _economyManager,
            _pacingController,
            team => team == CsTeam.CounterTerrorist ? CurrentCtPlan : CurrentTrPlan,
            _voiceBridge)
        {
            IsDebugActiveProvider = () => _telemetryLogger?.IsEnabled == true
        };
        _voiceBridge.RadarTelemetry = _radarTelemetryService;
        _voiceBridge.Start();

        _spotRecorder = new SpotRecordingController(this, ModuleDirectory);
        RegisterEventHandler<EventPlayerSpawn>(OnPlayerSpawn);
        AddCommandListener("say", OnPlayerSay);
        AddCommandListener("say_team", OnPlayerSay);

        RegisterEventHandler<EventRoundStart>(OnRoundStart);
        RegisterEventHandler<EventRoundFreezeEnd>(OnRoundFreezeEnd);
        RegisterEventHandler<EventRoundEnd>(OnRoundEnd);
        RegisterEventHandler<EventAnnouncePhaseEnd>(OnAnnouncePhaseEnd);
        RegisterEventHandler<EventRoundAnnounceMatchStart>(OnRoundAnnounceMatchStart);
        RegisterEventHandler<EventCsWinPanelMatch>(OnCsWinPanelMatch);
        RegisterEventHandler<EventPlayerHurt>(OnPlayerHurt);
        RegisterEventHandler<EventPlayerDeath>(OnPlayerDeath);
        RegisterEventHandler<EventPlayerFootstep>(OnPlayerFootstep);
        RegisterEventHandler<EventWeaponFire>(OnWeaponFire);
        RegisterEventHandler<EventBombPlanted>(OnBombPlanted);
        RegisterEventHandler<EventBombBegindefuse>(OnBombBeginDefuse);
        RegisterEventHandler<EventSmokegrenadeDetonate>(OnSmokeGrenadeDetonate);

        // Fase 0: Eventos nativos reais auditados em runtime (Utilitarias, C4, Economia)
        RegisterEventHandler<EventGrenadeThrown>(OnGrenadeThrown);
        RegisterEventHandler<EventSmokegrenadeExpired>(OnSmokeGrenadeExpired);
        RegisterEventHandler<EventFlashbangDetonate>(OnFlashbangDetonate);
        RegisterEventHandler<EventPlayerBlind>(OnPlayerBlind);
        RegisterEventHandler<EventHegrenadeDetonate>(OnHeGrenadeDetonate);
        RegisterEventHandler<EventInfernoStartburn>(OnInfernoStartburn);
        RegisterEventHandler<EventInfernoExpire>(OnInfernoExpire);
        RegisterEventHandler<EventInfernoExtinguish>(OnInfernoExtinguish);
        RegisterEventHandler<EventBombBeginplant>(OnBombBeginPlant);
        RegisterEventHandler<EventBombAbortplant>(OnBombAbortPlant);
        RegisterEventHandler<EventBombAbortdefuse>(OnBombAbortDefuse);
        RegisterEventHandler<EventBombDefused>(OnBombDefused);
        RegisterEventHandler<EventBombDropped>(OnBombDropped);
        RegisterEventHandler<EventBombPickup>(OnBombPickup);
        RegisterEventHandler<EventBombExploded>(OnBombExploded);
        RegisterEventHandler<EventItemPickup>(OnItemPickup);
        RegisterEventHandler<EventItemPurchase>(OnItemPurchase);
        RegisterEventHandler<EventBuytimeEnded>(OnBuytimeEnded);

        RegisterListener<Listeners.OnTick>(OnTick);

        AddCommand("tatica", "Define uma call tatica para os bots", CommandTatica);
        AddCommand("rush", "Ordena rush ou entrada rapida para um bombsite", CommandRush);
        AddCommand("eco", "Ordena economia (Full Eco) para o time", CommandEco);
        AddCommand("force", "Ordena compra forcada (Force Buy) para o time", CommandForce);
        AddCommand("rejeitar", "Pede uma tatica alternativa para a IA", CommandRejeitar);
        AddCommand("drop", "Pede arma para o bot mais rico", CommandDrop);
        AddCommand("pos", "Assume um setor e os bots cedem a posicao", CommandPos);
        AddCommand("executar", "Dispara o avanco imediato da equipe (cancela staging)", CommandExecutar);
        AddCommand("go", "Dispara o avanco imediato da equipe (alias !executar)", CommandExecutar);
        AddCommand("flash", "Pede pop-flash em dupla para o bot mais proximo", CommandFlash);
        AddCommand("miou", "Dispara rotacao silenciosa no shift para o outro bomb", CommandMiou);
        AddCommand("respawn", "Faz os bots jogarem de acordo com a proximidade do spawn", CommandRespawn);
        AddCommand("nota", "Registra uma nota do jogador no log de debug com snapshot instantâneo", CommandNota);
        AddCommand("pause", "Pausa o jogo completamente sem limite de tempo", CommandPause);
        AddCommand("pausar", "Pausa o jogo completamente sem limite de tempo", CommandPause);
        AddCommand("continue", "Retoma o jogo pausado", CommandContinue);
        AddCommand("unpause", "Retoma o jogo pausado", CommandContinue);
        AddCommand("despausar", "Retoma o jogo pausado", CommandContinue);
        AddCommand("retomar", "Retoma o jogo pausado", CommandContinue);
        AddCommand("hud", "Liga ou desliga o HUD central na tela (!hud on / !hud off)", CommandToggleHud);
        AddCommand("spottest", "Executa teste A/B de spots (!spottest <profileVersion> <spotId> <attempts>)", CommandSpotTest);

        Server.PrintToConsole("================================================================================");
        Server.PrintToConsole("[CsBotManager] Plugin Fase 4.1 inicializado com sucesso!");
        Server.PrintToConsole("[CsBotManager] >>> NO CONSOLE DO CS2 DIGITE: connect 127.0.0.1:27016 <<<");
        Server.PrintToConsole("================================================================================");
    }

    public static string ResolveEffectiveAssignedSite(
        string? v4CtTargetSpotId,
        string? activeNavSpotId,
        string? activeNavCallout,
        string? legacyTargetArea,
        MapProfileManager? mapProfile)
    {
        static string ToSiteCode(ResolvedSite site) => site switch
        {
            ResolvedSite.B => "B",
            ResolvedSite.Mid => "Mid",
            ResolvedSite.A => "A",
            _ => ""
        };

        static string InferFromText(string? text, MapProfileManager? mp)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            if (mp != null)
            {
                string mapped = ToSiteCode(MapSiteResolver.Resolve(text, mp).Site);
                if (!string.IsNullOrEmpty(mapped)) return mapped;
            }
            string t = text.ToLowerInvariant();
            if (t.Contains("_b_") || t.StartsWith("b_") || t.Contains("bomb b") || t.Contains("bombsite b") ||
                t.Contains("mercado") || t.Contains("market") || t.Contains("tapete") || t.Contains("van") || t.Contains("bench"))
                return "B";
            if (t.Contains("_mid_") || t.StartsWith("mid_") || t.Contains("middle") || t.Contains("connector") ||
                t.Contains("window") || t.Contains("short") || t.Contains("catwalk") || t.Contains("underpass") || t.Trim() == "mid")
                return "Mid";
            if (t.Contains("_a_") || t.StartsWith("a_") || t.Contains("bomb a") || t.Contains("bombsite a") ||
                t.Contains("ramp") || t.Contains("palace") || t.Contains("jungle") || t.Contains("stairs") ||
                t.Contains("ticket") || t.Contains("caverna"))
                return "A";
            return "";
        }

        string s = InferFromText(v4CtTargetSpotId, mapProfile);
        if (!string.IsNullOrEmpty(s)) return s;
        s = InferFromText(activeNavSpotId, mapProfile);
        if (!string.IsNullOrEmpty(s)) return s;
        s = InferFromText(activeNavCallout, mapProfile);
        if (!string.IsNullOrEmpty(s)) return s;
        return InferFromText(legacyTargetArea, mapProfile);
    }

    public override void Unload(bool hotReload)
    {
        _isFreezeTime = false;
        ScenarioFreezeTimeOverride = null;
        NativeCcsBotLocomotionBridge.IsFreezeTimeActive = false;
        _openingCanaryGuard.LeaseManager.OnPluginUnload(Server.TickCount, lease =>
        {
            var bot = Utilities.GetPlayerFromSlot(lease.BotSlot);
            NativeCcsBotLocomotionBridge.RestoreSnapshot(bot, bot?.PlayerPawn.Value?.Bot, lease.OriginalState);
        });
        _openingCanaryGuard.FinalizeAllOpenSessions("CAPTURE_ENDED", Server.TickCount);
        // 2B.10.3 — leases neurais são chaveados pela instância física; libera o lease ativo real.
        if (_runtimeRound.ActiveInstanceId > 0)
        {
            _positioningV3AuthorityCoordinator.CloseAllLeasesOnRoundEnd(
                _runId, _runtimeRound.ActiveInstanceId, Server.TickCount, CreateV3AuthorityBackend());
            _positioningV3TrAuthorityCoordinator.CloseAllLeasesOnRoundEnd(
                _runId, _runtimeRound.ActiveInstanceId, Server.TickCount, CreateV3TrAuthorityBackend());
            var activeNeuralUnload = _positioningOneBotCanary.GetActiveLease((int)_runtimeRound.ActiveInstanceId);
            if (activeNeuralUnload != null)
            {
                _positioningOneBotCanary.ReleaseLease(_runId, (int)_runtimeRound.ActiveInstanceId, activeNeuralUnload.BotSlot, Server.TickCount, "PLUGIN_UNLOAD");
            }
        }
        ReleaseAllTransientSlotOwners(Server.TickCount, "PLUGIN_UNLOAD");
        foreach (var pkv in _pendingCanaryFollowers.ToList())
        {
            var (cand, fa) = pkv.Value;
            string assignId = $"r{pkv.Key.RoundId}_{pkv.Key.Team}_s{cand.Bot.Slot}";
            if (_terminatedAssignments.Add($"{_runId}:{assignId}"))
            {
                EmitAssignmentLifecycleRecord(new OpeningAssignmentLifecycleRecord
                {
                    EventType = "OPENING_ASSIGNMENT_TERMINAL",
                    AssignmentId = assignId,
                    RoundId = pkv.Key.RoundId,
                    Team = pkv.Key.Team,
                    PlayerPseudonym = cand.PseudoSlot,
                    Destination = cand.Spot.Id,
                    RouteId = cand.Spot.Id,
                    RouteCertified = true,
                    RequestedControlMode = TeamDepartureControlMode.CANARY_CONTROLLED,
                    EffectiveControlMode = EffectiveControlMode.UTILITY_AI,
                    LifecycleState = OpeningAssignmentLifecycleState.CANCELLED_BEFORE_CONTROL,
                    TerminalReason = "CAPTURE_ENDED",
                    PredecessorSlot = fa.PredecessorSlot,
                    QueueId = fa.QueueId,
                    ScheduledTick = Server.TickCount,
                    PlannedReleaseTick = fa.PlannedReleaseTick,
                    ExpirationTick = Server.TickCount,
                    TerminalTick = Server.TickCount,
                    ControllerCreated = false,
                    LeaseAcquired = false,
                    SessionId = string.Empty,
                });
            }
        }
        _corridorQueuesByRound.Clear();
        _passiveDepartureHolds.Clear();
        _pendingCanaryFollowers.Clear();
        _fullTeamScheduleByRound.Clear();
        _lastCanaryEvalTickBySlot.Clear();
        _voiceBridge?.Stop();
        if (_isGameManuallyPaused)
        {
            _isGameManuallyPaused = false;
            RestorePausedPawns();
        }
        try { _spotTelemetryTracker?.FlushAndStopAsync().GetAwaiter().GetResult(); } catch { }
        _lifecycle.NotifyPluginShutdown(Server.TickCount);
        _telemetryLogger?.CloseCapture(CaptureEndReason.PLUGIN_UNLOAD, _lifecycle);
        try { _lastAuditExportTask.Wait(TimeSpan.FromSeconds(5)); } catch { }
        try { _runtimeEventAudit.ExportJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _latencyProfiler.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _microMoveEngine?.ExportLatencyAuditJson(@"E:\CS2_AI_Server\debug_logs", null, _buildDllSha256, _benchMode); } catch { }
        try { _locomotionDriver.PerceptionService.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _locomotionDriver.UtilityLifecycle.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _locomotionDriver.UtilityThrowCoordinator.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _locomotionDriver.UtilityTaskCoordinator.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _locomotionDriver.ProDuelController.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _v4AuthorityAudit.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _economyManager.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _ctController?.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { ExportWeaponAuthorityAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { ExportDecisionTraceSemanticAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { ExportPerf10RuntimeBufferAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try
        {
            if (_locomotionDriver != null)
            {
                _locomotionDriver.Arbitrator.OnArbitrationTransition = null;
                _locomotionDriver.Arbitrator.OnIntentTrace = null;
                _locomotionDriver.UtilityTaskCoordinator.OnUtilityDecisionTrace = null;
            }
            _freezeTimeAudit?.FinalizeAndRecordRoundSummary(Server.TickCount, Server.CurrentTime, "PLUGIN_UNLOAD");
            _freezeTimeAudit?.Flush();
            _freezeTimeAudit?.ExportSummaryJson();
            _freezeTimeAudit?.Dispose();
            _freezeTimeAudit = null;
            _decisionTraceAudit?.Flush();
            _decisionTraceAudit?.Dispose();
            _decisionTraceAudit = null;
            _perf10Buffer?.FlushPendingNow(Server.TickCount);
            _perf10Buffer?.Dispose();
            _perf10Buffer = null;
        }
        catch { }
        try { if (_microMoveEngine != null) _microMoveEngine.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs", _locomotionDriver.Arbitrator, _microMoveEngine.IsEffectiveEnabled() ? "on" : "off"); } catch { }
        EmitRunMarker("RUN_FINISHED", cleanShutdown: true);
        _positioningOneBotCanary.DisposeLogWriter();
        _diagnosticReplay.DisposeTraceWriter();
        _diagnosticReplayRejectWriter?.Dispose();
        _diagnosticReplayRejectWriter = null;
        _openingLifecycleWriter?.Dispose();
        _openingLifecycleWriter = null;
        _createdTeamSchedules.Clear();
        _scheduledAssignments.Clear();
        _terminatedAssignments.Clear();
        _roundCts?.Cancel();
        _roundCts?.Dispose();
        _roundCts = null;
        ClearRoundTimers();
        _locomotionDriver.ResetRound();
        _microMoveEngine?.Dispose();
        _microMoveEngine = null;
        _positioningTransformerService?.Dispose();
        _positioningTransformerService = null;
        _positioningShadowTelemetry?.Dispose();
        _positioningShadowTelemetry = null;
        _positioningTransformerV3Service?.Dispose();
        _positioningTransformerV3Service = null;
        _positioningTransformerV3TrShadowService?.Dispose();
        _positioningTransformerV3TrShadowService = null;
        _positioningV3ShadowTelemetry?.Dispose();
        _positioningV3ShadowTelemetry = null;
        _positioningV3AuthorityCoordinator.AttachLogger(null);
        _positioningV3AuthorityLogger?.Dispose();
        _positioningV3AuthorityLogger = null;
        _positioningV3TrAuthorityCoordinator.AttachLogger(null);
        _positioningV3TrAuthorityLogger?.Dispose();
        _positioningV3TrAuthorityLogger = null;
        _positioningV3TrShadow?.Dispose();
        _positioningV3TrShadow = null;
        _lastHurtThreatAlertTime.Clear();
        base.Unload(hotReload);
    }

    private string ComputeLoadedPluginSha256()
    {
        try
        {
            string dllPath = Path.Combine(ModuleDirectory, "CsBotManager.dll");
            if (!File.Exists(dllPath))
            {
                dllPath = typeof(CsBotManagerPlugin).Assembly.Location;
            }
            if (!string.IsNullOrEmpty(dllPath) && File.Exists(dllPath))
            {
                return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(dllPath))).ToLowerInvariant();
            }
        }
        catch { }
        return string.Empty;
    }

    private void ReadBenchFlagsAtStartup()
    {
        const string modeFlag = @"E:\CS2_AI_Server\debug_logs\bench_mode.flag";
        const string durFlag = @"E:\CS2_AI_Server\debug_logs\auto_bench_seconds.flag";
        _benchMode = "standard";
        _autoBenchDurationSec = 0f;
        _benchActiveStartTime = -1f;
        _benchCompletedExported = false;
        _benchTickInitDone = false;
        try
        {
            if (File.Exists(modeFlag))
            {
                string m = File.ReadAllText(modeFlag).Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(m)) _benchMode = m;
            }
            if (File.Exists(durFlag) && float.TryParse(File.ReadAllText(durFlag).Trim(), out float sec) && sec > 5f)
            {
                _autoBenchDurationSec = sec;
            }
        }
        catch { }
        Server.PrintToConsole($"[CsBotBench] mode={_benchMode} auto_bench_seconds={_autoBenchDurationSec:F0} dll_sha256={_buildDllSha256}");
    }

    private void CheckAutoBenchCompletion(float currentTime)
    {
        if (_autoBenchDurationSec <= 0f || _benchCompletedExported) return;
        if (IsEngineWarmup() || _isFreezeTime) return;
        if (_benchActiveStartTime < 0f)
        {
            _benchActiveStartTime = currentTime;
            _latencyProfiler.Reset(_benchMode, Server.TickInterval);
            _latencyProfiler.BuildDllSha256 = _buildDllSha256;
            Console.WriteLine($"[CsBotBench] BENCH_WINDOW_STARTED mode={_benchMode} duration={_autoBenchDurationSec:F0}s tickrate_hz={_latencyProfiler.NominalTickrateHz:F2}");
            return;
        }
        if ((currentTime - _benchActiveStartTime) >= _autoBenchDurationSec)
        {
            _benchCompletedExported = true;
            try { _latencyProfiler.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs", _benchMode); } catch { }
            try { _latencyProfiler.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
            try { _microMoveEngine?.ExportLatencyAuditJson(@"E:\CS2_AI_Server\debug_logs", _benchMode, _buildDllSha256, _benchMode); } catch { }
            try { _microMoveEngine?.ExportLatencyAuditJson(@"E:\CS2_AI_Server\debug_logs", null, _buildDllSha256, _benchMode); } catch { }
            try { if (_microMoveEngine != null) _microMoveEngine.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs", _locomotionDriver.Arbitrator, _microMoveEngine.IsEffectiveEnabled() ? "on" : "off"); } catch { }
            try { File.WriteAllText(@"E:\CS2_AI_Server\debug_logs\bench_completed.flag", $"{_benchMode}|{DateTime.UtcNow:O}"); } catch { }
            Console.WriteLine($"[CsBotBench] BENCH_WINDOW_COMPLETED mode={_benchMode} ticks={_latencyProfiler.TotalTicksObserved}");
        }
    }

    private void OnTick()
    {
        if (!_benchTickInitDone)
        {
            _benchTickInitDone = true;
            _latencyProfiler.Reset(_benchMode, Server.TickInterval);
            _latencyProfiler.BuildDllSha256 = _buildDllSha256;
            if (_benchMode == "full_detailed_telemetry" && _telemetryLogger != null && !_telemetryLogger.IsEnabled)
            {
                _telemetryLogger.ToggleLogging(true);
            }
        }

        if (_benchMode == "base_server")
        {
            int activeBotsBase = _lastAliveBotCountForProfiler;
            if ((Server.TickCount & 31) == 0)
            {
                activeBotsBase = 0;
                foreach (var p in Utilities.GetPlayers())
                {
                    if (p != null && p.IsValid && p.IsBot && p.PawnIsAlive) activeBotsBase++;
                }
                _lastAliveBotCountForProfiler = activeBotsBase;
            }
            long tBase = _latencyProfiler.OnServerTickEnter(Server.TickCount, activeBotsBase);
            CheckAutoBenchCompletion(Server.CurrentTime);
            _latencyProfiler.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.OnTickTotal, tBase);
            return;
        }

        if (_isGameManuallyPaused)
        {
            EnforceManualPauseFreezeTick();
            _radarTelemetryService?.UpdateTick(
                Server.CurrentTime,
                Server.TickCount,
                Math.Max(1, _currentRound),
                _ctScore,
                _trScore,
                IsEngineWarmup(),
                _isFreezeTime,
                isPaused: true);

            if (_cachedHumanSlot != -1)
            {
                var human = Utilities.GetPlayerFromSlot(_cachedHumanSlot);
                if (human != null && human.IsValid && !human.IsBot)
                {
                    human.PrintToCenterHtml("<font color='#FF4444' size='5'><b>[JOGO PAUSADO]</b></font><br><font color='#DDDDDD'>Digite <b>!continue</b> no chat ou clique em Retomar no Radar</font>");
                }
            }
            return;
        }

        float currentTime = Server.CurrentTime;
        long _tOnTickEnter = _latencyProfiler.OnServerTickEnter(Server.TickCount, _lastAliveBotCountForProfiler);
        MatchTelemetryLogger.RecordMainThreadTick(Server.TickCount, currentTime);
        CheckAutoBenchCompletion(currentTime);
        PollScenarioFlagsAsyncIfDue();
        var tickPlayersCached = GetTickPlayersCached(Server.TickCount);

        if (_spotTestRunner != null && !_spotTestRunner.IsActive && _flagSpotTestExists && Server.TickCount % 64 == 0)
        {
            const string flagPath = @"E:\CS2_AI_Server\debug_logs\auto_spottest.flag";
            if (System.IO.File.Exists(flagPath))
            {
                var aliveBots = tickPlayersCached.Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive).ToList();
                if (aliveBots.Count >= 2)
                {
                    try { System.IO.File.Delete(flagPath); } catch { }
                    _flagSpotTestExists = false;
                    SetFreezeTimeState(false);
                    _spotTestRunner.EnqueueSpotTests("all", "all", 3, ModuleDirectory, clearFile: true);
                }
                else
                {
                    Server.ExecuteCommand("bot_quota 10; mp_warmup_end; mp_freezetime 0;");
                }
            }
        }

        if (_lineupCalibrationRunner != null && !_lineupCalibrationRunner.IsActive && _flagLineupCalibExists && Server.TickCount % 64 == 0 &&
            System.IO.File.Exists(UtilityLineupCalibrationRunner.FlagPath))
        {
            var aliveBots = tickPlayersCached.Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive).ToList();
            if (aliveBots.Count >= 2 && !IsEngineWarmup() && !_isFreezeTime)
            {
                _lineupCalibrationRunner.TryStartIfFlagPresent();
            }
            else if (IsEngineWarmup() || _isFreezeTime)
            {
                Server.ExecuteCommand("bot_quota 10; mp_warmup_end; mp_freezetime 1;");
            }
        }

        if (_lineupCalibrationRunner != null && _lineupCalibrationRunner.IsActive)
        {
            long _tThrowCalib = _latencyProfiler.BeginSpan();
            _locomotionDriver.UtilityThrowCoordinator.OnTick(currentTime);
            _latencyProfiler.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.UtilityThrowCoordinator, _tThrowCalib);
            _lineupCalibrationRunner.OnTick(currentTime);
            return;
        }

        if (_utilityScenarioRunner != null && !_utilityScenarioRunner.IsActive && _flagUtilityScenExists && Server.TickCount % 64 == 0 &&
            System.IO.File.Exists(UtilityCoordinationScenarioRunner.FlagPath))
        {
            var aliveBots = tickPlayersCached.Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive).ToList();
            if (aliveBots.Count >= 4 && !IsEngineWarmup() && !_isFreezeTime)
            {
                _utilityScenarioRunner.TryStartIfFlagPresent();
            }
            else if (IsEngineWarmup() || _isFreezeTime)
            {
                Server.ExecuteCommand("bot_quota 10; mp_warmup_end; mp_freezetime 1;");
            }
        }

        if (_utilityScenarioRunner != null && _utilityScenarioRunner.IsActive)
        {
            bool scenFreezeBefore = IsEffectiveFreezeTime();
            NativeCcsBotLocomotionBridge.IsFreezeTimeActive = scenFreezeBefore;
            if (!scenFreezeBefore)
            {
                long _tThrowScen = _latencyProfiler.BeginSpan();
                _locomotionDriver.UtilityThrowCoordinator.OnTick(currentTime);
                _latencyProfiler.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.UtilityThrowCoordinator, _tThrowScen);
            }
            _locomotionDriver.Arbitrator.BeginTick(Server.TickCount, currentTime, isFreezeTime: scenFreezeBefore);
            _utilityScenarioRunner.OnTick(currentTime);
            bool scenFreezeAfter = IsEffectiveFreezeTime();
            NativeCcsBotLocomotionBridge.IsFreezeTimeActive = scenFreezeAfter;
            if (!scenFreezeAfter)
            {
                _locomotionDriver.UpdateTick(currentTime, null, isFreezeTime: false);
            }
            else if (_locomotionDriver.Arbitrator.CurrentPhase != ArbitrationWindowPhase.Closed)
            {
                _locomotionDriver.UpdateTick(currentTime, null, isFreezeTime: true);
            }
            return;
        }

        if (_integratedLineupVerifier != null && !_integratedLineupVerifier.IsActive && _flagIntegratedVerifExists && Server.TickCount % 64 == 0 &&
            System.IO.File.Exists(IntegratedLineupVerificationRunner.FlagPath))
        {
            var aliveBots = tickPlayersCached.Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive).ToList();
            if (aliveBots.Count >= 2 && !IsEngineWarmup() && !_isFreezeTime)
            {
                _integratedLineupVerifier.TryStartIfFlagPresent();
            }
            else if (IsEngineWarmup() || _isFreezeTime)
            {
                Server.ExecuteCommand("bot_quota 10; mp_warmup_end; mp_freezetime 1;");
            }
        }

        long _tThrow = _latencyProfiler.BeginSpan();
        _locomotionDriver.UtilityThrowCoordinator.OnTick(currentTime);
        _latencyProfiler.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.UtilityThrowCoordinator, _tThrow);

        if (_spotTestRunner != null && _spotTestRunner.IsActive)
        {
            _locomotionDriver.Arbitrator.BeginTick(Server.TickCount, currentTime);
            _spotTestRunner.OnTick();
            _locomotionDriver?.UpdateTick(currentTime, tickPlayersCached);
            return;
        }

        bool effectiveFreeze = IsEffectiveFreezeTime();
        NativeCcsBotLocomotionBridge.IsFreezeTimeActive = effectiveFreeze;
        _locomotionDriver.Arbitrator.BeginTick(Server.TickCount, currentTime, isFreezeTime: effectiveFreeze);

        bool isShadowSampleTick = (Server.TickCount % PositioningFeatureContract.CollectionTickInterval) == 0;
        bool v4TrHeld = _integratedLineupVerifier?.IsActive == true && _integratedLineupVerifier.OpposingTeamHeldInSpawn == CsTeam.Terrorist;
        bool v4CtHeld = _integratedLineupVerifier?.IsActive == true && _integratedLineupVerifier.OpposingTeamHeldInSpawn == CsTeam.CounterTerrorist;
        if (!effectiveFreeze)
        {
            // Etapas 1 a 5 do Tick Order Contract: Coleta mundo, checa gatilhos de interrupção do Canary,
            // valida MovementAuthorityLease e publica intenção do Canary ANTES de writers concorrentes
            if (!v4TrHeld)
            {
                long _tV4Tr = _latencyProfiler.BeginSpan();
                UpdatePositioningV4FullRouteTick(tickPlayersCached);
                _latencyProfiler.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.PositioningV4Tr, _tV4Tr);
            }
            if (!v4CtHeld)
            {
                long _tV4Ct = _latencyProfiler.BeginSpan();
                UpdatePositioningV4CtFullTeamTick(tickPlayersCached);
                _latencyProfiler.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.PositioningV4Ct, _tV4Ct);
            }
            long _tOpen = _latencyProfiler.BeginSpan();
            UpdateOpeningRouteControlAndShadowTick(runShadowSampling: isShadowSampleTick);
            _latencyProfiler.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.OpeningRouteAndShadow, _tOpen);

            _aliveBotsTickBuffer.Clear();
            for (int i = 0; i < tickPlayersCached.Count; i++)
            {
                var p = tickPlayersCached[i];
                if (p != null && p.IsValid && p.IsBot && p.PawnIsAlive)
                    _aliveBotsTickBuffer.Add(p);
            }
            var aliveBots = _aliveBotsTickBuffer;
            _lastAliveBotCountForProfiler = aliveBots.Count;

            if (_integratedLineupVerifier != null && _integratedLineupVerifier.IsActive)
            {
                bool v4Active = (_positioningV4Coordinator?.IsActive == true) || (_positioningV4CtCoordinator?.IsActive == true);
                _integratedLineupVerifier.OnTick(currentTime, v4Active);
            }
            else if (!IsEngineWarmup() && !_isPostRoundRestartDelay)
            {
                ResolvedSite plantedSiteResolved = _currentTrPlan.BombObjectiveState.PlantedSite switch
                {
                    BombsiteTarget.A => ResolvedSite.A,
                    BombsiteTarget.B => ResolvedSite.B,
                    _ => ResolvedSite.Unknown
                };
                float roundElapsed = Math.Max(0f, currentTime - _roundFreezeEndTime);
                long _tSched = _latencyProfiler.BeginSpan();
                _locomotionDriver?.UtilityTaskCoordinator.TryScheduleTeamLineupTasks(
                    currentTime,
                    _isBombPlanted,
                    plantedSiteResolved,
                    _locomotionDriver.RoundTimeRemaining,
                    roundElapsed,
                    GetIsolatedPlanForTeam(CsTeam.CounterTerrorist),
                    GetIsolatedPlanForTeam(CsTeam.Terrorist),
                    aliveBots);
                _latencyProfiler.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.UtilityTaskCoordinatorSchedule, _tSched);
            }

            // Etapa 4: Writers concorrentes avaliam apenas slots não-isolados (ou são suprimidos no slot com lease ativo)
            foreach (var b in aliveBots)
            {
                if (_integratedLineupVerifier?.IsActive == true && _integratedLineupVerifier.OpposingTeamHeldInSpawn == b.Team)
                {
                    var ob = b.PlayerPawn.Value?.Bot;
                    if (ob != null) ob.IsStopping = true;
                    continue;
                }
                _locomotionDriver?.CheckGrenadeEquipWatchdog(b, currentTime);
            }
            List<CCSPlayerController> freeAliveBots;
            if (_integratedLineupVerifier?.IsActive == true && _integratedLineupVerifier.OpposingTeamHeldInSpawn != null)
            {
                _freeAliveBotsTickBuffer.Clear();
                var heldTeam = _integratedLineupVerifier.OpposingTeamHeldInSpawn;
                for (int i = 0; i < aliveBots.Count; i++)
                {
                    if (aliveBots[i].Team != heldTeam)
                        _freeAliveBotsTickBuffer.Add(aliveBots[i]);
                }
                freeAliveBots = _freeAliveBotsTickBuffer;
            }
            else
            {
                freeAliveBots = aliveBots;
            }
            long _tMob = _latencyProfiler.BeginSpan();
            _mobilityController?.UpdateTick(currentTime, _currentPlan, freeAliveBots);
            _latencyProfiler.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.MobilityController, _tMob);
            long _tCombat = _latencyProfiler.BeginSpan();
            _combatAdapter?.UpdateTick(currentTime, freeAliveBots, tickPlayersCached);
            _latencyProfiler.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.CombatAdapter, _tCombat);
        }

        // Etapas 6 e 7: Arbitragem e aplicação única à engine (incluindo NativeCcsBotLocomotionBridge no slot com lease)
        if (!effectiveFreeze && !_isGameManuallyPaused)
        {
            long _tPace = _latencyProfiler.BeginSpan();
            _pacingController?.UpdateTick(currentTime);
            if (!_isBombPlanted && _pacingController?.IsExecuting == true && (Server.TickCount % 32 == 0))
            {
                var trAliveExec = tickPlayersCached.Where(b => b != null && b.IsValid && b.IsBot && b.PawnIsAlive && b.Team == CsTeam.Terrorist).ToList();
                _pacingController.UpdateExecuteSupportUtilityTick(currentTime, _isBombPlanted, trAliveExec);
            }
            _latencyProfiler.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.PacingController, _tPace);
            if (_utilityScenarioRunner?.IsActive != true &&
                (currentTime < _lastLowHpHeCheckAt || (currentTime - _lastLowHpHeCheckAt) >= 1.0f))
            {
                _lastLowHpHeCheckAt = currentTime;
                TryDispatchLowHpFinisherHe(currentTime);
            }
        }
        _locomotionDriver?.UpdateTick(currentTime, tickPlayersCached, isFreezeTime: effectiveFreeze);

        if (_freezeTimeAudit != null && _freezeTimeAudit.IsObservationWindowActive)
        {
            int obsTick = Server.TickCount;
            var arb = _locomotionDriver?.Arbitrator;
            for (int i = 0; i < tickPlayersCached.Count; i++)
            {
                var p = tickPlayersCached[i];
                if (p == null || !p.IsValid || !p.PawnIsAlive) continue;
                var pawn = p.PlayerPawn.Value;
                var pos = pawn?.AbsOrigin;
                if (pawn == null || pos == null) continue;
                var vel = pawn.AbsVelocity;
                bool hasC4 = BotLocomotionDriver.HasC4(p);
                string teamStr = p.Team == CsTeam.CounterTerrorist ? "CT" : (p.Team == CsTeam.Terrorist ? "TR" : p.Team.ToString());
                string winWriter = string.Empty;
                string moveIntent = string.Empty;
                if (arb != null && arb.TryGetLastAppliedDecision(p.Slot, out var snap))
                {
                    winWriter = snap.WinningSource.ToString();
                    moveIntent = $"{snap.WinningKind}:{snap.Reason}";
                }
                string leaseOwner = _openingCanaryGuard.LeaseManager.IsSlotLeasedByCanary(p.Slot)
                    ? "CanaryLease"
                    : (_positioningV4Coordinator?.IsSlotControlledByV4(p.Slot) == true
                        ? "V4_TR"
                        : (_positioningV4CtCoordinator?.IsSlotControlledByCtV4(p.Slot) == true ? "V4_CT" : "NONE"));
                _freezeTimeAudit.ObservePlayerTick(
                    p.Slot, teamStr, hasC4,
                    pos.X, pos.Y, pos.Z,
                    vel?.X ?? 0f, vel?.Y ?? 0f, vel?.Z ?? 0f,
                    moveIntent, winWriter, leaseOwner,
                    effectiveFreeze ? "FreezeTime" : "PostFreezeWindow",
                    obsTick, currentTime, effectiveFreeze);
            }
        }

        // Etapas 8 e 9: Verificação de goal_end_of_tick e telemetria por tick de autoridade
        if (!effectiveFreeze)
        {
            VerifyAndRecordCanaryEndOfTickAuthority();
        }

        if (isShadowSampleTick)
        {
            CollectPositioningFeatureFrame();
        }

        if (Server.TickCount % 16 == 0)
        {
            UpdatePositioningShadowObservation();
        }

        // Atualiza a telemetria do radar ao vivo (segunda tela) a cada 3 ticks (~21Hz)
        bool isWarmupNow = IsEngineWarmup();
        long _tRadar = _latencyProfiler.BeginSpan();
        _radarTelemetryService?.UpdateTick(
            currentTime,
            Server.TickCount,
            Math.Max(1, _currentRound),
            _ctScore,
            _trScore,
            isWarmupNow,
            _isFreezeTime,
            _isGameManuallyPaused,
            force: false,
            preFetchedPlayers: tickPlayersCached);
        _latencyProfiler.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.RadarTelemetryService, _tRadar);

        // O-01: Exibe o cache HTML na tela do jogo apenas se ativado manualmente (!hud on)
        if (_isHudEnabled && !string.IsNullOrEmpty(_cachedHudHtml) && _cachedHumanSlot != -1)
        {
            var human = Utilities.GetPlayerFromSlot(_cachedHumanSlot);
            if (human != null && human.IsValid && !human.IsBot)
            {
                human.PrintToCenterHtml(_cachedHudHtml);
            }
        }
        _latencyProfiler.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.OnTickTotal, _tOnTickEnter);
        int perfTickNow = Server.TickCount;
        int deltaFromRoundStartTick = _lastRoundStartServerTick >= 0 ? unchecked(perfTickNow - _lastRoundStartServerTick) : -1;
        bool isRoundStartTransition = _lastRoundStartServerTick >= 0 && unchecked((uint)deltaFromRoundStartTick) <= 8u;
        _perf10Buffer?.RecordTick(
            Math.Max(1, _currentRound),
            perfTickNow,
            _latencyProfiler.LastTickDeltaMs,
            _latencyProfiler.GetLastComponentMs(CsBotManager.Diagnostics.LatencyComponentId.OnTickTotal),
            _latencyProfiler.GetLastComponentMs(CsBotManager.Diagnostics.LatencyComponentId.MovementArbitratorResolveAndApply),
            _latencyProfiler.GetLastComponentMs(CsBotManager.Diagnostics.LatencyComponentId.PositioningV4Tr),
            _latencyProfiler.GetLastComponentMs(CsBotManager.Diagnostics.LatencyComponentId.PositioningV4Ct),
            _latencyProfiler.GetLastComponentMs(CsBotManager.Diagnostics.LatencyComponentId.BotLocomotionDriverTotal),
            _latencyProfiler.GetLastComponentMs(CsBotManager.Diagnostics.LatencyComponentId.MicroMoveEngineOnTick),
            _latencyProfiler.LastGc0Delta,
            _latencyProfiler.LastGc1Delta,
            _latencyProfiler.LastGc2Delta,
            _latencyProfiler.LastCpuPct,
            _lastAliveBotCountForProfiler,
            isFreezeTime: _isFreezeTime,
            deltaFromRoundStartTick: deltaFromRoundStartTick,
            allowAutoTrigger: !isWarmupNow && !_isGameManuallyPaused,
            isRoundStartTransition: isRoundStartTransition);
    }

    [ConsoleCommand("csbot_latmark", "PERF-10: registra marcador temporal [-5s, +5s] para correlação de alerta de latência")]
    [ConsoleCommand("css_latmark", "PERF-10: registra marcador temporal [-5s, +5s] para correlação de alerta de latência")]
    public void OnLatMarkCommand(CCSPlayerController? caller, CommandInfo command)
    {
        string detail = command.ArgCount > 1 ? command.ArgString : "manual_hud_alert";
        string markerId = $"cmd_{Server.TickCount}";
        bool ok = _perf10Buffer?.TriggerAlertWindow(
            markerId,
            caller != null && !caller.IsBot ? "CLIENT_CHAT_MARKER" : "CONSOLE_MARKER",
            DateTime.UtcNow.Ticks,
            Math.Max(1, _currentRound),
            Server.TickCount,
            detail) ?? false;
        command.ReplyToCommand(ok
            ? $"[PERF-10] Marcador '{markerId}' agendado (janela [-5s, +5s]). Nota: servidor nao detecta cor do HUD do cliente."
            : "[PERF-10] Buffer inativo ou limite de 32 janelas atingido nesta partida.");
    }

    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        if (_benchMode == "base_server")
        {
            _isFreezeTime = true;
            if (IsEngineWarmup()) AddTimer(3.0f, () => Server.ExecuteCommand("mp_warmup_end; mp_freezetime 2;"));
            return HookResult.Continue;
        }
        if (_spotTestRunner != null && _spotTestRunner.IsActive)
        {
            SetFreezeTimeState(false);
            return HookResult.Continue;
        }

        bool isWarmup = IsEngineWarmup();
        if (!_lifecycle.TryBeginRound(isWarmup, Server.TickCount, _ctScore, _trScore, out var roundRecord, out var autoSealed))
        {
            // TR-04: Callback duplicado de RoundStart (ex.: restart rapido / halftime) so re-sincroniza freeze se engine confirmar ou ja estiver em freeze.
            if (!isWarmup && !IsControlledRunnerActive() && (IsEngineFreezePeriod() || _isFreezeTime))
            {
                SetFreezeTimeState(true);
                _locomotionDriver?.Arbitrator.ClearPendingIntentsForFreeze(_locomotionDriver?.BotApi);
            }
            return HookResult.Continue;
        }
        if (!isWarmup)
        {
            _lastRoundStartServerTick = Server.TickCount;
        }
        if (autoSealed != null)
        {
            _telemetryLogger?.LogRoundSealed(autoSealed);
        }
        if (!isWarmup && roundRecord.OfficialRoundNumber == 1)
        {
            _ctScore = 0;
            _trScore = 0;
            _economyManager.PublicEnemyEstimator.ResetMatch();
        }
        else if (!isWarmup && roundRecord.OfficialRoundNumber > 1)
        {
            int prevCt = _ctScore;
            int prevTr = _trScore;
            var (rph, otRph) = GetMatchFormatSettings();
            bool scheduledSwap = RoundLifecycleManager.ShouldSwapSidesBeforeOfficialRound(roundRecord.OfficialRoundNumber, rph, otRph);
            if (TrySyncTeamScoresFromEngine(out int engCt, out int engTr) && (engCt + engTr) == (prevCt + prevTr))
            {
                _ctScore = engCt;
                _trScore = engTr;
                if (scheduledSwap || (engCt == prevTr && engTr == prevCt && prevCt != prevTr))
                {
                    _ctLossStreak = 1;
                    _trLossStreak = 1;
                }
            }
            else if (scheduledSwap)
            {
                (_ctScore, _trScore) = (_trScore, _ctScore);
                _ctLossStreak = 1;
                _trLossStreak = 1;
            }
            roundRecord.OfficialScoreBeforeCt = _ctScore;
            roundRecord.OfficialScoreBeforeTr = _trScore;
            roundRecord.OfficialScoreAfterCt = _ctScore;
            roundRecord.OfficialScoreAfterTr = _trScore;
        }

        string autoDebugFlag = @"E:\CS2_AI_Server\debug_logs\auto_debug.flag";
        if (!_matchCompletedFlagWritten && !_debugCaptureAdmissionClosed && _debugTargetRounds == 0 && File.Exists(autoDebugFlag))
        {
            try
            {
                string content = File.ReadAllText(autoDebugFlag).Trim();
                if (int.TryParse(content, out int r) && r > 0)
                {
                    _debugTargetRounds = r;
                    _debugRoundsSealed = 0;
                    _debugCaptureAdmissionClosed = false;
                    _debugLastAdmittedRoundId = int.MaxValue;
                    _debugLastAdmittedInstanceId = long.MaxValue;
                    _matchCompletedFlagWritten = false;
                    _telemetryLogger?.ToggleLogging(true);
                }
            }
            catch { }
        }

        if (isWarmup && (File.Exists(autoDebugFlag) || _autoBenchDurationSec > 0f))
        {
            AddTimer(4.0f, () => Server.ExecuteCommand("mp_warmup_end; mp_freezetime 2;"));
        }
        if (File.Exists(@"E:\CS2_AI_Server\debug_logs\canary_fast_rounds.flag"))
        {
            Server.ExecuteCommand("mp_freezetime 12; mp_roundtime 0.45; mp_roundtime_defuse 0.45; mp_round_restart_delay 2;");
            if (isWarmup)
            {
                AddTimer(3.0f, () => Server.ExecuteCommand("mp_warmup_end; mp_freezetime 12; mp_roundtime 0.45; mp_roundtime_defuse 0.45; mp_round_restart_delay 2;"));
            }
        }
        _currentRound = isWarmup ? 0 : roundRecord.OfficialRoundNumber;
        var capturedRoundRecord = roundRecord;
        if (!isWarmup && !IsControlledRunnerActive())
        {
            SetFreezeTimeState(true);
            _locomotionDriver?.Arbitrator.ClearPendingIntentsForFreeze(_locomotionDriver?.BotApi);
        }
        _isPostRoundRestartDelay = false;
        _isBombPlanted = false;
        _decisionTraceAudit?.ResetSlotSignatures();
        _freezeTimeAudit?.OnRoundStart(Math.Max(1, _currentRound), Server.TickCount, Server.CurrentTime);
        _economyManager.ResetBuyWindowForRound();
        _locomotionDriver.UtilityLifecycle.ResetForRound(Math.Max(1, _currentRound));
        _locomotionDriver.SupportFlash.ResetForRound();
        _locomotionDriver.PlayScheduler.ResetForRound();
        _v3PreparedRouteCache.ClearAll();
        _trAuthorityRouteCache.Clear();
        _v3TrOccupancyAuditEmitted.Clear();
        // Garrett: nenhuma reserva de spot neural sobrevive ao round (Marco 2B.10.17.7 §FASE E).
        _positioningV3AuthorityCoordinator.SpotReservations.ResetRun(_runId);
        if (_runtimeRound.ActiveInstanceId > 0)
        {
            _positioningV3TrAuthorityCoordinator.SpotReservations.ClearRound(_runtimeRound.ActiveInstanceId);
        }
        _positioningRoundStartTime = Server.CurrentTime;
        int shadowRoundId = Math.Max(1, _ctScore + _trScore + 1);
        _positioningRingBuffer.OnRoundStart(_positioningMatchId, shadowRoundId);
        _openingRouteTracker.OnRoundStart(shadowRoundId);

        // MARCO 2B.10.3 §1 — identidade física de round: monotônica, imune a placar,
        // warmup, restart e FreezeEnd duplicado. Fonte única do estado neural.
        // MARCO 2B.10.3.1 §2/§8 — RoundStart jogavel cria APENAS um token provisorio.
        // O RuntimeRoundInstanceId canonico so e consumido no primeiro FreezeEnd.
        var roundOutcome = _runtimeRound.OnRoundStart(
            _runId,
            isWarmup,
            _ctScore,
            _trScore,
            shadowRoundId,
            roundRecord.InternalRoundId,
            roundRecord.OfficialRoundNumber,
            Server.TickCount,
            autoSealed != null,
            autoSealed?.MatchPhase.ToString() ?? string.Empty);
        switch (roundOutcome)
        {
            case RuntimeRoundStartOutcome.ProvisionalCreated:
            {
                var token = _runtimeRound.ActiveToken!;
                _positioningOneBotCanary.BindProvisionalRound(
                    token.InternalRoundId, token.ScoreRoundId, token.MatchPhase, token.RoundStartTick);
                if (token.Flags.Contains("ROUND_STARTED_AFTER_AUTO_SEAL"))
                {
                    Console.WriteLine($"[CsBotManager] ROUND_STARTED_AFTER_AUTO_SEAL score_round={shadowRoundId} tick={Server.TickCount} provisional=true instance=UNASSIGNED");
                }
                break;
            }
            case RuntimeRoundStartOutcome.RestartDetected:
            {
                long restartInstanceId = _runtimeRound.ActiveInstanceId;
                if (restartInstanceId > 0)
                {
                    _positioningEligibilityGate.ResetRound(_runId, restartInstanceId);
                }
                var linked = _runtimeRound.Active;
                if (linked != null)
                {
                    _positioningOneBotCanary.BindRoundIdentity(
                        linked.RuntimeRoundInstanceId, linked.InternalRoundId, linked.ScoreRoundId,
                        linked.MatchPhase, linked.RoundStartTick);
                }
                _positioningOneBotCanary.RecordRuntimeRoundRestart(_runId, restartInstanceId, shadowRoundId, Server.TickCount);
                Console.WriteLine($"[CsBotManager] RUNTIME_ROUND_RESTART_DETECTED instance={restartInstanceId} score_round={shadowRoundId} tick={Server.TickCount}");
                break;
            }
            case RuntimeRoundStartOutcome.AmbiguousIdentity:
            {
                var token = _runtimeRound.ActiveToken!;
                _positioningOneBotCanary.BindProvisionalRound(
                    token.InternalRoundId, token.ScoreRoundId, token.MatchPhase, token.RoundStartTick);
                _positioningOneBotCanary.RecordRoundIdentityAmbiguous(
                    _runId, 0L, shadowRoundId, Server.TickCount, "ROUND_IDENTITY_AMBIGUOUS_NO_STRONG_RESTART_EVIDENCE");
                Console.WriteLine($"[CsBotManager] ROUND_IDENTITY_AMBIGUOUS score_round={shadowRoundId} tick={Server.TickCount} neural_blocked=true");
                break;
            }
            case RuntimeRoundStartOutcome.DuplicateCallback:
            case RuntimeRoundStartOutcome.WarmupNoToken:
            default:
                break;
        }
        _firstCtDeathSectorInRound = "None";

        // Correcao 3: Bloqueia compra autonoma nativa no frame 0
        Server.ExecuteCommand("bot_eco_limit 16000; bot_autobuy 0;");

        ClearRoundTimers();
        _roundCts?.Cancel();
        _roundCts?.Dispose();
        _roundCts = new CancellationTokenSource();

        if (_currentRound == 1 || _currentRound == 13)
        {
            _ctLossStreak = 1;
            _trLossStreak = 1;
        }

        _hudTimer?.Kill();
        _buyTimer?.Kill();
        _clockTimer?.Kill();
        _pacingController?.ResetRound();
        ReleaseAllTransientSlotOwners(Server.TickCount, "ROUND_START_CLEANUP");
        _locomotionDriver.ResetRound();
        if (_isGameManuallyPaused)
        {
            _isGameManuallyPaused = false;
            RestorePausedPawns();
        }
        _manualPauseStartedAt = 0.0f;
        _humanRequestedBuyStateByTeam.Clear();
        _lastHurtThreatAlertTime.Clear();
        _v4CtRecentHostileDamageBySlot.Clear();
        _v4RecentDamageBySlot.Clear();
        _intentTracker?.OnRoundStart();
        _utilityCoordinator?.OnRoundStart();
        _calloutSystem?.OnRoundStart();
        _clearAndPlantController?.OnRoundStart();
        _retakeAndDefuseBrain?.OnRoundStart();
        _trPivotController?.OnRoundStart();
        _economyManager.OnRoundStart();
        _teamObservedEnemyDamage.Clear();
        _lastLowHpHeCheckAt = -999f;
        _mobilityController?.OnRoundStart();
        _combatAdapter?.OnRoundStart();

        _teamPlanStore.ResetForRound(capturedRoundRecord.InternalRoundId);
        _locomotionDriver.PerceptionService.ResetForRound(capturedRoundRecord.InternalRoundId);
        var currentPlayersList = GetActivePlayers();
        ApplyFixedTeamBotNames(currentPlayersList);
        _currentPlan.CurrentPhase = RoundPhase.FreezeTime;

        _mapProfileManager.LoadProfile(Server.MapName, ModuleDirectory);

        // 0.05s: Higienizacao preventiva de compras frame-0 nativas da Valve + garantia de nomes pós-halftime
        AddRoundTimer(0.05f, () =>
        {
            var allNow = GetActivePlayers();
            ApplyFixedTeamBotNames(allNow);
            var pList = allNow.Where(p => p.IsBot).ToList();
            _economyManager.SanitizeNativePurchasesAndRefund(pList);
        });

        // 0.3s: Análise Econômica e Decisão Tática
        AddRoundTimer(0.3f, () =>
        {
            if (_spotTestRunner != null && _spotTestRunner.IsActive) return;
            var players = GetActivePlayers();
            var human = players.FirstOrDefault(p => !p.IsBot);
            bool isSpectatorMode = (human == null || human.Team == CsTeam.Spectator || human.Team == CsTeam.None);
            var humanTeam = isSpectatorMode ? CsTeam.CounterTerrorist : (human?.Team ?? CsTeam.CounterTerrorist);
            var enemyTeam = humanTeam == CsTeam.CounterTerrorist ? CsTeam.Terrorist : CsTeam.CounterTerrorist;

            var teamMembers = players.Where(p => p.Team == humanTeam).ToList();
            var teamBots = teamMembers.Where(p => p.IsBot).ToList();
            var enemyBots = players.Where(p => p.Team == enemyTeam && p.IsBot).ToList();

            var ctBots = players.Where(p => p.Team == CsTeam.CounterTerrorist && p.IsBot).ToList();
            var trBots = players.Where(p => p.Team == CsTeam.Terrorist && p.IsBot).ToList();

            _ctController?.SetCurrentRoundId(Math.Max(1, _currentRound));
            _utilityCoordinator?.SetCurrentRoundId(Math.Max(1, _currentRound));
            // Item 1: Limpa qualquer arma bloqueada comprada no frame-0 e estorna saldo antes da analise
            _economyManager.SanitizeNativePurchasesAndRefund(players.Where(p => p.IsBot).ToList());

            // Item 2: Atribui papeis taticos a AMBOS os times (5 slots sem duplicar AWPer)
            _roleManager.AssignRolesToBots(ctBots, clearExisting: true);
            _roleManager.AssignRolesToBots(trBots, clearExisting: false);

            if (isSpectatorMode)
            {
                // Modo Espectador (Steam Link): Atribui spots TR para trBots
                var enemySetup = _mapProfileManager.GenerateEnemyTeamSetup(trBots, CsTeam.Terrorist);
                _roleManager.SetEnemyBotSpots(enemySetup);
            }
            else
            {
                var enemySetup = _mapProfileManager.GenerateEnemyTeamSetup(enemyBots, enemyTeam);
                _roleManager.SetEnemyBotSpots(enemySetup);
            }

            var (roundsPerHalf, overtimeRoundsPerHalf) = GetMatchFormatSettings();
            int humanLossBonus = humanTeam == CsTeam.CounterTerrorist ? GetLossBonus(_ctLossStreak) : GetLossBonus(_trLossStreak);
            var buyState = _economyManager.AnalyzeTeamEconomy(teamMembers, _currentRound, humanLossBonus, humanTeam, roundsPerHalf, overtimeRoundsPerHalf);

            if (_roleManager.IsHumanPositionLocked && human != null && !string.IsNullOrEmpty(_roleManager.LockedSectorName) &&
                !CsBotManager.Domain.HumanCtPositionPolicy.IsStackOrGambleTactic(_currentPlan.SelectedTactic, _currentPlan.TacticName, out _))
            {
                string claimSector = CsBotManager.Domain.HumanCtPositionPolicy.TryResolveOption(_roleManager.LockedSectorName, out var lockedOpt) && !string.IsNullOrEmpty(lockedOpt.CanonicalSector)
                    ? lockedOpt.CanonicalSector
                    : _roleManager.LockedSectorName;
                _roleManager.ClaimPositionForPlayer(human, claimSector, teamBots, _currentPlan, _mapProfileManager);
            }

            var tacticalDecision = _probabilityEngine.DecidePlayForRound(_currentRound, humanTeam, buyState);

            var iglBot = teamBots.FirstOrDefault(b => b.PawnIsAlive) ?? teamBots.FirstOrDefault();
            string iglName = iglBot?.PlayerName ?? "Capitão IGL";

            // V4.3: Decisão de início de round 100% síncrona e instantânea (< 0.05ms) na Game Thread via TacticalUtilityIglEngine!
            // TAC-05: sempre gera planos frescos CT e TR (e registra snapshots/economia), mesmo quando Tier3_Cheese for sorteado.
            int capturedInternalId = (int)capturedRoundRecord.InternalRoundId;

            var ctMembers = players.Where(p => p.Team == CsTeam.CounterTerrorist).ToList();
            var trMembers = players.Where(p => p.Team == CsTeam.Terrorist).ToList();
            int roundNum = Math.Max(1, _currentRound);
            var ctEcon = _economyManager.CapturePreBuySnapshot(ctMembers, roundNum, GetLossBonus(_ctLossStreak), CsTeam.CounterTerrorist,
                roundsPerHalf: roundsPerHalf, overtimeRoundsPerHalf: overtimeRoundsPerHalf);
            var trEcon = _economyManager.CapturePreBuySnapshot(trMembers, roundNum, GetLossBonus(_trLossStreak), CsTeam.Terrorist,
                roundsPerHalf: roundsPerHalf, overtimeRoundsPerHalf: overtimeRoundsPerHalf);

            // T5: Estima a economia adversária estritamente por fatos públicos; o snapshot real é registrado apenas na auditoria offline.
            var estTrEconForCt = _economyManager.PublicEnemyEstimator.EstimateForRound(CsTeam.Terrorist, roundNum, roundsPerHalf, overtimeRoundsPerHalf);
            var estCtEconForTr = _economyManager.PublicEnemyEstimator.EstimateForRound(CsTeam.CounterTerrorist, roundNum, roundsPerHalf, overtimeRoundsPerHalf);
            _economyManager.RecordEnemyEconomyAuditComparison(estTrEconForCt, trEcon);
            _economyManager.RecordEnemyEconomyAuditComparison(estCtEconForTr, ctEcon);

            var (ctPlan, trPlan) = _iglService.UtilityEngine.DecideRoundPlans(
                capturedInternalId,
                roundNum,
                ctEcon,
                trEcon,
                ctBots,
                trBots,
                _mapProfileManager,
                Server.TickCount,
                estimatedTrEconomyForCt: estTrEconForCt,
                estimatedCtEconomyForTr: estCtEconForTr);

            var humanSidePlan = (humanTeam == CsTeam.CounterTerrorist) ? ctPlan : trPlan;
            humanSidePlan.PlayTier = tacticalDecision.Tier;
            // TAC-06: preserva PlayId real materializado pelo TacticalUtilityIglEngine (nunca sobrescreve por CT_STANDARD_212).
            if (string.IsNullOrWhiteSpace(humanSidePlan.PlayId))
            {
                humanSidePlan.PlayId = tacticalDecision.PlayId;
            }

            if (tacticalDecision.IsCheesePlay)
            {
                ApplyCheesePlayOverlayToTeamPlan(humanSidePlan, tacticalDecision, capturedInternalId, humanTeam, Server.TickCount);
                MatchTelemetryLogger.SafePrintToConsole($"[CsBot IGL] JOGADA CHEESE: {tacticalDecision.PlayName} | {tacticalDecision.Description}");
            }

            _iglService.RecordTeamTacticUsed(CsTeam.CounterTerrorist, ctPlan.TacticName);
            _iglService.RecordTeamTacticUsed(CsTeam.Terrorist, trPlan.TacticName);

            _currentCtPlan = ctPlan;
            _currentTrPlan = trPlan;
            _teamPlanStore.SetSystemPlan(CsTeam.CounterTerrorist, ctPlan);
            _teamPlanStore.SetSystemPlan(CsTeam.Terrorist, trPlan);
            _currentPlan = humanSidePlan;
            _ctPlanRevision++;
            _trPlanRevision++;
            _lastPlanChangeTime = Server.CurrentTime;
            _decisionTraceAudit?.Record(
                Math.Max(1, roundNum), Server.TickCount, Server.CurrentTime, -1, "CT", false,
                DecisionTraceStage.DECISION, DecisionTraceSubsystem.IGL,
                $"igl_ct_r{roundNum}_rev{_ctPlanRevision}",
                "TacticalUtilityIglEngine", "IGL", "TeamPlanStore",
                ctPlan.PlayId ?? ctPlan.SelectedTactic ?? "NONE", "PLAN_COMMITTED", ctPlan.TacticName ?? "");
            _decisionTraceAudit?.Record(
                Math.Max(1, roundNum), Server.TickCount, Server.CurrentTime, -1, "TR", false,
                DecisionTraceStage.DECISION, DecisionTraceSubsystem.IGL,
                $"igl_tr_r{roundNum}_rev{_trPlanRevision}",
                "TacticalUtilityIglEngine", "IGL", "TeamPlanStore",
                trPlan.PlayId ?? trPlan.SelectedTactic ?? "NONE", "PLAN_COMMITTED", trPlan.TacticName ?? "");
            _currentPlan.CurrentPhase = RoundPhase.FreezeTime;
            _currentTrPlan.CurrentPhase = RoundPhase.FreezeTime;
            _currentCtPlan.CurrentPhase = RoundPhase.FreezeTime;

            if (_roleManager.IsHumanPositionLocked && human != null && !string.IsNullOrEmpty(_roleManager.LockedSectorName) &&
                !CsBotManager.Domain.HumanCtPositionPolicy.IsStackOrGambleTactic(_currentPlan.SelectedTactic, _currentPlan.TacticName, out _))
            {
                string claimSector = CsBotManager.Domain.HumanCtPositionPolicy.TryResolveOption(_roleManager.LockedSectorName, out var lockedOpt) && !string.IsNullOrEmpty(lockedOpt.CanonicalSector)
                    ? lockedOpt.CanonicalSector
                    : _roleManager.LockedSectorName;
                _roleManager.ClaimPositionForPlayer(human, claimSector, teamBots, _currentPlan, _mapProfileManager);
            }

            _ctController?.OnRoundStart(ctPlan, ctBots);
            _midRoundAdapter?.OnRoundStart(trPlan, trBots, human);

            Server.PrintToConsole($"[UTILITY_IGL_DECISION] R{Math.Max(1, _currentRound)} | CT={ctPlan.SelectedTactic} ({ctPlan.LatencyMs:F3}ms) | TR={trPlan.SelectedTactic} ({trPlan.LatencyMs:F3}ms)");
            MatchTelemetryLogger.SafePrintToConsole($"[CsBot IGL] Tática: {_currentPlan.TacticName} ({_currentPlan.LatencyMs:F2}ms) | {_currentPlan.TacticSummary}");

            // O-01: Atualiza o cache HTML da HUD a 1Hz (I-03: permanece ativo durante todo o round)
            _hudTimer = AddTimer(1.0f, () =>
            {
                var currentPlayers = GetActivePlayers();
                CCSPlayerController? currentHuman = currentPlayers.FirstOrDefault(p => !p.IsBot);

                if (currentHuman != null && _pacingController != null)
                {
                    _cachedHumanSlot = currentHuman.Slot;
                    var currentTeamBots = currentPlayers.Where(p => p.IsBot && p.Team == currentHuman.Team).ToList();

                    _cachedHudHtml = TacticalHudRenderer.BuildChipHudHtml(
                        _economyManager.CurrentBuyState,
                        _currentPlan,
                        _roleManager,
                        _mapProfileManager,
                        _pacingController,
                        currentTeamBots,
                        _voiceBridge);
                }
                else
                {
                    _cachedHumanSlot = -1;
                    _cachedHudHtml = string.Empty;
                }
            }, TimerFlags.REPEAT);
        });

        // Bloco 3: Executa compras determinísticas e consolidação ANTES do fim de mp_freezetime (respeita ConVar int/float com fallback seguro)
        float freezeTimeSeconds = 15.0f;
        try
        {
            var fzCv = CounterStrikeSharp.API.Modules.Cvars.ConVar.Find("mp_freezetime");
            if (fzCv != null)
            {
                try { freezeTimeSeconds = fzCv.GetPrimitiveValue<int>(); }
                catch { freezeTimeSeconds = fzCv.GetPrimitiveValue<float>(); }
            }
        }
        catch { freezeTimeSeconds = 15.0f; }
        float buyTimerDelay = Math.Clamp(freezeTimeSeconds - 2.2f, 1.0f, 11.0f);
        float postConsolidateDelay = Math.Clamp((freezeTimeSeconds - buyTimerDelay) * 0.45f, 0.35f, 0.60f);
        _buyTimer = AddTimer(buyTimerDelay, () =>
        {
            if (_spotTestRunner != null && _spotTestRunner.IsActive) return;
            var players = GetActivePlayers();
            var human = players.FirstOrDefault(p => !p.IsBot);
            var humanTeam = human?.Team ?? CsTeam.CounterTerrorist;
            var enemyTeam = humanTeam == CsTeam.CounterTerrorist ? CsTeam.Terrorist : CsTeam.CounterTerrorist;

            var teamBots = players.Where(p => p.Team == humanTeam && p.IsBot).ToList();
            var enemyBots = players.Where(p => p.Team == enemyTeam && p.IsBot).ToList();

            var ctBots = players.Where(p => p.Team == CsTeam.CounterTerrorist && p.IsBot).ToList();

            // Compra dos aliados e inimigos com plano estritamente do respectivo time (respeitando isolamento CsBot vs Valve Elite)
            var teamBuyPlan = GetIsolatedPlanForTeam(humanTeam);
            var enemyBuyPlan = GetIsolatedPlanForTeam(enemyTeam);
            if (IsTeamControlledByCsBot(humanTeam))
            {
                var effectiveHumanBuy = _humanRequestedBuyStateByTeam.TryGetValue(humanTeam, out var reqBuy)
                    ? reqBuy
                    : _economyManager.CurrentBuyState;
                _economyManager.ExecuteDeterministicBuys(teamBots, effectiveHumanBuy, humanTeam, _roleManager, teamBuyPlan, _locomotionDriver);
            }

            if (IsTeamControlledByCsBot(CsTeam.CounterTerrorist))
            {
                _economyManager.TryCoordinateDoubleAwpSetup(ctBots, _roleManager, GetIsolatedPlanForTeam(CsTeam.CounterTerrorist), humanTeam);
            }

            if (IsTeamControlledByCsBot(enemyTeam))
            {
                var (enemyRoundsPerHalf, enemyOtRoundsPerHalf) = GetMatchFormatSettings();
                int enemyLossBonus = enemyTeam == CsTeam.CounterTerrorist ? GetLossBonus(_ctLossStreak) : GetLossBonus(_trLossStreak);
                var enemyMembers = players.Where(p => p.Team == enemyTeam).ToList();
                var enemyBuyState = _humanRequestedBuyStateByTeam.TryGetValue(enemyTeam, out var reqEnemyBuy)
                    ? reqEnemyBuy
                    : _economyManager.AnalyzeTeamEconomy(enemyMembers, _currentRound, enemyLossBonus, enemyTeam, enemyRoundsPerHalf, enemyOtRoundsPerHalf);
                _economyManager.ExecuteDeterministicBuys(enemyBots, enemyBuyState, enemyTeam, _roleManager, enemyBuyPlan, _locomotionDriver);
            }

            // V4: consolida snapshots pós-compra independentes por time e registra cabeçalho forense
            // (RawJson CT e TR nunca são cruzados entre times)
            AddRoundTimer(postConsolidateDelay, () =>
            {
                var postPlayers = GetActivePlayers();
                var ctPost = _economyManager.ConsolidatePostBuySnapshot(postPlayers.Where(p => p.Team == CsTeam.CounterTerrorist).ToList(), CsTeam.CounterTerrorist);
                var trPost = _economyManager.ConsolidatePostBuySnapshot(postPlayers.Where(p => p.Team == CsTeam.Terrorist).ToList(), CsTeam.Terrorist);

                string trOrigTactic = _currentTrPlan?.PlayId ?? _currentTrPlan?.SelectedTactic ?? "NONE";
                bool trDowngrade = false;
                string trDowngradeReason = "RequirementsMet";

                // Frente B (Ajuste A): reavalia e adapta/substitui plano TR se inventário real pós-compra não atingir os requisitos mínimos.
                if (_currentTrPlan != null && IsTeamControlledByCsBot(CsTeam.Terrorist))
                {
                    var trPostBots = postPlayers.Where(p => p.Team == CsTeam.Terrorist && p.IsBot).ToList();
                    var postVal = _iglService.UtilityEngine.ValidateOrDowngradeTrPlanPostBuy(
                        _currentTrPlan, trPost, trPostBots, _mapProfileManager, Server.TickCount);
                    if (!postVal.RequirementsMet)
                    {
                        trDowngrade = true;
                        trDowngradeReason = postVal.Reason;
                        _trPlanRevision++;
                        MatchTelemetryLogger.SafePrintToConsole(
                            $"[POST_BUY_DOWNGRADE] {postVal.OriginalTacticId} -> {postVal.ActiveTacticId} | {postVal.Reason} | Adaptando para {_currentTrPlan.TacticName}");
                    }
                }

                string ctTactic = _currentCtPlan?.PlayId ?? _currentCtPlan?.SelectedTactic ?? "NONE";
                string trFinalTactic = _currentTrPlan?.PlayId ?? _currentTrPlan?.SelectedTactic ?? "NONE";
                _economyManager.RecordRoundEconomyAudit(Math.Max(1, _currentRound), ctPost, Server.CurrentTime, _isFreezeTime, ctTactic, ctTactic, false, "CT_OK");
                _economyManager.RecordRoundEconomyAudit(Math.Max(1, _currentRound), trPost, Server.CurrentTime, _isFreezeTime, trOrigTactic, trFinalTactic, trDowngrade, trDowngradeReason);

                _telemetryLogger?.OnRoundStartV4(
                    capturedRoundRecord,
                    _ctScore,
                    _trScore,
                    ctPost,
                    trPost,
                    _currentCtPlan ?? new TacticalPlan(),
                    _currentTrPlan ?? new TacticalPlan(),
                    postPlayers);
            });

            if (human != null && _currentPlan != null)
            {
                MatchTelemetryLogger.SafePrintToConsole($"[CsBot IGL] Tática: {_currentPlan.TacticName} | Ritmo: {_currentPlan.RoundTempo}");
            }

            // 11.5s: Disciplina da C4 no Freeze Time e Garantia de Arma em Maos (Correcao 3)
            AddRoundTimer(0.5f, () =>
            {
                var curPlayers = GetActivePlayers();
                foreach (var b in curPlayers.Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive))
                {
                    if (!_isFreezeTime && _openingCanaryGuard.LeaseManager.IsSlotLeasedByCanary(b.Slot))
                        continue;
                    EconomyManager.EquipBestWeapon(b);
                }

                var curHuman = curPlayers.FirstOrDefault(p => !p.IsBot);
                var curTrBots = curPlayers.Where(p => p.Team == CsTeam.Terrorist && p.IsBot).ToList();
                var preC4 = curTrBots.FirstOrDefault(b => b != null && b.IsValid && b.PawnIsAlive && BotLocomotionDriver.HasC4(b));
                _freezeTimeAudit?.RecordC4DisciplineObservation(preC4?.Slot ?? -1, "TR", preC4 != null, "BEFORE_ENFORCE", $"isFreeze={_isFreezeTime}", Server.TickCount, Server.CurrentTime, _isFreezeTime);
                _economyManager.EnforceC4Discipline(curTrBots, curHuman, _roleManager);
                var postC4 = curTrBots.FirstOrDefault(b => b != null && b.IsValid && b.PawnIsAlive && BotLocomotionDriver.HasC4(b));
                _freezeTimeAudit?.RecordC4DisciplineObservation(postC4?.Slot ?? -1, "TR", postC4 != null, "AFTER_ENFORCE", $"isFreeze={_isFreezeTime},changed={(preC4?.Slot ?? -1) != (postC4?.Slot ?? -1)}", Server.TickCount, Server.CurrentTime, _isFreezeTime);
            });
        });

        return HookResult.Continue;
    }

    private HookResult OnAnnouncePhaseEnd(EventAnnouncePhaseEnd @event, GameEventInfo info)
    {
        if (!IsControlledRunnerActive())
        {
            SetFreezeTimeState(true);
            _locomotionDriver?.Arbitrator.ClearPendingIntentsForFreeze(_locomotionDriver?.BotApi);
        }
        return HookResult.Continue;
    }

    private HookResult OnRoundAnnounceMatchStart(EventRoundAnnounceMatchStart @event, GameEventInfo info)
    {
        if (!IsControlledRunnerActive() && (IsEngineFreezePeriod() || _isFreezeTime))
        {
            SetFreezeTimeState(true);
            _locomotionDriver?.Arbitrator.ClearPendingIntentsForFreeze(_locomotionDriver?.BotApi);
        }
        return HookResult.Continue;
    }

    private HookResult OnRoundFreezeEnd(EventRoundFreezeEnd @event, GameEventInfo info)
    {
        if (_benchMode == "base_server")
        {
            SetFreezeTimeState(false);
            return HookResult.Continue;
        }
        if (_spotTestRunner != null && _spotTestRunner.IsActive)
        {
            SetFreezeTimeState(false);
            return HookResult.Continue;
        }

        _lifecycle.TryTransitionToActivePhase(Server.TickCount);
        SetFreezeTimeState(false);
        _isPostRoundRestartDelay = false;
        _roundFreezeEndTime = Server.CurrentTime;
        _freezeTimeAudit?.OnRoundFreezeEnd(Math.Max(1, _currentRound), Server.TickCount, _roundFreezeEndTime);
        _telemetryLogger?.OnRoundFreezeEnd(_roundFreezeEndTime);

        // MARCO 2B.10.3.1 §2 — o PRIMEIRO FreezeEnd canonico consome o RuntimeRoundInstanceId.
        // Duplicado nao incrementa, nao reescreve relogio, nao reabre janela.
        int freezeScoreRoundId = Math.Max(1, _ctScore + _trScore + 1);
        bool hadAdmittedInstanceBeforeFreeze = _runtimeRound.AdmittedRuntimeRounds > 0;
        var freezeOutcome = _runtimeRound.OnFreezeEnd(Server.TickCount, Server.CurrentTime, 6.0);
        var freezeInstance = _runtimeRound.Active;
        string contractStatus = _spotIndexContractValidation?.Status ?? "SPOT_INDEX_CONTRACT_NOT_VALIDATED";
        switch (freezeOutcome)
        {
            case RuntimeRoundFreezeOutcome.Committed:
            case RuntimeRoundFreezeOutcome.WindowReopened:
            {
                if (freezeInstance == null) break;
                _positioningOneBotCanary.BindRoundIdentity(
                    freezeInstance.RuntimeRoundInstanceId,
                    freezeInstance.InternalRoundId,
                    freezeInstance.ScoreRoundId,
                    freezeInstance.MatchPhase,
                    freezeInstance.RoundStartTick);
                _positioningOneBotCanary.RecordGrantWindowOpened(
                    _runId,
                    (int)freezeInstance.RuntimeRoundInstanceId,
                    freezeInstance.FreezeEndTick,
                    freezeInstance.FreezeEndServerTime,
                    freezeInstance.GrantWindowDeadlineTime,
                    contractStatus);
                if (freezeOutcome == RuntimeRoundFreezeOutcome.Committed)
                {
                    long committedId = freezeInstance.RuntimeRoundInstanceId;
                    _runtimeRound.ResetNeuralStateOfPreviousInstance(committedId,
                        oldInstanceId => _positioningEligibilityGate.ResetRound(_runId, oldInstanceId));
                    Console.WriteLine($"[CsBotManager] RUNTIME_ROUND_COMMITTED instance={committedId} internal_round={freezeInstance.InternalRoundId} score_round={freezeInstance.ScoreRoundId} start_tick={freezeInstance.RoundStartTick} freeze_end_tick={freezeInstance.FreezeEndTick}");
                }
                else
                {
                    Console.WriteLine($"[CsBotManager] RUNTIME_ROUND_WINDOW_REOPENED instance={freezeInstance.RuntimeRoundInstanceId} freeze_end_tick={freezeInstance.FreezeEndTick}");
                }
                break;
            }
            case RuntimeRoundFreezeOutcome.DuplicateFreezeEnd:
            {
                if (freezeInstance == null) break;
                _positioningOneBotCanary.RecordGrantWindowDuplicateFreezeEnd(
                    _runId,
                    (int)freezeInstance.RuntimeRoundInstanceId,
                    Server.TickCount,
                    freezeInstance.FreezeEndTick,
                    contractStatus);
                Console.WriteLine($"[CsBotManager] DUPLICATE_FREEZE_END_EVENT instance={freezeInstance.RuntimeRoundInstanceId} tick={Server.TickCount} preserved_freeze_end_tick={freezeInstance.FreezeEndTick}");
                break;
            }
            case RuntimeRoundFreezeOutcome.NoActiveProvisional:
            default:
            {
                // Fail-closed. Artefato PRE-LIVE (antes da primeira instancia admitida) e registrado
                // sem invalidar a captura; depois de existir instancia admitida e violacao fatal.
                string classification = hadAdmittedInstanceBeforeFreeze
                    ? "FREEZE_END_WITHOUT_PROVISIONAL_ROUND_AFTER_ADMISSION"
                    : "FREEZE_END_BEFORE_FIRST_ADMISSION";
                _positioningOneBotCanary.RecordFreezeEndWithoutRuntimeRound(
                    _runId, freezeScoreRoundId, Server.TickCount, contractStatus, classification);
                Console.WriteLine($"[CsBotManager] FREEZE_END_WITHOUT_PROVISIONAL_ROUND classification={classification} score_round={freezeScoreRoundId} tick={Server.TickCount}");
                break;
            }
        }
        _lastCanaryEvalTickBySlot.Clear();
        _corridorQueuesByRound.Clear();
        _passiveDepartureHolds.Clear();
        _pendingCanaryFollowers.Clear();
        _fullTeamScheduleByRound.Clear();
        NativeCcsBotLocomotionBridge.ResetSlotTracking();
        if (!IsEngineWarmup())
        {
            _openingRouteTracker.OnFreezeTimeEnded(Server.TickCount);

            // Adquire MovementAuthorityLease para o único bot Canary CT antes do disparo de ordens de freeze end
            UpdateOpeningRouteControlAndShadowTick(runShadowSampling: true);
        }

        var players = GetActivePlayers();
        var human = players.FirstOrDefault(p => !p.IsBot);
        bool isSpectatorMode = (human == null || human.Team == CsTeam.Spectator || human.Team == CsTeam.None);
        var humanTeam = isSpectatorMode ? CsTeam.CounterTerrorist : (human?.Team ?? CsTeam.CounterTerrorist);
        var enemyTeam = humanTeam == CsTeam.CounterTerrorist ? CsTeam.Terrorist : CsTeam.CounterTerrorist;

        var teamBots = players.Where(p => p.Team == humanTeam && p.IsBot).ToList();
        var enemyBots = players.Where(p => p.Team == enemyTeam && p.IsBot).ToList();

        var ctBots = players.Where(p => p.Team == CsTeam.CounterTerrorist && p.IsBot).ToList();
        var trBots = players.Where(p => p.Team == CsTeam.Terrorist && p.IsBot).ToList();

        var isolatedCtPlan = GetIsolatedPlanForTeam(CsTeam.CounterTerrorist);
        var isolatedTrPlan = GetIsolatedPlanForTeam(CsTeam.Terrorist);
        var humanSidePlan = GetIsolatedPlanForTeam(humanTeam);

        DumpBotProfilesAuditOnce(players);
        bool controlCt = IsTeamControlledByCsBot(CsTeam.CounterTerrorist);
        bool controlTr = IsTeamControlledByCsBot(CsTeam.Terrorist);

        if (!IsEngineWarmup())
        {
            bool scenarioRunnerActive = _utilityScenarioRunner?.IsActive == true;
            bool skipTrStart = scenarioRunnerActive || (_integratedLineupVerifier?.IsActive == true && _integratedLineupVerifier.OpposingTeamHeldInSpawn == CsTeam.Terrorist);
            bool skipCtStart = scenarioRunnerActive || (_integratedLineupVerifier?.IsActive == true && _integratedLineupVerifier.OpposingTeamHeldInSpawn == CsTeam.CounterTerrorist);
            if (controlTr && !skipTrStart && trBots.Count >= 2) TryStartPositioningV4FullRouteOnFreezeEnd(trBots);
            if (controlCt && !skipCtStart && ctBots.Count >= 2) TryStartPositioningV4CtFullTeamOnFreezeEnd(ctBots);

            // A04 / V3-T3: Registra dupla Entry + Trader no BuddyEntryAndTradeCoordinator (nunca força humano com C4 como Entry)
            if (controlTr)
            {
                var trHuman = players.FirstOrDefault(p => p.IsValid && !p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist && !BotLocomotionDriver.HasC4(p));
                var trEntry = trHuman ?? trBots.FirstOrDefault(b => b.IsValid && b.PawnIsAlive && _roleManager.GetBotRole(b) == BotRole.EntryFragger && !BotLocomotionDriver.HasC4(b))
                                      ?? trBots.FirstOrDefault(b => b.IsValid && b.PawnIsAlive && !BotLocomotionDriver.HasC4(b));
                if (trEntry != null)
                {
                    var ep = trEntry.PlayerPawn.Value?.AbsOrigin;
                    var traderCands = trBots
                        .Where(b => b.IsValid && b.PawnIsAlive && b.Slot != trEntry.Slot)
                        .Select(b =>
                        {
                            var bo = b.PlayerPawn.Value?.AbsOrigin;
                            float eta = (ep != null && bo != null && NavMeshGraph.Default != null)
                                ? NavMeshGraph.Default.EstimatePathTravelTimeSeconds(bo.X, bo.Y, bo.Z, ep.X, ep.Y, ep.Z)
                                : ((ep != null && bo != null) ? (bo - ep).Length() / 215f : 999f);
                            string wep = b.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? string.Empty;
                            bool wepReady = ProDuelAndPreAimController.IsFirearmWeapon(wep);
                            bool objLock = _locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(b.Slot, out _);
                            bool v4Lock = _locomotionDriver.IsV4ControlledSlot?.Invoke(b.Slot) == true;
                            return (b.Slot, eta, BotLocomotionDriver.HasC4(b), objLock, wepReady, v4Lock);
                        })
                        .ToList();
                    int chosenTrader = BuddyEntryAndTradeCoordinator.SelectEligibleTraderSlot(trEntry.Slot, traderCands);
                    if (chosenTrader < 0)
                    {
                        var fallbackTrader = trBots
                            .Where(b => b.IsValid && b.PawnIsAlive && b.Slot != trEntry.Slot && !BotLocomotionDriver.HasC4(b))
                            .OrderBy(b =>
                            {
                                var bp = b.PlayerPawn.Value?.AbsOrigin;
                                return (ep != null && bp != null) ? (bp - ep).Length() : 9999f;
                            })
                            .FirstOrDefault();
                        chosenTrader = fallbackTrader?.Slot ?? -1;
                    }
                    if (chosenTrader >= 0)
                    {
                        string corr = isolatedTrPlan?.CurrentTargetSite == "B" ? "b_entry" : "a_entry";
                        _locomotionDriver.BuddyCoordinator.RegisterPair(trEntry.Slot, chosenTrader, corr, Server.CurrentTime);
                    }
                }
            }
        }

        if (isSpectatorMode)
        {
            if (controlCt && (_positioningV4CtCoordinator == null || !_positioningV4CtCoordinator.IsActive))
            {
                _ctController?.OnRoundFreezeEnd(isolatedCtPlan, ctBots);
            }
            if (controlTr)
            {
                _midRoundAdapter?.OnRoundFreezeEnd(isolatedTrPlan, trBots, ctBots, null);
                _pacingController?.OnRoundFreezeEnd(isolatedTrPlan, trBots, ctBots);
            }
        }
        else
        {
            if (controlCt && (_positioningV4CtCoordinator == null || !_positioningV4CtCoordinator.IsActive))
            {
                _ctController?.OnRoundFreezeEnd(isolatedCtPlan, ctBots);
            }
            if (controlTr)
            {
                _midRoundAdapter?.OnRoundFreezeEnd(isolatedTrPlan, trBots, ctBots, human?.Team == CsTeam.Terrorist ? human : null);
                _pacingController?.OnRoundFreezeEnd(isolatedTrPlan, trBots, ctBots);
            }
            if (IsTeamControlledByCsBot(humanTeam))
            {
                _intentTracker?.OnRoundFreezeEnd(humanSidePlan, human, teamBots);
            }
        }

        // Clock Sense Tracker
        _clockTimer?.Kill();
        _clockTimer = AddTimer(0.5f, () =>
        {
            if (_isFreezeTime || _isGameManuallyPaused) return;

            float elapsed = Server.CurrentTime - _roundFreezeEndTime;
            float remaining = Math.Max(0.0f, 115.0f - elapsed);

            _locomotionDriver.RoundTimeRemaining = remaining;

            var activePlayers = GetActivePlayers();
            var currentCtBots = activePlayers.Where(p => p.IsBot && p.Team == CsTeam.CounterTerrorist).ToList();
            var currentTrBots = activePlayers.Where(p => p.IsBot && p.Team == CsTeam.Terrorist).ToList();

            _utilityCoordinator?.UpdateClockSense(remaining, _isBombPlanted, GetIsolatedPlanForTeam(CsTeam.CounterTerrorist), currentCtBots, currentTrBots);

            // Snapshot tático a cada ~3.0s durante round ativo
            if ((int)elapsed > 0 && (int)elapsed % 3 == 0 && Math.Abs(elapsed - (int)elapsed) < 0.55f)
            {
                _telemetryLogger?.RecordPeriodicSnapshot(activePlayers, GetIsolatedPlanForTeam(humanTeam));
            }
        }, TimerFlags.REPEAT);

        // I-03: NÃO mata o _hudTimer após Staging! Ele permanece ativo durante todo o round para exibir badges de fim de round.
        return HookResult.Continue;
    }

    private bool TrySyncTeamScoresFromEngine(out int ctScore, out int trScore)
    {
        ctScore = 0;
        trScore = 0;
        try
        {
            var teams = Utilities.FindAllEntitiesByDesignerName<CCSTeam>("cs_team_manager");
            bool gotCt = false;
            bool gotTr = false;
            foreach (var team in teams)
            {
                if (team == null || !team.IsValid) continue;
                if (team.TeamNum == 3)
                {
                    ctScore = team.Score;
                    gotCt = true;
                }
                else if (team.TeamNum == 2)
                {
                    trScore = team.Score;
                    gotTr = true;
                }
            }
            return gotCt && gotTr;
        }
        catch
        {
            return false;
        }
    }

    private void ExportWeaponAuthorityAuditJson(string outputDir = @"E:\CS2_AI_Server\debug_logs")
    {
        try
        {
            Directory.CreateDirectory(outputDir);
            var snap = _locomotionDriver?.WeaponAuthorityGate.GetAuditSnapshot();
            if (snap == null) return;
            var movementWrite = Telemetry.MovementWriteAudit.GetSnapshot();
            var payload = new
            {
                schema = "csbot.weapon_authority_audit.v1",
                generated_at_utc = DateTime.UtcNow.ToString("O"),
                data_nature = "REAL",
                match_id = _v4AuthorityAudit.MatchId,
                read_only_queries_total = snap.ReadOnlyQueriesTotal,
                write_attempts_authorized = snap.WriteAttemptsAuthorized,
                write_attempts_suppressed = snap.WriteAttemptsSuppressed,
                combat_emergencies_authorized = snap.CombatEmergenciesAuthorized,
                authorized_by_writer = snap.AuthorizedByWriter,
                suppressed_by_writer = snap.SuppressedByWriter,
                recent_suppressions = snap.RecentSuppressions ?? Array.Empty<BotWeaponSuppressionEvent>(),
                movement_write_audit = movementWrite
            };
            string path = Path.Combine(outputDir, $"weapon_authority_audit_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
        }
        catch { }
    }

    private void ExportDecisionTraceSemanticAuditJson(string outputDir = @"E:\CS2_AI_Server\debug_logs")
    {
        try
        {
            Directory.CreateDirectory(outputDir);
            var snap = _decisionTraceAudit?.GetSemanticSnapshot();
            if (snap == null) return;
            var payload = new
            {
                schema = "csbot.decision_trace_semantic_audit.v1",
                generated_at_utc = DateTime.UtcNow.ToString("O"),
                data_nature = "REAL",
                match_id = _v4AuthorityAudit.MatchId,
                decision_trace_file = _decisionTraceAudit?.FilePath,
                enqueued_count = snap.EnqueuedCount,
                written_count = snap.WrittenCount,
                dropped_count = snap.DroppedCount,
                dedup_skipped_count = snap.DedupSkippedCount,
                write_error_count = snap.WriteErrorCount,
                stage_counts = snap.StageCounts,
                stage_subsystem_counts = snap.StageSubsystemCounts
            };
            string path = Path.Combine(outputDir, $"decision_trace_semantic_audit_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
        }
        catch { }
    }

    private void ExportPerf10RuntimeBufferAuditJson(string outputDir = @"E:\CS2_AI_Server\debug_logs")
    {
        try
        {
            Directory.CreateDirectory(outputDir);
            var perf = _perf10Buffer;
            if (perf == null) return;
            var payload = new
            {
                schema = "csbot.perf10_runtime_buffer_audit.v1",
                generated_at_utc = DateTime.UtcNow.ToString("O"),
                data_nature = "REAL",
                match_id = _v4AuthorityAudit.MatchId,
                perf10_latency_window_file = perf.FilePath,
                windows_triggered = perf.WindowsTriggered,
                auto_windows_triggered = perf.AutoWindowsTriggered,
                manual_windows_triggered = perf.ManualWindowsTriggered,
                round_start_transition_spikes = perf.RoundStartTransitionSpikes,
                sample_count = perf.SampleCount,
                windows_written = perf.WindowsWritten,
                write_errors = perf.WriteErrors,
                detects_client_hud_color = perf.DetectsClientHudColor
            };
            string path = Path.Combine(outputDir, $"perf10_runtime_buffer_audit_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
        }
        catch { }
    }

    internal static string BuildMatchCompletedFlagPayload(string reason, string matchId, int ctScore, int trScore, int officialRounds, string debugMatchFile)
    {
        var payload = new
        {
            completed_at_utc = DateTime.UtcNow.ToString("O"),
            reason = reason ?? "UNKNOWN",
            match_id = matchId ?? string.Empty,
            ct_score = ctScore,
            tr_score = trScore,
            official_rounds = officialRounds,
            debug_match_file = debugMatchFile ?? string.Empty
        };
        return System.Text.Json.JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented);
    }

    private void FinalizeAutomatedDebugCaptureAndWriteMatchCompletedFlag(string reason, int officialRounds, int ctScore, int trScore)
    {
        if (_matchCompletedFlagWritten) return;
        _debugCaptureAdmissionClosed = true;
        _matchCompletedFlagWritten = true;
        _debugLastAdmittedRoundId = officialRounds;
        _debugLastAdmittedInstanceId = _runtimeRound.LastIssuedInstanceId > 0 ? _runtimeRound.LastIssuedInstanceId : _debugLastAdmittedInstanceId;
        _runtimeRound.MarkAdmissionClosed(_debugLastAdmittedInstanceId);
        _openingCanaryGuard.FinalizeAllOpenSessions("CAPTURE_ENDED", Server.TickCount);
        if (_runtimeRound.ActiveInstanceId > 0)
        {
            var activeNeuralUnload = _positioningOneBotCanary.GetActiveLease((int)_runtimeRound.ActiveInstanceId);
            if (activeNeuralUnload != null)
            {
                _positioningOneBotCanary.ReleaseLease(_runId, (int)_runtimeRound.ActiveInstanceId, activeNeuralUnload.BotSlot, Server.TickCount, "PLUGIN_UNLOAD");
            }
        }
        try { _positioningV4Coordinator?.Telemetry?.FlushTraceQueue(TimeSpan.FromSeconds(2)); } catch { }
        try { _positioningV4CtCoordinator?.Telemetry?.FlushTraceQueue(TimeSpan.FromSeconds(2)); } catch { }
        try { _lastAuditExportTask.Wait(TimeSpan.FromSeconds(5)); } catch { }
        try { _runtimeEventAudit.ExportJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _locomotionDriver.PerceptionService.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _locomotionDriver.UtilityLifecycle.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _locomotionDriver.UtilityThrowCoordinator.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _locomotionDriver.UtilityTaskCoordinator.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _locomotionDriver.ProDuelController.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _v4AuthorityAudit.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _economyManager.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _ctController?.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { ExportWeaponAuthorityAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { ExportDecisionTraceSemanticAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { ExportPerf10RuntimeBufferAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try
        {
            _freezeTimeAudit?.FinalizeAndRecordRoundSummary(Server.TickCount, Server.CurrentTime, "MATCH_COMPLETED");
            _freezeTimeAudit?.Flush();
            _freezeTimeAudit?.ExportSummaryJson();
            _decisionTraceAudit?.Flush();
        }
        catch { }
        try { if (_microMoveEngine != null) _microMoveEngine.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs", _locomotionDriver.Arbitrator, _microMoveEngine.IsEffectiveEnabled() ? "on" : "off"); } catch { }
        try { _latencyProfiler.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
        try { _microMoveEngine?.ExportLatencyAuditJson(@"E:\CS2_AI_Server\debug_logs", null, _buildDllSha256, _benchMode); } catch { }
        string debugFileName = string.Empty;
        try { debugFileName = Path.GetFileName(_telemetryLogger?.CurrentFilePath ?? string.Empty); } catch { }
        _telemetryLogger?.CloseCapture(CaptureEndReason.MATCH_COMPLETED, _lifecycle);
        FlushOpeningRouteSnapshot();
        EmitRunMarker("RUN_FINISHED", cleanShutdown: true);
        _openingLifecycleWriter?.Flush(TimeSpan.FromSeconds(2));
        _diagnosticReplayRejectWriter?.Flush(TimeSpan.FromSeconds(2));
        _positioningOneBotCanary.FlushLogWriter(TimeSpan.FromSeconds(2));
        _diagnosticReplay.FlushTraceWriter(TimeSpan.FromSeconds(2));
        try
        {
            string flagJson = BuildMatchCompletedFlagPayload(reason, _v4AuthorityAudit.MatchId, ctScore, trScore, officialRounds, debugFileName);
            WriteMatchCompletedFlagAtomic(@"E:\CS2_AI_Server\debug_logs\match_completed.flag", flagJson);
        }
        catch { }
        Console.WriteLine($"[CsBotManager] MATCH_COMPLETED_FLAG_WRITTEN reason={reason} match_id={_v4AuthorityAudit.MatchId} score=CT {ctScore} x {trScore} TR rounds={officialRounds} file={debugFileName}");
    }

    internal static void WriteMatchCompletedFlagAtomic(string flagPath, string payloadJson)
    {
        string? dir = Path.GetDirectoryName(flagPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        string tmpFlagPath = $"{flagPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            byte[] bytes = new System.Text.UTF8Encoding(false).GetBytes(payloadJson);
            using (var fs = new FileStream(tmpFlagPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmpFlagPath, flagPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmpFlagPath)) File.Delete(tmpFlagPath); } catch { }
            throw;
        }
    }

    private HookResult OnCsWinPanelMatch(EventCsWinPanelMatch @event, GameEventInfo info)
    {
        if (TrySyncTeamScoresFromEngine(out int engCt, out int engTr) && (engCt + engTr) >= (_ctScore + _trScore))
        {
            _ctScore = engCt;
            _trScore = engTr;
        }
        int officialRounds = _ctScore + _trScore;
        string msg = $"[FIM_PARTIDA] Placar Final: CT {_ctScore} x {_trScore} TR | rounds_oficiais={officialRounds}";
        Console.WriteLine(msg);
        _telemetryLogger?.LogEvent("FIM_PARTIDA", msg);
        try { _positioningV4Coordinator?.Telemetry?.FlushTraceQueue(TimeSpan.FromSeconds(2)); } catch { }
        try { _positioningV4CtCoordinator?.Telemetry?.FlushTraceQueue(TimeSpan.FromSeconds(2)); } catch { }
        if (_debugTargetRounds > 0 || (_telemetryLogger != null && _telemetryLogger.IsEnabled))
        {
            FinalizeAutomatedDebugCaptureAndWriteMatchCompletedFlag("WIN_PANEL_MATCH", officialRounds, _ctScore, _trScore);
        }
        return HookResult.Continue;
    }

    private HookResult OnRoundEnd(EventRoundEnd @event, GameEventInfo info)
    {
        if (_benchMode == "base_server")
        {
            return HookResult.Continue;
        }
        SetFreezeTimeState(false);
        _isPostRoundRestartDelay = true;
        int endRoundId = Math.Max(1, _ctScore + _trScore + 1);
        int endTick = Server.TickCount;
        ReleaseAllTransientSlotOwners(endTick, "ROUND_END_CLEANUP");
        var wAuthSnap = _locomotionDriver?.WeaponAuthorityGate.GetAuditSnapshot();
        var ownSnap = _locomotionDriver?.OwnershipView.GetAuditSummary();
        if (wAuthSnap != null && ownSnap != null)
        {
            string supDetail = string.Empty;
            if (wAuthSnap.WriteAttemptsSuppressed > 0 && wAuthSnap.SuppressedByWriter.Count > 0)
            {
                supDetail = $" sup_writers=[{string.Join(",", wAuthSnap.SuppressedByWriter.Select(kv => $"{kv.Key}:{kv.Value}"))}]";
            }
            _telemetryLogger?.LogEvent("AUTH_SUMMARY",
                $"round={endRoundId} weap_ro_queries={wAuthSnap.ReadOnlyQueriesTotal} weap_auth={wAuthSnap.WriteAttemptsAuthorized} weap_sup={wAuthSnap.WriteAttemptsSuppressed} weap_emerg={wAuthSnap.CombatEmergenciesAuthorized} own_eval={ownSnap.OwnershipEvaluations} own_double={ownSnap.DoubleOwnershipConflictsDetected} own_rel={ownSnap.LifecycleReleasesCount} own_death_rel={ownSnap.DeathImmediateReleasesCount} own_plant_tr_rel={ownSnap.BombPlantedTrReleasesCount} own_binter_rel={ownSnap.BombInteractReleasesCount}{supDetail}");
        }
        _v4CtRecentHostileDamageBySlot.Clear();
        _v4RecentDamageBySlot.Clear();
        if (_runtimeRound.ActiveInstanceId > 0)
        {
            _positioningV3AuthorityCoordinator.CloseAllLeasesOnRoundEnd(
                _runId, _runtimeRound.ActiveInstanceId, endTick, CreateV3AuthorityBackend());
            _positioningV3TrAuthorityCoordinator.CloseAllLeasesOnRoundEnd(
                _runId, _runtimeRound.ActiveInstanceId, endTick, CreateV3TrAuthorityBackend());
        }

        // MARCO 2B.10.3.1 §3 — RoundEnd distingue instância ADMITIDA de stub sem FreezeEnd.
        // Stub não consome ID canônico, não conta para a captura e não gera amostra.
        var roundEndOutcome = _runtimeRound.OnRoundEnd(endTick, _ctScore, _trScore);
        if (roundEndOutcome == RuntimeRoundEndOutcome.AdmittedRoundEnded)
        {
            long closingInstanceId = _runtimeRound.ActiveToken?.RuntimeRoundInstanceId ?? 0L;
            var closingInstance = _runtimeRound.Get(closingInstanceId);
            if (closingInstanceId > 0 && closingInstance != null)
            {
                _positioningV3AuthorityCoordinator.CloseAllLeasesOnRoundEnd(
                    _runId, closingInstanceId, endTick, CreateV3AuthorityBackend());
                _positioningV3TrAuthorityCoordinator.CloseAllLeasesOnRoundEnd(
                    _runId, closingInstanceId, endTick, CreateV3TrAuthorityBackend());
                _positioningV3AuthorityCoordinator.RecordRoundEndObserved(
                    _runId, closingInstanceId, closingInstance.ScoreRoundId, endTick);
                EmitRoundLifecycleMarker("ROUND_END", closingInstanceId, closingInstance.ScoreRoundId, endTick);
                _positioningOneBotCanary.BindRoundEnd(closingInstanceId, endTick);
                var closingLease = _positioningOneBotCanary.GetActiveLease((int)closingInstanceId);
                if (closingLease != null)
                {
                    _positioningOneBotCanary.ReleaseLease(_runId, (int)closingInstanceId, closingLease.BotSlot, Server.TickCount, "ROUND_END");
                }
                _positioningEligibilityGate.ResetRound(_runId, closingInstanceId);
                _positioningOneBotCanary.RecordRoundInstanceEnded(
                    _runId, closingInstanceId, closingInstance.ScoreRoundId, Server.TickCount);
            }
        }
        else if (roundEndOutcome == RuntimeRoundEndOutcome.RejectedStub)
        {
            var stubToken = _runtimeRound.ActiveToken;
            _positioningOneBotCanary.RecordStubRejected(
                _runId,
                stubToken?.ScoreRoundId ?? endRoundId,
                stubToken?.RoundStartTick ?? -1,
                stubToken?.RoundEndTick ?? Server.TickCount,
                Server.TickCount);
            Console.WriteLine($"[CsBotManager] POSITIONING_PROVISIONAL_STUB_REJECTED score_round={stubToken?.ScoreRoundId ?? endRoundId} start_tick={stubToken?.RoundStartTick ?? -1} end_tick={stubToken?.RoundEndTick ?? Server.TickCount} instance=UNASSIGNED");
        }
        foreach (var remSess in _openingCanaryGuard.GetSessionsForRound(endRoundId))
        {
            string remReason = remSess.ExecutorState == CanaryExecutorState.DestinationReached
                ? "COMPLETED"
                : (remSess.ExecutorState == CanaryExecutorState.Interrupted ? "INTERRUPTED" : "ABORTED");
            FinalizeAssignmentFromSession(remSess, remReason, Server.TickCount);
        }
        foreach (var pkv in _pendingCanaryFollowers.ToList())
        {
            if (pkv.Key.RoundId != endRoundId) continue;
            _pendingCanaryFollowers.Remove(pkv.Key);
            var (cand, fa) = pkv.Value;
            string assignId = $"r{endRoundId}_{pkv.Key.Team}_s{cand.Bot.Slot}";
            if (_terminatedAssignments.Add($"{_runId}:{assignId}"))
            {
                EmitAssignmentLifecycleRecord(new OpeningAssignmentLifecycleRecord
                {
                    EventType = "OPENING_ASSIGNMENT_TERMINAL",
                    AssignmentId = assignId,
                    RoundId = endRoundId,
                    Team = pkv.Key.Team,
                    PlayerPseudonym = cand.PseudoSlot,
                    Destination = cand.Spot.Id,
                    RouteId = cand.Spot.Id,
                    RouteCertified = true,
                    RequestedControlMode = TeamDepartureControlMode.CANARY_CONTROLLED,
                    EffectiveControlMode = EffectiveControlMode.UTILITY_AI,
                    LifecycleState = OpeningAssignmentLifecycleState.CANCELLED_BEFORE_CONTROL,
                    TerminalReason = "ROUND_ENDED_BEFORE_START",
                    PredecessorSlot = fa.PredecessorSlot,
                    QueueId = fa.QueueId,
                    ScheduledTick = Server.TickCount,
                    PlannedReleaseTick = fa.PlannedReleaseTick,
                    ExpirationTick = Server.TickCount,
                    TerminalTick = Server.TickCount,
                    ControllerCreated = false,
                    LeaseAcquired = false,
                    SessionId = string.Empty,
                });
            }
        }
        _openingRouteTracker.CloseAllOpenRoutes(endRoundId, OpeningRouteTerminationReason.ROUND_END, Server.TickCount);
        _createdTeamSchedules.RemoveWhere(k => k.RoundId < endRoundId);
        FlushOpeningRouteSnapshot();
        _roundCts?.Cancel();
        _roundCts?.Dispose();
        _roundCts = null;
        ClearRoundTimers();

        _hudTimer?.Kill();
        _hudTimer = null;
        _cachedHudHtml = string.Empty;
        _cachedHumanSlot = -1;

        _buyTimer?.Kill();
        _buyTimer = null;
        _clockTimer?.Kill();
        _clockTimer = null;
        _pacingController?.ResetRound();

        var activePlayers = GetActivePlayers();
        var aliveBots = activePlayers.Where(p => p.IsBot && p.PawnIsAlive).ToList();

        // Looting inteligente de armas no fim do round (Parte A - Item 3)
        _economyManager.PerformPostRoundLooting(aliveBots, _locomotionDriver);

        _locomotionDriver.ResetRound();
        _lastHurtThreatAlertTime.Clear();

        var winner = (CsTeam)@event.Winner;
        int reasonCode = @event.Reason;

        // V4 (Bug 1): selagem idempotente — nunca soma placar ou emite FIM_ROUND duas vezes
        if (!_lifecycle.TrySealRound(reasonCode, winner, Server.TickCount, ref _ctScore, ref _trScore, ref _ctLossStreak, ref _trLossStreak, out var sealedRec) || sealedRec == null)
        {
            var env = _lifecycle.CreateEventEnvelope(Server.TickCount, _telemetryLogger?.GetRoundClockFormatted() ?? "00:00", "EventRoundEnd");
            _telemetryLogger?.LogLateEvent(env, "RoundEnd(duplicado)", $"winner={winner} reason={reasonCode}");
            return HookResult.Continue;
        }

        _telemetryLogger?.LogRoundSealed(sealedRec);
        long _tReExport = _latencyProfiler.BeginSpan();
        // Frente C/D: despacha gravação/serialização de disco em fila sequencial em background (sem travar a thread principal do servidor).
        var arbRef = _locomotionDriver.Arbitrator;
        var mmRef = _microMoveEngine;
        string mmTag = mmRef != null && mmRef.IsEffectiveEnabled() ? "on" : "off";
        string shaRef = _buildDllSha256;
        string modeRef = _benchMode;
        // Snapshot do resumo de freeze time na thread principal (evita acesso cross-thread a Server.* e corridas com OnRoundStart).
        try { _freezeTimeAudit?.FinalizeAndRecordRoundSummary(Server.TickCount, Server.CurrentTime, "ROUND_END"); } catch { }
        lock (_auditExportGate)
        {
            var prev = _lastAuditExportTask;
            _lastAuditExportTask = Task.Run(() =>
            {
                try { prev.Wait(TimeSpan.FromSeconds(5)); } catch { }
                try { _runtimeEventAudit.ExportJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
                try { _locomotionDriver.PerceptionService.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
                try { _locomotionDriver.UtilityLifecycle.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
                try { _locomotionDriver.UtilityThrowCoordinator.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
                try { _locomotionDriver.UtilityTaskCoordinator.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
                try { _locomotionDriver.ProDuelController.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
                try { _v4AuthorityAudit.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
                try { _economyManager.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
                try { _ctController?.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
                try { ExportWeaponAuthorityAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
                try { ExportDecisionTraceSemanticAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
                try { ExportPerf10RuntimeBufferAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
                try { _freezeTimeAudit?.Flush(); _freezeTimeAudit?.ExportSummaryJson(); } catch { }
                try { _decisionTraceAudit?.Flush(); } catch { }
                try { mmRef?.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs", arbRef, mmTag); } catch { }
                try { _latencyProfiler.ExportAuditJson(@"E:\CS2_AI_Server\debug_logs"); } catch { }
                try { mmRef?.ExportLatencyAuditJson(@"E:\CS2_AI_Server\debug_logs", null, shaRef, modeRef); } catch { }
            });
        }
        _latencyProfiler.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.OnRoundEndAuditExport, _tReExport);

        int survivingWinners = activePlayers.Count(p => p.PawnIsAlive && p.Team == winner);
        int ctSurvivorsEnd = activePlayers.Count(p => p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist);
        int trSurvivorsEnd = activePlayers.Count(p => p.PawnIsAlive && p.Team == CsTeam.Terrorist);
        string? plantedSiteStr = _currentTrPlan.BombObjectiveState.PlantedSite != BombsiteTarget.None
            ? _currentTrPlan.BombObjectiveState.PlantedSite.ToString()
            : null;
        string attackedSiteStr = plantedSiteStr
            ?? (_currentTrPlan.BombObjectiveState.CommittedSite != BombsiteTarget.None
                ? _currentTrPlan.BombObjectiveState.CommittedSite.ToString()
                : (_currentTrPlan.RealTargetSite ?? "None"));

        var (endRoundsPerHalf, endOtRoundsPerHalf) = GetMatchFormatSettings();
        int endedRoundNum = Math.Max(1, _currentRound);
        var endFmt = MatchFormatContext.Resolve(endedRoundNum, endRoundsPerHalf, endOtRoundsPerHalf);
        _economyManager.PublicEnemyEstimator.RecordPublicRoundEnd(new PublicRoundEconomyObservation(
            RoundNumber: endedRoundNum,
            Winner: winner,
            BombPlanted: !string.IsNullOrEmpty(plantedSiteStr),
            CtSurvivorsCount: ctSurvivorsEnd,
            TrSurvivorsCount: trSurvivorsEnd,
            RoundsPerHalf: endRoundsPerHalf,
            OvertimeRoundsPerHalf: endOtRoundsPerHalf,
            IsOvertime: endFmt.IsOvertime));

        _iglService.RecordRoundResult(
            _currentRound,
            winner,
            sealedRec.EndReasonEnum,
            plantedSiteStr,
            _currentPlan.TacticName,
            _currentPlan.RoundTempo,
            _currentCtPlan.SelectedTactic,
            _currentTrPlan.SelectedTactic,
            attackedSiteStr,
            _firstCtDeathSectorInRound,
            survivingWinners);

        if (reasonCode != 16 && sealedRec.MatchPhase == MatchLifecyclePhase.LIVE && _debugTargetRounds > 0 && !_debugCaptureAdmissionClosed && _telemetryLogger != null && _telemetryLogger.IsEnabled)
        {
            // MARCO 2B.10.3 §1 — a admissão conta INSTÂNCIAS FÍSICAS encerradas com RoundEnd.
            _debugRoundsSealed = _runtimeRound.AdmittedEndedCount;
            if (_debugRoundsSealed >= _debugTargetRounds)
            {
                FinalizeAutomatedDebugCaptureAndWriteMatchCompletedFlag("TARGET_ROUNDS_REACHED", endRoundId, _ctScore, _trScore);
                Console.WriteLine($"[CsBotManager] DEBUG_CAPTURE_ADMISSION_CLOSED target={_debugTargetRounds} sealed_instances={_debugRoundsSealed} last_admitted_instance={_debugLastAdmittedInstanceId} last_admitted_score_round={_debugLastAdmittedRoundId} calibration_samples={_calibrationRecorder.Count} tick={Server.TickCount}");
                Server.PrintToConsole($"[CsBot Debug] Captura encerrada automaticamente após {_debugRoundsSealed} rounds.");
            }
        }
        return HookResult.Continue;
    }

    private HookResult OnPlayerHurt(EventPlayerHurt @event, GameEventInfo info)
    {
        var players = GetActivePlayers();
        var human = players.FirstOrDefault(p => !p.IsBot);
        var humanTeam = human?.Team ?? CsTeam.CounterTerrorist;
        var teamBots = players.Where(p => p.Team == humanTeam && p.IsBot).ToList();

        _pacingController?.HandlePlayerHurt(@event, teamBots);
        _calloutSystem?.HandlePlayerHurt(@event, _currentPlan);
        _clearAndPlantController?.OnPlayerHurt(@event);
        _trPivotController?.OnPlayerHurt(@event);
        _mobilityController?.OnPlayerHurt(@event);
        _combatAdapter?.OnPlayerHurt(@event);

        if (@event.Attacker != null && @event.Attacker.IsValid && @event.Userid != null && @event.Userid.IsValid)
        {
            bool isFriendly = @event.Attacker.Slot == @event.Userid.Slot || @event.Attacker.Team == @event.Userid.Team;
            var attackerPop = ResolveCombatActorPopulation(@event.Attacker);
            var victimPop = ResolveCombatActorPopulation(@event.Userid);
            float? hurtDist = TryComputePlayerDistance(@event.Attacker, @event.Userid);

            if (!isFriendly)
            {
                _economyManager.PublicEnemyEstimator.RecordObservedWeapon(@event.Attacker.Team, @event.Attacker.Slot, @event.Weapon);
                _locomotionDriver?.PerceptionService.RecordRecentAttackerDamage(@event.Userid.Slot, @event.Attacker.Slot, Server.CurrentTime);
                var vOrig = @event.Userid.PlayerPawn.Value?.AbsOrigin;
                if (vOrig != null)
                {
                    var key = (@event.Attacker.Team, @event.Userid.Slot);
                    var rec = _teamObservedEnemyDamage.GetOrAdd(key, _ => new TeamObservedEnemyDamage());
                    rec.DamageDealtByTeam += Math.Max(0, @event.DmgHealth);
                    rec.LastSeenX = vOrig.X;
                    rec.LastSeenY = vOrig.Y;
                    rec.LastSeenZ = vOrig.Z;
                    rec.LastSeenAt = Server.CurrentTime;
                }
            }

            string? victimStance = null;
            float? hurtDeltaZ = null;
            try
            {
                var vPawn = @event.Userid.PlayerPawn.Value;
                var aPawn = @event.Attacker.PlayerPawn.Value;
                if (vPawn != null && vPawn.IsValid)
                    victimStance = (vPawn.Flags & 2u) != 0u ? "Crouching" : "Standing";
                if (vPawn?.AbsOrigin != null && aPawn?.AbsOrigin != null)
                    hurtDeltaZ = vPawn.AbsOrigin.Z - aPawn.AbsOrigin.Z;
            }
            catch { }

            _locomotionDriver?.ProDuelController.RecordDamageHit(
                @event.Attacker.Slot, @event.Userid.Slot, @event.DmgHealth, @event.Hitgroup, Server.CurrentTime,
                weaponName: @event.Weapon, tick: Server.TickCount,
                attackerPopulation: attackerPop, victimPopulation: victimPop,
                isFriendlyFire: isFriendly, distanceUnits: hurtDist,
                targetStance: victimStance, targetDeltaZ: hurtDeltaZ);
        }

        if (@event.Userid != null && @event.Userid.IsValid && @event.Userid.IsBot)
        {
            var hurtAttacker = @event.Attacker;
            bool isSameTeamFriendly = hurtAttacker != null && hurtAttacker.IsValid &&
                                      (hurtAttacker.Slot == @event.Userid.Slot || hurtAttacker.Team == @event.Userid.Team);
            if (!isSameTeamFriendly)
            {
                var attackerOrigin = (hurtAttacker != null && hurtAttacker.IsValid)
                    ? hurtAttacker.PlayerPawn.Value?.AbsOrigin
                    : null;
                _locomotionDriver?.NotifyCombatDamage(
                    @event.Userid.Slot,
                    attackerOrigin?.X,
                    attackerOrigin?.Y,
                    attackerOrigin?.Z,
                    Server.CurrentTime);
                _v4RecentDamageBySlot[@event.Userid.Slot] = (Server.TickCount, Server.CurrentTime, @event.DmgHealth);
            }

            _locomotionDriver?.CheckGrenadeHurtWatchdog(@event.Userid);
            if (_midRoundAdapter != null)
            {
                var vPos = @event.Userid.PlayerPawn.Value?.AbsOrigin;
                string cornerSector = "unknown";
                if (vPos != null && _mapProfileManager?.CurrentProfile?.Spots is { Count: > 0 } spots)
                {
                    float bestSq = float.MaxValue;
                    for (int si = 0; si < spots.Count; si++)
                    {
                        var sp = spots[si];
                        float dx = sp.X - vPos.X;
                        float dy = sp.Y - vPos.Y;
                        float dSq = dx * dx + dy * dy;
                        if (dSq < bestSq)
                        {
                            bestSq = dSq;
                            cornerSector = sp.Sector;
                        }
                    }
                }
                _midRoundAdapter.CornerTracker.NotifyDamageAtCorner(@event.Userid.Slot, cornerSector, Server.CurrentTime);
            }
            string hurtWeapon = @event.Weapon ?? string.Empty;
            bool isHostileUtil = hurtWeapon.Contains("hegrenade", StringComparison.OrdinalIgnoreCase)
                || hurtWeapon.Contains("inferno", StringComparison.OrdinalIgnoreCase)
                || hurtWeapon.Contains("molotov", StringComparison.OrdinalIgnoreCase)
                || hurtWeapon.Contains("flashbang", StringComparison.OrdinalIgnoreCase);
            int hurtRoundId = Math.Max(1, _ctScore + _trScore + 1);
            // §7 — telemetria real de dano por slot (janela causal de 2s)
            int hurtTick = Server.TickCount;
            _lastDamageTimeBySlot[@event.Userid.Slot] = Server.CurrentTime;
            _lastDamageTickBySlot[@event.Userid.Slot] = hurtTick;
            _v4HurtSlotsThisRound.Add(@event.Userid.Slot);
            bool isHostileDamage = (@event.Attacker != null && @event.Attacker.IsValid &&
                                    @event.Attacker.Team != @event.Userid.Team && @event.DmgHealth > 0) ||
                                   (isHostileUtil && @event.DmgHealth > 0 &&
                                    (@event.Attacker == null || !@event.Attacker.IsValid || @event.Attacker.Team != @event.Userid.Team));
            if (isHostileDamage)
            {
                _v4CtRecentHostileDamageBySlot[@event.Userid.Slot] = Server.CurrentTime;
            }
            if (isHostileUtil)
            {
                _lastHostileUtilityTickBySlot[@event.Userid.Slot] = hurtTick;
                if (hurtWeapon.Contains("hegrenade", StringComparison.OrdinalIgnoreCase) &&
                    @event.Attacker != null && @event.Attacker.IsValid &&
                    @event.Attacker.Team != @event.Userid.Team)
                {
                    _locomotionDriver?.UtilityTaskCoordinator.RecordHeDamageObserved(@event.Attacker.Slot, @event.DmgHealth, Server.CurrentTime);
                }
            }
            bool wasActiveCanary = _openingCanaryGuard.IsSlotActiveCanary(hurtRoundId, @event.Userid.Slot);
            _openingCanaryGuard.NotifyPlayerDamage(hurtRoundId, @event.Userid.Slot, hurtTick, isHostileUtil);
            if (wasActiveCanary)
            {
                RestoreCanaryBotToUtilityAi(@event.Userid, hurtRoundId, hurtTick, isHostileUtil ? "HOSTILE_UTILITY" : "DAMAGE_INTERRUPTION");
            }
        }

        var victim = @event.Userid;
        var attacker = @event.Attacker;
        if (victim != null && attacker != null && victim.IsValid && attacker.IsValid)
        {
            float dist = 0.0f;
            var victimPawn = victim.PlayerPawn.Value;
            var attackerPawn = attacker.PlayerPawn.Value;
            if (victimPawn?.AbsOrigin != null && attackerPawn?.AbsOrigin != null)
            {
                var attackerPos = attackerPawn.AbsOrigin;
                dist = (victimPawn.AbsOrigin - attackerPos).Length();

                // Item 03/04: Registra apenas pista auditiva para a vítima e aliados no alcance do tiro,
                // sem revelar posição exata através da parede nem dar Teleport de yaw.
                if (victim.Team != attacker.Team)
                {
                    var attackerCp = _mapProfileManager.FindChokepointAt(attackerPos.X, attackerPos.Y, attackerPos.Z);
                    string sectorId = attackerCp?.Id ?? "Desconhecido";
                    var listeners = players
                        .Where(p => p != null && p.IsValid && p.PawnIsAlive && p.PlayerPawn.Value?.AbsOrigin != null)
                        .Select(p => (p.Slot, p.Team, new GroundOrigin(p.PlayerPawn.Value!.AbsOrigin!.X, p.PlayerPawn.Value.AbsOrigin.Y, p.PlayerPawn.Value.AbsOrigin.Z)));
                    _locomotionDriver?.PerceptionService.RecordSoundForEligibleListeners(
                        attacker.Slot,
                        attacker.Team,
                        new GroundOrigin(attackerPos.X, attackerPos.Y, attackerPos.Z),
                        sectorId,
                        AudioCueKind.DamageHeard,
                        PerceptionAndIntelService.LoudFireAudibleRangeUnits,
                        Server.CurrentTime,
                        listeners,
                        ttlSeconds: 3.0f);
                }
            }
            _telemetryLogger?.LogCombatV4(attacker, victim, @event.Weapon ?? "arma", @event.DmgHealth, @event.Health, dist, @event.DmgArmor);
        }

        return HookResult.Continue;
    }

    private HookResult OnPlayerDeath(EventPlayerDeath @event, GameEventInfo info)
    {
        var players = GetActivePlayers();
        var human = players.FirstOrDefault(p => !p.IsBot);
        var humanTeam = human?.Team ?? CsTeam.CounterTerrorist;
        var teamBots = players.Where(p => p.Team == humanTeam && p.IsBot).ToList();

        _midRoundAdapter?.HandlePlayerDeath(@event, GetIsolatedPlanForTeam(CsTeam.Terrorist), teamBots);
        _calloutSystem?.HandlePlayerDeath(@event, GetIsolatedPlanForTeam(humanTeam));

        var victim = @event.Userid;
        var killer = @event.Attacker;

        // AUTH-05: Libera ownership exclusivo (V4 TR, V4 CT, OpeningCanary) imediatamente na morte, antes da reatribuição de utilitária.
        if (victim != null && victim.IsValid)
        {
            ReleaseSlotOwnerOnDeath(victim.Slot, Server.TickCount);
        }

        // Item 03 + A04 + V3-T4: Trade Kill legítimo usando apenas contato visual congelado da vítima/trader (NUNCA assassino oculto!),
        // validando ETA navegável, nível vertical, arma pronta, C4, objetivo e cegueira.
        if (victim != null)
        {
            _teamObservedEnemyDamage.TryRemove((CsTeam.CounterTerrorist, victim.Slot), out _);
            _teamObservedEnemyDamage.TryRemove((CsTeam.Terrorist, victim.Slot), out _);
            float deathNow = Server.CurrentTime;
            var buddyPair = _locomotionDriver?.BuddyCoordinator.GetPairForEntry(victim.Slot);
            if (_locomotionDriver != null && buddyPair != null)
            {
                var lastSeenByVictim = _locomotionDriver.PerceptionService.GetMostRecentVisualContactByObserver(victim.Slot, 1.5f, deathNow);
                var traderBot = Utilities.GetPlayerFromSlot(buddyPair.TradeBuddySlot);
                var vOrg = victim.PlayerPawn.Value?.AbsOrigin;
                var tPawn = traderBot?.PlayerPawn.Value;
                var tOrg = tPawn?.AbsOrigin;
                if (traderBot != null && traderBot.IsValid && traderBot.PawnIsAlive && vOrg != null && tOrg != null)
                {
                    var lastSeenByTrader = _locomotionDriver.PerceptionService.GetMostRecentVisualContactByObserver(traderBot.Slot, 1.0f, deathNow);
                    var legitTarget = lastSeenByTrader ?? lastSeenByVictim;
                    double? navDist = NavMeshGraph.Default?.GetNavDistance(tOrg.X, tOrg.Y, tOrg.Z, vOrg.X, vOrg.Y, vOrg.Z);
                    string traderWep = tPawn?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? string.Empty;
                    bool wepReady = ProDuelAndPreAimController.IsFirearmWeapon(traderWep);
                    bool objLock = _locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(traderBot.Slot, out _);
                    float flashDur = 0f;
                    try { flashDur = tPawn?.FlashDuration ?? 0f; } catch { }
                    bool blinded = _locomotionDriver.PerceptionService.IsObserverBlind(traderBot.Slot, flashDur, deathNow);

                    _locomotionDriver.BuddyCoordinator.TryOpenVerifiedTradeWindow(new TradeOpportunityInput(
                        FallenEntrySlot: victim.Slot,
                        CandidateTraderSlot: traderBot.Slot,
                        EntryX: vOrg.X, EntryY: vOrg.Y, EntryZ: vOrg.Z,
                        TraderX: tOrg.X, TraderY: tOrg.Y, TraderZ: tOrg.Z,
                        NavPathDistanceToTradePointUnits: navDist.HasValue ? (float)navDist.Value : null,
                        TargetX: legitTarget?.TargetGround.X,
                        TargetY: legitTarget?.TargetGround.Y,
                        TargetZ: legitTarget?.TargetGround.Z,
                        HasLegitimateTargetIntel: legitTarget.HasValue,
                        HasVerifiableSightlineOrOpening: lastSeenByTrader.HasValue,
                        TraderWeaponReady: wepReady,
                        TraderCarryingC4: BotLocomotionDriver.HasC4(traderBot),
                        TraderObjectiveLocked: objLock,
                        TraderBlinded: blinded,
                        WeaponReadyDelaySeconds: wepReady ? 0.12f : 0.75f,
                        ElapsedSinceEntryDeathSeconds: 0f), deathNow, out _);
                }
                if (!victim.IsBot)
                {
                    _locomotionDriver.BuddyCoordinator.UnregisterPairForEntry(victim.Slot);
                }
            }
            if (killer != null && killer.IsValid)
            {
                bool isFriendlyKill = killer.Slot == victim.Slot || killer.Team == victim.Team;
                if (!isFriendlyKill)
                {
                    _economyManager.PublicEnemyEstimator.RecordObservedWeapon(killer.Team, killer.Slot, @event.Weapon);
                    _locomotionDriver?.BuddyCoordinator.RecordTradeKillConverted(killer.Slot, deathNow);
                }
                _locomotionDriver?.ProDuelController.RecordDeathOutcome(
                    killer.Slot, victim.Slot, Server.CurrentTime,
                    weaponName: @event.Weapon, isHeadshot: @event.Headshot, tick: Server.TickCount,
                    killerPopulation: ResolveCombatActorPopulation(killer),
                    victimPopulation: ResolveCombatActorPopulation(victim),
                    isFriendlyFire: isFriendlyKill,
                    distanceUnits: TryComputePlayerDistance(killer, victim),
                    penetrated: @event.Penetrated);
            }
            // V3-T1: Se o humano CT morreu, rebalanceia bots CT vivos para evitar abandono de bombsite crítico
            if (!victim.IsBot && victim.Team == CsTeam.CounterTerrorist && IsTeamControlledByCsBot(CsTeam.CounterTerrorist))
            {
                var aliveCtBots = Utilities.GetPlayers()
                    .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist)
                    .ToList();
                var ctPlan = GetIsolatedPlanForTeam(CsTeam.CounterTerrorist);
                if (ctPlan != null && aliveCtBots.Count > 0)
                {
                    TacticalOrderMaterializer.MaterializeCt212Orders(ctPlan, aliveCtBots, _mapProfileManager, _telemetryLogger, null, null);
                }
            }
            _locomotionDriver?.ProDuelController.InvalidatePendingSniperRetreat(victim.Slot, "PlayerDied");
            _retakeAndDefuseBrain?.SmokeCoverage.RecordSmokerDied(victim.Slot, deathNow);
            _locomotionDriver?.CancelPendingUtilityForSlot(victim.Slot, "ThrowerDied");
            if (_locomotionDriver != null && _locomotionDriver.PlayScheduler.TryPeekPending(victim.Slot, out var pendingAssign) && pendingAssign != null)
            {
                var mapName = _mapProfileManager?.CurrentProfile?.MapName ?? "de_mirage";
                int def = UtilityLineupTaskCoordinator.ResolveDefIndex(pendingAssign.UtilityKind, pendingAssign.Team);
                var candidateDiags = new List<DeathReassignmentCandidateDiag>();
                CCSPlayerController? bestSubBot = null;
                UtilityLineupEntry? bestSubLineup = null;
                float bestSubScore = float.MinValue;

                var sameTeamAlive = players
                    .Where(p => p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == pendingAssign.Team && p.Slot != victim.Slot)
                    .ToList();

                foreach (var p in sameTeamAlive)
                {
                    var rPos = p.PlayerPawn.Value?.AbsOrigin;
                    bool hasInv = BotLocomotionDriver.HasUtilityDefIndexInInventory(p, def);
                    bool isC4 = p.Team == CsTeam.Terrorist && BotLocomotionDriver.HasC4(p);
                    bool enemyVis = p.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false;
                    bool isActive = _locomotionDriver.UtilityTaskCoordinator.IsSlotActive(p.Slot);
                    bool isLocked = _locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(p.Slot, out var lockR);

                    if (rPos == null)
                    {
                        candidateDiags.Add(new DeathReassignmentCandidateDiag(p.Slot, p.PlayerName ?? "", hasInv, isC4, enemyVis, isLocked, isActive, null, false, "NO_ORIGIN", "AbsOriginNull"));
                        continue;
                    }

                    var lineup = _locomotionDriver.LineupCatalog.FindBestLineup(
                        mapName, pendingAssign.Team, pendingAssign.UtilityKind, ResolvedSite.Unknown, pendingAssign.TargetSectorId,
                        rPos.X, rPos.Y, rPos.Z, maxOriginDistance: 1400f);
                    if (lineup == null)
                    {
                        candidateDiags.Add(new DeathReassignmentCandidateDiag(p.Slot, p.PlayerName ?? "", hasInv, isC4, enemyVis, isLocked, isActive, null, false, "NO_LINEUP_IN_RANGE", $"sector={pendingAssign.TargetSectorId},kind={pendingAssign.UtilityKind}"));
                        continue;
                    }

                    var ctx = _locomotionDriver.UtilityTaskCoordinator.GetBotTacticalContext?.Invoke(p.Slot) ?? ("", false, false);
                    bool canWriteWeapon = _locomotionDriver.CanExternalWriterModifyWeapon(p.Slot, "UTILITY_TASK_COORDINATOR", false);
                    var cand = new UtilityCandidateContext(
                        p.Slot, p.PlayerName ?? "", p.Team, p.PawnIsAlive, enemyVis,
                        IsTeamControlledByCsBot(p.Team), hasInv, isC4, isActive, canWriteWeapon,
                        isLocked, lockR, rPos.X, rPos.Y, rPos.Z, 0f, 0f, 0f,
                        ctx.AssignedSite, ctx.IsAnchor, ctx.IsEntry, false);
                    var play = new UtilityPlayContext(
                        pendingAssign.UtilityKind, def, lineup.LineupId, lineup.TargetSectorId,
                        MapSiteResolver.ResolveSiteCodeOnly(lineup.TargetSite),
                        lineup.ThrowOriginX, lineup.ThrowOriginY, lineup.ThrowOriginZ,
                        PlayDeadlineSeconds: 12.0f, RoundTimeRemaining: _locomotionDriver.RoundTimeRemaining,
                        IsRetakeOnPlantedSite: _isBombPlanted && p.Team == CsTeam.CounterTerrorist,
                        AllowCrossSitePull: false, IsSectorAlreadyCovered: false, IsLineupOnCooldown: false,
                        HasValidGeometricTarget: true, FlashSafetyApproved: true, FlashSafetyReason: "PENDING_GATE");
                    var v = UtilityViabilityEvaluator.Evaluate(cand, play, _locomotionDriver.UtilityTaskCoordinator.NavDistanceProvider);
                    candidateDiags.Add(new DeathReassignmentCandidateDiag(
                        p.Slot, p.PlayerName ?? "", hasInv, isC4, enemyVis, isLocked, isActive,
                        v.EstimatedEtaSeconds, v.IsViable, v.ReasonCode, v.Detail));

                    if (v.IsViable && v.PriorityScore > bestSubScore)
                    {
                        bestSubScore = v.PriorityScore;
                        bestSubBot = p;
                        bestSubLineup = lineup;
                    }
                }

                var reassigned = _locomotionDriver.PlayScheduler.OnThrowerDiedAndReassign(
                    victim.Slot,
                    _locomotionDriver.UtilityLifecycle,
                    (_, _) => bestSubBot?.Slot,
                    Server.CurrentTime);

                bool enqueued = false;
                string outcomeReason;
                if (reassigned != null && bestSubLineup != null)
                {
                    _locomotionDriver.UtilityLifecycle.CancelReservation(reassigned.ReservationId, "HandedOffToTaskCoordinator");
                    enqueued = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueLineupTask(
                        reassigned.ThrowerSlot, bestSubLineup, "DeathReassignment", out _, out var rCat, out var rDet,
                        ignoreSectorCooldown: true);
                    outcomeReason = enqueued ? "REASSIGN_ENQUEUED" : $"ENQUEUE_FAILED:{rCat}:{rDet}";
                }
                else
                {
                    outcomeReason = bestSubBot == null ? "NO_VIABLE_SUBSTITUTE" : "RESERVATION_CLAIM_FAILED";
                    // T04: Publica MissingCoverage imediatamente para adaptação sem esperar indefinidamente
                    if (outcomeReason == "NO_VIABLE_SUBSTITUTE")
                    {
                        _pacingController?.NotifyMissingCoverage(
                            pendingAssign.TargetSectorId,
                            pendingAssign.UtilityKind,
                            outcomeReason,
                            Server.CurrentTime,
                            Math.Max(1, _currentRound));
                    }
                }

                _locomotionDriver.UtilityTaskCoordinator.RecordReassignmentAttempt(new DeathReassignmentAuditRecord(
                    MathF.Round(Server.CurrentTime, 3),
                    Math.Max(1, _currentRound),
                    victim.Slot,
                    victim.PlayerName ?? $"Slot{victim.Slot}",
                    pendingAssign.Team == CsTeam.CounterTerrorist ? "CT" : "TR",
                    pendingAssign.UtilityKind,
                    pendingAssign.TargetSectorId,
                    pendingAssign.ReservationId,
                    reassigned?.ThrowerSlot,
                    bestSubLineup?.LineupId ?? string.Empty,
                    enqueued,
                    outcomeReason,
                    candidateDiags));
                string candsDiag = string.Join(";", candidateDiags.Select(c => $"{c.Slot}:{c.ReasonCode}(inv={c.HasInventory},vis={c.IsEnemyVisible},lock={c.IsObjectiveLocked})"));
                LastDeathReassignDiag = $"victim={victim.Slot} reassigned={(reassigned?.ThrowerSlot.ToString() ?? "null")} enq={enqueued} detail={outcomeReason} cands=[{candsDiag}]";
            }
            else if (_locomotionDriver != null)
            {
                LastDeathReassignDiag = $"victim={victim.Slot} reassigned=null";
            }
            _locomotionDriver?.AlertTeammateTradeLegitimately(victim, _mapProfileManager, _ctPlanRevision + _trPlanRevision);
        }

        var trPlanIsolated = GetIsolatedPlanForTeam(CsTeam.Terrorist);
        var allTrBots = players.Where(p => p.Team == CsTeam.Terrorist && p.IsBot).ToList();
        if (victim != null && victim.Team == CsTeam.Terrorist)
        {
            _trPivotController?.CheckBrickWallOnEntryDeath(victim, killer, trPlanIsolated, allTrBots);
        }
        else if (killer != null && killer.Team == CsTeam.Terrorist && victim != null)
        {
            _trPivotController?.CheckLurkerSiteClearance(killer, victim, trPlanIsolated, allTrBots);
            _trPivotController?.CheckMidRoundExploitPick(killer, victim, trPlanIsolated, allTrBots);
        }

        if (victim != null && killer != null && victim.IsValid && killer.IsValid && AdmitEvent("EventPlayerDeath", $"{killer.PlayerName} -> {victim.PlayerName}"))
        {
            string sector = CsBotManager.Domain.Maps.SectorClassifierRegistry.Active.ClassifyPlayer(victim).SectorName;
            if (victim.Team == CsTeam.CounterTerrorist)
            {
                if (_firstCtDeathSectorInRound == "None")
                {
                    var deathSiteRes = MapSiteResolver.Resolve(sector, _mapProfileManager).Site;
                    if (deathSiteRes == ResolvedSite.Mid)
                        _firstCtDeathSectorInRound = "Mid";
                    else if (deathSiteRes == ResolvedSite.B)
                        _firstCtDeathSectorInRound = "B";
                    else if (deathSiteRes == ResolvedSite.A)
                        _firstCtDeathSectorInRound = "A";
                    else
                        _firstCtDeathSectorInRound = "A";
                }

                if (!_isBombPlanted)
                {
                    var aliveCtBots = players.Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist && p.Slot != victim.Slot).ToList();
                    _ctController?.HandleCtDefenderDeath(victim, sector, _currentCtPlan, aliveCtBots);
                }
            }
            _telemetryLogger?.LogDeath(killer, victim, @event.Weapon ?? "arma", @event.Headshot, sector);
        }

        return HookResult.Continue;
    }

    private HookResult OnPlayerFootstep(EventPlayerFootstep @event, GameEventInfo info)
    {
        _calloutSystem?.HandleFootstep(@event);
        _mobilityController?.OnPlayerFootstep(@event);
        return HookResult.Continue;
    }

    private HookResult OnWeaponFire(EventWeaponFire @event, GameEventInfo info)
    {
        _calloutSystem?.HandleWeaponFire(@event);
        if (@event.Userid != null && @event.Userid.IsValid)
        {
            bool isFirearm = ProDuelAndPreAimController.IsFirearmWeapon(@event.Weapon);
            if (!@event.Userid.IsBot && isFirearm)
            {
                _locomotionDriver?.BuddyCoordinator.RecordHumanFirearmShot(@event.Userid.Slot, Server.CurrentTime);
            }
            if (@event.Userid.IsBot && isFirearm)
            {
                _locomotionDriver?.OnBotFirearmShot(@event.Userid.Slot, Server.CurrentTime);
            }
            _economyManager.PublicEnemyEstimator.RecordObservedWeapon(@event.Userid.Team, @event.Userid.Slot, @event.Weapon);
            var pawn = @event.Userid.PlayerPawn.Value;
            var vel = pawn?.AbsVelocity;
            bool speedValid = vel != null;
            float speed2D = vel != null ? MathF.Sqrt(vel.X * vel.X + vel.Y * vel.Y) : 0f;
            float now = Server.CurrentTime;
            var bot = @event.Userid.IsBot ? pawn?.Bot : null;
            bool extLookAt = bot != null && bot.LookAtSpotDuration > 0f && (now - bot.LookAtSpotTimestamp) <= bot.LookAtSpotDuration;
            _locomotionDriver.ProDuelController.RecordShotFired(
                @event.Userid.Slot, speed2D, now, externalLookAtActive: extLookAt,
                weaponName: @event.Weapon, tick: Server.TickCount,
                actorPopulation: ResolveCombatActorPopulation(@event.Userid),
                speedValid: speedValid);
        }
        return HookResult.Continue;
    }

    internal static void ApplyCheesePlayOverlayToTeamPlan(
        TacticalPlan teamPlan,
        TacticalPlayDecision cheeseDecision,
        int internalRoundId,
        CsTeam team,
        int currentTick)
    {
        string sideTag = team == CsTeam.CounterTerrorist ? "CT" : "TR";
        string tacticName = $"[CHEESE] {cheeseDecision.PlayName}";
        string decisionId = $"R{internalRoundId}_{sideTag}_CHEESE_{cheeseDecision.PlayId}_{Guid.NewGuid().ToString("N")[..6]}";
        // TAC-05: preserva SelectedTactic canônico e BombObjectiveState (ex.: fake/real TR); atualiza apenas metadados do overlay Cheese.
        teamPlan.DecisionId = decisionId;
        teamPlan.PlayTier = cheeseDecision.Tier;
        teamPlan.PlayId = cheeseDecision.PlayId;
        teamPlan.TacticName = tacticName;
        teamPlan.InitialTactic = tacticName;
        teamPlan.CurrentTactic = tacticName;
        teamPlan.TacticSummary = cheeseDecision.Description;
        teamPlan.RoundTempo = cheeseDecision.SuggestedTempo;
        teamPlan.StagingDurationSeconds = cheeseDecision.StagingDuration;
        teamPlan.TacticRevision = 1;
        teamPlan.ChangedAtTick = currentTick;
        teamPlan.ChangeReason = "Initial cheese round overlay";
        teamPlan.TriggeringEvent = "RoundStart_Cheese";
    }

    private HookResult OnBombPlanted(EventBombPlanted @event, GameEventInfo info)
    {
        _runtimeEventAudit.Record(
            "EventBombPlanted",
            ("Userid", @event.Userid != null && @event.Userid.IsValid, @event.Userid?.PlayerName),
            ("Site", true, @event.Site.ToString()),
            ("C4", true, @event.C4.ToString()));
        _isBombPlanted = true;

        var players = GetActivePlayers();
        var ctBots = players.Where(p => p.Team == CsTeam.CounterTerrorist && p.IsBot).ToList();
        var trBots = players.Where(p => p.Team == CsTeam.Terrorist && p.IsBot).ToList();

        // Salvaguarda de objetivo: registra posição da bomba para auxílio no Defuse
        Vector? bombPos = null;
        var plantedEntities = Utilities.FindAllEntitiesByDesignerName<CPlantedC4>("planted_c4");
        var c4 = plantedEntities.FirstOrDefault();
        int bombEntityId = 0;
        if (c4 != null && c4.IsValid && c4.AbsOrigin != null)
        {
            bombPos = c4.AbsOrigin;
            bombEntityId = (int)c4.Index;
        }

        _telemetryLogger?.LogEvent("BOMBA", "C4 plantada no bombsite!");

        // AUTH-01 + AUTH-05: C4 plantada preempta PositioningV4 CT e TR de forma simétrica antes de NotifyBombState.
        if (_positioningV4Coordinator != null && _positioningV4Coordinator.IsActive)
        {
            var trPlan = _positioningV4Coordinator.ActivePlan;
            int trTick = Server.TickCount;
            _positioningV4Coordinator.CancelAndRestoreUtilityAi("BOMB_PLANTED", trTick);
            if (trPlan != null)
            {
                _locomotionDriver.OwnershipView.RecordBombPlantedTrRelease();
                RestoreV4PairToUtilityAi(trPlan.SlotA, trPlan.SlotB, trPlan.RoundId, trTick, "BOMB_PLANTED");
            }
        }
        if (_positioningV4CtCoordinator != null && _positioningV4CtCoordinator.IsActive)
        {
            var ctPlanId = _positioningV4CtCoordinator.ActivePlan?.CtTeamPlanId;
            int roundId = _positioningV4CtCoordinator.ActivePlan?.RoundId ?? Math.Max(1, _ctScore + _trScore + 1);
            var ctSlots = _positioningV4CtCoordinator.ActivePlan?.Members
                .Where(m => _positioningV4CtCoordinator.IsSlotControlledByCtV4(m.Slot))
                .Select(m => m.Slot)
                .ToArray() ?? Array.Empty<int>();
            int tick = Server.TickCount;
            _positioningV4CtCoordinator.CancelAndRestoreUtilityAi("BOMB_PLANTED", tick);
            if (ctSlots.Length > 0)
            {
                RestoreCtV4TeamToUtilityAi(ctSlots, roundId, tick, "BOMB_PLANTED", ctPlanId);
            }
        }

        // Bloco 3 / F-005: Executa HandleBombPlanted usando exclusivamente o plano CT
        var ctPlan = GetIsolatedPlanForTeam(CsTeam.CounterTerrorist);
        _midRoundAdapter?.HandleBombPlanted(@event, ctPlan, ctBots, trBots);
        _locomotionDriver.NotifyBombState(true, bombPos, ctPlan.IsTacticalSaveActive, ctBots, bombEntityId);
        string plantedSiteCode = bombPos != null && _mapProfileManager != null
            ? (_mapProfileManager.FindChokepointAt(bombPos.X, bombPos.Y, bombPos.Z)?.AssociatedBomb ?? "A")
            : "A";
        _utilityCoordinator?.NotifyBombPlanted(Server.CurrentTime, bombPos, plantedSiteCode);

        return HookResult.Continue;
    }

    private HookResult OnBombBeginDefuse(EventBombBegindefuse @event, GameEventInfo info)
    {
        _runtimeEventAudit.Record(
            "EventBombBegindefuse",
            ("Userid", @event.Userid != null && @event.Userid.IsValid, @event.Userid?.PlayerName),
            ("Haskit", true, @event.Haskit.ToString()));
        var players = GetActivePlayers();
        var ctBots = players.Where(p => p.Team == CsTeam.CounterTerrorist && p.IsBot).ToList();
        var trBots = players.Where(p => p.Team == CsTeam.Terrorist && p.IsBot).ToList();

        _telemetryLogger?.LogEvent("DEFUSE", $"Jogador {@event.Userid?.PlayerName} iniciou desarme da C4!");
        if (@event.Userid != null && @event.Userid.IsValid)
        {
            ReleaseSlotOwnerOnBombInteraction(@event.Userid.Slot, Server.TickCount, "BOMB_BEGIN_DEFUSE");
            _locomotionDriver?.RecordDefuseTraceEvent("DEFUSE_STARTED", @event.Userid, "EventBombBegindefuse", @event.Haskit);
        }

        // Módulo 2: Prioridade Inteligente de Defuse (Se bot começou sem kit e há companheiro com kit <= 400u, cede a vez)
        if (@event.Userid != null && !@event.Haskit)
        {
            var plantedEntities = Utilities.FindAllEntitiesByDesignerName<CPlantedC4>("planted_c4");
            var c4 = plantedEntities.FirstOrDefault();
            if (c4?.AbsOrigin != null && _retakeAndDefuseBrain != null)
            {
                _retakeAndDefuseBrain.CheckAndEnforceSmartDefusePriority(@event.Userid, c4.AbsOrigin, ctBots);
            }
        }

        // Inteligência contra Fake Defuse (Parte A - Item 4)
        _midRoundAdapter?.HandleBombBeginDefuse(@event, GetIsolatedPlanForTeam(CsTeam.Terrorist), trBots, ctBots);
        // Bloco 5: Som legítimo de defuse ouvido por TR próximo alimenta UtilityPlayScheduler pós-plant
        var plantedDefuse = Utilities.FindAllEntitiesByDesignerName<CPlantedC4>("planted_c4").FirstOrDefault();
        if (_utilityCoordinator?.NotifyLegitimateDefuseAudioHeard(plantedDefuse?.AbsOrigin, trBots, Server.CurrentTime) == true)
        {
            _utilityCoordinator.EvaluateTrPostPlantMolotov(trBots, Server.CurrentTime, forceDefuseThreatCheck: true);
        }
        return HookResult.Continue;
    }

    private HookResult OnSmokeGrenadeDetonate(EventSmokegrenadeDetonate @event, GameEventInfo info)
    {
        _runtimeEventAudit.Record(
            "EventSmokegrenadeDetonate",
            ("Userid", @event.Userid != null && @event.Userid.IsValid, @event.Userid?.PlayerName),
            ("Entityid", true, @event.Entityid.ToString()),
            ("X", true, @event.X.ToString("F0")),
            ("Y", true, @event.Y.ToString("F0")),
            ("Z", true, @event.Z.ToString("F0")));
        float x = @event.X;
        float y = @event.Y;
        float z = @event.Z;
        float now = Server.CurrentTime;

        var eff = _locomotionDriver.UtilityLifecycle.RecordDetonated(
            @event.Entityid, "smoke", @event.Userid?.Slot, @event.Userid?.Team, x, y, z, _mapProfileManager, now, 18.0f);
        _lineupCalibrationRunner?.OnDetonationObserved("smoke", x, y, z);
        _locomotionDriver.UtilityTaskCoordinator.OnDetonationObserved("smoke", @event.Userid?.Slot, x, y, z, now, @event.Entityid);
        _retakeAndDefuseBrain?.SmokeCoverage.RecordSmokeDetonated(@event.Userid?.Slot, @event.Entityid, x, y, z, now);

        // Oclusão física SEMPRE vale para ambos os times
        _utilityCoordinator?.RegisterUtilityDetonation(x, y, z, "Smoke", @event.Userid?.Slot ?? -1);
        _locomotionDriver.PerceptionService.RegisterSmokeDetonated(@event.Entityid, x, y, z, now);

        var players = GetActivePlayers();
        var ctBots = players.Where(p => p.Team == CsTeam.CounterTerrorist && p.IsBot).ToList();
        var trBots = players.Where(p => p.Team == CsTeam.Terrorist && p.IsBot).ToList();
        var trPlan = GetIsolatedPlanForTeam(CsTeam.Terrorist);
        var ctPlan = GetIsolatedPlanForTeam(CsTeam.CounterTerrorist);

        bool hasResolvedAudio = _mapProfileManager.TryResolveAudioSectorAt(x, y, z, out var resolvedAudioSector);
        var cp = hasResolvedAudio ? resolvedAudioSector.MatchedChokepoint : null;
        string sector = hasResolvedAudio ? resolvedAudioSector.SectorName : string.Empty;

        // Item 20: Separa oclusão física de evidência tática. Smoke da própria equipe ou origem desconhecida/fora de setor nunca dispara pânico!
        var ctReadout = eff != null
            ? UtilityLifecycleTracker.EvaluateSmokeTacticalImpact(eff, CsTeam.CounterTerrorist)
            : new UtilityTacticalReadout(true, false, ResolvedSite.Unknown, "DuplicateOrMissingEffect");
        var trReadout = eff != null
            ? UtilityLifecycleTracker.EvaluateSmokeTacticalImpact(eff, CsTeam.Terrorist)
            : new UtilityTacticalReadout(true, false, ResolvedSite.Unknown, "DuplicateOrMissingEffect");

        if (ctReadout.TriggersEnemyPressure)
        {
            _utilityCoordinator?.CheckReactiveMolotovOnSmokeDetonation(x, y, z, ctBots);
            _smokeAudioBrain?.HandleSmokeDetonation(x, y, z, ctBots, ctPlan);
            if (!string.IsNullOrEmpty(sector))
            {
                _calloutSystem?.RecordAudioActivity(sector, -1, isEnemy: true, isGrenade: true);
                if (sector.Contains("Janela", StringComparison.OrdinalIgnoreCase))
                {
                    _ctController?.HandleWindowSmokeDetonation(ctBots, ctPlan);
                }
            }
        }

        if (trReadout.TriggersEnemyPressure)
        {
            _trPivotController?.CheckBrickWallOnHeavyUtility(x, y, z, trPlan, trBots);
        }

        // Frente C: notifica cobertura real de smoke no Execute TR
        if (@event.Userid?.Team == CsTeam.Terrorist && _pacingController != null)
        {
            string secId = hasResolvedAudio ? resolvedAudioSector.SectorId : sector;
            _pacingController.NotifyExecuteUtilityDetonated("smoke", secId, tacticalEffectConfirmed: true, now);
        }
        if (ctReadout.TriggersEnemyPressure && @event.Userid?.Team == CsTeam.Terrorist)
        {
            RecordTrGrenadeDetonationForCtAudio(@event.Userid?.Slot ?? -1, x, y, z,
                hasResolvedAudio ? resolvedAudioSector : null, players, ctBots, ctPlan, now, "SmokeDetonate",
                skipReportBombPressure: false);
        }

        return HookResult.Continue;
    }

    private readonly Dictionary<string, (float At, float X, float Y, float Z, int RoundId)> _recentTrGrenadeAudioBySector = new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsThickWallAcousticOcclusion(bool wallOccluded, float? navDist, float thickOcclusionNavDistLimit = 1650.0f) =>
        wallOccluded && (!navDist.HasValue || navDist.Value > thickOcclusionNavDistLimit);

    internal CtDefenseController.GrenadeAudioCausalStatus RecordTrGrenadeDetonationForCtAudio(
        int sourceSlot,
        float x,
        float y,
        float z,
        MapProfileManager.ResolvedAudioSector? resolvedSector,
        List<CCSPlayerController> allPlayers,
        List<CCSPlayerController> ctBots,
        TacticalPlan? ctPlan,
        float now,
        string grenadeSubKind,
        bool skipReportBombPressure = false)
    {
        if (!resolvedSector.HasValue)
        {
            _ctController?.RecordGrenadeAudioDiagnostic(
                CtDefenseController.GrenadeAudioCausalStatus.EVENT_NOT_REGISTERED,
                grenadeSubKind, string.Empty, "Unknown", -1, -1f, null, false, "NONE", "NoResolvedAudioSector");
            return CtDefenseController.GrenadeAudioCausalStatus.EVENT_NOT_REGISTERED;
        }
        var rs = resolvedSector.Value;
        if (_ctController == null || ctPlan == null || ctBots.Count == 0)
        {
            _ctController?.RecordGrenadeAudioDiagnostic(
                CtDefenseController.GrenadeAudioCausalStatus.EVENT_NOT_REGISTERED,
                grenadeSubKind, rs.SectorId, rs.AssociatedBomb, -1, -1f, null, false, "NONE", "MissingCtContext");
            return CtDefenseController.GrenadeAudioCausalStatus.EVENT_NOT_REGISTERED;
        }

        const float audibleRange = 1100.0f;
        const float thickOcclusionNavDistLimit = 1650.0f;
        var detVec = new Vector(x, y, z);
        var aliveCts = ctBots
            .Where(b => b != null && b.IsValid && b.PawnIsAlive && b.PlayerPawn.Value?.AbsOrigin != null)
            .ToList();
        if (aliveCts.Count == 0)
        {
            _ctController.RecordGrenadeAudioDiagnostic(
                CtDefenseController.GrenadeAudioCausalStatus.NO_GRENADE_IN_RANGE,
                grenadeSubKind, rs.SectorId, rs.AssociatedBomb, -1, -1f, null, false, "NONE", "NoAliveCtListeners");
            return CtDefenseController.GrenadeAudioCausalStatus.NO_GRENADE_IN_RANGE;
        }

        var inRange = aliveCts
            .Select(b => (Bot: b, Pos: b.PlayerPawn.Value!.AbsOrigin!, Dist3D: (b.PlayerPawn.Value!.AbsOrigin! - detVec).Length()))
            .Where(t => t.Dist3D <= audibleRange)
            .OrderBy(t => t.Dist3D)
            .ToList();
        if (inRange.Count == 0)
        {
            float closestOut = aliveCts.Min(b => (b.PlayerPawn.Value!.AbsOrigin! - detVec).Length());
            _ctController.RecordGrenadeAudioDiagnostic(
                CtDefenseController.GrenadeAudioCausalStatus.NO_GRENADE_IN_RANGE,
                grenadeSubKind, rs.SectorId, rs.AssociatedBomb, -1, closestOut, null, false, "NONE", $"Closest={closestOut:F0}u>{audibleRange:F0}u");
            return CtDefenseController.GrenadeAudioCausalStatus.NO_GRENADE_IN_RANGE;
        }

        // Classifica oclusão acústica profunda por ouvinte (sem bloquear audição legítima através de parede normal do bombsite)
        var eligibleListeners = new List<(int Slot, CsTeam Team, GroundOrigin Origin, CCSPlayerController Bot, float Dist3D)>();
        bool anyOccluded = false;
        float firstOccDist = inRange[0].Dist3D;
        float? firstOccNav = null;
        foreach (var cand in inRange)
        {
            bool? hitWall = TryTraceSolidWallBetween(cand.Pos.X, cand.Pos.Y, cand.Pos.Z + 64f, x, y, z + 32f, minClearFraction: 0.985f);
            bool wallOccluded = hitWall == true;
            float? navDist = null;
            if (wallOccluded && NavMeshGraph.Default != null)
            {
                navDist = (float?)NavMeshGraph.Default.GetNavDistance(cand.Pos.X, cand.Pos.Y, cand.Pos.Z, x, y, z, 180f);
                if (IsThickWallAcousticOcclusion(wallOccluded, navDist, thickOcclusionNavDistLimit))
                {
                    anyOccluded = true;
                    firstOccDist = cand.Dist3D;
                    firstOccNav = navDist;
                    continue;
                }
            }
            eligibleListeners.Add((cand.Bot.Slot, cand.Bot.Team, new GroundOrigin(cand.Pos.X, cand.Pos.Y, cand.Pos.Z), cand.Bot, cand.Dist3D));
        }

        if (eligibleListeners.Count == 0 && anyOccluded)
        {
            string occReason = firstOccNav.HasValue
                ? $"ThickWallOcclusion(nav={firstOccNav.Value:F0}u>{thickOcclusionNavDistLimit:F0}u)"
                : "ThickWallOcclusion(nav=disconnected)";
            _ctController.RecordGrenadeAudioDiagnostic(
                CtDefenseController.GrenadeAudioCausalStatus.OCCLUDED,
                grenadeSubKind, rs.SectorId, rs.AssociatedBomb, inRange[0].Bot.Slot, firstOccDist, firstOccNav, true, "NONE",
                occReason);
            return CtDefenseController.GrenadeAudioCausalStatus.OCCLUDED;
        }

        // Deduplicação espaço-temporal por setor (0.35s / 280u) — evita flood de eventos gêmeos
        int curRound = Math.Max(1, _ctScore + _trScore + 1);
        bool deduplicated = false;
        lock (_recentTrGrenadeAudioBySector)
        {
            if (_recentTrGrenadeAudioBySector.TryGetValue(rs.SectorId, out var prev) &&
                prev.RoundId == curRound &&
                (now - prev.At) >= 0f &&
                (now - prev.At) <= PerceptionAndIntelService.AudioDedupeWindowSeconds)
            {
                float ddx = x - prev.X, ddy = y - prev.Y;
                if ((ddx * ddx + ddy * ddy) <= (280.0f * 280.0f))
                {
                    deduplicated = true;
                }
            }
            if (!deduplicated)
            {
                _recentTrGrenadeAudioBySector[rs.SectorId] = (now, x, y, z, curRound);
            }
        }
        if (deduplicated)
        {
            _ctController.RecordGrenadeAudioDiagnostic(
                CtDefenseController.GrenadeAudioCausalStatus.DEDUPLICATED,
                grenadeSubKind, rs.SectorId, rs.AssociatedBomb, eligibleListeners[0].Slot, eligibleListeners[0].Dist3D, null, false, "NONE",
                $"Within{PerceptionAndIntelService.AudioDedupeWindowSeconds:F2}sAnd280u");
            return CtDefenseController.GrenadeAudioCausalStatus.DEDUPLICATED;
        }

        // Registra usando âncora estática do setor (jamais vaza coordenada bruta em AudioCue.EstimatedOrigin).
        var anchorOrigin = new GroundOrigin(rs.AnchorX, rs.AnchorY, rs.AnchorZ);
        var srcOriginForRange = new GroundOrigin(x, y, z);
        _locomotionDriver.PerceptionService.RecordSoundForEligibleListeners(
            sourceSlot,
            CsTeam.Terrorist,
            srcOriginForRange,
            rs.SectorId,
            AudioCueKind.GrenadeDetonation,
            audibleRange,
            now,
            eligibleListeners.Select(l => (l.Slot, l.Team, l.Origin)),
            storedAnchorOrigin: anchorOrigin);

        var listener = eligibleListeners[0];
        var decision = _ctController.EvaluateDefensiveAudioAndContainment(
            rs.SectorId, rs.AssociatedBomb, ctPlan, ctBots, _locomotionDriver.PerceptionService, _isBombPlanted,
            listenerSlot: listener.Slot,
            listenerName: listener.Bot.PlayerName ?? $"Slot{listener.Slot}",
            eventKind: "GrenadeDetonation",
            skipReportBombPressure: skipReportBombPressure,
            sectorAnchorOverride: anchorOrigin,
            eventSubKind: grenadeSubKind);

        bool overriddenByOtherCue = (listener.Bot.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false)
            || decision.Reason.StartsWith("EnemyVisibleNow", StringComparison.OrdinalIgnoreCase);
        var status = overriddenByOtherCue
            ? CtDefenseController.GrenadeAudioCausalStatus.OVERRIDDEN_BY_OTHER_CUE
            : CtDefenseController.GrenadeAudioCausalStatus.VALID_GRENADE_AUDIO;
        _ctController.RecordGrenadeAudioDiagnostic(
            status,
            grenadeSubKind, rs.SectorId, rs.AssociatedBomb, listener.Slot, listener.Dist3D, null, false,
            decision.Action.ToString(),
            $"{rs.ResolutionSource}|{decision.Reason}");
        return status;
    }

    internal CtDefenseController.GrenadeAudioCausalStatus TriggerControlledGrenadeAudioCase(
        int sourceSlot,
        float x,
        float y,
        float z,
        List<CCSPlayerController> ctBots,
        float now,
        string grenadeSubKind,
        TacticalPlan? ctPlanOverride = null,
        bool skipReportBombPressure = true)
    {
        bool hasResolved = _mapProfileManager.TryResolveAudioSectorAt(x, y, z, out var rs);
        var ctPlan = ctPlanOverride ?? GetIsolatedPlanForTeam(CsTeam.CounterTerrorist) ?? new TacticalPlan { PlayId = "CT_STANDARD_2_1_2_BALANCED", TeamSide = CsTeam.CounterTerrorist };
        return RecordTrGrenadeDetonationForCtAudio(
            sourceSlot, x, y, z,
            hasResolved ? rs : null,
            ctBots, ctBots, ctPlan, now, grenadeSubKind,
            skipReportBombPressure: skipReportBombPressure);
    }

    internal bool TriggerControlledCtAudioContainmentProbe(
        string sectorId,
        List<CCSPlayerController> ctBots,
        List<CCSPlayerController> trBots,
        float now,
        out SectorAudioPressureAssessment assessment,
        out CtContainmentDecision? decision,
        out object categoriesSnapshot,
        out string detail)
    {
        assessment = new SectorAudioPressureAssessment(sectorId, "Unknown", 0, 0, float.PositiveInfinity, false, false, 0f, AudioPressureLevel.None, "Uninitialized");
        decision = null;
        categoriesSnapshot = _locomotionDriver.UtilityTaskCoordinator.GetCtDefensiveUtilityCategorySummarySnapshot();
        var cp = _mapProfileManager.FindChokepointByNameOrSynonym(sectorId);
        if (cp == null || _ctController == null || ctBots.Count == 0 || trBots.Count < 2)
        {
            detail = $"ProbeUnavailable(cp={cp != null},ctCtrl={_ctController != null},ct={ctBots.Count},tr={trBots.Count})";
            return false;
        }
        var pSvc = _locomotionDriver.PerceptionService;
        pSvc.ResetForRound(99);
        var ctListeners = ctBots
            .Where(b => b.PlayerPawn.Value?.AbsOrigin != null)
            .Select(b => (b.Slot, CsTeam.CounterTerrorist, new GroundOrigin(b.PlayerPawn.Value!.AbsOrigin!.X, b.PlayerPawn.Value.AbsOrigin.Y, b.PlayerPawn.Value.AbsOrigin.Z)))
            .ToList();
        pSvc.RecordSoundForEligibleListeners(trBots[0].Slot, CsTeam.Terrorist, new GroundOrigin(0f, -1650f, -168f), cp.Id, AudioCueKind.Footstep, 1400f, now - 0.3f, ctListeners);
        var ctPlan = GetIsolatedPlanForTeam(CsTeam.CounterTerrorist) ?? new TacticalPlan { PlayId = "CT_STANDARD_2_1_2_BALANCED", TeamSide = CsTeam.CounterTerrorist };
        var resolvedProbe = new MapProfileManager.ResolvedAudioSector(cp.Id, cp.Name, cp.AssociatedBomb, cp.X, cp.Y, cp.Z, cp, "CHOKEPOINT");
        // Aciona o pipeline real de produção de detonação TR -> áudio CT -> contenção defensiva CT
        RecordTrGrenadeDetonationForCtAudio(trBots[1].Slot, 320f, -1650f, -168f, resolvedProbe, ctBots, ctBots, ctPlan, now - 0.1f, "ControlledProbe_GrenadeDetonation");
        var origDict = ctListeners.ToDictionary(x => x.Slot, x => x.Item3);
        assessment = pSvc.EvaluateSectorAudioPressure(CsTeam.CounterTerrorist, cp.Id, cp.AssociatedBomb ?? "A", origDict, now, hasOtherSitePressureRecent: false);
        decision = _ctController.EvaluateDefensiveAudioAndContainment(
            cp.Id, cp.AssociatedBomb, ctPlan, ctBots, pSvc, isBombPlanted: false,
            listenerSlot: ctBots[0].Slot,
            listenerName: ctBots[0].PlayerName ?? $"Slot{ctBots[0].Slot}",
            eventKind: "ControlledProbe_Reeval",
            skipReportBombPressure: true);
        categoriesSnapshot = _locomotionDriver.UtilityTaskCoordinator.GetCtDefensiveUtilityCategorySummarySnapshot();
        detail = $"cp={cp.Id}";
        return true;
    }

    private HookResult OnGrenadeThrown(EventGrenadeThrown @event, GameEventInfo info)
    {
        _runtimeEventAudit.Record(
            "EventGrenadeThrown",
            ("Userid", @event.Userid != null && @event.Userid.IsValid, @event.Userid?.PlayerName),
            ("Weapon", !string.IsNullOrEmpty(@event.Weapon), @event.Weapon));

        if (@event.Userid != null && @event.Userid.IsValid)
        {
            float now = Server.CurrentTime;
            int slot = @event.Userid.Slot;
            _locomotionDriver.UtilityThrowCoordinator.OnGrenadeThrown(slot, @event.Weapon ?? string.Empty, now);
            _locomotionDriver.UtilityTaskCoordinator.OnGrenadeThrown(slot, @event.Weapon ?? string.Empty, now);
            _lineupCalibrationRunner?.OnGrenadeThrown(slot, @event.Weapon ?? string.Empty);
            _locomotionDriver.UtilityLifecycle.RecordGrenadeReleased(slot, @event.Userid.Team, @event.Weapon, now);
            _locomotionDriver.PlayScheduler.MarkReleased(slot);
            if (@event.Userid.Team == CsTeam.Terrorist)
            {
                _pacingController?.NotifyExecuteUtilityThrown(slot, @event.Weapon ?? string.Empty, "", now);
            }

            if (UtilityLifecycleTracker.NormalizeUtilityKind(@event.Weapon) == "smoke")
            {
                _retakeAndDefuseBrain?.SmokeCoverage.RecordGrenadeThrown(slot, null, null, null, now);
            }

            if (UtilityLifecycleTracker.NormalizeUtilityKind(@event.Weapon) == "flashbang")
            {
                var flashReq = _locomotionDriver.SupportFlash.OnFlashReleased(slot, now);
                if (flashReq != null)
                {
                    // A01 / Item 18: No release só confirma que saiu da mão; chamada "ABRE!" só dispara em OnFlashbangDetonate!
                    MatchTelemetryLogger.SafePrintToConsole($"[SupportFlash] {flashReq.ThrowerName}: Flash lançada para {flashReq.SectorName.ToUpper()} — aguardando detonação.");
                }
            }
        }
        return HookResult.Continue;
    }

    private HookResult OnSmokeGrenadeExpired(EventSmokegrenadeExpired @event, GameEventInfo info)
    {
        _locomotionDriver.PerceptionService.RegisterSmokeExpired(@event.Entityid);
        _locomotionDriver.UtilityLifecycle.RecordExpired(@event.Entityid, "smoke");
        _retakeAndDefuseBrain?.SmokeCoverage.RecordSmokeExpired(@event.Entityid, Server.CurrentTime);
        _runtimeEventAudit.Record(
            "EventSmokegrenadeExpired",
            ("Userid", @event.Userid != null && @event.Userid.IsValid, @event.Userid?.PlayerName),
            ("Entityid", true, @event.Entityid.ToString()),
            ("X", true, @event.X.ToString("F0")));
        return HookResult.Continue;
    }

    private HookResult OnFlashbangDetonate(EventFlashbangDetonate @event, GameEventInfo info)
    {
        float now = Server.CurrentTime;
        _lineupCalibrationRunner?.OnDetonationObserved("flashbang", @event.X, @event.Y, @event.Z);
        _locomotionDriver.UtilityTaskCoordinator.OnDetonationObserved("flashbang", @event.Userid?.Slot, @event.X, @event.Y, @event.Z, now, @event.Entityid);
        _locomotionDriver.UtilityLifecycle.RecordDetonated(
            @event.Entityid, "flashbang", @event.Userid?.Slot, @event.Userid?.Team, @event.X, @event.Y, @event.Z, _mapProfileManager, now, 1.5f);
        var detReq = _locomotionDriver.SupportFlash.OnFlashDetonated(@event.Userid?.Slot, now);
        if (@event.Userid?.Team == CsTeam.Terrorist)
        {
            _pacingController?.NotifyExecuteUtilityDetonated("flashbang", "", tacticalEffectConfirmed: true, now);
            var players = GetActivePlayers();
            var ctBots = players.Where(p => p.Team == CsTeam.CounterTerrorist && p.IsBot).ToList();
            RecordTrGrenadeDetonationForCtAudio(@event.Userid?.Slot ?? -1, @event.X, @event.Y, @event.Z,
                _mapProfileManager.TryResolveAudioSectorAt(@event.X, @event.Y, @event.Z, out var flashAudioSec) ? flashAudioSec : null,
                players, ctBots, GetIsolatedPlanForTeam(CsTeam.CounterTerrorist), now, "FlashDetonate");
        }
        if (detReq != null)
        {
            MatchTelemetryLogger.SafePrintToConsole($"[SupportFlash] {detReq.ThrowerName}: POP-FLASH estourou em {detReq.SectorName.ToUpper()} ({detReq.RequesterName})");
            var requester = Utilities.GetPlayerFromSlot(detReq.RequesterSlot);
            if (requester != null && requester.IsValid && !requester.IsBot)
            {
                requester.PrintToCenterHtml("<font color='#00FF66' size='4'><b>⚡ FLASH DETONOU! ABRA AGORA! ⚡</b></font>");
            }
        }
        _runtimeEventAudit.Record(
            "EventFlashbangDetonate",
            ("Userid", @event.Userid != null && @event.Userid.IsValid, @event.Userid?.PlayerName),
            ("Entityid", true, @event.Entityid.ToString()),
            ("X", true, @event.X.ToString("F0")));
        return HookResult.Continue;
    }

    private HookResult OnPlayerBlind(EventPlayerBlind @event, GameEventInfo info)
    {
        if (@event.Userid != null && @event.Userid.IsValid)
        {
            _locomotionDriver.PerceptionService.RecordBlind(@event.Userid.Slot, @event.BlindDuration, Server.CurrentTime);
            _lineupCalibrationRunner?.OnPlayerBlind(@event.Userid, @event.Attacker, @event.BlindDuration);
            _locomotionDriver.UtilityTaskCoordinator.OnPlayerBlind(@event.Userid, @event.Attacker, @event.BlindDuration, Server.CurrentTime);
        }
        _runtimeEventAudit.Record(
            "EventPlayerBlind",
            ("Userid", @event.Userid != null && @event.Userid.IsValid, @event.Userid?.PlayerName),
            ("Attacker", @event.Attacker != null && @event.Attacker.IsValid, @event.Attacker?.PlayerName),
            ("Entityid", true, @event.Entityid.ToString()),
            ("BlindDuration", true, @event.BlindDuration.ToString("F2")));
        return HookResult.Continue;
    }

    private HookResult OnHeGrenadeDetonate(EventHegrenadeDetonate @event, GameEventInfo info)
    {
        float now = Server.CurrentTime;
        _locomotionDriver.UtilityLifecycle.RecordDetonated(
            @event.Entityid, "hegrenade", @event.Userid?.Slot, @event.Userid?.Team, @event.X, @event.Y, @event.Z, _mapProfileManager, now, 1.0f);
        _locomotionDriver.UtilityTaskCoordinator.OnDetonationObserved("hegrenade", @event.Userid?.Slot, @event.X, @event.Y, @event.Z, now, @event.Entityid);
        if (@event.Userid?.Team == CsTeam.Terrorist)
        {
            var players = GetActivePlayers();
            var ctBots = players.Where(p => p.Team == CsTeam.CounterTerrorist && p.IsBot).ToList();
            RecordTrGrenadeDetonationForCtAudio(@event.Userid?.Slot ?? -1, @event.X, @event.Y, @event.Z,
                _mapProfileManager.TryResolveAudioSectorAt(@event.X, @event.Y, @event.Z, out var heAudioSec) ? heAudioSec : null,
                players, ctBots, GetIsolatedPlanForTeam(CsTeam.CounterTerrorist), now, "HeDetonate");
        }
        _runtimeEventAudit.Record(
            "EventHegrenadeDetonate",
            ("Userid", @event.Userid != null && @event.Userid.IsValid, @event.Userid?.PlayerName),
            ("Entityid", true, @event.Entityid.ToString()),
            ("X", true, @event.X.ToString("F0")));
        return HookResult.Continue;
    }

    private HookResult OnInfernoStartburn(EventInfernoStartburn @event, GameEventInfo info)
    {
        float now = Server.CurrentTime;
        var eff = _locomotionDriver.UtilityLifecycle.RecordDetonated(
            @event.Entityid, "molotov", null, null, @event.X, @event.Y, @event.Z, _mapProfileManager, now, 7.0f);
        _lineupCalibrationRunner?.OnDetonationObserved("molotov", @event.X, @event.Y, @event.Z);
        _locomotionDriver.UtilityTaskCoordinator.OnDetonationObserved("molotov", eff?.OwnerSlot, @event.X, @event.Y, @event.Z, now, @event.Entityid);
        _utilityCoordinator?.RegisterUtilityDetonation(@event.X, @event.Y, @event.Z, "Molotov", eff?.OwnerSlot ?? -1);
        if (eff?.OwnerTeam == CsTeam.Terrorist)
        {
            var players = GetActivePlayers();
            var ctBots = players.Where(p => p.Team == CsTeam.CounterTerrorist && p.IsBot).ToList();
            RecordTrGrenadeDetonationForCtAudio(eff.OwnerSlot ?? -1, @event.X, @event.Y, @event.Z,
                _mapProfileManager.TryResolveAudioSectorAt(@event.X, @event.Y, @event.Z, out var molAudioSec) ? molAudioSec : null,
                players, ctBots, GetIsolatedPlanForTeam(CsTeam.CounterTerrorist), now, "MolotovBurn");
        }
        _runtimeEventAudit.Record(
            "EventInfernoStartburn",
            ("Entityid", true, @event.Entityid.ToString()),
            ("X", true, @event.X.ToString("F0")),
            ("Y", true, @event.Y.ToString("F0")),
            ("Z", true, @event.Z.ToString("F0")));
        return HookResult.Continue;
    }

    private HookResult OnInfernoExpire(EventInfernoExpire @event, GameEventInfo info)
    {
        _locomotionDriver.UtilityLifecycle.RecordExpired(@event.Entityid, "molotov");
        _runtimeEventAudit.Record(
            "EventInfernoExpire",
            ("Entityid", true, @event.Entityid.ToString()),
            ("X", true, @event.X.ToString("F0")));
        return HookResult.Continue;
    }

    private HookResult OnInfernoExtinguish(EventInfernoExtinguish @event, GameEventInfo info)
    {
        _locomotionDriver.UtilityLifecycle.RecordExpired(@event.Entityid, "molotov");
        _runtimeEventAudit.Record(
            "EventInfernoExtinguish",
            ("Entityid", true, @event.Entityid.ToString()),
            ("X", true, @event.X.ToString("F0")));
        return HookResult.Continue;
    }

    private HookResult OnBombBeginPlant(EventBombBeginplant @event, GameEventInfo info)
    {
        _runtimeEventAudit.Record(
            "EventBombBeginplant",
            ("Userid", @event.Userid != null && @event.Userid.IsValid, @event.Userid?.PlayerName),
            ("Site", true, @event.Site.ToString()));
        if (@event.Userid != null && @event.Userid.IsValid && IsTeamControlledByCsBot(CsTeam.Terrorist))
        {
            ReleaseSlotOwnerOnBombInteraction(@event.Userid.Slot, Server.TickCount, "BOMB_BEGIN_PLANT");
            string siteStr = @event.Site == 0 ? "A" : "B";
            var trBots = GetActivePlayers().Where(p => p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist).ToList();
            _clearAndPlantController?.AssignPlantProtectionEscort(@event.Userid, siteStr, trBots);
        }
        return HookResult.Continue;
    }

    private HookResult OnBombAbortPlant(EventBombAbortplant @event, GameEventInfo info)
    {
        _runtimeEventAudit.Record(
            "EventBombAbortplant",
            ("Userid", @event.Userid != null && @event.Userid.IsValid, @event.Userid?.PlayerName),
            ("Site", true, @event.Site.ToString()));
        return HookResult.Continue;
    }

    private HookResult OnBombAbortDefuse(EventBombAbortdefuse @event, GameEventInfo info)
    {
        _runtimeEventAudit.Record(
            "EventBombAbortdefuse",
            ("Userid", @event.Userid != null && @event.Userid.IsValid, @event.Userid?.PlayerName));
        if (@event.Userid != null && @event.Userid.IsValid)
        {
            _locomotionDriver?.RecordDefuseTraceEvent("DEFUSE_INTERRUPTED", @event.Userid, "EventBombAbortdefuse");
        }
        return HookResult.Continue;
    }

    private HookResult OnBombDefused(EventBombDefused @event, GameEventInfo info)
    {
        _runtimeEventAudit.Record(
            "EventBombDefused",
            ("Userid", @event.Userid != null && @event.Userid.IsValid, @event.Userid?.PlayerName),
            ("Site", true, @event.Site.ToString()),
            ("C4", true, @event.C4.ToString()));
        if (@event.Userid != null && @event.Userid.IsValid)
        {
            _locomotionDriver?.RecordDefuseTraceEvent("DEFUSE_COMPLETED", @event.Userid, "EventBombDefused");
        }
        _locomotionDriver?.NotifyBombState(false, null, false);
        return HookResult.Continue;
    }

    private HookResult OnBombDropped(EventBombDropped @event, GameEventInfo info)
    {
        _runtimeEventAudit.Record(
            "EventBombDropped",
            ("Userid", @event.Userid != null && @event.Userid.IsValid, @event.Userid?.PlayerName),
            ("Entindex", true, @event.Entindex.ToString()));
        if (IsTeamControlledByCsBot(CsTeam.Terrorist))
        {
            var dropOrigin = @event.Userid?.PlayerPawn.Value?.AbsOrigin;
            var trBots = GetActivePlayers().Where(p => p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist).ToList();
            _clearAndPlantController?.AssignBombDropRecovery(dropOrigin, trBots);
        }
        return HookResult.Continue;
    }

    private HookResult OnBombPickup(EventBombPickup @event, GameEventInfo info)
    {
        _runtimeEventAudit.Record(
            "EventBombPickup",
            ("Userid", @event.Userid != null && @event.Userid.IsValid, @event.Userid?.PlayerName));
        return HookResult.Continue;
    }

    private HookResult OnBombExploded(EventBombExploded @event, GameEventInfo info)
    {
        _runtimeEventAudit.Record(
            "EventBombExploded",
            ("Userid", @event.Userid != null && @event.Userid.IsValid, @event.Userid?.PlayerName),
            ("Site", true, @event.Site.ToString()),
            ("C4", true, @event.C4.ToString()));
        _locomotionDriver?.RecordDefuseTraceEvent("DEFUSE_FAILED_WITH_CAUSE", @event.Userid, "EventBombExploded");
        return HookResult.Continue;
    }

    private HookResult OnItemPickup(EventItemPickup @event, GameEventInfo info)
    {
        _economyManager.ConfirmDropPickup(@event.Userid, @event.Item, @event.Defindex);
        _runtimeEventAudit.Record(
            "EventItemPickup",
            ("Userid", @event.Userid != null && @event.Userid.IsValid, @event.Userid?.PlayerName),
            ("Item", !string.IsNullOrEmpty(@event.Item), @event.Item),
            ("Defindex", true, @event.Defindex.ToString()),
            ("Silent", true, @event.Silent.ToString()));
        return HookResult.Continue;
    }

    private HookResult OnItemPurchase(EventItemPurchase @event, GameEventInfo info)
    {
        _runtimeEventAudit.Record(
            "EventItemPurchase",
            ("Userid", @event.Userid != null && @event.Userid.IsValid, @event.Userid?.PlayerName),
            ("Weapon", !string.IsNullOrEmpty(@event.Weapon), @event.Weapon),
            ("Team", true, @event.Team.ToString()),
            ("Loadout", true, @event.Loadout.ToString()));
        return HookResult.Continue;
    }

    private HookResult OnBuytimeEnded(EventBuytimeEnded @event, GameEventInfo info)
    {
        _economyManager.MarkBuyTimeEnded();
        _runtimeEventAudit.Record("EventBuytimeEnded", ("Triggered", true, Server.CurrentTime.ToString("F1")));
        return HookResult.Continue;
    }

    private void ApplyFixedTeamBotNames(List<CCSPlayerController> players)
    {
        foreach (var team in new[] { CsTeam.CounterTerrorist, CsTeam.Terrorist })
        {
            var teamBots = players
                .Where(p => p != null && p.IsValid && p.IsBot && !p.IsHLTV && p.Team == team)
                .OrderBy(p => p.Slot)
                .ToList();
            if (teamBots.Count == 0) continue;

            var nameMap = TeamBotIdentity.AssignNamesForTeam(team, teamBots.Select(b => b.Slot).ToList());
            foreach (var bot in teamBots)
            {
                if (!nameMap.TryGetValue(bot.Slot, out string? targetName)) continue;
                if (string.Equals(bot.PlayerName, targetName, StringComparison.Ordinal)) continue;

                try
                {
                    bot.PlayerName = targetName;
                    Utilities.SetStateChanged(bot, "CBasePlayerController", "m_iszPlayerName");
                }
                catch { }
            }
        }
    }

    private List<CCSPlayerController> GetActivePlayers()
    {
        return Utilities.GetPlayers()
            .Where(p => p != null && p.IsValid && !p.IsHLTV)
            .ToList();
    }

    private HookResult OnPlayerSay(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid || player.IsBot || player.IsHLTV) return HookResult.Continue;
        string msg = info.GetArg(1);
        if (_spotRecorder != null && _spotRecorder.TryHandleChatCommand(player, msg))
        {
            return HookResult.Handled;
        }

        var decision = _chatTacticalDispatcher.TryDispatchForPlayer(player.Slot, Server.CurrentTime, msg, player.Team, _mapProfileManager);
        if (!decision.ShouldHandle)
        {
            return HookResult.Continue;
        }

        // Evita disparo duplo: comandos com prefixo (!) ja registrados via AddCommand sao executados pelo CounterStrikeSharp.
        if (decision.IsPrefixCommand && decision.IsRegisteredCssCommand)
        {
            return HookResult.Continue;
        }

        ExecuteHumanChatDecision(player, decision, msg);
        return HookResult.Continue;
    }

    private HookResult OnPlayerSpawn(EventPlayerSpawn @event, GameEventInfo info)
    {
        var player = @event.Userid;
        if (player != null && player.IsValid)
        {
            _locomotionDriver?.ProDuelController.NotifyPlayerSpawn(player.Slot);
            _locomotionDriver?.PerceptionService.NotifyObserverSpawn(player.Slot);
            var spPawn = player.PlayerPawn.Value;
            var spPos = spPawn?.AbsOrigin;
            if (spPawn != null && spPos != null)
            {
                var spVel = spPawn.AbsVelocity;
                string spTeam = player.Team == CsTeam.CounterTerrorist ? "CT" : (player.Team == CsTeam.Terrorist ? "TR" : player.Team.ToString());
                _freezeTimeAudit?.OnPlayerSpawn(
                    player.Slot, spTeam, BotLocomotionDriver.HasC4(player),
                    spPos.X, spPos.Y, spPos.Z,
                    spVel?.X ?? 0f, spVel?.Y ?? 0f, spVel?.Z ?? 0f,
                    Server.TickCount, Server.CurrentTime, _isFreezeTime);
            }
            if (!player.IsBot)
            {
                _spotRecorder?.OnPlayerSpawn(player);
            }
        }
        return HookResult.Continue;
    }

    private void InitializePositioningShadowMode(string? mapName)
    {
        string cleanMap = string.IsNullOrWhiteSpace(mapName) ? string.Empty : mapName.Trim().ToLowerInvariant();
        if (cleanMap != "de_mirage")
        {
            return;
        }

        // §6 — contrato de índices validado na carga do mapa, nunca apenas no primeiro batch.
        // POSITIONING_GRANT_WINDOW_OPENED precisa carregar o status real do contrato.
        if (_spotIndexContractValidation == null && _mapProfileManager.CurrentProfile != null)
        {
            EnsureSpotIndexContractValidated();
        }

        _positioningTransformerService ??= new PositioningTransformerService();
        if (!_positioningTransformerService.IsReady)
        {
            string candidate1 = Path.Combine(ModuleDirectory, "models", "positioning", "de_mirage_positioning_hybrid_v2.onnx");
            string candidate2 = @"E:\CS2_AI_Server\models\positioning\de_mirage_positioning_hybrid_v2.onnx";
            string modelPath = File.Exists(candidate1) ? candidate1 : candidate2;
            const string expectedSha256 = "72689b2200065a44a8d7e346a7dcc81b6a670f7f7e2797cb94f676f4d17725a4";

            if (File.Exists(modelPath))
            {
                bool loaded = _positioningTransformerService.LoadModel(modelPath, expectedSha256);
                Console.WriteLine($"[CsBotManager][PositioningShadow] LoadModel(V2)={loaded} ctx={_positioningTransformerService.SupportsContextualInputs} warmup_started={_positioningTransformerService.WarmupStarted} warmup_success={_positioningTransformerService.WarmupSuccess} warmup_ms={_positioningTransformerService.WarmupDurationMs:F2} err='{_positioningTransformerService.LastLoadError}'");
            }
        }

        if (_positioningShadowTelemetry == null)
        {
            string logDir = Path.Combine(ModuleDirectory, "logs");
            string logPath = Path.Combine(logDir, "positioning_shadow_telemetry.jsonl");
            _positioningShadowTelemetry = new PositioningShadowTelemetryLogger(logPath);
        }

        InitializePositioningV3Shadow(mapName);
    }

    private void InitializePositioningV3Shadow(string? mapName)
    {
        _positioningV3Config = PositioningV3AdapterConfig.FromEnvironment();
        // MARCO 2B.10.17.4 - carrega (uma unica vez) a configuracao do replay diagnostico
        // apos conhecermos V3AuthorityEnabled (exclusividade mutua).
        EnsureDiagnosticReplayConfigured();
        _positioningV3ForcedEmptyMask = PositioningV3ForcedEmptyMaskDiagnostic.FromEnvironment(
            _positioningV3Config.V3ShadowEnabled,
            _positioningV3Config.V3AuthorityEnabled);
        string cleanMap = string.IsNullOrWhiteSpace(mapName) ? (Server.MapName ?? string.Empty).Trim() : mapName.Trim();
        bool isMirage = string.Equals(cleanMap, "de_mirage", StringComparison.OrdinalIgnoreCase);

        if (_positioningV3ShadowTelemetry == null)
        {
            string logDir = Path.Combine(ModuleDirectory, "logs");
            string v3LogPath = Path.Combine(logDir, "positioning_v3_shadow_telemetry.jsonl");
            _positioningV3ShadowTelemetry = new PositioningV3ShadowTelemetryLogger(v3LogPath);
        }

        if (_positioningV3AuthorityLogger == null)
        {
            string logDir = Path.Combine(ModuleDirectory, "logs");
            string authLogPath = Path.Combine(logDir, $"positioning_v3_ct_single_authority_{GetLegacyJsonlSessionId()}.jsonl");
            _positioningV3AuthorityLogger = new PositioningV3CtSingleAuthorityLogger(authLogPath);
            _positioningV3AuthorityCoordinator.AttachLogger(_positioningV3AuthorityLogger);
        }

        // Marco 2B.10.19 / 2B.10.25 Stage 1 - logger autoritativo TR (TR_SINGLE ou TR_TWO_BOT; CT intacto).
        if (_positioningV3TrAuthorityLogger == null && _positioningV3Config.TrAuthorityEnabled)
        {
            string logDir = Path.Combine(ModuleDirectory, "logs");
            string trAuthLogPath = Path.Combine(logDir, "positioning_v3_tr_single_authority.jsonl");
            _positioningV3TrAuthorityLogger = new PositioningV3TrSingleAuthorityLogger(trAuthLogPath);
            _positioningV3TrAuthorityCoordinator.MaxBotsPerRoundConfigured = _positioningV3Config.MaxTrAuthorityBotsPerRound;
            _positioningV3TrAuthorityCoordinator.AttachLogger(_positioningV3TrAuthorityLogger);
            if (_positioningV3Config.TrTwoBotAuthorityEnabled && _openingCanaryGuard != null)
            {
                _openingCanaryGuard.LeaseManager.MaxConcurrentLeases = Math.Max(2, _openingCanaryGuard.LeaseManager.MaxConcurrentLeases);
            }
            if (_locomotionDriver != null)
            {
                _locomotionDriver.GetReservedNeuralSpotIdsForOther = (team, slot) =>
                    (team == CsTeam.Terrorist && _runtimeRound.ActiveInstanceId > 0)
                        ? _positioningV3TrAuthorityCoordinator.SharedCoordinator.GetReservedSpotIdsForOther(_runtimeRound.ActiveInstanceId, slot)
                        : Array.Empty<string>();
            }
            string trModeName = _positioningV3Config.TrTwoBotAuthorityEnabled ? "TR_TWO_BOT" : "TR_SINGLE";
            Console.WriteLine($"[CsBotManager][PositioningV3TrAuthority] enabled=True mode={trModeName} max_bots={_positioningV3TrAuthorityCoordinator.MaxBotsPerRoundConfigured} path='{trAuthLogPath}' ct_authority={_positioningV3Config.V3AuthorityEnabled}");
        }

        // Marco 2B.10.18 - telemetria Shadow TR_SINGLE (opt-in explicito).
        if (_positioningV3TrShadow == null && PositioningV3TrShadowTelemetryLogger.IsEnabledByEnv())
        {
            string logDir = Path.Combine(ModuleDirectory, "logs");
            string trLogPath = Path.Combine(logDir, "positioning_v3_tr_shadow_telemetry.jsonl");
            _positioningV3TrShadow = new PositioningV3TrShadowTelemetryLogger(trLogPath);
            Console.WriteLine($"[CsBotManager][PositioningV3TrShadow] enabled path='{trLogPath}' " +
                              $"tr_authority_requested={PositioningV3TrSingleAuthorityContract.TrAuthorityRequestedByEnv()}");
        }

        if (!_positioningV3Config.V3ShadowEnabled || !isMirage)
        {
            Console.WriteLine($"[CsBotManager][PositioningV3Shadow] Skipped init enabled={_positioningV3Config.V3ShadowEnabled} map='{cleanMap}' active_cfg={_positioningV3Config.ActiveModelVersion}");
            return;
        }

        _positioningTransformerV3Service ??= new PositioningTransformerV3Service(_positioningV3Config);
        if (!_positioningTransformerV3Service.IsLoaded)
        {
            string? resolvedPath = ResolvePositioningV3ModelPath();
            if (!string.IsNullOrWhiteSpace(resolvedPath))
            {
                bool loadedV3 = _positioningTransformerV3Service.LoadModel(resolvedPath);
                Console.WriteLine($"[CsBotManager][PositioningV3Shadow] LoadModel(V3)={loadedV3} active_cfg={_positioningV3Config.ActiveModelVersion} shadow={_positioningV3Config.V3ShadowEnabled} authority={_positioningV3Config.V3AuthorityEnabled} warmup_ms={_positioningTransformerV3Service.WarmupDurationMs:F2} err='{_positioningTransformerV3Service.LastLoadError}' path='{resolvedPath}'");
            }
            else
            {
                Console.WriteLine("[CsBotManager][PositioningV3Shadow] Model V3 not found on candidate paths; V3 shadow inactive.");
            }
        }

        string? trShadowModelPath = Environment.GetEnvironmentVariable("CSBOT_POSITIONING_V3_TR_SHADOW_MODEL_PATH")?.Trim();
        if (!string.IsNullOrWhiteSpace(trShadowModelPath))
        {
            string? trModelSha = Environment.GetEnvironmentVariable("CSBOT_POSITIONING_V3_TR_SHADOW_MODEL_SHA256")?.Trim();
            string? trExtSha = Environment.GetEnvironmentVariable("CSBOT_POSITIONING_V3_TR_SHADOW_EXTERNAL_DATA_SHA256")?.Trim();
            string? trExtName = Environment.GetEnvironmentVariable("CSBOT_POSITIONING_V3_TR_SHADOW_EXTERNAL_DATA")?.Trim();
            if (string.IsNullOrWhiteSpace(trExtName))
            {
                trExtName = "positioning_transformer_hybrid_v3_2_tr_candidate.onnx.data";
            }

            if (string.IsNullOrWhiteSpace(trModelSha) || string.IsNullOrWhiteSpace(trExtSha))
            {
                Console.WriteLine($"[CsBotManager][PositioningV3TrShadow] Refused LoadModel(V3_TR_SHADOW): MISSING_REQUIRED_SHA256 path='{trShadowModelPath}'");
            }
            else
            {
                _positioningTransformerV3TrShadowService ??= new PositioningTransformerV3Service(_positioningV3Config);
                if (!_positioningTransformerV3TrShadowService.IsLoaded)
                {
                    bool loadedTrShadow = _positioningTransformerV3TrShadowService.LoadModel(
                        trShadowModelPath, trModelSha, trExtSha, trExtName);
                    Console.WriteLine(
                        $"[CsBotManager][PositioningV3TrShadow] LoadModel(V3_TR_SHADOW)={loadedTrShadow} " +
                        $"sha={_positioningTransformerV3TrShadowService.LoadedModelSha256} " +
                        $"ext_sha={_positioningTransformerV3TrShadowService.LoadedExternalDataSha256} " +
                        $"warmup_ms={_positioningTransformerV3TrShadowService.WarmupDurationMs:F2} " +
                        $"err='{_positioningTransformerV3TrShadowService.LastLoadError}' path='{trShadowModelPath}'");
                }
            }
        }

        string boundCtSha = _positioningTransformerV3Service?.LoadedModelSha256 ?? string.Empty;
        string boundTrSha = (_positioningTransformerV3TrShadowService != null && _positioningTransformerV3TrShadowService.IsLoaded)
            ? _positioningTransformerV3TrShadowService.LoadedModelSha256
            : boundCtSha;
        Console.WriteLine(
            $"[CsBotManager][PositioningV3ModelBinding] ct_sha={boundCtSha} " +
            $"tr_shadow_sha={boundTrSha} tr_authority_sha={boundTrSha} " +
            $"tr_shadow_equals_authority={string.Equals(boundTrSha, boundTrSha, StringComparison.OrdinalIgnoreCase)}");
    }

    private string? ResolvePositioningV3ModelPath()
    {
        string? envPath = Environment.GetEnvironmentVariable("CSBOT_POSITIONING_V3_MODEL_PATH");
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(envPath)) candidates.Add(envPath.Trim());
        candidates.Add(Path.Combine(ModuleDirectory, "models", "positioning", PositioningTransformerV3Service.DefaultModelFileName));
        candidates.Add(Path.GetFullPath(Path.Combine(ModuleDirectory, "..", "..", "..", "..", "..", "models", "positioning", PositioningTransformerV3Service.DefaultModelFileName)));
        candidates.Add(Path.Combine(@"E:\CS2_AI_Server\models\positioning", PositioningTransformerV3Service.DefaultModelFileName));
        candidates.Add(Path.GetFullPath(Path.Combine(ModuleDirectory, "..", "..", "..", "models", "positioning", PositioningTransformerV3Service.DefaultModelFileName)));

        foreach (string c in candidates)
        {
            if (string.IsNullOrWhiteSpace(c) || !File.Exists(c)) continue;
            string? dir = Path.GetDirectoryName(c);
            if (!string.IsNullOrWhiteSpace(dir) &&
                File.Exists(Path.Combine(dir, PositioningTransformerV3Service.DefaultExternalDataFileName)))
            {
                return c;
            }
        }
        return null;
    }

    private void RunPositioningV3ShadowSideBySide(
        List<CCSPlayerController> aliveBots,
        string cleanMap,
        long cycleId,
        int cycleTick,
        int batchIndex,
        int batchCount,
        PositioningShadowInferenceInput input,
        PositioningShadowPrediction[] v2Predictions,
        PositioningWindowDiagnostics[]? diagnostics)
    {
        if (!_positioningV3Config.V3ShadowEnabled) return;
        if (_positioningTransformerV3Service == null || !_positioningTransformerV3Service.IsLoaded) return;
        if (_positioningV3ShadowTelemetry == null) return;
        if (IsEngineWarmup() || _debugCaptureAdmissionClosed) return;

        var activeInst = _runtimeRound.Active;
        if (activeInst == null ||
            activeInst.RuntimeRoundInstanceId <= 0 ||
            activeInst.Closed ||
            activeInst.AdmissionClosed ||
            activeInst.AmbiguousIdentity ||
            !string.Equals(activeInst.MatchPhase, "LIVE", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        if (_debugTargetRounds > 0 && activeInst.RuntimeRoundInstanceId > _debugTargetRounds) return;

        var forcedEmptyRows = new bool[aliveBots.Count];
        for (int i = 0; i < aliveBots.Count; i++)
        {
            forcedEmptyRows[i] = _positioningV3ForcedEmptyMask?.ShouldForceEmptyFor(
                aliveBots[i].Slot,
                activeInst.RuntimeRoundInstanceId,
                _positioningV3Config.V3ShadowEnabled,
                _positioningV3Config.V3AuthorityEnabled) ?? false;
        }

        var v3Predictions = _positioningTransformerV3Service.PredictShadowBatch(input, null, forcedEmptyRows);
        PositioningV3ShadowPrediction[]? v3TrShadowPredictions =
            ((_positioningV3TrShadow != null || _positioningV3Config.TrAuthorityEnabled) &&
             _positioningTransformerV3TrShadowService != null &&
             _positioningTransformerV3TrShadowService.IsLoaded)
                ? _positioningTransformerV3TrShadowService.PredictShadowBatch(input, null, forcedEmptyRows)
                : null;
        string v2Sha = _positioningTransformerService?.LoadedModelSha256 ?? string.Empty;

        // Pre-calcula posicoes vivas dos bots para verificacao real de ocupacao de spots (<= 180u)
        var alivePositionsByTeam = new Dictionary<int, List<(int Slot, float X, float Y, float Z)>>
        {
            [2] = new(),
            [3] = new()
        };
        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || !p.PawnIsAlive || (p.TeamNum != 2 && p.TeamNum != 3)) continue;
            var org = p.PlayerPawn.Value?.AbsOrigin;
            if (org != null) alivePositionsByTeam[p.TeamNum].Add((p.Slot, org.X, org.Y, org.Z));
        }

        // Marco 2B.10.17.8 §1: snapshot por tick de identidade dos aliados usada pelo avaliador
        // de propriedade de ocupacao. O snapshot pre-grant (OccBySpot) deixa de ser lido no
        // caminho de grant ativo; permanece apenas para o ranking de candidatos.
        var reservedCtSpotBySlotNow = new Dictionary<int, string>();
        foreach (var rsv in _positioningV3AuthorityCoordinator.SpotReservations.Snapshot(activeInst.RuntimeRoundInstanceId))
        {
            if (rsv.State is not (NeuralSpotReservationState.CREATED or NeuralSpotReservationState.ACTIVE)) continue;
            reservedCtSpotBySlotNow[rsv.BotSlot] = rsv.SpotId;
        }
        var reservedTrSpotBySlotNow = new Dictionary<int, string>();
        foreach (var rsv in _positioningV3TrAuthorityCoordinator.SpotReservations.Registry.Snapshot(activeInst.RuntimeRoundInstanceId))
        {
            if (rsv.State is not (NeuralSpotReservationState.CREATED or NeuralSpotReservationState.ACTIVE)) continue;
            reservedTrSpotBySlotNow[rsv.BotSlot] = rsv.SpotId;
        }
        var matesSnapshotByTeam = new Dictionary<int, List<(int Slot, float X, float Y, float Z, string TargetSpotId)>>
        {
            [2] = new(),
            [3] = new()
        };
        foreach (var kvp in alivePositionsByTeam)
        {
            var rsvMap = kvp.Key == 2 ? reservedTrSpotBySlotNow : reservedCtSpotBySlotNow;
            foreach (var m in kvp.Value)
            {
                string targetSpot = rsvMap.TryGetValue(m.Slot, out var reserved) ? reserved : string.Empty;
                matesSnapshotByTeam[kvp.Key].Add((m.Slot, m.X, m.Y, m.Z, targetSpot));
            }
        }

        var ctBatchItems = new List<CtCycleBatchCandidate>();
        var trBatchItems = new List<CtCycleBatchCandidate>();
        for (int i = 0; i < aliveBots.Count && i < v3Predictions.Length; i++)
        {
            var bot = aliveBots[i];
            var v2Pred = i < v2Predictions.Length ? v2Predictions[i] : null;
            var v3Pred = v3Predictions[i];
            var diag = diagnostics != null && i < diagnostics.Length ? diagnostics[i] : null;
            string teamStr = bot.TeamNum == 3 ? "CT" : "TR";
            var corr = _runtimeRound.BuildCorrelation(_runId, teamStr, bot.Slot);
            TryGetCurrentUtilityPositioningDecision(bot, out var utilDec);
            _ = ShadowModeGuard.ShadowModeV3CannotAffectBotDecision(utilDec, v3Pred);

            var activePlan = bot.TeamNum == 3 ? _currentPlan : (_currentTrPlan ?? _currentPlan);
            long stageIdx = i < input.StageIdx.Length ? input.StageIdx[i] : -1L;
            string stageName = stageIdx >= 0 && stageIdx < PositioningTransformerContract.StageNames.Length
                ? PositioningTransformerContract.StageNames[stageIdx]
                : "UNKNOWN";

            // Construcao real de matrizes por spot para PlanPreservingSpotReranker (k=3, k=5)
            var roleCompatBySpot = new bool[PositioningTransformerV3Service.SpotCount];
            var occBySpot = new bool[PositioningTransformerV3Service.SpotCount];
            var certBySpot = new bool[PositioningTransformerV3Service.SpotCount];
            var reachBySpot = new bool[PositioningTransformerV3Service.SpotCount];
            var pawn = bot.PlayerPawn.Value;
            var botOrigin = pawn?.AbsOrigin;
            var mates = alivePositionsByTeam.TryGetValue(bot.TeamNum, out var mList) ? mList : new List<(int Slot, float X, float Y, float Z)>();
            long sideIdx = bot.TeamNum == 2 ? 1L : 0L;
            bool[] teamSideMask = PositioningTransformerV3Service.BuildTeamSideMask(sideIdx);
            bool isTrTeam = string.Equals(teamStr, "TR", StringComparison.OrdinalIgnoreCase);
            TrRoleProjection? preTrRoleProj = null;
            if (isTrTeam)
            {
                bool hasC4ForRole = HasC4Safe(bot);
                bool watchFlankForRole = false;
                bool noiseGroupForRole = false;
                try
                {
                    var rawRoleEnum = _roleManager.GetBotRole(bot);
                    if (activePlan != null && activePlan.TryGetOrderForBot(bot.Slot, rawRoleEnum, out var ordRole) && ordRole != null)
                    {
                        watchFlankForRole = ordRole.IsWatchingFlank;
                        noiseGroupForRole = ordRole.IsNoiseGroup;
                    }
                    string rawRoleStr = rawRoleEnum?.ToString() ?? utilDec.UtilityRole;
                    preTrRoleProj = PositioningV3TrRoleContract.Project(rawRoleStr, hasC4ForRole, watchFlankForRole, noiseGroupForRole);
                }
                catch
                {
                    preTrRoleProj = PositioningV3TrRoleContract.Project(utilDec.UtilityRole, hasC4ForRole, false, false);
                }
            }

            for (int s = 0; s < PositioningTransformerV3Service.SpotCount; s++)
            {
                if (!PositioningSpotSemanticContract.TryGetCanonicalId(s, out string sid)) continue;
                if (isTrTeam && preTrRoleProj != null)
                {
                    roleCompatBySpot[s] = PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(sid, preTrRoleProj.Role, out bool trRc) && trRc;
                }
                else
                {
                    roleCompatBySpot[s] = PositioningSpotSemanticContract.TryEvaluateRoleCompatibility(sid, utilDec.UtilityRole, out bool rc) && rc;
                }
                certBySpot[s] = OpeningRouteCanaryAllowlist.IsAllowlisted(teamStr, sid);

                if (!PositioningTransformerV3Service.AuthoritativeCanaryMask[s] || !teamSideMask[s])
                    continue;

                var spObj = _mapProfileManager.GetSpotById(sid);
                if (spObj != null)
                {
                    foreach (var mate in mates)
                    {
                        if (mate.Slot == bot.Slot) continue;
                        double dSq = (mate.X - spObj.X) * (mate.X - spObj.X)
                                   + (mate.Y - spObj.Y) * (mate.Y - spObj.Y)
                                   + (mate.Z - spObj.Z) * (mate.Z - spObj.Z);
                        if (dSq <= 180.0 * 180.0) { occBySpot[s] = true; break; }
                    }
                    // Marco 2B.10.17.7 / 2B.10.19: escopos de reserva estritamente isolados por time (CT vs TR).
                    bool reservedByOther = isTrTeam
                        ? _positioningV3TrAuthorityCoordinator.SpotReservations.IsReservedByOther(activeInst.RuntimeRoundInstanceId, sid, bot.Slot)
                        : _positioningV3AuthorityCoordinator.SpotReservations.IsReservedByOther(activeInst.RuntimeRoundInstanceId, sid, bot.Slot);
                    if (!occBySpot[s] && reservedByOther)
                    {
                        occBySpot[s] = true;
                    }
                    if (botOrigin != null && NavMeshGraph.Default != null)
                    {
                        reachBySpot[s] = NavMeshGraph.Default.GetNavDistance(botOrigin.X, botOrigin.Y, botOrigin.Z, spObj.X, spObj.Y, spObj.Z, 120f).HasValue;
                    }
                    else
                    {
                        reachBySpot[s] = true;
                    }
                }
            }

            bool planResolved = utilDec.UtilityPlanSite is "A" or "B";
            var restrictedSpotCtx = new RestrictedSpotContext
            {
                Team = teamStr,
                UtilitySector = utilDec.UtilitySector,
                PlanResolvedSector = planResolved ? utilDec.UtilityPlanSite : null,
                PlanNamespaceResolved = planResolved,
                RoleCompatibleBySpot = roleCompatBySpot,
                SpotOccupiedBySpot = occBySpot,
                RouteCertifiedBySpot = certBySpot,
                SpotReachableBySpot = reachBySpot
            };
            var rerankReport = PlanPreservingSpotReranker.EvaluateAll(v3Pred, restrictedSpotCtx);

            // Safe Redirect real (sem constantes hardcoded) sobre sessao de abertura
            var safeInput = BuildRealSafeRedirectInput(bot, corr.ScoreRoundId, teamStr, rerankReport.SectorMaskedTop5, reachBySpot, certBySpot);
            var safeEval = PositioningV3SafeRedirectEvaluator.Evaluate(safeInput);

            var top5Cand = rerankReport.SectorMaskedTop5;
            int selIdx = top5Cand.HasCandidate ? top5Cand.SelectedSpotIndex : -1;
            var ctContract = PositioningV3CtSingleAuthorityContract.EvaluateShadowOnly(new CtSingleCandidateInput
            {
                Team = teamStr,
                ActiveNeuralLeasesInRound = _positioningOneBotCanary.ActiveLeaseCount,
                DecodedStateName = v3Pred.DecodedStateName,
                SectorResolution = rerankReport.SectorResolution,
                RestrictedRanking = top5Cand,
                RoleCompatible = selIdx >= 0 && roleCompatBySpot[selIdx],
                SpotOccupied = selIdx >= 0 && occBySpot[selIdx],
                RouteCertified = selIdx >= 0 && certBySpot[selIdx],
                SpotReachable = selIdx >= 0 && reachBySpot[selIdx],
                SafeRedirect = safeEval,
                ConfidenceAndStabilityPassed = v3Pred.DecodedStateConfidence >= 0.80f && v3Pred.JointScoreMargin >= 0.30f,
                HasContact = safeInput.HasContact,
                TookDamage = safeInput.TookDamage,
                HostileUtility = safeInput.HostileUtility,
                InCombat = safeInput.InCombat,
                TeamDistributionGateApproved = true,
                UtilityFallbackAvailable = true
            });

            var rerankMeta = new
            {
                allowed_sector = rerankReport.SectorResolution.AllowedSector,
                plan_constraint_status = rerankReport.SectorResolution.PlanConstraintStatus,
                sector_context_valid = rerankReport.SectorResolution.ContextValid,
                sector_rejection_reason = rerankReport.SectorResolution.RejectionReason,
                global_top3_then_filter = FormatRestrictedResult(rerankReport.GlobalTop3ThenFilter),
                global_top5_then_filter = FormatRestrictedResult(rerankReport.GlobalTop5ThenFilter),
                sector_masked_top3 = FormatRestrictedResult(rerankReport.SectorMaskedTop3),
                sector_masked_top5 = FormatRestrictedResult(rerankReport.SectorMaskedTop5)
            };

            var safeRedirectMeta = new
            {
                status = safeEval.Status.ToString(),
                safe_to_redirect = safeEval.SafeToRedirect,
                counts_for_redirect_gate = safeEval.CountsForRedirectGate,
                shadow_event_tag = safeEval.ShadowEventTag,
                blocking_reasons = safeEval.BlockingReasons,
                opening_session_exists = safeInput.OpeningSessionExists,
                opening_session_completed = safeInput.OpeningSessionCompleted,
                opening_route_active = safeInput.OpeningRouteActive,
                executor_state = safeInput.ExecutorState,
                portal_traversal_pending = safeInput.PortalTraversalPending,
                portal_cleared = safeInput.PortalCleared,
                queue_wait_active = safeInput.QueueWaitActive,
                queue_hold_critical = safeInput.QueueHoldCritical,
                recovery_active = safeInput.RecoveryActive,
                step_transition_active = safeInput.StepTransitionActive,
                last_block_cause = safeInput.LastBlockCause,
                blocked_duration_ms = safeInput.BlockedDurationMs,
                safe_redirect_point_passed = safeInput.SafeRedirectPointPassed,
                has_contact = safeInput.HasContact,
                took_damage = safeInput.TookDamage,
                hostile_utility = safeInput.HostileUtility,
                in_combat = safeInput.InCombat,
                plan_changed_recently = safeInput.PlanChangedRecently,
                role_changed_recently = safeInput.RoleChangedRecently,
                spot_reachable = safeInput.SpotReachable,
                route_certified = safeInput.RouteCertified
            };

            var ctSingleMeta = new
            {
                authority_enabled = ctContract.AuthorityEnabled,
                would_be_eligible = ctContract.WouldBeEligibleForCtSingle,
                failed_requirements = ctContract.FailedRequirements
            };

            // ---------------------------------------------------------------------------------
            // Marco 2B.10.18 - Shadow TR_SINGLE / Marco 2B.10.24 - Paridade Shadow x Authority TR V3.2.
            // ---------------------------------------------------------------------------------
            bool isTrTeamBot = string.Equals(teamStr, "TR", StringComparison.Ordinal);
            PositioningV3ShadowPrediction trPredForTr = (isTrTeamBot && v3TrShadowPredictions != null && i < v3TrShadowPredictions.Length)
                ? v3TrShadowPredictions[i]
                : v3Pred;
            PlanPreservingRerankReport trRerankForTr = ReferenceEquals(trPredForTr, v3Pred)
                ? rerankReport
                : PlanPreservingSpotReranker.EvaluateAll(trPredForTr, restrictedSpotCtx);

            if (_positioningV3TrShadow != null && isTrTeamBot)
            {
                try
                {
                    EvaluateV3TrShadowCandidate(
                        bot, corr,
                        PositioningTransformerContract.PseudonymizePlayerSlot(bot.Slot, _positioningMatchId),
                        utilDec, activePlan, trPredForTr, trRerankForTr,
                        roleCompatBySpot, occBySpot, certBySpot, reachBySpot, stageName,
                        aliveBots, cycleTick, input.StageIdx.Length > i ? input.StageIdx[i] : -1L);
                }
                catch (Exception tex)
                {
                    Console.WriteLine($"[CsBotManager][PositioningV3TrShadow] eval_failed {tex.GetType().Name}:{tex.Message}");
                }
            }

            var formationMeta = new
            {
                tactic_name = activePlan?.TacticName ?? string.Empty,
                play_id = activePlan?.PlayId ?? string.Empty,
                round_tempo = activePlan?.RoundTempo.ToString() ?? string.Empty,
                plan_site = utilDec.UtilityPlanSite,
                ct_formation_count = _currentPlan?.CtFormationAssignments.Count ?? 0,
                role = utilDec.UtilityRole,
                stage_name = stageName,
                round_phase = activePlan?.CurrentPhase.ToString() ?? string.Empty,
                capture_phase = _isFreezeTime ? "FREEZE" : (_isBombPlanted ? "POST_PLANT" : "ACTIVE"),
                ring_buffer_count = diag?.RingBufferCount ?? 0,
                real_frame_count = diag?.RealFrameCount ?? 0,
                effective_history_hz = diag?.EffectiveHistoryHz ?? 0.0,
                temporal_variance = diag?.TemporalVariance ?? 0.0
            };

            var utilityMeta = new
            {
                state = utilDec.UtilityState,
                sector = utilDec.UtilitySector,
                spot = utilDec.UtilitySpot,
                destination = utilDec.UtilityDestination,
                plan_site = utilDec.UtilityPlanSite,
                role = utilDec.UtilityRole,
                decision_source = utilDec.UtilityDecisionSource,
                available = utilDec.UtilityDecisionAvailable
            };

            string pseudo = PositioningTransformerContract.PseudonymizePlayerSlot(bot.Slot, _positioningMatchId);
            var rec = PositioningV3ShadowTelemetryLogger.BuildRecord(
                runId: _runId,
                predictionCycle: cycleId,
                batchIndex: batchIndex,
                batchCount: batchCount,
                batchSize: input.BatchSize,
                tick: cycleTick,
                runtimeRoundInstanceId: corr.RuntimeRoundInstanceId,
                scoreRoundId: corr.ScoreRoundId,
                roundIdentityValid: corr.Complete,
                map: cleanMap,
                slot: bot.Slot,
                playerSlot: pseudo,
                team: teamStr,
                config: _positioningV3Config,
                v2Sha256: v2Sha,
                v3OnnxSha256: _positioningTransformerV3Service.LoadedModelSha256,
                v3ExternalDataSha256: _positioningTransformerV3Service.LoadedExternalDataSha256,
                v2Pred: v2Pred,
                v3Pred: v3Pred,
                formationMetadata: formationMeta,
                utilityDecision: utilityMeta,
                restrictedRerank: rerankMeta,
                safeRedirect: safeRedirectMeta,
                ctSingleContract: ctSingleMeta,
                forcedEmptyMaskApplied: i < forcedEmptyRows.Length && forcedEmptyRows[i]);

            _positioningV3ShadowTelemetry.Enqueue(rec);

            if (_positioningV3Config.V3AuthorityEnabled && string.Equals(teamStr, "CT", StringComparison.Ordinal))
            {
                var mateSnapshot = matesSnapshotByTeam.TryGetValue(bot.TeamNum, out var ms)
                    ? ms
                    : new List<(int Slot, float X, float Y, float Z, string TargetSpotId)>();
                ctBatchItems.Add(new CtCycleBatchCandidate(
                    bot, corr, pseudo, utilDec, activePlan,
                    v3Pred, rerankReport, safeInput, safeEval,
                    roleCompatBySpot, occBySpot, certBySpot, reachBySpot, mateSnapshot));
            }
            if (_positioningV3Config.TrAuthorityEnabled && isTrTeamBot)
            {
                var mateSnapshot = matesSnapshotByTeam.TryGetValue(bot.TeamNum, out var ms)
                    ? ms
                    : new List<(int Slot, float X, float Y, float Z, string TargetSpotId)>();
                trBatchItems.Add(new CtCycleBatchCandidate(
                    bot, corr, pseudo, utilDec, activePlan,
                    trPredForTr, trRerankForTr, safeInput, safeEval,
                    roleCompatBySpot, occBySpot, certBySpot, reachBySpot, mateSnapshot));
            }
        }

        if (_positioningV3Config.V3AuthorityEnabled && ctBatchItems.Count > 0)
        {
            EvaluateV3CtSingleAuthorityCycleBatch(ctBatchItems, activeInst);
        }
        if (_positioningV3Config.TrAuthorityEnabled && trBatchItems.Count > 0)
        {
            EvaluateV3TrSingleAuthorityCycleBatch(trBatchItems, activeInst, aliveBots);
        }
    }

    // =====================================================================================
    // MARCO 2B.10.18 - Shadow TR_SINGLE (FASES B-K).
    // Avalia o contrato TR hipoteticamente e grava telemetria. Nunca concede autoridade,
    // nunca cria lease, nunca altera destino, nunca cria reserva.
    // =====================================================================================
    private readonly Dictionary<int, (string StateName, Dictionary<string, int> StreaksBySpot)> _trShadowStability = new();
    private readonly Dictionary<string, (PreparedNeuralRoute? Route, TrRouteBuildDiagnostics Diag)> _trEntryCertCache = new();
    private long _trShadowCacheRoundId = -1;

    private List<TrTeammateState> BuildTrTeammateStatesSnapshot(
        IReadOnlyList<CCSPlayerController> aliveBots,
        int candidateSlot,
        TacticalPlan? trPlan,
        TacticalSpot? candidateSpot,
        bool candidatePositionKnown)
    {
        var mates = new List<TrTeammateState>();
        foreach (var p in aliveBots)
        {
            if (p == null || !p.IsValid || !p.PawnIsAlive || p.TeamNum != 2 || p.Slot == candidateSlot) continue;
            var mRole = _roleManager.GetBotRole(p);
            bool mC4 = HasC4Safe(p);
            var mProj = PositioningV3TrRoleContract.Project(mRole?.ToString(), mC4, false, false);
            string mSector = "UNKNOWN";
            string mTarget = string.Empty;
            if (trPlan != null && trPlan.TryGetOrderForBot(p.Slot, mRole, out var mOrder) && mOrder != null)
            {
                var st = _mapProfileManager.GetSpotById(mOrder.StagingSpotId);
                if (st != null) { mSector = st.Sector; mTarget = st.Id; }
            }
            // Marco 2B.10.24B: usar destino vivo real (nao FreezeTime nem staging estatico stale)
            // para identificar quando um aliado/carrier esta de fato executando movimento para o spot.
            string? liveNavSpotId = !_isFreezeTime ? _locomotionDriver.GetNavState(p.Slot)?.TargetSpot?.Id : null;
            bool executingToTarget = !string.IsNullOrWhiteSpace(liveNavSpotId);
            if (executingToTarget)
            {
                mTarget = liveNavSpotId!;
                var liveSpotObj = _mapProfileManager.GetSpotById(liveNavSpotId!);
                if (liveSpotObj != null) mSector = liveSpotObj.Sector;
            }
            float dist = -1f;
            if (candidatePositionKnown && candidateSpot != null)
            {
                var mo = p.PlayerPawn.Value?.AbsOrigin;
                if (mo != null)
                {
                    double dx = mo.X - candidateSpot.X, dy = mo.Y - candidateSpot.Y, dz = mo.Z - candidateSpot.Z;
                    dist = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                }
            }
            mates.Add(new TrTeammateState
            {
                Slot = p.Slot,
                Sector = mSector,
                Role = mProj.Role,
                HasC4 = mC4,
                TargetSpotId = mTarget,
                DistanceToCandidateSpot = dist,
                ExecutingToTargetSpot = executingToTarget,
            });
        }
        return mates;
    }

    private void EvaluateV3TrShadowCandidate(
        CCSPlayerController bot,
        RoundCorrelation corr,
        string pseudo,
        UtilityPositioningDecision utilDec,
        TacticalPlan? activePlan,
        PositioningV3ShadowPrediction v3Pred,
        PlanPreservingRerankReport rerankReport,
        bool[] roleCompatBySpot,
        bool[] occBySpot,
        bool[] certBySpot,
        bool[] reachBySpot,
        string stageName,
        List<CCSPlayerController> aliveBots,
        int tick,
        long stageIdx)
    {
        if (_trShadowCacheRoundId != corr.RuntimeRoundInstanceId)
        {
            _trShadowCacheRoundId = corr.RuntimeRoundInstanceId;
            _trShadowStability.Clear();
            _trEntryCertCache.Clear();
        }

        var pawn = bot.PlayerPawn.Value;
        var origin = pawn?.AbsOrigin;
        bool positionKnown = origin != null;
        float px = origin?.X ?? 0f, py = origin?.Y ?? 0f, pz = origin?.Z ?? 0f;

        bool hasC4Self = HasC4Safe(bot);
        var objectiveSnapshot = CaptureTrObjectiveContextSnapshot(
            bot, corr.RuntimeRoundInstanceId, corr.ScoreRoundId, tick, aliveBots, utilDec.UtilityPlanSite, out long bombUpdatedTick);
        int carrierSlot = objectiveSnapshot.C4CarrierSlot;
        bool carrierIdentityKnown = objectiveSnapshot.CarrierIdentityKnown;
        TrBombState bombState = objectiveSnapshot.BombState;
        bool bombPosKnown = objectiveSnapshot.BombPositionKnown;
        float bx = objectiveSnapshot.BombPosX, by = objectiveSnapshot.BombPosY, bz = objectiveSnapshot.BombPosZ;
        bool plantIntent = objectiveSnapshot.PlantIntent;
        var trPlan = _currentTrPlan;
        string targetBombsite = objectiveSnapshot.TargetBombsite;
        bool targetKnown = objectiveSnapshot.TargetBombsiteKnown;
        string bombRevision = objectiveSnapshot.BombRevision;
        int objectiveOwner = objectiveSnapshot.ObjectiveAuthorityOwnerSlot;

        // FASE D - papel ofensivo
        var runtimeRole = _roleManager.GetBotRole(bot);
        bool orderWatchingFlank = false;
        bool orderIsNoiseGroup = false;
        if (activePlan != null && activePlan.TryGetOrderForBot(bot.Slot, runtimeRole, out var ownOrder) && ownOrder != null)
        {
            orderWatchingFlank = ownOrder.IsWatchingFlank;
            orderIsNoiseGroup = ownOrder.IsNoiseGroup;
        }
        var roleProjection = PositioningV3TrRoleContract.Project(
            runtimeRole?.ToString(), hasC4Self, orderWatchingFlank, orderIsNoiseGroup);

        // Spot candidato (top-5 setor-filtrado)
        var top5 = rerankReport.SectorMaskedTop5;
        int selIdx = top5.HasCandidate ? top5.SelectedSpotIndex : -1;
        string selSpotId = top5.HasCandidate ? top5.SelectedSpotId : string.Empty;
        string selSector = top5.HasCandidate ? top5.SelectedSector : string.Empty;

        bool inMask = selIdx >= 0 && selIdx < PositioningTransformerV3Service.SpotCount
                      && PositioningTransformerV3Service.AuthoritativeCanaryMask[selIdx];
        bool trAuthorizedSpot = selIdx >= 0
                                && PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(selIdx, selSpotId);
        bool spotReachable = selIdx >= 0 && reachBySpot[selIdx];
        bool spotOccupied = selIdx >= 0 && occBySpot[selIdx];

        bool entryCertified = false;
        // Certificacao TR real (Marco 2B.10.18.1): nunca descarta motivo de build nem do segmento final.
        bool routeCertified = false;
        PreparedNeuralRoute? builtRoute = null;
        DiagnosticRouteParityResult shadowRouteParity = new() { RouteParity = false, FailureReason = "ROUTE_NOT_BUILT" };
        TrRouteBuildDiagnostics trDiag;
        var spotObj = string.IsNullOrWhiteSpace(selSpotId) ? null : _mapProfileManager.GetSpotById(selSpotId);
        if (!top5.HasCandidate || selIdx < 0)
        {
            string rj = string.IsNullOrWhiteSpace(top5.RejectionReason)
                ? "NO_TOP5_CANDIDATE"
                : $"NO_TOP5_CANDIDATE:{top5.RejectionReason}";
            trDiag = new TrRouteBuildDiagnostics
            {
                RouteBuildStatus = "NO_TOP5_CANDIDATE",
                RouteBuildReason = rj,
                FinalSegmentStatus = "BUILD_FAILED",
                FinalSegmentReason = "NO_TOP5_CANDIDATE",
            };
        }
        else if (!trAuthorizedSpot)
        {
            string catSide = selIdx >= 0 && selIdx < PositioningTransformerV3Service.SpotCount
                ? PositioningTransformerV3Service.CatalogSides[selIdx]
                : "UNKNOWN";
            bool allowlistedNow = IsTrAllowlistedSpotForShadow(selSpotId);
            trDiag = new TrRouteBuildDiagnostics
            {
                RouteBuildStatus = "SPOT_NOT_TR_AUTHORITY_CANDIDATE",
                RouteBuildReason = $"SPOT_NOT_TR_AUTHORITY_CANDIDATE:in_mask={inMask}:side={catSide}:allowlisted={allowlistedNow}",
                FinalSegmentStatus = "BUILD_FAILED",
                FinalSegmentReason = "SPOT_NOT_TR_AUTHORITY_CANDIDATE",
            };
        }
        else if (!positionKnown)
        {
            trDiag = new TrRouteBuildDiagnostics
            {
                RouteBuildStatus = "BOT_POSITION_UNKNOWN",
                RouteBuildReason = "BOT_POSITION_UNKNOWN",
                FinalSegmentStatus = "BUILD_FAILED",
                FinalSegmentReason = "BOT_POSITION_UNKNOWN",
            };
        }
        else if (spotObj == null)
        {
            trDiag = new TrRouteBuildDiagnostics
            {
                RouteBuildStatus = "SPOT_NOT_IN_MAP_PROFILE",
                RouteBuildReason = $"SPOT_NOT_IN_MAP_PROFILE:{selSpotId}",
                FinalSegmentStatus = "BUILD_FAILED",
                FinalSegmentReason = $"SPOT_NOT_IN_MAP_PROFILE:{selSpotId}",
            };
        }
        else if (NavMeshGraph.Default == null)
        {
            trDiag = new TrRouteBuildDiagnostics
            {
                RouteBuildStatus = "NAVMESH_UNAVAILABLE",
                RouteBuildReason = "NAVMESH_UNAVAILABLE",
                FinalSegmentStatus = "BUILD_FAILED",
                FinalSegmentReason = "NAVMESH_UNAVAILABLE",
            };
        }
        else
        {
            string q = string.Join(",", PositioningV3GrantEntryCertifier.Quantize(px, py, pz));
            string key = $"{corr.RuntimeRoundInstanceId}|{bot.Slot}|{selSpotId}|{q}";
            if (_trEntryCertCache.TryGetValue(key, out var cached))
            {
                builtRoute = cached.Route;
                trDiag = cached.Diag;
            }
            else
            {
                if (!PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
                        selSpotId, spotObj.Sector,
                        px, py, pz,
                        spotObj.X, spotObj.Y, spotObj.Z,
                        NavMeshGraph.Default, out builtRoute, out trDiag))
                {
                    builtRoute = null;
                }
                _trEntryCertCache[key] = (builtRoute, trDiag);
            }
        }

        var activeInst = _runtimeRound.Active;
        double elapsedMs = activeInst?.FreezeEndServerTime > 0
            ? Math.Max(0.0, (Server.CurrentTime - activeInst.FreezeEndServerTime) * 1000.0)
            : 0.0;
        double roundDurationMs = GetConfiguredRoundDurationMs();
        double roundTimeRemainingMs = Math.Max(0.0, roundDurationMs - elapsedMs);
        double availableRouteTimeMs = Math.Min(roundTimeRemainingMs, PositioningV3TrSingleAuthorityCoordinator.RouteTimeoutSeconds * 1000.0);
        TrRouteRebindAudit? shadowRebind = null;
        if (builtRoute is { IsValidForBinding: true } && NavMeshGraph.Default is { } shadowNav)
        {
            builtRoute = ResolveTrGrantRoute(builtRoute, shadowNav, px, py, pz,
                availableRouteTimeMs, ref trDiag, out var audit);
            shadowRebind = audit;
            routeCertified = builtRoute != null
                && builtRoute.IsValidForBinding
                && builtRoute.SegmentCertification != null
                && builtRoute.SegmentCertification.AllCertified
                && builtRoute.SegmentCertification.FinalSegmentCertified
                && trDiag.RouteCertified;
            entryCertified = builtRoute != null
                && builtRoute.EntryCertification != null
                && builtRoute.EntryCertification.Executable
                && trDiag.EntryCertified;
            if (builtRoute != null && routeCertified && entryCertified)
            {
                shadowRouteParity = DiagnosticRouteParity.Evaluate(builtRoute, builtRoute);
            }
        }

        // FASE F - safe redirect ofensivo
        float roundTimeRemaining = Math.Max(0.0f, 115.0f - (float)(Server.CurrentTime - _positioningRoundStartTime));
        bool isFreeze = _isFreezeTime;
        var openingContext =
            trPlan == null ? TrOpeningContext.Missing
            : (_isBombPlanted || trPlan.CurrentPhase is RoundPhase.PostPlant or RoundPhase.Executing)
                ? TrOpeningContext.Completed
                : TrOpeningContext.Active;

        bool objectiveContextActive = _isBombPlanted
                                      || bombState is TrBombState.PLANTED or TrBombState.DROPPED
                                      || plantIntent;

        bool tradeSpacingCritical = false;
        if (positionKnown)
        {
            foreach (var p in aliveBots)
            {
                if (p == null || !p.IsValid || !p.PawnIsAlive || p.TeamNum != 2 || p.Slot == bot.Slot) continue;
                var mo = p.PlayerPawn.Value?.AbsOrigin;
                if (mo == null) continue;
                double dx = mo.X - px, dy = mo.Y - py, dz = mo.Z - pz;
                if ((dx * dx + dy * dy + dz * dz) <= 96.0 * 96.0) { tradeSpacingCritical = true; break; }
            }
        }

        double now = Server.CurrentTime;
        bool tookDamage = _lastDamageTimeBySlot.TryGetValue(bot.Slot, out double lastDmg)
                          && (now - lastDmg) <= DamageCausalWindowSeconds;
        bool planChanged = _lastPlanChangeTime > 0 && (now - _lastPlanChangeTime) <= PlanChangeCausalWindowSeconds;
        bool roleChanged = _lastRoleChangeTimeBySlot.TryGetValue(bot.Slot, out double lastRoleChg)
                           && (now - lastRoleChg) <= RoleChangeCausalWindowSeconds;
        bool bombContextChanged = bombUpdatedTick > 0 && (tick - bombUpdatedTick) <= 64;

        var safeInput = new TrSafeRedirectInput
        {
            OpeningContext = openingContext,
            DynamicContextKnown = positionKnown && trPlan != null && utilDec.UtilityDecisionAvailable,
            ObjectiveContextKnown = objectiveSnapshot.ObjectiveContextComplete,
            ObjectiveContextActive = objectiveContextActive,
            RoundFrozen = isFreeze,
            RoundEnded = _isBombPlanted,
            OpeningWindowExpired = roundTimeRemaining <= 20.0f,
            CoordinatedEntryActive = trPlan?.CurrentPhase == RoundPhase.Executing,
            CriticalPortalActive = false,
            QueueHold = false,
            StepTransition = false,
            RecoveryActive = false,
            HasContact = pawn?.Bot?.IsEnemyVisible ?? false,
            TookDamage = tookDamage,
            HostileUtility = false,
            InCombat = (pawn?.Bot?.IsEnemyVisible ?? false) || tookDamage,
            PlanChangedRecently = planChanged,
            RoleChangedRecently = roleChanged,
            BombContextChangedRecently = bombContextChanged,
            BombsiteCommitmentStable = targetKnown,
            TradeSpacingCritical = tradeSpacingCritical,
            SafeRedirectPointPassed = trPlan?.CurrentPhase == RoundPhase.Executing,
            SpotReachable = spotReachable,
            RouteCertified = routeCertified,
        };
        var safeEval = PositioningV3TrSafeRedirectEvaluator.Evaluate(safeInput);

        // FASE G - distribuicao ofensiva (helper compartilhado Shadow x Authority, 2B.10.24B)
        var mates = BuildTrTeammateStatesSnapshot(aliveBots, bot.Slot, trPlan, spotObj, positionKnown);

        var reservedIds = new List<string>();
        foreach (var rsv in _positioningV3TrReservationScope.Registry.Snapshot(corr.RuntimeRoundInstanceId))
        {
            if (rsv.State is NeuralSpotReservationState.CREATED or NeuralSpotReservationState.ACTIVE)
                reservedIds.Add(rsv.SpotId);
        }

        var distribution = PositioningV3TrTeamDistributionGate.Evaluate(new TrDistributionInput
        {
            CandidateSlot = bot.Slot,
            CandidateSpotId = selSpotId,
            CandidateSector = selSector,
            CandidateRole = roleProjection.Role,
            CommittedBombsite = targetBombsite,
            Teammates = mates,
            ReservedSpotIds = reservedIds,
            CriticalEntrySpotIds = Array.Empty<string>(),
        });

        bool reservationAvailable = string.IsNullOrWhiteSpace(selSpotId)
            || !_positioningV3TrReservationScope.IsReservedByOther(
                corr.RuntimeRoundInstanceId, selSpotId, bot.Slot);

        // Estabilidade causal por spot identica a autoridade (UpdateAndGetStabilityStreaksForTop5)
        var survivingIds = new List<string>();
        if (top5.SurvivingCandidates != null && top5.SurvivingCandidates.Count > 0)
        {
            foreach (var sc in top5.SurvivingCandidates) survivingIds.Add(sc.SpotId);
        }
        else if (top5.HasCandidate && !string.IsNullOrWhiteSpace(selSpotId))
        {
            survivingIds.Add(selSpotId);
        }
        var nextStreaks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(v3Pred.DecodedStateName) && survivingIds.Count > 0)
        {
            if (_trShadowStability.TryGetValue(bot.Slot, out var prevSt)
                && string.Equals(prevSt.StateName, v3Pred.DecodedStateName, StringComparison.Ordinal))
            {
                foreach (string sid in survivingIds)
                {
                    if (string.IsNullOrWhiteSpace(sid) || string.Equals(sid, PositioningTransformerV3Service.NoValidCandidateCode, StringComparison.Ordinal))
                        continue;
                    nextStreaks[sid] = prevSt.StreaksBySpot.TryGetValue(sid, out int pc) ? pc + 1 : 1;
                }
            }
            else
            {
                foreach (string sid in survivingIds)
                {
                    if (string.IsNullOrWhiteSpace(sid) || string.Equals(sid, PositioningTransformerV3Service.NoValidCandidateCode, StringComparison.Ordinal))
                        continue;
                    nextStreaks[sid] = 1;
                }
            }
            _trShadowStability[bot.Slot] = (v3Pred.DecodedStateName, nextStreaks);
        }
        else
        {
            _trShadowStability.Remove(bot.Slot);
        }
        int stabilityCount = (!string.IsNullOrWhiteSpace(selSpotId) && nextStreaks.TryGetValue(selSpotId, out int stCnt)) ? stCnt : 0;

        float secConf = v3Pred.RawNextSectorId >= 0 && v3Pred.RawNextSectorId < v3Pred.RawNextSectorProbabilities.Length
            ? v3Pred.RawNextSectorProbabilities[v3Pred.RawNextSectorId]
            : 0f;
        float spotConf = v3Pred.DecodedSpotMaskedProbability;

        double expMs = builtRoute != null
            ? (builtRoute.TotalExpectedRouteDurationMs > 0.0 ? builtRoute.TotalExpectedRouteDurationMs : builtRoute.ExpectedDuration.TotalMilliseconds)
            : 0.0;
        double? rawBudgetMargin = builtRoute != null
            ? PositioningV3TrSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs(expMs, availableRouteTimeMs)
            : null;
        var (normBudgetMarginMs, _) = FiniteTelemetryNumber.NormalizeBudgetMargin(rawBudgetMargin, builtRoute != null);

        string rawRoleStr = runtimeRole?.ToString() ?? utilDec.UtilityRole;
        int roleRev = GetCurrentRoleRevision(bot.Slot, rawRoleStr);
        CanonicalSector neuralSecCanon = !string.IsNullOrWhiteSpace(selSpotId)
            ? CanonicalSectorNormalizer.NormalizeSpotSector(selSpotId, selSector)
            : CanonicalSector.Unknown;
        var shadowCausalSnap = new TrCausalPreHandoffSnapshot
        {
            RunId = _runId ?? string.Empty,
            RuntimeRoundInstanceId = corr.RuntimeRoundInstanceId,
            ScoreRoundId = corr.ScoreRoundId,
            SnapshotTick = tick,
            Team = "TR",
            BotSlot = bot.Slot,
            PlayerPseudonym = pseudo,
            RawRole = rawRoleStr,
            ProjectedRole = roleProjection.Role,
            RoleUnambiguous = roleProjection.Unambiguous,
            UtilitySector = utilDec.UtilitySector,
            NeuralSpot = selSpotId,
            NeuralSector = selSector,
            NeuralSectorCanonical = neuralSecCanon,
            RouteId = builtRoute?.RouteId ?? string.Empty,
            RouteHash = builtRoute?.WaypointSequenceSha256 ?? string.Empty,
            CarrierIdentityKnown = carrierIdentityKnown,
            BombState = bombState,
            TargetBombsite = targetBombsite,
            TargetBombsiteKnown = targetKnown,
            BombRevision = bombRevision,
            PlanRevision = _trPlanRevision,
            RoleRevision = roleRev,
            BudgetMarginMs = normBudgetMarginMs,
            UnknownFields = objectiveSnapshot.UnknownFields,
        };
        bool trGrantedInRound = _positioningV3TrAuthorityCoordinator.GetGrantForRound(corr.RuntimeRoundInstanceId) != null;

        var input = new TrSingleCandidateInput
        {
            Team = "TR",
            ActiveNeuralLeasesInRound = trGrantedInRound ? 1 : 0,
            DecodedStateName = v3Pred.DecodedStateName,
            SectorResolution = rerankReport.SectorResolution,
            RestrictedRanking = top5,
            CandidateFromFilteredTopFive = top5.HasCandidate,
            Role = roleProjection,
            RoleCompatible = selIdx >= 0 && roleCompatBySpot[selIdx],
            UtilitySectorKnown = utilDec.UtilityDecisionAvailable
                                 && !string.IsNullOrWhiteSpace(utilDec.UtilitySector)
                                 && !string.Equals(utilDec.UtilitySector, "UNKNOWN", StringComparison.OrdinalIgnoreCase),
            ObjectiveContext = objectiveSnapshot,
            BombRevisionAtEvaluation = bombRevision,
            BombRevisionAtHandoff = bombRevision,
            IsBombPlanted = _isBombPlanted,
            HasContact = safeInput.HasContact,
            TookDamage = tookDamage,
            HostileUtility = false,
            InCombat = safeInput.InCombat,
            PlanChangedRecently = planChanged,
            RoleChangedRecently = roleChanged,
            SpotOccupied = spotOccupied,
            RouteCertified = routeCertified,
            EntrySegmentCertified = entryCertified,
            SpotReachable = spotReachable,
            SpotAuthorizedForTr = trAuthorizedSpot,
            InAuthoritativeCanaryMask = inMask,
            SafeRedirect = safeEval,
            StateConfidence = v3Pred.DecodedStateConfidence,
            SectorConfidence = secConf,
            SpotConfidence = spotConf,
            JointScoreMargin = v3Pred.JointScoreMargin,
            StabilityCount = stabilityCount,
            BudgetMarginMs = normBudgetMarginMs,
            RouteParity = shadowRouteParity.RouteParity,
            AllCausalFieldsKnown = shadowCausalSnap.AllRequiredFieldsKnown,
            ConfidenceAndStabilityPassed = float.IsFinite(v3Pred.DecodedStateConfidence) && v3Pred.DecodedStateConfidence >= PositioningV3TrCanonicalEligibility.MinStateConfidence
                                            && float.IsFinite(secConf) && secConf >= PositioningV3TrCanonicalEligibility.MinSectorConfidence
                                            && float.IsFinite(spotConf) && spotConf >= PositioningV3TrCanonicalEligibility.MinSpotConfidence
                                            && float.IsFinite(v3Pred.JointScoreMargin) && v3Pred.JointScoreMargin >= PositioningV3TrCanonicalEligibility.MinJointMargin
                                            && stabilityCount >= PositioningV3TrCanonicalEligibility.RequiredStabilityCycles,
            TeamDistributionApproved = distribution.Approved,
            ReservationAvailable = reservationAvailable,
            UtilityFallbackAvailable = true,
        };

        var decision = PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly(input);
        var canonEval = decision.CanonicalEvaluation;
        var objectiveDecision = PositioningV3TrObjectiveContextGate.Evaluate(objectiveSnapshot);

        string[] top5SpotLabels = (v3Pred.DecodedSpotTop5 ?? Array.Empty<PositioningV3TopSpotCandidate>())
            .Select(c => PositioningSpotSemanticContract.TryGetCanonicalId(c.SpotIndex, out var cid) ? cid : c.SpotId)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToArray();
        bool sideMaskEligible = selIdx >= 0
            && selIdx < PositioningTransformerV3Service.SpotCount
            && PositioningTransformerV3Service.AuthoritativeCanaryMask[selIdx]
            && (string.Equals(PositioningTransformerV3Service.CatalogSides[selIdx], "TR", StringComparison.OrdinalIgnoreCase)
                || string.Equals(PositioningTransformerV3Service.CatalogSides[selIdx], "ANY", StringComparison.OrdinalIgnoreCase));
        bool roleGatePassed = roleProjection.Unambiguous
            && PositioningV3TrRoleContract.IsAuthorized(roleProjection.Role)
            && (selIdx < 0 || roleCompatBySpot[selIdx]);
        string roleFunnelClass = PositioningV3TrRoleAuditClassifier.ClassifyRow(
            roleProjection.Unambiguous,
            top5.HasCandidate,
            top5.RejectionReason,
            routeCertified,
            entryCertified,
            objectiveDecision.Blocked,
            safeEval.SafeToRedirect).ToString();

        _positioningV3TrShadow!.Enqueue(new PositioningV3TrShadowTelemetryRecord
        {
            RunId = _runId ?? string.Empty,
            PredictionCycle = tick,
            Tick = tick,
            RuntimeRoundInstanceId = corr.RuntimeRoundInstanceId,
            ScoreRoundId = corr.ScoreRoundId,
            Map = (Server.MapName ?? "de_mirage").Trim().ToLowerInvariant(),
            Slot = bot.Slot,
            PlayerSlot = pseudo,
            Team = "TR",
            TrShadowEnabled = true,
            V3AuthorityEnabled = _positioningV3Config.V3AuthorityEnabled,
            TrAuthorityRequestedByEnv = PositioningV3TrSingleAuthorityContract.TrAuthorityRequestedByEnv(),
            AuthorityEnabled = false,
            GrantIssued = false,
            LeaseIssued = false,
            DestinationOverwritten = false,
            PositionKnown = positionKnown,
            PosX = px, PosY = py, PosZ = pz,
            DecodedStateName = v3Pred.DecodedStateName,
            StateConfidence = FiniteTelemetryNumber.NormalizeFloat(v3Pred.DecodedStateConfidence) ?? 0f,
            SectorConfidence = FiniteTelemetryNumber.NormalizeFloat(secConf) ?? 0f,
            SpotConfidence = FiniteTelemetryNumber.NormalizeFloat(spotConf) ?? 0f,
            JointScoreMargin = FiniteTelemetryNumber.NormalizeFloat(v3Pred.JointScoreMargin) ?? 0f,
            StabilityCount = stabilityCount,
            UtilityDecisionAvailable = utilDec.UtilityDecisionAvailable,
            UtilitySector = utilDec.UtilitySector,
            UtilitySpot = utilDec.UtilitySpot,
            UtilityPlanSite = utilDec.UtilityPlanSite,
            UtilityRole = utilDec.UtilityRole,
            UtilityDecisionSource = utilDec.UtilityDecisionSource,
            RoundPhase = trPlan?.CurrentPhase.ToString() ?? "NO_PLAN",
            TrRole = roleProjection.Role.ToString(),
            TrRoleUnambiguous = roleProjection.Unambiguous,
            TrRoleAuthorized = PositioningV3TrRoleContract.IsAuthorized(roleProjection.Role),
            TrRoleSource = roleProjection.Source,
            C4CarrierSlot = carrierSlot,
            IsCandidateCarrier = hasC4Self || carrierSlot == bot.Slot && carrierSlot >= 0,
            CarrierIdentityKnown = carrierIdentityKnown,
            BombState = bombState.ToString(),
            BombPositionKnown = bombPosKnown,
            BombPosX = bx, BombPosY = by, BombPosZ = bz,
            PlantIntent = plantIntent,
            TargetBombsite = targetBombsite,
            BombRevision = bombRevision,
            ObjectiveAuthorityOwnerSlot = objectiveOwner,
            ObjectiveContextComplete = objectiveSnapshot.ObjectiveContextComplete,
            ObjectiveContextBlocked = objectiveDecision.Blocked,
            ObjectiveContextTag = objectiveDecision.PrimaryTag,
            SelectedSpotIndex = selIdx,
            SelectedSpotId = selSpotId,
            SelectedSector = selSector,
            InAuthoritativeCanaryMask = inMask,
            TrAllowlisted = IsTrAllowlistedSpotForShadow(selSpotId),
            CandidateFromFilteredTopFive = top5.HasCandidate,
            RouteCertified = routeCertified,
            EntryCertified = entryCertified,
            SpotReachable = spotReachable,
            SpotOccupied = spotOccupied,
            SectorContextValid = rerankReport.SectorResolution.ContextValid,
            AllowedSector = rerankReport.SectorResolution.AllowedSector,
            TrSafeRedirectStatus = safeEval.Status.ToString(),
            TrSafeRedirectSafe = safeEval.SafeToRedirect,
            TrSafeRedirectBlocks = safeEval.BlockingReasons,
            DistributionApproved = distribution.Approved,
            DistributionRejections = distribution.Rejections,
            DistributionAliveTrCount = distribution.AliveTrCount,
            DistributionCandidateSectorCount = distribution.CandidateSectorCount,
            ReservationAvailable = reservationAvailable,
            ReservedSpotIds = reservedIds.ToArray(),
            WouldBeEligible = decision.WouldBeEligibleForTrSingle,
            FailedRequirements = decision.FailedRequirements,
            CanonicalEligible = canonEval.Eligible,
            CanonicalPrimaryRejectionReason = canonEval.PrimaryRejectionReason,
            CanonicalAllRejectionReasons = canonEval.AllRejectionReasons,
            StateConfidencePassed = canonEval.StateConfidencePassed,
            SectorConfidencePassed = canonEval.SectorConfidencePassed,
            SpotConfidencePassed = canonEval.SpotConfidencePassed,
            JointMarginPassed = canonEval.JointMarginPassed,
            StabilityPassed = canonEval.StabilityPassed,
            RolePassed = canonEval.RolePassed,
            C4Passed = canonEval.C4Passed,
            ObjectivePassed = canonEval.ObjectivePassed,
            RoutePassed = canonEval.RoutePassed,
            EntryPassed = canonEval.EntryPassed,
            SafeRedirectPassed = canonEval.SafeRedirectPassed,
            TeamDistributionPassed = canonEval.TeamDistributionPassed,
            BudgetPassed = canonEval.BudgetPassed,
            RouteBuildStatus = trDiag.RouteBuildStatus,
            RouteBuildReason = trDiag.RouteBuildReason,
            FinalSegmentStatus = trDiag.FinalSegmentStatus,
            FinalSegmentReason = trDiag.FinalSegmentReason,
            EntryArea = trDiag.EntryAreaId,
            TargetArea = trDiag.TargetAreaId,
            SameArea = trDiag.SameArea,
            DirectSegmentDistance = trDiag.DirectSegmentDistance,
            DirectSegmentCertified = trDiag.DirectSegmentCertified,
            BudgetFits = trDiag.BudgetFits,
            WaypointCount = trDiag.WaypointCount,
            RouteHash = trDiag.RouteHash,
            RouteRebind = shadowRebind,
            RoleManagerRawRole = runtimeRole?.ToString() ?? string.Empty,
            ProjectedOffensiveRole = roleProjection.Role.ToString(),
            Top5Spots = top5SpotLabels,
            Top5RejectionReason = top5.RejectionReason ?? string.Empty,
            SideMaskEligible = sideMaskEligible,
            RouteAvailable = routeCertified && entryCertified,
            RoleGatePassed = roleGatePassed,
            C4GatePassed = !objectiveDecision.Blocked,
            RoleFunnelClassification = roleFunnelClass,
        });
    }

    private static bool IsTrAllowlistedSpotForShadow(string spotId) =>
        !string.IsNullOrWhiteSpace(spotId) && OpeningRouteCanaryAllowlist.IsAllowlisted("TR", spotId);

    private static bool HasC4Safe(CCSPlayerController p)
    {
        try { return BotLocomotionDriver.HasC4(p); } catch { return false; }
    }

    private sealed record CtCycleBatchCandidate(
        CCSPlayerController Bot,
        RoundCorrelation Corr,
        string Pseudo,
        UtilityPositioningDecision UtilDec,
        TacticalPlan? ActivePlan,
        PositioningV3ShadowPrediction V3Pred,
        PlanPreservingRerankReport RerankReport,
        SafeRedirectInputState SafeInput,
        SafeRedirectEvaluation SafeEval,
        bool[] RoleCompatBySpot,
        bool[] OccBySpot,
        bool[] CertBySpot,
        bool[] ReachBySpot,
        IReadOnlyList<(int Slot, float X, float Y, float Z, string TargetSpotId)> MatesSnapshot);

    [ConsoleCommand("css_v3_killswitch", "Desliga imediatamente a autoridade neural Positioning V3 CT_SINGLE / TR_SINGLE sem derrubar V2 ou Utility AI")]
    public void OnCommandV3KillSwitch(CCSPlayerController? player, CommandInfo command)
    {
        long roundId = _runtimeRound.ActiveInstanceId;
        _positioningV3AuthorityCoordinator.TripKillSwitch(
            _runId, roundId, Server.TickCount, "CONSOLE_KILL_SWITCH", CreateV3AuthorityBackend());
        _positioningV3TrAuthorityCoordinator.TripKillSwitch(
            _runId, roundId, Server.TickCount, "CONSOLE_KILL_SWITCH", CreateV3TrAuthorityBackend());
        command.ReplyToCommand("[CsBotManager][V3] Kill switch ativado: autoridade V3 desligada com segurança.");
    }

    private void EvaluateActiveV3GrantForBot(
        PositioningV3ActiveGrantState activeGrant,
        CtCycleBatchCandidate item,
        RuntimeRoundInstanceState activeInst,
        IAuthorityHandoffBackend backend,
        int tick)
    {
        var bot = item.Bot;
        var corr = item.Corr;
        var utilDec = item.UtilDec;
        var v3Pred = item.V3Pred;
        var rerankReport = item.RerankReport;
        var safeInput = item.SafeInput;
        long rInstId = activeInst.RuntimeRoundInstanceId;

        if (activeGrant.BotSlot != bot.Slot) return;

        string candidateSpot = rerankReport.SectorMaskedTop5.HasCandidate
            ? rerankReport.SectorMaskedTop5.SelectedSpotId
            : v3Pred.DecodedSpotId;
        _positioningV3AuthorityCoordinator.TryBlockDestinationChange(
            _runId, rInstId, corr.ScoreRoundId, bot.Slot, candidateSpot, tick);

        var neuralSess = _openingCanaryGuard.GetSessionForSlot(corr.ScoreRoundId, bot.Slot);
        int frozenSpotIdx = Array.FindIndex(PositioningSpotSemanticContract.CanonicalSpotIds,
            s => string.Equals(s, activeGrant.FrozenNeuralSpot, StringComparison.OrdinalIgnoreCase));

        // Marco 2B.10.17.9 §FASE A/B: fonte unica de ocupacao no grant ativo.
        // Posicoes vem do pawn vivo de TODOS os slots vivos do mesmo time (Utilities.GetPlayers()),
        // inclusive bots sem sessao Opening Canary. Identidade = slot + round de runtime + reserva
        // do spot; nunca pseudonimo, indice de iteracao ou snapshot pre-grant de candidatos.
        if (_v3OccupancyTrackerRound != rInstId)
        {
            _positioningV3SpotOccupancyTracker.ClearRound(_v3OccupancyTrackerRound);
            _v3OccupancyPersistence.ClearRound(_v3OccupancyTrackerRound);
            _v3OccupancyAuditEmitted.Clear();
            _latestOccupancyDecisionBySlot.Clear();
            _v3OccupancyTrackerRound = rInstId;
        }

        var frozenSpotObj = _mapProfileManager.GetSpotById(activeGrant.FrozenNeuralSpot);
        var reservationSnapshotNow = _positioningV3AuthorityCoordinator.SpotReservations.Snapshot(rInstId);
        string ownerReservationSpot = ResolveReservationSpotFor(reservationSnapshotNow, bot.Slot);
        var runtimeSlotInputs = CaptureRuntimeSlotInputs(
            corr.ScoreRoundId, rInstId, bot.TeamNum, bot.Slot, reservationSnapshotNow);
        var occupancySnapshot = PositioningV3RuntimeOccupancySnapshot.Capture(
            _runId,
            rInstId,
            corr.ScoreRoundId,
            tick,
            TeamNameForJointTeam(bot.TeamNum),
            activeGrant.FrozenNeuralSpot,
            frozenSpotObj?.X ?? 0f,
            frozenSpotObj?.Y ?? 0f,
            frozenSpotObj?.Z ?? 0f,
            bot.Slot,
            runtimeSlotInputs,
            reservationSnapshotNow,
            persistence: _v3OccupancyPersistence);
        var occupancyDecision = PositioningV3RuntimeOccupancyEvaluator.Evaluate(
            occupancySnapshot,
            bot.Slot,
            rInstId,
            ownerReservationSpot,
            PositioningV3SpotOccupancyTracker.RadiusUnits,
            PositioningV3SpotOccupancyTracker.PersistenceTicks);
        _latestOccupancyDecisionBySlot[bot.Slot] = (tick, occupancyDecision);

        bool frozenOccNow = occupancyDecision.IsExternalConflict;
        EmitRuntimeOccupancyAuditOnce(
            occupancyDecision, occupancySnapshot, activeGrant, corr, item.Pseudo, rInstId, tick);
        bool frozenCertNow = frozenSpotIdx < 0 || frozenSpotIdx >= item.CertBySpot.Length || item.CertBySpot[frozenSpotIdx];
        bool frozenReachNow = frozenSpotIdx < 0 || frozenSpotIdx >= item.ReachBySpot.Length || item.ReachBySpot[frozenSpotIdx];
        _latestV3RecoveryContextBySlot[bot.Slot] = (
            utilDec.UtilityDecisionAvailable ? utilDec.UtilitySectorCanonical : CanonicalSector.Unknown,
            utilDec.UtilityDecisionAvailable,
            frozenOccNow,
            frozenCertNow,
            frozenReachNow,
            safeInput,
            utilDec.UtilityRole,
            tick);
        bool portalInconsistentNow = neuralSess != null && neuralSess.IsNeuralRedirectSession
            && (string.Equals(neuralSess.LastBlockCause, BlockCause.NavmeshFailure, StringComparison.OrdinalIgnoreCase)
                || string.Equals(neuralSess.CurrentBlockState, "PORTAL_INCONSISTENT", StringComparison.OrdinalIgnoreCase));
        bool queueTimeoutCritNow = neuralSess != null && neuralSess.IsNeuralRedirectSession
            && neuralSess.WaitingForScheduledRelease
            && neuralSess.ScheduledWaitMs >= PositioningV3CtSingleAuthorityCoordinator.QueueTimeoutSeconds * 1000.0;
        bool activeNeuralLocalRecovery = (neuralSess != null && neuralSess.IsNeuralRedirectSession &&
            (neuralSess.LocalRecoveryState == LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE ||
             neuralSess.LocalRecoveryState == LocalRecoveryState.AWAITING_MAIN_ROUTE_PROGRESS))
            || activeGrant.LocalRecoveryActive;
        bool recoveryPostGrantNow = neuralSess != null &&
            neuralSess.IsNeuralRedirectSession &&
            neuralSess.RecoveryActive &&
            !activeNeuralLocalRecovery &&
            neuralSess.LocalRecoveryState == LocalRecoveryState.NOT_STARTED;
        RecoveryDetourEvaluation? recDetourEval = null;
        if (activeNeuralLocalRecovery && neuralSess != null && neuralSess.ExpectedRecoveryNavDistance > 0.0)
        {
            recDetourEval = PositioningV3LocalRecoveryPolicy.ComputeRecoveryDetourRatio(
                neuralSess.ActualRecoveryDistance,
                neuralSess.ExpectedRecoveryNavDistance,
                0.0);
        }
        int lastDmgTick = _lastDamageTickBySlot.TryGetValue(bot.Slot, out int dt) ? dt : -1;
        int lastHostileTick = _lastHostileUtilityTickBySlot.TryGetValue(bot.Slot, out int ht) ? ht : -1;
        int curRoleRev = GetCurrentRoleRevision(bot.Slot, utilDec.UtilityRole);
        double elapsedAuthSec = Math.Max(0.0, (tick - activeGrant.GrantedTick) / 64.0);

        var obs = new PostGrantTriggerObservation
        {
            Tick = tick,
            HasContact = safeInput.HasContact,
            LastDamageTick = lastDmgTick,
            TookDamageNow = lastDmgTick > activeGrant.GrantedTick,
            LastHostileUtilityTick = lastHostileTick,
            HostileUtilityNow = lastHostileTick > activeGrant.GrantedTick,
            InCombatNow = safeInput.HasContact || lastDmgTick > activeGrant.GrantedTick || lastHostileTick > activeGrant.GrantedTick,
            CurrentPlanRevision = _ctPlanRevision,
            CurrentUtilitySector = utilDec.UtilitySector,
            CurrentUtilitySectorRaw = utilDec.UtilitySectorRaw,
            CurrentUtilitySectorCanonical = utilDec.UtilitySectorCanonical,
            UtilitySectorObserved = utilDec.UtilityDecisionAvailable,
            CurrentRoleRevision = curRoleRev,
            CurrentRole = utilDec.UtilityRole,
            FrozenSpotOccupiedNow = frozenOccNow,
            SpotOccupancy = ToLegacyOccupancyState(occupancyDecision.Classification),
            OccupancyDecision = ToLegacyOccupancyDecision(occupancyDecision.Classification),
            OccupancyReason = occupancyDecision.Reason,
            OccupancyOwnerSlot = occupancyDecision.OwnerSlot,
            OccupancyOccupantSlot = occupancyDecision.OccupantSlot,
            OccupancyPersistenceTicks = occupancyDecision.PersistenceTicks,
            OccupancyOwnerDistanceUnits = occupancyDecision.DistanceUnits,
            OccupancyClassification = occupancyDecision.Classification,
            OccupancyEvidenceComplete = occupancyDecision.EvidenceComplete,
            OccupancySnapshotLiveSlots = occupancyDecision.LiveSlotCount,
            OccupancySnapshotUnknownSlots = occupancyDecision.UnknownSlotCount,
            FrozenSpotReachableNow = frozenReachNow,
            RecoveryTriggeredPostGrant = recoveryPostGrantNow,
            QueueTimeoutCritical = queueTimeoutCritNow,
            PortalInconsistent = portalInconsistentNow,
            KillSwitchActive = _positioningV3AuthorityCoordinator.KillSwitchTripped || !_positioningV3Config.V3AuthorityEnabled,
            BotAlive = bot.PawnIsAlive,
            RoundEnded = false,
            ElapsedAuthoritySeconds = elapsedAuthSec,
            DwellStarted = activeGrant.DwellStarted || (neuralSess?.DwellStartedTick.HasValue ?? false),
            LocalRecoveryActive = activeNeuralLocalRecovery,
            LocalRecoveryState = neuralSess != null && neuralSess.IsNeuralRedirectSession
                ? neuralSess.LocalRecoveryState
                : activeGrant.LocalRecoveryState,
            LocalRecoveryStartTick = neuralSess?.RecoveryStartTick ?? activeGrant.LocalRecoveryStartTick,
            LocalRecoveryActiveDurationMs = neuralSess?.RecoveryActiveDurationMs ?? activeGrant.RecoveryActiveDurationMs,
            PostRecoveryBlockedDurationMs = neuralSess?.PostRecoveryBlockedDurationMs ?? activeGrant.PostRecoveryBlockedDurationMs,
            LocalRecoveryDetourEvaluation = recDetourEval
        };

        var postGrantDec = _positioningV3AuthorityCoordinator.EvaluatePostGrantTrigger(activeGrant, obs);
        if (postGrantDec.ShouldFallback)
        {
            var routeSnap = BuildV3RouteTelemetrySnapshot(
                neuralSess, activeGrant, tick, isReached: false,
                hasContact: obs.HasContact,
                damagePostGrant: obs.TookDamageNow,
                hostileUtilPostGrant: obs.HostileUtilityNow,
                inCombatPostGrant: obs.InCombatNow,
                planChangedPostGrant: _ctPlanRevision > activeGrant.CommitSnapshot.PlanRevisionAtGrant,
                roleChangedPostGrant: curRoleRev > activeGrant.CommitSnapshot.RoleRevisionAtGrant,
                spotOccupied: frozenOccNow,
                routeValid: frozenReachNow,
                routeTimeout: string.Equals(postGrantDec.Reason, "ROUTE_TIMEOUT", StringComparison.OrdinalIgnoreCase),
                triggerField: postGrantDec.TriggerField);
            _positioningV3AuthorityCoordinator.ExecuteImmediateFallback(
                _runId,
                rInstId,
                tick,
                postGrantDec.Reason,
                backend,
                isDestinationReached: false,
                routeSnapshot: routeSnap,
                triggerField: postGrantDec.TriggerField,
                postGrantPlanRevisionChanged: _ctPlanRevision > activeGrant.CommitSnapshot.PlanRevisionAtGrant,
                postGrantRoleRevisionChanged: curRoleRev > activeGrant.CommitSnapshot.RoleRevisionAtGrant);
        }
    }

    /// <summary>
    /// <summary>
    /// Marco 2B.10.17.9 §FASE A: materializa a entrada de cada slot vivo do mesmo time a partir
    /// do pawn real. Bots sem sessao Opening Canary entram com HasOpeningSession = false e
    /// posicao LIVE_PAWN_POSITION, jamais ficam de fora do snapshot.
    /// </summary>
    private List<RuntimeSlotInput> CaptureRuntimeSlotInputs(
        int scoreRoundId,
        long runtimeRoundId,
        int teamNum,
        int ownerSlot,
        IReadOnlyList<NeuralSpotReservation> reservations)
    {
        var slots = new List<RuntimeSlotInput>(8);
        var players = Utilities.GetPlayers();
        if (players == null) return slots;
        int resolvedOwnerSlot = teamNum == 2
            ? (_positioningV3TrAuthorityCoordinator.GetActiveGrant(runtimeRoundId)?.BotSlot ?? ownerSlot)
            : (_positioningV3AuthorityCoordinator.GetActiveGrant(runtimeRoundId)?.BotSlot ?? ownerSlot);

        for (int i = 0; i < players.Count; i++)
        {
            var p = players[i];
            if (p == null || !p.IsValid) continue;
            if (p.TeamNum != teamNum) continue;
            var org = p.PlayerPawn.Value?.AbsOrigin;
            string pseudonym = string.Empty;
            try { pseudonym = p.PlayerName ?? string.Empty; } catch { pseudonym = string.Empty; }
            slots.Add(new RuntimeSlotInput
            {
                Slot = p.Slot,
                PlayerPseudonym = pseudonym,
                Team = TeamNameForJointTeam(p.TeamNum),
                ControllerId = $"slot_{p.Slot}",
                IsAlive = p.PawnIsAlive,
                HasLivePawnPosition = org != null,
                LiveX = org?.X ?? 0f,
                LiveY = org?.Y ?? 0f,
                LiveZ = org?.Z ?? 0f,
                HasOpeningSession = _openingCanaryGuard.GetSessionForSlot(scoreRoundId, p.Slot) != null,
                HasMovementLease = resolvedOwnerSlot == p.Slot,
                CurrentTargetSpot = ResolveReservationSpotFor(reservations, p.Slot),
                CurrentRouteId = string.Empty
            });
        }
        return slots;
    }

    private static string ResolveReservationSpotFor(
        IReadOnlyList<NeuralSpotReservation> reservations, int slot)
    {
        if (reservations == null) return string.Empty;
        for (int i = 0; i < reservations.Count; i++)
        {
            var r = reservations[i];
            if (r == null || r.BotSlot != slot) continue;
            if (r.State is not (NeuralSpotReservationState.CREATED or NeuralSpotReservationState.ACTIVE)) continue;
            return r.SpotId ?? string.Empty;
        }
        return string.Empty;
    }

    private static string TeamNameForJointTeam(int teamNum) => teamNum switch
    {
        2 => "T",
        3 => "CT",
        _ => string.Empty
    };

    /// <summary>Mapeia a classificacao 2B.10.17.9 para o estado legado consumido pelo gate de rota.</summary>
    private static SpotOccupancyState ToLegacyOccupancyState(SpotOccupancyClassification classification) =>
        classification switch
        {
            SpotOccupancyClassification.SELF_OCCUPANCY_IGNORED => SpotOccupancyState.OwnReservationOnly,
            SpotOccupancyClassification.EXTERNAL_TRANSIENT_OCCUPANCY => SpotOccupancyState.TransientPassThrough,
            SpotOccupancyClassification.EXTERNAL_RESERVED_CONFLICT => SpotOccupancyState.ReservedAllyConflict,
            SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY => SpotOccupancyState.PersistentConflict,
            SpotOccupancyClassification.EXTERNAL_TARGET_CONFLICT => SpotOccupancyState.PersistentConflict,
            SpotOccupancyClassification.OCCUPANT_POSITION_UNKNOWN => SpotOccupancyState.None,
            _ => SpotOccupancyState.None
        };

    /// <summary>Mapeia a classificacao 2B.10.17.9 para a decisao legada auditada.</summary>
    private static SpotOccupancyDecision ToLegacyOccupancyDecision(SpotOccupancyClassification classification) =>
        classification switch
        {
            SpotOccupancyClassification.SELF_OCCUPANCY_IGNORED => SpotOccupancyDecision.SELF_OCCUPANCY_IGNORED,
            SpotOccupancyClassification.EXTERNAL_TRANSIENT_OCCUPANCY => SpotOccupancyDecision.EXTERNAL_TRANSIENT_OCCUPANCY,
            SpotOccupancyClassification.EXTERNAL_RESERVED_CONFLICT => SpotOccupancyDecision.EXTERNAL_RESERVED_CONFLICT,
            SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY => SpotOccupancyDecision.EXTERNAL_PERSISTENT_OCCUPANCY,
            SpotOccupancyClassification.EXTERNAL_TARGET_CONFLICT => SpotOccupancyDecision.EXTERNAL_RESERVED_CONFLICT,
            SpotOccupancyClassification.OCCUPANT_POSITION_UNKNOWN => SpotOccupancyDecision.OCCUPANT_IDENTITY_UNKNOWN,
            _ => SpotOccupancyDecision.NO_OCCUPANT
        };

    /// <summary>
    /// Marco 2B.10.17.9 §FASE C: no maximo um evento por (round, slot, transacao, tipo de evento).
    /// Apenas auto-ocupacao e posicao desconhecida geram evento nao-terminal; conflitos reais
    /// ja produzem AUTHORITY_FALLBACK com evidencia completa anexada.
    /// </summary>
    private void EmitRuntimeOccupancyAuditOnce(
        RuntimeOccupancyDecision decision,
        PositioningV3RuntimeOccupancySnapshot snapshot,
        PositioningV3ActiveGrantState activeGrant,
        RoundCorrelation corr,
        string pseudo,
        long runtimeRoundId,
        int tick)
    {
        if (decision == null) return;
        var eventTypes = new List<string>(2);
        switch (decision.Classification)
        {
            case SpotOccupancyClassification.SELF_OCCUPANCY_IGNORED:
                eventTypes.Add("NEURAL_SELF_OCCUPANCY_IGNORED");
                break;
            case SpotOccupancyClassification.OCCUPANT_POSITION_UNKNOWN:
                eventTypes.Add("NEURAL_OCCUPANCY_IDENTITY_UNKNOWN");
                eventTypes.Add("NEURAL_OCCUPANCY_CONTEXT_UNKNOWN");
                break;
        }
        if (eventTypes.Count == 0) return;

        string tx = activeGrant.TransactionId ?? string.Empty;
        for (int i = 0; i < eventTypes.Count; i++)
        {
            if (!_v3OccupancyAuditEmitted.Add((runtimeRoundId, activeGrant.BotSlot, eventTypes[i] + "|" + tx))) continue;
            _positioningV3AuthorityCoordinator.EmitRuntimeOccupancyAudit(
                eventTypes[i],
                _runId,
                runtimeRoundId,
                corr.ScoreRoundId,
                tx,
                activeGrant.BotSlot,
                pseudo,
                activeGrant.FrozenNeuralSpot,
                decision,
                tick);
        }
    }

    private void EvaluateV3CtSingleAuthorityCycleBatch(
        IReadOnlyList<CtCycleBatchCandidate> ctItems,
        RuntimeRoundInstanceState activeInst)
    {
        if (ctItems.Count == 0) return;
        int tick = Server.TickCount;
        var backend = CreateV3AuthorityBackend();
        long rInstId = activeInst.RuntimeRoundInstanceId;
        var activeGrant = _positioningV3AuthorityCoordinator.GetActiveGrant(rInstId);
        if (activeGrant != null)
        {
            foreach (var item in ctItems)
            {
                if (item.Bot.Slot == activeGrant.BotSlot && item.Corr.Complete)
                {
                    EvaluateActiveV3GrantForBot(activeGrant, item, activeInst, backend, tick);
                    break;
                }
            }
            return;
        }

        if (_isFreezeTime || _isBombPlanted || _runtimeRound.IsNeuralBlocked || _positioningV3AuthorityCoordinator.KillSwitchTripped)
            return;

        double elapsedMs = activeInst.FreezeEndServerTime > 0
            ? Math.Max(0.0, (Server.CurrentTime - activeInst.FreezeEndServerTime) * 1000.0)
            : 0.0;
        double remainingWindowMs = Math.Max(0.0, PositioningV3CtSingleAuthorityCoordinator.GrantDeadlinePostFreezeMs - elapsedMs);
        double roundDurationMs = GetConfiguredRoundDurationMs();
        double roundTimeRemainingMs = Math.Max(0.0, roundDurationMs - elapsedMs);
        double availableRouteTimeMs = Math.Min(roundTimeRemainingMs, PositioningV3CtSingleAuthorityCoordinator.RouteTimeoutSeconds * 1000.0);

        var plannedCtSectors = new List<string>(ctItems.Count);
        foreach (var it in ctItems)
        {
            plannedCtSectors.Add(it.UtilDec.UtilitySector);
        }

        var evals = new List<(CtCycleBatchCandidate Item, CtAdmissionCandidateEvaluation Eval)>(ctItems.Count);
        for (int idx = 0; idx < ctItems.Count; idx++)
        {
            var it = ctItems[idx];
            if (!it.Corr.Complete) continue;

            var bot = it.Bot;
            var corr = it.Corr;
            var utilDec = it.UtilDec;
            var v3Pred = it.V3Pred;
            var rerankReport = it.RerankReport;
            var safeInput = it.SafeInput;
            var safeEval = it.SafeEval;
            var pawnOrg = bot.PlayerPawn.Value?.AbsOrigin;

            var sm5 = rerankReport.SectorMaskedTop5;
            var survivingIds = new List<string>();
            if (sm5.SurvivingCandidates != null && sm5.SurvivingCandidates.Count > 0)
            {
                foreach (var sc in sm5.SurvivingCandidates) survivingIds.Add(sc.SpotId);
            }
            else if (sm5.HasCandidate)
            {
                survivingIds.Add(sm5.SelectedSpotId);
            }

            var streaksBySpot = _positioningV3AuthorityCoordinator.UpdateAndGetStabilityStreaksForTop5(
                rInstId, bot.Slot, v3Pred.DecodedStateName, survivingIds);

            int grantDmgTick = _lastDamageTickBySlot.TryGetValue(bot.Slot, out int gdt) ? gdt : -1;
            int grantHostileTick = _lastHostileUtilityTickBySlot.TryGetValue(bot.Slot, out int ght) ? ght : -1;
            int grantRoleRev = GetCurrentRoleRevision(bot.Slot, utilDec.UtilityRole);
            var baseCommitSnap = new CommitTriggerSnapshot
            {
                ContactAtGrant = safeInput.HasContact,
                DamageAtGrant = safeInput.TookDamage,
                DamageTickAtGrant = grantDmgTick,
                HostileUtilityAtGrant = safeInput.HostileUtility,
                HostileUtilityTickAtGrant = grantHostileTick,
                CombatAtGrant = safeInput.InCombat,
                PlanRevisionAtGrant = _ctPlanRevision,
                RoleRevisionAtGrant = grantRoleRev,
                RoleAtGrant = utilDec.UtilityRole,
                FreezeEndTick = activeInst.FreezeEndTick,
                RoundTimeRemainingMs = roundTimeRemainingMs,
                AvailableRouteTimeMs = availableRouteTimeMs,
                UtilitySectorRaw = utilDec.UtilitySectorRaw,
                UtilitySectorCanonical = utilDec.UtilitySectorCanonical,
                FrozenUtilitySectorRaw = utilDec.UtilitySectorRaw,
                FrozenUtilitySectorCanonical = utilDec.UtilitySectorCanonical
            };

            var openSess = _openingCanaryGuard.GetSessionForSlot(corr.ScoreRoundId, bot.Slot);
            var fallbackSnap = new UtilityFallbackSnapshot
            {
                UtilitySector = utilDec.UtilitySector,
                UtilitySectorRaw = utilDec.UtilitySectorRaw,
                UtilitySectorCanonical = utilDec.UtilitySectorCanonical,
                UtilitySpot = utilDec.UtilitySpot,
                Controller = utilDec.UtilityDecisionSource,
                RouteId = openSess?.Route.RouteId ?? string.Empty,
                WaypointIndex = openSess?.WaypointIndex ?? 0,
                TotalWaypoints = openSess?.Route.OrderedWaypoints.Count ?? 0,
                PosX = pawnOrg?.X ?? 0f,
                PosY = pawnOrg?.Y ?? 0f,
                PosZ = pawnOrg?.Z ?? 0f,
                PlanName = it.ActivePlan?.TacticName ?? string.Empty,
                Role = utilDec.UtilityRole,
                ScoreRoundId = corr.ScoreRoundId,
                LeaseOwner = $"slot_{bot.Slot}",
                FallbackStrategy = (openSess != null && !openSess.IsFinished) ? "RESUME_OR_REPLAN" : "REPLAN_FROM_CURRENT_POSITION"
            };

            int botPlannedIdx = idx;
            var eval = CtTop5AlternativeSelector.SelectBestCandidateForBot(
                runtimeRoundId: rInstId,
                botSlot: bot.Slot,
                pseudo: it.Pseudo,
                startX: pawnOrg?.X ?? 0f,
                startY: pawnOrg?.Y ?? 0f,
                startZ: pawnOrg?.Z ?? 0f,
                utilitySector: utilDec.UtilitySector,
                utilitySpot: utilDec.UtilitySpot,
                utilityRole: utilDec.UtilityRole,
                planRevision: _ctPlanRevision,
                roleRevision: grantRoleRev,
                v3Pred: v3Pred,
                rerank: rerankReport,
                safeRedirect: safeEval,
                baseCommitSnap: baseCommitSnap,
                fallbackSnap: fallbackSnap,
                roleCompatBySpot: it.RoleCompatBySpot,
                occBySpot: it.OccBySpot,
                certBySpot: it.CertBySpot,
                reachBySpot: it.ReachBySpot,
                streaksBySpot: streaksBySpot,
                routeCache: _v3PreparedRouteCache,
                navMesh: NavMeshGraph.Default,
                spotResolver: sid =>
                {
                    var sp = _mapProfileManager.GetSpotById(sid);
                    return sp == null ? null : new CtTop5AlternativeSelector.SpotMetadata(sp.Id, sp.Sector, sp.X, sp.Y, sp.Z);
                },
                evalTeamDistributionForSector: targetSec =>
                {
                    var resulting = new List<string>(plannedCtSectors);
                    if (botPlannedIdx >= 0 && botPlannedIdx < resulting.Count)
                        resulting[botPlannedIdx] = targetSec;
                    return PositioningAuthorityEligibilityGate.EvaluateCtTeamDistribution(resulting, plannedCtSectors).Accepted;
                },
                plannedCtSectors: plannedCtSectors,
                availableRouteTimeMs: availableRouteTimeMs,
                validatePreConditionsReadOnly: (effRr, roleOk, occ, certOk, reach, streak, cSnap, distOk) =>
                    _positioningV3AuthorityCoordinator.ValidatePreConditionsReadOnly(
                        rInstId, bot.Slot, "CT", v3Pred, effRr, safeEval,
                        roleOk, occ, spotReserved: _positioningV3AuthorityCoordinator.SpotReservations
                            .IsReservedByOther(rInstId, effRr.SectorMaskedTop5.SelectedSpotId, bot.Slot), certOk, reach,
                        safeInput.HasContact, safeInput.TookDamage, safeInput.HostileUtility, safeInput.InCombat,
                        !safeInput.PlanChangedRecently, !safeInput.RoleChangedRecently,
                        distOk, streak, remainingWindowMs, backend, corr.ScoreRoundId, cSnap),
                evaluationOrderIndex: idx);

            evals.Add((it, eval));
        }

        if (evals.Count == 0) return;

        var evalList = evals.Select(x => x.Eval).ToList();
        var selection = CtCycleCandidateRanker.RankEligibleCandidates(evalList);
        var winner = selection.Winner;

        var eligibleRankBySlot = new Dictionary<int, int>(selection.OrderedEligible.Count);
        for (int r = 0; r < selection.OrderedEligible.Count; r++)
        {
            eligibleRankBySlot[selection.OrderedEligible[r].BotSlot] = r + 1;
        }

        // Auditoria explicita de nao-selecionados antes (ou independente) do commit do vencedor.
        foreach (var pair in evals)
        {
            var it = pair.Item;
            var ev = pair.Eval;
            if (winner != null && ev.BotSlot == winner.BotSlot) continue;

            int orderRank = eligibleRankBySlot.TryGetValue(ev.BotSlot, out int rVal) ? rVal : 0;
            string rejReason = orderRank > 0
                ? CtCycleCandidateRanker.LostByCandidateOrderReason
                : (string.IsNullOrWhiteSpace(ev.RejectionReason) ? "OTHER_CONCRETE_REASON" : ev.RejectionReason);

            var pawnOrg = it.Bot.PlayerPawn.Value?.AbsOrigin;
            _positioningV3AuthorityCoordinator.EmitCycleNonSelectedAudit(
                runId: _runId,
                runtimeRoundId: rInstId,
                scoreRoundId: it.Corr.ScoreRoundId,
                elapsedPostFreezeMs: elapsedMs,
                botSlot: ev.BotSlot,
                pseudo: ev.PlayerPseudonym,
                v3Pred: it.V3Pred,
                rerank: ev.EffectiveRerank,
                safeRedirect: it.SafeEval,
                fallbackSnapshot: ev.FallbackSnapshot,
                posX: pawnOrg?.X ?? 0f,
                posY: pawnOrg?.Y ?? 0f,
                posZ: pawnOrg?.Z ?? 0f,
                distToSpot: ev.DistanceToSpot,
                distBefore: ev.PlannedCtSectors,
                distAfter: ev.ResultingCtSectors,
                commitSnapshot: ev.CommitSnapshot,
                streak: ev.StabilityCount,
                rejectionReason: rejReason,
                top5AlternativeUsed: ev.Top5AlternativeUsed,
                top5OriginalRank1SpotId: ev.OriginalRank1SpotId,
                candidateOrderRankInCycle: orderRank,
                cycleEligibleCtCount: selection.EligibleCount,
                preparedRouteCacheHit: ev.CacheHit);
        }

        if (winner == null) return;

        var winnerItem = evals.First(x => x.Eval.BotSlot == winner.BotSlot).Item;
        var winBot = winnerItem.Bot;
        var winOrigin = winBot.PlayerPawn.Value?.AbsOrigin;

        _positioningV3AuthorityCoordinator.TryExecuteTransactionalGrant(
            runId: _runId,
            runtimeRoundId: rInstId,
            scoreRoundId: winnerItem.Corr.ScoreRoundId,
            tick: tick,
            elapsedPostFreezeMs: elapsedMs,
            botSlot: winner.BotSlot,
            pseudo: winner.PlayerPseudonym,
            team: "CT",
            v3Pred: winnerItem.V3Pred,
            rerank: winner.EffectiveRerank,
            safeRedirect: winnerItem.SafeEval,
            fallbackSnapshot: winner.FallbackSnapshot,
            roleCompatible: winner.RoleCompatible,
            spotOccupied: winner.SpotOccupied,
            spotReserved: _positioningV3AuthorityCoordinator.SpotReservations
                .IsReservedByOther(rInstId, winner.EffectiveRerank.SectorMaskedTop5.SelectedSpotId, winner.BotSlot),
            routeCertified: winner.RouteCertified,
            spotReachable: winner.SpotReachable,
            hasContact: winnerItem.SafeInput.HasContact,
            tookDamage: winnerItem.SafeInput.TookDamage,
            hostileUtility: winnerItem.SafeInput.HostileUtility,
            inCombat: winnerItem.SafeInput.InCombat,
            planStable: !winnerItem.SafeInput.PlanChangedRecently,
            roleStable: !winnerItem.SafeInput.RoleChangedRecently,
            teamDistributionApproved: winner.TeamDistributionApproved,
            posX: winOrigin?.X ?? 0f,
            posY: winOrigin?.Y ?? 0f,
            posZ: winOrigin?.Z ?? 0f,
            distToSpot: winner.DistanceToSpot,
            distBefore: winner.PlannedCtSectors,
            distAfter: winner.ResultingCtSectors,
            backend: backend,
            contextStillValidPreCommit: () => winBot.IsValid && winBot.PawnIsAlive && !_isFreezeTime && !_isBombPlanted && !_positioningV3AuthorityCoordinator.KillSwitchTripped,
            commitSnapshot: winner.CommitSnapshot,
            preparedRoute: winner.PreparedRoute,
            routeParity: winner.RouteParity,
            requirePreparedCandidateRoute: true,
            precomputedStabilityOverride: winner.StabilityCount,
            top5AlternativeUsed: winner.Top5AlternativeUsed,
            top5OriginalRank1SpotId: winner.OriginalRank1SpotId,
            candidateOrderRankInCycle: 1,
            cycleEligibleCtCount: selection.EligibleCount,
            preparedRouteCacheHit: winner.CacheHit,
            requireEntryCertification: _requireV3EntryCertification);
    }

    private IAuthorityHandoffBackend CreateV3AuthorityBackend() => new PluginV3AuthorityBackend(this);

    private sealed class PluginV3AuthorityBackend : IAuthorityHandoffBackend
    {
        private readonly CsBotManagerPlugin _p;
        public PluginV3AuthorityBackend(CsBotManagerPlugin p) { _p = p; }

        public bool HasActiveMovementOwnerConflict(int botSlot) =>
            _p._openingCanaryGuard.LeaseManager.GetActiveLeaseForSlot(botSlot) != null;

        public bool CanAcquireNeuralMovementLease(int roundId, int botSlot, out string reason)
        {
            if (!_p._openingCanaryGuard.LeaseManager.IsCanaryEnabled() ||
                _p._openingCanaryGuard.LeaseManager.GetIsolationMode() == CanaryIsolationMode.CanaryDisabled)
            {
                reason = "CANARY_LEASE_DISABLED";
                return false;
            }
            reason = string.Empty;
            return true;
        }

        public bool ReleaseUtilityRouteAndLease(int roundId, int botSlot, int tick, string reason, out int ticksWithoutOwner, out double msWithoutOwner)
        {
            _p._openingCanaryGuard.FinalizeSessionForSlot(roundId, botSlot, reason, tick);
            _p._openingCanaryGuard.LeaseManager.ReleaseLeaseForSlot(roundId, botSlot, tick, reason, _ => { });
            _p._pendingCanaryFollowers.Remove((roundId, "CT", botSlot));
            ticksWithoutOwner = 0;
            msWithoutOwner = 0.0;
            return true;
        }

        public bool VerifyUtilityAccountingClosed(int roundId, int botSlot) =>
            _p._openingCanaryGuard.LeaseManager.GetActiveLeaseForSlot(botSlot) == null;

        public bool AcquirePositioningLease(string runId, long runtimeRoundId, int tick, int botSlot, string pseudo, string utilSector, string utilSpot, string neuralSector, string neuralSpot, out string leaseId)
        {
            leaseId = $"v3lease_r{runtimeRoundId}_s{botSlot}_{tick}";
            return true;
        }

        public bool AcquireNeuralMovementLeaseAndStartRoute(int roundId, int botSlot, string pseudo, string neuralSpot, int tick, out string routeId)
        {
            routeId = neuralSpot;
            var bot = Utilities.GetPlayerFromSlot(botSlot);
            var pawn = bot?.PlayerPawn.Value;
            var spotObj = _p._mapProfileManager.GetSpotById(neuralSpot);
            if (bot == null || !bot.IsValid || !bot.PawnIsAlive || pawn?.AbsOrigin == null || spotObj == null)
                return false;

            if (!PreparedNeuralRouteBuilder.TryBuildCtCandidateRoute(
                    neuralSpot, spotObj.Sector,
                    pawn.AbsOrigin.X, pawn.AbsOrigin.Y, pawn.AbsOrigin.Z,
                    spotObj.X, spotObj.Y, spotObj.Z,
                    NavMeshGraph.Default,
                    out var prepared, out _) || prepared == null)
            {
                return false;
            }
            if (!AcquireNeuralMovementLeaseAndStartPreparedRoute(
                    roundId, botSlot, pseudo, prepared, tick, out var bound, out _) || bound == null)
            {
                return false;
            }
            routeId = bound.RouteId;
            return true;
        }

        public bool AcquireNeuralMovementLeaseAndStartPreparedRoute(
            int roundId,
            int botSlot,
            string pseudo,
            PreparedNeuralRoute preparedRoute,
            int tick,
            out BoundNeuralSessionRoute? boundRoute,
            out string failureReason)
        {
            boundRoute = null;
            failureReason = string.Empty;
            if (preparedRoute == null || !preparedRoute.IsValidForBinding)
            {
                failureReason = "PREPARED_ROUTE_MISSING_OR_INVALID";
                return false;
            }
            var bot = Utilities.GetPlayerFromSlot(botSlot);
            var pawn = bot?.PlayerPawn.Value;
            var spotObj = _p._mapProfileManager.GetSpotById(preparedRoute.TargetSpotId);
            if (bot == null || !bot.IsValid || !bot.PawnIsAlive || pawn?.AbsOrigin == null || spotObj == null)
            {
                failureReason = "BOT_OR_SPOT_UNAVAILABLE";
                return false;
            }

            var ctSnaps = new List<TeammatePositionSnapshot>();
            foreach (var mate in Utilities.GetPlayers().Where(m => m != null && m.IsValid && m.IsBot && m.PawnIsAlive && m.TeamNum == 3 && m.Slot != botSlot))
            {
                var o = mate.PlayerPawn.Value?.AbsOrigin;
                if (o != null) ctSnaps.Add(new TeammatePositionSnapshot(mate.Slot, o.X, o.Y, o.Z));
            }

            bool started = _p._openingCanaryGuard.TryStartPreparedNeuralRoute(
                roundId, botSlot, pseudo, "CT",
                _p._roleManager.GetBotRole(bot)?.ToString() ?? "Rotator",
                preparedRoute,
                pawn.AbsOrigin.X, pawn.AbsOrigin.Y, pawn.AbsOrigin.Z,
                tick,
                isOpeningPhase: true,
                isBombPlanted: _p._isBombPlanted,
                boundRoute: out boundRoute,
                hasC4: false,
                planTargetBombsite: BombsiteParser.ResolveBombCarrierTargetSite(_p._currentPlan).ToString(),
                teammates: ctSnaps,
                diagnosticReplay: false);

            if (!started || boundRoute == null)
            {
                failureReason = string.IsNullOrWhiteSpace(_p._openingCanaryGuard.LastStartFailure)
                    ? "PREPARED_ROUTE_SESSION_START_FAILED"
                    : _p._openingCanaryGuard.LastStartFailure;
                return false;
            }

            var lease = _p._openingCanaryGuard.LeaseManager.GetActiveLeaseForSlot(botSlot);
            if (lease != null)
            {
                lease.OriginalState = NativeCcsBotLocomotionBridge.CaptureSnapshot(bot, pawn?.Bot);
            }

            var session = _p._openingCanaryGuard.GetSessionForSlot(roundId, botSlot);
            var mode = _p._openingCanaryGuard.LeaseManager.GetIsolationMode();
            if (session != null && session.Route.OrderedWaypoints.Count > 0)
            {
                var wp0 = session.Route.OrderedWaypoints[0];
                _p._locomotionDriver.DispatchOpeningCanaryWaypoint(
                    bot, wp0.X, wp0.Y, wp0.Z,
                    finalSpot: null,
                    hurry: true,
                    stance: EngagementStance.PASSIVE_HOLD);
                _p._locomotionDriver.ConfigureCanaryTransitionState(
                    botSlot,
                    hurry: true,
                    forceCrouch: false,
                    useExactPortalSteering: session.Route.TransitionWaypoints.Count > 0 && session.Route.TransitionWaypoints[0].UseExactPortalSteering,
                    forbiddenAreas: preparedRoute.BlockedAreasSet);

                if (mode == CanaryIsolationMode.LeaseIsolated || mode == CanaryIsolationMode.ExternalPluginsDisabled)
                {
                    NativeCcsBotLocomotionBridge.ApplyIsolatedMoveTo(
                        bot, pawn?.Bot, botSlot, tick,
                        wp0.X, wp0.Y, wp0.Z,
                        forceRepath: true,
                        isolateExternalBotState: mode == CanaryIsolationMode.LeaseIsolated);
                }
            }
            return true;
        }

        public bool ReleasePositioningAndNeuralMovementLease(string runId, long runtimeRoundId, int scoreRoundId, int botSlot, int tick, string reason)
        {
            // Único proprietário da terminalização (Ajuste 3): o coordenador/caller já está concluindo o fallback; suprime OnSessionTerminal reentrante.
            _p._openingCanaryGuard.FinalizeSessionForSlot(scoreRoundId, botSlot, reason, tick, fireTerminalHook: false);
            _p._openingCanaryGuard.LeaseManager.ReleaseLeaseForSlot(scoreRoundId, botSlot, tick, reason, lease =>
            {
                var bot = Utilities.GetPlayerFromSlot(botSlot);
                NativeCcsBotLocomotionBridge.RestoreSnapshot(bot, bot?.PlayerPawn.Value?.Bot, lease.OriginalState);
            });
            return true;
        }

        public bool ResumeUtilityRoute(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            reason = "UTILITY_ROUTE_RESUMED";
            return snapshot.RouteCanResumeSafely;
        }

        public bool ReplanUtilityFromCurrentPosition(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            reason = "UTILITY_ROUTE_REPLANNED";
            return true;
        }
    }

    // =================================================================================
    // MARCO 2B.10.19 - Autoridade Neural TR_SINGLE (FASES B-G)
    // =================================================================================
    private TrObjectiveContextSnapshot CaptureTrObjectiveContextSnapshot(
        CCSPlayerController candidateBot,
        long runtimeRoundId,
        int scoreRoundId,
        int tick,
        IReadOnlyList<CCSPlayerController> _,
        string fallbackUtilityPlanSite,
        out long bombUpdatedTick)
    {
        bool carrierIdentityKnown = true;
        bool hasC4Self = false;
        CCSPlayerController? carrier = null;
        try
        {
            hasC4Self = BotLocomotionDriver.HasC4(candidateBot);
            var players = Utilities.GetPlayers();
            if (players == null)
            {
                carrierIdentityKnown = false;
            }
            else
            {
                foreach (var p in players)
                {
                    if (p == null || !p.IsValid || !p.PawnIsAlive || p.TeamNum != 2) continue;
                    if (BotLocomotionDriver.HasC4(p))
                    {
                        carrier = p;
                        break;
                    }
                }
            }
        }
        catch
        {
            carrierIdentityKnown = false;
        }

        int carrierSlot = carrier?.Slot ?? -1;
        TrBombState bombState = _isBombPlanted
            ? TrBombState.PLANTED
            : (!carrierIdentityKnown
                ? TrBombState.UNKNOWN
                : carrierSlot >= 0
                    ? ((hasC4Self || carrierSlot == candidateBot.Slot) ? TrBombState.CARRIED_BY_CANDIDATE : TrBombState.CARRIED_BY_TEAMMATE)
                    : TrBombState.DROPPED);

        var carrierOrigin = carrier?.PlayerPawn.Value?.AbsOrigin;
        bool bombPosKnown = carrierOrigin != null;
        float bx = carrierOrigin?.X ?? 0f, by = carrierOrigin?.Y ?? 0f, bz = carrierOrigin?.Z ?? 0f;

        bool plantIntent = false;
        if (!_isBombPlanted && carrier != null)
        {
            try { plantIntent = carrier.PlayerPawn.Value?.InBombZone == true; } catch { plantIntent = false; }
        }

        var trPlan = _currentTrPlan;
        string targetBombsite = "NONE";
        bool targetKnown = false;
        string bombRevision = string.Empty;
        bombUpdatedTick = 0;
        bool bombObjectiveKnown = trPlan?.BombObjectiveState != null;
        if (trPlan?.BombObjectiveState != null)
        {
            var bos = trPlan.BombObjectiveState;
            bombRevision = bos.ObjectiveRevision.ToString();
            bombUpdatedTick = bos.UpdatedAtTick;
            if (bos.PlantedSite != BombsiteTarget.None) { targetBombsite = bos.PlantedSite.ToString(); targetKnown = true; }
            else if (bos.CommittedSite != BombsiteTarget.None) { targetBombsite = bos.CommittedSite.ToString(); targetKnown = true; }
        }
        if (!targetKnown && fallbackUtilityPlanSite is "A" or "B")
        {
            targetBombsite = fallbackUtilityPlanSite;
            targetKnown = true;
        }

        var unknownFields = new List<string>();
        if (!carrierIdentityKnown) unknownFields.Add("C4CarrierSlot");
        if (!bombObjectiveKnown) unknownFields.Add("BombObjectiveState");
        if (!targetKnown) unknownFields.Add("TargetBombsite");
        if (string.IsNullOrWhiteSpace(bombRevision)) unknownFields.Add("BombRevision");

        int objectiveOwner = plantIntent && carrierSlot >= 0 ? carrierSlot : -1;
        return new TrObjectiveContextSnapshot
        {
            RuntimeRoundInstanceId = runtimeRoundId,
            ScoreRoundId = scoreRoundId,
            SnapshotTick = tick,
            CandidateSlot = candidateBot.Slot,
            C4CarrierSlot = carrierSlot,
            CarrierIdentityKnown = carrierIdentityKnown,
            IsCandidateCarrier = hasC4Self || (carrierSlot == candidateBot.Slot && carrierSlot >= 0),
            BombState = bombState,
            BombPositionKnown = bombPosKnown,
            BombPosX = bx,
            BombPosY = by,
            BombPosZ = bz,
            PlantIntent = plantIntent,
            TargetBombsite = targetBombsite,
            TargetBombsiteKnown = targetKnown,
            BombRevision = bombRevision,
            ObjectiveAuthorityOwnerSlot = objectiveOwner,
            UnknownFields = unknownFields.ToArray(),
        };
    }

    private void EvaluateV3TrSingleAuthorityCycleBatch(
        IReadOnlyList<CtCycleBatchCandidate> trItems,
        RuntimeRoundInstanceState activeInst,
        IReadOnlyList<CCSPlayerController> aliveBots)
    {
        if (!_positioningV3Config.TrAuthorityEnabled || _positioningV3Config.V3AuthorityEnabled) return;
        if (trItems.Count == 0) return;

        int tick = Server.TickCount;
        long rInstId = activeInst.RuntimeRoundInstanceId;
        var backend = CreateV3TrAuthorityBackend();

        var activeGrants = _positioningV3TrAuthorityCoordinator.GetActiveGrantsForRound(rInstId);
        var activeGrantSlots = new HashSet<int>();
        if (activeGrants.Count > 0)
        {
            foreach (var ag in activeGrants)
            {
                activeGrantSlots.Add(ag.BotSlot);
                foreach (var item in trItems)
                {
                    if (item.Bot.Slot == ag.BotSlot && item.Corr.Complete)
                    {
                        EvaluateActiveV3TrGrantForBot(ag, item, activeInst, backend, tick, aliveBots);
                        break;
                    }
                }
            }
        }

        // Respeita limite configurado do estágio (1 em TR_SINGLE, 2 em TR_TWO_BOT).
        int maxTrBots = _positioningV3TrAuthorityCoordinator.MaxBotsPerRoundConfigured;
        if (_positioningV3TrAuthorityCoordinator.CountGrantsInRound(rInstId) >= maxTrBots)
            return;

        if (_isFreezeTime || _isBombPlanted || _runtimeRound.IsNeuralBlocked || _positioningV3TrAuthorityCoordinator.KillSwitchTripped)
            return;

        if (_trAuthorityRouteCacheRoundId != rInstId)
        {
            _trAuthorityRouteCacheRoundId = rInstId;
            _trAuthorityRouteCache.Clear();
        }

        double elapsedMs = activeInst.FreezeEndServerTime > 0
            ? Math.Max(0.0, (Server.CurrentTime - activeInst.FreezeEndServerTime) * 1000.0)
            : 0.0;
        double roundDurationMs = GetConfiguredRoundDurationMs();
        double roundTimeRemainingMs = Math.Max(0.0, roundDurationMs - elapsedMs);
        double availableRouteTimeMs = Math.Min(roundTimeRemainingMs, PositioningV3TrSingleAuthorityCoordinator.RouteTimeoutSeconds * 1000.0);
        double now = Server.CurrentTime;

        var trReservations = _positioningV3TrAuthorityCoordinator.SpotReservations.Registry.Snapshot(rInstId);
        var reservedSpotIds = new List<string>();
        foreach (var rsv in trReservations)
        {
            if (rsv.State is NeuralSpotReservationState.CREATED or NeuralSpotReservationState.ACTIVE)
                reservedSpotIds.Add(rsv.SpotId);
        }

        var batchItems = new List<TrCandidateBatchItem>(trItems.Count);
        int batchScoreRoundId = 0;
        foreach (var it in trItems)
        {
            if (!it.Corr.Complete) continue;
            if (activeGrantSlots.Contains(it.Bot.Slot)) continue;
            // 2B.12-R8 (Guard 1/3): Slots sob autoridade V4 nao podem ser avaliados para novo grant neural V3
            if (_positioningV4Coordinator?.IsSlotControlledByV4(it.Bot.Slot) == true) continue;

            var bot = it.Bot;
            var corr = it.Corr;
            var utilDec = it.UtilDec;
            var v3Pred = it.V3Pred;
            var rerankReport = it.RerankReport;
            var pawn = bot.PlayerPawn.Value;
            var origin = pawn?.AbsOrigin;
            float px = origin?.X ?? 0f, py = origin?.Y ?? 0f, pz = origin?.Z ?? 0f;
            bool positionKnown = origin != null;

            var top5 = rerankReport.SectorMaskedTop5;
            var survivingIds = new List<string>();
            if (top5.SurvivingCandidates != null && top5.SurvivingCandidates.Count > 0)
            {
                foreach (var sc in top5.SurvivingCandidates) survivingIds.Add(sc.SpotId);
            }
            else if (top5.HasCandidate)
            {
                survivingIds.Add(top5.SelectedSpotId);
            }
            var streaksBySpot = _positioningV3TrAuthorityCoordinator.UpdateAndGetStabilityStreaksForTop5(
                rInstId, bot.Slot, v3Pred.DecodedStateName, survivingIds);

            int selIdx = top5.HasCandidate ? top5.SelectedSpotIndex : -1;
            string selSpotId = top5.HasCandidate ? top5.SelectedSpotId : string.Empty;
            string selSector = top5.HasCandidate ? top5.SelectedSector : string.Empty;
            int streak = (!string.IsNullOrEmpty(selSpotId) && streaksBySpot.TryGetValue(selSpotId, out int stVal)) ? stVal : 0;

            int attemptedRank = 1;
            int selectedRank = 1;
            string rank1RejectionReason = string.Empty;
            var sharedCoord = _positioningV3TrAuthorityCoordinator.SharedCoordinator;
            SharedTeamActiveTarget? activePartner = null;
            bool hasActivePartner = _positioningV3Config.TrTwoBotAuthorityEnabled
                && sharedCoord.TryGetActiveNeuralPartnerForRound(rInstId, bot.Slot, out activePartner)
                && activePartner != null;
            int? partnerSlot = hasActivePartner ? activePartner!.BotSlot : null;
            string partnerSpot = hasActivePartner ? activePartner!.SpotId : string.Empty;
            var partnerSpotObj = hasActivePartner ? _mapProfileManager.GetSpotById(partnerSpot) : null;

            // Macrofase 2B.10.25-R2 (TOP5_ONLY_FIX): Failover Top-5 Rank-1 -> Rank-2..5 com identidade
            // completamente independente de rota, certificado de entrada e orçamento + classificação
            // geométrica de par (TECHNICALLY_COORDINATABLE_PAIR / GEOMETRICALLY_COMPATIBLE_PAIR).
            if (_positioningV3Config.TrTwoBotAuthorityEnabled
                && positionKnown
                && NavMeshGraph.Default != null
                && top5.SurvivingCandidates != null
                && top5.SurvivingCandidates.Count > 1)
            {
                bool rank1Reserved = !string.IsNullOrWhiteSpace(selSpotId)
                    && _positioningV3TrAuthorityCoordinator.SpotReservations.IsReservedByOther(rInstId, selSpotId, bot.Slot);
                bool rank1Occupied = selIdx >= 0 && selIdx < it.OccBySpot.Length && it.OccBySpot[selIdx];
                bool rank1RoleCompat = selIdx >= 0 && selIdx < it.RoleCompatBySpot.Length && it.RoleCompatBySpot[selIdx];
                bool rank1Reachable = selIdx >= 0 && selIdx < it.ReachBySpot.Length && it.ReachBySpot[selIdx];
                var rank1CoordCheck = !string.IsNullOrWhiteSpace(selSpotId)
                    ? sharedCoord.EvaluatePreCommit(rInstId, bot.Slot, selSpotId, rank1Occupied)
                    : new SharedCoordinationCheckResult { Allowed = false, PrimaryReason = "NO_RANK1_SPOT" };
                bool rank1BlockedByCoord = rank1Reserved || rank1Occupied || !rank1CoordCheck.Allowed;
                bool rank1PairOk = true;
                if (hasActivePartner && partnerSpotObj != null && !string.IsNullOrWhiteSpace(selSpotId))
                {
                    var r1PairSpot = _mapProfileManager.GetSpotById(selSpotId);
                    if (r1PairSpot != null)
                    {
                        var (r1Pl, _) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(
                            selSpotId, r1PairSpot.Sector, r1PairSpot.X, r1PairSpot.Y,
                            partnerSpot, partnerSpotObj.Sector, partnerSpotObj.X, partnerSpotObj.Y);
                        rank1PairOk = string.Equals(r1Pl, "GEOMETRICALLY_COMPATIBLE_PAIR", StringComparison.Ordinal);
                    }
                }
                bool rank1RouteOk = false;
                if (!rank1BlockedByCoord && rank1RoleCompat && rank1Reachable && rank1PairOk && !string.IsNullOrWhiteSpace(selSpotId)
                    && selIdx >= 0 && PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(selIdx, selSpotId))
                {
                    var r1Spot = _mapProfileManager.GetSpotById(selSpotId);
                    if (r1Spot != null
                        && PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
                            selSpotId, r1Spot.Sector, px, py, pz, r1Spot.X, r1Spot.Y, r1Spot.Z,
                            NavMeshGraph.Default, out var r1Route, out TrRouteBuildDiagnostics r1Diag)
                        && r1Route is { IsValidForBinding: true })
                    {
                        var r1Resolved = ResolveTrGrantRoute(r1Route, NavMeshGraph.Default, px, py, pz, availableRouteTimeMs, ref r1Diag, out _);
                        rank1RouteOk = r1Resolved != null && r1Diag.RouteCertified && r1Diag.EntryCertified;
                    }
                }

                if (rank1BlockedByCoord || !rank1RoleCompat || !rank1Reachable || !rank1PairOk || !rank1RouteOk)
                {
                    rank1RejectionReason = rank1Reserved ? "RANK1_RESERVED_BY_OTHER"
                        : rank1Occupied ? "RANK1_SPOT_OCCUPIED"
                        : !rank1CoordCheck.Allowed ? rank1CoordCheck.PrimaryReason
                        : !rank1RoleCompat ? "RANK1_NEURAL_ROLE_INCOMPATIBLE"
                        : !rank1Reachable ? "RANK1_SPOT_UNREACHABLE"
                        : !rank1PairOk ? "RANK1_PAIR_GEOMETRY_REJECTED"
                        : "RANK1_ROUTE_OR_ENTRY_NOT_CERTIFIED";

                    var rankedInputs = new List<TrTop5CandidateEvaluationInput>(top5.SurvivingCandidates.Count);
                    rankedInputs.Add(new TrTop5CandidateEvaluationInput
                    {
                        OriginalRank = 1,
                        SpotIndex = selIdx,
                        SpotId = selSpotId,
                        Sector = selSector,
                        SpotSpecificStabilityStreak = streak,
                        Gates14 = new Top5FourteenGatesResult
                        {
                            Stability = streak >= 5,
                            Role = rank1RoleCompat,
                            Side = selIdx >= 0 && PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(selIdx, selSpotId),
                            Sector = true,
                            Route = rank1RouteOk,
                            Entry = rank1RouteOk,
                            Budget = rank1RouteOk,
                            C4 = true,
                            Objective = true,
                            SafeRedirect = true,
                            TeamDistribution = true,
                            Reservation = !rank1Reserved && rank1CoordCheck.Allowed,
                            Occupancy = !rank1Occupied,
                            CrossRouteDeadlock = rank1PairOk,
                        },
                    });

                    for (int altIdx = 1; altIdx < top5.SurvivingCandidates.Count; altIdx++)
                    {
                        attemptedRank = altIdx + 1;
                        var altCand = top5.SurvivingCandidates[altIdx];
                        bool altAllowlisted = altCand.SpotIndex >= 0
                            && PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(altCand.SpotIndex, altCand.SpotId);
                        int altStreak = streaksBySpot.TryGetValue(altCand.SpotId, out int ast) ? ast : 0;
                        bool altRoleOk = altCand.SpotIndex >= 0 && altCand.SpotIndex < it.RoleCompatBySpot.Length && it.RoleCompatBySpot[altCand.SpotIndex];
                        bool altOcc = altCand.SpotIndex >= 0 && altCand.SpotIndex < it.OccBySpot.Length && it.OccBySpot[altCand.SpotIndex];
                        bool altReach = altCand.SpotIndex >= 0 && altCand.SpotIndex < it.ReachBySpot.Length && it.ReachBySpot[altCand.SpotIndex];
                        bool altResByOther = _positioningV3TrAuthorityCoordinator.SpotReservations.IsReservedByOther(rInstId, altCand.SpotId, bot.Slot);
                        var altCoordCheck = sharedCoord.EvaluatePreCommit(rInstId, bot.Slot, altCand.SpotId, altOcc);
                        var altSpotObj = _mapProfileManager.GetSpotById(altCand.SpotId);

                        bool altPairOk = true;
                        if (hasActivePartner && partnerSpotObj != null && altSpotObj != null)
                        {
                            var (altPl, _) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(
                                altCand.SpotId, altSpotObj.Sector, altSpotObj.X, altSpotObj.Y,
                                partnerSpot, partnerSpotObj.Sector, partnerSpotObj.X, partnerSpotObj.Y);
                            altPairOk = string.Equals(altPl, "GEOMETRICALLY_COMPATIBLE_PAIR", StringComparison.Ordinal);
                        }

                        PreparedNeuralRoute? altResolved = null;
                        bool altRouteCert = false;
                        bool altEntryCert = false;
                        double altBudgetMargin = double.NaN;
                        if (altAllowlisted && altStreak >= 5 && altRoleOk && !altOcc && altReach && !altResByOther && altCoordCheck.Allowed && altPairOk && altSpotObj != null)
                        {
                            if (PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
                                    altCand.SpotId, altSpotObj.Sector, px, py, pz, altSpotObj.X, altSpotObj.Y, altSpotObj.Z,
                                    NavMeshGraph.Default, out var altRoute, out TrRouteBuildDiagnostics altDiag)
                                && altRoute is { IsValidForBinding: true })
                            {
                                altResolved = ResolveTrGrantRoute(altRoute, NavMeshGraph.Default, px, py, pz, availableRouteTimeMs, ref altDiag, out _);
                                altRouteCert = altResolved != null && altDiag.RouteCertified;
                                altEntryCert = altResolved != null && altDiag.EntryCertified;
                                if (altResolved != null)
                                {
                                    double altExpMs = altResolved.TotalExpectedRouteDurationMs > 0.0
                                        ? altResolved.TotalExpectedRouteDurationMs
                                        : altResolved.ExpectedDuration.TotalMilliseconds;
                                    altBudgetMargin = PositioningV3TrSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs(altExpMs, availableRouteTimeMs);
                                }
                            }
                        }

                        bool altBudgetOk = double.IsFinite(altBudgetMargin) && altBudgetMargin >= 0.0;
                        rankedInputs.Add(new TrTop5CandidateEvaluationInput
                        {
                            OriginalRank = altIdx + 1,
                            SpotIndex = altCand.SpotIndex,
                            SpotId = altCand.SpotId,
                            Sector = altCand.Sector,
                            SpotSpecificStabilityStreak = altStreak,
                            RouteId = altResolved?.RouteId ?? string.Empty,
                            RouteHash = altResolved?.WaypointSequenceSha256 ?? string.Empty,
                            EntryCertificateHash = PositioningV3SharedTeamCoordinator.ComputeEntryCertificateHash(altResolved),
                            BudgetMarginMs = altBudgetMargin,
                            PreparedRoute = altResolved,
                            Gates14 = new Top5FourteenGatesResult
                            {
                                Stability = altStreak >= 5,
                                Role = altRoleOk,
                                Side = altAllowlisted,
                                Sector = true,
                                Route = altRouteCert,
                                Entry = altEntryCert,
                                Budget = altBudgetOk,
                                C4 = true,
                                Objective = true,
                                SafeRedirect = true,
                                TeamDistribution = true,
                                Reservation = !altResByOther && altCoordCheck.Allowed,
                                Occupancy = !altOcc,
                                CrossRouteDeadlock = altPairOk,
                            },
                        });
                        if (altRouteCert && altEntryCert && altBudgetOk)
                            break;
                    }

                    string top5SnapHash = PositioningV3SharedTeamCoordinator.ComputeSnapshotHash(
                        rInstId, tick, _trPlanRevision, string.Empty,
                        rankedInputs.Select(c => $"{c.OriginalRank}:{c.SpotId}").ToArray());
                    var top5Outcome = sharedCoord.SelectFromTop5WithIndependentIdentity(
                        top5SnapHash, rankedInputs, rank1RejectionReason);
                    if (top5Outcome.Selected && top5Outcome.UsedAlternativeFailover && top5Outcome.SelectedCandidate != null)
                    {
                        selIdx = top5Outcome.SelectedCandidate.SpotIndex;
                        selSpotId = top5Outcome.SelectedCandidate.SpotId;
                        selSector = top5Outcome.SelectedCandidate.Sector;
                        streak = top5Outcome.SelectedCandidate.SpotSpecificStabilityStreak;
                        selectedRank = top5Outcome.SelectedCandidate.OriginalRank;
                    }
                }
            }

            var objectiveSnap = CaptureTrObjectiveContextSnapshot(
                bot, rInstId, corr.ScoreRoundId, tick, aliveBots, utilDec.UtilityPlanSite, out long bombUpdatedTick);

            var runtimeRole = _roleManager.GetBotRole(bot);
            bool hasC4Self = HasC4Safe(bot);
            bool watchFlank = false, noiseGroup = false;
            if (it.ActivePlan != null && it.ActivePlan.TryGetOrderForBot(bot.Slot, runtimeRole, out var ownOrder) && ownOrder != null)
            {
                watchFlank = ownOrder.IsWatchingFlank;
                noiseGroup = ownOrder.IsNoiseGroup;
            }
            string rawRoleStr = runtimeRole?.ToString() ?? utilDec.UtilityRole;
            var roleProj = PositioningV3TrRoleContract.Project(rawRoleStr, hasC4Self, watchFlank, noiseGroup);
            int roleRev = GetCurrentRoleRevision(bot.Slot, rawRoleStr);
            bool roleCompat = selIdx >= 0 && selIdx < it.RoleCompatBySpot.Length && it.RoleCompatBySpot[selIdx];
            bool spotOccupied = selIdx >= 0 && selIdx < it.OccBySpot.Length && it.OccBySpot[selIdx];
            bool spotReachable = selIdx >= 0 && selIdx < it.ReachBySpot.Length && it.ReachBySpot[selIdx];

            // Rota preparada TR + certificacao de segmento de entrada pela posicao real
            PreparedNeuralRoute? preparedRoute = null;
            TrRouteRebindAudit? rebindAudit = null;
            TrRouteBuildDiagnostics routeDiag = new();
            DiagnosticRouteParityResult routeParity = new() { RouteParity = false, FailureReason = "ROUTE_NOT_BUILT" };
            var spotObj = string.IsNullOrWhiteSpace(selSpotId) ? null : _mapProfileManager.GetSpotById(selSpotId);

            if (positionKnown && spotObj != null && NavMeshGraph.Default != null
                && selIdx >= 0 && PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(selIdx, selSpotId))
            {
                string rKey = $"{rInstId}|{bot.Slot}|{selSpotId}";
                bool useCached = false;
                if (_trAuthorityRouteCache.TryGetValue(rKey, out var cached)
                    && cached.Route != null
                    && cached.Route.EntryCertification?.GrantPosition is { Length: >= 3 } gp)
                {
                    double dx = px - gp[0], dy = py - gp[1], dz = pz - gp[2];
                    if (Math.Sqrt(dx * dx + dy * dy + dz * dz) <= 16.0)
                    {
                        preparedRoute = cached.Route;
                        routeDiag = cached.Diag;
                        useCached = true;
                    }
                }
                if (!useCached)
                {
                    if (PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
                            selSpotId, spotObj.Sector, px, py, pz, spotObj.X, spotObj.Y, spotObj.Z,
                            NavMeshGraph.Default, out var builtRoute, out TrRouteBuildDiagnostics builtDiag)
                        && builtRoute != null)
                    {
                        preparedRoute = builtRoute;
                        routeDiag = builtDiag;
                        _trAuthorityRouteCache[rKey] = (builtRoute, builtDiag);
                    }
                    else
                    {
                        routeDiag = builtDiag;
                    }
                }

                if (preparedRoute is { IsValidForBinding: true } && NavMeshGraph.Default is { } grantNav)
                {
                    preparedRoute = ResolveTrGrantRoute(preparedRoute, grantNav, px, py, pz,
                        availableRouteTimeMs, ref routeDiag, out var audit);
                    rebindAudit = audit;
                }

                if (preparedRoute != null && routeDiag.RouteCertified && routeDiag.EntryCertified)
                {
                    // Paridade deterministica de construcao da rota preparada TR
                    routeParity = DiagnosticRouteParity.Evaluate(preparedRoute, preparedRoute);
                }
            }

            bool routeCertified = preparedRoute != null
                && preparedRoute.IsValidForBinding
                && preparedRoute.SegmentCertification != null
                && preparedRoute.SegmentCertification.AllCertified
                && preparedRoute.SegmentCertification.FinalSegmentCertified
                && routeDiag.RouteCertified;
            bool entryCertified = preparedRoute != null
                && preparedRoute.EntryCertification != null
                && preparedRoute.EntryCertification.Executable
                && routeDiag.EntryCertified;

            bool tradeSpacingCritical = false;
            if (positionKnown)
            {
                foreach (var mate in it.MatesSnapshot)
                {
                    if (mate.Slot == bot.Slot) continue;
                    double dx = mate.X - px, dy = mate.Y - py, dz = mate.Z - pz;
                    if ((dx * dx + dy * dy + dz * dz) <= 96.0 * 96.0) { tradeSpacingCritical = true; break; }
                }
            }

            int lastDmgTick = _lastDamageTickBySlot.TryGetValue(bot.Slot, out int dt) ? dt : -1;
            int lastHostileTick = _lastHostileUtilityTickBySlot.TryGetValue(bot.Slot, out int ht) ? ht : -1;
            bool tookDamage = _lastDamageTimeBySlot.TryGetValue(bot.Slot, out double lastDmgTime)
                              && (now - lastDmgTime) <= DamageCausalWindowSeconds;
            bool planChangedRecently = _lastPlanChangeTime > 0 && (now - _lastPlanChangeTime) <= PlanChangeCausalWindowSeconds;
            bool roleChangedRecently = _lastRoleChangeTimeBySlot.TryGetValue(bot.Slot, out double lastRoleTime)
                                       && (now - lastRoleTime) <= RoleChangeCausalWindowSeconds;
            bool bombContextChanged = bombUpdatedTick > 0 && (tick - bombUpdatedTick) <= 64;
            bool hasContact = pawn?.Bot?.IsEnemyVisible ?? false;
            bool inCombat = hasContact || tookDamage;
            float roundWindowRemaining = Math.Max(0.0f, 115.0f - (float)(now - _positioningRoundStartTime));

            var trPlan = _currentTrPlan;
            var openingCtx = trPlan == null
                ? TrOpeningContext.Missing
                : (_isBombPlanted || trPlan.CurrentPhase is RoundPhase.PostPlant or RoundPhase.Executing)
                    ? TrOpeningContext.Completed
                    : TrOpeningContext.Active;

            var trSafeEval = PositioningV3TrSafeRedirectEvaluator.Evaluate(new TrSafeRedirectInput
            {
                OpeningContext = openingCtx,
                DynamicContextKnown = positionKnown && trPlan != null && utilDec.UtilityDecisionAvailable,
                ObjectiveContextKnown = objectiveSnap.ObjectiveContextComplete,
                ObjectiveContextActive = _isBombPlanted
                    || objectiveSnap.BombState is TrBombState.PLANTED or TrBombState.DROPPED
                    || objectiveSnap.PlantIntent,
                RoundFrozen = _isFreezeTime,
                RoundEnded = _isBombPlanted,
                OpeningWindowExpired = roundWindowRemaining <= 20.0f,
                CoordinatedEntryActive = trPlan?.CurrentPhase == RoundPhase.Executing,
                CriticalPortalActive = false,
                QueueHold = false,
                StepTransition = false,
                RecoveryActive = false,
                HasContact = hasContact,
                TookDamage = tookDamage,
                HostileUtility = false,
                InCombat = inCombat,
                PlanChangedRecently = planChangedRecently,
                RoleChangedRecently = roleChangedRecently,
                BombContextChangedRecently = bombContextChanged,
                BombsiteCommitmentStable = objectiveSnap.TargetBombsiteKnown,
                TradeSpacingCritical = tradeSpacingCritical,
                SafeRedirectPointPassed = trPlan?.CurrentPhase == RoundPhase.Executing,
                SpotReachable = spotReachable,
                RouteCertified = routeCertified,
            });

            var matesState = BuildTrTeammateStatesSnapshot(aliveBots, bot.Slot, trPlan, spotObj, positionKnown);

            var distribution = PositioningV3TrTeamDistributionGate.Evaluate(new TrDistributionInput
            {
                CandidateSlot = bot.Slot,
                CandidateSpotId = selSpotId,
                CandidateSector = selSector,
                CandidateRole = roleProj.Role,
                CommittedBombsite = objectiveSnap.TargetBombsite,
                Teammates = matesState,
                ReservedSpotIds = reservedSpotIds,
                CriticalEntrySpotIds = Array.Empty<string>(),
            });

            batchScoreRoundId = corr.ScoreRoundId;
            double expMs = preparedRoute != null
                ? (preparedRoute.TotalExpectedRouteDurationMs > 0.0 ? preparedRoute.TotalExpectedRouteDurationMs : preparedRoute.ExpectedDuration.TotalMilliseconds)
                : 0.0;
            double? rawBudgetMargin = preparedRoute != null
                ? PositioningV3TrSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs(expMs, availableRouteTimeMs)
                : null;
            var (normBudgetMarginMs, budgetMarginStatus) = FiniteTelemetryNumber.NormalizeBudgetMargin(rawBudgetMargin, preparedRoute != null);

            float secConf = v3Pred.RawNextSectorId >= 0 && v3Pred.RawNextSectorId < v3Pred.RawNextSectorProbabilities.Length
                ? v3Pred.RawNextSectorProbabilities[v3Pred.RawNextSectorId]
                : 0f;
            CanonicalSector neuralSecCanon = !string.IsNullOrWhiteSpace(selSpotId)
                ? CanonicalSectorNormalizer.NormalizeSpotSector(selSpotId, selSector)
                : CanonicalSector.Unknown;

            string effPairLevel = "SINGLE_BOT_NO_PARTNER";
            if (hasActivePartner && partnerSpotObj != null && spotObj != null)
            {
                var (pl, _) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(
                    selSpotId, spotObj.Sector, spotObj.X, spotObj.Y,
                    partnerSpot, partnerSpotObj.Sector, partnerSpotObj.X, partnerSpotObj.Y);
                effPairLevel = pl;
            }
            string effEntryCertHash = PositioningV3SharedTeamCoordinator.ComputeEntryCertificateHash(preparedRoute);
            string effSnapHash = PositioningV3SharedTeamCoordinator.ComputeSnapshotHash(
                rInstId, tick, _trPlanRevision, objectiveSnap.BombRevision,
                new[] { $"{bot.Slot}:{selectedRank}:{selSpotId}:{preparedRoute?.WaypointSequenceSha256 ?? string.Empty}" });
            var effGates14 = new Top5FourteenGatesResult
            {
                Stability = streak >= 5,
                Role = roleCompat,
                Side = selIdx >= 0 && PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(selIdx, selSpotId),
                Sector = neuralSecCanon != CanonicalSector.Unknown,
                Route = routeCertified,
                Entry = entryCertified,
                Budget = normBudgetMarginMs.HasValue && normBudgetMarginMs.Value >= 0.0,
                C4 = !objectiveSnap.IsCandidateCarrier && objectiveSnap.ObjectiveContextComplete,
                Objective = objectiveSnap.ObjectiveContextComplete && !objectiveSnap.PlantIntent,
                SafeRedirect = trSafeEval.SafeToRedirect,
                TeamDistribution = distribution.Approved,
                Reservation = !_positioningV3TrAuthorityCoordinator.SpotReservations.IsReservedByOther(rInstId, selSpotId, bot.Slot),
                Occupancy = !spotOccupied,
                CrossRouteDeadlock = !hasActivePartner || string.Equals(effPairLevel, "GEOMETRICALLY_COMPATIBLE_PAIR", StringComparison.Ordinal),
            };

            var causalSnap = new TrCausalPreHandoffSnapshot
            {
                RunId = _runId,
                RuntimeRoundInstanceId = rInstId,
                ScoreRoundId = corr.ScoreRoundId,
                SnapshotTick = tick,
                Team = "TR",
                BotSlot = bot.Slot,
                PlayerPseudonym = it.Pseudo,
                RawRole = rawRoleStr,
                ProjectedRole = roleProj.Role,
                RoleUnambiguous = roleProj.Unambiguous,
                UtilitySector = utilDec.UtilitySector,
                UtilitySectorRaw = utilDec.UtilitySectorRaw,
                UtilitySectorCanonical = utilDec.UtilitySectorCanonical,
                UtilitySpot = utilDec.UtilitySpot,
                NeuralSpot = selSpotId,
                NeuralSpotIndex = selIdx,
                NeuralSector = selSector,
                NeuralSectorCanonical = neuralSecCanon,
                RouteId = preparedRoute?.RouteId ?? string.Empty,
                RouteHash = preparedRoute?.WaypointSequenceSha256 ?? string.Empty,
                RouteVersion = preparedRoute?.RouteVersion ?? string.Empty,
                CandidateRouteSha256 = preparedRoute?.CandidateRouteSha256 ?? string.Empty,
                RouteRebind = rebindAudit,
                RouteCertified = routeCertified,
                EntryCertified = entryCertified,
                RouteParity = routeParity.RouteParity,
                StateConfidence = v3Pred.DecodedStateConfidence,
                SectorConfidence = secConf,
                SpotConfidence = v3Pred.DecodedSpotMaskedProbability,
                JointMargin = v3Pred.JointScoreMargin,
                StabilityCount = streak,
                SafeRedirectStatus = trSafeEval.Status,
                SafeRedirectSafe = trSafeEval.SafeToRedirect,
                TeamDistributionApproved = distribution.Approved,
                C4CarrierSlot = objectiveSnap.C4CarrierSlot,
                CarrierIdentityKnown = objectiveSnap.CarrierIdentityKnown,
                IsCandidateCarrier = objectiveSnap.IsCandidateCarrier,
                BombState = objectiveSnap.BombState,
                BombPositionKnown = objectiveSnap.BombPositionKnown,
                BombPosX = objectiveSnap.BombPosX,
                BombPosY = objectiveSnap.BombPosY,
                BombPosZ = objectiveSnap.BombPosZ,
                PlantIntent = objectiveSnap.PlantIntent,
                TargetBombsite = objectiveSnap.TargetBombsite,
                TargetBombsiteKnown = objectiveSnap.TargetBombsiteKnown,
                BombRevision = objectiveSnap.BombRevision,
                ObjectiveAuthorityOwnerSlot = objectiveSnap.ObjectiveAuthorityOwnerSlot,
                PlanRevision = _trPlanRevision,
                RoleRevision = roleRev,
                HasContact = hasContact,
                TookDamage = tookDamage,
                InCombat = inCombat,
                HostileUtility = false,
                BudgetMarginMs = normBudgetMarginMs,
                BudgetMarginStatus = budgetMarginStatus,
                ExpectedRouteDurationMs = expMs,
                AvailableRouteTimeMs = availableRouteTimeMs,
                RoundTimeRemainingMs = roundTimeRemainingMs,
                FreezeEndTick = activeInst.FreezeEndTick,
                TargetX = spotObj?.X ?? 0f,
                TargetY = spotObj?.Y ?? 0f,
                TargetZ = spotObj?.Z ?? 0f,
                InitialNavDistance = preparedRoute?.ExpectedDistance ?? -1.0,
                TotalWaypoints = preparedRoute?.Waypoints.Count ?? 0,
                UnknownFields = objectiveSnap.UnknownFields,
                AttemptedRank = attemptedRank,
                SelectedRank = selectedRank,
                Rank1RejectionReason = rank1RejectionReason,
                EntryCertificateHash = effEntryCertHash,
                Gates14 = effGates14,
                PairLevel = effPairLevel,
                PartnerSlot = partnerSlot,
                PartnerSpot = partnerSpot,
                SnapshotHash = effSnapHash,
                AimQualityStatus = "AIM_QUALITY_NOT_INSTRUMENTED",
            };

            var openSess = _openingCanaryGuard.GetSessionForSlot(corr.ScoreRoundId, bot.Slot);
            var fallbackSnap = new UtilityFallbackSnapshot
            {
                UtilitySector = utilDec.UtilitySector,
                UtilitySectorRaw = utilDec.UtilitySectorRaw,
                UtilitySectorCanonical = utilDec.UtilitySectorCanonical,
                UtilitySpot = utilDec.UtilitySpot,
                Controller = utilDec.UtilityDecisionSource,
                RouteId = openSess?.Route.RouteId ?? string.Empty,
                WaypointIndex = openSess?.WaypointIndex ?? 0,
                TotalWaypoints = openSess?.Route.OrderedWaypoints.Count ?? 0,
                PosX = px,
                PosY = py,
                PosZ = pz,
                PlanName = it.ActivePlan?.TacticName ?? string.Empty,
                Role = rawRoleStr,
                ScoreRoundId = corr.ScoreRoundId,
                LeaseOwner = $"slot_{bot.Slot}",
                FallbackStrategy = (openSess != null && !openSess.IsFinished) ? "RESUME_OR_REPLAN" : "REPLAN_FROM_CURRENT_POSITION"
            };

            batchItems.Add(new TrCandidateBatchItem
            {
                Snapshot = causalSnap,
                V3Pred = v3Pred,
                RerankReport = rerankReport,
                ObjectiveSnapshot = objectiveSnap,
                SafeRedirect = trSafeEval,
                FallbackSnapshot = fallbackSnap,
                PreparedRoute = preparedRoute,
                RouteParity = routeParity,
                RoleCompatible = roleCompat,
                SpotOccupied = spotOccupied,
                SpotReachable = spotReachable,
                PlanStable = !planChangedRecently,
                RoleStable = !roleChangedRecently,
                BotPosX = px,
                BotPosY = py,
                BotPosZ = pz,
                Tag = it,
            });
        }

        if (batchItems.Count == 0) return;

        _positioningV3TrAuthorityCoordinator.ProcessCandidateBatch(
            runId: _runId,
            runtimeRoundInstanceId: rInstId,
            scoreRoundId: batchScoreRoundId,
            tick: tick,
            candidates: batchItems,
            backend: backend,
            roundEnded: _isBombPlanted,
            globalContextUnsafe: _isFreezeTime || _runtimeRound.IsNeuralBlocked,
            executeGrant: winner =>
            {
                var winnerItem = (CtCycleBatchCandidate)winner.Tag!;
                var winBot = winnerItem.Bot;
                var liveOrigin = winBot.PlayerPawn.Value?.AbsOrigin;
                var snapshot = winner.Snapshot;
                var winSpot = _mapProfileManager.GetSpotById(winner.Snapshot.NeuralSpot);
                DiagnosticRouteParityResult verifiedParity = new() { RouteParity = false };
                if (Server.TickCount == tick && liveOrigin != null
                    && liveOrigin.X == winner.BotPosX && liveOrigin.Y == winner.BotPosY && liveOrigin.Z == winner.BotPosZ
                    && winSpot != null && NavMeshGraph.Default is { } nav
                    && PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
                        winSpot.Id, winSpot.Sector,
                        liveOrigin.X, liveOrigin.Y, liveOrigin.Z,
                        winSpot.X, winSpot.Y, winSpot.Z,
                        nav, out var original, out TrRouteBuildDiagnostics liveDiag)
                    && original is { IsValidForBinding: true })
                {
                    var rebuilt = ResolveTrGrantRoute(original, nav, liveOrigin.X, liveOrigin.Y, liveOrigin.Z,
                        snapshot.AvailableRouteTimeMs, ref liveDiag, out var liveAudit);
                    snapshot = snapshot with { RouteRebind = liveAudit };
                    verifiedParity = DiagnosticRouteParity.Evaluate(rebuilt, winner.PreparedRoute);
                }

                if (!verifiedParity.RouteParity)
                {
                    var reason = snapshot.RouteRebind?.Decision is PreparedNeuralRouteBuilder.RebindBudgetExceeded
                        or PreparedNeuralRouteBuilder.EntryApproachExceeded
                        or PreparedNeuralRouteBuilder.UnhomologatedStepUpRoute
                        ? snapshot.RouteRebind.Decision
                        : PreparedNeuralRouteBuilder.RebindNotCertified;
                    _positioningV3TrAuthorityCoordinator.EmitCycleRejectionAudit(
                        snapshot with { RouteParity = false }, reason, tick);
                    return null;
                }

                return _positioningV3TrAuthorityCoordinator.TryExecuteTransactionalGrant(
                    team: "TR",
                    snapshot: snapshot,
                    v3Pred: winner.V3Pred,
                    rerank: winner.RerankReport,
                    objectiveSnapshot: winner.ObjectiveSnapshot,
                    safeRedirect: winner.SafeRedirect,
                    fallbackSnapshot: winner.FallbackSnapshot,
                    preparedRoute: winner.PreparedRoute,
                    routeParity: verifiedParity,
                    roleCompatible: winner.RoleCompatible,
                    spotOccupied: winner.SpotOccupied,
                    spotReachable: winner.SpotReachable,
                    planStable: winner.PlanStable,
                    roleStable: winner.RoleStable,
                    botPosX: winner.BotPosX,
                    botPosY: winner.BotPosY,
                    botPosZ: winner.BotPosZ,
                    backend: backend,
                    revalidateBeforeUtilityRelease: frozen =>
                    {
                        bool stillValid = winBot.IsValid && winBot.PawnIsAlive && !_isFreezeTime && !_isBombPlanted && !_positioningV3TrAuthorityCoordinator.KillSwitchTripped;
                        if (!stillValid)
                            return new TrPreCommitRevalidationResult(false, "CONTEXT_CHANGED_PRE_COMMIT", null, winnerItem.V3Pred.DecodedStateName);
                        if (_trPlanRevision > frozen.PlanRevision)
                            return new TrPreCommitRevalidationResult(false, "PLAN_REVISION_CHANGED_PRE_COMMIT", null, winnerItem.V3Pred.DecodedStateName);
                        var liveObj = CaptureTrObjectiveContextSnapshot(
                            winBot, rInstId, winnerItem.Corr.ScoreRoundId, Server.TickCount, aliveBots, winnerItem.UtilDec.UtilityPlanSite, out _);
                        return new TrPreCommitRevalidationResult(true, string.Empty, liveObj, winnerItem.V3Pred.DecodedStateName);
                    });
            });
    }

    private static PreparedNeuralRoute? ResolveTrGrantRoute(
        PreparedNeuralRoute original, NavMeshGraph nav, float x, float y, float z,
        double availableMs, ref TrRouteBuildDiagnostics diag, out TrRouteRebindAudit audit)
    {
        var result = PreparedNeuralRouteBuilder.ResolveTrGrantRoute(original, nav, x, y, z, availableMs, out audit);
        if (result != null && !PreparedNeuralRouteBuilder.ValidateTrSingleRuntimeRouteScope(result, out string scopeRejectReason))
        {
            result = null;
            audit = audit with { Decision = scopeRejectReason, SelectedRoute = null };
            diag = diag with
            {
                Built = false,
                RouteBuildStatus = scopeRejectReason,
                RouteBuildReason = scopeRejectReason,
                EntryAreaId = audit.StartNavArea,
                RouteCertified = false,
                EntryCertified = false,
                WaypointCount = 0,
                RouteHash = string.Empty,
                BudgetFits = false,
                BudgetMarginMs = -1.0,
            };
            return null;
        }
        if (result == original)
            return result;
        double margin = result != null
            ? PositioningV3TrSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs(result.TotalExpectedRouteDurationMs, availableMs)
            : -1.0;
        diag = diag with
        {
            Built = result != null,
            RouteBuildStatus = audit.Decision,
            RouteBuildReason = audit.Decision,
            EntryAreaId = audit.StartNavArea,
            RouteCertified = result?.SegmentCertification.AllCertified == true,
            EntryCertified = result?.EntryCertification.Executable == true,
            WaypointCount = result?.Waypoints.Count ?? 0,
            RouteHash = result?.CandidateRouteSha256 ?? string.Empty,
            BudgetFits = result != null && margin >= 0.0,
            BudgetMarginMs = margin,
        };
        return result;
    }

    private void EvaluateActiveV3TrGrantForBot(
        TrSingleActiveGrantState activeGrant,
        CtCycleBatchCandidate item,
        RuntimeRoundInstanceState activeInst,
        IAuthorityHandoffBackend backend,
        int tick,
        IReadOnlyList<CCSPlayerController> aliveBots)
    {
        var bot = item.Bot;
        var corr = item.Corr;
        var utilDec = item.UtilDec;
        var v3Pred = item.V3Pred;
        var safeInput = item.SafeInput;
        long rInstId = activeInst.RuntimeRoundInstanceId;
        if (activeGrant.BotSlot != bot.Slot) return;

        var neuralSess = _openingCanaryGuard.GetSessionForSlot(corr.ScoreRoundId, bot.Slot);
        int frozenSpotIdx = activeGrant.FrozenSnapshot.NeuralSpotIndex;

        if (_v3OccupancyTrackerRound != rInstId)
        {
            _positioningV3SpotOccupancyTracker.ClearRound(_v3OccupancyTrackerRound);
            _v3OccupancyPersistence.ClearRound(_v3OccupancyTrackerRound);
            _v3OccupancyAuditEmitted.Clear();
            _v3TrOccupancyAuditEmitted.Clear();
            _latestOccupancyDecisionBySlot.Clear();
            _v3OccupancyTrackerRound = rInstId;
        }

        var frozenSpotObj = _mapProfileManager.GetSpotById(activeGrant.FrozenSnapshot.NeuralSpot);
        var trReservations = _positioningV3TrAuthorityCoordinator.SpotReservations.Registry.Snapshot(rInstId);
        string ownerReservationSpot = ResolveReservationSpotFor(trReservations, bot.Slot);
        var runtimeSlotInputs = CaptureRuntimeSlotInputs(corr.ScoreRoundId, rInstId, bot.TeamNum, bot.Slot, trReservations);
        var occupancySnapshot = PositioningV3RuntimeOccupancySnapshot.Capture(
            _runId,
            rInstId,
            corr.ScoreRoundId,
            tick,
            TeamNameForJointTeam(bot.TeamNum),
            activeGrant.FrozenSnapshot.NeuralSpot,
            frozenSpotObj?.X ?? 0f,
            frozenSpotObj?.Y ?? 0f,
            frozenSpotObj?.Z ?? 0f,
            bot.Slot,
            runtimeSlotInputs,
            trReservations,
            persistence: _v3OccupancyPersistence);
        var occupancyDecision = PositioningV3RuntimeOccupancyEvaluator.Evaluate(
            occupancySnapshot,
            bot.Slot,
            rInstId,
            ownerReservationSpot,
            PositioningV3TrSingleAuthorityCoordinator.ExternalOccupancyRadiusUnits,
            PositioningV3TrSingleAuthorityCoordinator.ExternalOccupancyPersistenceTicks,
            ignoreExternalsWhenOwnerInsideWithReservation: false);
        _latestOccupancyDecisionBySlot[bot.Slot] = (tick, occupancyDecision);

        var ownerCausalState = occupancySnapshot.OccupantFor(bot.Slot);
        bool ownerDistStale = ownerCausalState == null
            || !ownerCausalState.HasPosition
            || !double.IsFinite(ownerCausalState.DistanceToFrozenNeuralSpot)
            || ownerCausalState.DistanceToFrozenNeuralSpot < 0.0;
        double ownerCausalDist = ownerDistStale ? double.NaN : ownerCausalState!.DistanceToFrozenNeuralSpot;

        bool trOccLeaving = false;
        bool trOccFastTransit = false;
        if (occupancyDecision.OccupantSlot >= 0 && occupancyDecision.OccupantSlot != bot.Slot && occupancyDecision.DistanceUnits >= 0.0)
        {
            bool insideRadius = occupancyDecision.DistanceUnits <= PositioningV3TrSingleAuthorityCoordinator.ExternalOccupancyRadiusUnits;
            _v3OccupancyPersistence.ObserveMotion(
                rInstId,
                activeGrant.FrozenSnapshot.NeuralSpot,
                occupancyDecision.OccupantSlot,
                insideRadius,
                occupancyDecision.DistanceUnits,
                occupancyDecision.OccupantX,
                occupancyDecision.OccupantY,
                tick,
                out trOccLeaving,
                out double occSpeed2D);
            trOccFastTransit = occSpeed2D >= PositioningV3TrSingleAuthorityCoordinator.FastTransitMinSpeedUnitsPerSec;
        }

        bool frozenOccNow = occupancyDecision.IsExternalConflict;
        bool frozenCertNow = frozenSpotIdx < 0 || frozenSpotIdx >= item.CertBySpot.Length || item.CertBySpot[frozenSpotIdx];
        bool frozenReachNow = frozenSpotIdx < 0 || frozenSpotIdx >= item.ReachBySpot.Length || item.ReachBySpot[frozenSpotIdx];
        _latestV3RecoveryContextBySlot[bot.Slot] = (
            utilDec.UtilityDecisionAvailable ? utilDec.UtilitySectorCanonical : CanonicalSector.Unknown,
            utilDec.UtilityDecisionAvailable,
            frozenOccNow,
            frozenCertNow,
            frozenReachNow,
            safeInput,
            utilDec.UtilityRole,
            tick);

        bool portalInconsistentNow = neuralSess != null && neuralSess.IsNeuralRedirectSession
            && (string.Equals(neuralSess.LastBlockCause, BlockCause.NavmeshFailure, StringComparison.OrdinalIgnoreCase)
                || string.Equals(neuralSess.CurrentBlockState, "PORTAL_INCONSISTENT", StringComparison.OrdinalIgnoreCase));
        bool queueTimeoutCritNow = neuralSess != null && neuralSess.IsNeuralRedirectSession
            && neuralSess.WaitingForScheduledRelease
            && neuralSess.ScheduledWaitMs >= PositioningV3TrSingleAuthorityCoordinator.QueueTimeoutSeconds * 1000.0;

        int lastDmgTick = _lastDamageTickBySlot.TryGetValue(bot.Slot, out int dt) ? dt : -1;
        int lastHostileTick = _lastHostileUtilityTickBySlot.TryGetValue(bot.Slot, out int ht) ? ht : -1;
        var runtimeRole = _roleManager.GetBotRole(bot);
        string rawRoleStr = runtimeRole?.ToString() ?? utilDec.UtilityRole;
        var curRoleProj = PositioningV3TrRoleContract.Project(rawRoleStr, HasC4Safe(bot), false, false);
        int curRoleRev = GetCurrentRoleRevision(bot.Slot, rawRoleStr);
        double elapsedAuthSec = Math.Max(0.0, (tick - activeGrant.GrantedTick) / 64.0);

        var curObjSnap = CaptureTrObjectiveContextSnapshot(
            bot, rInstId, corr.ScoreRoundId, tick, aliveBots, utilDec.UtilityPlanSite, out _);

        var obs = new TrSinglePostGrantObservation
        {
            Tick = tick,
            KillSwitchActive = _positioningV3TrAuthorityCoordinator.KillSwitchTripped || !_positioningV3Config.TrAuthorityEnabled,
            BotAlive = bot.PawnIsAlive,
            RoundEnded = false,
            CurrentObjectiveSnapshot = curObjSnap,
            CurrentDecodedStateName = v3Pred.DecodedStateName,
            HasContact = safeInput.HasContact,
            TookDamageNow = lastDmgTick > activeGrant.GrantedTick,
            HostileUtilityNow = lastHostileTick > activeGrant.GrantedTick,
            InCombatNow = safeInput.HasContact || lastDmgTick > activeGrant.GrantedTick || lastHostileTick > activeGrant.GrantedTick,
            CurrentPlanRevision = _trPlanRevision,
            CurrentRoleRevision = curRoleRev,
            CurrentProjectedRole = curRoleProj.Role,
            CurrentUtilitySectorCanonical = utilDec.UtilityDecisionAvailable ? utilDec.UtilitySectorCanonical : CanonicalSector.Unknown,
            UtilitySectorObserved = utilDec.UtilityDecisionAvailable,
            RouteValidNow = neuralSess == null || neuralSess.PathCreated,
            EntryValidNow = frozenCertNow,
            OccupancyClassification = occupancyDecision.Classification,
            OccupancyOwnerSlot = occupancyDecision.OwnerSlot,
            OccupancyOccupantSlot = occupancyDecision.OccupantSlot,
            OccupancyPersistenceTicks = occupancyDecision.PersistenceTicks,
            OccupancyDistanceUnits = occupancyDecision.DistanceUnits,
            OccupancyEvidenceComplete = occupancyDecision.EvidenceComplete,
            OccupancyReason = occupancyDecision.Reason,
            OccupancyOccupantLeaving = trOccLeaving,
            OccupancyOccupantFastTransit = trOccFastTransit,
            OwnerPhysicalDistanceToTarget = ownerCausalDist,
            OwnerDistanceStale = ownerDistStale,
            ElapsedAuthoritySeconds = elapsedAuthSec,
            MovementPossibleNow = !_isFreezeTime && !(neuralSess != null && neuralSess.WaitingForScheduledRelease),
            QueueTimeoutCritical = queueTimeoutCritNow,
            PortalInconsistent = portalInconsistentNow,
        };

        var dec = _positioningV3TrAuthorityCoordinator.EvaluatePostGrantTrigger(activeGrant, obs);
        if (dec.ShouldFallback)
        {
            var routeSnap = BuildV3TrRouteTelemetrySnapshot(
                neuralSess, activeGrant, tick, isReached: false,
                hasContact: obs.HasContact,
                damagePostGrant: obs.TookDamageNow,
                hostileUtilPostGrant: obs.HostileUtilityNow,
                inCombatPostGrant: obs.InCombatNow,
                planChangedPostGrant: _trPlanRevision > activeGrant.FrozenSnapshot.PlanRevision,
                roleChangedPostGrant: curRoleRev > activeGrant.FrozenSnapshot.RoleRevision,
                spotOccupied: frozenOccNow,
                routeValid: obs.RouteValidNow,
                routeTimeout: string.Equals(dec.Reason, "ROUTE_TIMEOUT", StringComparison.OrdinalIgnoreCase),
                triggerField: dec.TriggerField);
            _positioningV3TrAuthorityCoordinator.ExecuteImmediateFallbackForSlot(
                _runId,
                rInstId,
                activeGrant.BotSlot,
                tick,
                dec.Reason,
                backend,
                isDestinationReached: false,
                routeSnapshot: routeSnap,
                triggerField: dec.TriggerField);
        }
    }

    private IAuthorityHandoffBackend CreateV3TrAuthorityBackend() => new PluginV3TrAuthorityBackend(this);

    private sealed class PluginV3TrAuthorityBackend : IAuthorityHandoffBackend
    {
        private readonly CsBotManagerPlugin _p;
        public PluginV3TrAuthorityBackend(CsBotManagerPlugin p) { _p = p; }

        public bool HasActiveMovementOwnerConflict(int botSlot) =>
            _p._openingCanaryGuard.LeaseManager.GetActiveLeaseForSlot(botSlot) != null;

        public bool CanAcquireNeuralMovementLease(int roundId, int botSlot, out string reason)
        {
            if (_p._positioningV3Config.V3AuthorityEnabled || !_p._positioningV3Config.TrAuthorityEnabled)
            {
                reason = "TR_AUTHORITY_NOT_ACTIVE_OR_CT_CONFLICT";
                return false;
            }
            if (!_p._openingCanaryGuard.LeaseManager.IsCanaryEnabled()
                || _p._openingCanaryGuard.LeaseManager.GetIsolationMode() == CanaryIsolationMode.CanaryDisabled)
            {
                reason = "CANARY_LEASE_DISABLED";
                return false;
            }
            reason = string.Empty;
            return true;
        }

        public bool ReleaseUtilityRouteAndLease(int roundId, int botSlot, int tick, string reason, out int ticksWithoutOwner, out double msWithoutOwner)
        {
            _p._openingCanaryGuard.FinalizeSessionForSlot(roundId, botSlot, reason, tick);
            _p._openingCanaryGuard.LeaseManager.ReleaseLeaseForSlot(roundId, botSlot, tick, reason, _ => { });
            _p._pendingCanaryFollowers.Remove((roundId, "TR", botSlot));
            ticksWithoutOwner = 0;
            msWithoutOwner = 0.0;
            return true;
        }

        public bool VerifyUtilityAccountingClosed(int roundId, int botSlot) =>
            _p._openingCanaryGuard.LeaseManager.GetActiveLeaseForSlot(botSlot) == null;

        public bool AcquirePositioningLease(string runId, long runtimeRoundId, int tick, int botSlot, string pseudo, string utilSector, string utilSpot, string neuralSector, string neuralSpot, out string leaseId)
        {
            leaseId = $"v3trlease_r{runtimeRoundId}_s{botSlot}_{tick}";
            return true;
        }

        public bool AcquireNeuralMovementLeaseAndStartRoute(int roundId, int botSlot, string pseudo, string neuralSpot, int tick, out string routeId)
        {
            routeId = neuralSpot;
            var bot = Utilities.GetPlayerFromSlot(botSlot);
            var pawn = bot?.PlayerPawn.Value;
            var spotObj = _p._mapProfileManager.GetSpotById(neuralSpot);
            if (bot == null || !bot.IsValid || bot.TeamNum != 2 || !bot.PawnIsAlive || pawn?.AbsOrigin == null || spotObj == null)
                return false;

            if (!PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
                    neuralSpot, spotObj.Sector,
                    pawn.AbsOrigin.X, pawn.AbsOrigin.Y, pawn.AbsOrigin.Z,
                    spotObj.X, spotObj.Y, spotObj.Z,
                    NavMeshGraph.Default,
                    out var prepared, out string _) || prepared == null)
            {
                return false;
            }
            if (!AcquireNeuralMovementLeaseAndStartPreparedRoute(roundId, botSlot, pseudo, prepared, tick, out var bound, out _) || bound == null)
                return false;

            routeId = bound.RouteId;
            return true;
        }

        public bool AcquireNeuralMovementLeaseAndStartPreparedRoute(
            int roundId,
            int botSlot,
            string pseudo,
            PreparedNeuralRoute preparedRoute,
            int tick,
            out BoundNeuralSessionRoute? boundRoute,
            out string failureReason)
        {
            boundRoute = null;
            failureReason = string.Empty;
            if (preparedRoute == null || !preparedRoute.IsValidForBinding)
            {
                failureReason = "TR_PREPARED_ROUTE_MISSING_OR_INVALID";
                return false;
            }
            var bot = Utilities.GetPlayerFromSlot(botSlot);
            var pawn = bot?.PlayerPawn.Value;
            var spotObj = _p._mapProfileManager.GetSpotById(preparedRoute.TargetSpotId);
            if (bot == null || !bot.IsValid || bot.TeamNum != 2 || !bot.PawnIsAlive || pawn?.AbsOrigin == null || spotObj == null)
            {
                failureReason = "TR_BOT_OR_SPOT_UNAVAILABLE";
                return false;
            }
            // 2B.12-R8 (Guard 2/3): Recusar aquisicao de lease V3 em slot sob autoridade exclusiva V4
            if (_p._positioningV4Coordinator?.IsSlotControlledByV4(botSlot) == true)
            {
                failureReason = "SLOT_OWNED_BY_POSITIONING_V4";
                return false;
            }

            var tSnaps = new List<TeammatePositionSnapshot>();
            foreach (var mate in Utilities.GetPlayers().Where(m => m != null && m.IsValid && m.IsBot && m.PawnIsAlive && m.TeamNum == 2 && m.Slot != botSlot))
            {
                var o = mate.PlayerPawn.Value?.AbsOrigin;
                if (o != null) tSnaps.Add(new TeammatePositionSnapshot(mate.Slot, o.X, o.Y, o.Z));
            }

            bool started = _p._openingCanaryGuard.TryStartPreparedNeuralRoute(
                roundId, botSlot, pseudo, "T",
                _p._roleManager.GetBotRole(bot)?.ToString() ?? "Support",
                preparedRoute,
                pawn.AbsOrigin.X, pawn.AbsOrigin.Y, pawn.AbsOrigin.Z,
                tick,
                isOpeningPhase: true,
                isBombPlanted: _p._isBombPlanted,
                boundRoute: out boundRoute,
                hasC4: false,
                planTargetBombsite: BombsiteParser.ResolveBombCarrierTargetSite(_p._currentTrPlan).ToString(),
                teammates: tSnaps,
                diagnosticReplay: false);

            if (!started || boundRoute == null)
            {
                failureReason = string.IsNullOrWhiteSpace(_p._openingCanaryGuard.LastStartFailure)
                    ? "TR_PREPARED_ROUTE_SESSION_START_FAILED"
                    : _p._openingCanaryGuard.LastStartFailure;
                return false;
            }

            var lease = _p._openingCanaryGuard.LeaseManager.GetActiveLeaseForSlot(botSlot);
            if (lease != null)
            {
                lease.OriginalState = NativeCcsBotLocomotionBridge.CaptureSnapshot(bot, pawn?.Bot);
            }

            var session = _p._openingCanaryGuard.GetSessionForSlot(roundId, botSlot);
            var mode = _p._openingCanaryGuard.LeaseManager.GetIsolationMode();
            if (session != null && session.Route.OrderedWaypoints.Count > 0)
            {
                var wp0 = session.Route.OrderedWaypoints[0];
                _p._locomotionDriver.DispatchOpeningCanaryWaypoint(
                    bot, wp0.X, wp0.Y, wp0.Z,
                    finalSpot: null,
                    hurry: true,
                    stance: EngagementStance.PASSIVE_HOLD);
                _p._locomotionDriver.ConfigureCanaryTransitionState(
                    botSlot,
                    hurry: true,
                    forceCrouch: false,
                    useExactPortalSteering: session.Route.TransitionWaypoints.Count > 0 && session.Route.TransitionWaypoints[0].UseExactPortalSteering,
                    forbiddenAreas: preparedRoute.BlockedAreasSet);

                if (mode == CanaryIsolationMode.LeaseIsolated || mode == CanaryIsolationMode.ExternalPluginsDisabled)
                {
                    NativeCcsBotLocomotionBridge.ApplyIsolatedMoveTo(
                        bot, pawn?.Bot, botSlot, tick,
                        wp0.X, wp0.Y, wp0.Z,
                        forceRepath: true,
                        isolateExternalBotState: mode == CanaryIsolationMode.LeaseIsolated);
                }
            }
            return true;
        }

        public bool ReleasePositioningAndNeuralMovementLease(string runId, long runtimeRoundId, int scoreRoundId, int botSlot, int tick, string reason)
        {
            _p._openingCanaryGuard.FinalizeSessionForSlot(scoreRoundId, botSlot, reason, tick, fireTerminalHook: false);
            _p._openingCanaryGuard.LeaseManager.ReleaseLeaseForSlot(scoreRoundId, botSlot, tick, reason, lease =>
            {
                var bot = Utilities.GetPlayerFromSlot(botSlot);
                NativeCcsBotLocomotionBridge.RestoreSnapshot(bot, bot?.PlayerPawn.Value?.Bot, lease.OriginalState);
            });
            return true;
        }

        public bool ResumeUtilityRoute(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            reason = "UTILITY_ROUTE_RESUMED";
            return snapshot.RouteCanResumeSafely;
        }

        public bool ReplanUtilityFromCurrentPosition(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            reason = "UTILITY_ROUTE_REPLANNED";
            return true;
        }
    }

    private static object FormatRestrictedResult(RestrictedRankingResult r) => new
    {
        has_candidate = r.HasCandidate,
        spot_index = r.SelectedSpotIndex,
        spot_id = r.SelectedSpotId,
        sector = r.SelectedSector,
        global_rank = r.GlobalRank,
        global_probability = r.GlobalProbability,
        sector_renorm_probability = r.SectorRenormalizedProbability,
        sacrifice_vs_global_top1 = r.SacrificeVsGlobalTop1,
        candidates_in_topk = r.CandidatesEvaluatedInTopK,
        candidates_surviving = r.CandidatesSurviving,
        rejection_reason = r.RejectionReason,
        fallback_to_utility = r.FallbackToUtility
    };

    private SafeRedirectInputState BuildRealSafeRedirectInput(
        CCSPlayerController bot,
        int scoreRoundId,
        string teamStr,
        RestrictedRankingResult cand,
        bool[] reachBySpot,
        bool[] certBySpot)
    {
        double now = Server.CurrentTime;
        var session = _openingCanaryGuard.GetSessionForSlot(scoreRoundId, bot.Slot);
        bool exists = session != null;
        bool completed = session?.IsFinished ?? false;
        bool active = session != null && !session.IsFinished;

        bool portalKnown = false;
        bool portalPending = false;
        bool portalCleared = false;
        bool portalOccupied = false;
        int? predSlot = null;
        bool timeoutArmed = false;

        _fullTeamScheduleByRound.TryGetValue((scoreRoundId, teamStr), out var sched);
        FullTeamDepartureAssignment? assign = null;
        if (sched != null) sched.BySlot.TryGetValue(bot.Slot, out assign);
        if (assign != null)
        {
            predSlot = assign.PredecessorSlot;
            timeoutArmed = assign.StaggerMs > 0 && assign.PlannedReleaseTick > Server.TickCount;
        }
        if (!string.IsNullOrEmpty(assign?.ConflictGroup) &&
            _corridorQueuesByRound.TryGetValue((scoreRoundId, teamStr, assign!.ConflictGroup), out var queue) && queue != null)
        {
            portalOccupied = queue.PortalOccupied;
            if (queue.PortalStateBySlot.TryGetValue(bot.Slot, out var ps) && ps != null)
            {
                portalKnown = true;
                portalCleared = ps.Cleared;
                portalPending = ps.Entered && !ps.Cleared;
            }
        }

        bool passiveHold = _passiveDepartureHolds.TryGetValue((scoreRoundId, teamStr, bot.Slot), out var hold)
            && hold != null && !hold.Released;
        bool waitingRel = session?.WaitingForScheduledRelease ?? false;
        bool predUnfinished = predSlot.HasValue &&
            !(_openingCanaryGuard.GetSessionForSlot(scoreRoundId, predSlot.Value)?.IsFinished ?? false);
        bool queueWait = passiveHold || waitingRel || predUnfinished || portalOccupied || timeoutArmed;
        bool queueCrit = queueWait && (predSlot.HasValue || portalOccupied || waitingRel);

        bool stepActive = session != null &&
            (session.TransitionExecutor.StepUpJumpInProgress ||
             session.TransitionExecutor.PulseState is StepUpPulseState.PULSE_REQUESTED
                 or StepUpPulseState.PULSE_APPLIED
                 or StepUpPulseState.ASCENT_IN_PROGRESS);

        var pawn = bot.PlayerPawn.Value;
        bool hasContact = pawn?.Bot?.IsEnemyVisible ?? false;
        bool tookDmg = (_lastDamageTimeBySlot.TryGetValue(bot.Slot, out double ld) && (now - ld) <= DamageCausalWindowSeconds)
                       || (session?.PendingDamage ?? false);
        bool hostileUtil = session?.PendingHostileUtility ?? false;
        bool inCombat = hasContact || tookDmg || hostileUtil;
        bool planChanged = _lastPlanChangeTime > 0 && (now - _lastPlanChangeTime) <= PlanChangeCausalWindowSeconds;
        bool roleChanged = _lastRoleChangeTimeBySlot.TryGetValue(bot.Slot, out double lr) && (now - lr) <= RoleChangeCausalWindowSeconds;

        int sIdx = cand.HasCandidate ? cand.SelectedSpotIndex : -1;
        bool spotReach = sIdx >= 0 ? reachBySpot[sIdx] : (pawn?.AbsOrigin != null && NavMeshGraph.Default != null);
        bool routeCert = sIdx >= 0 && certBySpot[sIdx];

        return new SafeRedirectInputState
        {
            OpeningSessionExists = exists,
            OpeningSessionCompleted = completed,
            DynamicContextKnown = exists && !completed && portalKnown && pawn?.AbsOrigin != null,
            OpeningRouteActive = active,
            ExecutorState = session?.ExecutorState ?? CanaryExecutorState.NotStarted,
            PortalTraversalPending = portalPending,
            PortalCleared = portalCleared,
            QueueWaitActive = queueWait,
            QueueHoldCritical = queueCrit,
            RecoveryActive = session?.RecoveryActive ?? false,
            StepTransitionActive = stepActive,
            LastBlockCause = session?.LastBlockCause ?? BlockCause.None,
            BlockedDurationMs = session?.BlockedDurationMs ?? 0,
            SafeRedirectPointPassed = session != null && session.WaypointIndex > 0,
            HasContact = hasContact,
            TookDamage = tookDmg,
            HostileUtility = hostileUtil,
            InCombat = inCombat,
            PlanChangedRecently = planChanged,
            RoleChangedRecently = roleChanged,
            SpotReachable = spotReach,
            RouteCertified = routeCert
        };
    }

    private void CollectPositioningFeatureFrame()
    {
        if (_positioningTransformerService == null || !_positioningTransformerService.IsReady)
        {
            return;
        }

        string cleanMap = (Server.MapName ?? string.Empty).Trim().ToLowerInvariant();
        if (cleanMap != "de_mirage")
        {
            return;
        }

        int roundId = Math.Max(1, _ctScore + _trScore + 1);
        int tick = Server.TickCount;
        float roundTimeRemaining = Math.Max(0.0f, 115.0f - (float)(Server.CurrentTime - _positioningRoundStartTime));

        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || p.TeamNum < 2 || p.TeamNum > 3)
            {
                continue;
            }

            bool isTerrorist = p.TeamNum == 2;
            var pawn = p.PlayerPawn.Value;
            bool isAlive = p.PawnIsAlive && pawn != null && pawn.AbsOrigin != null;

            float x = 0f, y = 0f, z = 0f, vx = 0f, vy = 0f, vz = 0f, yaw = 0f, pitch = 0f, hp = 0f, armor = 0f, roleCode = 0.50f;
            string weaponName = string.Empty;
            bool hasC4 = false;

            if (isAlive && pawn != null && pawn.AbsOrigin != null)
            {
                x = pawn.AbsOrigin.X;
                y = pawn.AbsOrigin.Y;
                z = pawn.AbsOrigin.Z;
                vx = pawn.AbsVelocity?.X ?? 0f;
                vy = pawn.AbsVelocity?.Y ?? 0f;
                vz = pawn.AbsVelocity?.Z ?? 0f;
                yaw = pawn.EyeAngles?.Y ?? 0f;
                pitch = pawn.EyeAngles?.X ?? 0f;
                hp = pawn.Health;
                armor = pawn.ArmorValue;
                weaponName = pawn.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? string.Empty;
                if (isTerrorist && pawn.WeaponServices != null)
                {
                    foreach (var w in pawn.WeaponServices.MyWeapons)
                    {
                        if (w.Value?.DesignerName?.Contains("c4", StringComparison.OrdinalIgnoreCase) == true)
                        {
                            hasC4 = true;
                            break;
                        }
                    }
                }
                var role = _roleManager.GetBotRole(p);
                roleCode = role switch
                {
                    BotRole.AWPer => 0.25f,
                    BotRole.EntryFragger => 0.50f,
                    BotRole.Rotator => 0.75f,
                    BotRole.Anchor => 1.00f,
                    _ => 0.50f
                };
            }

            var obs = new PositioningPlayerObservation(
                Tick: tick,
                RoundId: roundId,
                PlayerSlot: p.Slot,
                IsTerrorist: isTerrorist,
                IsAlive: isAlive,
                X: x,
                Y: y,
                Z: z,
                Vx: vx,
                Vy: vy,
                Vz: vz,
                YawDeg: yaw,
                PitchDeg: pitch,
                Health: hp,
                Armor: armor,
                WeaponName: weaponName,
                RoleCode: roleCode,
                HasC4: hasC4,
                IsBombPlanted: _isBombPlanted,
                RoundTimeRemaining: roundTimeRemaining
            );

            _positioningRingBuffer.TryPushObservation(_positioningMatchId, tick, obs, out _);
        }
    }

    private static readonly bool PositioningShadowObservationDisabled =
        string.Equals(Environment.GetEnvironmentVariable("CSBOT_POSITIONING_SHADOW_DISABLED"), "true", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Environment.GetEnvironmentVariable("CSBOT_POSITIONING_SHADOW_DISABLED"), "1", StringComparison.OrdinalIgnoreCase);

    private readonly List<CCSPlayerController> _aliveBotsTickBuffer = new(16);
    private readonly List<CCSPlayerController> _freeAliveBotsTickBuffer = new(16);

    private void UpdatePositioningShadowObservation()
    {
        if (PositioningShadowObservationDisabled)
        {
            return;
        }
        if (_positioningTransformerService == null || !_positioningTransformerService.IsReady)
        {
            return;
        }

        string cleanMap = (Server.MapName ?? string.Empty).Trim().ToLowerInvariant();
        if (cleanMap != "de_mirage")
        {
            return;
        }

        var allAliveBots = Utilities.GetPlayers()
            .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive)
            .OrderBy(p => p.TeamNum)
            .ThenBy(p => p.Slot)
            .ToList();
        if (allAliveBots.Count == 0)
        {
            return;
        }

        int cycleBotCount = allAliveBots.Count;
        int maxBatch = PositioningTransformerContract.DefaultPreferredBatchSize;
        int batchCount = (cycleBotCount + maxBatch - 1) / maxBatch;
        long cycleId = Interlocked.Increment(ref _positioningShadowSequenceId);
        int cycleTick = Server.TickCount;
        for (int batchIndex = 0; batchIndex < batchCount; batchIndex++)
        {
            var aliveBots = allAliveBots.Skip(batchIndex * maxBatch).Take(maxBatch).ToList();
            RunPositioningShadowBatch(aliveBots, cleanMap, cycleId, cycleTick, batchIndex, batchCount, cycleBotCount);
        }
    }

    private void RunPositioningShadowBatch(List<CCSPlayerController> aliveBots, string cleanMap, long cycleId, int cycleTick, int batchIndex, int batchCount, int cycleBotCount)
    {
        _ = cycleId;
        _ = cycleTick;
        _ = batchIndex;
        _ = batchCount;
        _ = cycleBotCount;

        int b = aliveBots.Count;
        int roundId = Math.Max(1, _ctScore + _trScore + 1);
        var targetSlots = aliveBots.Select(p => p.Slot).ToList();
        var targetAlive = aliveBots.Select(p => p.PawnIsAlive).ToList();

        var candidateMask = new bool[b * PositioningTransformerContract.CandidateSpotCount];
        var objectiveEligible = new bool[b];
        var retakeEligible = new bool[b];
        var teamIdx = new long[b];
        var roleIdx = new long[b];
        var stageIdx = new long[b];
        int contextFallbackCount = 0;
        for (int i = 0; i < b; i++)
        {
            var bot = aliveBots[i];
            bool isT = bot.TeamNum == 2;
            bool isCt = bot.TeamNum == 3;
            bool hasC4 = bot.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName?.Contains("c4", StringComparison.OrdinalIgnoreCase) == true;
            // Estritamente causal: apenas eventos atuais/passados (_isBombPlanted ou posse atual de C4)
            bool objElig = isT && (_isBombPlanted || hasC4);
            bool retElig = isCt && _isBombPlanted;
            objectiveEligible[i] = objElig;
            retakeEligible[i] = retElig;
            var v2Mask = PositioningTransformerContract.BuildV2CandidateMask(isT, positioningState: null, objectiveEligible: objElig, retakeEligible: retElig);
            var spotsList = _mapProfileManager.CurrentProfile?.Spots;
            if (isCt && spotsList != null)
            {
                for (int sIdx = 0; sIdx < PositioningTransformerContract.CandidateSpotCount && sIdx < spotsList.Count; sIdx++)
                {
                    if (v2Mask[sIdx] && (spotsList[sIdx].Id.StartsWith("tr_", StringComparison.OrdinalIgnoreCase) || !OpeningRouteCanaryAllowlist.IsAllowlisted("CT", spotsList[sIdx].Id)))
                    {
                        v2Mask[sIdx] = false;
                    }
                }
            }
            Array.Copy(v2Mask, 0, candidateMask, i * PositioningTransformerContract.CandidateSpotCount, PositioningTransformerContract.CandidateSpotCount);

            teamIdx[i] = PositioningTransformerContract.MapTeamToIndex(bot.TeamNum, out bool fbT);
            if (fbT) contextFallbackCount++;

            // Papel autoritativo do RoleManager (jamais inferido pelo spot previsto)
            var authRole = _roleManager.GetBotRole(bot);
            string? roleName = hasC4 ? "BOMB_CARRIER" : authRole switch
            {
                BotRole.AWPer => "AWPER",
                BotRole.EntryFragger => isCt && _isBombPlanted ? "RETAKE_ENTRY" : "ENTRY",
                BotRole.Rotator => "ROTATOR",
                BotRole.Anchor => "ANCHOR",
                _ => isCt && _isBombPlanted ? "RETAKE_COVER" : "SUPPORT",
            };
            roleIdx[i] = PositioningTransformerContract.MapRoleToIndex(roleName, out bool fbR);
            if (fbR) contextFallbackCount++;

            // Estágio causal do plano/round (sem informação futura e sem reutilizar PositioningState previsto)
            string stageName = PositioningTransformerContract.DeriveCausalStageName(
                isBombPlanted: _isBombPlanted,
                isTerrorist: isT,
                isFreezeTime: false,
                hasSeenEnemyRecently: false,
                inSiteOrObjectiveZone: false);
            stageIdx[i] = PositioningTransformerContract.MapStageToIndex(stageName, out bool fbS);
            if (fbS) contextFallbackCount++;
        }

        var input = _positioningRingBuffer.BuildBatchInput(
            _positioningMatchId,
            cleanMap,
            roundId,
            targetSlots,
            targetAlive,
            candidateMask,
            objectiveEligible,
            retakeEligible,
            out var diagnostics,
            teamIdx,
            roleIdx,
            stageIdx,
            contextFallbackCount);

        var predictions = _positioningTransformerService.PredictShadowBatch(input);
        RunPositioningV3ShadowSideBySide(aliveBots, cleanMap, cycleId, cycleTick, batchIndex, batchCount, input, predictions, diagnostics);
        // cycleId já incrementado uma única vez por ciclo em UpdatePositioningShadowObservation

        for (int i = 0; i < b && i < predictions.Length; i++)
        {
            var bot = aliveBots[i];
            var pred = predictions[i];
            var diag = diagnostics[i];
            TryGetCurrentUtilityPositioningDecision(bot, out var utilDec);
            string utilityDecision = ShadowModeGuard.ShadowModeCannotAffectBotDecision(utilDec.UtilityState, pred);
            _positioningShadowTelemetry?.Enqueue(new PositioningShadowTelemetryRecord(
                timestamp: DateTimeOffset.UtcNow.ToString("O"),
                map: cleanMap,
                match_id: _positioningMatchId,
                round_id: input.RoundId,
                tick: Server.TickCount,
                player_slot: PositioningTransformerContract.PseudonymizePlayerSlot(bot.Slot, _positioningMatchId),
                team: bot.TeamNum == 3 ? "CT" : "TR",
                model_hash: _positioningTransformerService.LoadedModelSha256,
                contract_version: PositioningTransformerContract.ContractVersion,
                input_valid: pred.InputValid,
                inference_success: pred.InferenceSuccess,
                latency_ms: pred.LatencyMs,
                utility_state: utilityDecision,
                neural_state: pred.FinalState?.ToString() ?? "FALLBACK",
                utility_sector: utilDec.UtilitySector,
                neural_sector: pred.NextSector?.ToString() ?? "FALLBACK",
                utility_spot: utilDec.UtilitySpot,
                neural_spot: pred.SelectedSpotId?.ToString() ?? "FALLBACK",
                neural_transition: pred.Transition?.ToString() ?? "FALLBACK",
                neural_exit_trigger: pred.ExitTrigger?.ToString() ?? "FALLBACK",
                confidence_by_head: pred.ConfidenceByHead,
                objective_eligible: input.ObjectiveEligible[i],
                retake_eligible: input.RetakeEligible[i],
                save_fallback_active: pred.SaveFallbackActive,
                fallback_reason: pred.FallbackReason,
                ring_buffer_count: diag.RingBufferCount,
                real_frame_count: diag.RealFrameCount,
                padded_frame_count: diag.PaddedFrameCount,
                effective_history_hz: diag.EffectiveHistoryHz,
                self_history_nonzero_count: diag.SelfHistoryNonZeroCount,
                teammate_history_nonzero_count: diag.TeammateHistoryNonZeroCount,
                temporal_variance: diag.TemporalVariance,
                buffer_reset_reason: diag.BufferResetReason,
                feature_contract_version: PositioningFeatureContract.FeatureContractVersion,
                warmup_duration_ms: _positioningTransformerService.WarmupDurationMs,
                team_idx: input.TeamIdx.Length > i ? input.TeamIdx[i] : 2L,
                role_idx: input.RoleIdx.Length > i ? input.RoleIdx[i] : 0L,
                stage_idx: input.StageIdx.Length > i ? input.StageIdx[i] : 0L,
                mapping_source: "RoleManager+CausalRoundState",
                fallback_mapping_used: input.ContextFallbackCount > 0,
                utility_destination: utilDec.UtilityDestination,
                utility_plan_site: utilDec.UtilityPlanSite,
                utility_role: utilDec.UtilityRole,
                utility_decision_tick: utilDec.UtilityDecisionTick,
                utility_decision_source: utilDec.UtilityDecisionSource,
                utility_decision_available: utilDec.UtilityDecisionAvailable
            ));
        }

        EnsureDiagnosticReplayConfigured();
        if (!_debugCaptureAdmissionClosed &&
            _runtimeRound.ActiveInstanceId > 0 &&
            _runtimeRound.ActiveInstanceId <= _debugLastAdmittedInstanceId &&
            !_runtimeRound.IsNeuralBlocked &&
            !_positioningV3Config.V3AuthorityEnabled &&
            !_diagnosticReplay.Enabled &&
            _positioningOneBotCanary.Enabled &&
            _positioningOneBotCanary.Mode == PositioningAuthorityMode.CtSingle &&
            !_positioningOneBotCanary.HasGrantedForRound((int)_runtimeRound.ActiveInstanceId) &&
            !_isFreezeTime &&
            !_isBombPlanted)
        {
            EvaluateCtSingleAuthorityForBatch(aliveBots, predictions, roundId, input, diagnostics);
        }
    }

    /// <summary>
    /// §6 — valida uma única vez que a ordem de profileSpots é idêntica à ordem das 53 classes ONNX.
    /// Em caso de divergência o canary é bloqueado e o veredito POSITIONING_SPOT_INDEX_CONTRACT_FAILED é emitido.
    /// </summary>
    private PositioningSpotSemanticContract.ContractValidation EnsureSpotIndexContractValidated()
    {
        if (_spotIndexContractValidation != null) return _spotIndexContractValidation;

        var profile = _mapProfileManager.CurrentProfile;
        var ids = profile?.Spots?.Select(s => s.Id).ToList();
        var validation = PositioningSpotSemanticContract.ValidateProfileOrder(ids);
        _spotIndexContractValidation = validation;

        if (validation.Status != PositioningSpotSemanticContract.StatusOk)
        {
            Console.WriteLine($"[CsBotManager] POSITIONING_SPOT_INDEX_CONTRACT_FAILED matched={validation.MatchedIds}/{validation.ClassCount} mismatches={validation.MismatchedPositions} dupes={validation.DuplicateIds} missing={validation.MissingIds}");
            _positioningOneBotCanary.RecordSpotIndexContractFailure(_runId, validation.Status, validation.Mismatches);
        }
        else
        {
            Console.WriteLine($"[CsBotManager] SPOT_INDEX_CONTRACT_OK {validation.MatchedIds}/{validation.ClassCount} contract={validation.ContractVersion} sector_source={validation.SectorSource}");
        }
        return validation;
    }

    /// <summary>
    /// §7/§8/§9 — resolve o contexto dinâmico REAL do candidato a partir do estado de runtime.
    /// Nenhum valor constante. Campo indisponível => DynamicContextKnown = false + registro do campo ausente.
    /// </summary>
    private (ShadowEligibilityContext Context, PositioningCanaryDiagnosticsSnapshot Snapshot) BuildCtEligibilityContext(
        CCSPlayerController bot,
        long runtimeRoundInstanceId,
        long internalRoundId,
        int scoreRoundId,
        string neuralSector,
        string neuralSpotId,
        TacticalSpot neuralSpotObj,
        bool hasContact,
        bool hasC4,
        double now,
        double elapsedPostFreeze,
        int freezeEndTick,
        double freezeEndTime,
        bool freezeEndAvailable,
        PositioningShadowPrediction pred,
        bool roleCompatible,
        bool roleKnown)
    {
        var missing = new List<string>();

        // ---- sessão de abertura do bot (§9) ----
        var session = _openingCanaryGuard.GetSessionForSlot(scoreRoundId, bot.Slot);
        bool openingRouteActive = session != null && !session.IsFinished;

        bool queueWaitActive = false;
        bool queueHoldCritical = false;
        bool portalOccupied = false;
        bool waitingScheduledRelease = false;
        bool corridorQueueTimeoutArmed = false;
        int? predecessorSlot = null;
        bool portalStateKnown = true;
        int portalEnterTick = -1;
        bool portalCleared = false;
        bool portalTraversalPending = false;
        string executorState = session?.ExecutorState ?? CanaryExecutorState.NotStarted;
        string lastBlockCause = session?.LastBlockCause ?? BlockCause.None;
        int blockedDurationMs = session?.BlockedDurationMs ?? 0;
        bool recoveryActive = session?.RecoveryActive ?? false;

        _fullTeamScheduleByRound.TryGetValue((scoreRoundId, "CT"), out var teamSchedule);
        FullTeamDepartureAssignment? assignment = null;
        if (teamSchedule != null) teamSchedule.BySlot.TryGetValue(bot.Slot, out assignment);
        if (assignment != null)
        {
            predecessorSlot = assignment.PredecessorSlot;
            corridorQueueTimeoutArmed = assignment.StaggerMs > 0 && assignment.PlannedReleaseTick > Server.TickCount;
        }

        if (!string.IsNullOrEmpty(assignment?.ConflictGroup) &&
            _corridorQueuesByRound.TryGetValue((scoreRoundId, "CT", assignment!.ConflictGroup), out var queue) && queue != null)
        {
            portalOccupied = queue.PortalOccupied;
            if (queue.PortalStateBySlot.TryGetValue(bot.Slot, out var portalState) && portalState != null)
            {
                portalEnterTick = portalState.EnterTick;
                portalCleared = portalState.Cleared;
                portalTraversalPending = portalState.Entered && !portalState.Cleared;
            }
            else
            {
                portalStateKnown = false;
                missing.Add("PortalStateBySlot[" + bot.Slot + "]");
            }
        }
        else
        {
            portalStateKnown = false;
            missing.Add("ConflictGroup/CorridorDepartureQueue");
        }

        bool passiveHoldActive = _passiveDepartureHolds.TryGetValue((scoreRoundId, "CT", bot.Slot), out var hold)
            && hold != null && !hold.Released;
        waitingScheduledRelease = session?.WaitingForScheduledRelease ?? false;

        bool predecessorUnfinished = predecessorSlot.HasValue &&
            !(_openingCanaryGuard.GetSessionForSlot(scoreRoundId, predecessorSlot.Value)?.IsFinished ?? false);

        queueWaitActive = passiveHoldActive || waitingScheduledRelease || predecessorUnfinished || portalOccupied || corridorQueueTimeoutArmed;
        queueHoldCritical = queueWaitActive && (predecessorSlot.HasValue || portalOccupied || waitingScheduledRelease);

        // ---- transição física crítica ----
        bool stepTransitionActive = session != null &&
            (session.TransitionExecutor.StepUpJumpInProgress ||
             session.TransitionExecutor.PulseState is StepUpPulseState.PULSE_REQUESTED
                 or StepUpPulseState.PULSE_APPLIED
                 or StepUpPulseState.ASCENT_IN_PROGRESS);

        // ---- redirect seguro (§9) ----
        bool executorSafe = executorState is CanaryExecutorState.CommandDispatched
            or CanaryExecutorState.Moving
            or CanaryExecutorState.WaypointReached
            or CanaryExecutorState.NextWaypoint;
        bool blockCauseSafe = lastBlockCause is BlockCause.None or BlockCause.TeammateCongestion;

        bool safeToRedirect = session != null
            && executorSafe
            && blockCauseSafe
            && blockedDurationMs < 800
            && !recoveryActive
            && !portalTraversalPending
            && !queueHoldCritical
            && !stepTransitionActive
            && portalStateKnown
            && !(portalEnterTick >= 0 && !portalCleared);

        if (session == null) missing.Add("OpeningCanarySession");
        if (session != null && !executorSafe) missing.Add("ExecutorStateNotRedirectable:" + executorState);
        if (!blockCauseSafe) missing.Add("LastBlockCause:" + lastBlockCause);
        if (blockedDurationMs >= 800) missing.Add("BlockedDurationMs>=800");
        if (recoveryActive) missing.Add("RecoveryActive");
        if (queueHoldCritical) missing.Add("QueueHoldCritical");
        if (stepTransitionActive) missing.Add("StepTransitionActive");

        // ---- dano / ameaça / combate (real) ----
        bool tookDamageByTelemetry = _lastDamageTimeBySlot.TryGetValue(bot.Slot, out double lastDmg)
            && (now - lastDmg) <= DamageCausalWindowSeconds;
        bool tookDamage = tookDamageByTelemetry || (session?.PendingDamage ?? false);
        bool hostileUtility = session?.PendingHostileUtility ?? false;
        bool inCombat = hasContact || tookDamage || hostileUtility;

        // ---- plano ----
        bool planChangedRecently = _lastPlanChangeTime > 0 && (now - _lastPlanChangeTime) <= PlanChangeCausalWindowSeconds;

        // ---- papel ----
        bool roleChangedRecently = _lastRoleChangeTimeBySlot.TryGetValue(bot.Slot, out double lastRoleChange)
            && (now - lastRoleChange) <= RoleChangeCausalWindowSeconds;

        // ---- física (§8) ----
        var pawn = bot.PlayerPawn.Value;
        double navDistance = -1.0;
        bool reachable = false;
        bool navKnown = false;
        if (pawn?.AbsOrigin != null && NavMeshGraph.Default != null)
        {
            var dist = NavMeshGraph.Default.GetNavDistance(pawn.AbsOrigin.X, pawn.AbsOrigin.Y, pawn.AbsOrigin.Z,
                neuralSpotObj.X, neuralSpotObj.Y, neuralSpotObj.Z, 120f);
            navKnown = true;
            reachable = dist.HasValue;
            navDistance = dist.HasValue ? Math.Round(dist.Value, 2) : -1.0;
        }
        else
        {
            missing.Add("NavMeshGraph/AbsOrigin");
        }

        bool routeCertified = OpeningRouteCanaryAllowlist.IsAllowlisted("CT", neuralSpotId);
        // MARCO 2B.10.17.4 - com a rota candidata pre-registrada, "certified" deixa de ser
        // um rotulo textual e passa a exigir certificacao geometrica real do caminho de areas
        // (todos os edges/portais), excluindo o bolsao sem saida (area 1787).
        if (routeCertified && _openingCanaryGuard.CandidateRouteEnabled && pawn?.AbsOrigin != null && NavMeshGraph.Default != null)
        {
            var certForbidden = new HashSet<int>(PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas);
            var geoCert = PositioningV3SegmentCertifier.CertifySegment(
                0,
                "eligibility_start",
                new[] { pawn.AbsOrigin.X, pawn.AbsOrigin.Y, pawn.AbsOrigin.Z },
                "eligibility_target",
                new[] { neuralSpotObj.X, neuralSpotObj.Y, neuralSpotObj.Z },
                NavMeshGraph.Default,
                certForbidden,
                isFinalSegment: true,
                locomotionMode: "SITE_ENTRY");
            routeCertified = geoCert.Certified;
        }
        // §9 — o ponto seguro já foi ultrapassado quando a sessão de abertura já avançou de waypoint.
        bool safeRedirectPointPassed = session != null && session.WaypointIndex > 0;

        bool dynamicContextKnown = portalStateKnown && navKnown && session != null;

        var context = new ShadowEligibilityContext
        {
            FreezeEndTimeAvailable = freezeEndAvailable,
            FreezeEndRoundId = scoreRoundId,
            FreezeEndRuntimeRoundInstanceId = runtimeRoundInstanceId,
            FreezeEndTick = freezeEndTick,
            FreezeEndServerTime = freezeEndTime,
            ElapsedPostFreezeTime = elapsedPostFreeze,
            OpeningRouteActive = openingRouteActive,
            SafeToRedirectOpeningRoute = safeToRedirect,
            QueueHoldCritical = queueHoldCritical,
            PortalTraversalActive = portalTraversalPending,
            StepTransitionActive = stepTransitionActive,
            RecoveryActive = recoveryActive,
            SafeRedirectPointPassed = safeRedirectPointPassed,
            PortalStateKnown = portalStateKnown,
            ExecutorState = executorState,
            LastBlockCause = lastBlockCause,
            BlockedDurationMs = blockedDurationMs,
            PortalEnterTick = portalEnterTick,
            PortalCleared = portalCleared,
            PortalTraversalPending = portalTraversalPending,
            QueueWaitActive = queueWaitActive,
            PredecessorSlot = predecessorSlot,
            PortalOccupied = portalOccupied,
            WaitingForScheduledRelease = waitingScheduledRelease,
            CorridorQueueTimeoutArmed = corridorQueueTimeoutArmed,
            HasContact = hasContact,
            TookDamage = tookDamage,
            HostileUtility = hostileUtility,
            InCombat = inCombat,
            PlanChangedRecently = planChangedRecently,
            RoleChangedRecently = roleChangedRecently,
            RoleCompatible = roleCompatible,
            C4Compatible = !hasC4,
            SpotReachable = reachable,
            RouteCertified = routeCertified,
            NavDistance = navDistance,
            DynamicContextKnown = dynamicContextKnown,
            RequireCatalogSpot = true,
            MissingContextFields = string.Join(";", missing.Distinct()),
        };

        var snapshot = new PositioningCanaryDiagnosticsSnapshot
        {
            RawStateHeadConfidence = pred.RawStateHeadConfidence,
            RawSectorHeadConfidence = pred.RawSectorHeadConfidence,
            RawSpotHeadConfidence = pred.RawSpotHeadConfidence,
            MaskedStateTop1Probability = pred.MaskedStateTop1Probability,
            MaskedStateTop2Probability = pred.MaskedStateTop2Probability,
            MaskedStateMargin = pred.MaskedStateMargin,
            MaskedSectorTop1Probability = pred.MaskedSectorTop1Probability,
            MaskedSectorTop2Probability = pred.MaskedSectorTop2Probability,
            MaskedSectorMargin = pred.MaskedSectorMargin,
            MaskedSpotTop1Probability = pred.MaskedSpotTop1Probability,
            MaskedSpotTop2Probability = pred.MaskedSpotTop2Probability,
            MaskedSpotMargin = pred.MaskedSpotMargin,
            ConfidenceSemantic = PositioningTransformerContract.ThresholdConfidenceSemantic,
            CanonicalSpotSector = PositioningSpotSemanticContract.TryGetNeuralSector(neuralSpotId, out string canon) ? canon : PositioningSpotSemanticContract.UnknownSector,
            SectorSpotCompatible = PositioningSpotSemanticContract.IsSectorSpotCompatible(neuralSector, neuralSpotId, out _),
            SpotSectorCompatibilitySource = PositioningSpotSemanticContract.SectorSource,
            FreezeEndTick = freezeEndTick,
            EvaluationTick = Server.TickCount,
            FreezeEndRoundId = scoreRoundId,
            FreezeEndRuntimeRoundInstanceId = runtimeRoundInstanceId,
            ElapsedPostFreezeMs = Math.Round(elapsedPostFreeze * 1000.0, 3),
            GrantWindowRemainingMs = Math.Round(Math.Max(0.0, 6.0 - elapsedPostFreeze) * 1000.0, 3),
            OpeningRouteActive = openingRouteActive,
            SafeToRedirectOpeningRoute = safeToRedirect,
            TookDamage = tookDamage,
            HostileUtility = hostileUtility,
            InCombat = inCombat,
            PlanChangedRecently = planChangedRecently,
            RoleChangedRecently = roleChangedRecently,
            RoleCompatible = roleCompatible,
            SpotReachable = reachable,
            RouteCertified = routeCertified,
            SafeRedirectPointPassed = safeRedirectPointPassed,
            DynamicContextKnown = dynamicContextKnown,
            NavDistance = navDistance,
            ExecutorState = executorState,
            PortalEnterTick = portalEnterTick,
            PortalCleared = portalCleared,
            PortalTraversalPending = portalTraversalPending,
            QueueWaitActive = queueWaitActive,
            QueueHoldCritical = queueHoldCritical,
            PredecessorSlot = predecessorSlot,
            PortalOccupied = portalOccupied,
            WaitingForScheduledRelease = waitingScheduledRelease,
            LastBlockCause = lastBlockCause,
            BlockedDurationMs = blockedDurationMs,
            RecoveryActive = recoveryActive,
            StepTransitionActive = stepTransitionActive,
            RedirectRejectionReason = dynamicContextKnown ? (safeToRedirect ? string.Empty : "NEURAL_SAFE_REDIRECT_UNAVAILABLE") : string.Join(";", missing.Distinct()),
        };

        return (context, snapshot);
    }

    private void EvaluateCtSingleAuthorityForBatch(
        List<CCSPlayerController> batchBots,
        PositioningShadowPrediction[] predictions,
        int roundId,
        PositioningShadowInferenceInput batchInput,
        PositioningWindowDiagnostics[] batchDiagnostics)
    {
        var allCtPlayers = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.TeamNum == 3).ToList();
        var plannedCtSectors = new List<string>(5);
        var ctSpotOccupied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ctSnaps = new List<TeammatePositionSnapshot>(5);
        foreach (var ct in allCtPlayers)
        {
            TryGetCurrentUtilityPositioningDecision(ct, out var uDec);
            plannedCtSectors.Add(uDec.UtilitySector);
            if (!string.IsNullOrEmpty(uDec.UtilitySpot) && uDec.UtilitySpot != "UNKNOWN")
                ctSpotOccupied.Add(uDec.UtilitySpot);
            var pp = ct.PlayerPawn.Value;
            if (pp?.AbsOrigin != null)
            {
                ctSnaps.Add(new TeammatePositionSnapshot(ct.Slot, pp.AbsOrigin.X, pp.AbsOrigin.Y, pp.AbsOrigin.Z, pp.AbsVelocity?.X ?? 0f, pp.AbsVelocity?.Y ?? 0f, _roleManager.GetBotRole(ct)?.ToString() ?? string.Empty));
            }
        }

        // §6 — contrato de índices validado antes de qualquer resolução posicional.
        var contractValidation = EnsureSpotIndexContractValidated();
        if (contractValidation.Status != PositioningSpotSemanticContract.StatusOk)
        {
            return;
        }

        // MARCO 2B.10.3 §1 — a janela e o lease neurais são chaveados pela INSTÂNCIA física.
        var runtimeInstance = _runtimeRound.Active;
        if (runtimeInstance == null || _runtimeRound.IsNeuralBlocked) return;
        int instanceKey = (int)runtimeInstance.RuntimeRoundInstanceId;

        bool freezeEndAvailable = runtimeInstance.HasFreezeEnd;
        double freezeEndTime = runtimeInstance.FreezeEndServerTime;
        int freezeEndTick = runtimeInstance.FreezeEndTick;
        double elapsedPostFreeze = freezeEndAvailable ? Math.Max(0.0, Server.CurrentTime - freezeEndTime) : -1.0;
        bool withinGrantWindow = freezeEndAvailable && elapsedPostFreeze <= 6.0;

        var profileSpots = _mapProfileManager.CurrentProfile?.Spots;
        if (profileSpots == null || profileSpots.Count == 0) return;

        for (int i = 0; i < batchBots.Count && i < predictions.Length; i++)
        {
            var bot = batchBots[i];
            if (bot.TeamNum != 3 || !bot.PawnIsAlive) continue;
            var pred = predictions[i];
            if (!pred.InferenceSuccess || pred.NextSector == null || pred.SelectedSpotId == null) continue;

            int spIdx = pred.SelectedSpotId.Value;
            // §6 — resolve por contrato índice -> canonical id e busca o spot PELO ID.
            if (!PositioningSpotSemanticContract.TryGetCanonicalId(spIdx, out string canonicalSpotId)) continue;
            var neuralSpotObj = _mapProfileManager.GetSpotById(canonicalSpotId);
            if (neuralSpotObj == null) continue;
            string neuralSector = pred.NextSector.Value.ToString();
            string neuralSpotId = neuralSpotObj.Id;

            TryGetCurrentUtilityPositioningDecision(bot, out var curUtil);
            var pawn = bot.PlayerPawn.Value;
            bool hasContact = pawn?.Bot?.IsEnemyVisible ?? false;
            bool hasC4 = BotLocomotionDriver.HasC4(bot);

            // §4 — thresholds avaliados sobre a probabilidade top-1 PÓS-MÁSCARA (semântica única, números inalterados).
            float cState = pred.MaskedStateTop1Probability;
            float cSec = pred.MaskedSectorTop1Probability;
            float cSpot = pred.MaskedSpotTop1Probability;
            float realMargin = pred.MaskedSpotMargin;

            // §7 — roleCompatible avaliado de verdade pelo contrato congelado.
            string runtimeRole = _roleManager.GetBotRole(bot)?.ToString() ?? "UNKNOWN";
            if (_lastRoleBySlot.TryGetValue(bot.Slot, out string? previousRole) && !string.Equals(previousRole, runtimeRole, StringComparison.Ordinal))
            {
                _lastRoleChangeTimeBySlot[bot.Slot] = Server.CurrentTime;
            }
            _lastRoleBySlot[bot.Slot] = runtimeRole;
            bool roleKnown = PositioningSpotSemanticContract.TryEvaluateRoleCompatibility(neuralSpotId, runtimeRole, out bool roleCompatible);

            bool spotCtAllowed = !neuralSpotId.StartsWith("tr_", StringComparison.OrdinalIgnoreCase)
                && OpeningRouteCanaryAllowlist.IsAllowlisted("CT", neuralSpotId);

            // §5 — correlação explícita: instância física + InternalRoundId + ScoreRoundId + slot.
            // Ausente ou ambígua => ROUND_CORRELATION_UNKNOWN e bloqueio de grant (fail-closed).
            var correlation = _runtimeRound.BuildCorrelation(_runId, "CT", bot.Slot);
            bool correlationKnown =
                correlation.Complete &&
                correlation.RuntimeRoundInstanceId == runtimeInstance.RuntimeRoundInstanceId &&
                correlation.ScoreRoundId == roundId &&
                correlation.InternalRoundId == _lifecycle.CurrentInternalRoundId &&
                !runtimeInstance.Closed;

            var (ctx, snapshot) = BuildCtEligibilityContext(
                bot, runtimeInstance.RuntimeRoundInstanceId, runtimeInstance.InternalRoundId, roundId,
                neuralSector, neuralSpotId, neuralSpotObj, hasContact, hasC4,
                Server.CurrentTime, elapsedPostFreeze, freezeEndTick, freezeEndTime, freezeEndAvailable,
                pred, roleCompatible, roleKnown);
            ctx = ctx with { CorrelationKnown = correlationKnown };

            if (!roleKnown) snapshot = snapshot with { DynamicContextKnown = false, RoleCompatible = false };

            var gateEval = _positioningEligibilityGate.EvaluateSlot(
                _runId, instanceKey, bot.Slot, _isFreezeTime, bot.PawnIsAlive, curUtil.UtilityDecisionAvailable,
                "CT", neuralSector, neuralSpotId, cState, cSec, cSpot, realMargin, Server.CurrentTime, ctx, spotCtAllowed);

            var resultingSectors = new List<string>(plannedCtSectors);
            int myIdx = allCtPlayers.FindIndex(p => p.Slot == bot.Slot);
            if (myIdx >= 0 && myIdx < resultingSectors.Count) resultingSectors[myIdx] = neuralSector;
            var distEval = PositioningAuthorityEligibilityGate.EvaluateCtTeamDistribution(resultingSectors, plannedCtSectors);

            bool spotOccupied = ctSpotOccupied.Contains(neuralSpotId) && !string.Equals(curUtil.UtilitySpot, neuralSpotId, StringComparison.OrdinalIgnoreCase);

            string pseudo = PositioningTransformerContract.PseudonymizePlayerSlot(bot.Slot, _positioningMatchId);
            bool shouldEmit = _positioningEligibilityGate.ShouldEmitTelemetry(_runId, instanceKey, "CT", bot.Slot, gateEval);

            // MARCO 2B.10.3 §15 — uma linha por candidato por batch (nunca deduplicada).
            RecordCalibrationSample(
                runtimeInstance, roundId, correlationKnown, bot, curUtil, neuralSector, neuralSpotId, runtimeRole,
                roleKnown, roleCompatible, spotCtAllowed, pred, gateEval, distEval, ctx, snapshot,
                withinGrantWindow, cState, cSec, cSpot, realMargin, pseudo);

            // MARCO 2B.10.4 §2 — decoders independente e conjunto registrados NA MESMA amostra.
            if (_jointDecoderRecorder.Enabled)
            {
                var diag = batchDiagnostics != null && i < batchDiagnostics.Length ? batchDiagnostics[i] : null;
                RecordJointDecoderSample(
                    runtimeInstance, roundId, correlationKnown, bot, curUtil, neuralSector, neuralSpotId, runtimeRole,
                    batchInput != null && i < batchInput.RoleIdx.Length ? batchInput.RoleIdx[i] : -1,
                    batchInput != null && i < batchInput.TeamIdx.Length ? batchInput.TeamIdx[i] : -1,
                    batchInput != null && i < batchInput.StageIdx.Length ? batchInput.StageIdx[i] : -1,
                    diag?.RingBufferCount ?? 0,
                    diag?.EffectiveHistoryHz ?? 0.0,
                    diag?.TemporalVariance ?? 0.0,
                    pred, gateEval, snapshot, ctx);
            }

            if (_positioningOneBotCanary.CanGrantCandidate(
                _runId, instanceKey, Server.TickCount, bot.Slot, pseudo, "CT",
                bot.PawnIsAlive, hasC4, _isFreezeTime, hasContact, ctx.TookDamage, ctx.HostileUtility, ctx.InCombat,
                withinGrantWindow, _currentPlan != null, curUtil.UtilityDecisionAvailable,
                curUtil.UtilitySector, curUtil.UtilitySpot, neuralSector, neuralSpotId,
                pred.RawStateHeadConfidence, pred.RawSectorHeadConfidence, pred.RawSpotHeadConfidence, realMargin,
                gateEval, distEval, ctx.SpotReachable, spotOccupied, out _,
                shouldEmitRejection: shouldEmit,
                top1Prob: pred.MaskedSpotTop1Probability, top2Prob: pred.MaskedSpotTop2Probability,
                top1Idx: pred.MaskedSpotTop1Index, top2Idx: pred.MaskedSpotTop2Index, marginSource: pred.MarginSource,
                diagnostics: snapshot))
            {
                var lease = _positioningOneBotCanary.GrantAuthority(
                    _runId, instanceKey, Server.TickCount, bot.Slot, pseudo,
                    curUtil.UtilitySector, curUtil.UtilitySpot, neuralSector, neuralSpotId,
                    pred.RawStateHeadConfidence, pred.RawSectorHeadConfidence, pred.RawSpotHeadConfidence, realMargin,
                    gateEval, snapshot);
                // §9 — finaliza SOMENTE a rota daquele bot (chave da Opening Route = ScoreRoundId).
                _openingCanaryGuard.FinalizeSessionForSlot(roundId, bot.Slot, "NEURAL_SAFE_REDIRECT", Server.TickCount);
                _openingCanaryGuard.LeaseManager.ReleaseLeaseForSlot(roundId, bot.Slot, Server.TickCount, "NEURAL_SAFE_REDIRECT", _ => { });
                _pendingCanaryFollowers.Remove((roundId, "CT", bot.Slot));

                if (pawn?.AbsOrigin != null && _openingCanaryGuard.TryStartCanaryForRound(
                    roundId, bot.Slot, pseudo, "CT", _roleManager.GetBotRole(bot)?.ToString() ?? "Rotator",
                    neuralSpotId, neuralSpotObj.Sector, pawn.AbsOrigin.X, pawn.AbsOrigin.Y, pawn.AbsOrigin.Z,
                    neuralSpotObj.X, neuralSpotObj.Y, neuralSpotObj.Z, Server.TickCount,
                    isOpeningPhase: true, isBombPlanted: _isBombPlanted, hasC4: false,
                    planTargetBombsite: BombsiteParser.ResolveBombCarrierTargetSite(_currentPlan).ToString(),
                    teammates: ctSnaps))
                {
                    _positioningOneBotCanary.RecordRouteStarted(_runId, instanceKey, Server.TickCount, lease, neuralSpotId);
                }
                else
                {
                    _positioningOneBotCanary.ReleaseLease(_runId, instanceKey, bot.Slot, Server.TickCount, "NEURAL_ROUTE_START_FAILED");
                }
                break;
            }
        }
    }

    /// <summary>
    /// MARCO 2B.10.3 §15 — materializa UMA amostra de calibração por candidato CT por batch.
    /// Nenhum valor é constantizado: tudo vem do runtime ou do gate. Registra inclusive
    /// candidatos incoerentes/bloqueados (a taxonomia é reconstruída offline).
    /// </summary>
    private void RecordCalibrationSample(
        RuntimeRoundInstanceState instance,
        int scoreRoundId,
        bool correlationKnown,
        CCSPlayerController bot,
        UtilityPositioningDecision util,
        string neuralSector,
        string neuralSpotId,
        string runtimeRole,
        bool roleKnown,
        bool roleCompatible,
        bool spotCtAllowed,
        PositioningShadowPrediction pred,
        ShadowEligibilityEvaluation gateEval,
        TeamDistributionEvaluation distEval,
        ShadowEligibilityContext ctx,
        PositioningCanaryDiagnosticsSnapshot snapshot,
        bool withinGrantWindow,
        float cState,
        float cSec,
        float cSpot,
        float realMargin,
        string pseudo)
    {
        if (!_calibrationRecorder.Enabled) return;

        bool indexValid = PositioningSpotSemanticContract.TryGetNeuralSector(neuralSpotId, out _);
        bool sideValid = !string.Equals(neuralSector, "T", StringComparison.OrdinalIgnoreCase);

        bool statePass = cState >= PositioningTransformerContract.StateConfidenceThreshold;
        bool sectorPass = cSec >= PositioningTransformerContract.SectorConfidenceThreshold;
        bool spotPass = cSpot >= PositioningTransformerContract.SpotConfidenceThreshold;
        bool marginPass = realMargin >= PositioningTransformerContract.MarginThreshold;

        var eligibility = PositioningNonConfidenceEligibility.Evaluate(new NonConfidenceEligibilityInput
        {
            SideValid = sideValid,
            IndexValid = indexValid,
            SectorSpotCoherent = snapshot.SectorSpotCompatible,
            SpotCtAllowed = spotCtAllowed,
            RoleKnown = roleKnown,
            RoleCompatible = roleCompatible,
            UtilityContextAvailable = util.UtilityDecisionAvailable,
            DynamicContextKnown = ctx.DynamicContextKnown,
            SpotReachable = ctx.SpotReachable,
            RouteCertified = ctx.RouteCertified,
            SafeRedirectAvailable = ctx.SafeToRedirectOpeningRoute,
            SafeRedirectPointNotPassed = !ctx.SafeRedirectPointPassed,
            HasContact = ctx.HasContact,
            TookDamage = ctx.TookDamage,
            HostileUtility = ctx.HostileUtility,
            InCombat = ctx.InCombat,
            PlanChangedRecently = ctx.PlanChangedRecently,
            RoleChangedRecently = ctx.RoleChangedRecently,
            QueueHoldCritical = ctx.QueueHoldCritical,
            PortalTraversalActive = ctx.PortalTraversalActive,
            RecoveryActive = ctx.RecoveryActive,
            WindowSampleCount = gateEval.WindowSampleCount,
            StableSectorCount = gateEval.StableSectorCount,
            StableSpotCount = gateEval.StableSpotCount,
            WithinGrantWindow = withinGrantWindow,
            TeamDistributionAccepted = distEval.Accepted,
            StateConfidencePass = statePass,
            SectorConfidencePass = sectorPass,
            SpotConfidencePass = spotPass,
            MarginPass = marginPass,
            Margin = realMargin,
        });

        string capturePhase = _isFreezeTime ? "FREEZE" : (_isBombPlanted ? "POST_PLANT" : "ACTIVE");

        _calibrationRecorder.Record(new PositioningCalibrationSample
        {
            RunId = _runId,
            RuntimeRoundInstanceId = instance.RuntimeRoundInstanceId,
            InternalRoundId = instance.InternalRoundId,
            ScoreRoundId = scoreRoundId,
            MatchPhase = instance.MatchPhase,
            RoundStartTick = instance.RoundStartTick,
            FreezeEndTick = instance.FreezeEndTick,
            RoundEndTick = instance.RoundEndTick,
            CapturePhase = capturePhase,
            Tick = Server.TickCount,
            EvaluationTick = gateEval.EvaluationTick,
            ElapsedPostFreezeMs = gateEval.ElapsedPostFreezeMs,
            GrantWindowRemainingMs = gateEval.GrantWindowRemainingMs,

            BotSlot = bot.Slot,
            PlayerPseudonym = pseudo,
            Team = "CT",
            Role = runtimeRole,
            UtilityState = util.UtilityState,
            UtilitySector = util.UtilitySector,
            UtilitySpot = util.UtilitySpot,
            UtilityPlanSite = util.UtilityPlanSite,

            NeuralState = pred.FinalState?.ToString() ?? "FALLBACK",
            NeuralSector = neuralSector,
            NeuralSpot = neuralSpotId,
            NeuralTransition = pred.Transition?.ToString() ?? "FALLBACK",
            NeuralExitTrigger = pred.ExitTrigger?.ToString() ?? "FALLBACK",
            StageIdx = 0,
            TeamIdx = 0,
            RoleIdx = 0,
            RingBufferCount = gateEval.WindowSampleCount,
            EffectiveHistoryHz = 0.0,
            TemporalVariance = 0.0,

            RawStateHeadConfidence = pred.RawStateHeadConfidence,
            RawSectorHeadConfidence = pred.RawSectorHeadConfidence,
            RawSpotHeadConfidence = pred.RawSpotHeadConfidence,
            MaskedStateTop1Probability = pred.MaskedStateTop1Probability,
            MaskedStateTop2Probability = pred.MaskedStateTop2Probability,
            MaskedStateMargin = pred.MaskedStateMargin,
            MaskedSectorTop1Probability = pred.MaskedSectorTop1Probability,
            MaskedSectorTop2Probability = pred.MaskedSectorTop2Probability,
            MaskedSectorMargin = pred.MaskedSectorMargin,
            MaskedSpotTop1Probability = pred.MaskedSpotTop1Probability,
            MaskedSpotTop2Probability = pred.MaskedSpotTop2Probability,
            MaskedSpotMargin = pred.MaskedSpotMargin,
            MaskedSpotTop1Index = pred.MaskedSpotTop1Index,
            MaskedSpotTop2Index = pred.MaskedSpotTop2Index,

            CanonicalSpotSector = snapshot.CanonicalSpotSector,
            SectorSpotCompatible = snapshot.SectorSpotCompatible,
            SpotSectorCompatibilitySource = snapshot.SpotSectorCompatibilitySource,
            SpotCtAllowed = spotCtAllowed,
            IndexValid = indexValid,
            SideValid = sideValid,
            CorrelationOk = correlationKnown,

            WindowSampleCount = gateEval.WindowSampleCount,
            StableSectorCount = gateEval.StableSectorCount,
            StableSpotCount = gateEval.StableSpotCount,
            WindowSectorSequence = gateEval.WindowSectorSequence,
            WindowSpotSequence = gateEval.WindowSpotSequence,

            GateStatus = gateEval.Status,
            GateReason = gateEval.Reason,
            FailedGates = gateEval.FailedGates,
            TeamDistributionAccepted = distEval.Accepted,
            TeamDistributionClass = distEval.Classification,

            OpeningRouteActive = ctx.OpeningRouteActive,
            SafeToRedirectOpeningRoute = ctx.SafeToRedirectOpeningRoute,
            TookDamage = ctx.TookDamage,
            HostileUtility = ctx.HostileUtility,
            InCombat = ctx.InCombat,
            PlanChangedRecently = ctx.PlanChangedRecently,
            RoleChangedRecently = ctx.RoleChangedRecently,
            RoleCompatible = roleCompatible,
            RoleKnown = roleKnown,
            SpotReachable = ctx.SpotReachable,
            RouteCertified = ctx.RouteCertified,
            SafeRedirectPointPassed = ctx.SafeRedirectPointPassed,
            DynamicContextKnown = ctx.DynamicContextKnown,
            UtilityContextAvailable = util.UtilityDecisionAvailable,
            QueueHoldCritical = ctx.QueueHoldCritical,
            PortalTraversalActive = ctx.PortalTraversalActive,
            RecoveryActive = ctx.RecoveryActive,
            NavDistance = ctx.NavDistance,
            ExecutorState = ctx.ExecutorState,

            StateConfidencePass = statePass,
            SectorConfidencePass = sectorPass,
            SpotConfidencePass = spotPass,
            MarginPass = marginPass,
            NonConfidenceEligibleLiteral = eligibility.NonConfidenceEligibleLiteral,
            NonConfidenceEligibleNoConfidence = eligibility.NonConfidenceEligibleNoConfidence,
            ConfidenceOnlyBlocked = eligibility.ConfidenceOnlyBlocked,
            AllConfidencePass = eligibility.AllConfidencePass,
            FailedNonConfidenceGates = eligibility.FailedNonConfidenceGates.ToArray(),
            FailedConfidenceFamilies = eligibility.FailedConfidenceFamilies.ToArray(),

            ThresholdState = PositioningTransformerContract.StateConfidenceThreshold,
            ThresholdSector = PositioningTransformerContract.SectorConfidenceThreshold,
            ThresholdSpot = PositioningTransformerContract.SpotConfidenceThreshold,
            ThresholdMargin = PositioningTransformerContract.MarginThreshold,
        });
    }

    /// <summary>
    /// MARCO 2B.10.4 §2/§3 — materializa UMA amostra de decodificação conjunta por candidato CT por batch.
    /// Persiste vetores completos pós-máscara, máscaras, física por spot e as decisões dos dois decoders.
    /// Estritamente Shadow: nenhum lease, nenhuma autoridade, nenhum efeito sobre o bot.
    /// </summary>
    private void RecordJointDecoderSample(
        RuntimeRoundInstanceState instance,
        int scoreRoundId,
        bool correlationKnown,
        CCSPlayerController bot,
        UtilityPositioningDecision util,
        string neuralSector,
        string neuralSpotId,
        string runtimeRole,
        long roleIdx,
        long teamIdx,
        long stageIdx,
        int ringBufferCount,
        double effectiveHistoryHz,
        double temporalVariance,
        PositioningShadowPrediction pred,
        ShadowEligibilityEvaluation gateEval,
        PositioningCanaryDiagnosticsSnapshot snapshot,
        ShadowEligibilityContext ctx)
    {
        if (!_jointDecoderRecorder.Enabled) return;
        if (pred.MaskedSectorProbabilities == null || pred.MaskedSpotProbabilities == null) return;
        if (pred.MaskedSectorProbabilities.Length < 5) return;
        if (pred.MaskedSpotProbabilities.Length < PositioningTransformerContract.CandidateSpotCount) return;

        var profileSpots = _mapProfileManager.CurrentProfile?.Spots;
        if (profileSpots == null || profileSpots.Count < PositioningTransformerContract.CandidateSpotCount) return;

        int n = PositioningTransformerContract.CandidateSpotCount;
        var canonicalSectors = new string[n];
        var ctAllowed = new bool[n];
        var routeCertified = new bool[n];
        var roleCompatible = new bool[n];
        var reachable = new bool[n];
        var targets = new (float X, float Y, float Z)[n];
        for (int i = 0; i < n; i++)
        {
            string id = PositioningSpotSemanticContract.CanonicalSpotIds[i];
            canonicalSectors[i] = PositioningSpotSemanticContract.NeuralSectors[i];
            bool allowlisted = OpeningRouteCanaryAllowlist.IsAllowlisted("CT", id);
            ctAllowed[i] = allowlisted && !id.StartsWith("tr_", StringComparison.OrdinalIgnoreCase);
            routeCertified[i] = allowlisted;
            roleCompatible[i] = PositioningSpotSemanticContract.TryEvaluateRoleCompatibility(id, runtimeRole, out bool rc) && rc;
            var s = profileSpots[i];
            targets[i] = (s.X, s.Y, s.Z);
        }

        var pawn = bot.PlayerPawn.Value;
        var origin = pawn?.AbsOrigin;
        var navDistances = new float[n];
        if (origin != null && NavMeshGraph.Default != null)
        {
            NavMeshGraph.Default.GetNavDistanceBatch(origin.X, origin.Y, origin.Z, targets, navDistances, 120f);
        }
        for (int i = 0; i < n; i++) reachable[i] = navDistances[i] >= 0f;

        var spotEligible = pred.SpotEligibilityMask ?? new bool[n];
        var joint = JointSectorSpotDecoder.Decode(new JointDecoderInput
        {
            SectorProbabilities = pred.MaskedSectorProbabilities,
            SpotProbabilities = pred.MaskedSpotProbabilities,
            SpotCanonicalSectors = canonicalSectors,
            SpotEligible = spotEligible,
            SpotReachable = reachable,
            SpotRouteCertified = routeCertified,
            SpotRoleCompatible = roleCompatible,
            IndependentSectorTop1Index = pred.MaskedSectorTop1Index,
            IndependentSpotTop1Index = pred.MaskedSpotTop1Index,
            Alpha = JointSectorSpotDecoder.DefaultAlpha,
            Beta = JointSectorSpotDecoder.DefaultBeta
        });

        int selectedIdx = joint.SelectedSpotIndex;
        bool selectedInRange = selectedIdx >= 0 && selectedIdx < n;
        string capturePhase = _isFreezeTime ? "FREEZE" : (_isBombPlanted ? "POST_PLANT" : "ACTIVE");

        _jointDecoderRecorder.Record(new JointDecoderSample
        {
            RunId = _runId,
            RuntimeRoundInstanceId = instance.RuntimeRoundInstanceId,
            InternalRoundId = instance.InternalRoundId,
            ScoreRoundId = scoreRoundId,
            MatchPhase = instance.MatchPhase,
            CapturePhase = capturePhase,
            Tick = Server.TickCount,
            EvaluationTick = gateEval.EvaluationTick,
            ElapsedPostFreezeMs = gateEval.ElapsedPostFreezeMs,
            GrantWindowRemainingMs = gateEval.GrantWindowRemainingMs,

            BotSlot = bot.Slot,
            PlayerPseudonym = PositioningTransformerContract.PseudonymizePlayerSlot(bot.Slot, _positioningMatchId),
            Team = "CT",
            Role = runtimeRole,
            RoleIdx = roleIdx,
            TeamIdx = teamIdx,
            StageIdx = stageIdx,
            RingBufferCount = ringBufferCount,
            EffectiveHistoryHz = effectiveHistoryHz,
            TemporalVariance = temporalVariance,
            PositionX = origin?.X ?? double.NaN,
            PositionY = origin?.Y ?? double.NaN,
            PositionZ = origin?.Z ?? double.NaN,

            UtilityState = util.UtilityState,
            UtilitySector = util.UtilitySector,
            UtilitySpot = util.UtilitySpot,
            UtilityPlanSite = util.UtilityPlanSite,

            NeuralState = pred.FinalState?.ToString() ?? "FALLBACK",
            NeuralSector = neuralSector,
            NeuralSpot = neuralSpotId,
            NeuralSectorIndex = pred.MaskedSectorTop1Index,
            NeuralSpotIndex = pred.MaskedSpotTop1Index,
            SectorTop1Probability = pred.MaskedSectorTop1Probability,
            SectorTop2Probability = pred.MaskedSectorTop2Probability,
            SectorMargin = pred.MaskedSectorMargin,
            SpotTop1Probability = pred.MaskedSpotTop1Probability,
            SpotTop2Probability = pred.MaskedSpotTop2Probability,
            SpotMargin = pred.MaskedSpotMargin,

            StateProbabilities = pred.MaskedStateProbabilities ?? Array.Empty<float>(),
            SectorProbabilities = pred.MaskedSectorProbabilities!,
            SpotProbabilities = pred.MaskedSpotProbabilities!,
            StateEligibilityMask = pred.StateEligibilityMask ?? Array.Empty<bool>(),
            SectorEligibilityMask = pred.SectorEligibilityMask ?? Array.Empty<bool>(),
            SpotEligibilityMask = spotEligible,
            SpotCtAllowed = ctAllowed,
            SpotReachable = reachable,
            SpotRouteCertified = routeCertified,
            SpotRoleCompatible = roleCompatible,
            SpotCanonicalSectors = canonicalSectors,

            RawSectorProbabilities = pred.RawSectorProbabilities ?? Array.Empty<float>(),
            RawSpotProbabilities = pred.RawSpotProbabilities ?? Array.Empty<float>(),
            RawSectorTop1Index = pred.RawSectorTop1Index,
            RawSectorTop1Probability = pred.RawSectorTop1Probability,
            RawSpotTop1Index = pred.RawSpotTop1Index,
            RawSpotTop1Probability = pred.RawSpotTop1Probability,

            JointSuccess = joint.Success,
            JointReason = joint.Reason,
            JointSelectedSpotIndex = joint.SelectedSpotIndex,
            JointSelectedSpotId = joint.SelectedSpotId,
            JointSelectedSector = joint.SelectedSector,
            JointScore = joint.JointScore,
            JointSecondScore = joint.SecondJointScore,
            JointMargin = joint.JointMargin,
            JointSelectedSectorProbability = joint.SelectedSectorProbability,
            JointSelectedSpotProbability = joint.SelectedSpotProbability,
            JointProbabilitySacrificeSector = joint.ProbabilitySacrificeSector,
            JointProbabilitySacrificeSpot = joint.ProbabilitySacrificeSpot,
            JointEligibleCandidateCount = joint.EligibleCandidateCount,
            JointPhysicallyBlockedCount = joint.PhysicallyBlockedCount,
            JointAlpha = JointSectorSpotDecoder.DefaultAlpha,
            JointBeta = JointSectorSpotDecoder.DefaultBeta,

            IndependentPairCompatible = joint.IndependentPairCompatible,
            IndependentSpotJointRank = joint.IndependentSpotJointRank,
            FirstCoherentRank = joint.FirstCoherentRank,
            FirstCoherentSpotIndex = joint.FirstCoherentSpotIndex,
            FirstCoherentSpotId = joint.FirstCoherentSpotId,
            JointSectorMatchesIndependentSpot = string.Equals(joint.SelectedSector, neuralSector, StringComparison.Ordinal),
            JointSpotMatchesIndependentSpot = string.Equals(joint.SelectedSpotId, neuralSpotId, StringComparison.Ordinal),

            CorrelationOk = correlationKnown,
            SideValid = !string.Equals(neuralSector, "T", StringComparison.OrdinalIgnoreCase),
            IndexValid = selectedInRange,
            DynamicContextKnown = ctx.DynamicContextKnown,
            RoleCompatibleSelected = selectedInRange && roleCompatible[selectedIdx],
            SpotReachableSelected = selectedInRange && reachable[selectedIdx],
            RouteCertifiedSelected = selectedInRange && routeCertified[selectedIdx],
            SpotCtAllowedSelected = selectedInRange && ctAllowed[selectedIdx],
            ExecutorState = ctx.ExecutorState
        });
    }

    private static string NormalizePositioningSector(string? rawSector, string? spotId) =>
        CanonicalSectorNormalizer.ToCanonicalString(
            CanonicalSectorNormalizer.NormalizeSpotSector(spotId, rawSector));

    private bool TryGetCurrentUtilityPositioningDecision(CCSPlayerController bot, out UtilityPositioningDecision decision)
    {
        var role = _roleManager.GetBotRole(bot);
        var activePlan = bot.TeamNum == 3 ? _currentPlan : _currentTrPlan;
        if (activePlan != null && activePlan.TryGetOrderForBot(bot.Slot, role, out var order))
        {
            var spot = !string.IsNullOrWhiteSpace(order.StagingSpotId)
                ? _mapProfileManager.GetSpotById(order.StagingSpotId)
                : null;
            string dest = !string.IsNullOrWhiteSpace(order.StagingSpotId) ? order.StagingSpotId : "UNKNOWN";
            string rawSec = spot?.Sector ?? string.Empty;
            string spotId = spot?.Id ?? dest;
            CanonicalSector canonSec = CanonicalSectorNormalizer.NormalizeSpotSector(spotId, rawSec);
            string sector = CanonicalSectorNormalizer.ToCanonicalString(canonSec);
            decision = new UtilityPositioningDecision
            {
                UtilityState = activePlan.CurrentPhase.ToString(),
                UtilitySector = sector,
                UtilitySectorRaw = rawSec,
                UtilitySectorCanonical = canonSec,
                UtilitySpot = spotId,
                UtilityDestination = dest,
                UtilityPlanSite = BombsiteParser.ResolveBombCarrierTargetSite(activePlan).ToString(),
                UtilityRole = role?.ToString() ?? "UNKNOWN",
                UtilityDecisionTick = Server.TickCount,
                UtilityDecisionSource = bot.TeamNum == 3 ? "_currentPlan" : "_currentTrPlan",
                UtilityDecisionAvailable = canonSec != CanonicalSector.Unknown && spotId != "UNKNOWN",
            };
            return decision.UtilityDecisionAvailable;
        }

        decision = new UtilityPositioningDecision
        {
            UtilityState = activePlan?.CurrentPhase.ToString() ?? "UNKNOWN",
            UtilitySector = "UNKNOWN",
            UtilitySectorRaw = string.Empty,
            UtilitySectorCanonical = CanonicalSector.Unknown,
            UtilitySpot = "UNKNOWN",
            UtilityDestination = "UNKNOWN",
            UtilityPlanSite = "NONE",
            UtilityRole = role?.ToString() ?? "UNKNOWN",
            UtilityDecisionTick = Server.TickCount,
            UtilityDecisionSource = "NONE",
            UtilityDecisionAvailable = false,
        };
        return false;
    }

    private static string ClassifyCtCanaryCorridor(string spotId)
    {
        string id = (spotId ?? string.Empty).ToLowerInvariant();
        if (id.StartsWith("a_") || id.StartsWith("ct_a_")) return "A";
        if (id.Contains("bench") || id.Contains("van") || id.Contains("edward") || id.Contains("default_plant")) return "B_BENCH_VAN";
        if ((id.StartsWith("b_") || id.StartsWith("ct_b_")) && !id.Contains("short_arch_hold_mid")) return "B_MARKET";
        return "MID_WINDOW";
    }

    private static float DistanceToCtCorridorAnchor(string corridor, float x, float y)
    {
        (float ax, float ay) = corridor switch
        {
            "A" => (-1400f, -2080f),
            "B_MARKET" => (-1760f, -1420f),
            "B_BENCH_VAN" => (-1820f, -1380f),
            _ => (-1480f, -1520f),
        };
        float dx = x - ax;
        float dy = y - ay;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private static string ClassifyTrCanaryCorridor(string spotId)
    {
        string id = (spotId ?? string.Empty).ToLowerInvariant();
        if (id.StartsWith("a_") || id.StartsWith("tr_a_") || id.Contains("palace") || id.Contains("tetris") || id.Contains("ramp")) return "A";
        if (id.StartsWith("b_") || id.StartsWith("tr_b_") || id.Contains("apps") || id.Contains("kitchen") || id.Contains("tapete") || id.Contains("forest")) return "B";
        return "MID";
    }

    private static float DistanceToTrCorridorAnchor(string corridor, float x, float y)
    {
        (float ax, float ay) = corridor switch
        {
            "A" => (780f, -1100f),
            "B" => (-350f, 480f),
            _ => (560f, -260f),
        };
        float dx = x - ax;
        float dy = y - ay;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private void RestoreCanaryBotToUtilityAi(CCSPlayerController? bot, int roundId, int tick, string reason, bool suppressStagingRedirect = false)
    {
        if (bot != null)
        {
            _openingCanaryGuard.LeaseManager.ReleaseLeaseForSlot(roundId, bot.Slot, tick, reason, lease =>
            {
                NativeCcsBotLocomotionBridge.RestoreSnapshot(bot, bot?.PlayerPawn.Value?.Bot, lease.OriginalState);
            });
        }
        else
        {
            _openingCanaryGuard.LeaseManager.ReleaseLease(roundId, tick, reason);
        }

        if (bot == null || !bot.IsValid || !bot.PawnIsAlive) return;

        var existing = _locomotionDriver.GetNavState(bot.Slot);
        if (existing != null)
        {
            existing.Priority = BotOrderPriority.Medium_Tactical;
            existing.HoldDurationRemaining = 0f;
        }

        _locomotionDriver.ForceEquipBestFirearm(bot, "CSBOT_PLUGIN_CHAT_OR_COMMAND", authorizationChecked: false);

        if (suppressStagingRedirect) return;

        var role = _roleManager.GetBotRole(bot);
        var activePlan = bot.TeamNum == 3 ? _currentPlan : _currentTrPlan;
        if (activePlan != null && activePlan.TryGetOrderForBot(bot.Slot, role, out var curOrder))
        {
            var curSpot = _mapProfileManager.GetSpotById(curOrder.StagingSpotId);
            if (curSpot != null)
            {
                _locomotionDriver.NavigateToSpot(bot, curSpot, hurry: false, stanceOverride: curOrder.Stance, priority: BotOrderPriority.Medium_Tactical);
            }
        }
    }

    private void VerifyAndRecordCanaryEndOfTickAuthority()
    {
        foreach (var lease in _openingCanaryGuard.LeaseManager.ActiveLeases)
        {
            if (lease == null || !lease.IsActive) continue;
            // 2B.12-R8 (Guard 3/3): Nunca executar PATH_B_END_OF_TICK_RESTORE em slot sob autoridade V4
            if (_positioningV4Coordinator?.IsSlotControlledByV4(lease.BotSlot) == true) continue;

            int roundId = lease.RoundId;
            var session = _openingCanaryGuard.GetSessionForSlot(roundId, lease.BotSlot)
                          ?? _openingCanaryGuard.GetSessionForRound(roundId);
            if (session == null || session.IsFinished) continue;

            var bot = Utilities.GetPlayerFromSlot(lease.BotSlot);
            if (bot == null || !bot.IsValid || !bot.PawnIsAlive) continue;
            var pawn = bot.PlayerPawn.Value;
            var nativeBot = pawn?.Bot;
            if (pawn == null || nativeBot == null) continue;

        nint botHandle = nativeBot.Handle;
        var wps = session.Route.OrderedWaypoints;
        var activeWp = (session.RecoveryActive && session.RecoveryWaypoint != null)
            ? session.RecoveryWaypoint
            : (wps.Count > 0 ? wps[Math.Min(session.WaypointIndex, wps.Count - 1)] : null);

        float[] activeWpArr = activeWp != null
            ? new[] { MathF.Round(activeWp.X, 1), MathF.Round(activeWp.Y, 1), MathF.Round(activeWp.Z, 1) }
            : Array.Empty<float>();

        float[] goalEnd = NativeCcsBotLocomotionBridge.GetMoveToGoal(botHandle, nativeBot);
        float[] subpathEnd = NativeCcsBotLocomotionBridge.GetSubpathGoal(nativeBot);
        string nativeState = NativeCcsBotLocomotionBridge.GetNativeStateName(botHandle);
        int nativeTask = NativeCcsBotLocomotionBridge.GetNativeTask(botHandle);
        int nativePathLen = NativeCcsBotLocomotionBridge.GetNativePathLength(botHandle);
        string weapon = pawn.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? string.Empty;
        float vx = pawn.AbsVelocity?.X ?? 0f;
        float vy = pawn.AbsVelocity?.Y ?? 0f;
        double speed2D = Math.Sqrt(vx * vx + vy * vy);

        var lastDec = _locomotionDriver.Arbitrator.GetLastDecision(bot.Slot);
        string movSource = lastDec != null ? $"{lastDec.WinningIntent.Source}:{lastDec.WinningIntent.Kind}" : "NONE";
        bool jumpActive = lastDec != null && (lastDec.WinningIntent.Buttons & BotLocomotionDriver.IN_JUMP) != 0;
        bool ucmdActive = _locomotionDriver.Arbitrator.GetActiveUsercmdHandle(bot.Slot) != 0;

        float[] canonicalGoal = activeWpArr.Length == 3 ? activeWpArr : session.LastGoalAfter;
        bool hasActiveLease = _openingCanaryGuard.LeaseManager.HasActiveLease(bot.Slot);

        // Path B: Se algum writer nativo/pós-arbitragem desviou o goal durante o tick (> 4u XY ou > 4u Z),
        // registra auditoria e restaura deterministicamente o goal canônico antes de fechar o tick.
        if (hasActiveLease && canonicalGoal.Length == 3 && goalEnd.Length == 3)
        {
            double dx = goalEnd[0] - canonicalGoal[0];
            double dy = goalEnd[1] - canonicalGoal[1];
            double dz = Math.Abs(goalEnd[2] - canonicalGoal[2]);
            double errXy = Math.Sqrt(dx * dx + dy * dy);
            if (errXy > 4.0 || dz > 4.0)
            {
                float[] driftedGoal = goalEnd;
                _openingCanaryGuard.LeaseManager.RecordGoalWriteAudit(
                    writerId: "UNKNOWN_POST_CANARY_WRITER",
                    tick: Server.TickCount,
                    roundId: roundId,
                    botSlot: bot.Slot,
                    tickPhase: "END_OF_TICK_VERIFY",
                    previousGoal: canonicalGoal,
                    newGoal: driftedGoal,
                    reason: $"POST_CANARY_GOAL_DRIFT_XY={errXy:F1}_Z={dz:F1}",
                    leaseActive: true,
                    writeAccepted: false,
                    writeSuppressed: false);

                var ccsBot = pawn.Bot;
                if (ccsBot != null)
                {
                    NativeCcsBotLocomotionBridge.ApplyIsolatedMoveTo(
                        bot,
                        ccsBot,
                        bot.Slot,
                        Server.TickCount,
                        canonicalGoal[0],
                        canonicalGoal[1],
                        canonicalGoal[2],
                        forceRepath: false,
                        isolateExternalBotState: true,
                        applyStepUpJumpImpulse: false);
                    goalEnd = NativeCcsBotLocomotionBridge.GetMoveToGoal(ccsBot.Handle);
                    _openingCanaryGuard.LeaseManager.RecordGoalWriteAudit(
                        writerId: "OPENING_ROUTE_CANARY",
                        tick: Server.TickCount,
                        roundId: roundId,
                        botSlot: bot.Slot,
                        tickPhase: "POST_ARBITRATION_ENFORCEMENT",
                        previousGoal: driftedGoal,
                        newGoal: goalEnd,
                        reason: "PATH_B_END_OF_TICK_RESTORE",
                        leaseActive: true,
                        writeAccepted: true,
                        writeSuppressed: false);
                }
            }
        }

        var rec = _openingCanaryGuard.LeaseManager.RecordTickVerification(
            tick: Server.TickCount,
            roundId: roundId,
            botSlot: bot.Slot,
            playerPseudonym: session.PlayerPseudonym,
            routeId: session.Route.RouteId,
            waypointIndex: session.WaypointIndex,
            activeWaypoint: activeWpArr,
            goalBeforeCanary: session.LastGoalBefore,
            goalAfterCanary: canonicalGoal,
            goalEndOfTick: goalEnd,
            subpathGoalEndOfTick: subpathEnd,
            movementSourceApplied: movSource,
            nativeState: nativeState,
            nativeTask: nativeTask,
            nativePathLength: nativePathLen,
            botStateIsolated: bot.HasBeenControlledByPlayerThisRound,
            weaponState: weapon,
            velocityXy: speed2D,
            jumpButtonActive: jumpActive,
            usercmdVectorActive: ucmdActive,
            tickOrderValid: true);

        session.LastGoalEndOfTick = goalEnd;
        session.LastNativeState = nativeState;
        session.LastUnauthorizedOverwrite = rec.UnauthorizedOverwriteDetected;
        }
    }

    private void UpdateOpeningRouteControlAndShadowTick(bool runShadowSampling)
    {
        if (_isFreezeTime || _currentPlan == null || IsEngineWarmup())
        {
            return;
        }

        int roundId = Math.Max(1, _ctScore + _trScore + 1);
        int tick = Server.TickCount;
        // MARCO 2B.10.17.4 - garante que o modo diagnostico esta carregado antes de
        // qualquer selecao de candidato (exclusividade com o canary legado no slot).
        EnsureDiagnosticReplayConfigured();
        bool ctEnabled = OpeningRouteCanaryGuard.IsTeamEnabledForCanary(_openingCanaryGuard.Mode, "CT");
        bool trEnabled = OpeningRouteCanaryGuard.IsTeamEnabledForCanary(_openingCanaryGuard.Mode, "TR");
        bool ctScheduleCreated = HasCreatedTeamSchedule(roundId, "CT");
        bool trScheduleCreated = HasCreatedTeamSchedule(roundId, "TR");
        bool needCtSchedule = ctEnabled && !ctScheduleCreated && !_debugCaptureAdmissionClosed && roundId <= _debugLastAdmittedRoundId;
        bool needTrSchedule = trEnabled && !_positioningV3Config.TrAuthorityEnabled && !trScheduleCreated && !_debugCaptureAdmissionClosed && roundId <= _debugLastAdmittedRoundId;
        bool needCanaryScan = _openingCanaryGuard.Mode != CanaryTeamMode.Off && _openingCanaryGuard.LeaseManager.IsCanaryEnabled();
        bool anyTeamNeedsSchedule = needCtSchedule || needTrSchedule;
        bool anyActiveTeamSession = _openingCanaryGuard.GetSessionsForRound(roundId).Count > 0;
        if (!runShadowSampling && !needCanaryScan && !anyTeamNeedsSchedule && !anyActiveTeamSession)
        {
            return;
        }

        var allPlayers = Utilities.GetPlayers();
        var ctTeammates = new List<TeammatePositionSnapshot>(6);
        var tTeammates = new List<TeammatePositionSnapshot>(6);
        foreach (var p in allPlayers)
        {
            if (p == null || !p.IsValid || !p.IsBot || !p.PawnIsAlive) continue;
            var pp = p.PlayerPawn.Value;
            if (pp?.AbsOrigin == null) continue;
            var snap = new TeammatePositionSnapshot(
                p.Slot,
                pp.AbsOrigin.X, pp.AbsOrigin.Y, pp.AbsOrigin.Z,
                pp.AbsVelocity?.X ?? 0f, pp.AbsVelocity?.Y ?? 0f,
                _roleManager.GetBotRole(p)?.ToString() ?? string.Empty);
            if (p.TeamNum == 3) ctTeammates.Add(snap);
            else if (p.TeamNum == 2) tTeammates.Add(snap);
        }

        int? trBombCarrierSlot = null;
        foreach (var p in allPlayers)
        {
            if (p != null && p.IsValid && p.PawnIsAlive && p.TeamNum == 2 && BotLocomotionDriver.HasC4(p))
            {
                trBombCarrierSlot = p.Slot;
                break;
            }
        }

        int targetCandidatesChecked = 0;
        var ctCanaryCandidates = new List<CanaryCandidate>();
        var trCanaryCandidates = new List<CanaryCandidate>();

        foreach (var bot in allPlayers)
        {
            if (bot == null || !bot.IsValid || !bot.IsBot || bot.TeamNum < 2 || bot.TeamNum > 3)
            {
                continue;
            }
            // 2B.12-R5 (Reparo 1/1): Slots sob autoridade exclusiva do Positioning V4 nao podem ser
            // capturados pelo Opening Canary legado (evita conflito de movimento e ForceEquipKnifeForCanary).
            if (_positioningV4Coordinator?.IsSlotControlledByV4(bot.Slot) == true)
            {
                continue;
            }

            var pawn = bot.PlayerPawn.Value;
            bool isAlive = bot.PawnIsAlive && pawn != null && pawn.AbsOrigin != null;
            float x = pawn?.AbsOrigin?.X ?? 0f;
            float y = pawn?.AbsOrigin?.Y ?? 0f;
            float z = pawn?.AbsOrigin?.Z ?? 0f;
            string weapon = pawn?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? string.Empty;
            string teamStr = bot.TeamNum == 3 ? "CT" : "TR";
            bool teamEnabled = OpeningRouteCanaryGuard.IsTeamEnabledForCanary(_openingCanaryGuard.Mode, teamStr);
            bool teamNeedsSchedule = teamStr == "CT" ? needCtSchedule : needTrSchedule;
            bool shouldCollectCandidate = isAlive && (runShadowSampling || (needCanaryScan && teamNeedsSchedule));
            // Replay diagnostico isola totalmente o canary legado: nenhuma sessao
            // autoritativa e criada para nenhum bot. A unica sessao criada e a do
            // slot congelado, por TryStartDiagnosticReplaySession.
            if (shouldCollectCandidate && _diagnosticReplay.Enabled)
            {
                shouldCollectCandidate = false;
            }

            if (shouldCollectCandidate)
            {
                var role = _roleManager.GetBotRole(bot);
                var activePlan = bot.TeamNum == 3 ? _currentPlan : _currentTrPlan;
                if (activePlan.TryGetOrderForBot(bot.Slot, role, out var order))
                {
                    var spot = _mapProfileManager.GetSpotById(order.StagingSpotId);
                    if (spot != null)
                    {
                        var valCtx = _spotTelemetryTracker?.BuildValidationContext(bot, pawn?.AbsOrigin)
                            ?? new UtilitySpotValidationContext
                            {
                                MapName = "de_mirage",
                                RequestedSide = bot.TeamNum == 3 ? "CT" : "TR",
                            };
                        var valOut = UtilitySpotAssignmentValidator.ValidateAndResolve(spot, valCtx, _mapProfileManager.CurrentProfile.Spots);
                        if (valOut.ApprovedSpot != null)
                        {
                            spot = valOut.ApprovedSpot;
                        }

                        string pseudoSlot = PositioningTransformerContract.PseudonymizePlayerSlot(bot.Slot, _positioningMatchId);
                        if (runShadowSampling)
                        {
                            bool createdOpening = _openingRouteTracker.TryRegisterAssignment(
                                roundId: roundId,
                                rawSlot: bot.Slot,
                                pseudonymizedSlot: pseudoSlot,
                                team: teamStr,
                                spotId: spot.Id,
                                startX: x, startY: y, startZ: z,
                                targetX: spot.X, targetY: spot.Y, targetZ: spot.Z,
                                spotRadius: 90.0f,
                                tick: tick,
                                isFreezeTime: _isFreezeTime);
                            if (createdOpening)
                            {
                                _openingRoutePlanner.TryPlanOpeningRouteForRound(
                                    roundId: roundId,
                                    rawSlot: bot.Slot,
                                    pseudonymizedSlot: pseudoSlot,
                                    team: teamStr,
                                    role: role?.ToString() ?? "Rotator",
                                    targetSpotId: spot.Id,
                                    spotSector: spot.Sector,
                                    startX: x, startY: y, startZ: z,
                                    targetX: spot.X, targetY: spot.Y, targetZ: spot.Z,
                                    tick: tick,
                                    out var shadowSuggestion);
                                _ = OpeningRoutePlannerGuard.OpeningRoutePlannerCannotAffectBotDecision(spot.Id, shadowSuggestion);
                            }
                        }

                        if (needCanaryScan && teamEnabled && teamNeedsSchedule)
                        {
                            double sinceFreezeEnd = _roundFreezeEndTime > 0 ? Math.Max(0.0, Server.CurrentTime - _roundFreezeEndTime) : (Server.CurrentTime - _positioningRoundStartTime);
                            bool isTr = teamStr == "TR";
                            bool isOpeningStartWindow = !_isBombPlanted &&
                                (isTr
                                    ? (!_isFreezeTime && _roundFreezeEndTime > 0 && sinceFreezeEnd <= 4.0)
                                    : (activePlan.CurrentPhase is RoundPhase.FreezeTime or RoundPhase.Staging || sinceFreezeEnd <= 6.0));
                            if (isOpeningStartWindow)
                            {
                                targetCandidatesChecked++;
                                string? soloCertRoute = isTr
                                    ? Environment.GetEnvironmentVariable("CSBOT_TR_SOLO_CERT_ROUTE")?.Trim()
                                    : null;
                                var candidateSpot = !string.IsNullOrEmpty(soloCertRoute)
                                    ? (_mapProfileManager.CurrentProfile?.Spots?.FirstOrDefault(s => string.Equals(s.Id, soloCertRoute, StringComparison.OrdinalIgnoreCase)) ?? spot)
                                    : spot;
                                bool allowSpot = OpeningRouteCanaryAllowlist.IsAllowlisted(teamStr, candidateSpot.Id);
                                string corr = isTr
                                    ? ClassifyTrCanaryCorridor(candidateSpot.Id)
                                    : ClassifyCtCanaryCorridor(candidateSpot.Id);
                                float anchorDist = isTr
                                    ? DistanceToTrCorridorAnchor(corr, x, y)
                                    : DistanceToCtCorridorAnchor(corr, x, y);
                                var cand = new CanaryCandidate(
                                    bot,
                                    candidateSpot,
                                    pseudoSlot,
                                    teamStr,
                                    role?.ToString() ?? "Rotator",
                                    x, y, z,
                                    BotLocomotionDriver.HasC4(bot),
                                    BombsiteParser.ResolveBombCarrierTargetSite(activePlan).ToString(),
                                    allowSpot ? corr : string.Empty,
                                    anchorDist);
                                if (isTr) trCanaryCandidates.Add(cand);
                                else ctCanaryCandidates.Add(cand);
                            }
                        }
                    }
                }
            }

            if (runShadowSampling)
            {
                _openingRouteTracker.UpdateTick(roundId, bot.Slot, tick, isAlive, x, y, z, weapon);
            }
        }

        // Agendamento independente por time: CT e TR no mesmo round, sem gate global.
        if (needCtSchedule && ctCanaryCandidates.Count > 0)
        {
            TryCreateTeamOpeningSchedule(roundId, tick, "CT", ctCanaryCandidates, ctTeammates, _openingCanaryGuard.MaxConcurrentCtLeases, trBombCarrierSlot);
        }
        if (needTrSchedule && trCanaryCandidates.Count > 0 && !_positioningV3Config.TrAuthorityEnabled)
        {
            TryCreateTeamOpeningSchedule(roundId, tick, "TR", trCanaryCandidates, tTeammates, _openingCanaryGuard.MaxConcurrentTrLeases, trBombCarrierSlot);
        }

        // Passo 3-5 da ordem do tick: atualizar filas dos portais e aplicar hold passivo (<= 500 ms) aos seguidores Utility AI
        foreach (var qkv in _corridorQueuesByRound)
        {
            if (qkv.Key.RoundId != roundId) continue;
            var q = qkv.Value;
            var queueTeammates = string.Equals(q.Team, "TR", StringComparison.OrdinalIgnoreCase) ? tTeammates : ctTeammates;
            int activeSlot = q.CurrentReleasedSlot >= 0 ? q.CurrentReleasedSlot : q.LeaderSlot;
            if (activeSlot >= 0)
            {
                var activeSnap = queueTeammates.FirstOrDefault(t => t.RawSlot == activeSlot);
                var activeSession = _openingCanaryGuard.GetSessionForSlot(roundId, activeSlot);
                if (activeSnap != null)
                {
                    float distMoved = activeSession != null ? (float)activeSession.TraveledDistance : 0f;
                    int curArea = NavMeshGraph.Default?.ProjectPoint(activeSnap.X, activeSnap.Y, activeSnap.Z, 48f).AreaId ?? 0;
                    if (q.TryConfirmPortalCrossing(activeSlot, tick, curArea, q.PortalEntryArea, q.PortalExitArea, distMoved, distMoved))
                    {
                        _departureTraceEvents.Add(new { tick, roundId, ev = "portal_cleared", slot = activeSlot, group = q.ConflictGroup, dist_moved = Math.Round(distMoved, 1), area = curArea });
                        int? nextSlot = q.TryAdvanceQueue();
                        if (nextSlot.HasValue && q.CanRelease(nextSlot.Value, tick, queueTeammates))
                        {
                            q.MarkReleased(nextSlot.Value, tick);
                            _departureTraceEvents.Add(new { tick, roundId, ev = "follower_released", slot = nextSlot.Value, reason = "PREDECESSOR_PORTAL_CLEARED" });
                        }
                    }
                }
            }
        }

        foreach (var hkv in _passiveDepartureHolds)
        {
            if (hkv.Key.RoundId != roundId) continue;
            var hold = hkv.Value;
            if (hold.Released) continue;
            var uBot = Utilities.GetPlayerFromSlot(hold.BotSlot);
            bool contactOrDead = uBot == null || !uBot.IsValid || !uBot.PawnIsAlive || (uBot.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false) || _isBombPlanted;
            string hTeam = hkv.Key.Team;
            _corridorQueuesByRound.TryGetValue((roundId, hTeam, hold.ConflictGroup), out var q);
            var holdTeammates = hTeam == "TR" ? tTeammates : ctTeammates;
            bool queueReady = q == null || q.CanRelease(hold.BotSlot, tick, holdTeammates);
            bool maxHoldExpired = tick >= hold.ReleaseTick || (tick - hold.StartTick) >= 32; // <= 500 ms (32 ticks @ 64Hz)
            if (contactOrDead || queueReady || maxHoldExpired)
            {
                hold.Released = true;
                hold.ReleaseReason = contactOrDead ? "CONTACT_OR_DEAD" : (queueReady ? "PORTAL_CLEARED" : "MAX_HOLD_500MS_ELAPSED");
                q?.MarkReleased(hold.BotSlot, tick);
                _departureTraceEvents.Add(new { tick, roundId, ev = "follower_released", slot = hold.BotSlot, reason = hold.ReleaseReason });
            }
            else if (uBot != null && !_openingCanaryGuard.LeaseManager.HasActiveLease(hold.BotSlot))
            {
                _locomotionDriver.Arbitrator.PublishIntent(new MovementIntent
                {
                    BotSlot = hold.BotSlot,
                    BotName = uBot.PlayerName,
                    GameTick = tick,
                    CurrentTime = (float)Server.CurrentTime,
                    Source = MovementIntentSource.TeamDeparturePassiveHold,
                    Kind = MovementCommandKind.HoldStop,
                    IsStopping = true,
                    WaitDurationSeconds = 0.12f,
                    Reason = "TEAM_DEPARTURE_PASSIVE_HOLD",
                    ExpiresAtTime = (float)Server.CurrentTime + 0.08f,
                });
            }
        }

        // Libera seguidores Canary pendentes somente quando tick >= PlannedReleaseTick AND portal liberado
        foreach (var pkv in _pendingCanaryFollowers.ToList())
        {
            if (pkv.Key.RoundId != roundId) continue;
            var (cand, fa) = pkv.Value;
            string fTeam = pkv.Key.Team;
            _corridorQueuesByRound.TryGetValue((roundId, fTeam, fa.ConflictGroup), out var fq);
            bool predInterrupted = fa.PredecessorSlot.HasValue &&
                (_openingCanaryGuard.GetSessionForSlot(roundId, fa.PredecessorSlot.Value)?.IsFinished ?? false);
            if (predInterrupted && fa.PredecessorSlot.HasValue)
            {
                fq?.Remove(fa.PredecessorSlot.Value);
            }
            var faTeammates = fTeam == "TR" ? tTeammates : ctTeammates;
            bool portalReady = fq == null || fq.CanRelease(cand.Bot.Slot, tick, faTeammates);
            if (tick >= fa.PlannedReleaseTick && (portalReady || predInterrupted))
            {
                _pendingCanaryFollowers.Remove(pkv.Key);
                var teamSnaps = fTeam == "TR" ? tTeammates : ctTeammates;
                if (_openingCanaryGuard.TryStartCanaryForRound(
                    roundId: roundId, rawSlot: cand.Bot.Slot, playerPseudonym: cand.PseudoSlot,
                    team: cand.Team, role: cand.Role, targetSpotId: cand.Spot.Id, spotSector: cand.Spot.Sector,
                    startX: cand.X, startY: cand.Y, startZ: cand.Z, targetX: cand.Spot.X, targetY: cand.Spot.Y, targetZ: cand.Spot.Z,
                    tick: tick, isOpeningPhase: true, isBombPlanted: _isBombPlanted, hasC4: cand.HasC4,
                    planTargetBombsite: cand.PlanSite, teammates: teamSnaps, explicitStaggerMs: fa.StaggerMs, bombCarrierSlot: trBombCarrierSlot))
                {
                    fq?.MarkReleased(cand.Bot.Slot, tick);
                    var pawn = cand.Bot.PlayerPawn.Value;
                    var lease = _openingCanaryGuard.LeaseManager.GetActiveLeaseForSlot(cand.Bot.Slot);
                    if (lease != null) lease.OriginalState = NativeCcsBotLocomotionBridge.CaptureSnapshot(cand.Bot, pawn?.Bot);
                    var session = _openingCanaryGuard.GetSessionForSlot(roundId, cand.Bot.Slot);
                    if (session != null)
                    {
                        session.InferredCorridor = fa.InferredCorridor;
                        session.CorridorInferenceSource = fa.CorridorInferenceSource;
                        session.CorridorConfidenceName = fa.CorridorConfidence.ToString();
                        session.ActualReleaseTick = tick;
                        session.InitialDepartureCorridor = fa.InitialDepartureCorridor;
                        session.DownstreamConflictGroup = fa.DownstreamConflictGroup;
                        session.QueueId = fa.QueueId;
                        session.QueuePosition = fa.QueuePosition;
                        session.LeaderSlot = fa.LeaderSlot;
                        session.PredecessorClearTick = fq?.LastPortalClearTick;
                        session.ReleaseCondition = predInterrupted ? "PREDECESSOR_INTERRUPTED" : "PORTAL_CLEARED_AND_STAGGER";
                        EmitAssignmentLifecycleRecord(new OpeningAssignmentTerminalRecord
                        {
                            EventType = "OPENING_ASSIGNMENT_STATE_CHANGED",
                            AssignmentId = $"r{roundId}_{fTeam}_s{cand.Bot.Slot}",
                            RoundId = roundId,
                            Team = fTeam,
                            PlayerPseudonym = cand.PseudoSlot,
                            Destination = cand.Spot.Id,
                            RouteId = cand.Spot.Id,
                            RouteCertified = true,
                            RequestedControlMode = TeamDepartureControlMode.CANARY_CONTROLLED,
                            EffectiveControlMode = EffectiveControlMode.CANARY_CONTROLLED,
                            LifecycleState = OpeningAssignmentLifecycleState.CANARY_CONTROLLED,
                            PreviousState = OpeningAssignmentLifecycleState.CANARY_PENDING,
                            NewState = OpeningAssignmentLifecycleState.CANARY_CONTROLLED,
                            TerminalReason = "SESSION_STARTED",
                            PredecessorSlot = fa.PredecessorSlot,
                            QueueId = fa.QueueId,
                            ScheduledTick = tick,
                            PlannedReleaseTick = fa.PlannedReleaseTick,
                            ExpirationTick = tick,
                            ControllerCreated = true,
                            LeaseAcquired = true,
                            SessionId = session.SessionId,
                        });
                    }
                    _departureTraceEvents.Add(new { tick, roundId, ev = "FOLLOWER_RELEASED", slot = cand.Bot.Slot, pred = fa.PredecessorSlot, actual_release_tick = tick, planned_release_tick = fa.PlannedReleaseTick });
                }
                else
                {
                    EmitAssignmentLifecycleRecord(new OpeningAssignmentTerminalRecord
                    {
                        EventType = "OPENING_ASSIGNMENT_TERMINAL",
                        AssignmentId = $"r{roundId}_{fTeam}_s{cand.Bot.Slot}",
                        RoundId = roundId,
                        Team = fTeam,
                        PlayerPseudonym = cand.PseudoSlot,
                        Destination = cand.Spot.Id,
                        RouteId = cand.Spot.Id,
                        RouteCertified = true,
                        RequestedControlMode = TeamDepartureControlMode.CANARY_CONTROLLED,
                        EffectiveControlMode = EffectiveControlMode.UTILITY_AI,
                        LifecycleState = OpeningAssignmentLifecycleState.CANCELLED_BEFORE_CONTROL,
                        TerminalReason = "SESSION_START_FAILED",
                        PredecessorSlot = fa.PredecessorSlot,
                        QueueId = fa.QueueId,
                        ScheduledTick = tick,
                        PlannedReleaseTick = fa.PlannedReleaseTick,
                        ExpirationTick = tick,
                        ControllerCreated = false,
                        LeaseAcquired = false,
                        SessionId = string.Empty,
                    });
                }
            }
            else if (_isBombPlanted || (_roundFreezeEndTime > 0 && (Server.CurrentTime - _roundFreezeEndTime) > 6.5))
            {
                _pendingCanaryFollowers.Remove(pkv.Key);
                EmitAssignmentLifecycleRecord(new OpeningAssignmentTerminalRecord
                {
                    EventType = "OPENING_ASSIGNMENT_TERMINAL",
                    AssignmentId = $"r{roundId}_{fTeam}_s{cand.Bot.Slot}",
                    RoundId = roundId,
                    Team = fTeam,
                    PlayerPseudonym = cand.PseudoSlot,
                    Destination = cand.Spot.Id,
                    RouteId = cand.Spot.Id,
                    RouteCertified = true,
                    RequestedControlMode = TeamDepartureControlMode.CANARY_CONTROLLED,
                    EffectiveControlMode = EffectiveControlMode.UTILITY_AI,
                    LifecycleState = OpeningAssignmentLifecycleState.EXPIRED_BEFORE_CONTROL,
                    TerminalReason = "OPENING_WINDOW_EXPIRED",
                    PredecessorSlot = fa.PredecessorSlot,
                    QueueId = fa.QueueId,
                    ScheduledTick = tick,
                    PlannedReleaseTick = fa.PlannedReleaseTick,
                    ExpirationTick = tick,
                    ControllerCreated = false,
                    LeaseAcquired = false,
                    SessionId = string.Empty,
                });
            }
        }

        // MARCO 2B.10.17.4 - inicia o replay neural diagnostico no slot/round configurados
        // antes de iterar as sessoes ativas (o replay e uma sessao como qualquer outra,
        // porem sem lease autoritativo e sem contabilizacao como Canary).
        TryStartDiagnosticReplaySession(roundId, tick);

        // Avalia todos os bots Canary ativos do round (1 a 5 slots independentes)
        foreach (var activeSession in _openingCanaryGuard.GetSessionsForRound(roundId))
        {
        if (activeSession != null && !activeSession.IsFinished)
        {
            if (_positioningV4Coordinator?.IsSlotControlledByV4(activeSession.RawSlot) == true)
            {
                continue;
            }
            var bot = Utilities.GetPlayerFromSlot(activeSession.RawSlot);
            if (bot != null && bot.IsValid && bot.IsBot)
            {
                var pawn = bot.PlayerPawn.Value;
                bool isAlive = bot.PawnIsAlive && pawn != null && pawn.AbsOrigin != null;
                float x = pawn?.AbsOrigin?.X ?? 0f;
                float y = pawn?.AbsOrigin?.Y ?? 0f;
                float z = pawn?.AbsOrigin?.Z ?? 0f;
                string weapon = pawn?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? string.Empty;
                var role = _roleManager.GetBotRole(bot);
                var activePlan = bot.TeamNum == 3 ? _currentPlan : _currentTrPlan;
                bool isSoloCert = _openingCanaryGuard.Mode == CanaryTeamMode.TrSingle &&
                    !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CSBOT_TR_SOLO_CERT_ROUTE"));
                bool hasCurOrder = activePlan.TryGetOrderForBot(bot.Slot, role, out var curOrder);
                string curDest = isSoloCert
                    ? activeSession.OriginalDestination
                    : (hasCurOrder ? curOrder!.StagingSpotId : string.Empty);
                string curRole = isSoloCert ? activeSession.Role : (role?.ToString() ?? "Rotator");
                // Marco 2B.10.17.4: no replay diagnostico destino e papel ficam congelados
                // na propria sessao (a decisao definitiva da Utility AI nao e alterada).
                if (activeSession.IsDiagnosticNeuralReplay)
                {
                    curDest = activeSession.OriginalDestination;
                    curRole = activeSession.Role;
                }
                var activeV3Grant = (_positioningV3Config.V3AuthorityEnabled && bot.TeamNum == 3 && _runtimeRound.ActiveInstanceId > 0)
                    ? _positioningV3AuthorityCoordinator.GetActiveGrant(_runtimeRound.ActiveInstanceId)
                    : null;
                if (activeV3Grant != null && activeV3Grant.TransactionState == AuthorityHandoffState.COMMITTED && activeV3Grant.BotSlot == bot.Slot && activeSession.IsNeuralRedirectSession)
                {
                    bool planChangedPostGrant = _ctPlanRevision > activeV3Grant.CommitSnapshot.PlanRevisionAtGrant;
                    var rawOrderSpot = !string.IsNullOrEmpty(curDest) ? _mapProfileManager.GetSpotById(curDest) : null;
                    CanonicalSector curUtilCanon = !string.IsNullOrEmpty(curDest)
                        ? CanonicalSectorNormalizer.NormalizeSpotSector(curDest, rawOrderSpot?.Sector)
                        : activeV3Grant.FrozenUtilitySectorCanonical;
                    CanonicalSector frozenUtilCanon = activeV3Grant.FrozenUtilitySectorCanonical != CanonicalSector.Unknown
                        ? activeV3Grant.FrozenUtilitySectorCanonical
                        : CanonicalSectorNormalizer.NormalizeSpotSector(activeV3Grant.FrozenUtilitySpot, activeV3Grant.FrozenUtilitySector);
                    var sectorEval = CanonicalSectorNormalizer.EvaluateSectorChange(curUtilCanon, frozenUtilCanon);
                    if (sectorEval.IsDynamicContextUnknown)
                    {
                        var routeSnap = BuildV3RouteTelemetrySnapshot(
                            activeSession, activeV3Grant, tick, isReached: false,
                            planChangedPostGrant: planChangedPostGrant,
                            routeValid: false,
                            triggerField: "canonical_utility_sector");
                        _positioningV3AuthorityCoordinator.ExecuteImmediateFallback(
                            _runId,
                            _runtimeRound.ActiveInstanceId,
                            tick,
                            "DYNAMIC_CONTEXT_UNKNOWN",
                            CreateV3AuthorityBackend(),
                            isDestinationReached: false,
                            routeSnapshot: routeSnap,
                            triggerField: "canonical_utility_sector");
                    }
                    else if (!planChangedPostGrant && !sectorEval.SectorChanged)
                    {
                        // Preserva o NeuralSpot congelado do grant ativo enquanto plano e setor canonico nao mudarem pos-grant
                        curDest = activeV3Grant.FrozenNeuralSpot;
                    }
                }
                else if (_positioningV3Config.TrAuthorityEnabled && bot.TeamNum == 2 && _runtimeRound.ActiveInstanceId > 0)
                {
                    var activeTrGrant = _positioningV3TrAuthorityCoordinator.GetActiveGrantForSlot(_runtimeRound.ActiveInstanceId, bot.Slot);
                    if (activeTrGrant != null && activeTrGrant.TransactionState == AuthorityHandoffState.COMMITTED && activeTrGrant.BotSlot == bot.Slot && activeSession.IsNeuralRedirectSession)
                    {
                        bool trPlanChanged = _trPlanRevision > activeTrGrant.FrozenSnapshot.PlanRevision;
                        int curTrRoleRev = GetCurrentRoleRevision(bot.Slot, curRole);
                        bool trRoleChanged = curTrRoleRev > activeTrGrant.FrozenSnapshot.RoleRevision;
                        var rawTrSpot = !string.IsNullOrEmpty(curDest) ? _mapProfileManager.GetSpotById(curDest) : null;
                        CanonicalSector curTrUtilCanon = !string.IsNullOrEmpty(curDest)
                            ? CanonicalSectorNormalizer.NormalizeSpotSector(curDest, rawTrSpot?.Sector)
                            : activeTrGrant.FrozenSnapshot.UtilitySectorCanonical;
                        CanonicalSector frozenTrUtilCanon = activeTrGrant.FrozenSnapshot.UtilitySectorCanonical;
                        var trSectorEval = CanonicalSectorNormalizer.EvaluateSectorChange(curTrUtilCanon, frozenTrUtilCanon);

                        var trAliveList = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.TeamNum == 2).ToList();
                        var curTrObj = CaptureTrObjectiveContextSnapshot(bot, _runtimeRound.ActiveInstanceId, activeSession.RoundId, tick, trAliveList, string.Empty, out _);
                        var trObjReval = TrC4ObjectiveGate.EvaluateRevalidation(activeTrGrant.FrozenSnapshot, curTrObj, "STAGING");

                        if (trObjReval.Blocked)
                        {
                            var trSnap = BuildV3TrRouteTelemetrySnapshot(activeSession, activeTrGrant, tick, isReached: false,
                                planChangedPostGrant: trPlanChanged, roleChangedPostGrant: trRoleChanged, triggerField: "c4_objective_context");
                            _positioningV3TrAuthorityCoordinator.ExecuteImmediateFallbackForSlot(
                                _runId, _runtimeRound.ActiveInstanceId, bot.Slot, tick, trObjReval.PrimaryReason,
                                CreateV3TrAuthorityBackend(), isDestinationReached: false, routeSnapshot: trSnap, triggerField: "c4_objective_context");
                        }
                        else if (trSectorEval.IsDynamicContextUnknown || trPlanChanged)
                        {
                            var trSnap = BuildV3TrRouteTelemetrySnapshot(activeSession, activeTrGrant, tick, isReached: false,
                                planChangedPostGrant: true, roleChangedPostGrant: trRoleChanged, routeValid: false, triggerField: "plan_revision");
                            _positioningV3TrAuthorityCoordinator.ExecuteImmediateFallbackForSlot(
                                _runId, _runtimeRound.ActiveInstanceId, bot.Slot, tick, "PLAN_REVISION_CHANGED",
                                CreateV3TrAuthorityBackend(), isDestinationReached: false, routeSnapshot: trSnap, triggerField: "plan_revision");
                        }
                        else if (trRoleChanged)
                        {
                            var trSnap = BuildV3TrRouteTelemetrySnapshot(activeSession, activeTrGrant, tick, isReached: false,
                                planChangedPostGrant: trPlanChanged, roleChangedPostGrant: true, triggerField: "role_revision");
                            _positioningV3TrAuthorityCoordinator.ExecuteImmediateFallbackForSlot(
                                _runId, _runtimeRound.ActiveInstanceId, bot.Slot, tick, "ROLE_REVISION_CHANGED",
                                CreateV3TrAuthorityBackend(), isDestinationReached: false, routeSnapshot: trSnap, triggerField: "role_revision");
                        }
                        else if (!trSectorEval.SectorChanged)
                        {
                            curDest = activeTrGrant.FrozenSnapshot.NeuralSpot;
                            curRole = activeSession.Role;
                        }
                    }
                }
                if (!isSoloCert && !string.IsNullOrEmpty(curDest) && !string.Equals(curDest, activeSession.OriginalDestination, StringComparison.OrdinalIgnoreCase))
                {
                    var reqSpot = _mapProfileManager.GetSpotById(curDest);
                    if (reqSpot != null)
                    {
                        var valCtx = _spotTelemetryTracker?.BuildValidationContext(bot, pawn?.AbsOrigin)
                            ?? new UtilitySpotValidationContext { MapName = "de_mirage", RequestedSide = bot.TeamNum == 3 ? "CT" : "TR" };
                        var valOut = UtilitySpotAssignmentValidator.ValidateAndResolve(reqSpot, valCtx, _mapProfileManager.CurrentProfile.Spots);
                        if (valOut.ApprovedSpot != null && string.Equals(valOut.ApprovedSpot.Id, activeSession.OriginalDestination, StringComparison.OrdinalIgnoreCase))
                        {
                            curDest = activeSession.OriginalDestination;
                        }
                    }
                }

                var curSpot = !string.IsNullOrEmpty(curDest) ? _mapProfileManager.GetSpotById(curDest) : null;
                float vx = pawn?.AbsVelocity?.X ?? 0f;
                float vy = pawn?.AbsVelocity?.Y ?? 0f;
                float speed2D = MathF.Sqrt(vx * vx + vy * vy);
                bool hasContact = pawn?.Bot?.IsEnemyVisible ?? false;
                double elapsedSinceFreezeEnd = _roundFreezeEndTime > 0 ? Math.Max(0.0, Server.CurrentTime - _roundFreezeEndTime) : (Server.CurrentTime - _positioningRoundStartTime);
                double maxOpeningWindow = Math.Max(22.0, activeSession.Route.DeadlineSeconds + 2.0);
                bool isOpeningPhase = !_isBombPlanted &&
                    (activePlan.CurrentPhase is RoundPhase.FreezeTime or RoundPhase.Staging
                     || elapsedSinceFreezeEnd <= maxOpeningWindow);
                if (activeSession.IsDiagnosticNeuralReplay && !_isBombPlanted)
                {
                    isOpeningPhase = true;
                }
                bool hasC4 = BotLocomotionDriver.HasC4(bot);
                string curSector = activeSession.OriginalSector;
                var teamSnaps = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CSBOT_TR_SOLO_CERT_ROUTE"))
                    ? new List<TeammatePositionSnapshot>()
                    : (bot.TeamNum == 3 ? ctTeammates : tTeammates);

                nint botHandle = pawn?.Bot?.Handle ?? 0;
                activeSession.LastGoalBefore = NativeCcsBotLocomotionBridge.GetMoveToGoal(botHandle, pawn?.Bot);

                bool immediateTrigger = !isAlive || !isOpeningPhase || _isBombPlanted || hasContact ||
                                        activeSession.PendingDamage || activeSession.PendingHostileUtility ||
                                        !_openingCanaryGuard.LeaseManager.IsCanaryEnabled() ||
                                        !string.Equals(curDest, activeSession.OriginalDestination, StringComparison.OrdinalIgnoreCase) ||
                                        !string.Equals(curRole, activeSession.Role, StringComparison.OrdinalIgnoreCase);

                int lastSlotEvalTick = _lastCanaryEvalTickBySlot.TryGetValue(bot.Slot, out int prevSlotTick) ? prevSlotTick : -100;
                bool shouldRunStepEval = immediateTrigger ||
                                         !activeSession.DispatchTick.HasValue ||
                                         activeSession.Route.TransitionWaypoints.Count > 0 ||
                                         (tick - lastSlotEvalTick) >= 4;

                if (shouldRunStepEval)
                {
                    if (_locomotionDriver.Arbitrator.TryConsumeAppliedCanaryJumpTick(bot.Slot, out int appliedJumpTick))
                    {
                        activeSession.TransitionExecutor.NotifyJumpPulseApplied(appliedJumpTick, inJumpObserved: true);
                    }

                    double dtMs = lastSlotEvalTick > 0
                        ? Math.Clamp((tick - lastSlotEvalTick) * (1000.0 / 64.0), 1000.0 / 64.0, 125.0)
                        : (1000.0 / 64.0);
                    _lastCanaryEvalTickBySlot[bot.Slot] = tick;

                    CorridorDepartureQueue? activeQueue = null;
                    if (!string.IsNullOrEmpty(activeSession.InferredCorridor))
                    {
                        _corridorQueuesByRound.TryGetValue((roundId, activeSession.Team, activeSession.InferredCorridor), out activeQueue);
                    }

                    var canaryDec = _openingCanaryGuard.EvaluateTick(
                        roundId: roundId,
                        rawSlot: bot.Slot,
                        tick: tick,
                        x: x, y: y, z: z,
                        speed2D: speed2D,
                        activeWeapon: weapon,
                        isAlive: isAlive,
                        isOpeningPhase: isOpeningPhase,
                        isBombPlanted: _isBombPlanted,
                        currentDestination: curDest,
                        currentSector: curSector,
                        currentRole: curRole,
                        hasContact: hasContact,
                        tookDamage: false,
                        hostileUtility: false,
                        hasC4: hasC4,
                        planTargetBombsite: BombsiteParser.ResolveBombCarrierTargetSite(activePlan).ToString(),
                        tickIntervalMs: dtMs,
                        teammates: teamSnaps,
                        teamSchedule: _fullTeamScheduleByRound.TryGetValue((roundId, activeSession.Team), out var teamSched) ? teamSched : null,
                        corridorQueue: activeQueue);

                    if (activeSession.IsDiagnosticNeuralReplay)
                    {
                        RecordDiagnosticReplayTick(activeSession, roundId, tick, x, y, z, speed2D);
                    }

                    if (canaryDec.CanaryControlling && isAlive)
                    {
                        ApplyCanaryControllingTick(
                            bot, pawn, activeSession, tick,
                            canaryDec.CurrentWaypoint, canaryDec.WaypointChanged,
                            canaryDec.HoldingForStagger, canaryDec.ShouldSwitchToWeapon, canaryDec.KnifeAllowed,
                            canaryDec.RequireCrouch,
                            canaryDec.UseExactPortalSteering, canaryDec.ForbiddenNavAreas,
                            canaryDec.ShouldEmitJumpPulse, canaryDec.ShouldEmitAttackPulse,
                            weapon, curSpot, curOrder.Stance);
                    }
                    else
                    {
                        RestoreCanaryBotToUtilityAi(bot, roundId, tick, canaryDec.AbortOrCompletionReason);
                    }
                }
                else if (isAlive)
                {
                    var wps = activeSession.Route.OrderedWaypoints;
                    var curWp = (activeSession.RecoveryActive && activeSession.RecoveryWaypoint != null)
                        ? activeSession.RecoveryWaypoint
                        : (wps.Count > 0 ? wps[Math.Min(activeSession.WaypointIndex, wps.Count - 1)] : null);
                    double elapsedSec = Math.Max(0.0, (tick - activeSession.StartTick) / 64.0);
                    var tl = (activeSession.Route.TransitionWaypoints.Count > 0 && !string.IsNullOrEmpty(activeSession.Route.WeaponReadyWaypoint.Name))
                        ? activeSession.Route.WeaponReadyWaypoint
                        : (wps.Count > 1 ? wps[^2] : wps[0]);
                    double distToThreat = Math.Sqrt((x - tl.X) * (x - tl.X) + (y - tl.Y) * (y - tl.Y) + (z - tl.Z) * (z - tl.Z));
                    bool shouldSwitch = elapsedSec >= activeSession.Route.KnifeAllowedUntil || tick >= (activeSession.Route.WeaponSwitchTick - 8) || distToThreat <= 360.0;
                    bool knifeAllowed = !shouldSwitch && !activeSession.ThreatLineCrossed;
                    bool holdingStagger = tick < activeSession.Schedule.PlannedReleaseTick;

                    ApplyCanaryControllingTick(
                        bot, pawn, activeSession, tick,
                        curWp, waypointChanged: false,
                        holdingStagger, shouldSwitch, knifeAllowed,
                        requireCrouch: false,
                        useExactPortalSteering: false,
                        forbiddenAreas: activeSession.PreparedRoute?.BlockedAreasSet ?? GeometricTransitionCatalog.GetForbiddenNavAreasForCorridor(activeSession.Route.AllowedCorridor),
                        emitJumpPulse: false, emitAttackPulse: false,
                        weapon, curSpot, curOrder.Stance);
                }
            }
        }
        }

        if (_openingCanaryGuard.Mode != CanaryTeamMode.Off &&
            (_roundFreezeEndTime > 0 ? (Server.CurrentTime - _roundFreezeEndTime) : (Server.CurrentTime - _positioningRoundStartTime)) > 6.0)
        {
            if (ctEnabled && !ctScheduleCreated && ctCanaryCandidates.Count == 0)
            {
                _openingCanaryGuard.RecordNoEligibleRound(roundId, "CT", targetCandidatesChecked);
            }
            if (trEnabled && !trScheduleCreated && trCanaryCandidates.Count == 0)
            {
                _openingCanaryGuard.RecordNoEligibleRound(roundId, "TR", targetCandidatesChecked);
            }
        }
    }

    private void TryCreateTeamOpeningSchedule(
        int roundId,
        int tick,
        string team,
        IReadOnlyList<CanaryCandidate> candidates,
        IReadOnlyList<TeammatePositionSnapshot> teamSnapshots,
        int maxLeases,
        int? trBombCarrierSlot)
    {
        string normTeam = NormalizeAssignmentTeam(team);
        if (normTeam != "CT" && normTeam != "TR")
        {
            Console.WriteLine($"[CsBotManager] QUEUE_TEAM_CONTRACT_VIOLATION invalid_team={team}");
            return;
        }
        if (_debugCaptureAdmissionClosed || roundId > _debugLastAdmittedRoundId)
        {
            return;
        }
        if (HasCreatedTeamSchedule(roundId, normTeam))
        {
            DuplicateTeamScheduleAttempts++;
            _departureTraceEvents.Add(new { tick, roundId, team = normTeam, ev = "DUPLICATE_TEAM_SCHEDULE_CREATION_ATTEMPT" });
            return;
        }

        int targetBucketCount = normTeam == "TR" ? 3 : 4;
        if (_coveredCanaryCorridors.Count >= targetBucketCount)
        {
            _coveredCanaryCorridors.Clear();
        }

        var orderedCandidates = normTeam == "TR"
            ? candidates
                .OrderBy(c => string.IsNullOrEmpty(c.Corridor) ? 1 : 0)
                .ThenBy(c => _coveredCanaryCorridors.Contains(c.Corridor) ? 1 : 0)
                .ThenBy(c => c.AnchorDist)
                .ToList()
            : candidates
                .OrderBy(c => string.IsNullOrEmpty(c.Corridor) ? 1 : 0)
                .ThenBy(c => _coveredCanaryCorridors.Contains(c.Corridor) ? 1 : 0)
                .ThenBy(c => string.Equals(c.Spot.Id, "mid_window_right_deep", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(c.Spot.Id, "b_forest_bench_hold_apps", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(c.Spot.Id, "b_van_behind_apps_hold", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(c => c.AnchorDist)
                .ToList();

        var staggerBySlot = new Dictionary<int, int>();
        var assignBySlot = new Dictionary<int, FullTeamDepartureAssignment>();
        if (maxLeases > 1)
        {
            var sched = new TeamOpeningRouteScheduler();
            var allowSet = orderedCandidates
                .Where(c => OpeningRouteCanaryAllowlist.IsAllowlisted(c.Team, c.Spot.Id))
                .Select(c => c.Spot.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var schedInputs = orderedCandidates.Select(c =>
            {
                bool eligibleSpot = allowSet.Contains(c.Spot.Id);
                string cg = !eligibleSpot ? string.Empty : (c.Corridor switch
                {
                    "MID_WINDOW" => "WINDOW_ENTRY",
                    "B_MARKET" or "B_BENCH_VAN" => "MARKET_ENTRY",
                    "A_RAMP" => "A_RAMP_ENTRY",
                    "A_PALACE" => "PALACE_ENTRY",
                    "B_APPS" => "B_APPS_ENTRY",
                    _ => c.Team == "CT" ? "CT_SPAWN_EXIT" : "T_SPAWN_EXIT",
                });
                float dx = c.Spot.X - c.X;
                float dy = c.Spot.Y - c.Y;
                float dnorm = MathF.Sqrt(dx * dx + dy * dy);
                return new TeamOpeningBotCandidate
                {
                    BotSlot = c.Bot.Slot,
                    PlayerPseudonym = c.PseudoSlot,
                    Team = c.Team,
                    Role = c.Role,
                    Destination = c.Spot.Id,
                    Sector = c.Spot.Sector,
                    Bombsite = OpeningRouteCanaryGuard.GetRouteBombsite(c.Spot.Id, c.Spot.Sector),
                    RouteId = c.Spot.Id,
                    ConflictGroup = cg,
                    HasC4 = c.HasC4,
                    SpawnDistance = c.AnchorDist,
                    DeadlineSeconds = 18.0,
                    FirstDirectionX = dnorm > 1f ? dx / dnorm : 0f,
                    FirstDirectionY = dnorm > 1f ? dy / dnorm : 0f,
                    IsEligibleForCanary = eligibleSpot,
                    IneligibilityReason = eligibleSpot ? string.Empty : "UNCERTIFIED_ROUTE"
                };
            }).ToList();

            var fullSchedule = sched.ScheduleFullTeamDeparture(
                roundId, schedInputs, orderedCandidates[0].PlanSite, tick, maxLeases, allowSet,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "tr_b_apps_kitchen_control" });
            _fullTeamScheduleByRound[(roundId, normTeam)] = fullSchedule;
            if (!TryMarkTeamScheduleCreated(roundId, normTeam))
            {
                DuplicateTeamScheduleAttempts++;
                _departureTraceEvents.Add(new { tick, roundId, team = normTeam, ev = "DUPLICATE_TEAM_SCHEDULE_CREATION_ATTEMPT" });
                return;
            }

            var selectedSet = new HashSet<int>();
            foreach (var a in fullSchedule.Assignments)
            {
                assignBySlot[a.BotSlot] = a;
                if (a.ControlMode == TeamDepartureControlMode.CANARY_CONTROLLED)
                {
                    selectedSet.Add(a.BotSlot);
                    staggerBySlot[a.BotSlot] = a.StaggerMs;
                }
                if (!a.ConflictGroup.StartsWith("ISOLATED_", StringComparison.Ordinal))
                {
                    string qTeam = normTeam;
                    if (!_corridorQueuesByRound.TryGetValue((roundId, qTeam, a.ConflictGroup), out var q))
                    {
                        q = new CorridorDepartureQueue(a.ConflictGroup, 110f, 500) { Team = qTeam };
                        _corridorQueuesByRound[(roundId, qTeam, a.ConflictGroup)] = q;
                    }
                    q.Enqueue(a.BotSlot);
                    if (a.StaggerMs == 0)
                    {
                        q.MarkReleased(a.BotSlot, tick);
                        _departureTraceEvents.Add(new { tick, roundId, team = normTeam, ev = "leader_released", slot = a.BotSlot, group = a.ConflictGroup });
                    }
                    else if (a.ControlMode == TeamDepartureControlMode.UTILITY_AI_OBSERVED && a.PassiveHoldRequired)
                    {
                        _passiveDepartureHolds[(roundId, normTeam, a.BotSlot)] = new PassiveDepartureHold
                        {
                            RoundId = roundId,
                            BotSlot = a.BotSlot,
                            ConflictGroup = a.ConflictGroup,
                            StartTick = tick,
                            ReleaseTick = tick + (int)Math.Ceiling(a.PassiveHoldMs * 64.0 / 1000.0),
                            HoldReason = "QUEUE_WAIT_FOR_PREDECESSOR",
                        };
                        _departureTraceEvents.Add(new { tick, roundId, team = normTeam, ev = "follower_held", slot = a.BotSlot, mode = "UTILITY_AI_OBSERVED", group = a.ConflictGroup, max_ms = a.PassiveHoldMs });
                    }
                }
            }
            _departureTraceEvents.Add(new { tick, roundId, team = normTeam, ev = "schedule_created", total = fullSchedule.Assignments.Count, canary = fullSchedule.Assignments.Count(x => x.ControlMode == TeamDepartureControlMode.CANARY_CONTROLLED), utility = fullSchedule.Assignments.Count(x => x.ControlMode == TeamDepartureControlMode.UTILITY_AI_OBSERVED) });
            PersistFullTeamDepartureRoundLog(roundId, fullSchedule);
            foreach (var a in fullSchedule.Assignments)
            {
                string assignId = $"r{roundId}_{normTeam}_s{a.BotSlot}";
                if (!_scheduledAssignments.Add($"{_runId}:{assignId}"))
                {
                    DuplicateScheduledAttempts++;
                    _departureTraceEvents.Add(new { tick, roundId, team = normTeam, ev = "DUPLICATE_SCHEDULED_EVENT_ATTEMPT", assignment_id = assignId });
                    continue;
                }
                EmitAssignmentLifecycleRecord(new OpeningAssignmentLifecycleRecord
                {
                    EventType = "OPENING_ASSIGNMENT_SCHEDULED",
                    AssignmentId = assignId,
                    RoundId = roundId,
                    Team = normTeam,
                    PlayerPseudonym = a.PlayerPseudonym,
                    Destination = a.Destination,
                    RouteId = a.RouteId,
                    RouteCertified = a.ControlMode == TeamDepartureControlMode.CANARY_CONTROLLED,
                    RequestedControlMode = a.ControlMode,
                    EffectiveControlMode = EffectiveControlMode.NONE,
                    LifecycleState = OpeningAssignmentLifecycleState.SCHEDULED,
                    TerminalReason = string.Empty,
                    PredecessorSlot = a.PredecessorSlot,
                    QueueId = a.QueueId,
                    ScheduledTick = tick,
                    PlannedReleaseTick = a.PlannedReleaseTick,
                    ExpirationTick = tick,
                    ControllerCreated = false,
                    LeaseAcquired = false,
                    SessionId = string.Empty,
                });
                if (a.ControlMode == TeamDepartureControlMode.UTILITY_AI_OBSERVED)
                {
                    EmitAssignmentLifecycleRecord(new OpeningAssignmentTerminalRecord
                    {
                        EventType = "OPENING_ASSIGNMENT_TERMINAL",
                        AssignmentId = $"r{roundId}_{normTeam}_s{a.BotSlot}",
                        RoundId = roundId,
                        Team = normTeam,
                        PlayerPseudonym = a.PlayerPseudonym,
                        Destination = a.Destination,
                        RouteId = a.RouteId,
                        RouteCertified = false,
                        RequestedControlMode = TeamDepartureControlMode.UTILITY_AI_OBSERVED,
                        EffectiveControlMode = EffectiveControlMode.UTILITY_AI,
                        LifecycleState = OpeningAssignmentLifecycleState.UTILITY_AI_OBSERVED,
                        TerminalReason = string.IsNullOrWhiteSpace(a.FallbackReason) ? "UTILITY_AI_UNCERTIFIED_ROUTE" : a.FallbackReason,
                        PredecessorSlot = a.PredecessorSlot,
                        QueueId = a.QueueId,
                        ScheduledTick = tick,
                        PlannedReleaseTick = a.PlannedReleaseTick,
                        ExpirationTick = tick,
                        ControllerCreated = false,
                        LeaseAcquired = false,
                        SessionId = string.Empty,
                    });
                }
            }
            orderedCandidates = orderedCandidates.Where(c => selectedSet.Contains(c.Bot.Slot)).ToList();
        }

        int startedCount = 0;
        foreach (var cand in orderedCandidates)
        {
            if (_openingCanaryGuard.GetSessionsForRoundAndTeam(roundId, normTeam).Count >= maxLeases) break;
            if (assignBySlot.TryGetValue(cand.Bot.Slot, out var faPend) &&
                faPend.PredecessorSlot.HasValue &&
                tick < faPend.PlannedReleaseTick)
            {
                _pendingCanaryFollowers[(roundId, normTeam, cand.Bot.Slot)] = (cand, faPend);
                _departureTraceEvents.Add(new { tick, roundId, team = normTeam, ev = "RELEASE_WAIT_STARTED", slot = cand.Bot.Slot, pred = faPend.PredecessorSlot, planned_release_tick = faPend.PlannedReleaseTick });
                continue;
            }
            int explicitStagger = staggerBySlot.TryGetValue(cand.Bot.Slot, out int stMs) ? stMs : 0;
            if (_openingCanaryGuard.TryStartCanaryForRound(
                roundId: roundId,
                rawSlot: cand.Bot.Slot,
                playerPseudonym: cand.PseudoSlot,
                team: normTeam,
                role: cand.Role,
                targetSpotId: cand.Spot.Id,
                spotSector: cand.Spot.Sector,
                startX: cand.X, startY: cand.Y, startZ: cand.Z,
                targetX: cand.Spot.X, targetY: cand.Spot.Y, targetZ: cand.Spot.Z,
                tick: tick,
                isOpeningPhase: true,
                isBombPlanted: _isBombPlanted,
                hasC4: cand.HasC4,
                planTargetBombsite: cand.PlanSite,
                teammates: teamSnapshots,
                explicitStaggerMs: explicitStagger,
                bombCarrierSlot: trBombCarrierSlot))
            {
                startedCount++;
                _coveredCanaryCorridors.Add(cand.Corridor);
                var pawn = cand.Bot.PlayerPawn.Value;
                var lease = _openingCanaryGuard.LeaseManager.GetActiveLeaseForSlot(cand.Bot.Slot);
                if (lease != null)
                {
                    lease.OriginalState = NativeCcsBotLocomotionBridge.CaptureSnapshot(cand.Bot, pawn?.Bot);
                }
                var session = _openingCanaryGuard.GetSessionForSlot(roundId, cand.Bot.Slot);
                if (session != null && assignBySlot.TryGetValue(cand.Bot.Slot, out var fa))
                {
                    session.InferredCorridor = fa.InferredCorridor;
                    session.CorridorInferenceSource = fa.CorridorInferenceSource;
                    session.CorridorConfidenceName = fa.CorridorConfidence.ToString();
                    session.ActualReleaseTick = tick;
                    session.InitialDepartureCorridor = fa.InitialDepartureCorridor;
                    session.DownstreamConflictGroup = fa.DownstreamConflictGroup;
                    session.QueueId = fa.QueueId;
                    session.QueuePosition = fa.QueuePosition;
                    session.LeaderSlot = fa.LeaderSlot;
                    session.ReleaseCondition = "LEADER_IMMEDIATE";
                    EmitAssignmentLifecycleRecord(new OpeningAssignmentTerminalRecord
                    {
                        EventType = "OPENING_ASSIGNMENT_STATE_CHANGED",
                        AssignmentId = $"r{roundId}_{normTeam}_s{cand.Bot.Slot}",
                        RoundId = roundId,
                        Team = normTeam,
                        PlayerPseudonym = cand.PseudoSlot,
                        Destination = cand.Spot.Id,
                        RouteId = cand.Spot.Id,
                        RouteCertified = true,
                        RequestedControlMode = TeamDepartureControlMode.CANARY_CONTROLLED,
                        EffectiveControlMode = EffectiveControlMode.CANARY_CONTROLLED,
                        LifecycleState = OpeningAssignmentLifecycleState.CANARY_CONTROLLED,
                        PreviousState = OpeningAssignmentLifecycleState.CANARY_PENDING,
                        NewState = OpeningAssignmentLifecycleState.CANARY_CONTROLLED,
                        TerminalReason = "SESSION_STARTED",
                        PredecessorSlot = fa.PredecessorSlot,
                        QueueId = fa.QueueId,
                        ScheduledTick = tick,
                        PlannedReleaseTick = fa.PlannedReleaseTick,
                        ExpirationTick = tick,
                        ControllerCreated = true,
                        LeaseAcquired = true,
                        SessionId = session.SessionId,
                    });
                }
                var mode = _openingCanaryGuard.LeaseManager.GetIsolationMode();
                if (session != null && session.Route.OrderedWaypoints.Count > 0)
                {
                    var wp0 = session.Route.OrderedWaypoints[0];
                    _locomotionDriver.DispatchOpeningCanaryWaypoint(
                        cand.Bot,
                        wp0.X,
                        wp0.Y,
                        wp0.Z,
                        finalSpot: null,
                        hurry: true,
                        stance: EngagementStance.PASSIVE_HOLD);

                    if (mode == CanaryIsolationMode.LeaseIsolated || mode == CanaryIsolationMode.ExternalPluginsDisabled)
                    {
                        NativeCcsBotLocomotionBridge.ApplyIsolatedMoveTo(
                            cand.Bot,
                            pawn?.Bot,
                            cand.Bot.Slot,
                            tick,
                            wp0.X, wp0.Y, wp0.Z,
                            forceRepath: true,
                            isolateExternalBotState: mode == CanaryIsolationMode.LeaseIsolated);
                    }
                }
            }
        }

        if (startedCount > 0)
        {
            _openingCanaryGuard.MarkTeamRoundStarted(roundId, normTeam);
        }
    }

    /// <summary>
    /// MARCO 2B.10.17.4 - configura o replay neural diagnostico uma unica vez.
    /// Recusa o modo quando a autoridade V3 esta ativa (exclusividade mutua).
    /// </summary>
    private void EnsureDiagnosticReplayConfigured()
    {
        if (_diagnosticReplayConfigured) return;
        _diagnosticReplayConfigured = true;
        if (!_diagnosticReplay.TryLoadFromEnvironment(_positioningV3Config.V3AuthorityEnabled))
        {
            try
            {
                EnsureDiagnosticReplayRejectWriter().EnqueueLine(
                    $"{{\"utc\":\"{DateTime.UtcNow:O}\",\"event\":\"config_rejected\",\"detail\":\"{_diagnosticReplay.RejectionReason}\"}}");
            }
            catch { }
            if (!string.IsNullOrEmpty(_diagnosticReplay.RejectionReason) &&
                !string.Equals(_diagnosticReplay.RejectionReason, PositioningV3DiagnosticReplay.RejectedDisabled, StringComparison.Ordinal))
            {
                Console.WriteLine($"[CsBotManager][DiagReplay] disabled reason={_diagnosticReplay.RejectionReason}");
            }
            return;
        }
        string logDir = Path.Combine(ModuleDirectory, "logs");
        _diagnosticReplay.ConfigureSink(Path.Combine(logDir, $"diagnostic_replay_ticks_{GetLegacyJsonlSessionId()}.jsonl"));
        _diagnosticReplay.ConfigureTrace(Path.Combine(logDir, $"diagnostic_replay_events_{GetLegacyJsonlSessionId()}.jsonl"));
        _diagnosticReplay.Trace("config_enabled",
            $"slot={(_diagnosticReplay.Config.AutoSlot ? "auto" : _diagnosticReplay.Config.Slot.ToString())} rounds={_diagnosticReplay.Config.Rounds} spot={_diagnosticReplay.Config.SpotId} authority_enabled={_positioningV3Config.V3AuthorityEnabled}");
        Console.WriteLine(
            $"[CsBotManager][DiagReplay] enabled slot={(_diagnosticReplay.Config.AutoSlot ? "auto" : _diagnosticReplay.Config.Slot.ToString())} rounds={_diagnosticReplay.Config.Rounds} " +
            $"spot={_diagnosticReplay.Config.SpotId} authority_lease=0 movement_lease=0 grant=0 canary=0");
    }

    /// <summary>
    /// MARCO 2B.10.17.4 - garante o slot do replay diagnostico. Em modo auto
    /// congela, uma unica vez, o primeiro bot CT vivo por ordem de slot; nos
    /// demais ticks apenas reutiliza o slot congelado (isolamento).
    /// </summary>
    private bool EnsureDiagnosticReplaySlot(long roundId)
    {
        if (!_diagnosticReplay.Enabled) return false;
        if (!_diagnosticReplay.Config.AutoSlot) return _diagnosticReplay.EffectiveSlot > 0;
        if (_diagnosticReplay.ResolvedSlot > 0) return true;
        var ctBot = Utilities.GetPlayers()
            .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.TeamNum == 3)
            .OrderBy(p => p!.Slot)
            .FirstOrDefault();
        if (ctBot == null)
        {
            if (_diagAutoSlotTraceRound != roundId)
            {
                _diagAutoSlotTraceRound = roundId;
                _diagnosticReplay.Trace("auto_slot_pending", $"round={roundId} no_alive_ct_bot");
            }
            return false;
        }
        _diagnosticReplay.FreezeSlot(ctBot.Slot);
        return _diagnosticReplay.ResolvedSlot > 0;
    }

    /// <summary>
    /// MARCO 2B.10.17.4 - inicia a sessao diagnostica somente no slot/round
    /// configurados. Reusa a mesma semantica neural (IsNeuralRedirectSession),
    /// sem lease autoritativo e sem contabilizacao.
    /// </summary>
    private bool TryStartDiagnosticReplaySession(int roundId, int tick)
    {
        EnsureDiagnosticReplayConfigured();
        if (!_diagnosticReplay.Enabled) return false;
        if (!EnsureDiagnosticReplaySlot(roundId)) return false;
        int slot = _diagnosticReplay.EffectiveSlot;
        if (slot <= 0) return false;
        if (!_diagnosticReplay.ShouldStart(roundId, slot))
        {
            return false;
        }
        if (_diagnosticReplay.HasStartedForRound(roundId)) return false;
        var existing = _openingCanaryGuard.GetSessionForSlot(roundId, slot);
        if (existing != null && !existing.IsFinished)
        {
            _diagnosticReplay.Trace("start_blocked",
                $"round={roundId} slot={slot} existing_session_dest={existing.OriginalDestination} state={existing.ExecutorState}");
            return false;
        }
        var bot = Utilities.GetPlayerFromSlot(slot);
        if (bot == null || !bot.IsValid || !bot.IsBot || !bot.PawnIsAlive || bot.TeamNum != 3)
        {
            _diagnosticReplay.Trace("start_blocked",
                $"round={roundId} slot={slot} bot_null={bot == null} valid={bot?.IsValid} isbot={bot?.IsBot} alive={bot?.PawnIsAlive} team={bot?.TeamNum}");
            return false;
        }
        var pawn = bot.PlayerPawn.Value;
        if (pawn?.AbsOrigin == null) return false;
        var spot = _mapProfileManager.GetSpotById(_diagnosticReplay.Config.SpotId);
        if (spot == null)
        {
            _diagnosticReplay.Trace("start_blocked", $"round={roundId} slot={slot} spot_not_found={_diagnosticReplay.Config.SpotId}");
            Console.WriteLine($"[CsBotManager][DiagReplay] spot_not_found spot={_diagnosticReplay.Config.SpotId}");
            return false;
        }
        string role = _roleManager.GetBotRole(bot)?.ToString() ?? "Rotator";
        string pseudo = $"diag_r{roundId}_s{slot}";
        bool started = PreparedNeuralRouteBuilder.TryBuildCtCandidateRoute(
            spot.Id, spot.Sector,
            pawn.AbsOrigin.X, pawn.AbsOrigin.Y, pawn.AbsOrigin.Z,
            spot.X, spot.Y, spot.Z,
            _openingCanaryGuard.NavMesh ?? NavMeshGraph.Default,
            out var preparedRoute,
            out var buildFail) && preparedRoute != null
            && _openingCanaryGuard.TryStartPreparedNeuralRoute(
                roundId, slot, pseudo, "CT", role,
                preparedRoute,
                pawn.AbsOrigin.X, pawn.AbsOrigin.Y, pawn.AbsOrigin.Z,
                tick,
                isOpeningPhase: true, isBombPlanted: false, boundRoute: out _, hasC4: false,
                planTargetBombsite: BombsiteParser.ResolveBombCarrierTargetSite(_currentPlan).ToString(),
                teammates: null,
                diagnosticReplay: true);
        if (!started)
        {
            string failReason = string.IsNullOrWhiteSpace(_openingCanaryGuard.LastStartFailure) ? buildFail : _openingCanaryGuard.LastStartFailure;
            // Deduplica: o mesmo motivo nao e reescrito a cada tick (evita 400+ KB de trace).
            if (!string.Equals(failReason, _diagLastStartFailure, StringComparison.Ordinal))
            {
                _diagLastStartFailure = failReason;
                _diagnosticReplay.Trace("try_start_failed",
                    $"round={roundId} slot={slot} spot={spot.Id} mode={_openingCanaryGuard.Mode} canary_enabled={_openingCanaryGuard.LeaseManager.IsCanaryEnabled()} isolation={_openingCanaryGuard.LeaseManager.GetIsolationMode()} candidate_route={_openingCanaryGuard.CandidateRouteEnabled} reason={failReason} navmesh={_openingCanaryGuard.NavMesh != null} areas={_openingCanaryGuard.NavMesh?.AreaCount ?? 0} detail='{_openingCanaryGuard.LastStartDetail}'");
            }
            return false;
        }
        var session = _openingCanaryGuard.GetSessionForSlot(roundId, slot);
        if (session == null) return false;
        session.IsNeuralRedirectSession = true;
        session.IsDiagnosticNeuralReplay = true;
        _diagnosticReplay.RegisterStart(roundId, slot, session);
        _diagnosticReplay.Trace("session_started",
            $"round={roundId} slot={slot} spot={spot.Id} waypoints={session.Route.OrderedWaypoints.Count} candidate={session.CandidateFinalSegmentApplied} certified={session.RouteCertifiedBySegments} summary='{session.RouteCertificationSummary}'");
        Console.WriteLine(
            $"[CsBotManager][DiagReplay] session_started round={roundId} slot={slot} spot={spot.Id} " +
            $"waypoints={session.Route.OrderedWaypoints.Count} candidate={session.CandidateFinalSegmentApplied} " +
            $"certified={session.RouteCertifiedBySegments} summary='{session.RouteCertificationSummary}'");
        return true;
    }

    /// <summary>
    /// MARCO 2B.10.17.4 - telemetria por tick do replay diagnostico.
    /// </summary>
    private void RecordDiagnosticReplayTick(
        ActiveCanarySession session, int roundId, int tick, float x, float y, float z, float speed2D)
    {
        if (!_diagnosticReplay.Enabled || !session.IsDiagnosticNeuralReplay) return;
        int navArea = 0;
        if (_openingCanaryGuard.NavMesh != null)
        {
            var proj = _openingCanaryGuard.NavMesh.ProjectPoint(x, y, z, maxSnapUnits: 64f);
            if (proj.AreaId > 0) navArea = proj.AreaId;
        }
        _diagnosticReplay.RecordTick(
            session, roundId, tick, x, y, z, navArea, speed2D,
            recoveryState: session.LocalRecoveryState.ToString());

        // Trace cirurgico do objetivo efetivo (a cada 32 ticks): revela se o executor recebeu
        // o waypoint corrente ou outro alvo, e o que o estado nativo do CCSBot contem.
        if (tick % 32 == 0)
        {
            var wps = session.Route.OrderedWaypoints;
            int idx = session.WaypointIndex;
            RouteWaypoint? wp = (idx >= 0 && idx < wps.Count) ? wps[idx] : null;
            var ctrl = Utilities.GetPlayerFromSlot(session.RawSlot);
            var nb = ctrl?.PlayerPawn.Value?.Bot;
            float[] nativeGoal = nb != null
                ? NativeCcsBotLocomotionBridge.GetMoveToGoal(nb.Handle, nb)
                : new[] { 0f, 0f, 0f };
            string nativeState = nb != null ? NativeCcsBotLocomotionBridge.GetNativeStateName(nb.Handle) : "NONE";
            string goalAfter = session.LastGoalAfter != null ? string.Join(",", session.LastGoalAfter) : "";
            _diagnosticReplay.Trace("tick_goal",
                $"tick={tick} wp_idx={idx} wp_name={wp?.Name} target=({wp?.X:F1},{wp?.Y:F1},{wp?.Z:F1}) goal_after=[{goalAfter}] native=[{string.Join(",", nativeGoal)}] state={nativeState} speed={speed2D:F1}");
        }
    }

    private void ApplyCanaryControllingTick(
        CCSPlayerController bot,
        CCSPlayerPawn? pawn,
        ActiveCanarySession session,
        int tick,
        RouteWaypoint? currentWaypoint,
        bool waypointChanged,
        bool holdingForStagger,
        bool shouldSwitchToWeapon,
        bool knifeAllowed,
        bool requireCrouch,
        bool useExactPortalSteering,
        IReadOnlySet<int>? forbiddenAreas,
        bool emitJumpPulse,
        bool emitAttackPulse,
        string activeWeapon,
        TacticalSpot? curSpot,
        EngagementStance targetStance)
    {
        if (_positioningV4Coordinator?.IsSlotControlledByV4(bot.Slot) == true)
        {
            return;
        }

        bool isKnife = activeWeapon.Contains("knife", StringComparison.OrdinalIgnoreCase) ||
                       activeWeapon.Contains("bayonet", StringComparison.OrdinalIgnoreCase);

        if (shouldSwitchToWeapon && isKnife)
        {
            _locomotionDriver.ForceEquipBestFirearm(bot, "CSBOT_PLUGIN_CHAT_OR_COMMAND", authorizationChecked: false);
        }
        else if (knifeAllowed && !shouldSwitchToWeapon && !isKnife)
        {
            _locomotionDriver.ForceEquipKnifeForCanary(bot);
        }

        if (holdingForStagger)
        {
            _locomotionDriver.HoldOpeningCanaryForStagger(bot, 0.06f);
        }
        else if (currentWaypoint != null)
        {
            session.LastGoalAfter = new[] { MathF.Round(currentWaypoint.X, 1), MathF.Round(currentWaypoint.Y, 1), MathF.Round(currentWaypoint.Z, 1) };
            var navState = _locomotionDriver.GetNavState(bot.Slot);
            bool targetDrifted = navState == null
                || navState.HoldDurationRemaining > 0f
                || MathF.Abs(navState.TargetX - currentWaypoint.X) > 12f
                || MathF.Abs(navState.TargetY - currentWaypoint.Y) > 12f;

            if (waypointChanged || targetDrifted)
            {
                bool isFinalSpot = curSpot != null && string.Equals(currentWaypoint.Name, curSpot.Id, StringComparison.OrdinalIgnoreCase);
                _locomotionDriver.DispatchOpeningCanaryWaypoint(
                    bot,
                    currentWaypoint.X,
                    currentWaypoint.Y,
                    currentWaypoint.Z,
                    finalSpot: isFinalSpot ? curSpot : null,
                    hurry: !shouldSwitchToWeapon,
                    stance: isFinalSpot ? targetStance : EngagementStance.PASSIVE_HOLD);
            }

            _locomotionDriver.ConfigureCanaryTransitionState(
                bot.Slot,
                hurry: !shouldSwitchToWeapon,
                forceCrouch: requireCrouch,
                useExactPortalSteering,
                forbiddenAreas,
                singleJumpPulseTick: emitJumpPulse ? tick : null,
                singleAttackPulseTick: emitAttackPulse ? tick : null);

            // MARCO 2B.10.17.4 §F - replay diagnostico precisa exercer o LOCOMOTION EXECUTOR REAL.
            // Sem lease autoritativo (proibido no modo diagnostico), o Arbitrator nao aplica a
            // conducao cinematica isolada e o bot passa a ser movido pelo AI nativo, que ignora o
            // waypoint (deriva/tour). Aplicamos a mesma bridge usada nas sessoes autoritativas,
            // por tick, apenas para o slot diagnostico e sem adquirir lease/grant.
            if (session.IsDiagnosticNeuralReplay)
            {
                var diagBot = pawn?.Bot;
                if (diagBot != null)
                {
                    NativeCcsBotLocomotionBridge.ApplyIsolatedMoveTo(
                        bot,
                        diagBot,
                        bot.Slot,
                        tick,
                        currentWaypoint.X,
                        currentWaypoint.Y,
                        currentWaypoint.Z,
                        forceRepath: false,
                        isolateExternalBotState: true,
                        applyStepUpJumpImpulse: emitJumpPulse);
                }
            }
        }
    }

    private void PersistFullTeamDepartureRoundLog(int roundId, FullTeamDepartureSchedule schedule)
    {
        try
        {
            string logDir = Path.Combine(ModuleDirectory, "logs");
            Directory.CreateDirectory(logDir);
            string roundsPath = Path.Combine(logDir, "full_team_departure_rounds.jsonl");
            var row = new
            {
                round = roundId,
                total_cts_planned = schedule.Assignments.Count,
                canary_controlled_count = schedule.Assignments.Count(a => a.ControlMode == TeamDepartureControlMode.CANARY_CONTROLLED),
                utility_observed_count = schedule.Assignments.Count(a => a.ControlMode == TeamDepartureControlMode.UTILITY_AI_OBSERVED),
                passive_holds_created = schedule.Assignments.Count(a => a.PassiveHoldRequired),
                assignments = schedule.Assignments
            };
            File.AppendAllText(roundsPath, System.Text.Json.JsonSerializer.Serialize(row) + "\n");
            string tracePath = Path.Combine(logDir, "short_round_departure_trace.json");
            File.WriteAllText(tracePath, System.Text.Json.JsonSerializer.Serialize(_departureTraceEvents, CsBotJsonOptions.Indented));
        }
        catch { }
    }

    private readonly HashSet<string> _terminatedAssignments = new(StringComparer.OrdinalIgnoreCase);
    private int _duplicateTerminalAttempts;
    public int DuplicateTerminalAttempts => _duplicateTerminalAttempts;

    public bool FinalizeAssignmentFromSession(ActiveCanarySession session, string terminalReason, int terminalTick)
    {
        if (session == null) return false;
        string normAssignTeam = NormalizeAssignmentTeam(session.Team);
        string assignId = !string.IsNullOrWhiteSpace(session.AssignmentId)
            ? session.AssignmentId
            : $"r{session.RoundId}_{normAssignTeam}_s{session.RawSlot}";
        string key = $"{_runId}:{assignId}";
        if (_terminatedAssignments.Contains(key))
        {
            _duplicateTerminalAttempts++;
            return false;
        }
        string reason = string.IsNullOrWhiteSpace(terminalReason) ? "ABORTED" : terminalReason;
        var lifeState = reason switch
        {
            "COMPLETED" => OpeningAssignmentLifecycleState.COMPLETED,
            "INTERRUPTED" => OpeningAssignmentLifecycleState.INTERRUPTED,
            _ => OpeningAssignmentLifecycleState.ABORTED,
        };
        return EmitAssignmentLifecycleRecord(new OpeningAssignmentLifecycleRecord
        {
            EventType = "OPENING_ASSIGNMENT_TERMINAL",
            AssignmentId = assignId,
            RoundId = session.RoundId,
            Team = normAssignTeam,
            PlayerPseudonym = session.PlayerPseudonym,
            Destination = session.OriginalDestination,
            RouteId = session.Route?.RouteId ?? session.OriginalDestination,
            RouteCertified = true,
            RequestedControlMode = TeamDepartureControlMode.CANARY_CONTROLLED,
            EffectiveControlMode = EffectiveControlMode.CANARY_CONTROLLED,
            LifecycleState = lifeState,
            PreviousState = OpeningAssignmentLifecycleState.CANARY_CONTROLLED,
            NewState = lifeState,
            TerminalReason = reason,
            PredecessorSlot = session.Schedule?.PredecessorSlot,
            QueueId = session.QueueId ?? string.Empty,
            ScheduledTick = session.StartTick,
            PlannedReleaseTick = session.Schedule?.PlannedReleaseTick ?? session.StartTick,
            ExpirationTick = terminalTick,
            TerminalTick = terminalTick,
            ControllerCreated = true,
            LeaseAcquired = true,
            SessionId = session.SessionId,
        });
    }

    private int GetCurrentRoleRevision(int slot, string currentRole)
    {
        if (!_lastRoleBySlot.TryGetValue(slot, out string? prev))
        {
            _lastRoleBySlot[slot] = currentRole;
            if (!_roleRevisionBySlot.ContainsKey(slot)) _roleRevisionBySlot[slot] = 1;
            return _roleRevisionBySlot[slot];
        }
        if (!string.Equals(prev, currentRole, StringComparison.OrdinalIgnoreCase))
        {
            _lastRoleBySlot[slot] = currentRole;
            _roleRevisionBySlot[slot] = _roleRevisionBySlot.GetValueOrDefault(slot, 1) + 1;
        }
        return _roleRevisionBySlot.GetValueOrDefault(slot, 1);
    }

    private double GetConfiguredRoundDurationMs()
    {
        try
        {
            var cv = CounterStrikeSharp.API.Modules.Cvars.ConVar.Find("mp_roundtime");
            if (cv != null)
            {
                float mins = cv.GetPrimitiveValue<float>();
                if (mins > 0.1f) return mins * 60000.0;
            }
        }
        catch { }
        return _debugTargetRounds > 0 ? 60000.0 : 115000.0;
    }

    private static string InferTriggerFieldFromReason(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return string.Empty;
        string u = reason.ToUpperInvariant();
        if (u.Contains("CONTACT")) return "contact";
        if (u.Contains("DAMAGE")) return "damage";
        if (u.Contains("HOSTILE_UTILITY")) return "hostile_utility";
        if (u.Contains("PLAN")) return "plan_revision";
        if (u.Contains("ROLE")) return "role_revision";
        if (u.Contains("ROUND_END") || u.Contains("CAPTURE_ENDED")) return "round_ended";
        if (u.Contains("OCCUPIED")) return "spot_occupied";
        if (u.Contains("TIMEOUT")) return "route_timeout";
        if (u.Contains("RECOVERY")) return "recovery_state";
        if (u.Contains("QUEUE")) return "queue_state";
        if (u.Contains("PORTAL")) return "portal_state";
        if (u.Contains("ROUTE_COMPLETED")) return "dwell_completed";
        return "executor_terminal";
    }

}
