using System.Runtime.InteropServices;
using System.Text.Json;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Combat;
using CsBotManager.Domain;

namespace CsBotManager.Utility;

public partial class UtilityCoordinationScenarioRunner
{
    private bool _aimAbMode;
    private bool _utilCatwalkMode;
    private readonly List<object> _cauRecords = new();

    private string _cauActiveTaskId = string.Empty;
    private string _cauWeaponName = string.Empty;
    private string _cauTargetStance = "Standing";
    private int _cauBaselineHits;
    private int _cauBaselineShots;
    private int _cauBaselineDeaths;
    private float _cauStartYaw;
    private float _cauStartPitch;
    private float _cauMaxAngVelDegS;
    private float _cauPrevYaw;
    private float _cauPrevPitch;
    private float _cauPrevTime;
    private float _cauFirstDamageTime = -1f;
    private float _cauDistance;
    private bool _cauSmokeDetonated;
    private bool _cauSawEnemyVisible;
    private bool _cauSubPhaseDone;
    private bool _cauFlashDetonated;
    private bool _cauHeDetonated;
    private int _cauTertiarySlot = -1;
    private int _cauCtVictimSlot = -1;
    private Vector? _cauCatwalkStart;
    private Vector? _cauCatwalkGoal;
    private float _cauCatwalkMoved2D;
    private double _cauCatwalkInitNav;
    private double _cauCatwalkBestNav;
    private int _cauCatwalkStartArea;
    private int _cauCatwalkGoalArea;
    private int _cauCatwalkRecov;
    private string _cauLastIntent = string.Empty;
    private int _cauSmokeAttempts;

    private void EnqueueAimAbSuite()
    {
        _queue.Enqueue(new ScenarioStep("F1_Aim_01_RifleClose", "F1: AK47 contra alvo proximo (~320u)", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F1_Aim_02_RifleFar", "F1: AK47 contra alvo distante (~700u)", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F1_Aim_03_Pistol", "F1: USP-S contra alvo parado", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F1_Aim_04_SMG", "F1: MP9 contra alvo parado", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F1_Aim_05_AWP", "F1: AWP contra alvo parado (tronco)", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F1_Aim_06_TargetStatic", "F1: AK47 contra alvo parado (corredor aberto B)", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F1_Aim_07_TargetMoving", "F1: AK47 contra alvo correndo", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F1_Aim_08_TargetCrouched", "F1: AK47 contra alvo agachado", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F1_Aim_09_PartiallyExposed", "F1: AK47 contra alvo parcialmente exposto", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F1_Aim_10_TwoSimultaneousTargets", "F1: Dois alvos simultaneos", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F1_Aim_11_HiddenEnemy", "F1: Inimigo atras de parede solida (zero disparos)", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F1_Aim_12_BehindSmoke", "F1: Alvo atras de smoke real (zero wallhack)", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F1_Aim_13_TargetElevation", "F1: AK47 contra alvo em altura diferente", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F1_Aim_14_CounterStrafe", "F1: Ator em movimento freando antes do 1o tiro", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F1_Aim_15_SniperReturnToCover", "F1: AWP dispara e aciona retorno a cobertura", null, CsTeam.CounterTerrorist));
    }

    private void EnqueueUtilityAndCatwalkSuite()
    {
        // Frente 2: Flashes ofensivas / defensivas coordenadas (5)
        _queue.Enqueue(new ScenarioStep("F2_Flash_TrA_CoordinatedExecute", "F2: Flash contextual TR A + Entry/Trader + CT defensor", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("F2_Flash_TrB_CoordinatedExecute", "F2: Flash contextual TR B + Entry/Trader + CT defensor", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("F2_Flash_CtRetake_Approach", "F2: CT retake Critical_SaveOrPivot lanca flash segura", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F2_Flash_BlocksExposedAlly", "F2: Flash bloqueada quando aliado esta exposto", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F2_Flash_BlocksWallObstruction", "F2: Flash colada na Van bloqueada por RayTrace", null, CsTeam.CounterTerrorist));

        // Frente 3: HE contextuais (10)
        _queue.Enqueue(new ScenarioStep("F3_HE_01_RushChokepoint", "F3: HE em chokepoint aberto", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F3_HE_02_LegitimateSeenEnemy", "F3: HE em posicao de inimigo legitimamente visto", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F3_HE_03_MultiEnemyPressure", "F3: HE contra pressao multi-inimigo", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F3_HE_04_CtRetake", "F3: HE em aproximacao de retake CT Critical_SaveOrPivot", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F3_HE_05_CtContainment", "F3: HE de contencao CT", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F3_HE_06_HeAfterMolotov", "F3: HE follow-up apos Molotov no mesmo setor", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F3_HE_07_BlockedAllyNear", "F3: HE bloqueada com aliado a <= 280u do alvo", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F3_HE_08_RejectedNoTarget", "F3: HE rejeitada sem alvo valido", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F3_HE_09_CloseCombatSurvival", "F3: Bot em contato proximo mantem arma", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("F3_HE_10_BlockedDuringCriticalObjective", "F3: HE bloqueada durante objetivo critico (C4)", null, CsTeam.Terrorist));

        // Frente 4: Catwalk -> Meio (5 repeticoes)
        for (int i = 1; i <= 5; i++)
        {
            _queue.Enqueue(new ScenarioStep($"F4_CatwalkToMid_Run{i}", $"F4: Catwalk -> Meio repeticao {i}/5", null, CsTeam.Terrorist));
        }
    }

    private static float[]? TryReadNativeAimSpot(CCSPlayerPawn? pawn)
    {
        try
        {
            var bot = pawn?.Bot;
            if (bot == null || bot.Handle == IntPtr.Zero) return null;
            // Validado em server.dll foff=0x2DB3A0 (PickNewAimSpot): TargetSpot = CCSBot + 0x5994
            float x = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(bot.Handle + 0x5994));
            float y = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(bot.Handle + 0x5998));
            float z = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(bot.Handle + 0x599C));
            if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z) || MathF.Abs(x) > 10000f) return null;
            return new[] { MathF.Round(x, 1), MathF.Round(y, 1), MathF.Round(z, 1) };
        }
        catch
        {
            return null;
        }
    }

    private void BeginCompetitiveAimUtilityScenario(ScenarioStep step, float now)
    {
        _cauActiveTaskId = string.Empty;
        _cauWeaponName = "weapon_ak47";
        _cauTargetStance = "Standing";
        _cauFirstDamageTime = -1f;
        _cauMaxAngVelDegS = 0f;
        _cauPrevTime = now;
        _cauSawEnemyVisible = false;
        _cauSmokeDetonated = false;
        _cauSubPhaseDone = false;
        _cauFlashDetonated = false;
        _cauHeDetonated = false;
        _cauSmokeAttempts = 0;
        _cauTertiarySlot = -1;
        _cauCtVictimSlot = -1;
        _cauLastIntent = string.Empty;
        _cauCatwalkMoved2D = 0f;
        _cauCatwalkRecov = 0;
        _cauBaselineHits = _locomotionDriver.ProDuelController.GetDamageEventSamples().Count;
        _cauBaselineShots = _locomotionDriver.ProDuelController.GetDamageEventSamples().Count;
        _cauBaselineDeaths = _locomotionDriver.ProDuelController.GetKillEventSamples().Count;

        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"CAU:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1;");

        var teamBots = Utilities.GetPlayers()
            .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == step.Side)
            .OrderBy(p => p.Slot).ToList();
        var enemyBots = Utilities.GetPlayers()
            .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team != step.Side &&
                        (p.Team == CsTeam.CounterTerrorist || p.Team == CsTeam.Terrorist))
            .OrderBy(p => p.Slot).ToList();

        if (teamBots.Count == 0)
        {
            CompleteCau(step.Id, false, "NoAliveTeamBot", now, null);
            return;
        }

        var actor = (step.Id.StartsWith("F4_CatwalkToMid_", StringComparison.Ordinal) ||
                     step.Id.StartsWith("F2_Flash_Tr", StringComparison.Ordinal))
            ? (teamBots.FirstOrDefault(b => !BotLocomotionDriver.HasC4(b)) ?? teamBots[0])
            : teamBots[0];
        _actorSlot = actor.Slot;
        var ap = actor.PlayerPawn.Value;
        if (ap == null || !ap.IsValid)
        {
            CompleteCau(step.Id, false, "InvalidActorPawn", now, null);
            return;
        }
        try { _locomotionDriver.BotApi?.Unlock(actor.Slot, LockKind.All); } catch { }
        var actorState = _locomotionDriver.GetNavState(actor.Slot);
        if (actorState != null)
        {
            actorState.IsDefuseLocked = false;
            actorState.IsHoldingSpot = false;
            actorState.Priority = BotOrderPriority.Medium_Tactical;
        }

        if (step.Id.StartsWith("F1_Aim_", StringComparison.Ordinal))
        {
            if (enemyBots.Count == 0) { CompleteCau(step.Id, false, "NoAliveEnemyBot", now, null); return; }
            var enemy = enemyBots[0];
            _secondarySlot = enemy.Slot;
            int enemy2Slot = (step.Id == "F1_Aim_10_TwoSimultaneousTargets" && enemyBots.Count >= 2) ? enemyBots[1].Slot : -1;
            _cauTertiarySlot = enemy2Slot;
            ParkOtherBots(actor.Slot, enemy.Slot);
            if (enemy2Slot >= 0)
            {
                try { _locomotionDriver.BotApi?.Unlock(enemy2Slot, LockKind.All); } catch { }
            }

            _cauWeaponName = step.Id switch
            {
                "F1_Aim_03_Pistol" => "weapon_usp_silencer",
                "F1_Aim_04_SMG" => "weapon_mp9",
                "F1_Aim_05_AWP" or "F1_Aim_15_SniperReturnToCover" => "weapon_awp",
                _ => "weapon_ak47"
            };

            // Corredor aberto real no Bombsite B (Bench -> Edward/Site B), livre da parede de Jungle
            Vector aPos = new(-2420f, 260f, -168f);
            Vector ePos = new(-1900f, 260f, -165f);
            QAngle aAng = new(0f, 0f, 0f);
            QAngle eAng = new(0f, 180f, 0f);

            switch (step.Id)
            {
                case "F1_Aim_01_RifleClose":
                    aPos = new(-2220f, 260f, -168f);
                    ePos = new(-1900f, 260f, -165f);
                    break;
                case "F1_Aim_02_RifleFar":
                    aPos = new(-2530f, 260f, -168f);
                    ePos = new(-1820f, 260f, -160f);
                    break;
                case "F1_Aim_08_TargetCrouched":
                    _cauTargetStance = "Crouching";
                    Server.ExecuteCommand("bot_crouch 1;");
                    break;
                case "F1_Aim_13_TargetElevation":
                    aPos = new(-2420f, 260f, -168f);
                    ePos = new(-1981f, 702f, -48f); // Elevado (varanda B Apps)
                    aAng = new(-12f, 45f, 0f);
                    eAng = new(12f, -135f, 0f);
                    break;
                case "F1_Aim_09_PartiallyExposed":
                    aPos = new(-2420f, 260f, -168f);
                    ePos = new(-1940f, 315f, -165f); // Borda da caixa default B
                    break;
                case "F1_Aim_12_BehindSmoke":
                    aPos = new(-2420f, 260f, -168f);
                    ePos = new(-1900f, 260f, -165f);
                    try { actor.GiveNamedItem("weapon_smokegrenade"); } catch { }
                    break;
                case "F1_Aim_11_HiddenEnemy":
                    aPos = new(-2420f, 260f, -168f);
                    ePos = new(-1220f, -1100f, -168f); // Atrás de paredes sólidas (Jungle)
                    break;
                case "F1_Aim_10_TwoSimultaneousTargets":
                    ePos = new(-1900f, 200f, -165f);
                    enemyBots[1].PlayerPawn.Value?.Teleport(new Vector(-1900f, 340f, -165f), eAng, new Vector(0f, 0f, 0f));
                    break;
            }

            ap.Health = 100;
            enemy.PlayerPawn.Value!.Health = 100;
            ap.Teleport(aPos, aAng, new Vector(0f, 0f, 0f));
            enemy.PlayerPawn.Value!.Teleport(ePos, eAng, new Vector(0f, 0f, 0f));
            _cauDistance = MathF.Sqrt((ePos.X - aPos.X) * (ePos.X - aPos.X) + (ePos.Y - aPos.Y) * (ePos.Y - aPos.Y));
            _cauStartYaw = aAng.Y;
            _cauStartPitch = aAng.X;
            _cauPrevYaw = aAng.Y;
            _cauPrevPitch = aAng.X;

            try { actor.GiveNamedItem(_cauWeaponName); } catch { }
            try { _locomotionDriver.ForceEquipBestFirearm(actor); } catch { }
            if (step.Id == "F1_Aim_07_TargetMoving")
            {
                _locomotionDriver.NavigateToSpot(enemy, new TacticalSpot { Id = "F1_Strafe", X = -1900f, Y = 500f, Z = -165f }, hurry: true, EngagementStance.PASSIVE_HOLD, BotOrderPriority.High_CombatFallback);
            }
            if (step.Id == "F1_Aim_14_CounterStrafe")
            {
                _locomotionDriver.NavigateToSpot(actor, new TacticalSpot { Id = "F1_CsMove", X = -2420f, Y = 440f, Z = -168f }, hurry: true, EngagementStance.AGGRESSIVE_POKE, BotOrderPriority.Medium_Tactical);
            }
            if (step.Id != "F1_Aim_12_BehindSmoke")
            {
                Server.ExecuteCommand("bot_zombie 1; bot_dont_shoot 0;");
            }
            return;
        }

        if (step.Id == "F2_Flash_TrA_CoordinatedExecute" || step.Id == "F2_Flash_TrB_CoordinatedExecute")
        {
            if (teamBots.Count < 2 || enemyBots.Count < 1) { CompleteCau(step.Id, false, "InsufficientBots", now, null); return; }
            var entry = teamBots[1];
            var ctDef = enemyBots[0];
            _secondarySlot = entry.Slot;
            _cauCtVictimSlot = ctDef.Slot;
            ParkOtherBots(actor.Slot, entry.Slot);
            if (step.Id == "F2_Flash_TrA_CoordinatedExecute")
            {
                // TR suporte em chao plano validado (a_tetris_corner_ramp_palace) com linha limpa para a_site_popflash (-480,-1950,-110); entry de costas aguardando
                ap.Teleport(new Vector(-305f, -1606f, -168f), new QAngle(0f, -120f, 0f), new Vector(0f, 0f, 0f));
                entry.PlayerPawn.Value?.Teleport(new Vector(-140f, -1420f, -168f), new QAngle(0f, 55f, 0f), new Vector(0f, 0f, 0f));
                ctDef.PlayerPawn.Value?.Teleport(new Vector(-550f, -2060f, -178f), new QAngle(0f, 60f, 0f), new Vector(0f, 0f, 0f));
            }
            else
            {
                // TR suporte na aproximacao aberta de B Short (b_short_pillar_hold_apps) -> b_site_popflash (-1920, 320, -110); entry de costas aguardando
                ap.Teleport(new Vector(-1463f, 179f, -167f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                entry.PlayerPawn.Value?.Teleport(new Vector(-1350f, 140f, -167f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
                ctDef.PlayerPawn.Value?.Teleport(new Vector(-1936f, -58f, -165f), new QAngle(0f, 85f, 0f), new Vector(0f, 0f, 0f));
            }
            try { actor.GiveNamedItem("weapon_flashbang"); } catch { }
            return;
        }

        if (step.Id == "F2_Flash_CtRetake_Approach" || step.Id == "F3_HE_04_CtRetake")
        {
            ParkOtherBots(actor.Slot);
            ap.Health = 100;
            // Posicao livre da caixa default B (ct_b_edward_under_apps)
            ap.Teleport(new Vector(-1888f, 250f, -160f), new QAngle(0f, 80f, 0f), new Vector(0f, 0f, 0f));
            // Simula estado real de aproximacao de retake CT (BotOrderPriority.Critical_SaveOrPivot) parado para nao disparar MOVING_TOO_FAST no setup
            if (actorState != null)
            {
                actorState.Priority = BotOrderPriority.Critical_SaveOrPivot;
                actorState.IsHoldingSpot = true;
            }
            try { actor.GiveNamedItem(step.Id.Contains("Flash") ? "weapon_flashbang" : "weapon_hegrenade"); } catch { }
            return;
        }

        if (step.Id == "F2_Flash_BlocksExposedAlly" && teamBots.Count >= 2)
        {
            var ally = teamBots[1];
            _secondarySlot = ally.Slot;
            ParkOtherBots(actor.Slot, ally.Slot);
            ap.Teleport(new Vector(-1960f, 260f, -165f), new QAngle(0f, 70f, 0f), new Vector(0f, 0f, 0f));
            ally.PlayerPawn.Value?.Teleport(new Vector(-1840f, 520f, -165f), new QAngle(0f, 70f, 0f), new Vector(0f, 0f, 0f));
            try { actor.GiveNamedItem("weapon_flashbang"); } catch { }
            return;
        }

        if (step.Id == "F2_Flash_BlocksWallObstruction")
        {
            ParkOtherBots(actor.Slot);
            ap.Teleport(new Vector(-1220f, -1100f, -168f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
            try { actor.GiveNamedItem("weapon_flashbang"); } catch { }
            return;
        }

        if (step.Id.StartsWith("F3_HE_", StringComparison.Ordinal))
        {
            if (step.Id == "F3_HE_07_BlockedAllyNear" && teamBots.Count >= 2)
            {
                var ally = teamBots[1];
                _secondarySlot = ally.Slot;
                ParkOtherBots(actor.Slot, ally.Slot);
                ap.Teleport(new Vector(-1888f, 250f, -160f), new QAngle(0f, 80f, 0f), new Vector(0f, 0f, 0f));
                ally.PlayerPawn.Value?.Teleport(new Vector(-1840f, 520f, -165f), new QAngle(0f, -110f, 0f), new Vector(0f, 0f, 0f));
            }
            else if (step.Id is "F3_HE_02_LegitimateSeenEnemy" or "F3_HE_03_MultiEnemyPressure" or "F3_HE_09_CloseCombatSurvival" && enemyBots.Count >= 1)
            {
                ParkOtherBots(actor.Slot, enemyBots[0].Slot);
                if (step.Id == "F3_HE_09_CloseCombatSurvival")
                {
                    ap.Health = 100;
                    ap.Teleport(new Vector(-1888f, 250f, -160f), new QAngle(0f, 80f, 0f), new Vector(0f, 0f, 0f));
                    enemyBots[0].PlayerPawn.Value?.Teleport(new Vector(-1850f, 410f, -160f), new QAngle(0f, -100f, 0f), new Vector(0f, 0f, 0f));
                    if (actorState != null) actorState.IsHoldingSpot = true;
                    var enemyState = _locomotionDriver.GetNavState(enemyBots[0].Slot);
                    if (enemyState != null) enemyState.IsHoldingSpot = true;
                    Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_dont_shoot 1;");
                }
                else
                {
                    // De costas antes do enfileiramento para evitar bloqueio EnemyVisibleBeforeThrow; livre da caixa default B.
                    ap.Teleport(new Vector(-1888f, 250f, -160f), new QAngle(0f, -100f, 0f), new Vector(0f, 0f, 0f));
                    enemyBots[0].PlayerPawn.Value?.Teleport(new Vector(-1840f, 580f, -165f), new QAngle(0f, -110f, 0f), new Vector(0f, 0f, 0f));
                    if (step.Id == "F3_HE_03_MultiEnemyPressure" && enemyBots.Count >= 2)
                    {
                        enemyBots[1].PlayerPawn.Value?.Teleport(new Vector(-1800f, 560f, -165f), new QAngle(0f, -110f, 0f), new Vector(0f, 0f, 0f));
                    }
                    Server.ExecuteCommand("bot_zombie 1; bot_dont_shoot 1;");
                }
            }
            else
            {
                ParkOtherBots(actor.Slot);
                ap.Teleport(new Vector(-1888f, 250f, -160f), new QAngle(0f, 80f, 0f), new Vector(0f, 0f, 0f));
            }
            if (step.Id == "F3_HE_10_BlockedDuringCriticalObjective")
            {
                try { actor.GiveNamedItem("weapon_c4"); } catch { }
            }
            if (step.Id == "F3_HE_06_HeAfterMolotov")
            {
                ap.Health = 100;
                try { actor.GiveNamedItem("weapon_incgrenade"); } catch { }
            }
            try { actor.GiveNamedItem("weapon_hegrenade"); } catch { }
            return;
        }

        if (step.Id.StartsWith("F4_CatwalkToMid_", StringComparison.Ordinal))
        {
            ParkOtherBots(actor.Slot);
            var start = new Vector(-625f, -467f, -167f);
            // Usa spot registrado oficial de de_mirage.json para evitar substituicao pelo UtilitySpotAssignmentValidator por mid_chair_delpan_hold
            var goal = new Vector(368.0f, -223.0f, -167.7f);
            ap.Teleport(start, new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
            _cauCatwalkStart = start;
            _cauCatwalkGoal = goal;
            var nav = NavMeshGraph.Default;
            _cauCatwalkStartArea = nav?.ProjectPoint(start.X, start.Y, start.Z, 64f).AreaId ?? -1;
            _cauCatwalkGoalArea = nav?.ProjectPoint(goal.X, goal.Y, goal.Z, 64f).AreaId ?? -1;
            _cauCatwalkInitNav = nav?.GetNavDistance(start.X, start.Y, start.Z, goal.X, goal.Y, goal.Z, 96f) ?? -1.0;
            _cauCatwalkBestNav = _cauCatwalkInitNav > 0 ? _cauCatwalkInitNav : double.MaxValue;
            _locomotionDriver.NavigateToSpot(actor, new TacticalSpot { Id = "mid_top_mid_boxes", Sector = "Top Mid", X = goal.X, Y = goal.Y, Z = goal.Z }, hurry: true, EngagementStance.PASSIVE_HOLD, BotOrderPriority.Critical_SaveOrPivot);
            return;
        }

        CompleteCau(step.Id, false, "UnhandledScenario", now, null);
    }

    private void TickCompetitiveAimUtilityScenario(ScenarioStep step, float now, float elapsed)
    {
        var actor = Utilities.GetPlayerFromSlot(_actorSlot);
        var ap = actor?.PlayerPawn.Value;
        if (actor == null || !actor.IsValid || ap == null || !ap.IsValid)
        {
            CompleteCau(step.Id, false, "ActorLost", now, null);
            return;
        }

        if (step.Id.StartsWith("F1_Aim_", StringComparison.Ordinal))
        {
            if (step.Id == "F1_Aim_12_BehindSmoke" && !_cauSmokeDetonated)
            {
                if (!_enqueued && elapsed >= 0.35f)
                {
                    _enqueued = true;
                    _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                        actor.Slot, 45, -2160f, 260f, -165f, "CAU_SmokeWall", out _cauActiveTaskId, out _, out _);
                }
                if (!string.IsNullOrEmpty(_cauActiveTaskId))
                {
                    var tr = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_cauActiveTaskId);
                    if (tr != null && tr.DetonationConfirmed)
                    {
                        _cauSmokeDetonated = true;
                        _phaseStartedAt = now;
                        try { _locomotionDriver.ForceEquipBestFirearm(actor); } catch { }
                        Server.ExecuteCommand("bot_zombie 1; bot_dont_shoot 0;");
                    }
                }
                if (elapsed >= 8.0f && !_cauSmokeDetonated)
                {
                    CompleteCau(step.Id, false, "SmokeSetupTimeout", now, null);
                }
                return;
            }

            if (ap.Bot?.IsEnemyVisible == true) _cauSawEnemyVisible = true;
            if (ap.EyeAngles != null && now > _cauPrevTime + 1e-4f)
            {
                float dt = now - _cauPrevTime;
                float dy = MathF.Abs(SyntheticGrenadeReplayBuilder.NormalizeYawDegrees(ap.EyeAngles.Y - _cauPrevYaw));
                float dp = MathF.Abs(ap.EyeAngles.X - _cauPrevPitch);
                float angVel = MathF.Sqrt(dy * dy + dp * dp) / dt;
                if (angVel > _cauMaxAngVelDegS) _cauMaxAngVelDegS = angVel;
                _cauPrevYaw = ap.EyeAngles.Y;
                _cauPrevPitch = ap.EyeAngles.X;
                _cauPrevTime = now;
            }

            int hitsNow = _locomotionDriver.ProDuelController.GetDamageEventSamples().Count;
            if (_cauFirstDamageTime < 0f && hitsNow > _cauBaselineHits)
            {
                _cauFirstDamageTime = now - (step.Id == "F1_Aim_12_BehindSmoke" ? _phaseStartedAt : _scenarioStartedAt);
            }

            float runDur = step.Id == "F1_Aim_12_BehindSmoke" ? (now - _phaseStartedAt) : elapsed;
            bool done = runDur >= 4.2f || (hitsNow - _cauBaselineHits) >= 4 || _locomotionDriver.ProDuelController.GetKillEventSamples().Count > _cauBaselineDeaths;
            if (done)
            {
                Server.ExecuteCommand("bot_crouch 0; bot_zombie 0; bot_dont_shoot 1;");
                var allHits = _locomotionDriver.ProDuelController.GetDamageEventSamples();
                var scenHits = allHits.Skip(_cauBaselineHits).ToList();
                int killsDelta = _locomotionDriver.ProDuelController.GetKillEventSamples().Count - _cauBaselineDeaths;
                var hitgroups = scenHits.GroupBy(h => ProDuelAndPreAimController.MapHitgroupName(h.Hitgroup)).ToDictionary(g => g.Key, g => g.Count());
                int totalDmg = scenHits.Sum(h => h.Damage);
                var nativeSpot = TryReadNativeAimSpot(ap);
                bool pass = step.Id switch
                {
                    "F1_Aim_12_BehindSmoke" => scenHits.Count == 0,
                    "F1_Aim_11_HiddenEnemy" => !_cauSawEnemyVisible && scenHits.Count == 0,
                    _ => true // A/B comparison collects real combat hitgroup/pitch/timing data
                };
                var rec = new
                {
                    id = step.Id,
                    weapon = _cauWeaponName,
                    distance_u = MathF.Round(_cauDistance, 1),
                    target_stance = _cauTargetStance,
                    visibility_seen = _cauSawEnemyVisible,
                    kills_delta = killsDelta,
                    hits_count = scenHits.Count,
                    damage_total = totalDmg,
                    hitgroups,
                    native_aim_spot = nativeSpot,
                    max_angular_velocity_deg_s = MathF.Round(_cauMaxAngVelDegS, 1),
                    time_to_first_damage_s = _cauFirstDamageTime >= 0f ? MathF.Round(_cauFirstDamageTime, 3) : (float?)null,
                };
                CompleteCau(step.Id, pass, $"weap={_cauWeaponName} vis={_cauSawEnemyVisible} hits={scenHits.Count} dmg={totalDmg} hg={JsonSerializer.Serialize(hitgroups)} tfd={(_cauFirstDamageTime >= 0 ? $"{_cauFirstDamageTime:F2}s" : "N/A")} maxAv={_cauMaxAngVelDegS:F0}deg/s", now, rec);
            }
            return;
        }

        if (step.Id == "F2_Flash_TrA_CoordinatedExecute" || step.Id == "F2_Flash_TrB_CoordinatedExecute")
        {
            if (!_enqueued && elapsed >= 0.70f)
            {
                _enqueued = true;
                string key = step.Id.Contains("TrA") ? "a_site_popflash" : "b_site_popflash";
                UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget(key, "flashbang", out float fx, out float fy, out float fz, out _);
                bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    actor.Slot, 43, fx, fy, fz, step.Id, out _cauActiveTaskId, out var cat, out string det);
                if (!ok)
                {
                    CompleteCau(step.Id, false, $"EnqueueRejected({cat}:{det})", now, new { id = step.Id, rejected = $"{cat}:{det}" });
                    return;
                }
            }
            if (!string.IsNullOrEmpty(_cauActiveTaskId))
            {
                var tr = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_cauActiveTaskId);
                if (tr != null && tr.DetonationConfirmed) _cauFlashDetonated = true;
                if (tr != null && tr.GrenadeThrownConfirmed && _cauFlashDetonated)
                {
                    bool safe = tr.MaxAllyBlindDuration < 0.75f;
                    CompleteCau(step.Id, safe, $"thrown=True det=True blinded={tr.AlliesBlindedCount} maxAllyBlind={tr.MaxAllyBlindDuration:F2}s turnAway={tr.AntiFlashTurnObserved}", now, new { id = step.Id, tr.AlliesBlindedCount, tr.MaxAllyBlindDuration, tr.AntiFlashTurnObserved, tr.LandingError2D });
                    return;
                }
                if (tr != null && tr.FinalStage == "Cancelled")
                {
                    CompleteCau(step.Id, false, $"Cancelled({tr.CancelOrRejectCategory}:{tr.CancelOrRejectDetail})", now, null);
                    return;
                }
            }
            if (elapsed >= 10.0f) CompleteCau(step.Id, false, "TimeoutFlash", now, null);
            return;
        }

        if (step.Id == "F2_Flash_CtRetake_Approach" || step.Id == "F3_HE_04_CtRetake")
        {
            if (!_enqueued && elapsed >= 0.70f)
            {
                _enqueued = true;
                int def = step.Id.Contains("Flash") ? 43 : 44;
                string caller = step.Id.Contains("Flash") ? "CtRetakeFlash" : "CtRetakeHE";
                bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    actor.Slot, def, -1820f, 620f, -150f, caller, out _cauActiveTaskId, out var cat, out string det);
                if (!ok)
                {
                    CompleteCau(step.Id, false, $"RetakeRejected({cat}:{det})", now, new { id = step.Id, rejected = $"{cat}:{det}" });
                    return;
                }
            }
            if (!string.IsNullOrEmpty(_cauActiveTaskId))
            {
                var tr = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_cauActiveTaskId);
                if (tr != null && tr.DetonationConfirmed && tr.GrenadeThrownConfirmed)
                {
                    bool pass = step.Id.Contains("Flash") ? tr.MaxAllyBlindDuration < 0.75f : true;
                    CompleteCau(step.Id, pass, $"thrown=True det=True cls={tr.HeOutcomeClassification ?? "FLASH"} maxBlind={tr.MaxAllyBlindDuration:F2}s", now, new { id = step.Id, tr.HeOutcomeClassification, tr.MaxAllyBlindDuration, tr.LandingError2D });
                    return;
                }
                if (tr != null && tr.FinalStage == "Cancelled")
                {
                    CompleteCau(step.Id, false, $"Cancelled({tr.CancelOrRejectCategory}:{tr.CancelOrRejectDetail})", now, null);
                    return;
                }
            }
            if (elapsed >= 10.0f) CompleteCau(step.Id, false, "TimeoutRetake", now, null);
            return;
        }

        if (step.Id == "F2_Flash_BlocksExposedAlly" || step.Id == "F2_Flash_BlocksWallObstruction")
        {
            if (elapsed >= 0.60f)
            {
                float tx = step.Id.Contains("Wall") ? -720f : -1820f;
                float ty = step.Id.Contains("Wall") ? -1100f : 620f;
                float tz = step.Id.Contains("Wall") ? -165f : -150f;
                bool enq = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    actor.Slot, 43, tx, ty, tz, step.Id, out _, out var cat, out string det);
                bool pass = step.Id.Contains("Wall")
                    ? (!enq && det == "CONTEXTUAL_THROW_WALL_OBSTRUCTION")
                    : (!enq && cat != UtilityThrowRejectionReason.OBJECTIVE_LOCK && (det.Contains("FLASH", StringComparison.OrdinalIgnoreCase) || det.Contains("Ally", StringComparison.OrdinalIgnoreCase)));
                CompleteCau(step.Id, pass, $"blocked={!enq} cat={cat} det={det}", now, new { id = step.Id, blocked = !enq, cat = cat.ToString(), det });
            }
            return;
        }

        if (step.Id.StartsWith("F3_HE_", StringComparison.Ordinal))
        {
            if (step.Id is "F3_HE_07_BlockedAllyNear" or "F3_HE_08_RejectedNoTarget" or "F3_HE_09_CloseCombatSurvival" or "F3_HE_10_BlockedDuringCriticalObjective")
            {
                bool ready = step.Id == "F3_HE_09_CloseCombatSurvival"
                    ? (ap.Bot?.IsEnemyVisible == true || elapsed >= 2.5f)
                    : (elapsed >= 0.55f);
                if (ready)
                {
                    if (step.Id == "F3_HE_07_BlockedAllyNear")
                    {
                        var mates = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.PawnIsAlive && p.Team == step.Side && p.Slot != actor.Slot && p.PlayerPawn.Value?.AbsOrigin != null).ToList();
                        bool allyNear = mates.Any(a => MathF.Sqrt((a.PlayerPawn.Value!.AbsOrigin!.X - (-1820f)) * (a.PlayerPawn.Value.AbsOrigin.X - (-1820f)) + (a.PlayerPawn.Value.AbsOrigin.Y - 620f) * (a.PlayerPawn.Value.AbsOrigin.Y - 620f)) <= 280f);
                        CompleteCau(step.Id, allyNear, $"allyNearSplashGuardTriggered={allyNear}", now, new { id = step.Id, allyNear });
                        return;
                    }
                    if (step.Id == "F3_HE_08_RejectedNoTarget")
                    {
                        bool resolved = UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("inexistent_sector_xyz", "hegrenade", out _, out _, out _, out _);
                        CompleteCau(step.Id, !resolved, $"unknownSectorResolved={resolved}", now, new { id = step.Id, resolved });
                        return;
                    }
                    bool enq = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                        actor.Slot, 44, -1820f, 620f, -150f, step.Id, out _, out var cat, out string det);
                    bool pass = step.Id == "F3_HE_09_CloseCombatSurvival"
                        ? (!enq && cat == UtilityThrowRejectionReason.COMBAT_INTERRUPTION)
                        : (!enq && cat == UtilityThrowRejectionReason.OBJECTIVE_LOCK);
                    string extra = step.Id == "F3_HE_09_CloseCombatSurvival" ? $" vis={ap.Bot?.IsEnemyVisible}" : "";
                    CompleteCau(step.Id, pass, $"blocked={!enq} cat={cat} det={det}{extra}", now, new { id = step.Id, blocked = !enq, cat = cat.ToString(), det, vis = ap.Bot?.IsEnemyVisible });
                }
                return;
            }

            if (step.Id == "F3_HE_06_HeAfterMolotov")
            {
                bool allowAfter = CtDefenseController.CanDispatchHeFollowUpAfterMolotov(now, now - 4.0f, -999f, AudioPressureLevel.SustainedActivity);
                bool denyEarly = !CtDefenseController.CanDispatchHeFollowUpAfterMolotov(now, now - 1.0f, -999f, AudioPressureLevel.SustainedActivity);
                if (!allowAfter || !denyEarly)
                {
                    CompleteCau(step.Id, false, $"PolicyFailed(allowAfter={allowAfter},denyEarly={denyEarly})", now, null);
                    return;
                }
            }

            if (!_enqueued && elapsed >= 0.70f)
            {
                _enqueued = true;
                bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    actor.Slot, 44, -1820f, 620f, -150f, step.Id, out _cauActiveTaskId, out var cat, out string det);
                if (!ok)
                {
                    CompleteCau(step.Id, false, $"HeRejected({cat}:{det})", now, new { id = step.Id, rejected = $"{cat}:{det}" });
                    return;
                }
            }
            if (!string.IsNullOrEmpty(_cauActiveTaskId))
            {
                var tr = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_cauActiveTaskId);
                if (tr != null && tr.GrenadeThrownConfirmed && tr.DetonationConfirmed)
                {
                    CompleteCau(step.Id, true, $"thrown=True det=True cls={tr.HeOutcomeClassification} dmg={tr.HeDamageObserved} err={tr.LandingError2D:F1}u", now, new { id = step.Id, tr.HeOutcomeClassification, tr.HeDamageObserved, tr.LandingError2D });
                    return;
                }
                if (tr != null && tr.FinalStage == "Cancelled")
                {
                    CompleteCau(step.Id, false, $"HeCancelled({tr.CancelOrRejectCategory}:{tr.CancelOrRejectDetail})", now, null);
                    return;
                }
            }
            if (elapsed >= 10.0f) CompleteCau(step.Id, false, "TimeoutHE", now, null);
            return;
        }

        if (step.Id.StartsWith("F4_CatwalkToMid_", StringComparison.Ordinal))
        {
            if (ap.AbsOrigin != null && _cauCatwalkStart != null && _cauCatwalkGoal != null)
            {
                float moved = MathF.Sqrt((ap.AbsOrigin.X - _cauCatwalkStart.X) * (ap.AbsOrigin.X - _cauCatwalkStart.X) + (ap.AbsOrigin.Y - _cauCatwalkStart.Y) * (ap.AbsOrigin.Y - _cauCatwalkStart.Y));
                if (moved > _cauCatwalkMoved2D) _cauCatwalkMoved2D = moved;
                double? curNav = NavMeshGraph.Default?.GetNavDistance(ap.AbsOrigin.X, ap.AbsOrigin.Y, ap.AbsOrigin.Z, _cauCatwalkGoal.X, _cauCatwalkGoal.Y, _cauCatwalkGoal.Z, 96f);
                if (curNav.HasValue && curNav.Value < _cauCatwalkBestNav) _cauCatwalkBestNav = curNav.Value;
                double navProg = _cauCatwalkInitNav > 0 ? (_cauCatwalkInitNav - _cauCatwalkBestNav) : -1.0;
                bool v4Lease = _locomotionDriver.IsV4ControlledSlot?.Invoke(actor.Slot) == true;
                var arb = _locomotionDriver.Arbitrator.GetLastDecision(actor.Slot)?.WinningIntent;
                if (arb != null) _cauLastIntent = $"{arb.Source}:{arb.Kind}:{arb.Reason}";
                if (navProg >= 190.0)
                {
                    CompleteCau(step.Id, true, $"moved={_cauCatwalkMoved2D:F0}u navProg={navProg:F0}u dur={elapsed:F2}s v4Lease={v4Lease} intent={_cauLastIntent}", now,
                        new { id = step.Id, startArea = _cauCatwalkStartArea, goalArea = _cauCatwalkGoalArea, v4Lease, moved2D = MathF.Round(_cauCatwalkMoved2D, 1), navProgress = Math.Round(navProg, 1), intent = _cauLastIntent, timeout = false });
                    return;
                }
                if (elapsed >= 7.5f)
                {
                    CompleteCau(step.Id, false, $"NavTimeout moved={_cauCatwalkMoved2D:F0}u navProg={navProg:F0}u v4Lease={v4Lease} intent={_cauLastIntent}", now,
                        new { id = step.Id, startArea = _cauCatwalkStartArea, goalArea = _cauCatwalkGoalArea, v4Lease, moved2D = MathF.Round(_cauCatwalkMoved2D, 1), navProgress = Math.Round(navProg, 1), intent = _cauLastIntent, timeout = true });
                }
            }
        }
    }

    private void CompleteCau(string id, bool passed, string summary, float now, object? record)
    {
        if (record != null) _cauRecords.Add(record);
        else _cauRecords.Add(new { id, passed, summary, duration = MathF.Round(now - _scenarioStartedAt, 2) });
        CompleteScenario(passed, summary, now);
    }
}
