// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;
using Cosmos.Kernel.HAL.Boot;

namespace Cosmos.Kernel.System;

/// <summary>
/// User-facing power-management API. Routes through the platform HAL.
/// </summary>
public static class Power
{
    /// <summary>
    /// Whether the platform can carry out <see cref="Reboot"/> and
    /// <see cref="Shutdown"/>. False before the platform HAL is initialized
    /// and on a platform that publishes no power operations, where both
    /// members fall back to <see cref="Halt"/> and never return.
    /// <see cref="Halt"/> itself needs no such check: it parks the CPU either
    /// way.
    /// </summary>
    public static bool IsSupported => CpuControl.IsPowerSupported;

    /// <summary>
    /// Park the CPU. Returns when an interrupt wakes it.
    /// </summary>
    public static void Halt()
    {
        if (!CpuControl.TryPlatformHalt())
        {
            while (true) { }
        }
    }

    /// <summary>
    /// Restart the machine. Does not return on success; falls back to <see cref="Halt"/>
    /// if power ops are unavailable.
    /// </summary>
    [DoesNotReturn]
    public static void Reboot()
    {
        CpuControl.RebootIfAvailable();
        while (true)
        {
            Halt();
        }
    }

    /// <summary>
    /// Power off the machine. Does not return on success; falls back to <see cref="Halt"/>
    /// if power ops are unavailable.
    /// </summary>
    [DoesNotReturn]
    public static void Shutdown()
    {
        CpuControl.ShutdownIfAvailable();
        while (true)
        {
            Halt();
        }
    }
}
