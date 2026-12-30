using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Perception;
using CsBotManager.PositioningV4;
using Xunit;

namespace CsBotManager.Tests;

public class Wave2PerformanceEquivalenceTests
{
    private static string FindRepoMapProfilesDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "CsBotManager", "MapProfiles");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("src/CsBotManager/MapProfiles não encontrado.");
    }

    // ==================== PERF-01 ====================

    [Fact]
    public void Perf01_PositioningV4TelemetryLogger_AsyncFlush_PreservesCountOrderAndValidJsonl()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), $"csbot_perf01_{Guid.NewGuid():N}");
        try
        {
            const int count = 120;
            string tracePath;
            using (var logger = new PositioningV4TelemetryLogger(tmpDir))
            {
                tracePath = logger.TraceFilePath;
                for (int i = 0; i < count; i++)
                {
                    logger.RecordTickTrace(new { seq = i, tick = 1000 + i, msg = $"trace_{i}" });
                }
                logger.RecordEvent("TEST_EVENT", 1, 1120, new { ok = true });
                logger.FlushTraceQueue(TimeSpan.FromSeconds(5));
                logger.PersistSummary(0, 0);

                Assert.Equal(count, logger.TickTraceRecordsWritten);
                Assert.Equal(0, logger.TraceOverflowCount);
                Assert.Equal(0, logger.TraceWriteErrors);
            }

            Assert.True(File.Exists(tracePath));
            Assert.Contains("positioning_v4_tick_trace_", Path.GetFileName(tracePath));
            byte[] rawBytes = File.ReadAllBytes(tracePath);
            Assert.False(rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF, "JSONL não deve emitir UTF-8 BOM.");
            var lines = File.ReadAllLines(tracePath).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
            Assert.Equal(count, lines.Length);

            for (int i = 0; i < count; i++)
            {
                using var doc = JsonDocument.Parse(lines[i]);
                Assert.Equal(i, doc.RootElement.GetProperty("seq").GetInt32());
                Assert.Equal(1000 + i, doc.RootElement.GetProperty("tick").GetInt32());
            }

            string summaryPath = Path.Combine(tmpDir, "positioning_v4_full_route_summary.json");
            using var sdoc = JsonDocument.Parse(File.ReadAllText(summaryPath));
            Assert.Equal(count, sdoc.RootElement.GetProperty("tick_trace_records_written").GetInt32());
            Assert.Equal(0, sdoc.RootElement.GetProperty("trace_overflow_count").GetInt32());
            Assert.Equal(0, sdoc.RootElement.GetProperty("trace_write_errors").GetInt32());
            Assert.Equal(1, sdoc.RootElement.GetProperty("total_events").GetInt32());
        }
        finally
        {
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
        }
    }

    // ==================== PERF-05 ====================

    [Fact]
    public void Perf05_MapProfileManager_PreIndexedSnapshot_PreservesZonesSpotsOrderAndSetSpotsForTesting()
    {
        var mgr = new MapProfileManager();
        mgr.LoadProfile("de_mirage", FindRepoMapProfilesDir());

        // Case-insensitive lookup + valores exatos de Mirage
        var zoneA = mgr.GetPlantZone("a");
        var zoneB = mgr.GetPlantZone("B");
        Assert.NotNull(zoneA);
        Assert.NotNull(zoneB);
        Assert.Equal(-400.0f, zoneA!.Center.X, precision: 1);
        Assert.Equal(-1800.0f, zoneB!.Center.X, precision: 1);

        // Spots ordenados com IsOpen == false antes de IsOpen == true (OrderBy(s => s.IsOpen ? 1 : 0))
        var spotsA = mgr.GetPlantSpotsForSite("A");
        Assert.True(spotsA.Count >= 2);
        Assert.False(spotsA[0].IsOpen);

        // Escape seguro com e sem bomba
        var noBombCt = mgr.SelectSafeEscapeSpot(0f, 0f, -168f, "CT", null, null, null);
        Assert.NotNull(noBombCt);
        var withBombCt = mgr.SelectSafeEscapeSpot(-400f, -2100f, -170f, "CT", -400f, -2100f, -170f);
        Assert.NotNull(withBombCt);

        // SetSpotsForTesting deve rebuildar snapshot atomicamente
        var customSpot = new TacticalSpot
        {
            Id = "custom_safe_test",
            Side = "CT",
            Sector = "Base CT",
            X = -2000f,
            Y = -2000f,
            Z = -168f
        };
        mgr.SetSpotsForTesting(new[] { customSpot });
        var escAfter = mgr.SelectSafeEscapeSpot(-400f, -2100f, -170f, "CT", -400f, -2100f, -170f);
        Assert.Equal("custom_safe_test", escAfter.Id);

        // LoadProfile novamente restaura índice completo
        mgr.LoadProfile("de_mirage", FindRepoMapProfilesDir());
        Assert.NotNull(mgr.GetSpotById("a_triple_box_hold"));
    }

    // ==================== PERF-06 ====================

    [Fact]
    public void Perf06_PerceptionAndIntelService_PreservesStableOrderTieBreakAndSmokeOcclusion()
    {
        // SelectTargetWithHysteresis: em empate exato, vence o menor índice (OrderBy estável -> < estrito)
        var tied = new List<(int TargetSlot, float Score)>
        {
            (7, 1.5f),
            (3, 1.5f),
            (9, 2.0f),
        };
        int chosen = PerceptionAndIntelService.SelectTargetWithHysteresis(tied, null, null, out bool hyst);
        Assert.Equal(7, chosen);
        Assert.False(hyst);

        // GetFreshHostileAudioCues: insertion sort estável descendente preserva ordem original em empates
        var svc = new PerceptionAndIntelService();
        svc.ResetForRound(1);
        svc.RecordTeamAudioCueDirect(new AudioCue(1, 1, CsTeam.CounterTerrorist, CsTeam.Terrorist, "B Apps", new GroundOrigin(-1800, 600, -48), AudioCueKind.Footstep, 10.0f, 15.0f, 0.8f, false));
        svc.RecordTeamAudioCueDirect(new AudioCue(1, 1, CsTeam.CounterTerrorist, CsTeam.Terrorist, "Mid", new GroundOrigin(-500, -500, -168), AudioCueKind.Footstep, 10.0f, 15.0f, 0.8f, false));
        svc.RecordTeamAudioCueDirect(new AudioCue(1, 1, CsTeam.CounterTerrorist, CsTeam.Terrorist, "Ramp A", new GroundOrigin(-200, -1600, -168), AudioCueKind.WeaponFire, 11.0f, 16.0f, 0.9f, false));

        var cues = svc.GetFreshHostileAudioCues(1, CsTeam.CounterTerrorist, now: 11.2f);
        Assert.Equal(3, cues.Count);
        Assert.Equal("Ramp A", cues[0].HeardSectorId);
        Assert.Equal("B Apps", cues[1].HeardSectorId);
        Assert.Equal("Mid", cues[2].HeardSectorId);

        // EvaluateSectorAudioPressure com sort único estável
        var listeners = new Dictionary<int, GroundOrigin> { [1] = new GroundOrigin(-1800, 300, -160) };
        var pressure = svc.EvaluateSectorAudioPressure(CsTeam.CounterTerrorist, "B Apps", "B", listeners, now: 11.2f, hasOtherSitePressureRecent: false);
        Assert.Equal(1, pressure.EstimatedDistinctSources);

        // IsSegmentOccludedByAnySmoke sem alocação de lista
        svc.RegisterSmokeDetonated(101, -500f, -1000f, -168f, now: 10.0f, durationSeconds: 18f);
        svc.RegisterSmokeDetonated(102, -1500f, 300f, -168f, now: 1.0f, durationSeconds: 2f); // expirada em t=12
        Assert.True(svc.IsSegmentOccludedByAnySmoke(-500f, -1300f, -120f, -500f, -700f, -120f, now: 12.0f));
        Assert.False(svc.IsSegmentOccludedByAnySmoke(-1500f, 100f, -120f, -1500f, 500f, -120f, now: 12.0f));
    }

    // ==================== PERF-07 ====================

    [Fact]
    public async Task Perf07_LiveRadarTelemetryService_LockFreeReadersAndSerializedWriters_StayConsistent()
    {
        var svc = new LiveRadarTelemetryService(null!, null!, null!, null!, () => new TacticalPlan(), null);
        bool stop = false;
        int readerErrors = 0;

        var readerTask = Task.Run(() =>
        {
            while (!System.Threading.Volatile.Read(ref stop))
            {
                try
                {
                    var bytes = svc.GetLatestStateBytes();
                    using var doc = JsonDocument.Parse(bytes);
                    _ = doc.RootElement.ValueKind;
                }
                catch
                {
                    System.Threading.Interlocked.Increment(ref readerErrors);
                }
            }
        });

        for (int i = 0; i < 60; i++)
        {
            svc.UpdatePausedStateImmediate((i % 2) == 0);
            svc.UpdateDebugStateImmediate((i % 3) == 0);
            svc.UpdateHumanPositionStateImmediate(false, string.Empty, "CT_STANDARD_2_1_2_BALANCED", "Padrão", "CT");
        }
        svc.UpdatePausedStateImmediate(false);
        svc.UpdateDebugStateImmediate(true);

        System.Threading.Volatile.Write(ref stop, true);
        await readerTask;

        Assert.Equal(0, readerErrors);
        using var finalDoc = JsonDocument.Parse(svc.GetLatestStateBytes());
        Assert.False(finalDoc.RootElement.GetProperty("is_paused").GetBoolean());
        Assert.True(finalDoc.RootElement.GetProperty("is_debug_active").GetBoolean());
    }
}
