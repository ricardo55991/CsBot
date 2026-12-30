using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using CsBotManager.PositioningV4;
using CsBotManager.Telemetry;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class ObservabilityAndFreezeTimeTests : IDisposable
{
    private readonly string _tempDir;

    public ObservabilityAndFreezeTimeTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"csbot_obs_freeze_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        FreezeTimeC4AuditLogger.SetActiveInstance(null);
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void OBS01_DecisionTrace_WritesAllFiveStages_Utf8NoBom_AndDedupsTransitions()
    {
        using var logger = new DecisionTraceAuditLogger(_tempDir, "test_match_obs01", queueCapacity: 128);

        Assert.True(logger.Record(1, 100, 1.5f, 3, "TR", true, DecisionTraceStage.DECISION, DecisionTraceSubsystem.IGL, "c1", "IGL", "IGL", "TeamPlanStore", "TR_EXEC_A", "PLAN_COMMITTED", "Exec A"));
        Assert.True(logger.Record(1, 101, 1.51f, 3, "TR", true, DecisionTraceStage.INTENT, DecisionTraceSubsystem.POSITIONING_V4_TR, "c1", "PositioningV4", "", "V4_TR", "MoveTo", "REQUESTED", "portal", dedupByTransition: true));
        // Duplicate transition on same slot should be deduped.
        Assert.False(logger.Record(1, 102, 1.53f, 3, "TR", true, DecisionTraceStage.INTENT, DecisionTraceSubsystem.POSITIONING_V4_TR, "c1", "PositioningV4", "", "V4_TR", "MoveTo", "REQUESTED", "portal", dedupByTransition: true));
        Assert.True(logger.Record(1, 103, 1.55f, 3, "TR", true, DecisionTraceStage.AUTHORITY, DecisionTraceSubsystem.MOVEMENT_ARBITRATOR, "c1", "PositioningV4", "PositioningV4", "V4_TR", "MoveTo:V4", "MOVING", "", dedupByTransition: true));
        Assert.True(logger.Record(1, 104, 1.56f, 3, "TR", true, DecisionTraceStage.PHYSICAL_ACTION, DecisionTraceSubsystem.UTILITY, "c1", "Utility", "Utility", "V4_TR", "Throw:smoke", "THROWN_CONFIRMED", "weapon_smokegrenade"));
        Assert.True(logger.Record(1, 105, 1.58f, 3, "TR", true, DecisionTraceStage.RESULT, DecisionTraceSubsystem.UTILITY, "c1", "Utility", "Utility", "V4_TR", "Complete:smoke", "COMPLETED", "moved=0.0u,ctrl=True"));

        Assert.True(logger.Flush(2000));
        Assert.Equal(5, logger.WrittenCount);
        Assert.Equal(1, logger.DedupSkippedCount);
        Assert.Equal(0, logger.DroppedCount);
        Assert.Equal(0, logger.WriteErrorCount);
        logger.Dispose();

        byte[] raw = File.ReadAllBytes(logger.FilePath);
        Assert.False(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF, "UTF-8 BOM detected!");
        var lines = File.ReadAllLines(logger.FilePath, Encoding.UTF8);
        Assert.Equal(5, lines.Length);

        var stages = lines.Select(l => JsonDocument.Parse(l).RootElement.GetProperty("stage").GetString()).ToArray();
        Assert.Equal(new[] { "DECISION", "INTENT", "AUTHORITY", "PHYSICAL_ACTION", "RESULT" }, stages);
    }

    [Fact]
    public void OBS01_DecisionTrace_QueueFull_NeverThrows_AndCountsDrops()
    {
        using var logger = new DecisionTraceAuditLogger(_tempDir, "test_match_overflow", queueCapacity: 64);
        int dropped = 0;
        for (int i = 0; i < 4000; i++)
        {
            if (!logger.Record(1, i, i * 0.015625f, i % 10, "CT", false, DecisionTraceStage.AUTHORITY, DecisionTraceSubsystem.MOVEMENT_ARBITRATOR, $"corr_{i}", "A", "B", "NONE", "Move", "MOVING", ""))
                dropped++;
        }
        Assert.True(logger.Flush(2000));
        Assert.Equal(dropped, logger.DroppedCount);
        Assert.Equal(logger.EnqueuedCount, logger.WrittenCount);
        Assert.Equal(0, logger.WriteErrorCount);
    }

    [Fact]
    public void TR04_ClassifyEpisode_CoversAllSevenCanonicalClassifications()
    {
        // 1. INSUFFICIENT_EVIDENCE
        Assert.Equal(FreezeTimeMovementClassification.INSUFFICIENT_EVIDENCE,
            FreezeTimeC4AuditLogger.ClassifyEpisode(new FreezeTimeSlotEpisode { HasSpawnSample = false }));
        Assert.Equal(FreezeTimeMovementClassification.INSUFFICIENT_EVIDENCE,
            FreezeTimeC4AuditLogger.ClassifyEpisode(new FreezeTimeSlotEpisode { HasSpawnSample = true, RoundFreezeEndTick = 0 }));

        // 2. POSITION_TELEPORT
        Assert.Equal(FreezeTimeMovementClassification.POSITION_TELEPORT,
            FreezeTimeC4AuditLogger.ClassifyEpisode(new FreezeTimeSlotEpisode
            {
                HasSpawnSample = true,
                RoundFreezeEndTick = 640,
                HasPositionTeleportDuringFreeze = true,
                HasVelocityOnlyTeleportDuringFreeze = true,
                HasAngleOnlyTeleportDuringFreeze = true
            }));

        // 3. EARLY_MOVEMENT
        Assert.Equal(FreezeTimeMovementClassification.EARLY_MOVEMENT,
            FreezeTimeC4AuditLogger.ClassifyEpisode(new FreezeTimeSlotEpisode
            {
                HasSpawnSample = true,
                RoundFreezeEndTick = 640,
                HasEarlyPhysicalMovement = true,
                FirstPhysicalMovementTick = 300
            }));

        // 4. VELOCITY_ONLY_TELEPORT (not misclassified as POSITION_TELEPORT!)
        Assert.Equal(FreezeTimeMovementClassification.VELOCITY_ONLY_TELEPORT,
            FreezeTimeC4AuditLogger.ClassifyEpisode(new FreezeTimeSlotEpisode
            {
                HasSpawnSample = true,
                RoundFreezeEndTick = 640,
                HasVelocityOnlyTeleportDuringFreeze = true,
                FirstPhysicalMovementTick = 640
            }));

        // 5. ANGLE_ONLY_TELEPORT (not misclassified as POSITION_TELEPORT!)
        Assert.Equal(FreezeTimeMovementClassification.ANGLE_ONLY_TELEPORT,
            FreezeTimeC4AuditLogger.ClassifyEpisode(new FreezeTimeSlotEpisode
            {
                HasSpawnSample = true,
                RoundFreezeEndTick = 640,
                HasAngleOnlyTeleportDuringFreeze = true,
                FirstPhysicalMovementTick = 640
            }));

        // 6. VISUAL_ARTIFACT
        Assert.Equal(FreezeTimeMovementClassification.VISUAL_ARTIFACT,
            FreezeTimeC4AuditLogger.ClassifyEpisode(new FreezeTimeSlotEpisode
            {
                HasSpawnSample = true,
                RoundFreezeEndTick = 640,
                HasSubUnitJitterOrRespawnOnly = true,
                MaxFreezeDisplacementUnits = 1.2f,
                FirstPhysicalMovementTick = 642
            }));

        // 7. NORMAL_FREEZE_RELEASE
        Assert.Equal(FreezeTimeMovementClassification.NORMAL_FREEZE_RELEASE,
            FreezeTimeC4AuditLogger.ClassifyEpisode(new FreezeTimeSlotEpisode
            {
                HasSpawnSample = true,
                RoundFreezeEndTick = 640,
                FirstPhysicalMovementTick = 641
            }));
    }

    [Fact]
    public void TR04_Logger_DistinguishesTeleportComponents_TracksFirstNavAndMove_AndWritesUtf8NoBom()
    {
        using var logger = new FreezeTimeC4AuditLogger(_tempDir, "test_match_tr04", registerAsGlobalActive: false);
        logger.OnRoundStart(1, 100, 1.56f);
        logger.OnPlayerSpawn(2, "TR", true, 1200f, -200f, -160f, 0f, 0f, 0f, 102, 1.59f, isFreezeTime: true);
        logger.OnPlayerSpawn(4, "TR", false, 1180f, -220f, -160f, 0f, 0f, 0f, 102, 1.59f, isFreezeTime: true);
        logger.OnPlayerSpawn(6, "CT", false, -1600f, -2200f, -250f, 0f, 0f, 0f, 102, 1.59f, isFreezeTime: true);

        // Slot 2 (C4): angle-only teleport (must NOT be classified as POSITION_TELEPORT)
        logger.RecordPawnTeleportRaw(2, hasPos: false, null, null, null, hasAng: true, hasVel: false, null, null, null, "MovementArbitrator.ApplyDefensiveWatchLookIfEligible", 120, 1.87f);
        // Slot 4: velocity-only teleport (must NOT be classified as POSITION_TELEPORT)
        logger.RecordPawnTeleportRaw(4, hasPos: false, null, null, null, hasAng: false, hasVel: true, 0f, 0f, 0f, "PositioningV4.ApplyIsolatedHoldStop", 121, 1.89f);
        // Slot 6: positional teleport during freeze
        logger.RecordPawnTeleportRaw(6, hasPos: true, -1500f, -2100f, -250f, hasAng: false, hasVel: false, null, null, null, "SpotTestRunner.Setup.ParkOtherBot", 122, 1.90f);

        // First nav order & physical move AFTER freeze end for C4 carrier
        logger.OnRoundFreezeEnd(1, 500, 7.81f);
        logger.ObservePlayerTick(2, "TR", true, 1200f, -200f, -160f, 0f, 0f, 0f, "MoveTo:V4", "PositioningV4", "V4_TR", "PostFreezeWindow", 502, 7.84f, isFreezeTime: false);
        logger.ObservePlayerTick(2, "TR", true, 1220f, -200f, -160f, 200f, 0f, 0f, "MoveTo:V4", "PositioningV4", "V4_TR", "PostFreezeWindow", 505, 7.89f, isFreezeTime: false);

        logger.FinalizeAndRecordRoundSummary(510, 7.97f, "TEST_END");
        Assert.True(logger.Flush(2000));
        string sumPath = logger.ExportSummaryJson();

        Assert.Equal(FreezeTimeMovementClassification.ANGLE_ONLY_TELEPORT, logger.GetEpisode(2)!.Classification);
        Assert.Equal(502, logger.GetEpisode(2)!.FirstNavOrderTick);
        Assert.Equal(505, logger.GetEpisode(2)!.FirstPhysicalMovementTick);
        Assert.Equal(FreezeTimeMovementClassification.VELOCITY_ONLY_TELEPORT, logger.GetEpisode(4)!.Classification);
        Assert.Equal(FreezeTimeMovementClassification.POSITION_TELEPORT, logger.GetEpisode(6)!.Classification);
        Assert.Equal(3, logger.TeleportEventsObserved);
        Assert.Equal(0, logger.WriteErrorCount);
        logger.Dispose();

        byte[] jsonlBytes = File.ReadAllBytes(logger.FilePath);
        Assert.False(jsonlBytes.Length >= 3 && jsonlBytes[0] == 0xEF && jsonlBytes[1] == 0xBB && jsonlBytes[2] == 0xBF);
        foreach (var ln in File.ReadAllLines(logger.FilePath, Encoding.UTF8))
        {
            using var doc = JsonDocument.Parse(ln);
            Assert.Equal("csbot.freeze_time_c4_audit.v1", doc.RootElement.GetProperty("schema").GetString());
        }
        using var sumDoc = JsonDocument.Parse(File.ReadAllText(sumPath, Encoding.UTF8));
        Assert.Equal(1, sumDoc.RootElement.GetProperty("total_rounds_summarized").GetInt32());
    }

    [Fact]
    public void Block5_FrozenInvariants_RemainIntact()
    {
        Assert.Equal(1, PositioningV4StuckAndRecoveryController.MaxRecoveriesPerPhase);
        Assert.Equal(2, PositioningV4StuckAndRecoveryController.MaxRecoveriesGlobal);
        Assert.Equal(38, PositioningV4StuckAndRecoveryController.MaxBodyBlockYieldTicks);
        Assert.Equal(64, PositioningV4StuckAndRecoveryController.StuckContinuousTicksThreshold);
        Assert.Equal(0.75f, FlashSafetyPolicy.MaxSafeAllyBlindDurationSeconds);
    }
}
