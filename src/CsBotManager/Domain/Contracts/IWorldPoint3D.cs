using CounterStrikeSharp.API.Modules.Utils;

namespace CsBotManager.Domain.Contracts;

/// <summary>
/// Contrato mínimo imutável para pontos 3D no espaço de mundo do Source 2 (MOD-02).
/// Permite interoperabilidade entre DTOs de mapa, perfis V4 e utilitários sem alterar serialização JSON.
/// </summary>
public interface IWorldPoint3D
{
    float X { get; }
    float Y { get; }
    float Z { get; }
}

public static class WorldPoint3DExtensions
{
    public static Vector ToCsVector(this IWorldPoint3D point) =>
        new(point.X, point.Y, point.Z);

    public static float Distance2DTo(this IWorldPoint3D a, IWorldPoint3D b)
    {
        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    public static float Distance3DTo(this IWorldPoint3D a, IWorldPoint3D b)
    {
        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        float dz = a.Z - b.Z;
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}
