using System.Security.Cryptography;

namespace CsBotManager.Native;

/// <summary>
/// Contrato testável que isola todas as leituras/escritas de memória nativa do CCSBot (AUTH-04).
/// Nenhum offset ou desreferência <c>unsafe</c> deve residir fora de <see cref="UnsafeCcsBotMemoryBridge"/>.
/// </summary>
public interface INativeBotMemoryBridge
{
    bool IsSafeHandle(nint handle);
    nint ReadCurrentStatePtr(nint botHandle);
    (float X, float Y, float Z) ReadMoveToGoal(nint botHandle);
    void WriteMoveToGoalAndRouteType(nint botHandle, float x, float y, float z, int routeType);
    void WriteMoveToGoal(nint botHandle, float x, float y, float z);
    int ReadPathLength(nint botHandle);
    int ReadTask(nint botHandle);
    string ResolveStateName(nint botHandle, nint statePtr);
    bool TryVerifyServerDllSha256(string serverDllPath, string expectedSha256Hex, out string actualSha256Hex);
}

/// <summary>
/// Implementação Windows x64 de produção que concentra exclusivamente o código <c>unsafe</c>
/// e os offsets verificados do CCSBot em <c>server.dll</c> (AUTH-04).
/// Preserva integralmente os offsets originais e a semântica de leitura/escrita.
/// </summary>
public sealed unsafe class UnsafeCcsBotMemoryBridge : INativeBotMemoryBridge
{
    public static readonly UnsafeCcsBotMemoryBridge Instance = new();

    public const int OffsetIdleState = 0x218;
    public const int OffsetHuntState = 0x220;
    public const int OffsetAttackState = 0x230;
    public const int OffsetInvestigateNoiseState = 0x290;
    public const int OffsetBuyState = 0x2c0;
    public const int OffsetMoveToState = 0x2e0;
    public const int OffsetMoveToGoalX = 0x2e8;
    public const int OffsetMoveToGoalY = 0x2ec;
    public const int OffsetMoveToGoalZ = 0x2f0;
    public const int OffsetMoveToRouteType = 0x2f4;
    public const int OffsetHideState = 0x420;
    public const int OffsetCurrentStatePtr = 0x5c0;
    public const int OffsetTask = 0x5d0;
    public const int OffsetTaskEntity = 0x5d4;
    public const int OffsetGoalPositionX = 0x5e4;
    public const int OffsetGoalPositionY = 0x5e8;
    public const int OffsetGoalPositionZ = 0x5ec;
    public const int OffsetGoalEntity = 0x5f0;
    public const int OffsetMoveToPathFlags = 0x2f8;
    public const int OffsetPathLength = 0x4e88;
    public const int OffsetPathIndex = 0x4f00;

    public bool IsSafeHandle(nint handle) => handle > 0x10000;

    public nint ReadCurrentStatePtr(nint botHandle) =>
        *(nint*)(botHandle + OffsetCurrentStatePtr);

    public (float X, float Y, float Z) ReadMoveToGoal(nint botHandle) =>
        (
            *(float*)(botHandle + OffsetMoveToGoalX),
            *(float*)(botHandle + OffsetMoveToGoalY),
            *(float*)(botHandle + OffsetMoveToGoalZ)
        );

    public void WriteMoveToGoalAndRouteType(nint botHandle, float x, float y, float z, int routeType)
    {
        *(float*)(botHandle + OffsetMoveToGoalX) = x;
        *(float*)(botHandle + OffsetMoveToGoalY) = y;
        *(float*)(botHandle + OffsetMoveToGoalZ) = z;
        *(int*)(botHandle + OffsetMoveToRouteType) = routeType;
    }

    public void WriteMoveToGoal(nint botHandle, float x, float y, float z)
    {
        *(float*)(botHandle + OffsetMoveToGoalX) = x;
        *(float*)(botHandle + OffsetMoveToGoalY) = y;
        *(float*)(botHandle + OffsetMoveToGoalZ) = z;
    }

    public int ReadPathLength(nint botHandle) =>
        *(int*)(botHandle + OffsetPathLength);

    public int ReadTask(nint botHandle) =>
        *(int*)(botHandle + OffsetTask);

    public string ResolveStateName(nint botHandle, nint statePtr)
    {
        long rel = statePtr - botHandle;
        return rel switch
        {
            OffsetIdleState => "Idle",
            OffsetHuntState => "Hunt",
            OffsetAttackState => "Attack",
            OffsetInvestigateNoiseState => "InvestigateNoise",
            OffsetBuyState => "Buy",
            OffsetMoveToState => "MoveTo",
            OffsetHideState => "Hide",
            _ => $"State_0x{rel:X}"
        };
    }

    public bool TryVerifyServerDllSha256(string serverDllPath, string expectedSha256Hex, out string actualSha256Hex)
    {
        actualSha256Hex = string.Empty;
        if (string.IsNullOrWhiteSpace(serverDllPath) || !File.Exists(serverDllPath))
        {
            return false;
        }
        try
        {
            using var stream = File.OpenRead(serverDllPath);
            byte[] hash = SHA256.HashData(stream);
            actualSha256Hex = Convert.ToHexString(hash).ToLowerInvariant();
            return string.Equals(actualSha256Hex, expectedSha256Hex?.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
