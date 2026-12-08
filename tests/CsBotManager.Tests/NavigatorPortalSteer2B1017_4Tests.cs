using System;
using System.Collections.Generic;
using System.Linq;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Marco 2B.10.17.4 §E - regressao do defeito de conducao do locomotion executor:
/// o steering mirava o centroide da proxima area. No jam real observado
/// (posicao -1488.06,-957.76,-193.90; waypoint ct_spawn_b_exit_ramp -1625,-910,-176;
/// speed_2d ~10 u/s; STATIC_OBSTACLE; NO_USEFUL_RECOVERY_NODE) o centroide fica a 142u
/// e a conducao empurrava o bot contra a parede leste do ramp. O alvo correto e o
/// PORTAL POINT (ponto medio da aresta compartilhada), que pertence as duas areas
/// convexas e por construcao permanece dentro do NavMesh.
/// </summary>
public sealed class NavigatorPortalSteer2B1017_4Tests
{
    private const float JamX = -1488.0629f, JamY = -957.7628f, JamZ = -193.89973f;
    private const float WpX = -1625.0f, WpY = -910.0f, WpZ = -176.0f;
    private const float RampArrivalRadiusUnits = 64f; // GeometricTransitionPlanner: ct_spawn_b_exit_ramp

    private static NavMeshGraph Nav => NavMeshGraph.Default!;

    private static double Dist2(double ax, double ay, double bx, double by)
        => Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by));

    [Fact]
    public void SteerTargetAtBSpawnRampJamUsesPortalMidpoint()
    {
        var nav = Nav;
        Assert.True(nav.TryGetNextSteerTargetAlongPath(JamX, JamY, JamZ, WpX, WpY, WpZ, out float sx, out float sy),
            "deve existir steer target ao longo do caminho de areas");

        Assert.True(nav.TryGetPortalMidpoint(1493, 1494, out float px, out float py, out _),
            "areas 1493 e 1494 devem compartilhar aresta (portal)");

        Assert.True(Dist2(sx, sy, px, py) <= 2.0,
            $"steering deve mirar o portal 1493->1494 ({px:F1},{py:F1}); recebido ({sx:F1},{sy:F1})");
    }

    [Fact]
    public void SteerTargetNeverUsesDestinationAreaCentroid()
    {
        var nav = Nav;
        Assert.True(nav.TryGetAreaView(1494, out var destView), "area 1494 deve existir");
        Assert.True(nav.TryGetNextSteerTargetAlongPath(JamX, JamY, JamZ, WpX, WpY, WpZ, out float sx, out float sy));

        Assert.True(Dist2(sx, sy, destView.Cx, destView.Cy) > 10.0,
            $"steering nao pode mirar o centroide da area de destino ({destView.Cx:F1},{destView.Cy:F1})");
    }

    [Fact]
    public void PortalSteerTargetLeadsInsideWaypointArrivalRadius()
    {
        var nav = Nav;
        Assert.True(nav.TryGetNextSteerTargetAlongPath(JamX, JamY, JamZ, WpX, WpY, WpZ, out float sx, out float sy));

        double distToWaypoint = Dist2(sx, sy, WpX, WpY);
        Assert.True(distToWaypoint < RampArrivalRadiusUnits,
            $"steer target deve cair dentro do raio de chegada ({RampArrivalRadiusUnits}u); distancia={distToWaypoint:F1}u");
    }

    [Fact]
    public void PortalSteerTargetIsAlwaysAPortalOfTheAreaPath()
    {
        var nav = Nav;
        float[][] samples =
        {
            new[] { -1776.0f, -1800.0f, -263.9f },
            new[] { -1661.6f, -1275.6f, -261.7f },
            new[] { -1618.8f, -1211.3f, -251.3f },
            new[] { -1569.5f, -1180.4f, -191.9f },
            new[] { -1516.9f, -1138.8f, -219.6f },
            new[] { -1490.8f, -968.7f, -197.0f },
            new[] { JamX, JamY, JamZ },
        };

        foreach (var p in samples)
        {
            var start = nav.ProjectPoint(p[0], p[1], p[2], 120f);
            var goal = nav.ProjectPoint(WpX, WpY, WpZ, 120f);
            if (start.AreaId <= 0 || goal.AreaId <= 0 || start.AreaId == goal.AreaId)
            {
                continue;
            }
            var (connected, _, path) = nav.FindShortestAreaPath(start.AreaId, goal.AreaId);
            if (!connected || path.Length < 2)
            {
                continue;
            }

            bool ok = nav.TryGetNextSteerTargetAlongPath(p[0], p[1], p[2], WpX, WpY, WpZ, out float sx, out float sy);
            Assert.True(ok, $"deve haver steer target em {p[0]:F1},{p[1]:F1}");

            var portals = new List<(double X, double Y)>();
            for (int i = 1; i < path.Length; i++)
            {
                if (nav.TryGetPortalMidpoint(path[i - 1], path[i], out float mx, out float my, out _))
                {
                    portals.Add((mx, my));
                }
            }
            Assert.True(portals.Count > 0, $"caminho {start.AreaId}->{goal.AreaId} deve ter portais");
            double best = portals.Min(q => Dist2(sx, sy, q.X, q.Y));
            Assert.True(best <= 2.0,
                $"steer ({sx:F1},{sy:F1}) em {p[0]:F1},{p[1]:F1} deve coincidir com um portal do caminho (delta={best:F2})");
        }
    }

    [Fact]
    public void SteerTargetFallsBackToGoalWhenStartAndGoalShareArea()
    {
        var nav = Nav;
        var proj = nav.ProjectPoint(WpX, WpY, WpZ, 64f);
        Assert.True(proj.AreaId > 0, "waypoint deve projetar em area valida");
        Assert.True(nav.TryGetAreaView(proj.AreaId, out var view), "area do waypoint deve existir");

        // Goal no centroide da propria area do waypoint: mesma area do Start -> sem portal.
        float gx0 = view.Cx, gy0 = view.Cy;
        bool ok = nav.TryGetNextSteerTargetAlongPath(WpX, WpY, WpZ, gx0, gy0, WpZ, out float sx, out float sy);
        Assert.False(ok, "mesma area inicial e final nao possui portal: deve retornar false");
        Assert.Equal(gx0, sx, 3);
        Assert.Equal(gy0, sy, 3);
    }
}
