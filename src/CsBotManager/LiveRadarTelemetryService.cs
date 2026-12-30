using System.Text.Json;
using System.Text.Json.Serialization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CsBotManager;

public class RadarPlayerDto
{
    [JsonPropertyName("slot")] public int Slot { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("team")] public string Team { get; set; } = string.Empty;
    [JsonPropertyName("is_human")] public bool IsHuman { get; set; }
    [JsonPropertyName("is_bot")] public bool IsBot { get; set; }
    [JsonPropertyName("is_alive")] public bool IsAlive { get; set; }
    [JsonPropertyName("hp")] public int Hp { get; set; }
    [JsonPropertyName("armor")] public int Armor { get; set; }
    [JsonPropertyName("has_helmet")] public bool HasHelmet { get; set; }
    [JsonPropertyName("money")] public int Money { get; set; }
    [JsonPropertyName("weapon")] public string Weapon { get; set; } = string.Empty;
    [JsonPropertyName("x")] public float X { get; set; }
    [JsonPropertyName("y")] public float Y { get; set; }
    [JsonPropertyName("z")] public float Z { get; set; }
    [JsonPropertyName("yaw")] public float Yaw { get; set; }
    [JsonPropertyName("role")] public string Role { get; set; } = string.Empty;
    [JsonPropertyName("spot")] public string Spot { get; set; } = string.Empty;
    [JsonPropertyName("stance")] public string Stance { get; set; } = string.Empty;
    [JsonPropertyName("action")] public string Action { get; set; } = string.Empty;
    [JsonPropertyName("is_spotted")] public bool IsSpotted { get; set; }
    [JsonPropertyName("avatar_url")] public string AvatarUrl { get; set; } = string.Empty;
}

public class RadarC4Dto
{
    [JsonPropertyName("is_planted")] public bool IsPlanted { get; set; }
    [JsonPropertyName("is_dropped")] public bool IsDropped { get; set; }
    [JsonPropertyName("is_defusing")] public bool IsDefusing { get; set; }
    [JsonPropertyName("is_spotted")] public bool IsSpotted { get; set; }
    [JsonPropertyName("site")] public string Site { get; set; } = string.Empty;
    [JsonPropertyName("time_to_explode")] public float TimeToExplode { get; set; }
    [JsonPropertyName("defuse_countdown")] public float DefuseCountdown { get; set; }
    [JsonPropertyName("carrier_name")] public string CarrierName { get; set; } = string.Empty;
    [JsonPropertyName("x")] public float X { get; set; }
    [JsonPropertyName("y")] public float Y { get; set; }
    [JsonPropertyName("z")] public float Z { get; set; }
}

public class RadarStateDto
{
    [JsonPropertyName("map")] public string Map { get; set; } = "de_mirage";
    [JsonPropertyName("ct_score")] public int CtScore { get; set; }
    [JsonPropertyName("tr_score")] public int TrScore { get; set; }
    [JsonPropertyName("round")] public int Round { get; set; }
    [JsonPropertyName("phase")] public string Phase { get; set; } = "FREEZETIME";
    [JsonPropertyName("is_warmup")] public bool IsWarmup { get; set; }
    [JsonPropertyName("is_freezetime")] public bool IsFreezeTime { get; set; }
    [JsonPropertyName("is_paused")] public bool IsPaused { get; set; }
    [JsonPropertyName("is_debug_active")] public bool IsDebugActive { get; set; }
    [JsonPropertyName("human_team")] public string HumanTeam { get; set; } = "CT";
    [JsonPropertyName("human_position_mode")] public string HumanPositionMode { get; set; } = "auto";
    [JsonPropertyName("human_locked_sector")] public string HumanLockedSector { get; set; } = string.Empty;
    [JsonPropertyName("human_locked_label")] public string HumanLockedLabel { get; set; } = "Automático";
    [JsonPropertyName("human_assigned_sector")] public string HumanAssignedSector { get; set; } = string.Empty;
    [JsonPropertyName("human_assigned_detail")] public string HumanAssignedDetail { get; set; } = string.Empty;
    [JsonPropertyName("staging_time_remaining")] public float StagingTimeRemaining { get; set; }
    [JsonPropertyName("buy_state")] public string BuyState { get; set; } = "FULL_BUY";
    [JsonPropertyName("team_money")] public int TeamMoney { get; set; }
    [JsonPropertyName("tactic_name")] public string TacticName { get; set; } = string.Empty;
    [JsonPropertyName("tactic_summary")] public string TacticSummary { get; set; } = string.Empty;
    [JsonPropertyName("tempo")] public string Tempo { get; set; } = string.Empty;
    [JsonPropertyName("tier")] public string Tier { get; set; } = string.Empty;
    [JsonPropertyName("alerts")] public List<string> Alerts { get; set; } = new();
    [JsonPropertyName("last_voice_command")] public string LastVoiceCommand { get; set; } = string.Empty;
    [JsonPropertyName("last_voice_action")] public string LastVoiceAction { get; set; } = string.Empty;
    [JsonPropertyName("c4")] public RadarC4Dto C4 { get; set; } = new();
    [JsonPropertyName("players")] public List<RadarPlayerDto> Players { get; set; } = new();
}

public class LiveRadarTelemetryService
{
    private readonly MapProfileManager _mapProfileManager;
    private readonly RoleManager _roleManager;
    private readonly EconomyManager _economyManager;
    private readonly PacingAndFallbackController _pacingController;
    private readonly Func<CsTeam, TacticalPlan?> _getPlanForTeam;
    private readonly VoiceCommandBridge? _voiceBridge;
    public Func<bool>? IsDebugActiveProvider { get; set; }

    private byte[] _cachedJsonBytes = System.Text.Encoding.UTF8.GetBytes("{\"status\":\"waiting_data\",\"is_paused\":false}");
    private RadarStateDto? _latestDto;
    private readonly object _syncRoot = new();
    private long _lastConsumerReadUtcTicks;

    public LiveRadarTelemetryService(
        MapProfileManager mapProfileManager,
        RoleManager roleManager,
        EconomyManager economyManager,
        PacingAndFallbackController pacingController,
        Func<TacticalPlan> getCurrentPlan,
        VoiceCommandBridge? voiceBridge)
        : this(mapProfileManager, roleManager, economyManager, pacingController, _ => getCurrentPlan(), voiceBridge)
    {
    }

    public LiveRadarTelemetryService(
        MapProfileManager mapProfileManager,
        RoleManager roleManager,
        EconomyManager economyManager,
        PacingAndFallbackController pacingController,
        Func<CsTeam, TacticalPlan?> getPlanForTeam,
        VoiceCommandBridge? voiceBridge)
    {
        _mapProfileManager = mapProfileManager;
        _roleManager = roleManager;
        _economyManager = economyManager;
        _pacingController = pacingController;
        _getPlanForTeam = getPlanForTeam;
        _voiceBridge = voiceBridge;
    }

    public byte[] GetLatestStateBytes()
    {
        Interlocked.Exchange(ref _lastConsumerReadUtcTicks, DateTime.UtcNow.Ticks);
        return Volatile.Read(ref _cachedJsonBytes);
    }

    public void UpdatePausedStateImmediate(bool isPaused)
    {
        lock (_syncRoot)
        {
            var dto = _latestDto ?? new RadarStateDto();
            dto.IsPaused = isPaused;
            _latestDto = dto;
            Volatile.Write(ref _cachedJsonBytes, JsonSerializer.SerializeToUtf8Bytes(dto));
        }
    }

    public void UpdateDebugStateImmediate(bool isDebugActive)
    {
        lock (_syncRoot)
        {
            var dto = _latestDto ?? new RadarStateDto();
            dto.IsDebugActive = isDebugActive;
            _latestDto = dto;
            Volatile.Write(ref _cachedJsonBytes, JsonSerializer.SerializeToUtf8Bytes(dto));
        }
    }

    public void UpdateHumanPositionStateImmediate(
        bool isLocked,
        string lockedSectorName,
        string? tacticId,
        string? tacticName,
        string currentTeam)
    {
        var resolved = CsBotManager.Domain.HumanCtPositionPolicy.EvaluateForRound(
            isLocked, lockedSectorName, tacticId, tacticName, autoFallbackLabel: null, currentTeam: currentTeam);
        lock (_syncRoot)
        {
            var dto = _latestDto ?? new RadarStateDto();
            dto.HumanTeam = currentTeam;
            dto.HumanPositionMode = resolved.Mode;
            dto.HumanLockedSector = isLocked ? resolved.LockedKey : string.Empty;
            dto.HumanLockedLabel = resolved.LockedLabel;
            dto.HumanAssignedSector = resolved.AssignedSector;
            dto.HumanAssignedDetail = resolved.Detail;
            _latestDto = dto;
            Volatile.Write(ref _cachedJsonBytes, JsonSerializer.SerializeToUtf8Bytes(dto));
        }
    }

    internal bool UpdateFromSnapshot(RadarStateDto dto, int tickCount, bool force = false)
    {
        if (!force && tickCount % 3 != 0) return false;
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(dto);
        lock (_syncRoot)
        {
            _latestDto = dto;
            Volatile.Write(ref _cachedJsonBytes, jsonBytes);
        }
        return true;
    }

    public void UpdateTick(
        float currentTime,
        int tickCount,
        int currentRound,
        int ctScore,
        int trScore,
        bool isWarmup,
        bool isFreezeTime,
        bool isPaused,
        bool force = false,
        IReadOnlyList<CCSPlayerController>? preFetchedPlayers = null)
    {
        // Atualiza a 21Hz (tick % 3) quando há consumidor HTTP ativo nos últimos 5s; reduz para 2Hz (tick % 32) quando ocioso.
        if (!force)
        {
            long lastRead = Interlocked.Read(ref _lastConsumerReadUtcTicks);
            bool consumerActive = lastRead > 0 && (DateTime.UtcNow.Ticks - lastRead) <= TimeSpan.TicksPerSecond * 5;
            int mod = consumerActive ? 3 : 32;
            if (tickCount % mod != 0) return;
        }

        try
        {
            var allPlayers = (preFetchedPlayers ?? Utilities.GetPlayers())
                .Where(p => p != null && p.IsValid && !p.IsHLTV).ToList();
            var human = allPlayers.FirstOrDefault(p => !p.IsBot);
            var humanTeam = (human != null && (human.Team == CsTeam.CounterTerrorist || human.Team == CsTeam.Terrorist))
                ? human.Team
                : CsTeam.CounterTerrorist;
            var plan = _getPlanForTeam(humanTeam) ?? new TacticalPlan();

            bool isDebugActive = false;
            try { isDebugActive = IsDebugActiveProvider?.Invoke() == true; } catch { }
            string humanTeamStr = humanTeam == CsTeam.Terrorist ? "TR" : (humanTeam == CsTeam.CounterTerrorist ? "CT" : "SPEC");
            string? autoAssignedLabel = null;
            if (!_roleManager.IsHumanPositionLocked && human != null &&
                plan.TryGetOrderForBot(human.Slot, _roleManager.GetBotRole(human), out var humanOrder) && humanOrder != null)
            {
                var hSpot = _mapProfileManager.GetSpotById(plan.CurrentPhase == RoundPhase.Executing ? humanOrder.ExecuteSpotId : humanOrder.StagingSpotId);
                autoAssignedLabel = hSpot?.Name ?? humanOrder.TargetArea;
            }
            var humanPosResolved = CsBotManager.Domain.HumanCtPositionPolicy.EvaluateForRound(
                _roleManager.IsHumanPositionLocked,
                _roleManager.LockedSectorName,
                plan.SelectedTactic,
                plan.TacticName,
                autoAssignedLabel,
                humanTeamStr);

            var dto = new RadarStateDto
            {
                Map = Server.MapName ?? "de_mirage",
                CtScore = ctScore,
                TrScore = trScore,
                Round = currentRound,
                Phase = plan.CurrentPhase.ToString(),
                IsWarmup = isWarmup,
                IsFreezeTime = isFreezeTime,
                IsPaused = isPaused,
                IsDebugActive = isDebugActive,
                HumanTeam = humanTeamStr,
                HumanPositionMode = humanPosResolved.Mode,
                HumanLockedSector = _roleManager.IsHumanPositionLocked ? humanPosResolved.LockedKey : string.Empty,
                HumanLockedLabel = humanPosResolved.LockedLabel,
                HumanAssignedSector = humanPosResolved.AssignedSector,
                HumanAssignedDetail = humanPosResolved.Detail,
                StagingTimeRemaining = MathF.Max(0.0f, _pacingController.StagingTimeRemaining),
                BuyState = _economyManager.CurrentBuyState.ToString(),
                TacticName = plan.TacticName ?? string.Empty,
                TacticSummary = plan.TacticSummary ?? string.Empty,
                Tempo = plan.RoundTempo.ToString(),
                Tier = plan.PlayTier.ToString(),
                LastVoiceCommand = _voiceBridge?.LastVoiceCommand ?? string.Empty,
                LastVoiceAction = _voiceBridge?.LastVoiceAction ?? string.Empty
            };

            // 1. Alertas Táticos
            if (plan.IsTacticalSaveActive) dto.Alerts.Add("SAVE TÁTICO");
            if (plan.IsHeroicAttempt) dto.Alerts.Add("CLUTCH HEROICO");
            if (plan.IsFlankCoverActive) dto.Alerts.Add("ANTI-RUSH ATIVO");
            if (plan.CurrentAlertLevel == AlertLevel.Level1_PressureNoBomb) dto.Alerts.Add("ALERTA: PRESSÃO NO BOMB");
            if (plan.CurrentAlertLevel == AlertLevel.Level2_BombConfirmed) dto.Alerts.Add("ALERTA: C4 CONFIRMADA");
            if (plan.CtDuoPlay != CtDuoPlayType.None) dto.Alerts.Add($"DUO PLAY: {plan.CtDuoPlay}");

            // 2. Estado da Bomba (C4) - Regras Competitivas Oficiais CS2
            var plantedC4 = Utilities.FindAllEntitiesByDesignerName<CPlantedC4>("planted_c4").FirstOrDefault(c => c.IsValid && c.AbsOrigin != null);
            if (plantedC4 != null)
            {
                dto.C4.IsPlanted = true;
                dto.C4.IsDropped = false;
                dto.C4.IsDefusing = false;
                // Contrato competitivo: sem cronômetro numérico nem barra de desarme no painel
                dto.C4.TimeToExplode = 0.0f;
                dto.C4.DefuseCountdown = 0.0f;
                dto.C4.X = plantedC4.AbsOrigin!.X;
                dto.C4.Y = plantedC4.AbsOrigin!.Y;
                dto.C4.Z = plantedC4.AbsOrigin!.Z;

                string realSite = plantedC4.BombSite == 0 ? "A" : "B";

                // Se o time do jogador for TR, a localização da C4 armada é sempre conhecida.
                // Se for CT, só é revelada no radar se alguém a avistar ou confirmar (regra competitiva oficial).
                bool isSpotted = false;
                if (humanTeam == CsTeam.Terrorist)
                {
                    isSpotted = true;
                }
                else
                {
                    if (plantedC4.BeingDefused || plan.CurrentAlertLevel == AlertLevel.Level2_BombConfirmed)
                    {
                        isSpotted = true;
                    }
                    else
                    {
                        try
                        {
                            if (plantedC4.EntitySpottedState != null && plantedC4.EntitySpottedState.Spotted)
                            {
                                isSpotted = true;
                            }
                        }
                        catch { }

                        if (!isSpotted)
                        {
                            foreach (var p in allPlayers)
                            {
                                if (p.Team == CsTeam.CounterTerrorist && p.PawnIsAlive && p.PlayerPawn.Value?.AbsOrigin != null)
                                {
                                    var pOrigin = p.PlayerPawn.Value.AbsOrigin;
                                    float dx = pOrigin.X - plantedC4.AbsOrigin!.X;
                                    float dy = pOrigin.Y - plantedC4.AbsOrigin!.Y;
                                    float dz = pOrigin.Z - plantedC4.AbsOrigin!.Z;
                                    if ((dx * dx + dy * dy + dz * dz) <= 900f * 900f)
                                    {
                                        isSpotted = true;
                                        break;
                                    }
                                }
                            }
                        }
                    }
                }

                dto.C4.IsSpotted = isSpotted;
                dto.C4.Site = isSpotted ? realSite : "?";
            }
            else
            {
                var droppedC4 = Utilities.FindAllEntitiesByDesignerName<CC4>("weapon_c4").FirstOrDefault(c => c.IsValid && c.AbsOrigin != null);
                if (droppedC4 != null)
                {
                    dto.C4.IsPlanted = false;
                    dto.C4.IsDropped = true;
                    dto.C4.X = droppedC4.AbsOrigin!.X;
                    dto.C4.Y = droppedC4.AbsOrigin!.Y;
                    dto.C4.Z = droppedC4.AbsOrigin!.Z;

                    bool isSpotted = false;
                    if (humanTeam == CsTeam.Terrorist)
                    {
                        isSpotted = true;
                    }
                    else
                    {
                        try
                        {
                            if (droppedC4.EntitySpottedState != null && droppedC4.EntitySpottedState.Spotted)
                            {
                                isSpotted = true;
                            }
                        }
                        catch { }

                        if (!isSpotted)
                        {
                            foreach (var p in allPlayers)
                            {
                                if (p.Team == CsTeam.CounterTerrorist && p.PawnIsAlive && p.PlayerPawn.Value?.AbsOrigin != null)
                                {
                                    var pOrigin = p.PlayerPawn.Value.AbsOrigin;
                                    float dx = pOrigin.X - droppedC4.AbsOrigin!.X;
                                    float dy = pOrigin.Y - droppedC4.AbsOrigin!.Y;
                                    if ((dx * dx + dy * dy) <= 650f * 650f)
                                    {
                                        isSpotted = true;
                                        break;
                                    }
                                }
                            }
                        }
                    }

                    dto.C4.IsSpotted = isSpotted;
                }
                else
                {
                    dto.C4.IsPlanted = false;
                    dto.C4.IsDropped = false;
                    dto.C4.IsSpotted = false;
                }
            }

            // 3. Mapeamento de Jogadores
            int teamCashSum = 0;
            foreach (var p in allPlayers)
            {
                var pawn = p.PlayerPawn.Value;
                bool isAlive = p.PawnIsAlive && pawn != null;
                string teamStr = p.Team == CsTeam.CounterTerrorist ? "CT" : (p.Team == CsTeam.Terrorist ? "TR" : "SPEC");

                int money = p.InGameMoneyServices?.Account ?? 0;
                if (p.Team == humanTeam)
                {
                    teamCashSum += money;
                }

                // Identifica se o jogador é o portador da C4
                if (!dto.C4.IsPlanted && !dto.C4.IsDropped && p.Team == CsTeam.Terrorist && isAlive)
                {
                    var weapons = pawn?.WeaponServices?.MyWeapons;
                    if (weapons != null)
                    {
                        foreach (var w in weapons)
                        {
                            if (w?.Value?.DesignerName == "weapon_c4")
                            {
                                dto.C4.CarrierName = p.PlayerName;
                                break;
                            }
                        }
                    }
                }

                string weaponName = pawn?.WeaponServices?.ActiveWeapon.Value?.DesignerName?.Replace("weapon_", "") ?? "none";
                float posX = pawn?.AbsOrigin?.X ?? 0f;
                float posY = pawn?.AbsOrigin?.Y ?? 0f;
                float posZ = pawn?.AbsOrigin?.Z ?? 0f;
                float yaw = pawn?.EyeAngles?.Y ?? 0f;

                string roleStr = "";
                string spotStr = "";
                string stanceStr = "";
                string actionStr = "";

                if (p.IsBot)
                {
                    if (p.Team == humanTeam)
                    {
                        var role = _roleManager.GetBotRole(p);
                        roleStr = role?.ToString() ?? "Bot";

                        if (plan.TryGetOrderForBot(p.Slot, role, out var order) && order != null)
                        {
                            string activeSpotId = (plan.CurrentPhase == RoundPhase.Executing)
                                ? order.ExecuteSpotId
                                : order.StagingSpotId;

                            var spot = _mapProfileManager.GetSpotById(activeSpotId);
                            spotStr = spot?.Name ?? order.TargetArea;

                            string lockedLabel = string.IsNullOrWhiteSpace(order.TargetArea)
                                ? "Travado no Site"
                                : $"Travado {order.TargetArea}";

                            stanceStr = order.IsFallingBack ? "Recuando" : order.HoldSiteLocked ? lockedLabel : order.Stance switch
                            {
                                EngagementStance.PASSIVE_HOLD => "Passivo",
                                EngagementStance.JIGGLE_INFO => "Jiggle-Peek",
                                EngagementStance.ONE_AND_DONE => "One&Done",
                                EngagementStance.AGGRESSIVE_POKE => "Poke",
                                _ => "Hold"
                            };

                            actionStr = order.HoldSiteLocked ? lockedLabel : (order.IsFallingBack ? "Recuando" : "Cobrir Ângulo");
                        }
                    }
                }
                else
                {
                    roleStr = "Humano (Você)";
                    spotStr = CsBotManager.Domain.Maps.SectorClassifierRegistry.Active.ClassifyPlayer(p).SectorName;
                    stanceStr = "Livre";
                    actionStr = "Comandante";
                }

                bool isSpotted = false;
                if (pawn != null)
                {
                    try
                    {
                        isSpotted = pawn.EntitySpottedState != null && pawn.EntitySpottedState.Spotted;
                    }
                    catch { }
                }

                dto.Players.Add(new RadarPlayerDto
                {
                    Slot = p.Slot,
                    Name = p.PlayerName,
                    Team = teamStr,
                    IsHuman = !p.IsBot,
                    IsBot = p.IsBot,
                    IsAlive = isAlive,
                    Hp = pawn?.Health ?? 0,
                    Armor = pawn?.ArmorValue ?? 0,
                    HasHelmet = (pawn?.ItemServices as CCSPlayer_ItemServices)?.HasHelmet ?? false,
                    Money = money,
                    Weapon = weaponName,
                    X = posX,
                    Y = posY,
                    Z = posZ,
                    Yaw = yaw,
                    Role = roleStr,
                    Spot = spotStr,
                    Stance = stanceStr,
                    Action = actionStr,
                    IsSpotted = isSpotted,
                    AvatarUrl = CsBotManager.Domain.TeamBotIdentity.ResolveAvatarPath(p.PlayerName, isHuman: !p.IsBot)
                });
            }

            dto.TeamMoney = teamCashSum;

            byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(dto);
            lock (_syncRoot)
            {
                _latestDto = dto;
                Volatile.Write(ref _cachedJsonBytes, jsonBytes);
            }
        }
        catch (Exception ex)
        {
            MatchTelemetryLogger.SafePrintToConsole($"[LiveRadarTelemetryService] Erro ao serializar estado: {ex.Message}");
        }
    }
}
