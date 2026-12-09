using Cosmos.BCL.Numerics;
using Cosmos.Build.API.Attributes;

namespace Cosmos.Kernel.Plugs.System.Numerics;

/// <summary>
/// NativeAOT compatibility plug. Its implementation now lives in the
/// kernel-independent Cosmos.BCL project; the plug remains only as an ABI
/// bridge until the corresponding CoreLib method can be replaced safely.
/// </summary>
[Plug("System.Numerics.BitOperations")]
public static class BitOperationsPlug
{
    [PlugMember(nameof(Log2))]
    public static int Log2(uint value) => BitOperationsSoftware.Log2(value);

    [PlugMember(nameof(Log2))]
    public static int Log2(ulong value) => BitOperationsSoftware.Log2(value);
}
