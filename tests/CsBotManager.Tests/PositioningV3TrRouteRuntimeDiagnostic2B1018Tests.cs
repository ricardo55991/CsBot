using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// MARCO 2B.10.18 - diagnostico READ-ONLY da rota candidata TR reconstruida a partir
/// das posicoes REAIS observadas na captura Shadow3. Nao altera politica, nao concede
/// autoridade e nao reexecuta captura: apenas reproduz o motivo de falha que o runtime
/// descarta (`out _`) em CsBotManagerPlugin.EvaluateV3TrShadowCandidate.
/// Natureza do dado de entrada: REAL (raw_shadow3/positioning_v3_tr_shadow_telemetry.jsonl).
/// </summary>
public class PositioningV3TrRouteRuntimeDiagnostic2B1018Tests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static string OutDir() => Path.Combine(RepoRoot(), "training_runs", "positioning_v2_real_temporal",
        "positioning_v3_candidate", "tr_single_preflight_v1", "raw_shadow3");

    private static NavMeshGraph? Nav()
    {
        if (NavMeshGraph.Default != null) return NavMeshGraph.Default;
        string path = Path.Combine(RepoRoot(), "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
        return File.Exists(path) ? NavMeshGraph.LoadFromFile(path) : null;
    }

    private static MapProfileManager? Profile()
    {
        var mgr = new MapProfileManager();
        try
        {
            mgr.LoadProfile("de_mirage", Path.Combine(RepoRoot(), "src", "CsBotManager"));
            return mgr.CurrentProfile?.Spots?.Count > 0 ? mgr : null;
        }
        catch
        {
            return null;
        }
    }

    [Fact]
    public void TrRouteRuntimeFailureReasonIsObservable()
    {
        var nav = Nav();
        var mgr = Profile();
        Assert.NotNull(nav);
        Assert.NotNull(mgr);

        // Amostras REAIS de raw_shadow3/positioning_v3_tr_shadow_telemetry.jsonl.
        var samples = new (string Spot, float X, float Y, float Z, string Provenance)[]
        {
            ("tr_b_apps_house_staging", 1216.0f, -115.0f, -163.96875f, "round=1 slot=4 tick=1504"),
            ("tr_b_apps_house_staging", 1198.0f, -10.4f, -109.1f, "round=1 slot=4"),
            ("tr_b_apps_house_staging", 1204.1f, -63.4f, -102.5f, "round=1 slot=4"),
            ("tr_b_apps_house_staging", 1191.9f, 42.9f, -163.9f, "round=1 slot=4"),
        };

        var rows = new List<object>();
        int builtCount = 0;
        foreach (var s in samples)
        {
            var spot = mgr!.GetSpotById(s.Spot);
            Assert.NotNull(spot);
            bool built = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
                s.Spot, spot!.Sector, s.X, s.Y, s.Z, spot.X, spot.Y, spot.Z,
                nav, out var route, out string reason);
            if (built) builtCount++;

            string entryFailure = string.Empty;
            bool entryExecutable = false;
            bool allCertified = false;
            bool finalCertified = false;
            string firstFailure = string.Empty;
            int wpCount = 0;
            double distanceToSpot = Math.Sqrt(
                Math.Pow(s.X - spot.X, 2) + Math.Pow(s.Y - spot.Y, 2) + Math.Pow(s.Z - spot.Z, 2));

            if (route != null)
            {
                entryExecutable = route.EntryCertification?.Executable == true;
                entryFailure = route.EntryCertification?.FailureReason ?? string.Empty;
                allCertified = route.SegmentCertification.AllCertified;
                finalCertified = route.SegmentCertification.FinalSegmentCertified;
                firstFailure = route.SegmentCertification.FirstFailure ?? string.Empty;
                wpCount = route.Waypoints?.Count ?? 0;
            }

            rows.Add(new
            {
                spot_id = s.Spot,
                sector = spot.Sector,
                provenance = s.Provenance,
                nature = "REAL",
                start = new[] { Math.Round((double)s.X, 2), Math.Round((double)s.Y, 2), Math.Round((double)s.Z, 2) },
                target = new[] { Math.Round(spot.X, 2), Math.Round(spot.Y, 2), Math.Round(spot.Z, 2) },
                distance_to_spot_units = Math.Round(distanceToSpot, 1),
                built,
                failure_reason = reason,
                entry_executable = entryExecutable,
                entry_failure_reason = entryFailure,
                all_certified = allCertified,
                final_segment_certified = finalCertified,
                first_failure = firstFailure,
                waypoint_count = wpCount,
            });
        }

        Directory.CreateDirectory(OutDir());
        string outPath = Path.Combine(OutDir(), "tr_route_runtime_diagnostic.json");
        bool alreadySealed = File.Exists(outPath) && new FileInfo(outPath).Length > 0;
        if (!alreadySealed)
        {
            File.WriteAllText(outPath, JsonSerializer.Serialize(new
            {
                marco = "2B.10.18",
                generated_by = "PositioningV3TrRouteRuntimeDiagnostic2B1018Tests.TrRouteRuntimeFailureReasonIsObservable",
                nature = "REAL",
                purpose = "reproduzir o motivo de falha da rota TR a partir das posicoes reais do Shadow3 (runtime descarta o motivo via out _)",
                source_telemetry = "raw_shadow3/positioning_v3_tr_shadow_telemetry.jsonl",
                samples = rows,
                totals = new
                {
                    samples = rows.Count,
                    built = builtCount,
                    formula = $"{builtCount}/{rows.Count}",
                    all_fail = builtCount == 0,
                },
                note = "Read-only: nenhuma autoridade TR, nenhum lease, nenhuma reserva criada.",
            }, new JsonSerializerOptions { WriteIndented = true }));
        }

        Assert.True(File.Exists(outPath));
        Assert.True(new FileInfo(outPath).Length > 0);
    }
}
