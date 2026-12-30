using System.Text.Json;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Commands;
using CsBotManager.Diagnostics;
using CsBotManager.Domain.Contracts;
using CsBotManager.Domain.Maps;
using CsBotManager.Native;
using CsBotManager.Perception;
using CsBotManager.PositioningV4.Contracts;
using CsBotManager.PositioningV4.CtFullTeam;
using CsBotManager.Serialization;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public class Wave5ArchitectureAndMultiMapTests
{
    private static string RepoRoot => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private sealed class FakeNativeMemoryBridge : INativeBotMemoryBridge
    {
        public nint LastStatePtr { get; set; }
        public (float X, float Y, float Z) Goal { get; set; }
        public int RouteType { get; set; }
        public int PathLength { get; set; } = 7;
        public int Task { get; set; } = 1;
        public int WriteCount { get; private set; }

        public bool IsSafeHandle(nint handle) => handle > 0x10000;
        public nint ReadCurrentStatePtr(nint botHandle) => LastStatePtr;
        public (float X, float Y, float Z) ReadMoveToGoal(nint botHandle) => Goal;
        public void WriteMoveToGoalAndRouteType(nint botHandle, float x, float y, float z, int routeType)
        {
            Goal = (x, y, z);
            RouteType = routeType;
            WriteCount++;
        }
        public void WriteMoveToGoal(nint botHandle, float x, float y, float z)
        {
            Goal = (x, y, z);
            WriteCount++;
        }
        public int ReadPathLength(nint botHandle) => PathLength;
        public int ReadTask(nint botHandle) => Task;
        public string ResolveStateName(nint botHandle, nint statePtr) =>
            (statePtr - botHandle) == UnsafeCcsBotMemoryBridge.OffsetMoveToState ? "MoveTo" : "Other";
        public bool TryVerifyServerDllSha256(string serverDllPath, string expectedSha256Hex, out string actualSha256Hex)
        {
            actualSha256Hex = expectedSha256Hex;
            return true;
        }
    }

    private sealed class MockDust2Catalog : IMapTacticalCatalog
    {
        public string MapName => "de_dust2";
        public IReadOnlyList<CtTacticBlueprint> CtTactics => Array.Empty<CtTacticBlueprint>();
        public IReadOnlyList<TrTacticBlueprint> TrTactics => Array.Empty<TrTacticBlueprint>();
        public bool TryRouteMapSpecificLexicalCall(CsTeam team, string normalizedText, out string matchedTacticId, out string matchedReason)
        {
            if (normalizedText.Contains("varanda", StringComparison.OrdinalIgnoreCase))
            {
                matchedTacticId = "DUST2_MOCK_LONG_A_CAT";
                matchedReason = "MockDust2Lexical";
                return true;
            }
            matchedTacticId = string.Empty;
            matchedReason = string.Empty;
            return false;
        }
    }

    [Fact]
    public void Auth04_FakeMemoryBridge_IsolatesAllPointerReadsAndWrites()
    {
        var fake = new FakeNativeMemoryBridge
        {
            LastStatePtr = 0x20000 + UnsafeCcsBotMemoryBridge.OffsetMoveToState,
            Goal = (10f, 20f, 30f),
            PathLength = 12,
            Task = 1
        };

        try
        {
            NativeCcsBotLocomotionBridge.MemoryBridge = fake;
            nint h = 0x20000;
            Assert.Equal("MoveTo", NativeCcsBotLocomotionBridge.GetNativeStateName(h));
            Assert.Equal(new[] { 10f, 20f, 30f }, NativeCcsBotLocomotionBridge.GetMoveToGoal(h));
            Assert.Equal(12, NativeCcsBotLocomotionBridge.GetNativePathLength(h));
            Assert.Equal(1, NativeCcsBotLocomotionBridge.GetNativeTask(h));
            Assert.Equal("UNAVAILABLE", NativeCcsBotLocomotionBridge.GetNativeStateName(0x10));

            fake.WriteMoveToGoalAndRouteType(h, 100f, 200f, -50f, NativeCcsBotLocomotionBridge.RouteTypeFastest);
            Assert.Equal(1, fake.WriteCount);
            Assert.Equal(new[] { 100f, 200f, -50f }, NativeCcsBotLocomotionBridge.GetMoveToGoal(h));
            Assert.Equal(NativeCcsBotLocomotionBridge.RouteTypeFastest, fake.RouteType);
        }
        finally
        {
            NativeCcsBotLocomotionBridge.ResetMemoryBridgeToDefault();
        }
    }

    [Fact]
    public void Auth04_OnlyUnsafeCcsBotMemoryBridge_ContainsUnsafeKeyword()
    {
        string srcDir = Path.Combine(RepoRoot, "src", "CsBotManager");
        var offending = new List<string>();
        foreach (string file in Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(RepoRoot, file).Replace('\\', '/');
            if (rel.Equals("src/CsBotManager/Native/INativeBotMemoryBridge.cs", StringComparison.OrdinalIgnoreCase))
                continue;

            string text = File.ReadAllText(file);
            // Remove comentários de linha/bloco antes de checar a palavra-chave unsafe
            string noComments = Regex.Replace(text, @"//[^\r\n]*|/\*[\s\S]*?\*/", string.Empty);
            if (Regex.IsMatch(noComments, @"\bunsafe\b"))
            {
                offending.Add(rel);
            }
        }
        Assert.Empty(offending);
    }

    [Fact]
    public void Map02_And_Map05_RegistriesSwitchToMockDust2ProfileAndReset()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"csbot_w5_d2_{Guid.NewGuid():N}");
        string? prevRegDir = NavGraphFileLocator.RegisteredSearchDirectory;
        try
        {
            string profilesDir = Path.Combine(tempDir, "MapProfiles");
            Directory.CreateDirectory(profilesDir);
            var mockProfile = new MapProfile
            {
                MapName = "de_dust2",
                FriendlyName = "Dust II Mock",
                Spots = new List<TacticalSpot>
                {
                    new() { Id = "d2_a_hold", Name = "A Hold", Sector = "Bomb A", Side = "CT", AssociatedBombsite = "A", X = 1100f, Y = 2400f, Z = 90f }
                },
                Chokepoints = new List<MapChokepoint>
                {
                    new() { Id = "d2_long_a", Name = "Long A", Sector = "Fundo A", AssociatedBomb = "A", X = 1200f, Y = 500f, Z = 0f, Synonyms = new() { "fundo" } }
                },
                PlantZones = new Dictionary<string, MapPlantZone>(StringComparer.OrdinalIgnoreCase)
                {
                    ["A"] = new()
                    {
                        Center = new MapVector3 { X = 1100f, Y = 2400f, Z = 90f },
                        BoundsMin = new MapVector3 { X = 900f, Y = 2200f, Z = 0f },
                        BoundsMax = new MapVector3 { X = 1300f, Y = 2600f, Z = 200f },
                        Radius2D = 250f
                    }
                }
            };
            File.WriteAllText(Path.Combine(profilesDir, "de_dust2.json"), JsonSerializer.Serialize(mockProfile, CsBotJsonOptions.Indented));

            var mgr = new MapProfileManager();
            mgr.LoadProfile("de_dust2", tempDir);

            var sectorCls = SectorClassifierRegistry.Active;
            Assert.Equal("de_dust2", sectorCls.MapName);
            var res = sectorCls.Classify(1100f, 2400f, 90f);
            Assert.True(res.IsPlantZone);
            Assert.Equal("A", res.AssociatedBomb);
            Assert.True(sectorCls.IsInsideBombsitePlantPerimeter(1100f, 2400f, 90f, "A", false, null, out _, out _));

            var utilRes = MapUtilityTargetRegistry.Active;
            Assert.Equal("de_dust2", utilRes.MapName);
            Assert.True(UtilityLineupTaskCoordinator.TryResolveTacticalUtilityTarget("fundo", "smoke", out float tx, out float ty, out float tz, out string sid));
            Assert.Equal("d2_long_a", sid);
            Assert.Equal(1200f, tx);
            Assert.Equal(500f, ty);
            Assert.Equal(0f, tz);

            SectorClassifierRegistry.ResetToMirageDefault();
            MapUtilityTargetRegistry.ResetToMirageDefault();
            Assert.Equal("de_mirage", SectorClassifierRegistry.Active.MapName);
            Assert.Equal("de_mirage", MapUtilityTargetRegistry.Active.MapName);
            Assert.True(UtilityLineupTaskCoordinator.TryResolveTacticalUtilityTarget("mercado", "smoke", out float mx, out float my, out _, out _));
            Assert.Equal(-1776.2f, mx);
            Assert.Equal(-622.2f, my);
        }
        finally
        {
            NavGraphFileLocator.RegisterSearchDirectory(prevRegDir);
            SectorClassifierRegistry.ResetToMirageDefault();
            MapUtilityTargetRegistry.ResetToMirageDefault();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Map03_NavGraphFileLocator_NoHardcodedPathsAndResolvesMirage()
    {
        Assert.Equal("de_dust2_nav_graph.json", NavGraphFileLocator.BuildFileName("workshop/12345/de_dust2"));
        string? resolved = NavGraphFileLocator.ResolveFirstExistingPath("de_mirage");
        Assert.NotNull(resolved);
        Assert.True(File.Exists(resolved));

        string navSource = File.ReadAllText(Path.Combine(RepoRoot, "src", "CsBotManager", "NavMeshGraph.cs"));
        Assert.DoesNotContain(@"E:\CS2_AI_Server", navSource, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"C:\Users\ricar", navSource, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Map03_NavGraphFileLocator_RegisteredSearchDirectoryResolvesNavAndCtProfiles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"csbot_w5_reg_{Guid.NewGuid():N}");
        string? prevDir = NavGraphFileLocator.RegisteredSearchDirectory;
        try
        {
            string profilesDir = Path.Combine(tempDir, "MapProfiles");
            Directory.CreateDirectory(profilesDir);
            string navPath = Path.Combine(profilesDir, "de_regtest_nav_graph.json");
            string ctPath = Path.Combine(profilesDir, "de_regtest_ct_v4_traversal_profiles.json");
            File.WriteAllText(navPath, "{}");
            File.WriteAllText(ctPath, "{}");

            NavGraphFileLocator.RegisterSearchDirectory(tempDir);
            Assert.Equal(Path.GetFullPath(navPath), Path.GetFullPath(NavGraphFileLocator.ResolveFirstExistingPath("de_regtest")!));
            Assert.Equal(Path.GetFullPath(ctPath), Path.GetFullPath(PositioningV4CtEdgeProfileLoader.ResolveFirstExistingPath("de_regtest")!));
        }
        finally
        {
            NavGraphFileLocator.RegisterSearchDirectory(prevDir);
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Map04_BuiltInSafeSpots_ConsolidatedInMapProfileManager()
    {
        var ct = MapProfileManager.GetBuiltInSafeSpot("CT");
        var tr = MapProfileManager.GetBuiltInSafeSpot("TR");
        Assert.Equal("ct_spawn_safe", ct.Id);
        Assert.Equal(-1299.0f, ct.X);
        Assert.Equal(-1160.9f, ct.Y);
        Assert.Equal(-168.0f, ct.Z);
        Assert.Equal("tr_spawn_safe", tr.Id);
        Assert.Equal(1350.0f, tr.X);
    }

    [Fact]
    public void Map06_CatalogRegistryAndPlayableBounds_ExtensibleWithoutMirageCoupling()
    {
        try
        {
            MapTacticalCatalogRegistry.Register(new MockDust2Catalog());
            var cat = MapTacticalCatalogRegistry.GetForMap("de_dust2");
            Assert.Equal("de_dust2", cat.MapName);

            var parsed = UnifiedHumanCommandRouter.Parse("rush varanda");
            string? routed = HumanChatTacticalDispatcher.ResolveTacticIdForCommand(
                CsTeam.Terrorist, "rush varanda", parsed, prefixCmd: null, mapName: "de_dust2");
            Assert.Equal("DUST2_MOCK_LONG_A_CAT", routed);

            var custom = new MapPlayableBounds { MapName = "de_wave5_mock", MinSafeX = -1000f, MaxSafeX = 1000f };
            MapPlayableBounds.RegisterBounds(custom);
            Assert.True(MapPlayableBounds.TryGetBoundsForMap("de_wave5_mock", out var found));
            Assert.Equal(-1000f, found.MinSafeX);
        }
        finally
        {
            MapTacticalCatalogRegistry.Unregister("de_dust2");
            MapPlayableBounds.UnregisterBounds("de_wave5_mock");
        }
    }

    [Fact]
    public void Map07_MirageCtV4Json_ExactParityWithEmbeddedAndFailClosedOnMismatch()
    {
        string jsonPath = Path.Combine(RepoRoot, "src", "CsBotManager", "MapProfiles", "de_mirage_ct_v4_traversal_profiles.json");
        Assert.True(File.Exists(jsonPath));

        var embedded = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        bool loadedOk = PositioningV4CtEdgeProfileLoader.TryLoadFromFile(
            jsonPath,
            PositioningV4CtEdgeProfileRegistry.MirageMapId,
            PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
            out var loaded,
            out string err);

        Assert.True(loadedOk, err);
        Assert.NotNull(loaded);
        Assert.Equal(embedded.ProfileCount, loaded!.ProfileCount);
        Assert.Equal(embedded.PortalChainCount, loaded.PortalChainCount);

        var cached = PositioningV4CtEdgeProfileRegistry.GetCachedForMap(PositioningV4CtEdgeProfileRegistry.MirageMapId);
        Assert.Equal(embedded.ProfileCount, cached.ProfileCount);
        Assert.Equal(embedded.PortalChainCount, cached.PortalChainCount);

        var pairs = new[]
        {
            (1737, 1733), (1735, 1733), (1557, 1556), (1535, 1451),
            (1449, 1451), (1325, 1387), (2480, 2441), (2272, 2179)
        };
        foreach (var (s, d) in pairs)
        {
            Assert.True(embedded.TryGetProfile(PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, s, d, out var ep, out _));
            Assert.True(loaded.TryGetProfile(PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, s, d, out var lp, out _));
            Assert.Equal(ep!.Kind, lp!.Kind);
            Assert.Equal(ep.SemanticClass, lp.SemanticClass);
            Assert.Equal(ep.Key.EdgeDigest, lp.Key.EdgeDigest);
            Assert.Equal(ep.EntryTarget, lp.EntryTarget);
            Assert.Equal(ep.ExitTarget, lp.ExitTarget);
            Assert.Equal(ep.LocalTimeoutMs, lp.LocalTimeoutMs);
        }

        // Superseded legacy edge remains blocked & area 1733 forbidden
        Assert.False(loaded.TryGetProfile(PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1451, 1449, out _, out _));
        Assert.True(loaded.IsAreaForbiddenForCtV4(PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1733));

        // PortalChain parity + polygon validator
        Assert.True(loaded.TryGetPortalChain(PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1451, 1446, out var chain, out _));
        Assert.Equal(new[] { 1451, 1449, 1448, 1445, 1446 }, chain!.AllowedAreaSequence);

        // Fail-closed checks
        string rawJson = File.ReadAllText(jsonPath);
        Assert.False(PositioningV4CtEdgeProfileLoader.TryLoadFromJson(rawJson, "de_dust2", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, out _, out var e1));
        Assert.Equal("MAP_ID_MISMATCH", e1);
        Assert.False(PositioningV4CtEdgeProfileLoader.TryLoadFromJson(rawJson, "de_mirage", "deadbeef", PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, out _, out var e2));
        Assert.Equal("NAVMESH_SHA256_MISMATCH", e2);
        Assert.False(PositioningV4CtEdgeProfileLoader.TryLoadFromJson(rawJson, "de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, "bad_digest", out _, out var e3));
        Assert.Equal("EVIDENCE_DIGEST_MISMATCH", e3);
        Assert.False(PositioningV4CtEdgeProfileLoader.TryLoadFromJson("{}", "de_mirage", null, null, out _, out var e4));
        Assert.Equal("INVALID_SCHEMA", e4);
    }

    [Fact]
    public void Mod01_02_03_SerializationWorldPointAndAuthorityContract()
    {
        var order = new BotTacticalOrder { TargetArea = "Bombsite A", Stance = EngagementStance.JIGGLE_INFO };
        string json = JsonSerializer.Serialize(order, CsBotJsonOptions.Indented);
        Assert.Contains("\"target_area\"", json);
        var roundtrip = JsonSerializer.Deserialize<BotTacticalOrder>(json, CsBotJsonOptions.CaseInsensitive);
        Assert.Equal("Bombsite A", roundtrip!.TargetArea);
        Assert.Equal(EngagementStance.JIGGLE_INFO, roundtrip.Stance);

        IWorldPoint3D p1 = new MapVector3 { X = 0f, Y = 0f, Z = 0f };
        IWorldPoint3D p2 = new CtVec3(3f, 4f, 0f);
        IWorldPoint3D p3 = new GroundOrigin(0f, 0f, 12f);
        IWorldPoint3D p4 = new EyePosition(0f, 0f, 76f);
        IWorldPoint3D p5 = new WorldAimPoint(3f, 4f, 12f, AimPointSource.ObservedEnemyPose);
        Assert.Equal(5f, p1.Distance2DTo(p2), 3);
        Assert.Equal(13f, p2.Distance3DTo(p3), 3);
        Assert.Equal(76f, p4.ToCsVector().Z);
        Assert.Equal(5f, p3.Distance2DTo(p5), 3);

        IPositioningAuthorityLeaseSummary summary = new PositioningAuthorityLeaseSnapshot("V4_CT", 3, true, PositioningAuthorityPhaseKind.Active, "hash123");
        Assert.True(summary.IsActive);
        Assert.Equal(PositioningAuthorityPhaseKind.Active, summary.PhaseKind);
    }

    [Fact]
    public void Arq02_03_DefuseTraceWriterAndSlotStore_IsolatedAndDeterministic()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"csbot_w5_test_{Guid.NewGuid():N}");
        try
        {
            string tracePath = Path.Combine(tempDir, "defuse_trace.jsonl");
            var writer = new DefuseTraceWriter(tracePath, Path.Combine(tempDir, "flag.missing"));
            writer.EnqueueLine("{\"ok\":true}");
            writer.FlushSync();
            Assert.True(File.Exists(tracePath));
            Assert.Contains("\"ok\":true", File.ReadAllText(tracePath));

            var store = new NativeLocomotionSlotStateStore();
            store.LastComputePathTickBySlot[4] = 123;
            store.LastWrittenGoalBySlot[4] = (1f, 2f, 3f);
            store.ClearSlot(4);
            Assert.Empty(store.LastComputePathTickBySlot);
            Assert.Empty(store.LastWrittenGoalBySlot);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
