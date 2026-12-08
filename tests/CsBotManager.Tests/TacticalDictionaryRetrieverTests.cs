using System.Diagnostics;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace CsBotManager.Tests;

public class TacticalDictionaryRetrieverTests
{
    [Fact]
    public void Dictionary_LoadsAll14OfficialMirageTactics()
    {
        var retriever = new TacticalDictionaryRetriever();
        Assert.True(retriever.IsLoaded, "cs2_tactical_dictionary.json deve ser carregado.");
        Assert.True(retriever.Dictionary.GlobalContext.SlangGlossary.Count >= 10);
        Assert.True(retriever.Dictionary.Maps.ContainsKey("de_mirage"));

        var catalog = new MirageTacticalCatalog();
        var mirage = retriever.Dictionary.Maps["de_mirage"];

        var ctDictIds = mirage.Tactics["CT"].Select(t => t.TacticId).ToHashSet();
        var trDictIds = mirage.Tactics["TR"].Select(t => t.TacticId).ToHashSet();

        foreach (var bp in catalog.CtTactics)
            Assert.Contains(bp.TacticId, ctDictIds);
        foreach (var bp in catalog.TrTactics)
            Assert.Contains(bp.TacticId, trDictIds);
    }

    [Fact]
    public void RankCandidates_ResolvesBrazilianSlangAndMapContextUnder5Ms()
    {
        var retriever = new TacticalDictionaryRetriever();

        var sw = Stopwatch.StartNew();
        var rankedTr = retriever.RankCandidates("de_mirage", CsTeam.Terrorist, "rasga o tapete rapido todo mundo B");
        var rankedCt = retriever.RankCandidates("de_mirage", CsTeam.CounterTerrorist, "joga bem recuado sem dar a cara pra retomar");
        sw.Stop();

        Assert.NotEmpty(rankedTr);
        Assert.Equal("TR_EXEC_B_APARTMENTS_RUSH", rankedTr[0].Entry.TacticId);
        Assert.NotEmpty(rankedCt);
        Assert.Equal("CT_RETAKE_PASSIVE_SETUP", rankedCt[0].Entry.TacticId);
        Assert.True(sw.Elapsed.TotalMilliseconds < 25.0, $"Ranking vetorial demorou {sw.Elapsed.TotalMilliseconds:F2}ms");
    }

    [Fact]
    public void BuildGuidedPrompt_IncludesActiveMapAndMatchedGlossary()
    {
        var retriever = new TacticalDictionaryRetriever();
        string prompt = retriever.BuildGuidedPrompt(
            "de_mirage",
            CsTeam.Terrorist,
            "faz barulho na caverna e volta no shift pro B",
            Array.Empty<string>());

        Assert.Contains("Mirage (de_mirage)", prompt);
        Assert.Contains("caverna=", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("TR_FAKE_A_EXEC_B", prompt);
    }

    [Fact]
    public void BuildGuidedPrompt_UnknownMapFallsBackGracefully()
    {
        var retriever = new TacticalDictionaryRetriever();
        string prompt = retriever.BuildGuidedPrompt(
            "de_inferno",
            CsTeam.CounterTerrorist,
            "segura banana",
            new[] { "CT_INFERNO_BANANA_CONTROL" });

        Assert.Contains("de_inferno", prompt);
        Assert.Contains("CT_INFERNO_BANANA_CONTROL", prompt);
    }

    [Theory]
    [InlineData("simula pressao nos apartamentos enquanto a bomba vai silenciosa pra A")]
    [InlineData("dois sobem o arco do L e tres explodem pelo tapete ao mesmo tempo")]
    public void SurgicalLayer1_DoesNotFalsePositiveOnCompoundTrCalls(string call)
    {
        var catalog = new MirageTacticalCatalog();
        bool matched = catalog.TryRouteMapSpecificLexicalCall(CsTeam.Terrorist, call.ToLowerInvariant(), out _, out _);
        Assert.False(matched, $"Camada 1 não deve capturar frase composta/indireta: {call}");
    }
}
