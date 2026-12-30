using System.IO;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Serialization;

namespace CsBotManager;

public enum PostBuyTacticalReadiness
{
    NOT_APPLICABLE = 0,
    NON_FULL_BUY = 1,
    FULL_BUY_TACTICALLY_EQUIPPED = 2,
    FULL_BUY_WEAPONS = 3,
    UTILITY_SHORTAGE = 4,
    KIT_SHORTAGE = 5
}

/// <summary>
/// T8: Contexto canônico de formato de partida (MR12, MR15, Overtime MR3, etc.),
/// eliminando constantes fixas (roundNumber == 12/24, roundNumber != 2/14).
/// </summary>
public sealed record MatchFormatContext(
    int RoundNumber,
    int RoundsPerHalf,
    int OvertimeRoundsPerHalf,
    int RoundInHalf,
    bool IsOvertime,
    bool IsPistolRound,
    bool IsLastRoundOfHalf,
    bool IsPostPistol)
{
    public static MatchFormatContext Resolve(
        int roundNumber,
        int roundsPerHalf = 12,
        int overtimeRoundsPerHalf = 3,
        bool? isOvertimeOverride = null)
    {
        int safeHalf = Math.Max(1, roundsPerHalf);
        int safeOtHalf = Math.Max(1, overtimeRoundsPerHalf);
        if (roundNumber <= 0)
        {
            return new MatchFormatContext(roundNumber, safeHalf, safeOtHalf, 0, false, false, false, false);
        }

        int regulationRounds = safeHalf * 2;
        bool isOvertime = isOvertimeOverride ?? (roundNumber > regulationRounds);
        if (isOvertime)
        {
            int otRound = roundNumber > regulationRounds ? (roundNumber - regulationRounds) : roundNumber;
            int otRoundInHalf = ((Math.Max(1, otRound) - 1) % safeOtHalf) + 1;
            bool otLastRound = otRoundInHalf == safeOtHalf;
            return new MatchFormatContext(
                RoundNumber: roundNumber,
                RoundsPerHalf: safeHalf,
                OvertimeRoundsPerHalf: safeOtHalf,
                RoundInHalf: otRoundInHalf,
                IsOvertime: true,
                IsPistolRound: false,
                IsLastRoundOfHalf: otLastRound,
                IsPostPistol: false);
        }

        int roundInHalf = ((roundNumber - 1) % safeHalf) + 1;
        bool isPistol = roundInHalf == 1;
        bool isLastRound = roundInHalf == safeHalf;
        bool isPostPistol = safeHalf >= 2 && roundInHalf == 2;
        return new MatchFormatContext(
            RoundNumber: roundNumber,
            RoundsPerHalf: safeHalf,
            OvertimeRoundsPerHalf: safeOtHalf,
            RoundInHalf: roundInHalf,
            IsOvertime: false,
            IsPistolRound: isPistol,
            IsLastRoundOfHalf: isLastRound,
            IsPostPistol: isPostPistol);
    }
}

/// <summary>
/// T5: Fatos estritamente públicos observados ao final de um round para estimativa legítima da economia adversária.
/// </summary>
public sealed record PublicRoundEconomyObservation(
    int RoundNumber,
    CsTeam Winner,
    bool BombPlanted,
    int CtSurvivorsCount,
    int TrSurvivorsCount,
    IReadOnlyList<string>? ObservedCtWeapons = null,
    IReadOnlyList<string>? ObservedTrWeapons = null,
    int RoundsPerHalf = 12,
    int OvertimeRoundsPerHalf = 3,
    bool IsOvertime = false,
    int TeamSize = 5);

/// <summary>
/// T5: Estimativa pública de economia inimiga usada exclusivamente pelo motor de decisão tática.
/// Nunca contém Account real, inventário oculto, equipamento não observado ou LossBonus privado.
/// </summary>
public sealed record EstimatedEnemyEconomy(
    CsTeam EnemyTeam,
    int RoundNumber,
    bool IsPistolRound,
    bool IsOvertime,
    int EstimatedAverageCash,
    int EstimatedLossStreak,
    int EstimatedLossBonus,
    int KnownSurvivorsFromPreviousRound,
    int ObservedRifleOrAwpCount,
    bool ObservedAwp,
    BuyState EstimatedBuyState,
    bool IsLikelyEco,
    bool IsLikelyForceBuy,
    bool IsLikelyFullBuy,
    string EstimationBasis);

/// <summary>
/// T5: Registro separado da economia real do adversário, destinado EXCLUSIVAMENTE à auditoria offline.
/// </summary>
public sealed record ActualEnemyEconomyForAudit(
    CsTeam EnemyTeam,
    int RoundNumber,
    int ActualAverageCashBeforeBuy,
    int ActualLossBonus,
    BuyState ActualBuyState,
    int EstimatedAverageCash,
    BuyState EstimatedBuyState,
    int CashEstimationAbsError,
    bool BuyStateMatched,
    string EstimationBasis);

/// <summary>
/// T5: Estimador determinístico e puramente público da economia adversária.
/// Utiliza apenas placar, resultados de rounds, sequência pública de derrotas/vitórias,
/// plant em round perdido, sobreviventes conhecidos e armas legitimamente observadas.
/// </summary>
public sealed class PublicEnemyEconomyEstimator
{
    private readonly object _gate = new();
    private readonly List<PublicRoundEconomyObservation> _publicRounds = new();
    private readonly Dictionary<CsTeam, Dictionary<int, string>> _observedWeaponsCurrentRound = new()
    {
        [CsTeam.CounterTerrorist] = new(),
        [CsTeam.Terrorist] = new()
    };
    private readonly Dictionary<CsTeam, List<string>> _observedWeaponsPreviousRound = new()
    {
        [CsTeam.CounterTerrorist] = new(),
        [CsTeam.Terrorist] = new()
    };

    public void ResetMatch()
    {
        lock (_gate)
        {
            _publicRounds.Clear();
            _observedWeaponsCurrentRound[CsTeam.CounterTerrorist].Clear();
            _observedWeaponsCurrentRound[CsTeam.Terrorist].Clear();
            _observedWeaponsPreviousRound[CsTeam.CounterTerrorist].Clear();
            _observedWeaponsPreviousRound[CsTeam.Terrorist].Clear();
        }
    }

    public void RecordObservedWeapon(CsTeam team, int playerSlot, string? weaponName)
    {
        if (team != CsTeam.CounterTerrorist && team != CsTeam.Terrorist) return;
        if (string.IsNullOrWhiteSpace(weaponName)) return;
        string norm = NormalizeWeaponName(weaponName);
        if (string.IsNullOrEmpty(norm) || IsIgnoredNonWeapon(norm)) return;

        lock (_gate)
        {
            var dict = _observedWeaponsCurrentRound[team];
            if (!dict.TryGetValue(playerSlot, out var existing) || GetWeaponTierRank(norm) >= GetWeaponTierRank(existing))
            {
                dict[playerSlot] = norm;
            }
        }
    }

    public void RecordPublicRoundEnd(PublicRoundEconomyObservation observation)
    {
        lock (_gate)
        {
            var ctObserved = observation.ObservedCtWeapons != null && observation.ObservedCtWeapons.Count > 0
                ? observation.ObservedCtWeapons.Select(NormalizeWeaponName).Where(w => !string.IsNullOrEmpty(w)).ToList()
                : _observedWeaponsCurrentRound[CsTeam.CounterTerrorist].Values.ToList();
            var trObserved = observation.ObservedTrWeapons != null && observation.ObservedTrWeapons.Count > 0
                ? observation.ObservedTrWeapons.Select(NormalizeWeaponName).Where(w => !string.IsNullOrEmpty(w)).ToList()
                : _observedWeaponsCurrentRound[CsTeam.Terrorist].Values.ToList();

            var enriched = observation with
            {
                ObservedCtWeapons = ctObserved,
                ObservedTrWeapons = trObserved
            };

            // Substitui se o mesmo round foi reiniciado/regravado
            int idx = _publicRounds.FindIndex(r => r.RoundNumber == enriched.RoundNumber && r.IsOvertime == enriched.IsOvertime);
            if (idx >= 0) _publicRounds[idx] = enriched;
            else _publicRounds.Add(enriched);
            if (_publicRounds.Count > 48) _publicRounds.RemoveAt(0);

            _observedWeaponsPreviousRound[CsTeam.CounterTerrorist] = ctObserved;
            _observedWeaponsPreviousRound[CsTeam.Terrorist] = trObserved;
            _observedWeaponsCurrentRound[CsTeam.CounterTerrorist].Clear();
            _observedWeaponsCurrentRound[CsTeam.Terrorist].Clear();
        }
    }

    public EstimatedEnemyEconomy EstimateForRound(
        CsTeam enemyTeam,
        int roundNumber,
        int roundsPerHalf = 12,
        int overtimeRoundsPerHalf = 3,
        bool? isOvertime = null)
    {
        List<PublicRoundEconomyObservation> snapshot;
        lock (_gate)
        {
            snapshot = _publicRounds.ToList();
        }
        return EstimateFromPublicObservations(enemyTeam, roundNumber, snapshot, roundsPerHalf, overtimeRoundsPerHalf, isOvertime);
    }

    public static EstimatedEnemyEconomy EstimateFromPublicHistory(
        CsTeam enemyTeam,
        int roundNumber,
        IReadOnlyList<RoundHistoryItem>? publicHistory,
        IReadOnlyList<string>? observedWeaponsPreviousRound = null,
        int? knownEnemySurvivorsPreviousRound = null,
        int roundsPerHalf = 12,
        int overtimeRoundsPerHalf = 3,
        bool? isOvertime = null)
    {
        var observations = new List<PublicRoundEconomyObservation>();
        if (publicHistory != null && publicHistory.Count > 0)
        {
            for (int i = 0; i < publicHistory.Count; i++)
            {
                var h = publicHistory[i];
                bool isLast = i == publicHistory.Count - 1;
                bool planted = !string.IsNullOrWhiteSpace(h.PlantedSite) &&
                               !string.Equals(h.PlantedSite, "None", StringComparison.OrdinalIgnoreCase);
                int ctSurv = h.Winner == CsTeam.CounterTerrorist ? Math.Clamp(h.SurvivingWinnersCount, 0, 5) : 0;
                int trSurv = h.Winner == CsTeam.Terrorist ? Math.Clamp(h.SurvivingWinnersCount, 0, 5) : 0;
                if (isLast && knownEnemySurvivorsPreviousRound.HasValue)
                {
                    if (enemyTeam == CsTeam.CounterTerrorist) ctSurv = Math.Clamp(knownEnemySurvivorsPreviousRound.Value, 0, 5);
                    else trSurv = Math.Clamp(knownEnemySurvivorsPreviousRound.Value, 0, 5);
                }

                observations.Add(new PublicRoundEconomyObservation(
                    RoundNumber: h.RoundNumber > 0 ? h.RoundNumber : (i + 1),
                    Winner: h.Winner,
                    BombPlanted: planted,
                    CtSurvivorsCount: ctSurv,
                    TrSurvivorsCount: trSurv,
                    ObservedCtWeapons: isLast && enemyTeam == CsTeam.CounterTerrorist ? observedWeaponsPreviousRound : null,
                    ObservedTrWeapons: isLast && enemyTeam == CsTeam.Terrorist ? observedWeaponsPreviousRound : null,
                    RoundsPerHalf: roundsPerHalf,
                    OvertimeRoundsPerHalf: overtimeRoundsPerHalf,
                    IsOvertime: isOvertime ?? (h.RoundNumber > roundsPerHalf * 2)));
            }
        }

        return EstimateFromPublicObservations(enemyTeam, roundNumber, observations, roundsPerHalf, overtimeRoundsPerHalf, isOvertime);
    }

    public static EstimatedEnemyEconomy EstimateFromPublicObservations(
        CsTeam enemyTeam,
        int roundNumber,
        IReadOnlyList<PublicRoundEconomyObservation>? observations,
        int roundsPerHalf = 12,
        int overtimeRoundsPerHalf = 3,
        bool? isOvertime = null)
    {
        int effectiveRound = Math.Max(1, roundNumber);
        var fmt = MatchFormatContext.Resolve(effectiveRound, roundsPerHalf, overtimeRoundsPerHalf, isOvertime);

        if (fmt.IsPistolRound)
        {
            return new EstimatedEnemyEconomy(
                EnemyTeam: enemyTeam,
                RoundNumber: effectiveRound,
                IsPistolRound: true,
                IsOvertime: false,
                EstimatedAverageCash: 800,
                EstimatedLossStreak: 1,
                EstimatedLossBonus: 1400,
                KnownSurvivorsFromPreviousRound: 0,
                ObservedRifleOrAwpCount: 0,
                ObservedAwp: false,
                EstimatedBuyState: BuyState.PISTOL_ROUND,
                IsLikelyEco: false,
                IsLikelyForceBuy: false,
                IsLikelyFullBuy: false,
                EstimationBasis: "PistolRound");
        }

        if (fmt.IsOvertime && fmt.RoundInHalf == 1)
        {
            return new EstimatedEnemyEconomy(
                EnemyTeam: enemyTeam,
                RoundNumber: effectiveRound,
                IsPistolRound: false,
                IsOvertime: true,
                EstimatedAverageCash: 10000,
                EstimatedLossStreak: 0,
                EstimatedLossBonus: 1400,
                KnownSurvivorsFromPreviousRound: 0,
                ObservedRifleOrAwpCount: 0,
                ObservedAwp: false,
                EstimatedBuyState: BuyState.FULL_BUY,
                IsLikelyEco: false,
                IsLikelyForceBuy: false,
                IsLikelyFullBuy: true,
                EstimationBasis: "OvertimeHalfStart");
        }

        // Seleciona apenas rounds públicos pertencentes à metade atual (respeitando reset de halftime/overtime)
        int halfStartRound = fmt.IsOvertime
            ? (fmt.RoundsPerHalf * 2) + ((Math.Max(1, effectiveRound - fmt.RoundsPerHalf * 2) - 1) / fmt.OvertimeRoundsPerHalf) * fmt.OvertimeRoundsPerHalf + 1
            : ((effectiveRound - 1) / fmt.RoundsPerHalf) * fmt.RoundsPerHalf + 1;

        var relevant = (observations ?? Array.Empty<PublicRoundEconomyObservation>())
            .Where(o => o.RoundNumber >= halfStartRound && o.RoundNumber < effectiveRound)
            .OrderBy(o => o.RoundNumber)
            .ToList();

        // Sem histórico público prévio disponível: estimativa neutra conservadora (nunca assume eco gratuito)
        if (relevant.Count == 0)
        {
            int fallbackCash = fmt.IsOvertime ? 10000 : 3400;
            BuyState fallbackBuy = fmt.IsOvertime ? BuyState.FULL_BUY : BuyState.HALF_BUY;
            return new EstimatedEnemyEconomy(
                EnemyTeam: enemyTeam,
                RoundNumber: effectiveRound,
                IsPistolRound: false,
                IsOvertime: fmt.IsOvertime,
                EstimatedAverageCash: fallbackCash,
                EstimatedLossStreak: 1,
                EstimatedLossBonus: 1400,
                KnownSurvivorsFromPreviousRound: 0,
                ObservedRifleOrAwpCount: 0,
                ObservedAwp: false,
                EstimatedBuyState: fallbackBuy,
                IsLikelyEco: false,
                IsLikelyForceBuy: false,
                IsLikelyFullBuy: fmt.IsOvertime,
                EstimationBasis: "NoPublicHistoryNeutral");
        }

        // Simulação puramente pública desde o início da metade atual
        int estAvgCash = fmt.IsOvertime ? 10000 : 800;
        // CS2 inicia a metade em loss counter = 1 (perder o pistol dá $1900; vencer reduz para 0 -> próxima derrota dá $1400)
        int lossCounter = fmt.IsOvertime ? 1 : 1;
        int prevSurvivors = 0;
        int prevSavedPrimaries = 0;
        int prevObservedRifles = 0;
        bool prevObservedAwp = false;
        int prevObservedSmgs = 0;
        bool lastWasPistol = false;
        bool lastWasLossWithPlant = false;
        bool lastWasLossNoPlant = false;
        bool lastWasWin = false;

        foreach (var obs in relevant)
        {
            var obsFmt = MatchFormatContext.Resolve(obs.RoundNumber, fmt.RoundsPerHalf, fmt.OvertimeRoundsPerHalf, obs.IsOvertime);
            int teamSize = Math.Max(1, obs.TeamSize);
            int survivors = Math.Clamp(enemyTeam == CsTeam.CounterTerrorist ? obs.CtSurvivorsCount : obs.TrSurvivorsCount, 0, teamSize);
            var obsWeapons = (enemyTeam == CsTeam.CounterTerrorist ? obs.ObservedCtWeapons : obs.ObservedTrWeapons)
                             ?? Array.Empty<string>();

            int obsRifles = obsWeapons.Count(IsRifleOrAwpName);
            bool obsAwp = obsWeapons.Any(w => w.Contains("awp", StringComparison.OrdinalIgnoreCase));
            int obsSmgs = obsWeapons.Count(IsSmgOrShotgunName);

            // Estima o gasto público no round que acabou de acontecer
            int estimatedSpend;
            BuyState? inferredIntent = null;
            if (obsFmt.IsPistolRound)
            {
                estimatedSpend = Math.Min(estAvgCash, 650);
            }
            else if (obsRifles >= 2 || obsAwp)
            {
                // Observamos armas pesadas reais -> desconta apenas rifles efetivamente carregados do round anterior
                int prevCarriedRifles = Math.Min(prevSurvivors, prevObservedRifles);
                int rifleSpend = (enemyTeam == CsTeam.CounterTerrorist ? 4300 : 3900) + (obsAwp ? 350 : 0);
                estimatedSpend = Math.Min(estAvgCash, Math.Max(1200, rifleSpend - (prevCarriedRifles * 500)));
            }
            else if (obsSmgs >= 2)
            {
                estimatedSpend = Math.Min(estAvgCash, 2300);
            }
            else if (obsFmt.IsPostPistol && lastWasWin)
            {
                // Time vencedor do pistol compra anti-eco (SMGs/rifles + capacete + utilitária), não apenas salva pistola
                estimatedSpend = Math.Min(estAvgCash, enemyTeam == CsTeam.CounterTerrorist ? 2800 : 2600);
            }
            else
            {
                int currentLossBonus = ComputeLossBonusFromCounter(lossCounter);
                inferredIntent = EconomyManager.DeterminePreBuyIntent(
                    enemyTeam, obs.RoundNumber, estAvgCash, currentLossBonus, prevSavedPrimaries,
                    preBuyEquipmentValue: prevSavedPrimaries * 3200,
                    roundsPerHalf: fmt.RoundsPerHalf,
                    overtimeRoundsPerHalf: fmt.OvertimeRoundsPerHalf,
                    isOvertime: obsFmt.IsOvertime);

                estimatedSpend = inferredIntent.Value switch
                {
                    BuyState.FULL_BUY => Math.Min(estAvgCash, Math.Max(1000, (enemyTeam == CsTeam.CounterTerrorist ? 4350 : 3950) - prevSavedPrimaries * 550)),
                    BuyState.SAVE_WITH_WEAPONS => Math.Min(estAvgCash, 900),
                    BuyState.FORCE_BUY => Math.Min(estAvgCash, Math.Max(0, estAvgCash - 200)),
                    BuyState.HALF_BUY => Math.Min(estAvgCash, Math.Max(0, estAvgCash - 1800)),
                    BuyState.LIGHT_BUY => Math.Min(estAvgCash, 700),
                    BuyState.FULL_ECO => Math.Min(estAvgCash, 250),
                    _ => Math.Min(estAvgCash, 650)
                };
            }

            int cashAfterSpend = Math.Max(0, estAvgCash - estimatedSpend);

            // Recompensa pública pelo resultado do round
            bool enemyWon = obs.Winner == enemyTeam;
            if (enemyWon)
            {
                int winReward = obs.BombPlanted ? 3500 : 3250;
                int oppSurvivors = Math.Clamp(enemyTeam == CsTeam.CounterTerrorist ? obs.TrSurvivorsCount : obs.CtSurvivorsCount, 0, teamSize);
                int approxKillBonusPerPlayer = ((teamSize - oppSurvivors) * 300) / teamSize;
                estAvgCash = Math.Min(16000, cashAfterSpend + winReward + approxKillBonusPerPlayer);
                lossCounter = Math.Max(0, lossCounter - 1);
                lastWasWin = true;
                lastWasLossWithPlant = false;
                lastWasLossNoPlant = false;
            }
            else
            {
                // Perdeu: paga o loss counter atual (0->$1400, 1->$1900, 2->$2400, 3->$2900, 4->$3400) e então incrementa
                int rewardLossBonus = ComputeLossBonusFromCounter(lossCounter);
                lossCounter = Math.Min(4, lossCounter + 1);
                int plantBonus = (enemyTeam == CsTeam.Terrorist && obs.BombPlanted) ? 800 : 0;
                int oppSurvivors = Math.Clamp(enemyTeam == CsTeam.CounterTerrorist ? obs.TrSurvivorsCount : obs.CtSurvivorsCount, 0, teamSize);
                int approxKillBonusPerPlayer = ((teamSize - oppSurvivors) * 300) / teamSize;
                estAvgCash = Math.Min(16000, cashAfterSpend + rewardLossBonus + plantBonus + approxKillBonusPerPlayer);
                lastWasWin = false;
                lastWasLossWithPlant = (enemyTeam == CsTeam.Terrorist && obs.BombPlanted);
                lastWasLossNoPlant = !lastWasLossWithPlant;
            }

            lastWasPistol = obsFmt.IsPistolRound;
            prevSurvivors = survivors;
            if (obsFmt.IsPistolRound)
            {
                prevSavedPrimaries = 0;
            }
            else if (obsRifles > 0 || obsAwp)
            {
                prevSavedPrimaries = Math.Min(survivors, Math.Max(obsRifles, 2));
            }
            else if (obsSmgs >= 2 || (obsFmt.IsPostPistol && enemyWon))
            {
                prevSavedPrimaries = Math.Min(survivors, 2);
            }
            else if (inferredIntent is BuyState.FULL_BUY or BuyState.SAVE_WITH_WEAPONS)
            {
                prevSavedPrimaries = survivors;
            }
            else
            {
                prevSavedPrimaries = Math.Min(survivors, prevSavedPrimaries);
            }
            prevObservedRifles = obsRifles;
            prevObservedAwp = obsAwp;
            prevObservedSmgs = obsSmgs;
        }

        int estimatedLossBonusNext = ComputeLossBonusFromCounter(lossCounter);
        int estimatedSavedPrimaries = lastWasPistol ? 0 : prevSavedPrimaries;
        if (!lastWasPistol && prevSurvivors > 0 && prevObservedRifles > 0)
        {
            estimatedSavedPrimaries = Math.Max(estimatedSavedPrimaries, Math.Min(5, prevObservedRifles));
        }

        // Classificação pública da intenção provável de compra do adversário
        BuyState estimatedBuy = EconomyManager.DeterminePreBuyIntent(
            enemyTeam,
            effectiveRound,
            estAvgCash,
            estimatedLossBonusNext,
            savedPrimaryCount: estimatedSavedPrimaries,
            preBuyEquipmentValue: estimatedSavedPrimaries * 3200,
            roundsPerHalf: fmt.RoundsPerHalf,
            overtimeRoundsPerHalf: fmt.OvertimeRoundsPerHalf,
            isOvertime: fmt.IsOvertime);

        // Ajuste explícito quando armas pesadas foram legitimamente observadas com sobreviventes suficientes
        if (prevSurvivors >= 2 && (prevObservedRifles >= 2 || prevObservedAwp) &&
            estimatedBuy is BuyState.FULL_ECO or BuyState.LIGHT_BUY)
        {
            estimatedBuy = prevSurvivors >= 3 ? BuyState.SAVE_WITH_WEAPONS : BuyState.FORCE_BUY;
        }

        // Derrota sem plant no pistol (R2) com caixa <= 2150 tende a eco ou force dependendo de loss/lado
        bool isLikelyEco = estimatedBuy is BuyState.FULL_ECO or BuyState.LIGHT_BUY;
        bool isLikelyForce = estimatedBuy == BuyState.FORCE_BUY;
        bool isLikelyFull = estimatedBuy is BuyState.FULL_BUY or BuyState.SAVE_WITH_WEAPONS;

        var basisParts = new List<string>();
        if (fmt.IsOvertime) basisParts.Add($"OT_R{fmt.RoundInHalf}");
        if (fmt.IsLastRoundOfHalf) basisParts.Add("LastRoundHalf");
        if (lastWasWin) basisParts.Add($"Win(surv={prevSurvivors})");
        else if (lastWasLossWithPlant) basisParts.Add($"LossWithPlant(streak={lossCounter})");
        else if (lastWasLossNoPlant) basisParts.Add($"LossNoPlant(streak={lossCounter})");
        if (prevObservedRifles > 0 || prevObservedAwp) basisParts.Add($"ObsHeavy(rifles={prevObservedRifles},awp={prevObservedAwp})");
        else if (prevObservedSmgs > 0) basisParts.Add($"ObsSmg({prevObservedSmgs})");
        string basis = basisParts.Count > 0 ? string.Join("+", basisParts) : "PublicHistory";

        return new EstimatedEnemyEconomy(
            EnemyTeam: enemyTeam,
            RoundNumber: effectiveRound,
            IsPistolRound: false,
            IsOvertime: fmt.IsOvertime,
            EstimatedAverageCash: estAvgCash,
            EstimatedLossStreak: lossCounter,
            EstimatedLossBonus: estimatedLossBonusNext,
            KnownSurvivorsFromPreviousRound: prevSurvivors,
            ObservedRifleOrAwpCount: prevObservedRifles,
            ObservedAwp: prevObservedAwp,
            EstimatedBuyState: estimatedBuy,
            IsLikelyEco: isLikelyEco,
            IsLikelyForceBuy: isLikelyForce,
            IsLikelyFullBuy: isLikelyFull,
            EstimationBasis: basis);
    }

    private static int ComputeLossBonusFromCounter(int counter)
    {
        // counter 0 -> $1400, counter 1 -> $1900, counter 2 -> $2400, counter 3 -> $2900, counter >= 4 -> $3400
        return Math.Clamp(1400 + Math.Clamp(counter, 0, 4) * 500, 1400, 3400);
    }

    private static string NormalizeWeaponName(string raw)
    {
        string w = raw.Trim().ToLowerInvariant();
        if (w.StartsWith("weapon_", StringComparison.Ordinal)) w = w["weapon_".Length..];
        return w;
    }

    private static bool IsIgnoredNonWeapon(string norm)
    {
        return norm is "knife" or "knife_t" or "c4" or "planted_c4" or "world" or "worldspawn"
            or "smokegrenade" or "flashbang" or "hegrenade" or "molotov" or "incgrenade" or "decoy" or "inferno";
    }

    private static bool IsRifleOrAwpName(string norm)
    {
        return norm.Contains("ak47") || norm.Contains("m4a1") || norm.Contains("m4a4") ||
               norm.Contains("awp") || norm.Contains("aug") || norm.Contains("sg55") ||
               norm.Contains("famas") || norm.Contains("galil") || norm.Contains("ssg08") ||
               norm.Contains("scar20") || norm.Contains("g3sg1");
    }

    private static bool IsSmgOrShotgunName(string norm)
    {
        return norm.Contains("mp9") || norm.Contains("mac10") || norm.Contains("mp7") ||
               norm.Contains("mp5") || norm.Contains("ump") || norm.Contains("p90") ||
               norm.Contains("bizon") || norm.Contains("xm1014") || norm.Contains("nova") ||
               norm.Contains("mag7") || norm.Contains("sawedoff");
    }

    private static int GetWeaponTierRank(string norm)
    {
        if (norm.Contains("awp")) return 4;
        if (IsRifleOrAwpName(norm)) return 3;
        if (IsSmgOrShotgunName(norm)) return 2;
        return 1;
    }
}

public class TeamEconomySnapshot
{
    public CsTeam TeamSide { get; set; } = CsTeam.None;
    public int RoundNumberInHalf { get; set; } = 1;
    public int RoundsPerHalf { get; set; } = 12;
    public int OvertimeRoundsPerHalf { get; set; } = 3;
    public bool IsOvertime { get; set; } = false;
    public bool IsLastRoundOfHalf { get; set; } = false;
    public bool IsPostPistol { get; set; } = false;
    public bool PistolRound { get; set; } = false;
    public int LossBonus { get; set; } = 1400;

    // Pre-buy metrics
    public int CashBeforeBuy { get; set; } = 0;
    public int AverageCashBeforeBuy { get; set; } = 0;
    public int EquipmentValueBeforeBuy { get; set; } = 0;
    public int SavedWeaponCount { get; set; } = 0;
    public BuyState PurchaseIntent { get; set; } = BuyState.FULL_BUY;

    // Post-buy metrics
    public int CashAfterBuy { get; set; } = 0;
    public int AverageCashAfterBuy { get; set; } = 0;
    public int SpentDuringFreezeTime { get; set; } = 0;
    public int EquipmentValueAfterBuy { get; set; } = 0;
    public int PrimaryWeaponCount { get; set; } = 0;
    public int RifleCount { get; set; } = 0;
    public int SmgCount { get; set; } = 0;
    public int ShotgunCount { get; set; } = 0;
    public int AwpCount { get; set; } = 0;
    public int ArmorCount { get; set; } = 0;
    public int HelmetCount { get; set; } = 0;
    public int DefuseKitCount { get; set; } = 0;
    public int UtilityValue { get; set; } = 0;
    public int SmokeCount { get; set; } = 0;
    public int FlashCount { get; set; } = 0;
    public int MolotovCount { get; set; } = 0;
    public int HeCount { get; set; } = 0;
    public Dictionary<int, List<string>> SlotUtilitiesBySlot { get; set; } = new();

    public BuyState FinalBuyState { get; set; } = BuyState.UNKNOWN_INCOMPLETE_BUY;
    public BuyCompletionState CompletionState { get; set; } = BuyCompletionState.PENDING;

    // T8: Suficiência tática pós-compra (separa Full Buy só de rifles de Full Buy taticamente equipado)
    public PostBuyTacticalReadiness TacticalReadiness { get; set; } = PostBuyTacticalReadiness.NOT_APPLICABLE;
    public bool HasUtilityShortage { get; set; } = false;
    public bool HasKitShortage { get; set; } = false;
    public bool IsTacticallyEquippedForStructuredExecute { get; set; } = false;

    // Aliases para compatibilidade de testes
    public CsTeam Team { get => TeamSide; set => TeamSide = value; }
    public int RoundNumber { get => RoundNumberInHalf; set => RoundNumberInHalf = value; }
    public MatchLifecyclePhase MatchPhase { get; set; } = MatchLifecyclePhase.Regulation_Half1;
    public int TotalTeamMoney { get => CashBeforeBuy; set => CashBeforeBuy = value; }
    public int AverageMoney { get => AverageCashBeforeBuy; set => AverageCashBeforeBuy = value; }
    public int MinMoney { get; set; } = 0;
    public int MaxMoney { get; set; } = 0;
    public int LivingPlayers { get; set; } = 5;
}

public class EconomyManager
{
    private readonly Random _random = new();
    public BotSystemConfig Config { get; set; } = BotSystemConfig.Default;
    public MatchTelemetryLogger? TelemetryLogger { get; set; }

    private TeamEconomySnapshot _ctSnapshot = new() { TeamSide = CsTeam.CounterTerrorist };
    private TeamEconomySnapshot _trSnapshot = new() { TeamSide = CsTeam.Terrorist };

    public TeamEconomySnapshot CtSnapshot => _ctSnapshot;
    public TeamEconomySnapshot TrSnapshot => _trSnapshot;

    public BuyState CurrentBuyState => _ctSnapshot.FinalBuyState != BuyState.UNKNOWN_INCOMPLETE_BUY
        ? _ctSnapshot.FinalBuyState
        : _ctSnapshot.PurchaseIntent;

    public int TeamAverageMoney { get; private set; } = 800;
    public bool IsDoubleAwpActive { get; private set; } = false;
    public bool IsBuyTimeEnded { get; private set; } = false;

    public enum DropTransactionState
    {
        Reserved = 1,
        Committed = 2,
        RolledBack = 3,
        RejectedDuplicate = 4
    }

    public sealed record DropTransactionRecord(
        string TransactionId,
        int RoundId,
        int DonorSlot,
        int ReceiverSlot,
        string WeaponDesignerName,
        int Cost,
        int DonorCashBefore,
        int DonorCashAfter,
        string? ReceiverPreviousPrimary,
        bool TransferOwnedOnly,
        DropTransactionState State,
        string Reason);

    /// <summary>
    /// A05: Coordenador transacional e idempotente de drops/compras coletivas.
    /// Garante: (1) zero duplicação por (round, donor, receiver, weapon, txId);
    /// (2) confirmação física de posse antes de debitar e anunciar;
    /// (3) compensação/rollback seguro se a concessão falhar.
    /// </summary>
    public sealed class WeaponDropTransactionCoordinator
    {
        private readonly object _txGate = new();
        private readonly HashSet<string> _seenTxKeys = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<DropTransactionRecord> _ledger = new();

        public void ResetForRound()
        {
            lock (_txGate)
            {
                _seenTxKeys.Clear();
            }
        }

        public DropTransactionRecord ExecuteTransaction(
            int roundId,
            int donorSlot,
            int receiverSlot,
            string weaponDesignerName,
            int cost,
            int donorCashBefore,
            bool transferOwnedOnly,
            bool buyTimeEnded,
            bool donorAliveInBuyZone,
            bool receiverAliveInBuyZone,
            string? receiverPreviousPrimary,
            Func<string?> captureDonorWeaponToRestore,
            Action removeDonorWeaponIfTransfer,
            Action removeReceiverPrimaryIfPrimary,
            Action grantWeaponToReceiver,
            Func<bool> verifyReceiverOwnsWeapon,
            Action<int> commitDonorDebit,
            Action<string> restoreReceiverPreviousPrimary,
            Action<string> restoreDonorWeapon,
            string? explicitTransactionId = null)
        {
            string txId = string.IsNullOrWhiteSpace(explicitTransactionId)
                ? $"r{roundId}:d{donorSlot}:recv{receiverSlot}:{weaponDesignerName.ToLowerInvariant()}"
                : explicitTransactionId!;

            if (!transferOwnedOnly && (buyTimeEnded || !donorAliveInBuyZone || !receiverAliveInBuyZone))
            {
                var rej = new DropTransactionRecord(txId, roundId, donorSlot, receiverSlot, weaponDesignerName, cost,
                    donorCashBefore, donorCashBefore, receiverPreviousPrimary, transferOwnedOnly,
                    DropTransactionState.RolledBack, buyTimeEnded ? "BuyTimeEnded" : "OutsideBuyZoneOrDead");
                lock (_txGate) _ledger.Add(rej);
                return rej;
            }

            if (!transferOwnedOnly && donorCashBefore < cost)
            {
                var rej = new DropTransactionRecord(txId, roundId, donorSlot, receiverSlot, weaponDesignerName, cost,
                    donorCashBefore, donorCashBefore, receiverPreviousPrimary, transferOwnedOnly,
                    DropTransactionState.RolledBack, "InsufficientFunds");
                lock (_txGate) _ledger.Add(rej);
                return rej;
            }

            lock (_txGate)
            {
                if (!_seenTxKeys.Add(txId))
                {
                    var dup = new DropTransactionRecord(txId, roundId, donorSlot, receiverSlot, weaponDesignerName, cost,
                        donorCashBefore, donorCashBefore, receiverPreviousPrimary, transferOwnedOnly,
                        DropTransactionState.RejectedDuplicate, "DuplicateTransactionId");
                    _ledger.Add(dup);
                    return dup;
                }
            }

            string? donorWeaponBackup = transferOwnedOnly ? captureDonorWeaponToRestore() : null;
            bool removedReceiverPrev = false;
            bool removedDonorWep = false;
            try
            {
                if (transferOwnedOnly)
                {
                    removeDonorWeaponIfTransfer();
                    removedDonorWep = true;
                }
                if (!string.IsNullOrEmpty(receiverPreviousPrimary))
                {
                    removeReceiverPrimaryIfPrimary();
                    removedReceiverPrev = true;
                }

                grantWeaponToReceiver();

                if (!verifyReceiverOwnsWeapon())
                {
                    // Compensação/Rollback: não debita doador, restaura arma anterior do destinatário e do doador!
                    if (removedReceiverPrev && !string.IsNullOrEmpty(receiverPreviousPrimary))
                    {
                        restoreReceiverPreviousPrimary(receiverPreviousPrimary);
                    }
                    if (removedDonorWep && !string.IsNullOrEmpty(donorWeaponBackup))
                    {
                        restoreDonorWeapon(donorWeaponBackup);
                    }
                    lock (_txGate) { _seenTxKeys.Remove(txId); }
                    var rb = new DropTransactionRecord(txId, roundId, donorSlot, receiverSlot, weaponDesignerName, cost,
                        donorCashBefore, donorCashBefore, receiverPreviousPrimary, transferOwnedOnly,
                        DropTransactionState.RolledBack, "DeliveryNotConfirmedRolledBack");
                    lock (_txGate) _ledger.Add(rb);
                    return rb;
                }

                int cashAfter = donorCashBefore;
                if (!transferOwnedOnly && cost > 0)
                {
                    commitDonorDebit(cost);
                    cashAfter = Math.Max(0, donorCashBefore - cost);
                }

                var ok = new DropTransactionRecord(txId, roundId, donorSlot, receiverSlot, weaponDesignerName, cost,
                    donorCashBefore, cashAfter, receiverPreviousPrimary, transferOwnedOnly,
                    DropTransactionState.Committed, "ConfirmedPhysicalDelivery");
                lock (_txGate) _ledger.Add(ok);
                return ok;
            }
            catch (Exception ex)
            {
                if (removedReceiverPrev && !string.IsNullOrEmpty(receiverPreviousPrimary))
                {
                    try { restoreReceiverPreviousPrimary(receiverPreviousPrimary); } catch { }
                }
                if (removedDonorWep && !string.IsNullOrEmpty(donorWeaponBackup))
                {
                    try { restoreDonorWeapon(donorWeaponBackup); } catch { }
                }
                lock (_txGate) { _seenTxKeys.Remove(txId); }
                var err = new DropTransactionRecord(txId, roundId, donorSlot, receiverSlot, weaponDesignerName, cost,
                    donorCashBefore, donorCashBefore, receiverPreviousPrimary, transferOwnedOnly,
                    DropTransactionState.RolledBack, $"ExceptionRolledBack:{ex.GetType().Name}");
                lock (_txGate) _ledger.Add(err);
                return err;
            }
        }

        public IReadOnlyList<DropTransactionRecord> GetLedgerSnapshot()
        {
            lock (_txGate) return _ledger.ToList();
        }
    }

    public WeaponDropTransactionCoordinator DropTransactions { get; } = new();

    public sealed record DropEligibilityResult(
        bool Allowed,
        string NormalizedWeapon,
        int Cost,
        bool TransferOwnedOnly,
        string RejectReason);

    public sealed class PendingDropRecord
    {
        public string RequestId { get; init; } = string.Empty;
        public int RequesterSlot { get; init; }
        public int DonorSlot { get; init; }
        public string WeaponDesignerName { get; init; } = string.Empty;
        public int DebitedAmount { get; init; }
        public float CreatedAt { get; init; }
        public bool Confirmed { get; set; }
    }

    public static class CompetitiveDropPolicy
    {
        public static string NormalizeRequestedWeapon(string? requestedWeapon, CsTeam team)
        {
            string req = (requestedWeapon ?? string.Empty).Trim().ToLowerInvariant();
            if (req.StartsWith("weapon_", StringComparison.Ordinal))
                req = req["weapon_".Length..];

            return req switch
            {
                "awp" => "awp",
                "ssg08" or "scout" => "ssg08",
                "ak" or "ak47" => "ak47",
                "m4" or "m4a1" or "m4a1_silencer" or "m4a1-s" => "m4a1_silencer",
                "m4a4" => "m4a1",
                "famas" => "famas",
                "galil" or "galilar" => "galilar",
                "mp9" => "mp9",
                "mac10" => "mac10",
                "deagle" => "deagle",
                _ => team == CsTeam.CounterTerrorist ? "m4a1_silencer" : "ak47"
            };
        }

        public static bool IsWeaponLegalToBuyForTeam(string normalizedWeapon, CsTeam team)
        {
            return normalizedWeapon switch
            {
                "awp" or "ssg08" or "deagle" => true,
                "m4a1_silencer" or "m4a1" or "famas" or "aug" or "mp9" => team == CsTeam.CounterTerrorist,
                "ak47" or "galilar" or "sg556" or "sg553" or "mac10" => team == CsTeam.Terrorist,
                _ => false
            };
        }

        public static DropEligibilityResult EvaluateDropEligibility(
            CsTeam requesterTeam,
            string? requestedWeapon,
            bool buyTimeEnded,
            bool requesterInBuyZone,
            bool donorInBuyZone,
            bool donorPhysicallyOwnsWeapon,
            int donorCash,
            bool isFinalRoundOfHalfOrMatch)
        {
            string weapon = NormalizeRequestedWeapon(requestedWeapon, requesterTeam);
            int cost = GetWeaponPrice($"weapon_{weapon}");
            if (cost <= 0) cost = 2700;

            if (requesterTeam != CsTeam.CounterTerrorist && requesterTeam != CsTeam.Terrorist)
            {
                return new DropEligibilityResult(false, weapon, cost, false, "InvalidTeam");
            }

            // Transferência direta de arma já possuída/recuperada (ex: CT com AK salva do round anterior) é sempre válida sem compra!
            if (donorPhysicallyOwnsWeapon)
            {
                return new DropEligibilityResult(true, weapon, 0, true, "OwnedWeaponTransfer");
            }

            if (buyTimeEnded)
            {
                return new DropEligibilityResult(false, weapon, cost, false, "BuyTimeEnded");
            }

            if (!requesterInBuyZone || !donorInBuyZone)
            {
                return new DropEligibilityResult(false, weapon, cost, false, "OutsideBuyZone");
            }

            if (!IsWeaponLegalToBuyForTeam(weapon, requesterTeam))
            {
                return new DropEligibilityResult(false, weapon, cost, false, $"IllegalTeamWeapon({weapon},{requesterTeam})");
            }

            int minReserve = isFinalRoundOfHalfOrMatch ? 0 : 2000;
            if ((donorCash - cost) < minReserve)
            {
                return new DropEligibilityResult(false, weapon, cost, false, $"InsufficientDonorReserve(need={cost + minReserve},has={donorCash})");
            }

            return new DropEligibilityResult(true, weapon, cost, false, "EligiblePurchaseDrop");
        }
    }

    private readonly object _dropGate = new();
    private readonly Dictionary<int, PendingDropRecord> _pendingDropsByRequester = new();
    private readonly HashSet<string> _handledDropRequestIds = new(StringComparer.Ordinal);
    private readonly object _econAuditGate = new();
    private readonly List<EconomyRoundAuditRecord> _roundAuditRecords = new();

    public sealed record EconomyRoundAuditRecord(
        int RoundNumber,
        string Team,
        float CapturedAtServerTime,
        bool CapturedDuringFreezeTime,
        string PreBuyIntent,
        string FinalBuyState,
        string CompletionState,
        int CashBeforeBuy,
        int AverageCashBeforeBuy,
        int CashAfterBuy,
        int AverageCashAfterBuy,
        int SpentDuringFreezeTime,
        int EquipmentValueBeforeBuy,
        int EquipmentValueAfterBuy,
        int PrimaryWeaponCount,
        int RifleCount,
        int SmgCount,
        int AwpCount,
        int ArmorCount,
        int HelmetCount,
        int DefuseKitCount,
        int SmokeCount,
        int FlashCount,
        int MolotovCount,
        int HeCount,
        int UtilityValue,
        string OriginalTacticId,
        string PostBuyTacticId,
        bool PostBuyDowngradeApplied,
        string PostBuyDowngradeReason,
        string BuyStateTransition,
        bool FullEcoToLightBuyTransition,
        string TacticalReadiness,
        bool ZeroUtilityPostBuy,
        bool ZeroPrimaryWeaponsPostBuy,
        Dictionary<int, List<string>> SlotUtilitiesBySlot);

    public void RecordRoundEconomyAudit(
        int roundNumber,
        TeamEconomySnapshot snap,
        float serverTime,
        bool capturedDuringFreezeTime,
        string originalTacticId,
        string postBuyTacticId,
        bool downgradeApplied,
        string downgradeReason)
    {
        var rec = new EconomyRoundAuditRecord(
            roundNumber,
            snap.TeamSide == CsTeam.CounterTerrorist ? "CT" : "TR",
            MathF.Round(serverTime, 3),
            capturedDuringFreezeTime,
            snap.PurchaseIntent.ToString(),
            snap.FinalBuyState.ToString(),
            snap.CompletionState.ToString(),
            snap.CashBeforeBuy,
            snap.AverageCashBeforeBuy,
            snap.CashAfterBuy,
            snap.AverageCashAfterBuy,
            snap.SpentDuringFreezeTime,
            snap.EquipmentValueBeforeBuy,
            snap.EquipmentValueAfterBuy,
            snap.PrimaryWeaponCount,
            snap.RifleCount,
            snap.SmgCount,
            snap.AwpCount,
            snap.ArmorCount,
            snap.HelmetCount,
            snap.DefuseKitCount,
            snap.SmokeCount,
            snap.FlashCount,
            snap.MolotovCount,
            snap.HeCount,
            snap.UtilityValue,
            originalTacticId,
            postBuyTacticId,
            downgradeApplied,
            downgradeReason,
            $"{snap.PurchaseIntent}->{snap.FinalBuyState}",
            snap.PurchaseIntent == BuyState.FULL_ECO && snap.FinalBuyState == BuyState.LIGHT_BUY,
            snap.TacticalReadiness.ToString(),
            (snap.SmokeCount + snap.FlashCount + snap.MolotovCount + snap.HeCount) == 0,
            snap.PrimaryWeaponCount == 0,
            snap.SlotUtilitiesBySlot.ToDictionary(kv => kv.Key, kv => new List<string>(kv.Value)));
        lock (_econAuditGate)
        {
            _roundAuditRecords.Add(rec);
            while (_roundAuditRecords.Count > 128) _roundAuditRecords.RemoveAt(0);
        }
    }

    public PublicEnemyEconomyEstimator PublicEnemyEstimator { get; } = new();
    private readonly List<ActualEnemyEconomyForAudit> _enemyEconomyAuditComparisons = new();

    public void RecordEnemyEconomyAuditComparison(EstimatedEnemyEconomy estimated, TeamEconomySnapshot actualEnemySnapshot)
    {
        if (estimated == null || actualEnemySnapshot == null) return;
        var actualBuy = actualEnemySnapshot.FinalBuyState != BuyState.UNKNOWN_INCOMPLETE_BUY
            ? actualEnemySnapshot.FinalBuyState
            : actualEnemySnapshot.PurchaseIntent;
        var audit = new ActualEnemyEconomyForAudit(
            EnemyTeam: estimated.EnemyTeam,
            RoundNumber: estimated.RoundNumber,
            ActualAverageCashBeforeBuy: actualEnemySnapshot.AverageCashBeforeBuy,
            ActualLossBonus: actualEnemySnapshot.LossBonus,
            ActualBuyState: actualBuy,
            EstimatedAverageCash: estimated.EstimatedAverageCash,
            EstimatedBuyState: estimated.EstimatedBuyState,
            CashEstimationAbsError: Math.Abs(actualEnemySnapshot.AverageCashBeforeBuy - estimated.EstimatedAverageCash),
            BuyStateMatched: actualBuy == estimated.EstimatedBuyState,
            EstimationBasis: estimated.EstimationBasis);
        lock (_econAuditGate)
        {
            _enemyEconomyAuditComparisons.Add(audit);
            while (_enemyEconomyAuditComparisons.Count > 128) _enemyEconomyAuditComparisons.RemoveAt(0);
        }
    }

    public IReadOnlyList<ActualEnemyEconomyForAudit> GetEnemyEconomyAuditComparisons()
    {
        lock (_econAuditGate)
        {
            return _enemyEconomyAuditComparisons.ToList();
        }
    }

    public string ExportAuditJson(string outputDir = @"E:\CS2_AI_Server\debug_logs")
    {
        Directory.CreateDirectory(outputDir);
        string path = Path.Combine(outputDir, $"economy_audit_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
        lock (_econAuditGate)
        {
            double? meanCashAbsErr = _enemyEconomyAuditComparisons.Count > 0
                ? Math.Round(_enemyEconomyAuditComparisons.Average(c => c.CashEstimationAbsError), 1)
                : null;
            var payload = new
            {
                schema = "csbot.economy_audit.v1",
                generated_at_utc = DateTime.UtcNow.ToString("O"),
                data_nature = "REAL",
                rounds_recorded = _roundAuditRecords.Count,
                total_smokes_post_buy = _roundAuditRecords.Sum(r => r.SmokeCount),
                total_flashes_post_buy = _roundAuditRecords.Sum(r => r.FlashCount),
                total_molotovs_post_buy = _roundAuditRecords.Sum(r => r.MolotovCount),
                total_he_post_buy = _roundAuditRecords.Sum(r => r.HeCount),
                total_utility_value_post_buy = _roundAuditRecords.Sum(r => r.UtilityValue),
                post_buy_downgrades_count = _roundAuditRecords.Count(r => r.PostBuyDowngradeApplied),
                enemy_economy_audit = new
                {
                    comparisons_recorded = _enemyEconomyAuditComparisons.Count,
                    mean_cash_abs_error = meanCashAbsErr,
                    buy_state_exact_matches = _enemyEconomyAuditComparisons.Count(c => c.BuyStateMatched),
                    records = _enemyEconomyAuditComparisons
                },
                records = _roundAuditRecords
            };
            File.WriteAllText(path, JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
        }
        return path;
    }

    public TeamEconomySnapshot GetTeamSnapshot(CsTeam team)
    {
        return team == CsTeam.CounterTerrorist ? _ctSnapshot : _trSnapshot;
    }

    public BuyState GetTeamBuyState(CsTeam team)
    {
        var snap = GetTeamSnapshot(team);
        return snap.CompletionState == BuyCompletionState.STABILIZED || snap.CompletionState == BuyCompletionState.INCOMPLETE
            ? snap.FinalBuyState
            : snap.PurchaseIntent;
    }

    public void OnRoundStart()
    {
        IsDoubleAwpActive = false;
        ResetBuyWindowForRound();
    }

    public void ResetBuyWindowForRound()
    {
        IsBuyTimeEnded = false;
        lock (_dropGate)
        {
            _pendingDropsByRequester.Clear();
            _handledDropRequestIds.Clear();
        DropTransactions.ResetForRound();
        }
    }

    public void MarkBuyTimeEnded()
    {
        IsBuyTimeEnded = true;
    }

    public bool ConfirmDropPickup(CCSPlayerController? player, string? itemName, long defIndex)
    {
        if (player == null || !player.IsValid) return false;
        string itemNorm = (itemName ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(itemNorm)) return false;

        lock (_dropGate)
        {
            if (!_pendingDropsByRequester.TryGetValue(player.Slot, out var rec)) return false;
            string expectedShort = rec.WeaponDesignerName.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase)
                ? rec.WeaponDesignerName["weapon_".Length..]
                : rec.WeaponDesignerName;
            if (!itemNorm.Contains(expectedShort, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            rec.Confirmed = true;
            _pendingDropsByRequester.Remove(player.Slot);
            TelemetryLogger?.LogEvent("ECONOMIA - DROP_CONFIRMED",
                $"EventItemPickup confirmou {itemName} (def={defIndex}) para {player.PlayerName} (req={rec.RequestId}, debitado=${rec.DebitedAmount}).");
            return true;
        }
    }

    private static readonly Dictionary<string, int> NativeBlockedWeapons = new(StringComparer.OrdinalIgnoreCase)
    {
        { "weapon_xm1014", 2000 },
        { "weapon_nova", 1050 },
        { "weapon_mag7", 1300 },
        { "weapon_sawedoff", 1100 },
        { "weapon_m249", 5200 },
        { "weapon_negev", 1700 }
    };

    private static readonly Dictionary<string, int> WeaponMarketPrices = new(StringComparer.OrdinalIgnoreCase)
    {
        { "weapon_awp", 4750 },
        { "weapon_ssg08", 1700 },
        { "weapon_scar20", 5000 },
        { "weapon_g3sg1", 5000 },
        { "weapon_ak47", 2700 },
        { "weapon_m4a1_silencer", 2900 },
        { "weapon_m4a1", 3000 },
        { "weapon_aug", 3300 },
        { "weapon_sg556", 3000 },
        { "weapon_sg553", 3000 },
        { "weapon_famas", 2050 },
        { "weapon_galilar", 1800 },
        { "weapon_mp9", 1250 },
        { "weapon_mac10", 1050 },
        { "weapon_mp7", 1500 },
        { "weapon_mp5sd", 1500 },
        { "weapon_ump45", 1200 },
        { "weapon_p90", 2350 },
        { "weapon_bizon", 1400 },
        { "weapon_deagle", 700 },
        { "weapon_revolver", 600 },
        { "weapon_fiveseven", 500 },
        { "weapon_tec9", 500 },
        { "weapon_cz75a", 500 },
        { "weapon_p250", 300 },
        { "weapon_elite", 300 },
        { "weapon_usp_silencer", 200 },
        { "weapon_hkp2000", 200 },
        { "weapon_glock", 200 },
        { "weapon_smokegrenade", 300 },
        { "weapon_flashbang", 200 },
        { "weapon_hegrenade", 300 },
        { "weapon_molotov", 400 },
        { "weapon_incgrenade", 600 },
        { "weapon_decoy", 50 }
    };

    public static int GetWeaponPrice(string? designerName)
    {
        if (string.IsNullOrEmpty(designerName)) return 0;
        string normalized = designerName.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase)
            ? designerName
            : $"weapon_{designerName}";
        return WeaponMarketPrices.TryGetValue(normalized, out int price) ? price : 0;
    }

    public static BuyState DeterminePreBuyIntent(
        CsTeam team,
        int roundNumber,
        int avgCash,
        int lossBonus,
        int savedPrimaryCount,
        int preBuyEquipmentValue,
        BotSystemConfig? config = null,
        int roundsPerHalf = 12,
        int overtimeRoundsPerHalf = 3,
        bool? isOvertime = null)
    {
        if (roundNumber <= 0)
        {
            return BuyState.NOT_APPLICABLE;
        }

        var cfg = config ?? BotSystemConfig.Default;
        var fmt = MatchFormatContext.Resolve(roundNumber, roundsPerHalf, overtimeRoundsPerHalf, isOvertime);

        if (fmt.IsPistolRound)
        {
            return BuyState.PISTOL_ROUND;
        }

        if (savedPrimaryCount >= 3 && avgCash < (team == CsTeam.CounterTerrorist ? cfg.CtFullBuyMinAvgCash : cfg.TrFullBuyMinAvgCash))
        {
            return BuyState.SAVE_WITH_WEAPONS;
        }

        // Último round da metade (regulação ou overtime) -> Force Buy total se não tiver Full Buy
        if (fmt.IsLastRoundOfHalf)
        {
            int fullThreshold = team == CsTeam.CounterTerrorist ? cfg.CtFullBuyMinAvgCash : cfg.TrFullBuyMinAvgCash;
            return avgCash >= fullThreshold ? BuyState.FULL_BUY : BuyState.FORCE_BUY;
        }

        // Pós-pistol (roundInHalf == 2 na regulação): não força eco automático baseado em lossBonus
        if (team == CsTeam.CounterTerrorist)
        {
            if (avgCash >= cfg.CtFullBuyMinAvgCash || (savedPrimaryCount >= 2 && avgCash >= 3400))
                return BuyState.FULL_BUY;
            if (avgCash >= 3000)
                return BuyState.HALF_BUY;
            if (avgCash + lossBonus >= 4500 && !fmt.IsPostPistol)
                return BuyState.FULL_ECO;
            if (avgCash >= 2000)
                return BuyState.FORCE_BUY;
            if (avgCash >= 1300)
                return BuyState.LIGHT_BUY;
            return BuyState.FULL_ECO;
        }
        else
        {
            if (avgCash >= cfg.TrFullBuyMinAvgCash || (savedPrimaryCount >= 2 && avgCash >= 3000))
                return BuyState.FULL_BUY;
            if (avgCash >= 2600)
                return BuyState.HALF_BUY;
            if (avgCash + lossBonus >= 4100 && !fmt.IsPostPistol)
                return BuyState.FULL_ECO;
            if (avgCash >= 1850)
                return BuyState.FORCE_BUY;
            if (avgCash >= 1200)
                return BuyState.LIGHT_BUY;
            return BuyState.FULL_ECO;
        }
    }

    public static PostBuyTacticalReadiness EvaluatePostBuyTacticalReadiness(TeamEconomySnapshot snap)
    {
        snap.HasUtilityShortage = false;
        snap.HasKitShortage = false;
        snap.IsTacticallyEquippedForStructuredExecute = false;

        if (snap.FinalBuyState is BuyState.NOT_APPLICABLE or BuyState.PISTOL_ROUND or BuyState.UNKNOWN_INCOMPLETE_BUY)
        {
            snap.TacticalReadiness = PostBuyTacticalReadiness.NOT_APPLICABLE;
            return snap.TacticalReadiness;
        }

        int totalUtilityCount = snap.SmokeCount + snap.FlashCount + snap.MolotovCount + snap.HeCount;
        bool hasStructuredSmokes = snap.SmokeCount >= 2;
        bool hasStructuredUtility = hasStructuredSmokes && (totalUtilityCount >= 4 || snap.UtilityValue >= 1000);
        bool ctKitShortage = snap.TeamSide == CsTeam.CounterTerrorist && snap.DefuseKitCount < 2;

        if (snap.FinalBuyState is BuyState.FULL_BUY or BuyState.SAVE_WITH_WEAPONS)
        {
            snap.HasUtilityShortage = !hasStructuredUtility;
            snap.HasKitShortage = ctKitShortage;

            if (!snap.HasUtilityShortage && !snap.HasKitShortage)
            {
                snap.TacticalReadiness = PostBuyTacticalReadiness.FULL_BUY_TACTICALLY_EQUIPPED;
                snap.IsTacticallyEquippedForStructuredExecute = true;
            }
            else if (snap.TeamSide == CsTeam.CounterTerrorist && snap.HasKitShortage && !snap.HasUtilityShortage)
            {
                snap.TacticalReadiness = PostBuyTacticalReadiness.KIT_SHORTAGE;
                snap.IsTacticallyEquippedForStructuredExecute = false;
            }
            else if (snap.SmokeCount == 0 && totalUtilityCount == 0 && (!snap.HasKitShortage || snap.TeamSide == CsTeam.Terrorist))
            {
                // Full buy apenas de rifles sem nenhuma utilitária: falta crítica de suporte tático
                snap.TacticalReadiness = PostBuyTacticalReadiness.UTILITY_SHORTAGE;
                snap.IsTacticallyEquippedForStructuredExecute = false;
            }
            else if (snap.SmokeCount < 2 && totalUtilityCount < 3)
            {
                snap.TacticalReadiness = snap.TeamSide == CsTeam.CounterTerrorist && snap.HasKitShortage && snap.DefuseKitCount == 0 && totalUtilityCount > 0
                    ? PostBuyTacticalReadiness.KIT_SHORTAGE
                    : PostBuyTacticalReadiness.UTILITY_SHORTAGE;
                snap.IsTacticallyEquippedForStructuredExecute = false;
            }
            else if (snap.TeamSide == CsTeam.CounterTerrorist && snap.HasKitShortage)
            {
                snap.TacticalReadiness = PostBuyTacticalReadiness.KIT_SHORTAGE;
                snap.IsTacticallyEquippedForStructuredExecute = false;
            }
            else
            {
                // Possui armas de full buy e utilitária parcial, mas abaixo do nível taticamente equipado
                snap.TacticalReadiness = PostBuyTacticalReadiness.FULL_BUY_WEAPONS;
                snap.IsTacticallyEquippedForStructuredExecute = false;
            }

            return snap.TacticalReadiness;
        }

        // Force buy / half buy / light buy / eco
        snap.HasUtilityShortage = !hasStructuredUtility;
        snap.HasKitShortage = ctKitShortage;
        snap.TacticalReadiness = PostBuyTacticalReadiness.NON_FULL_BUY;
        snap.IsTacticallyEquippedForStructuredExecute = hasStructuredUtility && (snap.PrimaryWeaponCount >= 3);
        return snap.TacticalReadiness;
    }

    public static BuyState ClassifyPostBuySnapshot(TeamEconomySnapshot snap, BotSystemConfig? config = null)
    {
        var cfg = config ?? BotSystemConfig.Default;

        if (snap.MatchPhase == MatchLifecyclePhase.WARMUP || (snap.RoundNumberInHalf <= 0 && !snap.PistolRound))
        {
            snap.FinalBuyState = BuyState.NOT_APPLICABLE;
            EvaluatePostBuyTacticalReadiness(snap);
            return snap.FinalBuyState;
        }

        if (snap.PistolRound || (!snap.IsOvertime && snap.RoundNumberInHalf == 1))
        {
            snap.FinalBuyState = BuyState.PISTOL_ROUND;
            EvaluatePostBuyTacticalReadiness(snap);
            return snap.FinalBuyState;
        }

        // Se ainda não houve compra consolidada mas o time tinha grana alta e continua com 0 primárias e 0 gasto:
        if (snap.CompletionState == BuyCompletionState.PENDING && snap.PrimaryWeaponCount == 0 && snap.AverageCashBeforeBuy >= 3500)
        {
            snap.FinalBuyState = BuyState.UNKNOWN_INCOMPLETE_BUY;
            EvaluatePostBuyTacticalReadiness(snap);
            return snap.FinalBuyState;
        }

        // Se mantiveram armas salvas do round anterior com baixo gasto adicional
        if (snap.SavedWeaponCount >= 3 && snap.SpentDuringFreezeTime < 2500 && snap.PrimaryWeaponCount >= 3)
        {
            snap.FinalBuyState = BuyState.SAVE_WITH_WEAPONS;
            EvaluatePostBuyTacticalReadiness(snap);
            return snap.FinalBuyState;
        }

        int fullBuyEquipThreshold = snap.TeamSide == CsTeam.CounterTerrorist
            ? cfg.CtFullBuyMinEquipmentValue
            : cfg.TrFullBuyMinEquipmentValue;

        // FULL_BUY real exige rifles/AWPs suficientes (>= 4 primárias ou equipamento total >= threshold com >= 3 rifles/awp)
        if ((snap.RifleCount + snap.AwpCount >= 4 && snap.ArmorCount >= 4) ||
            (snap.PrimaryWeaponCount >= 4 && snap.EquipmentValueAfterBuy >= fullBuyEquipThreshold && snap.ArmorCount >= 4))
        {
            snap.FinalBuyState = BuyState.FULL_BUY;
            EvaluatePostBuyTacticalReadiness(snap);
            return snap.FinalBuyState;
        }

        // Se o time tinha dinheiro de FULL_BUY, tentou comprar mas terminou sem primárias suficientes
        if (snap.PurchaseIntent == BuyState.FULL_BUY && snap.PrimaryWeaponCount <= 1 && snap.AverageCashAfterBuy >= 3000)
        {
            snap.FinalBuyState = BuyState.UNKNOWN_INCOMPLETE_BUY;
            EvaluatePostBuyTacticalReadiness(snap);
            return snap.FinalBuyState;
        }

        // FORCE_BUY vs HALF_BUY
        if (snap.PrimaryWeaponCount >= 3 || snap.EquipmentValueAfterBuy >= 10500)
        {
            // Se quase zerou o caixa médio (< $900) comprando SMGs/rifles parciais -> FORCE_BUY
            if (snap.AverageCashAfterBuy < 950 || snap.PurchaseIntent == BuyState.FORCE_BUY)
            {
                snap.FinalBuyState = BuyState.FORCE_BUY;
            }
            else
            {
                snap.FinalBuyState = BuyState.HALF_BUY;
            }
            EvaluatePostBuyTacticalReadiness(snap);
            return snap.FinalBuyState;
        }

        if (snap.PrimaryWeaponCount >= 1 || snap.EquipmentValueAfterBuy >= 5500 || snap.SpentDuringFreezeTime >= 3500)
        {
            snap.FinalBuyState = snap.AverageCashAfterBuy < 1000 ? BuyState.FORCE_BUY : BuyState.HALF_BUY;
            EvaluatePostBuyTacticalReadiness(snap);
            return snap.FinalBuyState;
        }

        bool lightBuyByArmorInvestment = snap.ArmorCount >= 2 && snap.SpentDuringFreezeTime > 0;
        if (snap.SpentDuringFreezeTime >= 1200 || lightBuyByArmorInvestment || snap.UtilityValue >= 800)
        {
            snap.FinalBuyState = BuyState.LIGHT_BUY;
            EvaluatePostBuyTacticalReadiness(snap);
            return snap.FinalBuyState;
        }

        snap.FinalBuyState = BuyState.FULL_ECO;
        EvaluatePostBuyTacticalReadiness(snap);
        return snap.FinalBuyState;
    }

    public void SanitizeNativePurchasesAndRefund(List<CCSPlayerController> bots)
    {
        foreach (var bot in bots)
        {
            if (bot == null || !bot.IsValid || !bot.IsBot) continue;
            var pawn = bot.PlayerPawn.Value;
            if (pawn?.WeaponServices?.MyWeapons == null) continue;

            int refundAmount = 0;
            foreach (var handle in pawn.WeaponServices.MyWeapons)
            {
                var w = handle.Value;
                if (w != null && w.IsValid && !string.IsNullOrEmpty(w.DesignerName))
                {
                    if (NativeBlockedWeapons.TryGetValue(w.DesignerName, out int cost))
                    {
                        refundAmount += cost;
                        TelemetryLogger?.LogEvent("ECONOMIA - ITEM",
                            $"{bot.PlayerName} teve arma bloqueada ({w.DesignerName}) removida e reembolsada (+${cost}).");
                        w.Remove();
                    }
                }
            }

            if (refundAmount > 0 && bot.InGameMoneyServices != null)
            {
                bot.InGameMoneyServices.Account += refundAmount;
                Utilities.SetStateChanged(bot, "CCSPlayerController", "m_pInGameMoneyServices");
            }
            EquipBestWeapon(bot);
        }
    }

    public BuyState AnalyzeTeamEconomy(
        List<CCSPlayerController> teamMembers,
        int roundNumber,
        int lossBonus,
        CsTeam team,
        int roundsPerHalf = 12,
        int overtimeRoundsPerHalf = 3,
        bool? isOvertime = null)
    {
        var snap = CapturePreBuySnapshot(teamMembers, roundNumber, lossBonus, team,
            roundsPerHalf: roundsPerHalf, overtimeRoundsPerHalf: overtimeRoundsPerHalf, isOvertime: isOvertime);
        TeamAverageMoney = snap.AverageCashBeforeBuy;
        return snap.PurchaseIntent;
    }

    public TeamEconomySnapshot CapturePreBuySnapshot(
        List<CCSPlayerController> teamMembers,
        int roundNumber,
        int lossBonus,
        CsTeam team,
        MatchLifecyclePhase matchPhase = MatchLifecyclePhase.Regulation_Half1,
        int roundsPerHalf = 12,
        int overtimeRoundsPerHalf = 3,
        bool? isOvertime = null)
    {
        if (matchPhase == MatchLifecyclePhase.WARMUP || roundNumber <= 0)
        {
            var warmupSnap = new TeamEconomySnapshot
            {
                TeamSide = team,
                RoundNumberInHalf = 0,
                RoundsPerHalf = Math.Max(1, roundsPerHalf),
                OvertimeRoundsPerHalf = Math.Max(1, overtimeRoundsPerHalf),
                IsOvertime = false,
                IsLastRoundOfHalf = false,
                IsPostPistol = false,
                MatchPhase = matchPhase,
                PistolRound = false,
                LossBonus = lossBonus,
                PurchaseIntent = BuyState.NOT_APPLICABLE,
                FinalBuyState = BuyState.NOT_APPLICABLE,
                CompletionState = BuyCompletionState.PENDING,
                TacticalReadiness = PostBuyTacticalReadiness.NOT_APPLICABLE
            };
            if (team == CsTeam.CounterTerrorist) _ctSnapshot = warmupSnap;
            else if (team == CsTeam.Terrorist) _trSnapshot = warmupSnap;
            return warmupSnap;
        }

        var fmt = MatchFormatContext.Resolve(roundNumber, roundsPerHalf, overtimeRoundsPerHalf, isOvertime);

        var snap = new TeamEconomySnapshot
        {
            TeamSide = team,
            RoundNumberInHalf = fmt.RoundInHalf,
            RoundsPerHalf = fmt.RoundsPerHalf,
            OvertimeRoundsPerHalf = fmt.OvertimeRoundsPerHalf,
            IsOvertime = fmt.IsOvertime,
            IsLastRoundOfHalf = fmt.IsLastRoundOfHalf,
            IsPostPistol = fmt.IsPostPistol,
            MatchPhase = matchPhase,
            PistolRound = fmt.IsPistolRound,
            LossBonus = lossBonus,
            CompletionState = BuyCompletionState.PENDING
        };

        if (teamMembers.Count > 0)
        {
            int totalCash = 0;
            int totalEquip = 0;
            int savedPrimaries = 0;

            foreach (var m in teamMembers)
            {
                if (m == null || !m.IsValid) continue;
                totalCash += m.InGameMoneyServices?.Account ?? 0;
                var inv = InspectPlayerInventory(m);
                totalEquip += inv.TotalEquipmentValue;
                if (inv.HasPrimary) savedPrimaries++;
            }

            snap.CashBeforeBuy = totalCash;
            snap.AverageCashBeforeBuy = totalCash / Math.Max(1, teamMembers.Count);
            snap.EquipmentValueBeforeBuy = totalEquip;
            snap.SavedWeaponCount = savedPrimaries;
        }

        snap.PurchaseIntent = DeterminePreBuyIntent(
            team,
            roundNumber,
            snap.AverageCashBeforeBuy,
            lossBonus,
            snap.SavedWeaponCount,
            snap.EquipmentValueBeforeBuy,
            Config,
            fmt.RoundsPerHalf,
            fmt.OvertimeRoundsPerHalf,
            fmt.IsOvertime);

        snap.FinalBuyState = fmt.IsPistolRound ? BuyState.PISTOL_ROUND : snap.PurchaseIntent;

        if (team == CsTeam.CounterTerrorist)
            _ctSnapshot = snap;
        else if (team == CsTeam.Terrorist)
            _trSnapshot = snap;

        return snap;
    }

    public TeamEconomySnapshot ConsolidatePostBuySnapshot(List<CCSPlayerController> teamMembers, CsTeam team)
    {
        var snap = GetTeamSnapshot(team);
        int totalCashAfter = 0;
        int totalEquipAfter = 0;
        int primaries = 0;
        int rifles = 0;
        int smgs = 0;
        int shotguns = 0;
        int awps = 0;
        int armors = 0;
        int helmets = 0;
        int kits = 0;
        int utilities = 0;
        int smokeCount = 0;
        int flashCount = 0;
        int molotovCount = 0;
        int heCount = 0;
        var slotUtils = new Dictionary<int, List<string>>();

        foreach (var m in teamMembers)
        {
            if (m == null || !m.IsValid) continue;
            totalCashAfter += m.InGameMoneyServices?.Account ?? 0;
            var inv = InspectPlayerInventory(m);
            totalEquipAfter += inv.TotalEquipmentValue;
            if (inv.HasPrimary) primaries++;
            if (inv.IsRifle) rifles++;
            if (inv.IsSmg) smgs++;
            if (inv.IsShotgun) shotguns++;
            if (inv.IsAwp) awps++;
            if (inv.HasArmor) armors++;
            if (inv.HasHelmet) helmets++;
            if (inv.HasDefuser) kits++;
            utilities += inv.UtilityValue;
            smokeCount += inv.SmokeCount;
            flashCount += inv.FlashCount;
            molotovCount += inv.MolotovCount;
            heCount += inv.HeCount;
            if (inv.UtilityNames != null)
            {
                slotUtils[m.Slot] = inv.UtilityNames;
            }
        }

        snap.CashAfterBuy = totalCashAfter;
        snap.AverageCashAfterBuy = teamMembers.Count > 0 ? totalCashAfter / teamMembers.Count : 0;
        int rawSpent = Math.Max(0, snap.CashBeforeBuy - totalCashAfter);
        int equipDelta = Math.Max(0, totalEquipAfter - snap.EquipmentValueBeforeBuy);
        snap.SpentDuringFreezeTime = Math.Max(rawSpent, equipDelta);
        snap.EquipmentValueAfterBuy = totalEquipAfter;
        snap.PrimaryWeaponCount = primaries;
        snap.RifleCount = rifles;
        snap.SmgCount = smgs;
        snap.ShotgunCount = shotguns;
        snap.AwpCount = awps;
        snap.ArmorCount = armors;
        snap.HelmetCount = helmets;
        snap.DefuseKitCount = kits;
        snap.UtilityValue = utilities;
        snap.SmokeCount = smokeCount;
        snap.FlashCount = flashCount;
        snap.MolotovCount = molotovCount;
        snap.HeCount = heCount;
        snap.SlotUtilitiesBySlot = slotUtils;
        snap.CompletionState = BuyCompletionState.STABILIZED;

        ClassifyPostBuySnapshot(snap, Config);
        return snap;
    }

    private struct InventoryInspectionResult
    {
        public bool HasPrimary;
        public bool IsRifle;
        public bool IsSmg;
        public bool IsShotgun;
        public bool IsAwp;
        public bool HasArmor;
        public bool HasHelmet;
        public bool HasDefuser;
        public int UtilityValue;
        public int SmokeCount;
        public int FlashCount;
        public int MolotovCount;
        public int HeCount;
        public List<string>? UtilityNames;
        public int TotalEquipmentValue;
        public string PrimaryWeaponName;
    }

    private static InventoryInspectionResult InspectPlayerInventory(CCSPlayerController player)
    {
        var res = new InventoryInspectionResult { PrimaryWeaponName = "none", UtilityNames = new List<string>() };
        var pawn = player.PlayerPawn.Value;
        if (pawn == null) return res;

        var itemServices = pawn.ItemServices as CCSPlayer_ItemServices;
        bool hasHelmet = itemServices?.HasHelmet ?? false;
        bool hasDefuser = itemServices?.HasDefuser ?? false;
        int armorVal = pawn.ArmorValue;

        if (armorVal > 0)
        {
            res.HasArmor = true;
            res.HasHelmet = hasHelmet;
            res.TotalEquipmentValue += hasHelmet ? 1000 : 650;
        }

        if (hasDefuser)
        {
            res.HasDefuser = true;
            res.TotalEquipmentValue += 400;
        }

        if (pawn.WeaponServices?.MyWeapons != null)
        {
            foreach (var handle in pawn.WeaponServices.MyWeapons)
            {
                var w = handle.Value;
                if (w == null || !w.IsValid || string.IsNullOrEmpty(w.DesignerName)) continue;
                string dName = w.DesignerName.ToLowerInvariant();
                int price = GetWeaponPrice(dName);

                // Pistolas iniciais não somam como compra extra relevante além do valor base
                if (dName.Contains("glock") || dName.Contains("hkp2000") || dName.Contains("usp_silencer"))
                {
                    res.TotalEquipmentValue += 200;
                    continue;
                }

                res.TotalEquipmentValue += price;

                if (BotLocomotionDriver.IsGrenadeWeapon(dName))
                {
                    res.UtilityValue += price;
                    if (dName.Contains("smoke")) { res.SmokeCount++; res.UtilityNames?.Add("smoke"); }
                    else if (dName.Contains("flash")) { res.FlashCount++; res.UtilityNames?.Add("flashbang"); }
                    else if (dName.Contains("molotov") || dName.Contains("incgrenade")) { res.MolotovCount++; res.UtilityNames?.Add("molotov"); }
                    else if (dName.Contains("hegrenade")) { res.HeCount++; res.UtilityNames?.Add("hegrenade"); }
                }
                else if (CombatAdapter.IsPrimaryWeapon(dName))
                {
                    res.HasPrimary = true;
                    res.PrimaryWeaponName = dName;
                    if (dName.Contains("awp"))
                    {
                        res.IsAwp = true;
                    }
                    else if (dName.Contains("ak47") || dName.Contains("m4a1") || dName.Contains("m4a4") ||
                             dName.Contains("galilar") || dName.Contains("famas") || dName.Contains("aug") ||
                             dName.Contains("sg553") || dName.Contains("sg556") || dName.Contains("ssg08"))
                    {
                        res.IsRifle = true;
                    }
                    else if (dName.Contains("mp9") || dName.Contains("mac10") || dName.Contains("mp7") ||
                             dName.Contains("mp5") || dName.Contains("ump45") || dName.Contains("p90") || dName.Contains("bizon"))
                    {
                        res.IsSmg = true;
                    }
                    else if (dName.Contains("xm1014") || dName.Contains("nova") || dName.Contains("mag7") || dName.Contains("sawedoff"))
                    {
                        res.IsShotgun = true;
                    }
                }
            }
        }

        return res;
    }

    public static string GetPrimaryWeaponDesignerName(CCSPlayerController bot)
    {
        var pawn = bot.PlayerPawn.Value;
        if (pawn?.WeaponServices?.MyWeapons == null) return "none";

        foreach (var handle in pawn.WeaponServices.MyWeapons)
        {
            var w = handle.Value;
            if (w != null && w.IsValid && !string.IsNullOrEmpty(w.DesignerName))
            {
                if (CombatAdapter.IsPrimaryWeapon(w.DesignerName))
                {
                    return w.DesignerName;
                }
            }
        }
        return "none";
    }

    public void ReconcileTeamWeaponsAndRoles(List<CCSPlayerController> teamBots, RoleManager roleManager, CsTeam team)
    {
        // Regra 7: Verifica se algum bot não-AWPer salvou ou pegou AWP.
        // Nunca deleta uma AWP salva sem substituição segura! Adapta formalmente o round_role e assigned_weapon_role.
        CCSPlayerController? savedAwpHolder = null;
        foreach (var bot in teamBots)
        {
            if (bot == null || !bot.IsValid) continue;
            if (HasSpecificWeapon(bot, "awp"))
            {
                savedAwpHolder = bot;
                break;
            }
        }

        var profileAwper = teamBots.FirstOrDefault(b => b != null && b.IsValid && roleManager.GetBotProfileRole(b.Slot) == BotRole.AWPer);

        if (savedAwpHolder != null && profileAwper != null && savedAwpHolder.Slot != profileAwper.Slot)
        {
            var prevHolderRole = roleManager.GetBotProfileRole(savedAwpHolder.Slot) ?? BotRole.Rotator;
            roleManager.ReconcileWeaponRoleOverride(
                savedAwpHolder.Slot,
                "weapon_awp",
                hasSavedAwp: true,
                teamAlreadyHasSavedAwpOnTeammate: false,
                couldNotAffordAwp: false);

            string profileAwperPrimary = GetPrimaryWeaponDesignerName(profileAwper);
            roleManager.ReconcileWeaponRoleOverride(
                profileAwper.Slot,
                profileAwperPrimary,
                hasSavedAwp: false,
                teamAlreadyHasSavedAwpOnTeammate: true,
                couldNotAffordAwp: (profileAwper.InGameMoneyServices?.Account ?? 0) < 4750);

            TelemetryLogger?.LogEvent("ROLE_RECONCILE",
                $"[{team}] {savedAwpHolder.PlayerName} manteve AWP salva (round_role=AWPer, pickup_override=true). {profileAwper.PlayerName} adaptado para {prevHolderRole} para evitar dupla AWP acidental.");
        }
        else
        {
            foreach (var bot in teamBots)
            {
                if (bot == null || !bot.IsValid) continue;
                var pRole = roleManager.GetBotProfileRole(bot.Slot) ?? BotRole.Rotator;
                string primary = GetPrimaryWeaponDesignerName(bot);
                bool hasAwp = primary.Contains("awp", StringComparison.OrdinalIgnoreCase);
                bool isFallbackRifle = pRole == BotRole.AWPer && !hasAwp && !string.Equals(primary, "none", StringComparison.OrdinalIgnoreCase);
                roleManager.ReconcileWeaponRoleOverride(
                    bot.Slot,
                    primary,
                    hasSavedAwp: hasAwp,
                    teamAlreadyHasSavedAwpOnTeammate: false,
                    couldNotAffordAwp: isFallbackRifle);
            }
        }
    }

    private void EnsureUtility(CCSPlayerController bot, string weaponName, int cost)
    {
        if (bot.InGameMoneyServices == null) return;
        string subName = weaponName.Replace("weapon_", "");
        if (!HasSpecificWeapon(bot, subName))
        {
            if (bot.InGameMoneyServices.Account >= cost)
            {
                int cashBefore = bot.InGameMoneyServices.Account;
                bot.InGameMoneyServices.Account -= cost;
                Utilities.SetStateChanged(bot, "CCSPlayerController", "m_pInGameMoneyServices");
                bot.GiveNamedItem(weaponName);
                TelemetryLogger?.LogEvent("ECONOMIA - ITEM",
                    $"{bot.PlayerName} comprou utilitária {weaponName} (-${cost}, saldo: ${cashBefore} -> ${bot.InGameMoneyServices.Account}) [motivo: loadout tático]");
                EquipBestWeapon(bot);
            }
        }
    }

    public bool DropWeaponForPlayer(
        CCSPlayerController player,
        string? requestedWeapon,
        List<CCSPlayerController> teamBots,
        string? requestId = null,
        bool isFinalRoundOfHalfOrMatch = false)
    {
        if (teamBots.Count == 0 || player == null || !player.IsValid || !player.PawnIsAlive) return false;

        string normalizedWeapon = CompetitiveDropPolicy.NormalizeRequestedWeapon(requestedWeapon, player.Team);
        string weaponDesigner = $"weapon_{normalizedWeapon}";
        float now = Server.CurrentTime;
        string effectiveReqId = !string.IsNullOrWhiteSpace(requestId)
            ? requestId
            : $"{player.Slot}:{normalizedWeapon}:{(int)(now / 1.5f)}";

        lock (_dropGate)
        {
            if (_handledDropRequestIds.Contains(effectiveReqId))
            {
                return false;
            }
            if (_pendingDropsByRequester.TryGetValue(player.Slot, out var inFlight) && (now - inFlight.CreatedAt) < 2.0f)
            {
                return false;
            }
        }

        bool requesterInBuyZone = player.PlayerPawn.Value?.InBuyZone ?? false;

        // Prioridade 1 (Competitivo Estrito): Se algum bot do time fisicamente já tem essa arma salva/recuperada (e ainda não precisa ou pode ceder)
        var ownedDonor = teamBots
            .Where(b => b.IsValid && b.PawnIsAlive && b.Slot != player.Slot && HasSpecificWeapon(b, normalizedWeapon))
            .OrderByDescending(b => b.InGameMoneyServices?.Account ?? 0)
            .FirstOrDefault();

        CCSPlayerController? selectedDonor = null;
        DropEligibilityResult? chosenEval = null;

        if (ownedDonor != null)
        {
            var evalOwned = CompetitiveDropPolicy.EvaluateDropEligibility(
                player.Team, requestedWeapon, IsBuyTimeEnded, requesterInBuyZone,
                ownedDonor.PlayerPawn.Value?.InBuyZone ?? true, donorPhysicallyOwnsWeapon: true,
                ownedDonor.InGameMoneyServices?.Account ?? 0, isFinalRoundOfHalfOrMatch);
            if (evalOwned.Allowed)
            {
                selectedDonor = ownedDonor;
                chosenEval = evalOwned;
            }
        }

        // Prioridade 2: Compra legal do lado dentro de BuyTime e BuyZone respeitando reserva competitiva ($2000 ou $0 em final de half)
        if (selectedDonor == null)
        {
            foreach (var candidate in teamBots
                         .Where(b => b.IsValid && b.PawnIsAlive && b.Slot != player.Slot && b.InGameMoneyServices != null)
                         .OrderByDescending(b => b.InGameMoneyServices?.Account ?? 0))
            {
                bool donorInBuyZone = candidate.PlayerPawn.Value?.InBuyZone ?? false;
                var eval = CompetitiveDropPolicy.EvaluateDropEligibility(
                    player.Team, requestedWeapon, IsBuyTimeEnded, requesterInBuyZone, donorInBuyZone,
                    donorPhysicallyOwnsWeapon: false, candidate.InGameMoneyServices!.Account, isFinalRoundOfHalfOrMatch);
                if (eval.Allowed)
                {
                    selectedDonor = candidate;
                    chosenEval = eval;
                    break;
                }
            }
        }

        if (selectedDonor == null || chosenEval == null)
        {
            return false;
        }

        int cost = chosenEval.Cost;
        int beforeCash = selectedDonor.InGameMoneyServices?.Account ?? 0;
        string? prevReceiverPrimary = CombatAdapter.IsPrimaryWeapon(weaponDesigner)
            ? GetPrimaryWeaponDesignerName(player)
            : string.Empty;
        if (!CombatAdapter.IsPrimaryWeapon(prevReceiverPrimary ?? string.Empty)) prevReceiverPrimary = null;

        var tx = DropTransactions.ExecuteTransaction(
            roundId: Math.Max(1, _ctSnapshot.RoundNumberInHalf),
            donorSlot: selectedDonor.Slot,
            receiverSlot: player.Slot,
            weaponDesignerName: weaponDesigner,
            cost: cost,
            donorCashBefore: beforeCash,
            transferOwnedOnly: chosenEval.TransferOwnedOnly,
            buyTimeEnded: IsBuyTimeEnded,
            donorAliveInBuyZone: selectedDonor.PawnIsAlive && (chosenEval.TransferOwnedOnly || (selectedDonor.PlayerPawn.Value?.InBuyZone ?? false)),
            receiverAliveInBuyZone: player.PawnIsAlive && (chosenEval.TransferOwnedOnly || requesterInBuyZone),
            receiverPreviousPrimary: prevReceiverPrimary,
            captureDonorWeaponToRestore: () => chosenEval.TransferOwnedOnly ? weaponDesigner : null,
            removeDonorWeaponIfTransfer: () => RemoveSpecificWeapon(selectedDonor, normalizedWeapon),
            removeReceiverPrimaryIfPrimary: () => RemovePrimaryWeapons(player),
            grantWeaponToReceiver: () => player.GiveNamedItem(weaponDesigner),
            verifyReceiverOwnsWeapon: () => HasSpecificWeapon(player, normalizedWeapon),
            commitDonorDebit: debit =>
            {
                if (selectedDonor.InGameMoneyServices != null)
                {
                    selectedDonor.InGameMoneyServices.Account -= debit;
                    Utilities.SetStateChanged(selectedDonor, "CCSPlayerController", "m_pInGameMoneyServices");
                }
            },
            restoreReceiverPreviousPrimary: prev => player.GiveNamedItem(prev),
            restoreDonorWeapon: wep => selectedDonor.GiveNamedItem(wep),
            explicitTransactionId: effectiveReqId);

        if (tx.State != DropTransactionState.Committed)
        {
            return false;
        }

        lock (_dropGate)
        {
            _handledDropRequestIds.Add(effectiveReqId);
        }

        TelemetryLogger?.LogEvent("ECONOMIA - ITEM",
            $"{selectedDonor.PlayerName} {(chosenEval.TransferOwnedOnly ? "transferiu" : "comprou e dropou")} {weaponDesigner} para {player.PlayerName} (tx={tx.TransactionId}, custo=${cost}, saldo doador=${beforeCash}->${tx.DonorCashAfter})");

        player.PrintToChat($" {ChatColors.Green}[CsBot Economy]{ChatColors.Default} {selectedDonor.PlayerName} {(chosenEval.TransferOwnedOnly ? "entregou" : "comprou e dropou")} {normalizedWeapon.ToUpper()} para você!");
        return true;
    }

    private static void RemoveSpecificWeapon(CCSPlayerController player, string weaponShortOrDesigner)
    {
        var weapons = player.PlayerPawn.Value?.WeaponServices?.MyWeapons;
        if (weapons == null) return;
        foreach (var handle in weapons)
        {
            var w = handle.Value;
            if (w != null && w.IsValid && !string.IsNullOrEmpty(w.DesignerName) &&
                w.DesignerName.Contains(weaponShortOrDesigner, StringComparison.OrdinalIgnoreCase))
            {
                w.Remove();
                break;
            }
        }
    }

    // Drop automático de AWP para o sniper designado da equipe (CORRIGIDO: == BotRole.AWPer e respeita limite de AWP no time)
    public void TryCoordinateTeamAwpDrop(List<CCSPlayerController> teamBots, RoleManager roleManager, CsTeam team)
    {
        // Se qualquer bot da equipe já possui uma AWP salva, não compra segunda AWP fora de Double AWP explícito
        int currentTeamAwps = teamBots.Count(b => b != null && b.IsValid && HasSpecificWeapon(b, "awp"));
        if (currentTeamAwps >= 1) return;

        var awpBot = teamBots.FirstOrDefault(b => b != null && b.IsValid && roleManager.GetBotRole(b) == BotRole.AWPer);
        if (awpBot == null || awpBot.InGameMoneyServices == null) return;

        if (HasValuablePrimaryWeapon(awpBot)) return;

        int awpBotMoney = awpBot.InGameMoneyServices.Account;
        if (awpBotMoney >= 4750) return; // Ele mesmo comprará no loop determinístico

        var donorBot = teamBots
            .Where(b => b != null && b.IsValid && b.Slot != awpBot.Slot && b.InGameMoneyServices != null && (b.InGameMoneyServices.Account - 4750) >= 2000)
            .OrderByDescending(b => b.InGameMoneyServices?.Account ?? 0)
            .FirstOrDefault();

        if (donorBot != null && donorBot.InGameMoneyServices != null)
        {
            int donorBefore = donorBot.InGameMoneyServices.Account;
            string prevWeapon = GetPrimaryWeaponDesignerName(awpBot);
            var tx = DropTransactions.ExecuteTransaction(
                roundId: Math.Max(1, _ctSnapshot.RoundNumberInHalf),
                donorSlot: donorBot.Slot,
                receiverSlot: awpBot.Slot,
                weaponDesignerName: "weapon_awp",
                cost: 4750,
                donorCashBefore: donorBefore,
                transferOwnedOnly: false,
                buyTimeEnded: IsBuyTimeEnded,
                donorAliveInBuyZone: donorBot.PawnIsAlive && (donorBot.PlayerPawn.Value?.InBuyZone ?? false),
                receiverAliveInBuyZone: awpBot.PawnIsAlive && (awpBot.PlayerPawn.Value?.InBuyZone ?? false),
                receiverPreviousPrimary: CombatAdapter.IsPrimaryWeapon(prevWeapon) ? prevWeapon : null,
                captureDonorWeaponToRestore: () => null,
                removeDonorWeaponIfTransfer: () => { },
                removeReceiverPrimaryIfPrimary: () => RemovePrimaryWeapons(awpBot),
                grantWeaponToReceiver: () => awpBot.GiveNamedItem("weapon_awp"),
                verifyReceiverOwnsWeapon: () => HasSpecificWeapon(awpBot, "awp"),
                commitDonorDebit: debit =>
                {
                    donorBot.InGameMoneyServices.Account -= debit;
                    Utilities.SetStateChanged(donorBot, "CCSPlayerController", "m_pInGameMoneyServices");
                },
                restoreReceiverPreviousPrimary: prev => awpBot.GiveNamedItem(prev),
                restoreDonorWeapon: _ => { });
            if (tx.State == DropTransactionState.Committed)
            {
                TelemetryLogger?.LogEvent("ECONOMIA - ITEM",
                    $"{donorBot.PlayerName} financiou weapon_awp para o AWPer {awpBot.PlayerName} (tx={tx.TransactionId}, arma anterior={prevWeapon}, custo=$4750, saldo doador=${donorBefore}->${tx.DonorCashAfter})");
                UtilityAndClockCoordinator.PrintTeamChat(team, donorBot.PlayerName, $"Comprei AWP pra você, {awpBot.PlayerName}! Destrói eles!");
            }
        }
    }

    public void TryCoordinateDoubleAwpSetup(
        List<CCSPlayerController> teamBots,
        RoleManager roleManager,
        TacticalPlan plan,
        CsTeam team)
    {
        if (team != CsTeam.CounterTerrorist || IsDoubleAwpActive) return;

        int existingAwps = teamBots.Count(b => b != null && b.IsValid && HasSpecificWeapon(b, "awp"));
        if (existingAwps >= Config.MaxDoubleAwpPerTeamCt)
        {
            IsDoubleAwpActive = true;
            return;
        }

        var anchorBot = teamBots.FirstOrDefault(b => b.IsValid && roleManager.GetBotRole(b) == BotRole.Anchor && !HasSpecificWeapon(b, "awp"))
                     ?? teamBots.FirstOrDefault(b => b.IsValid && roleManager.GetBotRole(b) == BotRole.Rotator && !HasSpecificWeapon(b, "awp"));

        if (anchorBot == null || anchorBot.InGameMoneyServices == null) return;

        bool hasAwp = HasSpecificWeapon(anchorBot, "awp");
        if (!hasAwp)
        {
            int botMoney = anchorBot.InGameMoneyServices.Account;
            if (botMoney >= 4750 && !HasValuablePrimaryWeapon(anchorBot))
            {
                DeliverItem(anchorBot, "weapon_awp", 4750, isPrimary: true, reason: "Double AWP CT Setup");
                hasAwp = HasSpecificWeapon(anchorBot, "awp");
            }
            else if (!HasValuablePrimaryWeapon(anchorBot))
            {
                var donorBot = teamBots
                    .Where(b => b.IsValid && b.Slot != anchorBot.Slot && b.InGameMoneyServices != null && (b.InGameMoneyServices.Account - 4750) >= 2500)
                    .OrderByDescending(b => b.InGameMoneyServices?.Account ?? 0)
                    .FirstOrDefault();

                if (donorBot != null && donorBot.InGameMoneyServices != null)
                {
                    int donorBefore = donorBot.InGameMoneyServices.Account;
                    string prevWep = GetPrimaryWeaponDesignerName(anchorBot);
                    var tx = DropTransactions.ExecuteTransaction(
                        roundId: Math.Max(1, _ctSnapshot.RoundNumberInHalf),
                        donorSlot: donorBot.Slot,
                        receiverSlot: anchorBot.Slot,
                        weaponDesignerName: "weapon_awp",
                        cost: 4750,
                        donorCashBefore: donorBefore,
                        transferOwnedOnly: false,
                        buyTimeEnded: IsBuyTimeEnded,
                        donorAliveInBuyZone: donorBot.PawnIsAlive && (donorBot.PlayerPawn.Value?.InBuyZone ?? false),
                        receiverAliveInBuyZone: anchorBot.PawnIsAlive && (anchorBot.PlayerPawn.Value?.InBuyZone ?? false),
                        receiverPreviousPrimary: CombatAdapter.IsPrimaryWeapon(prevWep) ? prevWep : null,
                        captureDonorWeaponToRestore: () => null,
                        removeDonorWeaponIfTransfer: () => { },
                        removeReceiverPrimaryIfPrimary: () => RemovePrimaryWeapons(anchorBot),
                        grantWeaponToReceiver: () => anchorBot.GiveNamedItem("weapon_awp"),
                        verifyReceiverOwnsWeapon: () => HasSpecificWeapon(anchorBot, "awp"),
                        commitDonorDebit: debit =>
                        {
                            donorBot.InGameMoneyServices.Account -= debit;
                            Utilities.SetStateChanged(donorBot, "CCSPlayerController", "m_pInGameMoneyServices");
                        },
                        restoreReceiverPreviousPrimary: prev => anchorBot.GiveNamedItem(prev),
                        restoreDonorWeapon: _ => { });
                    if (tx.State == DropTransactionState.Committed)
                    {
                        hasAwp = true;
                        TelemetryLogger?.LogEvent("ECONOMIA - ITEM",
                            $"{donorBot.PlayerName} financiou segunda AWP (Double AWP CT) para {anchorBot.PlayerName} (tx={tx.TransactionId}, anterior={prevWep}, custo=$4750, saldo doador=${donorBefore}->${tx.DonorCashAfter})");
                        UtilityAndClockCoordinator.PrintTeamChat(team, donorBot.PlayerName, $"Comprei a segunda AWP pra você, {anchorBot.PlayerName}! Double AWP no setup!");
                    }
                }
            }
        }

        if (hasAwp)
        {
            IsDoubleAwpActive = true;
            roleManager.ConfigureDoubleAwpSetup(anchorBot, plan);
            UtilityAndClockCoordinator.PrintTeamChat(team, "IGL", "Economia alta! Vamos de DOUBLE AWP, domina as pontas!");
        }
    }

    /// <summary>
    /// Decisão pura de compra individual respeitando economia coletiva, papel, estratégia e recursos futuros (Ajuste A).
    /// Impede que um bot com dinheiro alto quebre FULL_ECO coletivo e permite que suportes priorizem utilitárias críticas.
    /// </summary>
    public static (BuyState EffectiveBuy, bool SupportPrioritizesEssentialUtility, int MaxSafeSpend) EvaluateCollectiveBuyDecision(
        BuyState teamBuyState,
        int botCash,
        BotRole role,
        bool teamNeedsEssentialSmokeOrFlash,
        bool botAlreadyHasPrimary,
        CsBotManager.Utility.TacticalUtilityTuningConfig? tuning = null)
    {
        var t = tuning ?? CsBotManager.Utility.TacticalUtilityTuningConfig.Default;

        if (teamBuyState == BuyState.FULL_ECO)
        {
            // Em FULL_ECO coletivo, preserva caixa para o próximo FULL_BUY: no máximo gasta excedente acima da reserva.
            int surplus = Math.Max(0, botCash - t.CollectiveEcoIndividualReserveFloor);
            return (surplus >= 300 && teamNeedsEssentialSmokeOrFlash ? BuyState.LIGHT_BUY : BuyState.FULL_ECO,
                    teamNeedsEssentialSmokeOrFlash && surplus >= 300,
                    surplus);
        }

        if (teamBuyState == BuyState.FULL_BUY || teamBuyState == BuyState.SAVE_WITH_WEAPONS)
        {
            bool supportUtilFirst = role is BotRole.Rotator or BotRole.Anchor && teamNeedsEssentialSmokeOrFlash && (botAlreadyHasPrimary || botCash >= 3400);
            return (teamBuyState, supportUtilFirst, botCash);
        }

        if (teamBuyState == BuyState.FORCE_BUY || teamBuyState == BuyState.HALF_BUY)
        {
            bool supportUtilFirst = role is BotRole.Rotator or BotRole.Anchor && teamNeedsEssentialSmokeOrFlash && botCash >= t.ForceBuySmokeBudgetFloor;
            return (teamBuyState, supportUtilFirst, botCash);
        }

        return (teamBuyState, teamNeedsEssentialSmokeOrFlash && botCash >= 1500, botCash);
    }

    public void TryCoordinateTeamRifleDrops(
        List<CCSPlayerController> bots,
        BuyState buyState,
        CsTeam team,
        RoleManager roleManager,
        BotLocomotionDriver? locomotionDriver = null)
    {
        if (buyState != BuyState.FULL_BUY || IsBuyTimeEnded) return;
        bool isCt = team == CsTeam.CounterTerrorist;
        string rifleName = isCt ? "weapon_m4a1_silencer" : "weapon_ak47";
        int rifleCost = isCt ? 2900 : 2700;
        int minReserve = CsBotManager.Utility.TacticalUtilityTuningConfig.Default.RifleDropDonorMinReserve;

        var needyBots = bots
            .Where(b => b != null && b.IsValid && b.IsBot && b.PawnIsAlive && b.InGameMoneyServices != null &&
                        !HasValuablePrimaryWeapon(b) && b.InGameMoneyServices.Account < (isCt ? 2050 : 1800))
            .OrderBy(b => roleManager.GetBotRole(b) == BotRole.EntryFragger ? 0 : 1)
            .ToList();

        foreach (var needy in needyBots)
        {
            var donor = bots
                .Where(d => d != null && d.IsValid && d.IsBot && d.PawnIsAlive && d.Slot != needy.Slot &&
                            d.InGameMoneyServices != null &&
                            HasValuablePrimaryWeapon(d) &&
                            (d.InGameMoneyServices.Account - rifleCost) >= minReserve)
                .OrderByDescending(d => d.InGameMoneyServices!.Account)
                .FirstOrDefault();
            if (donor == null || donor.InGameMoneyServices == null) break;

            var eval = CompetitiveDropPolicy.EvaluateDropEligibility(
                team, rifleName, IsBuyTimeEnded,
                needy.PlayerPawn.Value?.InBuyZone ?? false,
                donor.PlayerPawn.Value?.InBuyZone ?? false,
                donorPhysicallyOwnsWeapon: false,
                donor.InGameMoneyServices.Account,
                isFinalRoundOfHalfOrMatch: false);
            if (!eval.Allowed) continue;

            int donorBefore = donor.InGameMoneyServices.Account;
            string prevNeedyPrimary = GetPrimaryWeaponDesignerName(needy);
            var tx = DropTransactions.ExecuteTransaction(
                roundId: Math.Max(1, _ctSnapshot.RoundNumberInHalf),
                donorSlot: donor.Slot,
                receiverSlot: needy.Slot,
                weaponDesignerName: rifleName,
                cost: rifleCost,
                donorCashBefore: donorBefore,
                transferOwnedOnly: false,
                buyTimeEnded: IsBuyTimeEnded,
                donorAliveInBuyZone: donor.PawnIsAlive && (donor.PlayerPawn.Value?.InBuyZone ?? false),
                receiverAliveInBuyZone: needy.PawnIsAlive && (needy.PlayerPawn.Value?.InBuyZone ?? false),
                receiverPreviousPrimary: CombatAdapter.IsPrimaryWeapon(prevNeedyPrimary) ? prevNeedyPrimary : null,
                captureDonorWeaponToRestore: () => null,
                removeDonorWeaponIfTransfer: () => { },
                removeReceiverPrimaryIfPrimary: () => RemovePrimaryWeapons(needy),
                grantWeaponToReceiver: () => needy.GiveNamedItem(rifleName),
                verifyReceiverOwnsWeapon: () => HasSpecificWeapon(needy, rifleName.Replace("weapon_", "")),
                commitDonorDebit: debit =>
                {
                    donor.InGameMoneyServices.Account -= debit;
                    Utilities.SetStateChanged(donor, "CCSPlayerController", "m_pInGameMoneyServices");
                },
                restoreReceiverPreviousPrimary: prev => needy.GiveNamedItem(prev),
                restoreDonorWeapon: _ => { });
            if (tx.State != DropTransactionState.Committed) continue;

            if (locomotionDriver != null) locomotionDriver.ForceEquipBestFirearm(needy, "ECONOMY_MANAGER_DROP_COORDINATION", authorizationChecked: false);
            else EquipBestWeapon(needy);

            TelemetryLogger?.LogEvent("ECONOMIA - ITEM",
                $"[DropColetivo] {donor.PlayerName} comprou {rifleName} para {needy.PlayerName} (tx={tx.TransactionId}, -${rifleCost}, saldo=${donorBefore}->${tx.DonorCashAfter}).");
            UtilityAndClockCoordinator.PrintTeamChat(team, donor.PlayerName, $"Dropei {rifleName.Replace("weapon_", "").ToUpper()} pra você, {needy.PlayerName}!");
        }
    }

    public void ExecuteDeterministicBuys(
        List<CCSPlayerController> bots,
        BuyState buyState,
        CsTeam team,
        RoleManager roleManager,
        TacticalPlan plan,
        BotLocomotionDriver? locomotionDriver = null)
    {
        bool isCt = team == CsTeam.CounterTerrorist;
        var snap = GetTeamSnapshot(team);

        // Primeiro reconcilia armas salvas (ex.: AWP salva por não-AWPer) sem nunca deletar AWP gratuitamente
        ReconcileTeamWeaponsAndRoles(bots, roleManager, team);

        if (buyState == BuyState.FULL_BUY)
        {
            TryCoordinateTeamAwpDrop(bots, roleManager, team);
            if (isCt && snap.AverageCashBeforeBuy >= 7500 && _random.Next(100) < 35)
            {
                TryCoordinateDoubleAwpSetup(bots, roleManager, plan, team);
            }
        }

        foreach (var bot in bots)
        {
            if (!bot.IsValid || !bot.IsBot || bot.InGameMoneyServices == null) continue;

            var role = roleManager.GetBotRole(bot) ?? BotRole.Rotator;
            int botMoney = bot.InGameMoneyServices.Account;
            bool alreadyHasPrimary = HasValuablePrimaryWeapon(bot);

            if (buyState == BuyState.PISTOL_ROUND || snap.PistolRound)
            {
                // Round pistol: compra colete leve ($650) ou utilitárias/kit conforme a função
                if (isCt && role == BotRole.Anchor && bot.InGameMoneyServices.Account >= 400)
                {
                    DeliverDefuser(bot, cost: 400);
                    EnsureUtility(bot, "weapon_smokegrenade", 300);
                }
                else if (bot.InGameMoneyServices.Account >= 650)
                {
                    DeliverArmor(bot, helmet: false, cost: 650);
                }
                if (bot.InGameMoneyServices.Account >= 200)
                {
                    EnsureUtility(bot, "weapon_flashbang", 200);
                }

                if (locomotionDriver != null)
                    locomotionDriver.ForceEquipBestFirearm(bot, "ECONOMY_MANAGER_TEAM_BUY", authorizationChecked: false);
                else
                    EquipBestWeapon(bot);
                continue;
            }

            // Frente B (Ajuste A): compra coletiva sem quebrar FULL_ECO e com suporte priorizando utilitárias essenciais do plano.
            int currentSmokes = bots.Count(b => b != null && b.IsValid && HasSpecificWeapon(b, "smokegrenade"));
            int currentFlashes = bots.Count(b => b != null && b.IsValid && HasSpecificWeapon(b, "flashbang"));
            bool needsEssentialSmokeOrFlash = currentSmokes < 2 || currentFlashes < 2;
            plan.TryGetOrderForBot(bot.Slot, role, out var botOrder);
            var reqUtils = botOrder?.RequiredUtilities ?? new List<string>();

            var (effectiveBuy, supportUtilFirst, maxSafeSpend) = EvaluateCollectiveBuyDecision(
                buyState, botMoney, role, needsEssentialSmokeOrFlash, alreadyHasPrimary);

            if (supportUtilFirst && maxSafeSpend >= 500)
            {
                if (reqUtils.Any(u => u.Contains("smoke", StringComparison.OrdinalIgnoreCase)) || currentSmokes < 2)
                {
                    EnsureUtility(bot, "weapon_smokegrenade", 300);
                }
                if (reqUtils.Any(u => u.Contains("flash", StringComparison.OrdinalIgnoreCase)) || currentFlashes < 2)
                {
                    EnsureUtility(bot, "weapon_flashbang", 200);
                }
            }

            switch (effectiveBuy)
            {
                case BuyState.FULL_BUY:
                case BuyState.SAVE_WITH_WEAPONS:
                    DeliverArmor(bot, helmet: true, cost: 1000);
                    if (isCt) DeliverDefuser(bot, cost: 400);

                    int currentTeamAwps = bots.Count(b => b != null && b.IsValid && HasSpecificWeapon(b, "awp"));
                    int maxAllowedAwps = isCt && IsDoubleAwpActive ? Config.MaxDoubleAwpPerTeamCt : Config.MaxStandardAwpPerTeam;

                    if (role == BotRole.AWPer)
                    {
                        if (bot.InGameMoneyServices.Account >= 4750 && !HasSpecificWeapon(bot, "awp") && currentTeamAwps < maxAllowedAwps)
                        {
                            DeliverItem(bot, "weapon_awp", 4750, isPrimary: true, locomotionDriver, reason: "Primary AWPer FullBuy");
                        }
                        else if (!alreadyHasPrimary)
                        {
                            string rifle = isCt ? "weapon_m4a1_silencer" : "weapon_ak47";
                            int cost = isCt ? 2900 : 2700;
                            if (bot.InGameMoneyServices.Account >= cost)
                            {
                                DeliverItem(bot, rifle, cost, isPrimary: true, locomotionDriver, reason: "AWPer Rifle Fallback");
                            }
                            else if (bot.InGameMoneyServices.Account >= (isCt ? 2050 : 1800))
                            {
                                DeliverItem(bot, isCt ? "weapon_famas" : "weapon_galilar", isCt ? 2050 : 1800, isPrimary: true, locomotionDriver, reason: "AWPer Tier2 Rifle Fallback");
                            }
                        }
                    }
                    else if (!alreadyHasPrimary)
                    {
                        if (isCt)
                        {
                            if (bot.InGameMoneyServices.Account >= 2900)
                            {
                                DeliverItem(bot, "weapon_m4a1_silencer", 2900, isPrimary: true, locomotionDriver, reason: $"FullBuy CT ({role})");
                            }
                            else if (bot.InGameMoneyServices.Account >= 2050)
                            {
                                DeliverItem(bot, "weapon_famas", 2050, isPrimary: true, locomotionDriver, reason: $"FullBuy CT Tier2 ({role})");
                            }
                        }
                        else // TR
                        {
                            if (bot.InGameMoneyServices.Account >= 2700)
                            {
                                DeliverItem(bot, "weapon_ak47", 2700, isPrimary: true, locomotionDriver, reason: $"FullBuy TR ({role})");
                            }
                            else if (bot.InGameMoneyServices.Account >= 1800)
                            {
                                DeliverItem(bot, "weapon_galilar", 1800, isPrimary: true, locomotionDriver, reason: $"FullBuy TR Tier2 ({role})");
                            }
                        }
                    }

                    EnsureUtility(bot, "weapon_smokegrenade", 300);
                    EnsureUtility(bot, "weapon_flashbang", 200);
                    if (role == BotRole.EntryFragger || role == BotRole.Anchor || role == BotRole.AWPer)
                    {
                        EnsureUtility(bot, isCt ? "weapon_incgrenade" : "weapon_molotov", isCt ? 600 : 400);
                    }
                    else
                    {
                        EnsureUtility(bot, "weapon_hegrenade", 300);
                    }
                    break;

                case BuyState.FORCE_BUY:
                    DeliverArmor(bot, helmet: false, cost: 650);

                    if (!alreadyHasPrimary)
                    {
                        if (isCt)
                        {
                            if (bot.InGameMoneyServices.Account >= 2050)
                            {
                                DeliverItem(bot, "weapon_famas", 2050, isPrimary: true, locomotionDriver, reason: $"ForceBuy CT ({role})");
                            }
                            else if (bot.InGameMoneyServices.Account >= 1250)
                            {
                                DeliverItem(bot, "weapon_mp9", 1250, isPrimary: true, locomotionDriver, reason: $"ForceBuy CT SMG ({role})");
                            }
                            else if (bot.InGameMoneyServices.Account >= 700)
                            {
                                DeliverItem(bot, "weapon_deagle", 700, isPrimary: false, locomotionDriver, reason: $"ForceBuy CT Pistol ({role})");
                            }
                        }
                        else // TR
                        {
                            if (bot.InGameMoneyServices.Account >= 1800)
                            {
                                DeliverItem(bot, "weapon_galilar", 1800, isPrimary: true, locomotionDriver, reason: $"ForceBuy TR ({role})");
                            }
                            else if (bot.InGameMoneyServices.Account >= 1050)
                            {
                                DeliverItem(bot, "weapon_mac10", 1050, isPrimary: true, locomotionDriver, reason: $"ForceBuy TR SMG ({role})");
                            }
                            else if (bot.InGameMoneyServices.Account >= 700)
                            {
                                DeliverItem(bot, "weapon_deagle", 700, isPrimary: false, locomotionDriver, reason: $"ForceBuy TR Pistol ({role})");
                            }
                        }
                    }

                    EnsureUtility(bot, "weapon_flashbang", 200);
                    if (currentSmokes < 2 && bot.InGameMoneyServices.Account >= 1000)
                    {
                        EnsureUtility(bot, "weapon_smokegrenade", 300);
                    }
                    break;

                case BuyState.HALF_BUY:
                case BuyState.LIGHT_BUY:
                    if (botMoney >= 2500 && maxSafeSpend >= 1700)
                    {
                        DeliverArmor(bot, helmet: false, cost: 650);
                        if (!alreadyHasPrimary)
                        {
                            if (isCt && bot.InGameMoneyServices.Account >= 1250)
                                DeliverItem(bot, "weapon_mp9", 1250, isPrimary: true, locomotionDriver, reason: "HalfBuy CT SMG");
                            else if (!isCt && bot.InGameMoneyServices.Account >= 1050)
                                DeliverItem(bot, "weapon_mac10", 1050, isPrimary: true, locomotionDriver, reason: "HalfBuy TR SMG");
                        }
                        if (currentSmokes < 2 && bot.InGameMoneyServices.Account >= 500)
                        {
                            EnsureUtility(bot, "weapon_smokegrenade", 300);
                        }
                    }
                    else if (maxSafeSpend >= 700 && botMoney >= 1200)
                    {
                        if (bot.InGameMoneyServices.Account >= 700)
                            DeliverItem(bot, "weapon_deagle", 700, isPrimary: false, locomotionDriver, reason: "LightBuy Deagle");
                    }
                    break;

                case BuyState.FULL_ECO:
                default:
                    locomotionDriver?.BotApi?.SetBuySkip(bot.Slot);
                    break;
            }

            if (locomotionDriver != null)
            {
                locomotionDriver.ForceEquipBestFirearm(bot, "ECONOMY_MANAGER_TEAM_BUY", authorizationChecked: false);
            }
            else
            {
                EquipBestWeapon(bot);
            }
        }

        // Reconcilia novamente os papéis finais pós-compra, coordena drops coletivos de rifle e consolida o snapshot econômico
        if (buyState == BuyState.FULL_BUY)
        {
            TryCoordinateTeamRifleDrops(bots, buyState, team, roleManager, locomotionDriver);
        }
        ReconcileTeamWeaponsAndRoles(bots, roleManager, team);
        ConsolidatePostBuySnapshot(bots, team);
    }

    private void DeliverArmor(CCSPlayerController bot, bool helmet, int cost)
    {
        if (bot == null || !bot.IsValid || bot.InGameMoneyServices == null) return;
        var pawn = bot.PlayerPawn.Value;
        if (pawn == null) return;
        var itemServices = pawn.ItemServices as CCSPlayer_ItemServices;

        if (pawn.ArmorValue >= 100 && (!helmet || (itemServices?.HasHelmet ?? false))) return;

        if (bot.InGameMoneyServices.Account >= cost)
        {
            int cashBefore = bot.InGameMoneyServices.Account;
            string item = helmet ? "item_assaultsuit" : "item_kevlar";
            bot.InGameMoneyServices.Account -= cost;
            Utilities.SetStateChanged(bot, "CCSPlayerController", "m_pInGameMoneyServices");
            bot.GiveNamedItem(item);
            TelemetryLogger?.LogEvent("ECONOMIA - ITEM",
                $"{bot.PlayerName} recebeu {item} (-${cost}, saldo: ${cashBefore} -> ${bot.InGameMoneyServices.Account})");
        }
    }

    private void DeliverDefuser(CCSPlayerController bot, int cost = 400)
    {
        if (bot == null || !bot.IsValid || bot.InGameMoneyServices == null) return;
        var pawn = bot.PlayerPawn.Value;
        if (pawn == null) return;
        var itemServices = pawn.ItemServices as CCSPlayer_ItemServices;
        if (itemServices?.HasDefuser ?? false) return;

        if (bot.InGameMoneyServices.Account >= cost)
        {
            int cashBefore = bot.InGameMoneyServices.Account;
            bot.InGameMoneyServices.Account -= cost;
            Utilities.SetStateChanged(bot, "CCSPlayerController", "m_pInGameMoneyServices");
            bot.GiveNamedItem("item_defuser");
            TelemetryLogger?.LogEvent("ECONOMIA - ITEM",
                $"{bot.PlayerName} recebeu item_defuser (-${cost}, saldo: ${cashBefore} -> ${bot.InGameMoneyServices.Account})");
        }
    }

    private void DeliverItem(
        CCSPlayerController bot,
        string itemName,
        int cost,
        bool isPrimary = false,
        BotLocomotionDriver? locomotionDriver = null,
        string reason = "DeterministicBuy")
    {
        if (bot == null || !bot.IsValid || bot.InGameMoneyServices == null) return;
        if (bot.InGameMoneyServices.Account < cost) return;

        string prevPrimary = GetPrimaryWeaponDesignerName(bot);
        if (isPrimary)
        {
            // Proteção explícita: jamais substitui uma AWP salva por rifle comum!
            if (prevPrimary.Contains("awp", StringComparison.OrdinalIgnoreCase) && !itemName.Contains("awp", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            RemovePrimaryWeapons(bot);
        }

        int cashBefore = bot.InGameMoneyServices.Account;
        bot.InGameMoneyServices.Account -= cost;
        Utilities.SetStateChanged(bot, "CCSPlayerController", "m_pInGameMoneyServices");
        bot.GiveNamedItem(itemName);

        TelemetryLogger?.LogEvent("ECONOMIA - ITEM",
            $"{bot.PlayerName} adquiriu {itemName} (anterior={prevPrimary}, custo=${cost}, saldo=${cashBefore}->${bot.InGameMoneyServices.Account}, motivo={reason})");

        if (locomotionDriver != null)
        {
            locomotionDriver.ForceEquipBestFirearm(bot, "ECONOMY_MANAGER_TEAM_BUY", authorizationChecked: false);
        }
        else
        {
            EquipBestWeapon(bot);
        }
    }

    public static bool IsValuableFirearm(string? weaponDesignerName)
    {
        return CombatAdapter.IsPrimaryWeapon(weaponDesignerName);
    }

    public BuyState DetermineBuyStateFromSnapshot(TeamEconomySnapshot snap, int roundNumber, int lossBonus, CsTeam team, MatchLifecyclePhase phase = MatchLifecyclePhase.Regulation_Half1)
    {
        int avg = snap.AverageCashBeforeBuy > 0 ? snap.AverageCashBeforeBuy : (snap.CashBeforeBuy > 0 ? snap.CashBeforeBuy / Math.Max(1, snap.LivingPlayers) : 0);
        return DeterminePreBuyIntent(team, roundNumber, avg, lossBonus, snap.SavedWeaponCount, snap.EquipmentValueBeforeBuy);
    }

    public static bool HasValuablePrimaryWeapon(CCSPlayerController bot)
    {
        var pawn = bot.PlayerPawn.Value;
        if (pawn == null || pawn.WeaponServices == null) return false;

        foreach (var handle in pawn.WeaponServices.MyWeapons)
        {
            var weapon = handle.Value;
            if (weapon != null && weapon.IsValid && !string.IsNullOrEmpty(weapon.DesignerName))
            {
                string name = weapon.DesignerName.ToLowerInvariant();
                if (name.Contains("awp") || name.Contains("ak47") || name.Contains("m4a1") || name.Contains("m4a4") ||
                    name.Contains("ssg08") || name.Contains("galilar") || name.Contains("famas") || name.Contains("aug") || name.Contains("sg553"))
                {
                    return true;
                }
            }
        }
        return false;
    }

    public bool HasTier1PrimaryWeapon(CCSPlayerController bot)
    {
        var pawn = bot.PlayerPawn.Value;
        if (pawn == null || pawn.WeaponServices == null) return false;

        foreach (var handle in pawn.WeaponServices.MyWeapons)
        {
            var weapon = handle.Value;
            if (weapon != null && weapon.IsValid && !string.IsNullOrEmpty(weapon.DesignerName))
            {
                string name = weapon.DesignerName.ToLowerInvariant();
                if (name.Contains("awp") || name.Contains("ak47") || name.Contains("m4a1"))
                {
                    return true;
                }
            }
        }
        return false;
    }

    public bool HasSpecificWeapon(CCSPlayerController bot, string weaponSubName)
    {
        var pawn = bot.PlayerPawn.Value;
        if (pawn == null || pawn.WeaponServices == null) return false;

        foreach (var handle in pawn.WeaponServices.MyWeapons)
        {
            var weapon = handle.Value;
            if (weapon != null && weapon.IsValid && !string.IsNullOrEmpty(weapon.DesignerName))
            {
                if (weapon.DesignerName.Contains(weaponSubName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        return false;
    }

    // =========================================================================
    // DISCIPLINA DA C4 NO FREEZE TIME
    // =========================================================================
    public void EnforceC4Discipline(List<CCSPlayerController> trBots, CCSPlayerController? human, RoleManager roleManager)
    {
        if (human != null && human.IsValid && BotLocomotionDriver.HasC4(human))
        {
            return;
        }

        var c4Bot = trBots.FirstOrDefault(b => b.IsValid && b.PawnIsAlive && BotLocomotionDriver.HasC4(b));
        if (c4Bot == null) return;

        var role = roleManager.GetBotRole(c4Bot);
        if (role == BotRole.EntryFragger || role == BotRole.Anchor)
        {
            var receiverBot = trBots.FirstOrDefault(b => b.Slot != c4Bot.Slot && b.PawnIsAlive && roleManager.GetBotRole(b) == BotRole.Rotator)
                           ?? trBots.FirstOrDefault(b => b.Slot != c4Bot.Slot && b.PawnIsAlive && roleManager.GetBotRole(b) == BotRole.AWPer)
                           ?? trBots.FirstOrDefault(b => b.Slot != c4Bot.Slot && b.PawnIsAlive);

            if (receiverBot != null)
            {
                var pawn = c4Bot.PlayerPawn.Value;
                bool c4Removed = false;
                if (pawn?.WeaponServices?.MyWeapons != null)
                {
                    foreach (var handle in pawn.WeaponServices.MyWeapons)
                    {
                        var w = handle.Value;
                        if (w != null && w.IsValid && !string.IsNullOrEmpty(w.DesignerName) && w.DesignerName.Contains("c4", StringComparison.OrdinalIgnoreCase))
                        {
                            w.Remove();
                            c4Removed = true;
                            break;
                        }
                    }
                }

                if (c4Removed && !BotLocomotionDriver.HasC4(receiverBot))
                {
                    receiverBot.GiveNamedItem("weapon_c4");
                    TelemetryLogger?.LogEvent("ECONOMIA - ITEM",
                        $"Transferência de C4 no FreezeTime: {c4Bot.PlayerName} ({role}) -> {receiverBot.PlayerName} ({roleManager.GetBotRole(receiverBot)})");
                    UtilityAndClockCoordinator.PrintTeamChatAndRadio(
                        c4Bot,
                        CsTeam.Terrorist,
                        c4Bot.PlayerName,
                        $"Passei a C4 pro suporte ({receiverBot.PlayerName}) pra eu abrir espaço na frente!",
                        "affirmative");
                }
            }
        }
    }

    public static Func<int, bool>? ExternalWeaponWriteAllowedCheck { get; set; }

    public static void EquipBestWeapon(CCSPlayerController bot, Func<int, bool>? canSwitchNow = null)
    {
        if (bot == null || !bot.IsValid || !bot.PawnIsAlive) return;
        var guard = canSwitchNow ?? ExternalWeaponWriteAllowedCheck;
        if (guard != null && !guard(bot.Slot)) return;

        bool hasPrimary = HasValuablePrimaryWeapon(bot);
        if (hasPrimary)
        {
            bot.ExecuteClientCommand("slot1");
        }
        else
        {
            bot.ExecuteClientCommand("slot2");
        }

        Server.NextFrame(() =>
        {
            if (!bot.IsValid || !bot.PawnIsAlive) return;
            if (guard != null && !guard(bot.Slot)) return;
            var pawn = bot.PlayerPawn.Value;
            var active = pawn?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? "";
            if (string.IsNullOrEmpty(active) || active.Contains("none", StringComparison.OrdinalIgnoreCase) || BotLocomotionDriver.IsGrenadeWeapon(active))
            {
                bot.ExecuteClientCommand("slot2");
            }
        });
    }

    public static void RemovePrimaryWeapons(CCSPlayerController player)
    {
        if (player == null || !player.IsValid) return;
        var pawn = player.PlayerPawn.Value;
        if (pawn?.WeaponServices?.MyWeapons == null) return;

        foreach (var handle in pawn.WeaponServices.MyWeapons)
        {
            var w = handle.Value;
            if (w != null && w.IsValid && !string.IsNullOrEmpty(w.DesignerName))
            {
                if (CombatAdapter.IsPrimaryWeapon(w.DesignerName))
                {
                    w.Remove();
                }
            }
        }
        EquipBestWeapon(player);
    }

    public void PerformPostRoundLooting(List<CCSPlayerController> aliveBots, BotLocomotionDriver locomotionDriver)
    {
        var groundWeapons = Utilities.FindAllEntitiesByDesignerName<CBasePlayerWeapon>("weapon_ak47")
            .Concat(Utilities.FindAllEntitiesByDesignerName<CBasePlayerWeapon>("weapon_m4a1_silencer"))
            .Concat(Utilities.FindAllEntitiesByDesignerName<CBasePlayerWeapon>("weapon_m4a1"))
            .Concat(Utilities.FindAllEntitiesByDesignerName<CBasePlayerWeapon>("weapon_awp"))
            .Where(w => w.IsValid && (w.OwnerEntity == null || !w.OwnerEntity.IsValid) && w.AbsOrigin != null)
            .ToList();

        if (groundWeapons.Count == 0) return;

        foreach (var bot in aliveBots)
        {
            if (!bot.IsValid || !bot.PawnIsAlive || bot.PlayerPawn.Value == null || bot.PlayerPawn.Value.AbsOrigin == null) continue;

            if (HasTier1PrimaryWeapon(bot)) continue;

            var botPos = bot.PlayerPawn.Value.AbsOrigin;

            var bestWeapon = groundWeapons
                .Where(w => w.IsValid && w.AbsOrigin != null)
                .OrderBy(w => (w.AbsOrigin! - botPos).Length())
                .FirstOrDefault();

            if (bestWeapon == null) continue;

            var weaponPos = bestWeapon.AbsOrigin;
            if (weaponPos == null) continue;

            float dist = (weaponPos - botPos).Length();
            if (dist > 600.0f) continue;

            groundWeapons.Remove(bestWeapon);

            string designer = bestWeapon.DesignerName;
            string cleanName = designer switch
            {
                "weapon_ak47" => "AK-47",
                "weapon_m4a1_silencer" => "M4A1-S",
                "weapon_m4a1" => "M4A4",
                "weapon_awp" => "AWP",
                _ => "arma superior"
            };

            if (dist <= 140.0f)
            {
                string prevWep = GetPrimaryWeaponDesignerName(bot);
                RemovePrimaryWeapons(bot);
                if (bestWeapon.IsValid) bestWeapon.Remove();
                bot.GiveNamedItem(designer);
                TelemetryLogger?.LogEvent("ECONOMIA - ITEM",
                    $"{bot.PlayerName} coletou {designer} do chão pós-round (anterior={prevWep})");

                UtilityAndClockCoordinator.PrintTeamChatAndRadio(
                    bot,
                    bot.Team,
                    bot.PlayerName,
                    $"Peguei uma {cleanName} do chão pro próximo round!",
                    "cheer");
            }
            else
            {
                locomotionDriver.NavigateToPosition(bot, weaponPos.X, weaponPos.Y, weaponPos.Z, hurry: true);
                Server.NextFrame(() =>
                {
                    if (bot.IsValid && bot.PawnIsAlive && bestWeapon.IsValid)
                    {
                        string prevWep = GetPrimaryWeaponDesignerName(bot);
                        RemovePrimaryWeapons(bot);
                        bestWeapon.Remove();
                        bot.GiveNamedItem(designer);
                        TelemetryLogger?.LogEvent("ECONOMIA - ITEM",
                            $"{bot.PlayerName} coletou {designer} do chão pós-round (anterior={prevWep})");
                        UtilityAndClockCoordinator.PrintTeamChatAndRadio(
                            bot,
                            bot.Team,
                            bot.PlayerName,
                            $"Peguei uma {cleanName} do chão pro próximo round!",
                            "cheer");
                    }
                });
            }
        }
    }
}
