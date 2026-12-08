using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.PositioningV4.FiveVFive;
using CsBotManager.PositioningV4.HumanCoordination;

namespace CsBotHumanDebugPlugin;

public sealed class CsBotHumanDebugPlugin : BasePlugin
{
    public override string ModuleName => "CsBotHumanDebugPlugin";
    public override string ModuleVersion => "1.1.0";
    public override string ModuleAuthor => "CsBot Governance";
    public override string ModuleDescription => "Modo NORMAL_MATCH_DEBUG e SPECTATOR_5V5_FULL_MATCH_DEBUG (warmup real 120s, espectador sem substituir bot, isolamento de estado).";

    private bool _active;
    private bool _smokeTriggerEnabled;
    private bool _smokeWarmupIncidentTriggered;
    private bool _smokeOfficialIncidentTriggered;
    private string _sessionDir = string.Empty;
    private string _sessionId = string.Empty;
    private HumanDebugMatchMode _matchMode = HumanDebugMatchMode.NORMAL_MATCH_DEBUG;
    private int _configuredWarmupSeconds = HumanDebugWarmupCoordinator.DebugWarmupDurationSeconds;

    private bool _mapConfigured;
    private bool _readyFlagWritten;
    private bool _flushCompleted;
    private bool _warmupStartedRecorded;
    private bool _warmupEndCommandIssued;
    private bool _warmupTransitionCompleted;
    private float _warmupStartServerTime;

    private int _officialRoundNumber;
    private string _officialRoundUniqueId = "WARMUP_UNASSIGNED";
    private int _ctScore;
    private int _trScore;
    private string _bombState = "CARRIED";
    private string? _lastCommand;
    private int _ticksSinceReady;
    private int _writtenIncidents;

    private readonly PositioningV4HumanMatchCoordinator _humanCoord = new();
    private HumanDebugWarmupCoordinator _warmupCoord = new("init", HumanDebugMatchMode.NORMAL_MATCH_DEBUG, 120);
    private readonly BlockingCollection<(string FileName, string Line)> _ioQueue = new(16384);
    private Task? _ioWriterTask;
    private int _ioWriterStopped;
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public override void Load(bool hotReload)
    {
        string? activeEnv = Environment.GetEnvironmentVariable("CSBOT_HUMAN_DEBUG_ACTIVE");
        _active = string.Equals(activeEnv, "true", StringComparison.OrdinalIgnoreCase) || activeEnv == "1";
        _sessionDir = Environment.GetEnvironmentVariable("CSBOT_HUMAN_DEBUG_SESSION_DIR") ?? string.Empty;
        _sessionId = Environment.GetEnvironmentVariable("CSBOT_HUMAN_DEBUG_SESSION_ID") ?? "human_debug_session";
        string rawMode = Environment.GetEnvironmentVariable("CSBOT_HUMAN_DEBUG_MODE") ?? "NORMAL_MATCH_DEBUG";
        _matchMode = string.Equals(rawMode, "SPECTATOR_5V5_FULL_MATCH_DEBUG", StringComparison.OrdinalIgnoreCase)
            ? HumanDebugMatchMode.SPECTATOR_5V5_FULL_MATCH_DEBUG
            : HumanDebugMatchMode.NORMAL_MATCH_DEBUG;

        if (int.TryParse(Environment.GetEnvironmentVariable("CSBOT_DEBUG_WARMUP_SECONDS"), out int ws) && ws > 0)
            _configuredWarmupSeconds = ws;
        else
            _configuredWarmupSeconds = _matchMode == HumanDebugMatchMode.SPECTATOR_5V5_FULL_MATCH_DEBUG
                ? HumanDebugWarmupCoordinator.DebugWarmupDurationSeconds
                : 45;

        _smokeTriggerEnabled = string.Equals(Environment.GetEnvironmentVariable("CSBOT_HUMAN_DEBUG_SMOKE_TRIGGER"), "1", StringComparison.OrdinalIgnoreCase);
        _warmupCoord = new HumanDebugWarmupCoordinator(_sessionId, _matchMode, _configuredWarmupSeconds);

        if (!_active || string.IsNullOrWhiteSpace(_sessionDir))
            return;

        Directory.CreateDirectory(_sessionDir);
        _ioWriterTask = Task.Run(DrainIoQueueLoop);

        RegisterListener<Listeners.OnMapStart>(OnMapStart);
        RegisterListener<Listeners.OnTick>(OnTick);
        RegisterEventHandler<EventPlayerConnectFull>(OnPlayerConnectFull);
        RegisterEventHandler<EventPlayerTeam>(OnPlayerTeam);
        RegisterEventHandler<EventPlayerDisconnect>(OnPlayerDisconnect);
        RegisterEventHandler<EventRoundStart>(OnRoundStart);
        RegisterEventHandler<EventRoundEnd>(OnRoundEnd);
        RegisterEventHandler<EventRoundAnnounceMatchStart>(OnRoundAnnounceMatchStart);
        RegisterEventHandler<EventBombPlanted>(OnBombPlanted);
        RegisterEventHandler<EventBombDefused>(OnBombDefused);
        RegisterEventHandler<EventBombDropped>(OnBombDropped);
        RegisterEventHandler<EventBombPickup>(OnBombPickup);
        RegisterEventHandler<EventWeaponFire>(OnWeaponFire);
        RegisterEventHandler<EventPlayerHurt>(OnPlayerHurt);
        RegisterEventHandler<EventPlayerDeath>(OnPlayerDeath);
        RegisterEventHandler<EventCsWinPanelMatch>(OnMatchEnd);

        AddCommand("csbot", "Comandos taticos e de debug do CsBot (!csbot help)", OnCsBotCommand);
        AddCommandListener("say", OnSayListener);
        AddCommandListener("say_team", OnSayListener);

        AppendJsonl("match_events.jsonl", new
        {
            ts_utc = DateTime.UtcNow.ToString("O"),
            session_id = _sessionId,
            phase = _warmupCoord.CurrentPhase.ToString(),
            event_type = "HUMAN_DEBUG_PLUGIN_LOADED",
            mode = _matchMode.ToString(),
            warmup_duration_configured_s = _configuredWarmupSeconds,
            data_classification = "REAL",
            hot_reload = hotReload,
        });
    }

    public override void Unload(bool hotReload)
    {
        if (_active)
        {
            FlushAllPending("PLUGIN_UNLOAD");
        }
    }

    private static CCSGameRules? GetGameRules() =>
        Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault()?.GameRules;

    private static bool IsEngineWarmup() => GetGameRules()?.WarmupPeriod ?? false;

    private double ComputeWarmupRemainingSeconds()
    {
        var rules = GetGameRules();
        if (rules != null && rules.WarmupPeriod && rules.WarmupPeriodEnd > 0f)
        {
            double rem = rules.WarmupPeriodEnd - Server.CurrentTime;
            if (rem >= 0.0 && rem <= _configuredWarmupSeconds + 10.0)
                return rem;
        }
        double elapsed = Math.Max(0.0, Server.CurrentTime - _warmupStartServerTime);
        return Math.Max(0.0, _configuredWarmupSeconds - elapsed);
    }

    private void OnMapStart(string mapName)
    {
        if (!_active) return;
        _mapConfigured = false;
        _readyFlagWritten = false;
        _warmupStartedRecorded = false;
        _warmupEndCommandIssued = false;
        _warmupTransitionCompleted = false;
        _ticksSinceReady = 0;

        AppendJsonl("match_events.jsonl", new
        {
            ts_utc = DateTime.UtcNow.ToString("O"),
            session_id = _sessionId,
            phase = _warmupCoord.CurrentPhase.ToString(),
            event_type = "MAP_STARTED",
            map = mapName,
            mode = _matchMode.ToString(),
            data_classification = "REAL",
        });
    }

    private void ApplyMatchDebugConfig()
    {
        if (_matchMode == HumanDebugMatchMode.SPECTATOR_5V5_FULL_MATCH_DEBUG)
        {
            // Mecanismo real de warmup do CS2 = 120s; mp_freezetime permanece normal (12s)
            // bot_quota_mode normal + bot_auto_vacate 0 garante 5 TR + 5 CT intactos com espectador
            string[] cmds =
            {
                "sv_cheats 0",
                "mp_maxrounds 24",
                "mp_overtime_enable 1",
                "mp_overtime_maxrounds 6",
                $"mp_freezetime {HumanDebugWarmupCoordinator.OfficialNormalFreezeTimeSeconds}",
                "mp_roundtime 1.92",
                "mp_roundtime_defuse 1.92",
                "mp_limitteams 1",
                "mp_autoteambalance 0",
                "mp_spectators_max 4",
                "bot_quota 10",
                "bot_quota_mode normal",
                "bot_auto_vacate 0",
                "bot_join_after_player 0",
                "bot_chatter minimal",
                "mp_do_warmup_period 1",
                $"mp_warmuptime {_configuredWarmupSeconds}",
                "mp_warmuptime_all_players_connected 0",
                "mp_endwarmup_player_count 0",
                "mp_warmup_pausetimer 0",
                "mp_warmup_start",
            };
            foreach (string c in cmds) Server.ExecuteCommand(c);
        }
        else
        {
            string[] cmds =
            {
                "sv_cheats 0",
                "mp_maxrounds 24",
                "mp_overtime_enable 1",
                "mp_overtime_maxrounds 6",
                "mp_warmuptime 45",
                $"mp_freezetime {HumanDebugWarmupCoordinator.OfficialNormalFreezeTimeSeconds}",
                "mp_roundtime 1.92",
                "mp_roundtime_defuse 1.92",
                "mp_limitteams 1",
                "mp_autoteambalance 0",
                "bot_quota 10",
                "bot_quota_mode fill",
                "bot_auto_vacate 1",
                "bot_join_after_player 0",
                "bot_chatter minimal",
            };
            foreach (string c in cmds) Server.ExecuteCommand(c);
        }

        _mapConfigured = true;
        if (_matchMode == HumanDebugMatchMode.SPECTATOR_5V5_FULL_MATCH_DEBUG && !_warmupStartedRecorded)
        {
            _warmupStartedRecorded = true;
            _warmupStartServerTime = Server.CurrentTime;
            string nowIso = DateTime.UtcNow.ToString("O");
            _warmupCoord.BeginWarmup(Server.TickCount, nowIso);
            AppendJsonl("match_events.jsonl", new
            {
                ts_utc = nowIso,
                session_id = _sessionId,
                phase = "WARMUP",
                tick = Server.TickCount,
                event_type = "WARMUP_STARTED",
                warmup_started_at = nowIso,
                warmup_start_tick = Server.TickCount,
                warmup_duration_configured_s = _configuredWarmupSeconds,
                mp_freezetime = HumanDebugWarmupCoordinator.OfficialNormalFreezeTimeSeconds,
                data_classification = "REAL",
            });
        }
    }

    private void OnTick()
    {
        if (!_active) return;

        int tick = Server.TickCount;

        string stopReqPath = Path.Combine(_sessionDir, "stop_requested.flag");
        if (!_flushCompleted && File.Exists(stopReqPath))
        {
            FlushAllPending("STOP_REQUESTED_BY_OPERATOR_SCRIPT");
            return;
        }

        if (!_mapConfigured && !string.IsNullOrWhiteSpace(Server.MapName))
        {
            ApplyMatchDebugConfig();
        }

        if (_mapConfigured && !_readyFlagWritten)
        {
            _readyFlagWritten = true;
            WriteReadyFlag(tick);
        }

        _ticksSinceReady++;

        if (tick % 16 != 0) return;

        var players = Utilities.GetPlayers().Where(p => p != null && p.IsValid).ToList();
        var ctBots = players.Where(p => p.IsBot && p.Team == CsTeam.CounterTerrorist).Select(p => p.Slot).ToList();
        var trBots = players.Where(p => p.IsBot && p.Team == CsTeam.Terrorist).Select(p => p.Slot).ToList();
        _humanCoord.RegisterTeamBots(FiveVFiveTeamSide.CT, ctBots);
        _humanCoord.RegisterTeamBots(FiveVFiveTeamSide.TR, trBots);

        // Controle de Warmup -> Partida Oficial (SPECTATOR_5V5_FULL_MATCH_DEBUG)
        bool engineWarmup = IsEngineWarmup();
        if (_matchMode == HumanDebugMatchMode.SPECTATOR_5V5_FULL_MATCH_DEBUG && !_warmupTransitionCompleted)
        {
            double remS = ComputeWarmupRemainingSeconds();
            string? milestone = _warmupCoord.EvaluateCountdownMilestone(remS);
            if (milestone != null)
            {
                string msg = $"[CsBot Debug][{_sessionId}] Warmup restante: {milestone}. Partida oficial 5v5 iniciara automaticamente ao fim dos {_configuredWarmupSeconds}s.";
                Console.WriteLine(msg);
                Server.PrintToChatAll(msg);
                AppendJsonl("match_events.jsonl", new
                {
                    ts_utc = DateTime.UtcNow.ToString("O"),
                    session_id = _sessionId,
                    phase = "WARMUP",
                    tick,
                    event_type = "WARMUP_COUNTDOWN_MILESTONE",
                    milestone,
                    warmup_remaining_s = Math.Round(remS, 2),
                    ct_bots = ctBots.Count,
                    tr_bots = trBots.Count,
                    spectator_connected = _warmupCoord.SpectatorCurrentlyConnected,
                    data_classification = "REAL",
                });
            }

            // Se o CS2 segurou o warmup em 0:01 aguardando humano sair de Espectador, finalizar automaticamente ao atingir 120s
            double elapsedS = Math.Max(0.0, Server.CurrentTime - _warmupStartServerTime);
            if (engineWarmup && !_warmupEndCommandIssued && elapsedS >= _configuredWarmupSeconds)
            {
                _warmupEndCommandIssued = true;
                Console.WriteLine($"[CsBot Debug][{_sessionId}] Warmup atingiu {_configuredWarmupSeconds}s; executando mp_warmup_end automaticamente para evitar trava em 0:01 com espectador.");
                Server.ExecuteCommand("mp_warmup_end");
            }
            else if (!engineWarmup && elapsedS >= 5.0)
            {
                ExecuteCleanWarmupTransition(tick, ctBots.Count, trBots.Count, "ENGINE_WARMUP_ENDED_OBSERVED");
            }
        }

        var activePhase = _warmupCoord.CurrentPhase;

        var human = players.FirstOrDefault(p => !p.IsBot && !p.IsHLTV);
        int? hSlot = null;
        string? hTeam = null;
        string? hRole = null;
        string? hIntent = null;
        float hx = 0f, hy = 0f, hz = 0f, hyaw = 0f, hpitch = 0f;

        if (human != null)
        {
            hSlot = human.Slot;
            if (human.Team == CsTeam.Spectator || human.Team == CsTeam.None)
            {
                hTeam = "SPECTATOR";
                hRole = "HUMAN_SPECTATOR";
                hIntent = "OBSERVING_SPECTATOR";
            }
            else if (human.Team == CsTeam.CounterTerrorist || human.Team == CsTeam.Terrorist)
            {
                var side = human.Team == CsTeam.CounterTerrorist ? FiveVFiveTeamSide.CT : FiveVFiveTeamSide.TR;
                if (!_humanCoord.IsHumanSlot(human.Slot))
                    _humanCoord.RegisterHumanJoin(human.Slot, side);

                var pawn = human.PlayerPawn.Value;
                if (pawn?.AbsOrigin != null) { hx = pawn.AbsOrigin.X; hy = pawn.AbsOrigin.Y; hz = pawn.AbsOrigin.Z; }
                if (pawn != null) { hyaw = pawn.EyeAngles.Y; hpitch = pawn.EyeAngles.X; }

                var obs = _humanCoord.ObserveHumanPositionAndInferIntent(human.Slot, hx, hy, tick);
                var hst = _humanCoord.GetHumanState(human.Slot);
                hTeam = side.ToString();
                hRole = hst?.AssignedRole;
                hIntent = obs.Intent.ToString();
            }
        }

        var snap = new DebugTelemetrySnapshot(
            Tick: tick,
            RoundNumber: activePhase == MatchTelemetryPhase.WARMUP ? 0 : _officialRoundNumber,
            CtScore: activePhase == MatchTelemetryPhase.WARMUP ? 0 : _ctScore,
            TrScore: activePhase == MatchTelemetryPhase.WARMUP ? 0 : _trScore,
            ActivePlanCt: activePhase == MatchTelemetryPhase.WARMUP ? "WARMUP_STAGING" : "OFFICIAL_MATCH_CT_ACTIVE",
            ActivePlanTr: activePhase == MatchTelemetryPhase.WARMUP ? "WARMUP_STAGING" : "OFFICIAL_MATCH_TR_ACTIVE",
            HumanSlot: hSlot,
            HumanTeam: hTeam,
            HumanRole: hRole,
            HumanInferredIntent: hIntent,
            HumanX: hx,
            HumanY: hy,
            HumanZ: hz,
            HumanYaw: hyaw,
            HumanPitch: hpitch,
            BombState: _bombState,
            LastCommand: _lastCommand,
            BotCount: ctBots.Count + trBots.Count);

        _humanCoord.IncidentRecorder.RecordTickSnapshot(snap);
        PersistNewlyClosedIncidents();

        var playerStates = new List<object>(players.Count);
        foreach (var p in players)
        {
            if (p.Team != CsTeam.CounterTerrorist && p.Team != CsTeam.Terrorist) continue;
            var pawn = p.PlayerPawn.Value;
            var pos = pawn?.AbsOrigin;
            var vel = pawn?.AbsVelocity;
            playerStates.Add(new
            {
                slot = p.Slot,
                name = p.PlayerName,
                is_bot = p.IsBot,
                team = p.Team == CsTeam.CounterTerrorist ? "CT" : "TR",
                alive = p.PawnIsAlive,
                hp = pawn?.Health ?? 0,
                x = pos != null ? Math.Round(pos.X, 1) : 0.0,
                y = pos != null ? Math.Round(pos.Y, 1) : 0.0,
                z = pos != null ? Math.Round(pos.Z, 1) : 0.0,
                vx = vel != null ? Math.Round(vel.X, 1) : 0.0,
                vy = vel != null ? Math.Round(vel.Y, 1) : 0.0,
                yaw = pawn != null ? Math.Round(pawn.EyeAngles.Y, 1) : 0.0,
                pitch = pawn != null ? Math.Round(pawn.EyeAngles.X, 1) : 0.0,
                weapon = pawn?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? "NONE",
            });
        }

        AppendJsonl("telemetry_ticks.jsonl", new
        {
            ts_utc = DateTime.UtcNow.ToString("O"),
            session_id = _sessionId,
            mode = _matchMode.ToString(),
            phase = activePhase.ToString(),
            round_unique_id = activePhase == MatchTelemetryPhase.WARMUP ? "WARMUP_EXCLUDED" : _officialRoundUniqueId,
            data_classification = "REAL",
            tick,
            round = activePhase == MatchTelemetryPhase.WARMUP ? 0 : _officialRoundNumber,
            ct_score = activePhase == MatchTelemetryPhase.WARMUP ? 0 : _ctScore,
            tr_score = activePhase == MatchTelemetryPhase.WARMUP ? 0 : _trScore,
            bomb_state = _bombState,
            ct_bots = ctBots.Count,
            tr_bots = trBots.Count,
            warmup_remaining_s = activePhase == MatchTelemetryPhase.WARMUP ? Math.Round(ComputeWarmupRemainingSeconds(), 2) : 0.0,
            human_slot = hSlot,
            human_team = hTeam,
            human_role = hRole,
            human_inferred_intent = hIntent,
            last_command = _lastCommand,
            players = playerStates,
        });

        // Smoke trigger controlado (exclusivo do smoke test automatizado — desligado no uso real do usuario)
        if (_smokeTriggerEnabled)
        {
            if (activePhase == MatchTelemetryPhase.WARMUP && !_smokeWarmupIncidentTriggered && _ticksSinceReady >= 320 && (ctBots.Count + trBots.Count) >= 10)
            {
                _smokeWarmupIncidentTriggered = true;
                string incId = _humanCoord.IncidentRecorder.MarkIncident("smoke_warmup_check", "verificacao_isolamento_warmup_incident", tick, snap, MatchTelemetryPhase.WARMUP);
                _warmupCoord.RecordWarmupActivity(tempPlan: "SMOKE_WARMUP_TEMP_PLAN", tempAuthoritySlot: ctBots.FirstOrDefault(), tempInfo: "WARMUP_TEMP_CONTACT", tempCommand: "!csbot bug smoke_warmup_check", isWarmupIncident: true);
                AppendJsonl("commands.jsonl", new
                {
                    ts_utc = DateTime.UtcNow.ToString("O"),
                    session_id = _sessionId,
                    phase = "WARMUP",
                    excluded_from_official_stats = true,
                    data_classification = "AUTOMATED_SMOKE_TEST_EVENT",
                    command = "!csbot bug smoke_warmup_check verificacao_isolamento_warmup_incident",
                    incident_id = incId,
                });
            }
            else if (activePhase == MatchTelemetryPhase.OFFICIAL_MATCH && !_smokeOfficialIncidentTriggered && _ticksSinceReady >= 160 && (ctBots.Count + trBots.Count) >= 8)
            {
                _smokeOfficialIncidentTriggered = true;
                var rec = _humanCoord.ProcessCommand(0, FiveVFiveTeamSide.CT, null, "!csbot bug smoke_check verificacao_automatica_incident_capture", tick, snap);
                _lastCommand = rec.RawCommand;
                AppendJsonl("commands.jsonl", new
                {
                    ts_utc = DateTime.UtcNow.ToString("O"),
                    session_id = _sessionId,
                    phase = "OFFICIAL_MATCH",
                    excluded_from_official_stats = false,
                    data_classification = "AUTOMATED_SMOKE_TEST_EVENT",
                    record = rec,
                });
            }
        }
    }

    private void ExecuteCleanWarmupTransition(int tick, int ctBots, int trBots, string triggerSource)
    {
        if (_warmupTransitionCompleted) return;
        _warmupTransitionCompleted = true;

        string endedAt = DateTime.UtcNow.ToString("O");
        double actualDuration = Math.Max(0.0, Server.CurrentTime - _warmupStartServerTime);

        var lifecycle = _warmupCoord.ExecuteWarmupToOfficialMatchTransition(
            warmupEndTick: tick,
            warmupEndedAtUtc: endedAt,
            officialMatchStartTick: tick,
            actualWarmupDurationS: actualDuration,
            ctBotCount: ctBots,
            trBotCount: trBots,
            humanCoord: _humanCoord);

        // Limpar estado local antes do Round 1 oficial
        _officialRoundNumber = 1;
        _officialRoundUniqueId = lifecycle.OfficialRound1UniqueId;
        _ctScore = 0;
        _trScore = 0;
        _bombState = "CARRIED";
        _lastCommand = null;

        PersistNewlyClosedIncidents();

        string startMsg = $"[CsBot Debug][{_sessionId}] MATCH_STARTING — Round 1 oficial iniciado ({ctBots} CT vs {trBots} TR). Warmup isolado e limpo ({lifecycle.WarmupStateCleanupResult.CleanupStatus}).";
        Console.WriteLine(startMsg);
        Server.PrintToChatAll(startMsg);

        if (!lifecycle.SpectatorPresentAtMatchStart)
        {
            string warn = $"[CsBot Debug][{_sessionId}] AVISO: HUMAN_SPECTATOR_PRESENT_AT_MATCH_START = false (nenhum espectador humano conectado no inicio oficial; sessao preservada sem aprovacao automatica).";
            Console.WriteLine(warn);
        }

        AppendJsonl("match_events.jsonl", new
        {
            ts_utc = endedAt,
            session_id = _sessionId,
            phase = "OFFICIAL_MATCH",
            tick,
            event_type = "WARMUP_TO_OFFICIAL_MATCH_TRANSITION",
            trigger_source = triggerSource,
            milestone = "MATCH_STARTING",
            round_unique_id = _officialRoundUniqueId,
            human_spectator_present_at_match_start = lifecycle.SpectatorPresentAtMatchStart,
            warmup_lifecycle = lifecycle,
            data_classification = "REAL",
        });

        try
        {
            File.WriteAllText(
                Path.Combine(_sessionDir, "warmup_lifecycle.json"),
                JsonSerializer.Serialize(lifecycle, new JsonSerializerOptions { WriteIndented = true }),
                Utf8NoBom);
        }
        catch { }
    }

    private void WriteReadyFlag(int tick)
    {
        string path = Path.Combine(_sessionDir, "server_ready.flag");
        var payload = new
        {
            ready = true,
            session_id = _sessionId,
            mode = _matchMode.ToString(),
            phase = _warmupCoord.CurrentPhase.ToString(),
            map = Server.MapName ?? "de_mirage",
            tick,
            ts_utc = DateTime.UtcNow.ToString("O"),
            data_classification = "REAL",
            warmup_duration_configured_s = _configuredWarmupSeconds,
            mp_freezetime = HumanDebugWarmupCoordinator.OfficialNormalFreezeTimeSeconds,
            normal_match_rules = new
            {
                mp_maxrounds = 24,
                win_rounds = 13,
                halftime_round = 12,
                overtime_enabled = true,
                artificial_scenarios = false,
                bot_teleport = false,
                auto_shutdown_during_match = false,
            },
        };
        File.WriteAllText(path, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }), Utf8NoBom);
    }

    private HookResult OnPlayerConnectFull(EventPlayerConnectFull @event, GameEventInfo info)
    {
        if (!_active) return HookResult.Continue;
        var player = @event.Userid;
        if (player == null || !player.IsValid || player.IsBot || player.IsHLTV) return HookResult.Continue;

        if (_matchMode == HumanDebugMatchMode.SPECTATOR_5V5_FULL_MATCH_DEBUG)
        {
            string nowIso = DateTime.UtcNow.ToString("O");
            var res = _humanCoord.RegisterSpectatorJoin(player.Slot);
            _warmupCoord.RecordSpectatorConnected(player.Slot, nowIso);
            AppendJsonl("match_events.jsonl", new
            {
                ts_utc = nowIso,
                session_id = _sessionId,
                phase = _warmupCoord.CurrentPhase.ToString(),
                tick = Server.TickCount,
                event_type = "SPECTATOR_CONNECTED",
                human_slot = player.Slot,
                human_name = player.PlayerName,
                ct_bots = res.CtBotCount,
                tr_bots = res.TrBotCount,
                occupies_tr_slot = false,
                occupies_ct_slot = false,
                movement_authority_over_human = false,
                data_classification = "REAL",
            });
            double rem = ComputeWarmupRemainingSeconds();
            player.PrintToChat($"[CsBot Debug] Session={_sessionId} | Modo=SPECTATOR_5V5_FULL_MATCH_DEBUG | Warmup restante={Math.Round(rem)}s. Entre como Espectador (os 10 bots 5v5 permanecem intactos). Digite !csbot help.");
        }
        return HookResult.Continue;
    }

    private HookResult OnPlayerTeam(EventPlayerTeam @event, GameEventInfo info)
    {
        if (!_active) return HookResult.Continue;
        var player = @event.Userid;
        if (player == null || !player.IsValid || player.IsBot || player.IsHLTV) return HookResult.Continue;

        int teamNum = @event.Team;
        if (teamNum == (int)CsTeam.Spectator)
        {
            string nowIso = DateTime.UtcNow.ToString("O");
            var res = _humanCoord.RegisterSpectatorJoin(player.Slot);
            _warmupCoord.RecordSpectatorConnected(player.Slot, nowIso);
            AppendJsonl("match_events.jsonl", new
            {
                ts_utc = nowIso,
                session_id = _sessionId,
                phase = _warmupCoord.CurrentPhase.ToString(),
                tick = Server.TickCount,
                event_type = "HUMAN_JOINED_SPECTATOR",
                human_slot = player.Slot,
                human_name = player.PlayerName,
                ct_bots = res.CtBotCount,
                tr_bots = res.TrBotCount,
                occupies_tr_slot = false,
                occupies_ct_slot = false,
                bot_replaced = false,
                movement_authority_over_human = false,
                data_classification = "REAL",
            });
            player.PrintToChat($"[CsBot Debug] Espectador confirmado ({res.CtBotCount} CT vs {res.TrBotCount} TR ativos). Session={_sessionId}. Use !csbot status / !csbot debug team / !csbot bug.");
            return HookResult.Continue;
        }

        FiveVFiveTeamSide? side = teamNum == (int)CsTeam.CounterTerrorist ? FiveVFiveTeamSide.CT
            : (teamNum == (int)CsTeam.Terrorist ? FiveVFiveTeamSide.TR : null);

        if (side.HasValue)
        {
            _humanCoord.RemoveSpectator(player.Slot);
            _warmupCoord.RecordSpectatorDisconnected(player.Slot);
            var res = _humanCoord.RegisterHumanJoin(player.Slot, side.Value, targetTeamSize: 5);
            AppendJsonl("match_events.jsonl", new
            {
                ts_utc = DateTime.UtcNow.ToString("O"),
                session_id = _sessionId,
                phase = _warmupCoord.CurrentPhase.ToString(),
                tick = Server.TickCount,
                round = _officialRoundNumber,
                event_type = "HUMAN_JOINED_TEAM",
                human_slot = player.Slot,
                human_name = player.PlayerName,
                team = side.Value.ToString(),
                replaced_bot_slot = res.ReplacedBotSlot,
                assigned_role = res.AssignedHumanRole,
                movement_authority_over_human = false,
                data_classification = "REAL",
            });
            player.PrintToChat($"[CsBot Debug] Modo {_matchMode} ativo. Voce entrou em {side.Value} ({res.AssignedHumanRole}). Digite !csbot help ou !csbot bug <categoria> <descricao>.");
        }
        else
        {
            _humanCoord.HandleHumanDisconnectOrTeamSwitch(player.Slot, null);
        }
        return HookResult.Continue;
    }

    private HookResult OnPlayerDisconnect(EventPlayerDisconnect @event, GameEventInfo info)
    {
        if (!_active) return HookResult.Continue;
        var player = @event.Userid;
        if (player != null && !player.IsBot)
        {
            _humanCoord.HandleHumanDisconnectOrTeamSwitch(player.Slot, null);
            _humanCoord.RemoveSpectator(player.Slot);
            _warmupCoord.RecordSpectatorDisconnected(player.Slot);
            AppendJsonl("match_events.jsonl", new
            {
                ts_utc = DateTime.UtcNow.ToString("O"),
                session_id = _sessionId,
                phase = _warmupCoord.CurrentPhase.ToString(),
                tick = Server.TickCount,
                round = _officialRoundNumber,
                event_type = "HUMAN_DISCONNECTED",
                human_slot = player.Slot,
                data_classification = "REAL",
            });
        }
        return HookResult.Continue;
    }

    private HookResult OnRoundAnnounceMatchStart(EventRoundAnnounceMatchStart @event, GameEventInfo info)
    {
        if (!_active) return HookResult.Continue;
        double elapsedS = _warmupStartedRecorded ? Math.Max(0.0, Server.CurrentTime - _warmupStartServerTime) : 0.0;
        if (_matchMode == HumanDebugMatchMode.SPECTATOR_5V5_FULL_MATCH_DEBUG && _warmupStartedRecorded && elapsedS >= 5.0 && !_warmupTransitionCompleted)
        {
            var players = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot).ToList();
            int ctBots = players.Count(p => p.Team == CsTeam.CounterTerrorist);
            int trBots = players.Count(p => p.Team == CsTeam.Terrorist);
            ExecuteCleanWarmupTransition(Server.TickCount, ctBots, trBots, "EVENT_ROUND_ANNOUNCE_MATCH_START");
        }
        return HookResult.Continue;
    }

    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        if (!_active) return HookResult.Continue;
        bool engineWarmup = IsEngineWarmup();
        double elapsedS = _warmupStartedRecorded ? Math.Max(0.0, Server.CurrentTime - _warmupStartServerTime) : 0.0;

        // Ignorar o RoundStart inicial do boot do mapa antes de o warmup de 120s ser efetivamente configurado
        if (_matchMode == HumanDebugMatchMode.SPECTATOR_5V5_FULL_MATCH_DEBUG && (!_warmupStartedRecorded || engineWarmup || elapsedS < 5.0))
        {
            if (_warmupStartedRecorded)
            {
                _warmupCoord.RecordWarmupActivity();
                AppendJsonl("match_events.jsonl", new
                {
                    ts_utc = DateTime.UtcNow.ToString("O"),
                    session_id = _sessionId,
                    phase = "WARMUP",
                    excluded_from_official_stats = true,
                    tick = Server.TickCount,
                    event_type = "WARMUP_ROUND_START_EXCLUDED",
                    data_classification = "REAL",
                });
            }
            return HookResult.Continue;
        }

        if (_matchMode == HumanDebugMatchMode.SPECTATOR_5V5_FULL_MATCH_DEBUG && !_warmupTransitionCompleted)
        {
            var players = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot).ToList();
            int ctBots = players.Count(p => p.Team == CsTeam.CounterTerrorist);
            int trBots = players.Count(p => p.Team == CsTeam.Terrorist);
            ExecuteCleanWarmupTransition(Server.TickCount, ctBots, trBots, "FIRST_OFFICIAL_ROUND_START");
        }
        else
        {
            _officialRoundNumber++;
            _officialRoundUniqueId = $"{_sessionId}_official_r{_officialRoundNumber:D2}_t{Server.TickCount}";
        }

        _bombState = "CARRIED";
        AppendJsonl("match_events.jsonl", new
        {
            ts_utc = DateTime.UtcNow.ToString("O"),
            session_id = _sessionId,
            phase = "OFFICIAL_MATCH",
            excluded_from_official_stats = false,
            tick = Server.TickCount,
            round = _officialRoundNumber,
            round_unique_id = _officialRoundUniqueId,
            ct_score = _ctScore,
            tr_score = _trScore,
            event_type = "ROUND_START",
            data_classification = "REAL",
        });
        return HookResult.Continue;
    }

    private HookResult OnRoundEnd(EventRoundEnd @event, GameEventInfo info)
    {
        if (!_active) return HookResult.Continue;
        if (_warmupCoord.CurrentPhase == MatchTelemetryPhase.WARMUP || IsEngineWarmup())
        {
            _warmupCoord.RecordWarmupActivity();
            AppendJsonl("match_events.jsonl", new
            {
                ts_utc = DateTime.UtcNow.ToString("O"),
                session_id = _sessionId,
                phase = "WARMUP",
                excluded_from_official_stats = true,
                tick = Server.TickCount,
                event_type = "WARMUP_ROUND_END_EXCLUDED",
                data_classification = "REAL",
            });
            return HookResult.Continue;
        }

        if (@event.Winner == (int)CsTeam.CounterTerrorist) _ctScore++;
        else if (@event.Winner == (int)CsTeam.Terrorist) _trScore++;
        AppendJsonl("match_events.jsonl", new
        {
            ts_utc = DateTime.UtcNow.ToString("O"),
            session_id = _sessionId,
            phase = "OFFICIAL_MATCH",
            excluded_from_official_stats = false,
            tick = Server.TickCount,
            round = _officialRoundNumber,
            round_unique_id = _officialRoundUniqueId,
            winner_team = @event.Winner == (int)CsTeam.CounterTerrorist ? "CT" : (@event.Winner == (int)CsTeam.Terrorist ? "TR" : "DRAW"),
            reason = @event.Reason,
            ct_score = _ctScore,
            tr_score = _trScore,
            event_type = "ROUND_END",
            data_classification = "REAL",
        });
        return HookResult.Continue;
    }

    private HookResult OnBombPlanted(EventBombPlanted @event, GameEventInfo info)
    {
        if (!_active) return HookResult.Continue;
        _bombState = "PLANTED";
        bool isW = _warmupCoord.CurrentPhase == MatchTelemetryPhase.WARMUP || IsEngineWarmup();
        if (isW) _warmupCoord.RecordWarmupActivity(bombState: "PLANTED");
        AppendJsonl("match_events.jsonl", new { ts_utc = DateTime.UtcNow.ToString("O"), session_id = _sessionId, phase = isW ? "WARMUP" : "OFFICIAL_MATCH", excluded_from_official_stats = isW, tick = Server.TickCount, round = isW ? 0 : _officialRoundNumber, event_type = "BOMB_PLANTED", site = @event.Site, data_classification = "REAL" });
        return HookResult.Continue;
    }

    private HookResult OnBombDefused(EventBombDefused @event, GameEventInfo info)
    {
        if (!_active) return HookResult.Continue;
        _bombState = "DEFUSED";
        bool isW = _warmupCoord.CurrentPhase == MatchTelemetryPhase.WARMUP || IsEngineWarmup();
        if (isW) _warmupCoord.RecordWarmupActivity(bombState: "DEFUSED");
        AppendJsonl("match_events.jsonl", new { ts_utc = DateTime.UtcNow.ToString("O"), session_id = _sessionId, phase = isW ? "WARMUP" : "OFFICIAL_MATCH", excluded_from_official_stats = isW, tick = Server.TickCount, round = isW ? 0 : _officialRoundNumber, event_type = "BOMB_DEFUSED", site = @event.Site, data_classification = "REAL" });
        return HookResult.Continue;
    }

    private HookResult OnBombDropped(EventBombDropped @event, GameEventInfo info)
    {
        if (!_active) return HookResult.Continue;
        _bombState = "DROPPED";
        bool isW = _warmupCoord.CurrentPhase == MatchTelemetryPhase.WARMUP || IsEngineWarmup();
        if (isW) _warmupCoord.RecordWarmupActivity(bombState: "DROPPED");
        AppendJsonl("match_events.jsonl", new { ts_utc = DateTime.UtcNow.ToString("O"), session_id = _sessionId, phase = isW ? "WARMUP" : "OFFICIAL_MATCH", excluded_from_official_stats = isW, tick = Server.TickCount, round = isW ? 0 : _officialRoundNumber, event_type = "BOMB_DROPPED", data_classification = "REAL" });
        return HookResult.Continue;
    }

    private HookResult OnBombPickup(EventBombPickup @event, GameEventInfo info)
    {
        if (!_active) return HookResult.Continue;
        _bombState = "CARRIED";
        bool isW = _warmupCoord.CurrentPhase == MatchTelemetryPhase.WARMUP || IsEngineWarmup();
        if (isW) _warmupCoord.RecordWarmupActivity(bombState: "CARRIED");
        AppendJsonl("match_events.jsonl", new { ts_utc = DateTime.UtcNow.ToString("O"), session_id = _sessionId, phase = isW ? "WARMUP" : "OFFICIAL_MATCH", excluded_from_official_stats = isW, tick = Server.TickCount, round = isW ? 0 : _officialRoundNumber, event_type = "BOMB_PICKUP", data_classification = "REAL" });
        return HookResult.Continue;
    }

    private HookResult OnWeaponFire(EventWeaponFire @event, GameEventInfo info)
    {
        if (!_active) return HookResult.Continue;
        var p = @event.Userid;
        if (p == null || !p.IsValid) return HookResult.Continue;
        bool isW = _warmupCoord.CurrentPhase == MatchTelemetryPhase.WARMUP || IsEngineWarmup();
        var pawn = p.PlayerPawn.Value;
        AppendJsonl("aim_observability.jsonl", new
        {
            ts_utc = DateTime.UtcNow.ToString("O"),
            session_id = _sessionId,
            phase = isW ? "WARMUP" : "OFFICIAL_MATCH",
            excluded_from_official_stats = isW,
            tick = Server.TickCount,
            round = isW ? 0 : _officialRoundNumber,
            event_type = "WEAPON_FIRE",
            slot = p.Slot,
            is_bot = p.IsBot,
            team = p.Team == CsTeam.CounterTerrorist ? "CT" : "TR",
            weapon = @event.Weapon,
            yaw = pawn != null ? Math.Round(pawn.EyeAngles.Y, 2) : 0.0,
            pitch = pawn != null ? Math.Round(pawn.EyeAngles.X, 2) : 0.0,
            data_classification = "REAL",
        });
        return HookResult.Continue;
    }

    private HookResult OnPlayerHurt(EventPlayerHurt @event, GameEventInfo info)
    {
        if (!_active) return HookResult.Continue;
        var victim = @event.Userid;
        var attacker = @event.Attacker;
        bool isW = _warmupCoord.CurrentPhase == MatchTelemetryPhase.WARMUP || IsEngineWarmup();
        double dist3d = 0.0;
        if (victim?.PlayerPawn.Value?.AbsOrigin is { } vp && attacker?.PlayerPawn.Value?.AbsOrigin is { } ap)
            dist3d = Math.Sqrt(Math.Pow(vp.X - ap.X, 2) + Math.Pow(vp.Y - ap.Y, 2) + Math.Pow(vp.Z - ap.Z, 2));
        AppendJsonl("aim_observability.jsonl", new
        {
            ts_utc = DateTime.UtcNow.ToString("O"),
            session_id = _sessionId,
            phase = isW ? "WARMUP" : "OFFICIAL_MATCH",
            excluded_from_official_stats = isW,
            tick = Server.TickCount,
            round = isW ? 0 : _officialRoundNumber,
            event_type = "PLAYER_HURT",
            attacker_slot = attacker?.Slot ?? -1,
            attacker_is_bot = attacker?.IsBot ?? false,
            victim_slot = victim?.Slot ?? -1,
            victim_is_bot = victim?.IsBot ?? false,
            weapon = @event.Weapon,
            hitgroup = @event.Hitgroup,
            dmg_health = @event.DmgHealth,
            distance_3d = Math.Round(dist3d, 1),
            data_classification = "REAL",
        });
        return HookResult.Continue;
    }

    private HookResult OnPlayerDeath(EventPlayerDeath @event, GameEventInfo info)
    {
        if (!_active) return HookResult.Continue;
        var victim = @event.Userid;
        var attacker = @event.Attacker;
        bool isW = _warmupCoord.CurrentPhase == MatchTelemetryPhase.WARMUP || IsEngineWarmup();
        if (isW) _warmupCoord.RecordWarmupActivity(deaths: 1);
        AppendJsonl("aim_observability.jsonl", new
        {
            ts_utc = DateTime.UtcNow.ToString("O"),
            session_id = _sessionId,
            phase = isW ? "WARMUP" : "OFFICIAL_MATCH",
            excluded_from_official_stats = isW,
            tick = Server.TickCount,
            round = isW ? 0 : _officialRoundNumber,
            event_type = "PLAYER_DEATH",
            attacker_slot = attacker?.Slot ?? -1,
            attacker_is_bot = attacker?.IsBot ?? false,
            victim_slot = victim?.Slot ?? -1,
            victim_is_bot = victim?.IsBot ?? false,
            weapon = @event.Weapon,
            headshot = @event.Headshot,
            data_classification = "REAL",
        });
        return HookResult.Continue;
    }

    private HookResult OnMatchEnd(EventCsWinPanelMatch @event, GameEventInfo info)
    {
        if (!_active) return HookResult.Continue;
        _warmupCoord.MarkMatchEnded();
        AppendJsonl("match_events.jsonl", new
        {
            ts_utc = DateTime.UtcNow.ToString("O"),
            session_id = _sessionId,
            phase = "MATCH_ENDED",
            tick = Server.TickCount,
            round = _officialRoundNumber,
            ct_score = _ctScore,
            tr_score = _trScore,
            event_type = "MATCH_ENDED",
            winner = _ctScore > _trScore ? "CT" : (_trScore > _ctScore ? "TR" : "DRAW"),
            data_classification = "REAL",
        });
        _humanCoord.IncidentRecorder.FlushOnMatchEnd();
        PersistNewlyClosedIncidents();
        return HookResult.Continue;
    }

    private HookResult OnSayListener(CCSPlayerController? player, CommandInfo info)
    {
        if (!_active || player == null || !player.IsValid || player.IsBot)
            return HookResult.Continue;
        string text = (info.GetArg(1) ?? string.Empty).Trim().Trim('"');
        if (!text.StartsWith("!csbot", StringComparison.OrdinalIgnoreCase))
            return HookResult.Continue;

        HandleHumanCommandInternal(player, text);
        return HookResult.Continue;
    }

    private void OnCsBotCommand(CCSPlayerController? player, CommandInfo commandInfo)
    {
        if (!_active || player == null || !player.IsValid || player.IsBot)
            return;
        string raw = "!csbot " + commandInfo.ArgString.Trim();
        HandleHumanCommandInternal(player, raw.Trim());
    }

    private void HandleHumanCommandInternal(CCSPlayerController player, string rawCommand)
    {
        int tick = Server.TickCount;
        bool isW = _warmupCoord.CurrentPhase == MatchTelemetryPhase.WARMUP || IsEngineWarmup();
        string phaseStr = isW ? "WARMUP" : _warmupCoord.CurrentPhase.ToString();
        string lower = rawCommand.Trim().ToLowerInvariant();

        // Suporte a comandos de observacao/inspecao para espectador sem exigir slot de time
        if (player.Team == CsTeam.Spectator || player.Team == CsTeam.None)
        {
            if (lower == "!csbot start" || lower == "!csbot iniciar")
            {
                if (IsEngineWarmup())
                {
                    _warmupEndCommandIssued = true;
                    Server.ExecuteCommand("mp_warmup_end");
                    player.PrintToChat($"[CsBot Spectator] Iniciando partida oficial agora (mp_warmup_end) — Session={_sessionId}.");
                }
                else
                {
                    player.PrintToChat($"[CsBot Spectator] A partida oficial ja esta em andamento (R{_officialRoundNumber}).");
                }
                AppendJsonl("commands.jsonl", new
                {
                    ts_utc = DateTime.UtcNow.ToString("O"),
                    session_id = _sessionId,
                    phase = phaseStr,
                    excluded_from_official_stats = isW,
                    sender_role = "SPECTATOR",
                    command = rawCommand,
                    data_classification = "REAL",
                });
                return;
            }
            if (lower == "!csbot status" || lower == "!csbot help" || lower.StartsWith("!csbot debug") || lower.StartsWith("!csbot bug"))
            {
                if (lower == "!csbot help")
                {
                    player.PrintToChat($"[CsBot Spectator] Session={_sessionId} | Comandos: !csbot start | !csbot status | !csbot debug on/off/team/bot <slot> | !csbot bug <cat> <desc>");
                }
                else if (lower == "!csbot status")
                {
                    double rem = isW ? ComputeWarmupRemainingSeconds() : 0.0;
                    player.PrintToChat($"[CsBot Spectator] Session={_sessionId} | Mode={_matchMode} | Phase={phaseStr} | WarmupRem={Math.Round(rem)}s | R{_officialRoundNumber} CT {_ctScore}x{_trScore} TR");
                }
                else if (lower.StartsWith("!csbot bug"))
                {
                    string payload = rawCommand.Length > 10 ? rawCommand[10..].Trim() : string.Empty;
                    string cat = string.IsNullOrWhiteSpace(payload) ? "UNSPECIFIED" : payload.Split(' ')[0];
                    string desc = string.IsNullOrWhiteSpace(payload) ? "Marked by spectator" : payload;
                    var snap = new DebugTelemetrySnapshot(tick, isW ? 0 : _officialRoundNumber, _ctScore, _trScore, phaseStr, phaseStr, player.Slot, "SPECTATOR", "HUMAN_SPECTATOR", "OBSERVING_SPECTATOR", 0, 0, 0, 0, 0, _bombState, rawCommand, Utilities.GetPlayers().Count(p => p != null && p.IsValid && p.IsBot));
                    string incId = _humanCoord.IncidentRecorder.MarkIncident(cat, desc, tick, snap, isW ? MatchTelemetryPhase.WARMUP : MatchTelemetryPhase.OFFICIAL_MATCH);
                    if (isW) _warmupCoord.RecordWarmupActivity(tempCommand: rawCommand, isWarmupIncident: true);
                    player.PrintToChat($"[CsBot Spectator] Incidente {(isW ? "WARMUP_INCIDENT" : "OFFICIAL_MATCH_INCIDENT")} ({incId}) aberto.");
                }
                else
                {
                    player.PrintToChat($"[CsBot Spectator] Filtro de visualizacao atualizado: {rawCommand}");
                }

                AppendJsonl("commands.jsonl", new
                {
                    ts_utc = DateTime.UtcNow.ToString("O"),
                    session_id = _sessionId,
                    phase = phaseStr,
                    excluded_from_official_stats = isW,
                    sender_role = "SPECTATOR",
                    command = rawCommand,
                    data_classification = "REAL",
                });
                return;
            }
            player.PrintToChat("[CsBot Spectator] Em modo espectador, comandos taticos de time sao bloqueados. Use !csbot status, !csbot debug ou !csbot bug.");
            return;
        }

        var side = player.Team == CsTeam.CounterTerrorist ? FiveVFiveTeamSide.CT : FiveVFiveTeamSide.TR;
        var pawn = player.PlayerPawn.Value;
        var snapTeam = new DebugTelemetrySnapshot(
            tick, isW ? 0 : _officialRoundNumber, _ctScore, _trScore,
            "NORMAL_MATCH_CT_ACTIVE", "NORMAL_MATCH_TR_ACTIVE",
            player.Slot, side.ToString(), _humanCoord.GetHumanState(player.Slot)?.AssignedRole,
            _humanCoord.GetHumanState(player.Slot)?.InferredIntent.ToString(),
            pawn?.AbsOrigin?.X ?? 0f, pawn?.AbsOrigin?.Y ?? 0f, pawn?.AbsOrigin?.Z ?? 0f,
            pawn?.EyeAngles.Y ?? 0f, pawn?.EyeAngles.X ?? 0f,
            _bombState, rawCommand, Utilities.GetPlayers().Count(p => p != null && p.IsValid && p.IsBot));

        var rec = _humanCoord.ProcessCommand(player.Slot, side, null, rawCommand, tick, snapTeam);
        _lastCommand = rec.RawCommand;
        if (isW) _warmupCoord.RecordWarmupActivity(tempCommand: rawCommand, isWarmupIncident: rec.Kind == HumanCommandKind.BUG);

        AppendJsonl("commands.jsonl", new
        {
            ts_utc = DateTime.UtcNow.ToString("O"),
            session_id = _sessionId,
            phase = phaseStr,
            excluded_from_official_stats = isW,
            data_classification = "REAL",
            record = rec,
        });

        if (rec.Kind == HumanCommandKind.HELP)
            player.PrintToChat($"[CsBot] {PositioningV4HumanMatchCoordinator.HelpText}");
        else if (rec.Kind == HumanCommandKind.STATUS)
            player.PrintToChat($"[CsBot] Session={_sessionId} | Phase={phaseStr} | R{_officialRoundNumber} CT {_ctScore}x{_trScore} TR | Bomba {_bombState}");
        else if (rec.Kind == HumanCommandKind.BUG)
            player.PrintToChat($"[CsBot] Incidente registrado ({rec.Effect}) — capturando 10s pre + 10s pos.");
        else
            player.PrintToChat($"[CsBot] {(rec.Accepted ? "OK" : "REJEITADO")}: {rec.Effect} ({rec.Reason})");
    }

    private void PersistNewlyClosedIncidents()
    {
        var closed = _humanCoord.IncidentRecorder.ClosedIncidents;
        while (_writtenIncidents < closed.Count)
        {
            var inc = closed[_writtenIncidents++];
            AppendJsonl("incidents.jsonl", new
            {
                ts_utc = DateTime.UtcNow.ToString("O"),
                session_id = _sessionId,
                phase = inc.Phase,
                incident_class = inc.IncidentClass,
                excluded_from_official_stats = inc.ExcludedFromOfficialStats,
                data_classification = _smokeTriggerEnabled && (inc.Category == "smoke_check" || inc.Category == "smoke_warmup_check")
                    ? "AUTOMATED_SMOKE_TEST_EVENT" : "REAL",
                incident = inc,
            });
        }
    }

    private void FlushAllPending(string reason)
    {
        if (_flushCompleted) return;
        _flushCompleted = true;

        _humanCoord.IncidentRecorder.FlushOnMatchEnd();
        PersistNewlyClosedIncidents();

        AppendJsonl("match_events.jsonl", new
        {
            ts_utc = DateTime.UtcNow.ToString("O"),
            session_id = _sessionId,
            phase = _warmupCoord.CurrentPhase.ToString(),
            tick = Server.TickCount,
            round = _officialRoundNumber,
            ct_score = _ctScore,
            tr_score = _trScore,
            event_type = "SESSION_FLUSH_COMPLETED",
            reason,
            incidents_written = _writtenIncidents,
            data_classification = "REAL",
        });

        // Encerrar e descarregar a fila assincrona de I/O antes de sinalizar flush_complete.flag
        StopAndDrainIoQueue();

        try
        {
            string flagPath = Path.Combine(_sessionDir, "flush_complete.flag");
            File.WriteAllText(flagPath, JsonSerializer.Serialize(new
            {
                flushed = true,
                reason,
                session_id = _sessionId,
                phase = _warmupCoord.CurrentPhase.ToString(),
                incidents_written = _writtenIncidents,
                ts_utc = DateTime.UtcNow.ToString("O"),
            }, new JsonSerializerOptions { WriteIndented = true }), Utf8NoBom);
        }
        catch { }
    }

    private void DrainIoQueueLoop()
    {
        var writers = new Dictionary<string, StreamWriter>(StringComparer.OrdinalIgnoreCase);
        try
        {
            int sinceFlush = 0;
            DateTime lastFlush = DateTime.UtcNow;
            foreach (var (fileName, line) in _ioQueue.GetConsumingEnumerable())
            {
                if (!writers.TryGetValue(fileName, out var sw))
                {
                    string path = Path.Combine(_sessionDir, fileName);
                    sw = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 65536), Utf8NoBom)
                    {
                        AutoFlush = false,
                    };
                    writers[fileName] = sw;
                }
                sw.WriteLine(line);
                sinceFlush++;
                var now = DateTime.UtcNow;
                if (sinceFlush >= 32 || (now - lastFlush).TotalMilliseconds >= 1000)
                {
                    foreach (var w in writers.Values) w.Flush();
                    sinceFlush = 0;
                    lastFlush = now;
                }
            }
            foreach (var w in writers.Values) w.Flush();
        }
        catch { }
        finally
        {
            foreach (var w in writers.Values)
            {
                try { w.Flush(); w.Dispose(); } catch { }
            }
        }
    }

    private void StopAndDrainIoQueue()
    {
        if (Interlocked.Exchange(ref _ioWriterStopped, 1) == 0)
        {
            _ioQueue.CompleteAdding();
            try { _ioWriterTask?.Wait(TimeSpan.FromSeconds(4)); } catch { }
        }
    }

    private void AppendJsonl(string fileName, object payload)
    {
        if (string.IsNullOrWhiteSpace(_sessionDir) || Volatile.Read(ref _ioWriterStopped) != 0) return;
        try
        {
            string line = JsonSerializer.Serialize(payload);
            _ioQueue.TryAdd((fileName, line));
        }
        catch { }
    }
}
