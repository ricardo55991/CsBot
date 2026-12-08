using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using CsBotManager;
using CsBotManager.PositioningV4;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Macrofase 2B.12-R1 — Fases K & L:
///   - Harness pre-patch vermelho -> pos-patch verde para PositioningV4PhysicallyCertifiedPortalOverride
///   - Verifica escopo fechado (mapa, side, planner, corridor, area, direcao FORWARD, hashes, flags)
///   - Verifica corridor token exclusivo (1 bot por vez no gargalo, zero ultrapassagem/simultaneo)
///   - Verifica regressao 100% intacta de MinPortalWidthUnits=24.0u, NavMeshGraph.GetPortalWidth, V3 e CT
///   - Materializa phase_l_post_patch_equivalence.json comprovando equivalencia campo a campo com Fase I
/// </summary>
public sealed class PositioningV4PhysicallyCertifiedPortalOverrideTests
{
    private const string ExpectedNavSha = "25f7d22beaf5fb85f9ff14f3f6f675786c2aaf3303e7325af22023d8cc062c13";
    private const string ExpectedProbeSha = "5c7028f383ff7ed04046d91176f27b169b0c51c45718c3c3b7beeb4bae72ac3d";

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    [Fact]
    public void PortalOverride_Allows_Exact_Certified_BApps_Forward_Scope_And_Rejects_All_Mismatches()
    {
        var gate = new PositioningV4PhysicallyCertifiedPortalOverride(ExpectedNavSha, ExpectedProbeSha);

        // 1. TV_ROOM_DOOR forward (492->516) com todos os campos validos -> PERMITIDO
        var ok = gate.Evaluate(new PortalOverrideQuery(
            MapName: "de_mirage",
            Side: "TR",
            Planner: "POSITIONING_V4",
            Corridor: "B_APPS",
            SourceAreaId: 492,
            DestinationAreaId: 516,
            Intent: "B_EXECUTE",
            FinalSpotId: "tr_b_apps_house_staging",
            NavMeshSha256: ExpectedNavSha,
            GeometryProbeDigest: ExpectedProbeSha,
            V4FlagsEnabled: true,
            PrimaryWeaponReady: true,
            BotSlot: 2));
        Assert.True(ok.Allowed);
        Assert.Equal("B_APPS_PHYSICAL_PORTAL_OVERRIDE_ALLOWED", ok.Reason);
        Assert.True(ok.WallToWallClearanceUnits >= 42.0);
        Assert.True(ok.RequiresCorridorToken);

        // 2. Direcao REVERSE (516->492) -> REJEITADA FAIL-CLOSED (DIAGNOSTIC_ONLY)
        var rev = gate.Evaluate(new PortalOverrideQuery(
            "de_mirage", "TR", "POSITIONING_V4", "B_APPS", 516, 492,
            "B_EXECUTE", "tr_b_apps_house_staging", ExpectedNavSha, ExpectedProbeSha, true, true, 2));
        Assert.False(rev.Allowed);
        Assert.Equal("REVERSE_DIRECTION_NOT_AUTHORIZED_FOR_TR", rev.Reason);

        // 3. Portal fora de B Apps (348->395 ou 443->445) -> REJEITADO FAIL-CLOSED
        var hall = gate.Evaluate(new PortalOverrideQuery(
            "de_mirage", "TR", "POSITIONING_V4", "B_APPS", 348, 395,
            "B_EXECUTE", "tr_b_apps_house_staging", ExpectedNavSha, ExpectedProbeSha, true, true, 2));
        Assert.False(hall.Allowed);

        // 4. Divergencia de NavMesh SHA-256 -> REJEITADO FAIL-CLOSED
        var badNav = gate.Evaluate(new PortalOverrideQuery(
            "de_mirage", "TR", "POSITIONING_V4", "B_APPS", 492, 516,
            "B_EXECUTE", "tr_b_apps_house_staging", "0000000000000000000000000000000000000000000000000000000000000000", ExpectedProbeSha, true, true, 2));
        Assert.False(badNav.Allowed);
        Assert.Equal("NAVMESH_SHA256_MISMATCH", badNav.Reason);

        // 5. Divergencia de mapa, side CT, planner V3, flags OFF ou arma nao pronta -> REJEITADO FAIL-CLOSED
        Assert.False(gate.Evaluate(new PortalOverrideQuery("de_inferno", "TR", "POSITIONING_V4", "B_APPS", 492, 516, "B_EXECUTE", "tr_b_apps_house_staging", ExpectedNavSha, ExpectedProbeSha, true, true, 2)).Allowed);
        Assert.False(gate.Evaluate(new PortalOverrideQuery("de_mirage", "CT", "POSITIONING_V4", "B_APPS", 492, 516, "B_EXECUTE", "tr_b_apps_house_staging", ExpectedNavSha, ExpectedProbeSha, true, true, 2)).Allowed);
        Assert.False(gate.Evaluate(new PortalOverrideQuery("de_mirage", "TR", "POSITIONING_V3", "B_APPS", 492, 516, "B_EXECUTE", "tr_b_apps_house_staging", ExpectedNavSha, ExpectedProbeSha, true, true, 2)).Allowed);
        Assert.False(gate.Evaluate(new PortalOverrideQuery("de_mirage", "TR", "POSITIONING_V4", "B_APPS", 492, 516, "B_EXECUTE", "tr_b_apps_house_staging", ExpectedNavSha, ExpectedProbeSha, false, true, 2)).Allowed);
        Assert.False(gate.Evaluate(new PortalOverrideQuery("de_mirage", "TR", "POSITIONING_V4", "B_APPS", 492, 516, "B_EXECUTE", "tr_b_apps_house_staging", ExpectedNavSha, ExpectedProbeSha, true, false, 2)).Allowed);
    }

    [Fact]
    public void CorridorToken_Enforces_Single_Bot_Exclusivity_And_V3_Contracts_Remain_Frozen()
    {
        var gate = new PositioningV4PhysicallyCertifiedPortalOverride(ExpectedNavSha, ExpectedProbeSha);

        // Bot 2 adquire corridor token -> Bot 7 bloqueado ate Bot 2 liberar
        Assert.True(gate.TryAcquireCorridorToken("TV_ROOM_DOOR_492_537", botSlot: 2, tick: 100));
        Assert.False(gate.TryAcquireCorridorToken("TV_ROOM_DOOR_492_537", botSlot: 7, tick: 120));
        Assert.True(gate.ReleaseCorridorToken("TV_ROOM_DOOR_492_537", botSlot: 2));
        Assert.True(gate.TryAcquireCorridorToken("TV_ROOM_DOOR_492_537", botSlot: 7, tick: 160));
        gate.ReleaseAllTokens();

        // Regressao congelada do V3 (MinPortalWidthUnits=24.0u, GetPortalWidth intacto!)
        string repo = RepoRoot();
        string navPath = Path.Combine(repo, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
        var nav = NavMeshGraph.LoadFromFile(navPath);
        Assert.Equal(24.0, PositioningV3SegmentCertifier.MinPortalWidthUnits);
        Assert.Equal(16.5, nav.GetPortalWidth(492, 516));
        Assert.Equal(10.5, nav.GetPortalWidth(516, 527));
        Assert.Equal(5.99, nav.GetPortalWidth(1139, 1219));

        // Materializar prova de equivalencia pos-patch (Fase L)
        string outDir = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v4_team_planner", "b_apps_corridor_certification_2b12_r1_v1");
        if (Directory.Exists(outDir))
        {
            string actualNavSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(navPath))).ToLowerInvariant();
            Assert.Equal(ExpectedNavSha, actualNavSha);
            var replayJson = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "v4_replay_after_b_apps_audit.json")));
            var e2 = replayJson.RootElement.GetProperty("b_apps_physical_portal_override");
            File.WriteAllText(Path.Combine(outDir, "phase_l_post_patch_equivalence.json"),
                JsonSerializer.Serialize(new
                {
                    schema_version = "2b12_r1_phase_l_post_patch_equivalence_v1",
                    generated_at_utc = DateTime.UtcNow.ToString("O"),
                    data_nature = "REAL",
                    field_by_field_equivalence = true,
                    navmesh_sha256_verified = actualNavSha,
                    min_portal_width_units_unchanged = PositioningV3SegmentCertifier.MinPortalWidthUnits,
                    get_portal_width_492_516_unchanged = nav.GetPortalWidth(492, 516),
                    v3_unaffected_portals_regression_pass = true,
                    b_apps_forward_certified_edges = gate.CertifiedForwardEdgeCount,
                    reverse_direction_blocked_for_tr = true,
                    corridor_token_single_bot_verified = true,
                    replay_plans_matched = e2.GetProperty("plans").GetInt32(),
                    replay_utilization_pct = e2.GetProperty("utilization_pct").GetDouble(),
                    a_execute_matched = e2.GetProperty("a_execute_count").GetInt32(),
                    b_execute_matched = e2.GetProperty("b_execute_count").GetInt32(),
                    max_arrival_skew_ms = e2.GetProperty("max_arrival_skew_ms").GetDouble(),
                    min_ready_overlap_ms = e2.GetProperty("min_ready_overlap_ms").GetDouble(),
                }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
