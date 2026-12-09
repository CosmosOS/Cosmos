namespace Cosmos.BCL.Numerics;

/// <summary>
/// Software versions of the integral Log2 operation. They are intentionally
/// independent of architecture intrinsics and kernel services.
/// </summary>
public static class BitOperationsSoftware
{
    /// <summary>Return floor(log2(value)); return zero for zero, matching the Cosmos plug.</summary>
    public static int Log2(uint value)
    {
        int result = 0;
        while (value > 1)
        {
            value >>= 1;
            result++;
        }

        return result;
    }

    /// <summary>Return floor(log2(value)); return zero for zero, matching the Cosmos plug.</summary>
    public static int Log2(ulong value)
    {
        int result = 0;
        while (value > 1)
        {
            value >>= 1;
            result++;
        }

        return result;
    }
}
