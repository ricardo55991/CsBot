using System.Net;
using System.Text;
using System.Text.Json;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace CsBotManager.Tests;

public class OllamaModelRoutingTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _responder;
        public List<(string Model, bool? Think, string RawBody)> RecordedRequests { get; } = new();

        public StubHttpMessageHandler(Func<HttpRequestMessage, string, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : string.Empty;
            string model = string.Empty;
            bool? think = null;
            if (!string.IsNullOrWhiteSpace(body))
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("model", out var m)) model = m.GetString() ?? string.Empty;
                if (doc.RootElement.TryGetProperty("think", out var t) && (t.ValueKind == JsonValueKind.True || t.ValueKind == JsonValueKind.False))
                    think = t.GetBoolean();
            }
            RecordedRequests.Add((model, think, body));
            return _responder(request, body);
        }
    }

    [Fact]
    public void BotSystemConfig_DefaultsUseModernModelsAndDisableThinking()
    {
        var cfg = new BotSystemConfig();
        Assert.Equal("lfm3:1.7b", cfg.HumanClassifierPreferredModel);
        Assert.Equal("qwen3:1.7b", cfg.HumanClassifierFallbackModel);
        Assert.Equal("qwen3.5:2b", cfg.TacticalIglModel);
        Assert.True(cfg.OllamaDisableThinking);
    }

    [Fact]
    public async Task ProcessHumanCommand_PrimaryReturns404_FailsOverToSecondaryWithThinkFalse()
    {
        var cfg = new BotSystemConfig
        {
            HumanClassifierPreferredModel = "lfm3:1.7b",
            HumanClassifierFallbackModel = "qwen3:1.7b",
            OllamaDisableThinking = true,
            VectorConfidenceThresholdForFastModel = 0.0f
        };

        var svcProbe = new OllamaIglService();
        string validTrId = svcProbe.UtilityEngine.GetCatalogForMap("de_mirage").TrTactics[0].TacticId;

        var handler = new StubHttpMessageHandler((_, body) =>
        {
            using var doc = JsonDocument.Parse(body);
            string model = doc.RootElement.GetProperty("model").GetString() ?? "";
            if (model == "lfm3:1.7b")
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            string ollamaReply = JsonSerializer.Serialize(new
            {
                response = $"{{\"tactic_id\":\"{validTrId}\",\"target_site\":\"MID\"}}"
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ollamaReply, Encoding.UTF8, "application/json")
            };
        });

        using var http = new HttpClient(handler);
        var svc = new OllamaIglService(http, cfg);
        var econ = new TeamEconomySnapshot { TeamSide = CsTeam.Terrorist, FinalBuyState = BuyState.FULL_BUY };

        var plan = await svc.ProcessHumanCommandAsync(
            CsTeam.Terrorist,
            "joga calmo pegando informacao sem entregar",
            internalRoundId: 1,
            roundNumber: 1,
            ownEcon: econ,
            enemyEcon: econ);

        Assert.Equal(2, handler.RecordedRequests.Count);
        Assert.Equal("lfm3:1.7b", handler.RecordedRequests[0].Model);
        Assert.Equal(false, handler.RecordedRequests[0].Think);
        Assert.Equal("qwen3:1.7b", handler.RecordedRequests[1].Model);
        Assert.Equal(false, handler.RecordedRequests[1].Think);
        Assert.Equal(TacticalDecisionSource.OLLAMA, plan.Source);
        Assert.Contains("qwen3:1.7b", plan.SelectionReason);
    }

    [Fact]
    public async Task ProcessHumanCommand_PrimaryReturnsMalformedJson_FailsOverToSecondary()
    {
        var cfg = new BotSystemConfig
        {
            HumanClassifierPreferredModel = "lfm3:1.7b",
            HumanClassifierFallbackModel = "qwen3:1.7b",
            OllamaDisableThinking = true,
            VectorConfidenceThresholdForFastModel = 0.0f
        };

        var svcProbe = new OllamaIglService();
        string validCtId = svcProbe.UtilityEngine.GetCatalogForMap("de_mirage").CtTactics[0].TacticId;

        var handler = new StubHttpMessageHandler((_, body) =>
        {
            using var doc = JsonDocument.Parse(body);
            string model = doc.RootElement.GetProperty("model").GetString() ?? "";
            string reply = model == "lfm3:1.7b"
                ? JsonSerializer.Serialize(new { response = "NOT_VALID_JSON{{{" })
                : JsonSerializer.Serialize(new { response = $"{{\"tactic_id\":\"{validCtId}\",\"target_site\":\"MID\"}}" });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(reply, Encoding.UTF8, "application/json")
            };
        });

        using var http = new HttpClient(handler);
        var svc = new OllamaIglService(http, cfg);
        var econ = new TeamEconomySnapshot { TeamSide = CsTeam.CounterTerrorist, FinalBuyState = BuyState.FULL_BUY };

        var plan = await svc.ProcessHumanCommandAsync(
            CsTeam.CounterTerrorist,
            "surpreende eles com algo inesperado agora",
            internalRoundId: 2,
            roundNumber: 2,
            ownEcon: econ,
            enemyEcon: econ);

        Assert.Equal(2, handler.RecordedRequests.Count);
        Assert.Equal(TacticalDecisionSource.OLLAMA, plan.Source);
        Assert.Contains("qwen3:1.7b", plan.SelectionReason);
    }

    [Fact]
    public async Task WarmUpModelAsync_UsesPreferredModelWithThinkFalse()
    {
        var cfg = new BotSystemConfig
        {
            HumanClassifierPreferredModel = "lfm3:1.7b",
            HumanClassifierFallbackModel = "qwen3:1.7b",
            OllamaDisableThinking = true,
            VectorConfidenceThresholdForFastModel = 0.0f
        };

        var handler = new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"response\":\"ok\"}", Encoding.UTF8, "application/json")
        });

        using var http = new HttpClient(handler);
        var svc = new OllamaIglService(http, cfg);

        bool ok = await svc.WarmUpModelAsync();

        Assert.True(ok);
        Assert.Single(handler.RecordedRequests);
        Assert.Equal("lfm3:1.7b", handler.RecordedRequests[0].Model);
        Assert.Equal(false, handler.RecordedRequests[0].Think);
    }

    [Theory]
    [InlineData("!miou", "Execução A", "B")]
    [InlineData("!miou", "Rush B", "A")]
    [InlineData("miou a call", "Split A", "B")]
    [InlineData("gira pro b", "Execução A", "B")]
    [InlineData("rotaciona pro a", "Rush B", "A")]
    public void VoiceCommandBridge_ResolveSilentRotateTargetSite_RespectsIntentAndCurrentTactic(
        string command,
        string currentTactic,
        string expectedSite)
    {
        string result = VoiceCommandBridge.ResolveSilentRotateTargetSite(command, currentTactic);
        Assert.Equal(expectedSite, result);
    }
}
