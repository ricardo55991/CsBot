using System;
using System.Collections.Generic;
using System.Linq;
using CounterStrikeSharp.API.Modules.Utils;

namespace CsBotManager.Domain;

/// <summary>
/// Identidade fixa das equipes (nomes in-game e avatares no Radar 2D web),
/// derivada exatamente dos arquivos em assets/icons/{ct,tr}/.
/// </summary>
public static class TeamBotIdentity
{
    public static readonly IReadOnlyList<string> CtNames = new[]
    {
        "Braum",
        "Eldrin",
        "Gunter",
        "Kaelen",
        "Max"
    };

    public static readonly IReadOnlyList<string> TrNames = new[]
    {
        "Kragor",
        "Mordecai",
        "Saurak",
        "Twitch",
        "Vex"
    };

    private static readonly IReadOnlyDictionary<string, string> AvatarByName;

    static TeamBotIdentity()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in CtNames)
        {
            map[name] = $"/static/icons/ct/{name}.jpg";
        }
        foreach (var name in TrNames)
        {
            map[name] = $"/static/icons/tr/{name}.jpg";
        }
        AvatarByName = map;
    }

    public static IReadOnlyList<string> GetNamesForTeam(CsTeam team) => team switch
    {
        CsTeam.CounterTerrorist => CtNames,
        CsTeam.Terrorist => TrNames,
        _ => Array.Empty<string>()
    };

    /// <summary>
    /// Atribui deterministicamente os nomes da equipe aos slots de bots (ordenados por slot).
    /// Quando o humano ocupa uma vaga do time (4 bots), atribui os 4 primeiros nomes.
    /// </summary>
    public static Dictionary<int, string> AssignNamesForTeam(CsTeam team, IReadOnlyList<int> botSlots)
    {
        var result = new Dictionary<int, string>();
        var pool = GetNamesForTeam(team);
        if (pool.Count == 0 || botSlots == null || botSlots.Count == 0)
        {
            return result;
        }

        var ordered = botSlots.Distinct().OrderBy(s => s).ToList();
        for (int i = 0; i < ordered.Count && i < pool.Count; i++)
        {
            result[ordered[i]] = pool[i];
        }
        return result;
    }

    public static string ResolveAvatarPath(string? playerName, bool isHuman = false)
    {
        if (isHuman || string.IsNullOrWhiteSpace(playerName))
        {
            return string.Empty;
        }

        string trimmed = playerName.Trim();
        return AvatarByName.TryGetValue(trimmed, out string? url) ? url : string.Empty;
    }
}
