// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.IO;

namespace Cosmos.Kernel.HAL.Boot;

/// <summary>CPU lifecycle and interrupt scopes used by System.</summary>
internal static class CpuControl
{
    internal static void EnableInterrupts() => InternalCpu.EnableInterrupts();

    internal static void Halt() => InternalCpu.Halt();

    // Preserve the existing platform dispatch and null behavior. Keyboard
    // and console waits do nothing when CPU operations are not registered.
    internal static void HaltIfAvailable() => PlatformHAL.CpuOps?.Halt();

    // Power.Halt retains its original fallback when no platform CPU exists.
    internal static bool TryPlatformHalt()
    {
        ICpuOps? cpu = PlatformHAL.CpuOps;
        if (cpu is null)
        {
            return false;
        }

        cpu.Halt();
        return true;
    }

    internal static bool IsPowerSupported => PlatformHAL.PowerOps is not null;

    internal static void RebootIfAvailable() => PlatformHAL.PowerOps?.Reboot();

    internal static void ShutdownIfAvailable() => PlatformHAL.PowerOps?.Shutdown();

    internal static void DisableEarlyConsole() => EarlyGop.Enabled = false;

    internal static InterruptScope DisableInterruptsScope() => new();

    internal ref struct InterruptScope
    {
        private InternalCpu.InterruptScope _scope;

        public InterruptScope()
        {
            _scope = InternalCpu.DisableInterruptsScope();
        }

        public void Dispose() => _scope.Dispose();
    }
}
