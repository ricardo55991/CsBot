using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Tactics;

namespace CsBotManager.Commands;

public enum HumanCommandIntentKind
{
    None = 0,
    Ambiguous = 1,
    DebugNote = 2,
    PauseMatch = 3,
    ResumeMatch = 4,
    ExecuteNow = 5,
    HoldExecute = 6,
    SilentRotate = 7,
    SupportFlash = 8,
    HideAndSave = 9,
    DropWeapon = 10,
    RespawnReassign = 11,
    ClaimPosition = 12,
    TacticalCallToLlmOrLexical = 13,
    EconomyEco = 14,
    EconomyForce = 15
}

public enum CommandTemporalScope
{
    CurrentRoundOnly = 1,
    StickyAcrossRounds = 2
}

public enum CommandTriggerCondition
{
    Immediate = 1,
    WhenUtilityPops = 2
}

public sealed record ParsedHumanCommand(
    HumanCommandIntentKind Intent,
    ResolvedSite TargetSite,
    string SectorHint,
    string? RequestedWeapon,
    CommandTemporalScope Scope,
    CommandTriggerCondition Trigger,
    bool HasNegation,
    string NormalizedText,
    string Explanation);

/// <summary>
/// Roteador unificado de linguagem natural para Voz e Chat (!tatica). (Itens 12 e 13)
/// Elimina falso-positivos por substring ("segura agora" -> "go", "banga A" -> "b", "despausar" -> "pausar"),
/// analisa cláusulas com negação explícita ("não entra", "não segura, entra") e resolve setores via MapSiteResolver.
/// </summary>
public static class UnifiedHumanCommandRouter
{
    private static readonly Regex PauseWordRegex = new(@"\b(pausar|pause)\b", RegexOptions.Compiled);
    private static readonly Regex UnpauseWordRegex = new(@"\b(retomar|despausar|continue|unpause)\b", RegexOptions.Compiled);
    private static readonly Regex FlashWordRegex = new(@"\b(banga|bangar|flash|popflash|pop\s+flash)\b", RegexOptions.Compiled);
    private static readonly Regex ExecuteWordRegex = new(@"\b(executa|executar|entra|entrar|vai|vamo|vamos|rush|rusha|go)\b", RegexOptions.Compiled);
    private static readonly Regex HoldWordRegex = new(@"\b(segura|segurar|espera|esperar|calma|aguarda|para)\b", RegexOptions.Compiled);
    private static readonly Regex NegationRegex = new(@"\b(nao|nunca|jamais|sem|pare de|deixa de)\b", RegexOptions.Compiled);
    private static readonly Regex RotateWordRegex = new(@"\b(miou|recua|shift|rotaciona|gira|volta)\b", RegexOptions.Compiled);
    private static readonly Regex HideWordRegex = new(@"\b(esconde|guarda|salva|save)\b", RegexOptions.Compiled);
    private static readonly Regex DropWordRegex = new(@"\b(drop|dropa|dropar|joga|arma|awp|ak|ak47|m4|m4a1|m4a4|deagle)\b", RegexOptions.Compiled);
    private static readonly Regex RespawnWordRegex = new(@"\b(respawn)\b", RegexOptions.Compiled);
    private static readonly Regex EcoWordRegex = new(@"\b(eco|full\s*eco|economiza|economizar|faz\s+eco|fazer\s+eco|guarda\s+dinheiro)\b", RegexOptions.Compiled);
    private static readonly Regex ForceBuyWordRegex = new(@"\b(force|force\s*buy|forcado|forcar|forca|compra\s+tudo)\b", RegexOptions.Compiled);
    private static readonly Regex OwnWeaponStatusRegex = new(@"\b(estou com|to com|tenho|peguei)\s+(a\s+|uma\s+)?(ak|ak47|m4|m4a1|m4a4|awp|deagle)\b", RegexOptions.Compiled);
    private static readonly Regex SelfPositionVerbRegex = new(@"\b(vou|estou|to|meu|minha|fixo|fico|marcar|marco|seguro|cuido)\b", RegexOptions.Compiled);
    private static readonly Regex StickyScopeRegex = new(@"\b(fixo|fixa|sempre|toda rodada|todos os rounds)\b", RegexOptions.Compiled);
    private static readonly Regex RoundOnlyScopeRegex = new(@"\b(neste round|nesse round|nessa rodada|nesta rodada|agora|so esse round)\b", RegexOptions.Compiled);
    private static readonly Regex WhenPopTriggerRegex = new(@"\b(quando estourar|no estouro|depois da flash|quando cegar)\b", RegexOptions.Compiled);

    public static ParsedHumanCommand Parse(string rawText, MapProfileManager? profile = null)
    {
        string norm = MapSiteResolver.NormalizeToken(rawText);
        if (string.IsNullOrWhiteSpace(norm))
        {
            return new ParsedHumanCommand(HumanCommandIntentKind.None, ResolvedSite.Unknown, string.Empty, null,
                CommandTemporalScope.CurrentRoundOnly, CommandTriggerCondition.Immediate, false, norm, "Texto vazio");
        }

        // 0. Nota de debug
        if (norm.StartsWith("nota ") || norm.StartsWith("nota de debug") || norm.StartsWith("anota ai"))
        {
            return new ParsedHumanCommand(HumanCommandIntentKind.DebugNote, ResolvedSite.Unknown, string.Empty, null,
                CommandTemporalScope.CurrentRoundOnly, CommandTriggerCondition.Immediate, false, norm, "DebugNote");
        }

        // 1. Pausa vs Retomar: antônimos longos ("despausar"/"unpause") têm precedência absoluta sobre "pausar"/"pause"!
        if (UnpauseWordRegex.IsMatch(norm))
        {
            return new ParsedHumanCommand(HumanCommandIntentKind.ResumeMatch, ResolvedSite.Unknown, string.Empty, null,
                CommandTemporalScope.CurrentRoundOnly, CommandTriggerCondition.Immediate, false, norm, "ResumeMatch");
        }
        if (PauseWordRegex.IsMatch(norm) && !NegationRegex.IsMatch(norm))
        {
            return new ParsedHumanCommand(HumanCommandIntentKind.PauseMatch, ResolvedSite.Unknown, string.Empty, null,
                CommandTemporalScope.CurrentRoundOnly, CommandTriggerCondition.Immediate, false, norm, "PauseMatch");
        }

        var scope = StickyScopeRegex.IsMatch(norm) && !RoundOnlyScopeRegex.IsMatch(norm)
            ? CommandTemporalScope.StickyAcrossRounds
            : CommandTemporalScope.CurrentRoundOnly;
        var trigger = WhenPopTriggerRegex.IsMatch(norm)
            ? CommandTriggerCondition.WhenUtilityPops
            : CommandTriggerCondition.Immediate;

        // Analisa cláusulas separadas por vírgula / ponto / "mas" / "entao" para lidar com "não segura, entra" ou "vai de flash, não entra ainda"
        string[] clauses = Regex.Split(norm, @"[,;.]+|\b(?:mas|porem|e depois)\b")
            .Select(c => c.Trim())
            .Where(c => !string.IsNullOrEmpty(c))
            .ToArray();
        // Caso o usuário tenha escrito com vírgula no texto original (NormalizeToken preserva vírgulas se existir, senão preservemos no raw lower!)
        string rawLowerNoAccents = StripAccentsLower(rawText);
        clauses = Regex.Split(rawLowerNoAccents, @"[,;.]+|\b(?:mas|porem)\b")
            .Select(c => MapSiteResolver.NormalizeToken(c))
            .Where(c => !string.IsNullOrEmpty(c))
            .ToArray();
        if (clauses.Length == 0) clauses = new[] { norm };

        // 2. Pedido de Pop-Flash ("banga A", "flash caverna", "vai de flash, não entra ainda")
        if (FlashWordRegex.IsMatch(norm))
        {
            var (site, hint) = ExtractSiteFromTokens(norm, profile);
            if (site == ResolvedSite.Unknown && string.IsNullOrEmpty(hint))
            {
                hint = "caverna";
                site = ResolvedSite.A;
            }
            return new ParsedHumanCommand(
                HumanCommandIntentKind.SupportFlash,
                site,
                hint,
                null,
                scope,
                trigger,
                HasExplicitHoldClause(clauses),
                norm,
                $"SupportFlash(site={site},hint={hint},holdFollowup={HasExplicitHoldClause(clauses)})");
        }

        // 3. Posição própria ("eu fico meio", "fixo meio", "vou marcar b") vs Call para o time ("todos A")
        if (SelfPositionVerbRegex.IsMatch(norm) && !Regex.IsMatch(norm, @"\b(todos|todo mundo|time|geral|bora|vamos)\b"))
        {
            var (site, hint) = ExtractSiteFromTokens(norm, profile);
            if (site != ResolvedSite.Unknown || !string.IsNullOrEmpty(hint))
            {
                return new ParsedHumanCommand(
                    HumanCommandIntentKind.ClaimPosition,
                    site,
                    string.IsNullOrEmpty(hint) ? site.ToString() : hint,
                    null,
                    scope,
                    trigger,
                    false,
                    norm,
                    $"ClaimPosition(site={site},hint={hint},scope={scope})");
            }
        }

        // 4. Informação própria sobre arma ("estou com AK") NÃO deve pedir drop; pedido de drop ("me dá uma AK", "dropa m4") SIM!
        if (DropWordRegex.IsMatch(norm) || Regex.IsMatch(norm, @"\b(me da|me passa|preciso de|quero uma?)\s+(a\s+|uma\s+)?(ak|ak47|m4|m4a1|m4a4|awp|deagle|arma)\b"))
        {
            if (OwnWeaponStatusRegex.IsMatch(norm) && !norm.Contains("drop") && !norm.Contains("me da") && !norm.Contains("preciso"))
            {
                return new ParsedHumanCommand(HumanCommandIntentKind.TacticalCallToLlmOrLexical, ResolvedSite.Unknown, string.Empty, null,
                    scope, trigger, false, norm, "WeaponStatusInfo_NotADrop");
            }

            string? weapon = ExtractRequestedWeapon(norm);
            return new ParsedHumanCommand(HumanCommandIntentKind.DropWeapon, ResolvedSite.Unknown, string.Empty, weapon,
                CommandTemporalScope.CurrentRoundOnly, CommandTriggerCondition.Immediate, false, norm, $"DropWeapon({weapon ?? "auto"})");
        }

        if (RespawnWordRegex.IsMatch(norm))
        {
            return new ParsedHumanCommand(HumanCommandIntentKind.RespawnReassign, ResolvedSite.Unknown, string.Empty, null,
                CommandTemporalScope.CurrentRoundOnly, CommandTriggerCondition.Immediate, false, norm, "RespawnReassign");
        }

        if (EcoWordRegex.IsMatch(norm) && !NegationRegex.IsMatch(norm))
        {
            var (site, hint) = ExtractSiteFromTokens(norm, profile);
            return new ParsedHumanCommand(HumanCommandIntentKind.EconomyEco, site, hint, null,
                CommandTemporalScope.CurrentRoundOnly, CommandTriggerCondition.Immediate, false, norm, $"EconomyEco(site={site})");
        }

        if (ForceBuyWordRegex.IsMatch(norm) && !NegationRegex.IsMatch(norm))
        {
            var (site, hint) = ExtractSiteFromTokens(norm, profile);
            return new ParsedHumanCommand(HumanCommandIntentKind.EconomyForce, site, hint, null,
                CommandTemporalScope.CurrentRoundOnly, CommandTriggerCondition.Immediate, false, norm, $"EconomyForce(site={site})");
        }

        if (HideWordRegex.IsMatch(norm) && !NegationRegex.IsMatch(norm))
        {
            return new ParsedHumanCommand(HumanCommandIntentKind.HideAndSave, ResolvedSite.Unknown, string.Empty, null,
                CommandTemporalScope.CurrentRoundOnly, CommandTriggerCondition.Immediate, false, norm, "HideAndSave");
        }

        if (RotateWordRegex.IsMatch(norm) && !NegationRegex.IsMatch(norm))
        {
            var (site, hint) = ExtractSiteFromTokens(norm, profile);
            return new ParsedHumanCommand(HumanCommandIntentKind.SilentRotate, site, hint, null,
                CommandTemporalScope.CurrentRoundOnly, CommandTriggerCondition.Immediate, false, norm, $"SilentRotate({site})");
        }

        // 5. Cláusulas de execução vs retenção com análise explícita de negação!
        // Percorremos as cláusulas na ordem: a última cláusula de ação/retenção prevalece ("não segura, entra" -> ExecuteNow; "não entra" -> HoldExecute)
        HumanCommandIntentKind? actionIntent = null;
        bool sawNegation = false;
        foreach (string cl in clauses)
        {
            bool neg = NegationRegex.IsMatch(cl);
            if (neg) sawNegation = true;

            bool hasExec = ExecuteWordRegex.IsMatch(cl);
            bool hasHold = HoldWordRegex.IsMatch(cl);

            if (hasExec && !neg)
            {
                actionIntent = HumanCommandIntentKind.ExecuteNow;
            }
            else if (hasExec && neg)
            {
                actionIntent = HumanCommandIntentKind.HoldExecute;
            }
            else if (hasHold && neg)
            {
                // "não segura" sem outra palavra já sugere soltar freio, mas se seguido de ", entra" a próxima cláusula confirma ExecuteNow
                actionIntent = HumanCommandIntentKind.ExecuteNow;
            }
            else if (hasHold && !neg)
            {
                // "segura agora" -> NUNCA dispara Execute por conter "go" em "agora"!
                actionIntent = HumanCommandIntentKind.HoldExecute;
            }
        }

        if (actionIntent.HasValue)
        {
            var (site, hint) = ExtractSiteFromTokens(norm, profile);
            return new ParsedHumanCommand(actionIntent.Value, site, hint, null,
                scope, trigger, sawNegation, norm, $"ClauseResolution({actionIntent.Value})");
        }

        // 6. Caso contrário, vai para Roteador Léxico / LLM Tático (lfm3:1.7b / qwen3.5:2b)
        var (callSite, callHint) = ExtractSiteFromTokens(norm, profile);
        return new ParsedHumanCommand(
            HumanCommandIntentKind.TacticalCallToLlmOrLexical,
            callSite,
            callHint,
            null,
            scope,
            trigger,
            NegationRegex.IsMatch(norm),
            norm,
            "ForwardToTacticalIgl");
    }

    private static bool HasExplicitHoldClause(string[] clauses)
    {
        foreach (string cl in clauses)
        {
            bool neg = NegationRegex.IsMatch(cl);
            if (ExecuteWordRegex.IsMatch(cl) && neg) return true;
            if (HoldWordRegex.IsMatch(cl) && !neg) return true;
        }
        return false;
    }

    private static string? ExtractRequestedWeapon(string norm)
    {
        if (Regex.IsMatch(norm, @"\bawp\b")) return "awp";
        if (Regex.IsMatch(norm, @"\b(ak|ak47)\b")) return "ak47";
        if (Regex.IsMatch(norm, @"\b(m4|m4a1|m4a4)\b")) return "m4a1_silencer";
        if (Regex.IsMatch(norm, @"\bdeagle\b")) return "deagle";
        return null;
    }

    public static (ResolvedSite Site, string Hint) ExtractSiteFromTokens(string norm, MapProfileManager? profile)
    {
        string[] words = norm.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // Checa bigrams primeiro ("bomb a", "rampa a", "janela do meio", "tapete b") e depois tokens únicos
        for (int len = 3; len >= 1; len--)
        {
            for (int i = 0; i <= words.Length - len; i++)
            {
                string phrase = string.Join(' ', words, i, len);
                // Evita palavra única ambígua em artigo ("a" sozinho no meio de "me da uma a...") salvo precedido de preposição/indicador tático
                if (len == 1 && phrase is "a" or "b" or "l")
                {
                    bool hasPreposition = i > 0 && words[i - 1] is "no" or "na" or "pro" or "pra" or "para" or "em" or "todos" or "todo" or "bomb" or "site" or "banga" or "flash" or "entra" or "rush" or "rusha" or "bora" or "vamo" or "vamos" or "vai" or "ir" or "exec" or "executa" or "segura" or "stack" or "fake" or "eco" or "marcar" or "fico" or "vou";
                    if (!hasPreposition) continue;
                }

                var res = MapSiteResolver.Resolve(phrase, profile);
                if (res.Site != ResolvedSite.Unknown)
                {
                    return (res.Site, string.IsNullOrEmpty(res.CanonicalSectorId) ? phrase : res.CanonicalSectorId);
                }
            }
        }

        return (ResolvedSite.Unknown, string.Empty);
    }

    private static string StripAccentsLower(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string d = raw.Trim().Normalize(System.Text.NormalizationForm.FormD);
        var chars = new List<char>(d.Length);
        foreach (char c in d)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                chars.Add(char.ToLowerInvariant(c));
        }
        return new string(chars.ToArray());
    }
}

public enum HumanChatDispatchKind
{
    None = 0,
    IgnoreCasual = 1,
    IgnoreTooLong = 2,
    IgnoreCooldown = 3,
    PrefixCommand = 4,
    NaturalTacticalCommand = 5
}

public sealed record HumanChatDispatchDecision(
    bool ShouldHandle,
    HumanChatDispatchKind Kind,
    bool IsPrefixCommand,
    bool IsRegisteredCssCommand,
    string PrefixCommandName,
    string Arguments,
    ParsedHumanCommand ParsedCommand,
    string? SuggestedTacticId,
    BuyState? RequestedBuyState,
    string Reason);

/// <summary>
/// Despachante testavel para comandos taticos em chat (say/say_team) com prefixo (!) e linguagem natural curta.
/// Evita duplo disparo com AddCommand do CounterStrikeSharp, aplica cooldown por jogador (>= 1.5s) e ignora conversa casual sem chamar Ollama.
/// </summary>
public sealed class HumanChatTacticalDispatcher
{
    public const int DefaultMaxNaturalChatLength = 96;
    public const float DefaultCooldownSeconds = 1.5f;

    private static readonly HashSet<string> RegisteredCssCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "tatica", "rush", "eco", "force", "rejeitar", "drop", "pos",
        "executar", "go", "flash", "miou", "respawn", "debug", "nota",
        "pause", "pausar", "continue", "unpause", "despausar", "retomar",
        "hud", "spottest", "mlmove", "mlmove_status", "mlmove_toggle", "gravardemo"
    };

    private static readonly HashSet<string> KnownPrefixCommands = new(RegisteredCssCommands, StringComparer.OrdinalIgnoreCase)
    {
        "stop", "save", "pausa", "retoma"
    };

    private static readonly HashSet<string> CasualFillerTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "gg", "ggwp", "wp", "gl", "hf", "glhf", "ns", "nt", "nice", "boa", "top", "show", "massa", "foda",
        "vlw", "valeu", "obg", "obrigado", "obrigada", "tmj", "ok", "okay", "blz", "beleza", "suave", "tranquilo",
        "oi", "ola", "salve", "eae", "fala", "bom", "dia", "tarde", "noite", "tudo", "bem", "td", "como", "sucesso",
        "lol", "lmao", "lmfao", "rofl", "mds", "aff", "eita", "puts", "caramba", "nossa", "morri", "matei",
        "lag", "ping", "fps", "mano", "cara", "velho", "galera", "rapaziada", "pessoal", "amigos", "time", "ae", "ei",
        "sim", "nao", "talvez", "de", "da", "do", "e", "a", "o", "que", "isso", "aqui", "ai", "ne", "pra"
    };

    private static readonly Regex LaughterOrNoiseRegex = new(
        @"^(?:k{2,}|(?:ha){2,}|(?:he){2,}|(?:hi){2,}|(?:hu){2,}|(?:hue){1,}|r+s+|a+h+|o+h+|e+h+|[\d\p{P}\p{S}]+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex OnlyDigitsOrPunctRegex = new(@"^[\d\s\p{P}\p{S}]+$", RegexOptions.Compiled);

    private readonly ConcurrentDictionary<int, float> _lastNaturalHandledTimeBySlot = new();
    private readonly int _maxNaturalLength;
    private readonly float _cooldownSeconds;

    public HumanChatTacticalDispatcher(
        int maxNaturalLength = DefaultMaxNaturalChatLength,
        float cooldownSeconds = DefaultCooldownSeconds)
    {
        _maxNaturalLength = Math.Max(16, maxNaturalLength);
        _cooldownSeconds = Math.Max(0f, cooldownSeconds);
    }

    public void ResetCooldowns() => _lastNaturalHandledTimeBySlot.Clear();

    public HumanChatDispatchDecision TryDispatchForPlayer(
        int playerSlot,
        float currentTime,
        string rawMessage,
        CsTeam team,
        MapProfileManager? profile = null)
    {
        var decision = EvaluateStateless(rawMessage, team, profile, _maxNaturalLength);
        if (!decision.ShouldHandle || decision.IsPrefixCommand)
            return decision;

        if (_lastNaturalHandledTimeBySlot.TryGetValue(playerSlot, out float lastAt) &&
            (currentTime - lastAt) < _cooldownSeconds)
        {
            return decision with
            {
                ShouldHandle = false,
                Kind = HumanChatDispatchKind.IgnoreCooldown,
                Reason = $"CooldownActive({currentTime - lastAt:F2}s<{_cooldownSeconds:F2}s)"
            };
        }

        _lastNaturalHandledTimeBySlot[playerSlot] = currentTime;
        return decision;
    }

    public static HumanChatDispatchDecision EvaluateStateless(
        string rawMessage,
        CsTeam team,
        MapProfileManager? profile = null,
        int maxNaturalLength = DefaultMaxNaturalChatLength)
    {
        if (string.IsNullOrWhiteSpace(rawMessage))
        {
            return EmptyDecision(HumanChatDispatchKind.None, string.Empty, "EmptyMessage");
        }

        string trimmed = rawMessage.Trim();
        if (trimmed.StartsWith('!') || trimmed.StartsWith('/'))
        {
            return EvaluatePrefixCommand(trimmed, team, profile);
        }

        if (trimmed.Length > maxNaturalLength)
        {
            return EmptyDecision(HumanChatDispatchKind.IgnoreTooLong, MapSiteResolver.NormalizeToken(trimmed), $"Length>{maxNaturalLength}");
        }

        string norm = MapSiteResolver.NormalizeToken(trimmed);
        if (string.IsNullOrWhiteSpace(norm) || IsCasualOrNonTactical(norm))
        {
            return EmptyDecision(HumanChatDispatchKind.IgnoreCasual, norm, "CasualOrNonTactical");
        }

        var parsed = UnifiedHumanCommandRouter.Parse(trimmed, profile);
        string? suggestedTactic = ResolveTacticIdForCommand(team, norm, parsed, mapName: profile?.CurrentProfile?.MapName);
        BuyState? buyState = ResolveBuyStateForIntent(parsed.Intent);

        bool isDirectCommand = parsed.Intent is HumanCommandIntentKind.PauseMatch
            or HumanCommandIntentKind.ResumeMatch
            or HumanCommandIntentKind.ExecuteNow
            or HumanCommandIntentKind.HoldExecute
            or HumanCommandIntentKind.SilentRotate
            or HumanCommandIntentKind.SupportFlash
            or HumanCommandIntentKind.HideAndSave
            or HumanCommandIntentKind.DropWeapon
            or HumanCommandIntentKind.RespawnReassign
            or HumanCommandIntentKind.ClaimPosition
            or HumanCommandIntentKind.EconomyEco
            or HumanCommandIntentKind.EconomyForce;

        if (isDirectCommand || !string.IsNullOrEmpty(suggestedTactic))
        {
            return new HumanChatDispatchDecision(
                ShouldHandle: true,
                Kind: HumanChatDispatchKind.NaturalTacticalCommand,
                IsPrefixCommand: false,
                IsRegisteredCssCommand: false,
                PrefixCommandName: string.Empty,
                Arguments: string.Empty,
                ParsedCommand: parsed,
                SuggestedTacticId: suggestedTactic,
                RequestedBuyState: buyState,
                Reason: !string.IsNullOrEmpty(suggestedTactic)
                    ? $"NaturalTactical:{parsed.Intent}:{suggestedTactic}"
                    : $"NaturalTactical:{parsed.Intent}");
        }

        return new HumanChatDispatchDecision(
            ShouldHandle: false,
            Kind: HumanChatDispatchKind.IgnoreCasual,
            IsPrefixCommand: false,
            IsRegisteredCssCommand: false,
            PrefixCommandName: string.Empty,
            Arguments: string.Empty,
            ParsedCommand: parsed,
            SuggestedTacticId: null,
            RequestedBuyState: null,
            Reason: "NoTacticalOrCommandMatch");
    }

    private static HumanChatDispatchDecision EvaluatePrefixCommand(string trimmed, CsTeam team, MapProfileManager? profile)
    {
        string withoutPrefix = trimmed[1..].Trim();
        if (string.IsNullOrWhiteSpace(withoutPrefix))
        {
            return EmptyDecision(HumanChatDispatchKind.None, string.Empty, "EmptyPrefix");
        }

        int firstSpace = withoutPrefix.IndexOf(' ');
        string cmd = firstSpace >= 0 ? withoutPrefix[..firstSpace].Trim().ToLowerInvariant() : withoutPrefix.ToLowerInvariant();
        string args = firstSpace >= 0 ? withoutPrefix[(firstSpace + 1)..].Trim() : string.Empty;
        bool isKnown = KnownPrefixCommands.Contains(cmd);
        bool isRegisteredCss = RegisteredCssCommands.Contains(cmd);

        if (!isKnown)
        {
            return EmptyDecision(HumanChatDispatchKind.None, MapSiteResolver.NormalizeToken(withoutPrefix), $"UnknownPrefix:{cmd}");
        }

        string effectiveText = cmd switch
        {
            "tatica" => args,
            "rush" => string.IsNullOrWhiteSpace(args) ? "rush" : $"rush {args}",
            "eco" => string.IsNullOrWhiteSpace(args) ? "eco" : $"eco {args}",
            "force" => string.IsNullOrWhiteSpace(args) ? "force" : $"force {args}",
            "executar" or "go" => "executar",
            "miou" => string.IsNullOrWhiteSpace(args) ? "miou" : $"miou {args}",
            "flash" => string.IsNullOrWhiteSpace(args) ? "flash" : $"flash {args}",
            "drop" => string.IsNullOrWhiteSpace(args) ? "drop" : $"drop {args}",
            "pos" => string.IsNullOrWhiteSpace(args) ? "pos" : $"pos {args}",
            "pause" or "pausar" or "pausa" => "pause",
            "continue" or "unpause" or "despausar" or "retomar" or "retoma" => "continue",
            "respawn" => "respawn",
            "save" or "stop" => cmd == "save" ? "save" : "segura",
            _ => withoutPrefix
        };

        var parsed = UnifiedHumanCommandRouter.Parse(effectiveText, profile);
        string normEffective = MapSiteResolver.NormalizeToken(effectiveText);
        string? suggestedTactic = ResolveTacticIdForCommand(team, normEffective, parsed, cmd, profile?.CurrentProfile?.MapName);
        BuyState? buyState = cmd switch
        {
            "eco" => BuyState.FULL_ECO,
            "force" => BuyState.FORCE_BUY,
            _ => ResolveBuyStateForIntent(parsed.Intent)
        };

        return new HumanChatDispatchDecision(
            ShouldHandle: true,
            Kind: HumanChatDispatchKind.PrefixCommand,
            IsPrefixCommand: true,
            IsRegisteredCssCommand: isRegisteredCss,
            PrefixCommandName: cmd,
            Arguments: args,
            ParsedCommand: parsed,
            SuggestedTacticId: suggestedTactic,
            RequestedBuyState: buyState,
            Reason: $"Prefix:{cmd}");
    }

    public static string? ResolveTacticIdForCommand(
        CsTeam team,
        string normalizedText,
        ParsedHumanCommand parsed,
        string? prefixCmd = null,
        string? mapName = null)
    {
        var activeCatalog = MapTacticalCatalogRegistry.GetForMap(mapName);
        if (activeCatalog.TryRouteMapSpecificLexicalCall(team, normalizedText, out string lexicalId, out _))
        {
            return lexicalId;
        }

        if (string.Equals(prefixCmd, "rush", StringComparison.OrdinalIgnoreCase) ||
            (parsed.Intent == HumanCommandIntentKind.ExecuteNow &&
             (normalizedText.Contains("rush", StringComparison.Ordinal) ||
              normalizedText.Contains("bora", StringComparison.Ordinal) ||
              normalizedText.Contains("vamo", StringComparison.Ordinal) ||
              normalizedText.Contains("vamos", StringComparison.Ordinal))))
        {
            if (team == CsTeam.Terrorist)
            {
                return parsed.TargetSite switch
                {
                    ResolvedSite.A => "TR_EXEC_A_PALACE_RAMP_SPLIT",
                    ResolvedSite.Mid => "TR_SPLIT_A_MID_TO_CONNECTOR",
                    _ => "TR_EXEC_B_APARTMENTS_RUSH"
                };
            }
            if (team == CsTeam.CounterTerrorist)
            {
                return parsed.TargetSite switch
                {
                    ResolvedSite.A => "CT_2_1_2_HEAVY_PALACE_RAMP_A",
                    ResolvedSite.B => "CT_2_1_2_HEAVY_ANCHOR_B",
                    _ => "CT_MID_AGGRESSIVE_DOMINANCE"
                };
            }
        }

        if (string.Equals(prefixCmd, "eco", StringComparison.OrdinalIgnoreCase) ||
            parsed.Intent == HumanCommandIntentKind.EconomyEco)
        {
            if (team == CsTeam.CounterTerrorist)
            {
                return parsed.TargetSite == ResolvedSite.B
                    ? "CT_ECO_STACK_GAMBLE_B"
                    : "CT_ECO_STACK_GAMBLE_A";
            }
            if (team == CsTeam.Terrorist)
            {
                return parsed.TargetSite == ResolvedSite.A
                    ? "TR_EXEC_A_PALACE_RAMP_SPLIT"
                    : "TR_EXEC_B_APARTMENTS_RUSH";
            }
        }

        return null;
    }

    private static BuyState? ResolveBuyStateForIntent(HumanCommandIntentKind intent) => intent switch
    {
        HumanCommandIntentKind.EconomyEco => BuyState.FULL_ECO,
        HumanCommandIntentKind.EconomyForce => BuyState.FORCE_BUY,
        _ => null
    };

    private static bool IsCasualOrNonTactical(string norm)
    {
        if (OnlyDigitsOrPunctRegex.IsMatch(norm))
            return true;

        string[] tokens = norm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
            return true;

        bool allCasual = true;
        foreach (string tok in tokens)
        {
            if (LaughterOrNoiseRegex.IsMatch(tok) || CasualFillerTokens.Contains(tok))
                continue;
            allCasual = false;
            break;
        }
        return allCasual;
    }

    private static HumanChatDispatchDecision EmptyDecision(HumanChatDispatchKind kind, string norm, string reason)
    {
        return new HumanChatDispatchDecision(
            ShouldHandle: false,
            Kind: kind,
            IsPrefixCommand: false,
            IsRegisteredCssCommand: false,
            PrefixCommandName: string.Empty,
            Arguments: string.Empty,
            ParsedCommand: new ParsedHumanCommand(
                HumanCommandIntentKind.None,
                ResolvedSite.Unknown,
                string.Empty,
                null,
                CommandTemporalScope.CurrentRoundOnly,
                CommandTriggerCondition.Immediate,
                false,
                norm,
                reason),
            SuggestedTacticId: null,
            RequestedBuyState: null,
            Reason: reason);
    }
}
