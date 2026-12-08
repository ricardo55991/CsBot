using System;
using System.Collections.Generic;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Marco 2B.10.17.4 §G - correcao de dois defeitos de instrumentacao do replay diagnostico,
/// comprovados na captura REAL de CT_SINGLE que completou a rota (21/21 waypoints,
/// DESTINATION_REACHED, dwell 2,50 s, phys 3,8 u):
///
/// 1) BlockedNearJam era promovido por UM sample lento dentro da janela y=-48 (curva em
///    ct_market_door_exit, block_cause NONE), classificando o replay como
///    POSITIONING_V3_LOCOMOTION_EXECUTOR_LIMITATION mesmo com destino alcancado.
///    Jam exige stall SUSTENTADO (>= 32 ticks continuos = 0,5 s).
/// 2) SpeedAtTarget usava o maximo historico de LastSpeedAtTarget (228 u/s de aproximacao),
///    reprovando o gate de 150 u/s mesmo com dwell a 139,99 u/s. O gate deve medir a
///    velocidade observada DURANTE o dwell.
/// </summary>
public sealed class DiagnosticReplayInstrumentation2B1017_4Tests
{
    private const string Spot = "b_short_pillar_bomb_control";
    private const int Slot = 2;

    private static ActiveCanarySession MakeSession(int waypointCount = 3)
    {
        var wps = new List<RouteWaypoint>();
        for (int i = 0; i < waypointCount; i++)
        {
            wps.Add(new RouteWaypoint { Name = $"wp{i}", X = -1720f + i * 100f, Y = -1896f, Z = -267f });
        }
        var route = new OpeningRouteSuggestion
        {
            RouteId = Spot,
            TargetSpot = Spot,
            TargetSector = "B",
            OrderedWaypoints = wps,
            ExpectedDistance = 1800.0,
            DeadlineSeconds = 18.0,
        };
        return new ActiveCanarySession
        {
            RoundId = 1,
            RawSlot = Slot,
            SessionId = "r1_CT_s2_diag",
            Team = "CT",
            Role = "Rotator",
            OriginalDestination = Spot,
            OriginalSector = "B",
            Route = route,
            StartTick = 100,
            WaypointIndex = 0,
            PathCreated = true,
            IsNeuralRedirectSession = true,
            IsDiagnosticNeuralReplay = true,
            CandidateFinalSegmentApplied = true,
            RouteCertifiedBySegments = true,
            RequiredDestinationDwellSeconds = 2.5,
        };
    }

    private static PositioningV3DiagnosticReplay EnabledReplay()
    {
        var replay = new PositioningV3DiagnosticReplay();
        replay.Configure(new DiagnosticReplayConfig
        {
            Enabled = true,
            Slot = Slot,
            Rounds = 1,
            SpotId = Spot,
            FirstRoundId = 0,
        });
        Assert.True(replay.Enabled, "replay deve habilitar sem autoridade V3");
        return replay;
    }

    [Fact]
    public void SingleLowSpeedSampleNearJamWindowIsNotAJam()
    {
        var replay = EnabledReplay();
        var session = MakeSession();
        replay.RegisterStart(1L, session.RawSlot, session);

        // Cruza a janela y=-48 a 7,6 u/s (curva), sem causa de bloqueio, e segue a 228 u/s.
        replay.RecordTick(session, 1L, 200, -2309.4f, -48.1f, -164.9f, 1595, 7.6);
        replay.RecordTick(session, 1L, 201, -2300.0f, -44.0f, -164.9f, 1595, 228.0);
        replay.RecordTick(session, 1L, 202, -2290.0f, -40.0f, -164.9f, 1595, 228.0);

        var assessment = replay.AssessGates();
        var result = Assert.Single(assessment.Sessions);
        Assert.False(result.BlockedNearJam, "um unico sample lento nao pode caracterizar jam");
        Assert.NotEqual(PositioningV3DiagnosticReplay.VerdictExecutorLimitation, assessment.Verdict);
        Assert.Equal(1, result.NearJamLowSpeedStreakMax);
    }

    [Fact]
    public void SustainedLowSpeedNearJamWindowIsAJam()
    {
        var replay = EnabledReplay();
        var session = MakeSession();
        replay.RegisterStart(1L, session.RawSlot, session);

        for (int i = 0; i < PositioningV3DiagnosticReplay.NearJamSustainedStallTicks + 4; i++)
        {
            replay.RecordTick(session, 1L, 300 + i, -2046.2f, -48.1f, -166.0f, 1595, 3.0);
        }

        var assessment = replay.AssessGates();
        var result = Assert.Single(assessment.Sessions);
        Assert.True(result.BlockedNearJam, "stall sustentado na janela de jam deve ser detectado");
        Assert.Equal(PositioningV3DiagnosticReplay.VerdictExecutorLimitation, assessment.Verdict);
    }

    [Fact]
    public void DwellSpeedGateUsesDwellSamplesOnly()
    {
        var replay = EnabledReplay();
        var session = MakeSession();
        replay.RegisterStart(1L, session.RawSlot, session);

        // Aproximacao rapida: a sessao registra 228 u/s como velocidade no alvo antes do dwell.
        session.LastSpeedAtTarget = 228.0f;
        replay.RecordTick(session, 1L, 400, -1500.0f, 150.0f, -168.0f, 1053, 228.0);

        // Dwell a 139,99 u/s (valor REAL observado no terminal da captura).
        session.DwellStartedTick = 401;
        replay.RecordTick(session, 1L, 401, -1400.0f, 240.0f, -168.0f, 1053, 139.99);
        replay.RecordTick(session, 1L, 402, -1398.0f, 246.0f, -168.0f, 1053, 120.0);

        var assessment = replay.AssessGates();
        var result = Assert.Single(assessment.Sessions);
        Assert.True(result.DwellSpeedSampled, "deve amostrar velocidade durante o dwell");
        Assert.Equal(139.99, result.SpeedAtTarget, 2);
        Assert.True(result.SpeedAtTarget <= PositioningV3DiagnosticReplay.MaxDwellSpeedUnitsPerSec);
        Assert.True(assessment.Gates["dwell_speed_150u_s"], "gate de velocidade no dwell deve passar");
    }

    [Fact]
    public void PreDwellHighSpeedDoesNotFailDwellSpeedGate()
    {
        var replay = EnabledReplay();
        var session = MakeSession();
        replay.RegisterStart(1L, session.RawSlot, session);

        session.LastSpeedAtTarget = 240.0f;
        replay.RecordTick(session, 1L, 500, -2000.0f, -400.0f, -164.0f, 1595, 240.0);

        var assessment = replay.AssessGates();
        var result = Assert.Single(assessment.Sessions);
        Assert.False(result.DwellSpeedSampled);
        Assert.True(assessment.Gates["dwell_speed_150u_s"],
            "sem dwell amostrado, a velocidade de aproximacao nao pode derrubar o gate de dwell");
    }
}
