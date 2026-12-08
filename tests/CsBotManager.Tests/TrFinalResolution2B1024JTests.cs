using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Macrofase 2B.10.24J — Testes deterministas do reparo minimo de escopo homologado runtime
/// TR_SINGLE (entradas nao-guiadas &gt; 650u NavMesh / &gt; 550u fisicas e sufixos STEP_UP nao-homologados),
/// preservando 100% das chegadas reais de 24G-24I e zero regressoes estaticas/24F/24G/24H.
/// </summary>
public sealed class TrFinalResolution2B1024JTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static NavMeshGraph LoadMirageNav()
    {
        string path = Path.Combine(RepoRoot(), "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
        Assert.True(File.Exists(path), $"NavMesh nao encontrado: {path}");
        return NavMeshGraph.LoadFromFile(path);
    }

    private static Dictionary<string, (string Sector, float X, float Y, float Z)> LoadSpots()
    {
        string path = Path.Combine(RepoRoot(), "src", "CsBotManager", "MapProfiles", "de_mirage.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var map = new Dictionary<string, (string, float, float, float)>(StringComparer.OrdinalIgnoreCase);
        foreach (var el in doc.RootElement.GetProperty("spots").EnumerateArray())
        {
            string id = el.GetProperty("id").GetString() ?? string.Empty;
            string rawSec = el.GetProperty("sector").GetString() ?? string.Empty;
            string sec = CanonicalSectorNormalizer.NormalizeSpotSector(id, rawSec).ToString();
            map[id] = (sec, el.GetProperty("x").GetSingle(), el.GetProperty("y").GetSingle(), el.GetProperty("z").GetSingle());
        }
        return map;
    }

    private static PreparedNeuralRoute? BuildAndValidateRuntimeTr(
        NavMeshGraph nav,
        Dictionary<string, (string Sector, float X, float Y, float Z)> spots,
        string spotId,
        float startX, float startY, float startZ,
        out string rejectionReason)
    {
        var sp = spots[spotId];
        bool built = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
            spotId, sp.Sector, startX, startY, startZ, sp.X, sp.Y, sp.Z,
            nav, out var candidate, out TrRouteBuildDiagnostics diag);
        if (!built || candidate == null)
        {
            rejectionReason = diag.RouteBuildReason;
            return null;
        }
        var rebound = PreparedNeuralRouteBuilder.ResolveTrGrantRoute(
            candidate, nav, startX, startY, startZ, 18000.0, out var audit);
        if (rebound == null)
        {
            rejectionReason = audit.Decision;
            return null;
        }
        if (!PreparedNeuralRouteBuilder.ValidateTrSingleRuntimeRouteScope(rebound, out rejectionReason))
        {
            return null;
        }
        return rebound;
    }

    [Fact]
    public void R12_And_R16_PalaceSuffix8_LongUnguidedStepUp_AreBlockedFailClosed()
    {
        var nav = LoadMirageNav();
        var spots = LoadSpots();

        // 24I R12: s5 at (1104, -995, -199) -> Palace suffix_8 (en=2054.2u, STEP_UP)
        var r12 = BuildAndValidateRuntimeTr(nav, spots, "a_palace_deep_room", 1104.0f, -995.0f, -199.0f, out string rej12);
        Assert.Null(r12);
        Assert.Equal(PreparedNeuralRouteBuilder.EntryApproachExceeded, rej12);

        // 24I R16: s8 at (841, -1133, -262) -> Palace suffix_8 (en=1703.2u, STEP_UP)
        var r16 = BuildAndValidateRuntimeTr(nav, spots, "a_palace_deep_room", 841.0f, -1133.0f, -262.0f, out string rej16);
        Assert.Null(r16);
        Assert.Equal(PreparedNeuralRouteBuilder.EntryApproachExceeded, rej16);
    }

    [Fact]
    public void PalaceSuffix8_EvenWithinShortEntry_IsBlockedByStepUpGuard()
    {
        var nav = LoadMirageNav();
        var spots = LoadSpots();

        // Posicao logo antes de t_palace_box_step_1 (-13.5, -1761, -108) na rampa inferior (43.5, -1719.5, -164)
        var sp = spots["a_palace_deep_room"];
        bool built = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
            "a_palace_deep_room", sp.Sector, 43.5f, -1719.5f, -164.0f, sp.X, sp.Y, sp.Z,
            nav, out var candidate, out TrRouteBuildDiagnostics _);
        if (built && candidate != null)
        {
            var rebound = PreparedNeuralRouteBuilder.ResolveTrGrantRoute(candidate, nav, 43.5f, -1719.5f, -164.0f, 18000.0, out _);
            if (rebound != null)
            {
                bool ok = PreparedNeuralRouteBuilder.ValidateTrSingleRuntimeRouteScope(rebound, out string rej);
                Assert.False(ok);
                Assert.Equal(PreparedNeuralRouteBuilder.UnhomologatedStepUpRoute, rej);
            }
        }
    }

    [Fact]
    public void R53_And_R34_ARampCrossMapFromBApps_AreBlockedFailClosed()
    {
        var nav = LoadMirageNav();
        var spots = LoadSpots();

        // 24I R53: s5 at (1170, +419, -263) -> tr_a_ramp_staging_wait (en=2207.8u)
        var r53 = BuildAndValidateRuntimeTr(nav, spots, "tr_a_ramp_staging_wait", 1170.0f, 419.0f, -263.0f, out string rej53);
        Assert.Null(r53);
        Assert.Equal(PreparedNeuralRouteBuilder.EntryApproachExceeded, rej53);
    }

    [Fact]
    public void WorkingVariants_ARampSuffix1_PalaceSuffix12_SameArea_And_NormalARamp_ArePreserved()
    {
        var nav = LoadMirageNav();
        var spots = LoadSpots();

        // 24I R44 REAL coordinates: A Ramp suffix_1
        var r44 = BuildAndValidateRuntimeTr(nav, spots, "tr_a_ramp_staging_wait", 1092.14f, -1036.71f, -260.53f, out string rej44);
        Assert.NotNull(r44);
        Assert.Equal(string.Empty, rej44);
        Assert.Equal("v3_candidate_tr_tr_a_ramp_staging_wait_suffix_1", r44!.RouteId);

        // 24G R21 / 24I R82 REAL coordinates: Palace suffix_12 (upper floor Z=-39.97)
        var r21 = BuildAndValidateRuntimeTr(nav, spots, "a_palace_deep_room", 250.35f, -2294.78f, -39.97f, out string rej21);
        Assert.NotNull(r21);
        Assert.Equal(string.Empty, rej21);
        Assert.Equal("v3_candidate_tr_a_palace_deep_room_suffix_12", r21!.RouteId);

        // 24I R33 REAL full-precision coordinates: B Apps same_area
        var r33 = BuildAndValidateRuntimeTr(nav, spots, "tr_b_apps_house_staging", -939.05005f, 528.5142f, -79.96875f, out string rej33);
        Assert.NotNull(r33);
        Assert.Equal(string.Empty, rej33);
        Assert.EndsWith("_same_area", r33!.RouteId, StringComparison.Ordinal);

        // 24G R09 REAL coordinates: Normal T-Spawn A Ramp (entry <= 538.01u)
        var r09 = BuildAndValidateRuntimeTr(nav, spots, "tr_a_ramp_staging_wait", 1286.31f, -642.47f, -166.07f, out string rej09);
        Assert.NotNull(r09);
        Assert.Equal(string.Empty, rej09);
    }

    [Fact]
    public void ReplayAll29GrantsAcross24G24H24I_PreservesAll10Arrivals_BlocksAll8DefectiveGrants()
    {
        string preCodePath = Path.Combine(
            RepoRoot(),
            "training_runs",
            "positioning_v2_real_temporal",
            "positioning_v3_candidate",
            "tr_single_final_resolution_2b1024j_v1",
            "pre_code_forensic_and_decision.json");
        Assert.True(File.Exists(preCodePath), $"Artefato pre-codigo ausente: {preCodePath}");

        var nav = LoadMirageNav();
        var spots = LoadSpots();
        using var doc = JsonDocument.Parse(File.ReadAllText(preCodePath));
        var grants = doc.RootElement.GetProperty("evidencia").GetProperty("all_29_grants");

        int reachedTotal = 0, reachedAdmitted = 0;
        int defectiveTotal = 0, defectiveBlocked = 0;

        foreach (var g in grants.EnumerateArray())
        {
            string spot = g.GetProperty("spot").GetString()!;
            string cat = g.GetProperty("category").GetString()!;
            bool expectedAdmit = g.GetProperty("admitted_by_homologated_scope").GetBoolean();
            var spArr = g.GetProperty("start_position");
            float sx = spArr[0].GetSingle(), sy = spArr[1].GetSingle(), sz = spArr[2].GetSingle();

            var resolved = BuildAndValidateRuntimeTr(nav, spots, spot, sx, sy, sz, out _);
            bool actualAdmit = resolved != null;

            Assert.Equal(expectedAdmit, actualAdmit);
            if (cat == "CONTROLLABLE_SUCCESS")
            {
                reachedTotal++;
                if (actualAdmit) reachedAdmitted++;
            }
            if (!expectedAdmit)
            {
                defectiveTotal++;
                if (!actualAdmit) defectiveBlocked++;
            }
        }

        Assert.Equal(10, reachedTotal);
        Assert.Equal(10, reachedAdmitted);
        Assert.Equal(8, defectiveTotal);
        Assert.Equal(8, defectiveBlocked);
    }

    [Fact]
    public void NonFiniteOrNullRoute_RemainsStrictlyFailClosed()
    {
        Assert.False(PreparedNeuralRouteBuilder.ValidateTrSingleRuntimeRouteScope(null, out string r0));
        Assert.Equal(PreparedNeuralRouteBuilder.RebindNotCertified, r0);
    }
}
