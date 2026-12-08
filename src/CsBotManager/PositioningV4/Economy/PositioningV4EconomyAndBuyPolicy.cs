using System;
using System.Collections.Generic;
using System.Linq;
using CsBotManager.PositioningV4.FiveVFive;
using CsBotManager.PositioningV4.GlobalRound;

namespace CsBotManager.PositioningV4.Economy;

/// <summary>
/// Modelo Economico e Buy Policy deterministica por papel (10 papeis TR/CT).
/// Invariantes: zero saldo negativo, respeito a janela de compra, preservacao de inventario/kits/C4.
/// </summary>
public sealed class PositioningV4EconomyAndBuyPolicy
{
    public const int CostKevlar = 650;
    public const int CostHelmetUpgrade = 350;
    public const int CostKevlarHelmet = 1000;
    public const int CostDefuseKit = 400;
    public const int CostSmoke = 300;
    public const int CostFlash = 200;
    public const int CostHe = 300;
    public const int CostMolotovTr = 400;
    public const int CostIncendiaryCt = 500;
    public const int CostRifleTr = 2700;
    public const int CostRifleCt = 2900;
    public const int CostSmg = 1250;
    public const int CostUpgradedPistol = 500;

    public static EconomyClass ClassifyTeamEconomy(
        int roundNumber,
        IReadOnlyList<PlayerEconomyState> teamPlayers,
        int consecutiveLosses,
        bool opponentExpectedEco,
        bool priorSaveCarryover)
    {
        if (roundNumber == 1 || roundNumber == 13) return EconomyClass.PISTOL;
        if (teamPlayers.Count == 0) return EconomyClass.ECO;

        double avgMoney = teamPlayers.Average(p => p.Money);
        int rifleOwners = teamPlayers.Count(p => !string.IsNullOrWhiteSpace(p.PrimaryWeapon) && p.PrimaryWeapon != "NONE");

        if (priorSaveCarryover && rifleOwners >= 2 && avgMoney >= 2600) return EconomyClass.SAVE_CARRYOVER;
        if (opponentExpectedEco && avgMoney >= 3200) return EconomyClass.ANTI_ECO;
        if (avgMoney >= 4100 || (rifleOwners >= 3 && avgMoney >= 2800)) return EconomyClass.FULL_BUY;
        if (avgMoney >= 2800 || (consecutiveLosses >= 2 && avgMoney >= 2400)) return EconomyClass.FORCE_BUY;
        if (avgMoney >= 1900) return EconomyClass.HALF_BUY;
        return EconomyClass.ECO;
    }

    public static IReadOnlyList<BuyActionResult> ExecuteTeamBuyPolicy(
        EconomyClass econClass,
        IReadOnlyList<PlayerEconomyState> players,
        bool buyWindowOpen,
        int targetCtKits = 2)
    {
        var results = new List<BuyActionResult>(players.Count);
        int existingKits = players.Count(p => p.Team == FiveVFiveTeamSide.CT && p.HasDefuseKit);
        int kitsNeeded = Math.Max(0, targetCtKits - existingKits);

        foreach (var p in players.OrderBy(x => RoleBuyPriority(x.Role)).ThenBy(x => x.Slot))
        {
            if (!buyWindowOpen)
            {
                results.Add(new BuyActionResult(p.Slot, p.Role, econClass, p.Money, 0, p.Money, Array.Empty<string>(), p, false, "BUY_WINDOW_CLOSED"));
                continue;
            }

            int money = Math.Max(0, p.Money);
            int startMoney = money;
            var purchased = new List<string>();
            string primary = string.IsNullOrWhiteSpace(p.PrimaryWeapon) ? "NONE" : p.PrimaryWeapon;
            string pistol = string.IsNullOrWhiteSpace(p.PistolWeapon) ? (p.Team == FiveVFiveTeamSide.TR ? "weapon_glock" : "weapon_usp_silencer") : p.PistolWeapon;
            bool armor = p.HasArmor;
            bool helmet = p.HasHelmet;
            bool kit = p.HasDefuseKit;
            int smoke = p.SmokeCount;
            int flash = p.FlashCount;
            int he = p.HeCount;
            int molly = p.MolotovCount;

            bool TrySpend(int cost, string item)
            {
                if (cost <= 0 || money < cost) return false;
                money -= cost;
                purchased.Add(item);
                return true;
            }

            bool hasPrimary = primary != "NONE";
            if (econClass == EconomyClass.PISTOL)
            {
                if (p.Team == FiveVFiveTeamSide.CT && kitsNeeded > 0 && !kit && TrySpend(CostDefuseKit, "defuse_kit")) { kit = true; kitsNeeded--; }
                if (!armor && TrySpend(CostKevlar, "kevlar")) armor = true;
                if (smoke == 0 && TrySpend(CostSmoke, "smoke")) smoke++;
                if (flash == 0 && TrySpend(CostFlash, "flash")) flash++;
            }
            else if (econClass is EconomyClass.FULL_BUY or EconomyClass.ANTI_ECO or EconomyClass.SAVE_CARRYOVER)
            {
                int rifleCost = p.Team == FiveVFiveTeamSide.TR ? CostRifleTr : CostRifleCt;
                string rifleName = p.Team == FiveVFiveTeamSide.TR ? "weapon_ak47" : "weapon_m4a1_silencer";
                if (!hasPrimary)
                {
                    if (TrySpend(rifleCost, rifleName)) { primary = rifleName; hasPrimary = true; }
                    else if (TrySpend(CostSmg, "weapon_smg")) { primary = "weapon_smg"; hasPrimary = true; }
                }

                if (!armor && !helmet && TrySpend(CostKevlarHelmet, "kevlar_helmet")) { armor = true; helmet = true; }
                else if (!armor && TrySpend(CostKevlar, "kevlar")) { armor = true; }
                else if (armor && !helmet && TrySpend(CostHelmetUpgrade, "helmet")) { helmet = true; }

                if (p.Team == FiveVFiveTeamSide.CT && !kit && kitsNeeded > 0 && TrySpend(CostDefuseKit, "defuse_kit")) { kit = true; kitsNeeded--; }

                int TotalNades() => smoke + flash + he + molly;
                if (smoke < 1 && TotalNades() < 4 && TrySpend(CostSmoke, "smoke")) smoke++;
                if (flash < 1 && TotalNades() < 4 && TrySpend(CostFlash, "flash")) flash++;
                int mollyCost = p.Team == FiveVFiveTeamSide.TR ? CostMolotovTr : CostIncendiaryCt;
                if (molly < 1 && TotalNades() < 4 && TrySpend(mollyCost, p.Team == FiveVFiveTeamSide.TR ? "molotov" : "incendiary")) molly++;
                if (he < 1 && TotalNades() < 4 && TrySpend(CostHe, "hegrenade")) he++;
                if (flash < 2 && TotalNades() < 4 && TrySpend(CostFlash, "flash")) flash++;
            }
            else if (econClass == EconomyClass.FORCE_BUY)
            {
                if (!hasPrimary && TrySpend(CostSmg, "weapon_smg")) { primary = "weapon_smg"; hasPrimary = true; }
                if (!armor && TrySpend(CostKevlar, "kevlar")) armor = true;
                if (p.Team == FiveVFiveTeamSide.CT && !kit && kitsNeeded > 0 && TrySpend(CostDefuseKit, "defuse_kit")) { kit = true; kitsNeeded--; }
                if (smoke < 1 && TrySpend(CostSmoke, "smoke")) smoke++;
                if (flash < 1 && TrySpend(CostFlash, "flash")) flash++;
            }
            else if (econClass == EconomyClass.HALF_BUY)
            {
                if (money - CostUpgradedPistol >= 1900 && pistol is "weapon_glock" or "weapon_usp_silencer" && TrySpend(CostUpgradedPistol, "weapon_p250"))
                    pistol = "weapon_p250";
                if (!armor && money - CostKevlar >= 1900 && TrySpend(CostKevlar, "kevlar")) armor = true;
                if (smoke < 1 && money - CostSmoke >= 1900 && TrySpend(CostSmoke, "smoke")) smoke++;
            }
            else
            {
                if (p.Team == FiveVFiveTeamSide.CT && !kit && kitsNeeded > 0 && money - CostDefuseKit >= 2000 && TrySpend(CostDefuseKit, "defuse_kit")) { kit = true; kitsNeeded--; }
            }

            var finalInv = p with
            {
                Money = money, PrimaryWeapon = primary, PistolWeapon = pistol,
                HasArmor = armor, HasHelmet = helmet, HasDefuseKit = kit,
                SmokeCount = smoke, FlashCount = flash, HeCount = he, MolotovCount = molly,
            };

            results.Add(new BuyActionResult(
                p.Slot, p.Role, econClass, startMoney, startMoney - money, money, purchased, finalInv, true,
                purchased.Count > 0 ? "BUY_EXECUTED" : "BUY_PRESERVED_OR_SAVED"));
        }

        return results;
    }

    private static int RoleBuyPriority(string role) => role switch
    {
        "TR_ENTRY_1" or "CT_B_1" or "CT_A_1" => 0,
        "TR_BOMB_CARRIER" or "CT_MID" => 1,
        "TR_ENTRY_2" or "CT_B_2" => 2,
        "TR_SUPPORT" or "CT_A_2" => 3,
        _ => 4,
    };
}
