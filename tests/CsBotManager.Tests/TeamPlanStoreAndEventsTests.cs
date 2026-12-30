using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Telemetry;
using Xunit;

namespace CsBotManager.Tests;

public class TeamPlanStoreAndEventsTests
{
    [Fact]
    public void TeamPlanStore_IsolatesCtAndTrPlansStrictly()
    {
        var store = new TeamPlanStore();
        store.ResetForMatch("match_01");
        store.ResetForRound(7);

        var ctPlan = new TacticalPlan { SelectedTactic = "CT_STANDARD_2_1_2_BALANCED", TacticName = "CT 2-1-2" };
        var trPlan = new TacticalPlan { SelectedTactic = "TR_EXEC_B_APARTMENTS_RUSH", TacticName = "TR Rush B" };

        var ctTicket = store.BeginTicket(CsTeam.CounterTerrorist, CommandDomain.Plan, 76561198000000001UL, 1, 100);
        var trTicket = store.BeginTicket(CsTeam.Terrorist, CommandDomain.Plan, 76561198000000002UL, 2, 101);

        Assert.True(store.TryCommitPlan(ctTicket, ctPlan, out string ctErr), ctErr);
        Assert.True(store.TryCommitPlan(trTicket, trPlan, out string trErr), trErr);

        Assert.Same(ctPlan, store.GetPlanForTeam(CsTeam.CounterTerrorist));
        Assert.Same(trPlan, store.GetPlanForTeam(CsTeam.Terrorist));
        Assert.NotSame(store.GetPlanForTeam(CsTeam.CounterTerrorist), store.GetPlanForTeam(CsTeam.Terrorist));
    }

    [Fact]
    public void TeamPlanStore_RejectsStaleTicketWhenNewerCommandArrives()
    {
        var store = new TeamPlanStore();
        store.ResetForMatch("match_02");
        store.ResetForRound(12);

        var slowLlmTicket = store.BeginTicket(CsTeam.CounterTerrorist, CommandDomain.Plan, 76561198000000001UL, 1, 200);
        var fastLexicalTicket = store.BeginTicket(CsTeam.CounterTerrorist, CommandDomain.Plan, 76561198000000001UL, 1, 205);

        var fastPlan = new TacticalPlan { SelectedTactic = "CT_STACK_A" };
        var slowPlan = new TacticalPlan { SelectedTactic = "CT_STACK_B" };

        Assert.True(store.TryCommitPlan(fastLexicalTicket, fastPlan, out _));
        Assert.False(store.TryCommitPlan(slowLlmTicket, slowPlan, out string reason));
        Assert.Contains("SupersededTicket", reason);
        Assert.Equal("CT_STACK_A", store.GetPlanForTeam(CsTeam.CounterTerrorist)?.SelectedTactic);
    }

    [Fact]
    public void TeamPlanStore_RejectsStaleRoundTicketAfterReset()
    {
        var store = new TeamPlanStore();
        store.ResetForMatch("match_03");
        store.ResetForRound(3);

        var oldRoundTicket = store.BeginTicket(CsTeam.Terrorist, CommandDomain.Plan, 76561198000000001UL, 1, 500);
        store.ResetForRound(4);

        var latePlan = new TacticalPlan { SelectedTactic = "TR_OLD" };
        Assert.False(store.TryCommitPlan(oldRoundTicket, latePlan, out string reason));
        Assert.Contains("StaleRound", reason);
        Assert.Null(store.GetPlanForTeam(CsTeam.Terrorist));
    }

    [Fact]
    public void RuntimeEventAuditTracker_RecordsNullAndNonNullFieldsAndExportsJson()
    {
        var tracker = new RuntimeEventAuditTracker();
        tracker.Record("EventInfernoStartburn",
            ("Entityid", true, "412"),
            ("X", true, "-250"),
            ("Y", true, "-200"),
            ("Z", true, "-160"));
        tracker.Record("EventPlayerBlind",
            ("Userid", false, null),
            ("Attacker", true, "BotA"),
            ("BlindDuration", true, "2.40"));

        var snap = tracker.GetSnapshot();
        Assert.Equal(1, snap["EventInfernoStartburn"].TriggerCount);
        Assert.Equal(1, snap["EventPlayerBlind"].NullFieldCounts["Userid"]);
        Assert.Equal(1, snap["EventPlayerBlind"].NonNullFieldCounts["Attacker"]);

        string tmpDir = Path.Combine(Path.GetTempPath(), "csbot_audit_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            string outPath = tracker.ExportJson(tmpDir);
            Assert.True(File.Exists(outPath));
            string json = File.ReadAllText(outPath);
            Assert.Contains("EventInfernoStartburn", json);
            Assert.Contains("EventPlayerBlind", json);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }
}
