using System.Text.Json;
using CsBotManager.Combat;
using Xunit;

namespace CsBotManager.Tests;

public sealed class DuelTelemetrySanityTests
{
    [Fact]
    public void FrenteC_Direct1v1Kill_ProducesOneWinOneLossAndNoCrossfireInflation()
    {
        var ctrl = new ProDuelAndPreAimController();

        // Bot 1 sees Bot 2, Bot 2 sees Bot 1, and Bot 2 also saw Bot 3 earlier (stale > 1.5s) AND Bot 4 (active crossfire)
        ctrl.RecordVisualEncounterTick(2, "Bot2", 3, "weapon_ak47", 0f, 0f, 0f, 0f, 64f, 400f, 0f, 64f, 0f, 10.0f);
        ctrl.RecordVisualEncounterTick(1, "Bot1", 2, "weapon_m4a1_silencer", 0f, 0f, 0f, 0f, 64f, 400f, 0f, 64f, 20f, 15.0f);
        ctrl.RecordVisualEncounterTick(2, "Bot2", 1, "weapon_ak47", 0f, 180f, 400f, 0f, 64f, 0f, 0f, 64f, 15f, 15.0f);
        ctrl.RecordVisualEncounterTick(2, "Bot2", 4, "weapon_ak47", 0f, 170f, 400f, 0f, 64f, 0f, 100f, 64f, 15f, 15.1f);

        // Bot 1 kills Bot 2 at t=15.3 -> must produce EXACTLY 1 Win (Bot1) and 1 Loss (Bot2), NOT 3 Losses!
        ctrl.RecordDeathOutcome(killerSlot: 1, victimSlot: 2, now: 15.3f);

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(ctrl.BuildSummarySnapshot()));
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("wins").GetInt32());
        Assert.Equal(1, root.GetProperty("losses").GetInt32());
        Assert.Equal(2, root.GetProperty("finished_duels").GetInt32());
        Assert.Equal(1, root.GetProperty("crossfire_duels").GetProperty("third_party_disengages").GetInt32());
        Assert.Equal(1, root.GetProperty("disengages_timeout").GetInt32());
    }

    [Fact]
    public void FrenteC_SeparatesPreAlignedFromFlickAcquisitionAndTracksHitsAndInterference()
    {
        var ctrl = new ProDuelAndPreAimController();

        // Encounter A: starts already aligned (error ~0 deg <= 3.5 deg)
        ctrl.RecordVisualEncounterTick(1, "Bot1", 5, "weapon_ak47", 0f, 0f, 0f, 0f, 64f, 500f, 0f, 64f, 0f, 20.0f);
        ctrl.RecordShotFired(1, speed2D: 10f, now: 20.1f, shotAngularErrorDeg: 1.2f, externalLookAtActive: false);
        ctrl.RecordDamageHit(1, 5, damage: 108, hitgroup: 1, now: 20.12f);

        // Encounter B: starts 18 deg off target -> requires flick, acquires at t=21.25 (250ms)
        ctrl.RecordVisualEncounterTick(2, "Bot2", 6, "weapon_ak47", 0f, 18f, 0f, 0f, 64f, 500f, 0f, 64f, 180f, 21.0f);
        ctrl.RecordVisualEncounterTick(2, "Bot2", 6, "weapon_ak47", 0f, 2f, 0f, 0f, 64f, 500f, 0f, 64f, 25f, 21.25f);
        ctrl.RecordShotFired(2, speed2D: 25f, now: 21.26f, shotAngularErrorDeg: 2.0f, externalLookAtActive: true);

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(ctrl.BuildSummarySnapshot()));
        var acq = doc.RootElement.GetProperty("acquisition");
        Assert.Equal(1, acq.GetProperty("pre_aligned_at_tick0_count").GetInt32());
        Assert.Equal(1, acq.GetProperty("flick_required_count").GetInt32());
        Assert.InRange(acq.GetProperty("p50_flick_acquisition_ms").GetSingle(), 240f, 260f);

        var fire = doc.RootElement.GetProperty("firing_and_tracking");
        Assert.Equal(2, fire.GetProperty("total_shots").GetInt32());
        Assert.Equal(1, fire.GetProperty("total_hits").GetInt32());
        Assert.Equal(1, fire.GetProperty("headshot_hits").GetInt32());
        Assert.Equal(1, fire.GetProperty("external_lookat_interference_shots").GetInt32());
    }
}
