using CsBotManager.Domain.Contracts;

namespace CsBotManager.Perception;

public enum AimPointSource
{
    Unknown = 0,
    ObservedEnemyPose = 1,
    SectorEntrance = 2,
    UtilityTarget = 3,
    PostKillLane = 4
}

/// <summary>
/// Origem física no chão (AbsOrigin dos pés). Nunca representa ponto de mira diretamente.
/// </summary>
public readonly record struct GroundOrigin(float X, float Y, float Z) : IWorldPoint3D
{
    public EyePosition ToEyePosition(bool isDucked) =>
        new(X, Y, Z + (isDucked ? 46.0f : 64.0f));

    public WorldAimPoint ToEnemyAimPoint(bool isDucked, bool preferHead)
    {
        float heightOffset = (isDucked, preferHead) switch
        {
            (true, true) => 42.0f,
            (true, false) => 30.0f,
            (false, true) => 62.0f,
            (false, false) => 48.0f
        };
        return new WorldAimPoint(X, Y, Z + heightOffset, AimPointSource.ObservedEnemyPose);
    }
}

/// <summary>
/// Posição dos olhos do observador (usada para cálculo angular/pitch e linha de visão).
/// </summary>
public readonly record struct EyePosition(float X, float Y, float Z) : IWorldPoint3D;

/// <summary>
/// Coordenada no mundo já com altura de mira aplicada uma única vez.
/// Nenhum consumidor pode adicionar um segundo offset vertical sobre este tipo.
/// </summary>
public readonly record struct WorldAimPoint(float X, float Y, float Z, AimPointSource Source) : IWorldPoint3D;
