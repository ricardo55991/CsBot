using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager.Domain;

public sealed record HumanCtPositionOption(string Key, string Label, string CanonicalSector, string Group);

public sealed record HumanPositionResolution(
    string Mode,
    string LockedKey,
    string LockedLabel,
    string AssignedSector,
    string Detail);

/// <summary>
/// Política determinística de posição CT do jogador humano (Automático vs Posição Fixa em 2-1-2).
/// Em rounds de STACK/GAMBLE (ex.: CT_ECO_STACK_GAMBLE_A/B), a tática do round NÃO é bloqueada nem alterada:
/// o modo vira "tactic_override" apenas naquele round e a preferência fixa retorna na próxima formação equilibrada.
/// </summary>
public static class HumanCtPositionPolicy
{
    public const string AutoKey = "auto";
    public const string AutoLabel = "Automático";

    public static readonly IReadOnlyList<HumanCtPositionOption> CtOptions = new List<HumanCtPositionOption>
    {
        new(AutoKey, AutoLabel, "", "Geral"),
        new("a_ramp", "Rampa A", "A", "A"),
        new("a_palace", "Palácio A", "A", "A"),
        new("a_ticket", "Ticket / CT", "A", "A"),
        new("a_stairs_jungle", "Escadas / Jungle", "A", "A"),
        new("mid_window", "Janela / Meio", "Mid", "Mid"),
        new("mid_connector", "Conector", "Mid", "Mid"),
        new("mid_short", "Short / Catwalk", "Mid", "Mid"),
        new("b_van_apps", "Van / Tapete B", "B", "B"),
        new("b_market", "Mercado / B", "B", "B")
    };

    public static bool TryResolveOption(string? raw, out HumanCtPositionOption option)
    {
        option = CtOptions[0];
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string norm = raw.Trim().ToLowerInvariant();
        if (norm is "auto" or "automatico" or "automático" or "clear" or "reset" or "livre" or "none")
        {
            option = CtOptions[0];
            return true;
        }

        var exact = CtOptions.FirstOrDefault(o =>
            string.Equals(o.Key, norm, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(o.Label, raw.Trim(), StringComparison.OrdinalIgnoreCase));
        if (exact != null)
        {
            option = exact;
            return true;
        }

        // Aliases naturais (chat/voz/UI)
        string key = norm switch
        {
            var s when s.Contains("rampa") || s.Contains("ramp") => "a_ramp",
            var s when s.Contains("palacio") || s.Contains("palácio") || s.Contains("palace") => "a_palace",
            var s when s.Contains("ticket") || s.Contains("ct spawn") => "a_ticket",
            var s when s.Contains("escada") || s.Contains("jungle") || s.Contains("stairs") => "a_stairs_jungle",
            var s when s.Contains("janela") || s.Contains("window") || s.Contains("meio") || s == "mid" => "mid_window",
            var s when s.Contains("conector") || s.Contains("connector") => "mid_connector",
            var s when s.Contains("short") || s.Contains("catwalk") || s.Contains("varanda") => "mid_short",
            var s when s.Contains("van") || s.Contains("tapete") || s.Contains("apps") || s.Contains("apartamento") => "b_van_apps",
            var s when s.Contains("mercado") || s.Contains("market") || s.Contains("kitchen") || s == "b" || s.Contains("bomb b") => "b_market",
            var s when s == "a" || s.Contains("bomb a") => "a_ticket",
            _ => string.Empty
        };

        if (string.IsNullOrEmpty(key)) return false;
        option = CtOptions.First(o => o.Key == key);
        return true;
    }

    public static bool IsStackOrGambleTactic(string? tacticId, string? tacticName, out string stackSite)
    {
        stackSite = string.Empty;
        string id = (tacticId ?? string.Empty).ToUpperInvariant();
        string name = (tacticName ?? string.Empty).ToUpperInvariant();

        bool isStack = id.Contains("STACK") || id.Contains("GAMBLE") ||
                       name.Contains("STACK") || name.Contains("GAMBLE");
        if (!isStack) return false;

        if (id.EndsWith("_A") || id.Contains("_A_") || name.Contains("STACK A") || name.Contains("GAMBLE A") || name.Contains("BOMB A"))
        {
            stackSite = "A";
        }
        else if (id.EndsWith("_B") || id.Contains("_B_") || name.Contains("STACK B") || name.Contains("GAMBLE B") || name.Contains("BOMB B"))
        {
            stackSite = "B";
        }
        else
        {
            stackSite = "A";
        }
        return true;
    }

    public static string? ResolveHumanOccupiedSectorForV4(
        bool isHumanLocked,
        string? lockedSectorName,
        string? tacticId,
        string? tacticName)
    {
        if (!isHumanLocked || string.IsNullOrWhiteSpace(lockedSectorName))
            return null;

        // Em STACK/GAMBLE não bloqueia nem descaracteriza a tática do round: o humano acompanha o stack.
        if (IsStackOrGambleTactic(tacticId, tacticName, out _))
            return null;

        if (TryResolveOption(lockedSectorName, out var opt) && !string.IsNullOrEmpty(opt.CanonicalSector))
            return opt.CanonicalSector;

        return null;
    }

    public static HumanPositionResolution EvaluateForRound(
        bool isHumanLocked,
        string? lockedSectorName,
        string? tacticId,
        string? tacticName,
        string? autoFallbackLabel,
        string? currentTeam)
    {
        bool isCt = string.Equals(currentTeam, "CT", StringComparison.OrdinalIgnoreCase);

        if (!isHumanLocked || string.IsNullOrWhiteSpace(lockedSectorName))
        {
            string autoPos = !string.IsNullOrWhiteSpace(autoFallbackLabel)
                ? autoFallbackLabel!
                : (isCt ? "Flexível (conforme tática CT)" : "Acompanhar execução TR");
            return new HumanPositionResolution(
                Mode: "auto",
                LockedKey: AutoKey,
                LockedLabel: AutoLabel,
                AssignedSector: autoPos,
                Detail: string.IsNullOrWhiteSpace(tacticName)
                    ? "Modo Automático — ajusta a cada round."
                    : $"Automático pela tática: {tacticName}");
        }

        TryResolveOption(lockedSectorName, out var opt);
        string lockedKey = opt.Key == AutoKey ? lockedSectorName.Trim() : opt.Key;
        string lockedLabel = opt.Key == AutoKey ? lockedSectorName.Trim() : opt.Label;

        if (isCt && IsStackOrGambleTactic(tacticId, tacticName, out string stackSite))
        {
            string stackLabel = stackSite == "B" ? "Bomb B (Stack)" : "Bomb A (Stack)";
            return new HumanPositionResolution(
                Mode: "tactic_override",
                LockedKey: lockedKey,
                LockedLabel: lockedLabel,
                AssignedSector: stackLabel,
                Detail: $"{tacticName ?? $"Stack {stackSite}"} — siga o stack neste round; sua preferência ({lockedLabel}) volta na 2-1-2.");
        }

        return new HumanPositionResolution(
            Mode: "locked",
            LockedKey: lockedKey,
            LockedLabel: lockedLabel,
            AssignedSector: lockedLabel,
            Detail: isCt
                ? $"Fixo em todos os rounds 2-1-2 (bots se reequilibram ao redor)."
                : $"Preferência fixa salva ({lockedLabel}).");
    }
}
