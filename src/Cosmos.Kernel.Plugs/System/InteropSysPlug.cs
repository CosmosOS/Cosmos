// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Diagnostics;
using System.Text;
using Cosmos.Build.API.Attributes;
using Cosmos.Kernel.Core.Security;
using Cosmos.Kernel.System;
using Cosmos.Kernel.System.Diagnostics;
using FutexTable = Cosmos.Kernel.Core.Scheduler.FutexTable;
using Monitor = Cosmos.Kernel.Core.Scheduler.Monitor;
using System.Runtime.InteropServices;
#if ARCH_ARM64
using Rtc = Cosmos.Kernel.HAL.ARM64.PL031Rtc;
#else
using Rtc = Cosmos.Kernel.HAL.X64.CmosRtc;
#endif


namespace Cosmos.Kernel.Plugs.System;

/// <summary>
/// Plug for Interop+Sys class to provide OS interop functions for bare-metal kernel.
/// </summary>
[Plug("Interop/Sys")]
public static class InteropSysPlug
{
    // Simple LFSR-based pseudo-random number generator state
    private static ulong s_randomState = 0x853c49e6748fea9bUL;

    /// <summary>
    /// Supplies the raw <c>SystemNative_GetHostName</c> call used by CoreLib's
    /// <c>Interop.Sys.GetHostName()</c>.
    /// </summary>
    [PlugMember]
    public static unsafe int GetHostName(byte* name, int nameLength)
    {
        if (name == null)
        {
            return (int)PalError.EFAULT;
        }

        byte[] bytes = Encoding.UTF8.GetBytes(DnsConfig.HostName);
        if (nameLength <= bytes.Length)
        {
            return (int)PalError.ENAMETOOLONG;
        }

        for (int i = 0; i < bytes.Length; i++)
        {
            name[i] = bytes[i];
        }

        name[bytes.Length] = 0;
        return 0;
    }

    /// <summary>
    /// Provides non-cryptographic random bytes for Random.Shared seeding.
    /// Uses a simple XorShift algorithm since we don't have OS randomness.
    /// </summary>
    [PlugMember]
    public static unsafe void GetNonCryptographicallySecureRandomBytes(byte* buffer, int length)
    {
        // Mix in some entropy from the timer/tick count
        ulong state = s_randomState;
        state ^= (ulong)Stopwatch.GetTimestamp();

        for (int i = 0; i < length; i++)
        {
            // XorShift64 algorithm
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;
            buffer[i] = (byte)(state & 0xFF);
        }

        s_randomState = state;
    }

    /// <summary>
    /// Provides cryptographically secure random bytes, for <c>Guid.NewGuid</c>
    /// and the rest of CoreLib's secure randomness, from the kernel's CSPRNG
    /// (<see cref="KernelRandom"/>, the generator behind the
    /// <c>RandomNumberGenerator</c> plug too). Its first use seeds it, which
    /// takes a few milliseconds. The non-cryptographic sibling above stays on
    /// its xorshift, which works however early the runtime first seeds
    /// <c>HashCode</c>, string hashing (Marvin) and <c>System.Random</c> from
    /// it. No key or nonce depends on those seeds, though Marvin's is what
    /// keeps an attacker from colliding the hashes of a string-keyed
    /// dictionary on purpose, which a xorshift over the counter only weakly
    /// prevents.
    /// </summary>
    /// <returns>Zero, which the caller reads as success. The target returns
    /// <see langword="int"/> rather than <see langword="void"/>, unlike its
    /// non-cryptographic sibling, and a plug whose return type disagrees with
    /// the target patches in a body that leaves the wrong thing on the stack:
    /// ILC then reports the method as always throwing on invalid IL.</returns>
    [PlugMember]
    public static unsafe int GetCryptographicallySecureRandomBytes(byte* buffer, int length)
    {
        KernelRandom.Fill(buffer, length);

        // Anything but zero makes the caller throw CryptographicException, and
        // the kernel generator has no failure mode.
        return 0;
    }

    /// <summary>
    /// Milliseconds elapsed since the platform RTC captured its boot reference;
    /// 0 when the timer feature is compiled out or the RTC is not initialized.
    /// </summary>
    [PlugMember]
    public static long GetLowResolutionTimestamp()
    {
        if (KernelFeatures.Timer)
        {
            if (Rtc.Instance is null)
            {
                return 0;
            }

            return Rtc.Instance.GetElapsedTicks() / TimeSpan.TicksPerMillisecond;
        }
        else
        {
            return 0;
        }
    }

    [PlugMember]
    public static int GetErrNo()
    {
        // Always return 0 (no error) for now
        return 0;
    }

    [PlugMember]
    public static void SetErrNo(int value)
    {
        // No-op for now
    }

    /// <summary>
    /// The kernel image is the process; <c>Environment.ProcessPath</c> and
    /// <c>AppContext.BaseDirectory</c> derive from this.
    /// </summary>
    [PlugMember]
    internal static string? GetProcessPath()
    {
        return "/kernel.elf";
    }

    /// <summary>
    /// The runtime's last step once <c>FailFast</c> has written its report: on
    /// Unix it ends the process. The kernel is the process, so park the CPU for
    /// good. The report itself arrives through <see cref="LogError"/>.
    /// </summary>
    [PlugMember]
    internal static void Abort()
    {
        while (true)
        {
            Power.Halt();
        }
    }

    /// <summary>
    /// Where the runtime writes its own diagnostics, the <c>FailFast</c> report
    /// among them. There is no stderr; the serial log is where they go.
    /// </summary>
    [PlugMember]
    internal static unsafe void LogError(byte* buffer, int count)
    {
        Log.WriteString(Encoding.UTF8.GetString(buffer, count));
    }

    /// <summary>
    /// Where the runtime's console writes (<c>Internal.Console.Write</c>, the
    /// stdout sibling of <see cref="LogError"/>): the serial log too.
    /// </summary>
    [PlugMember("Log")]
    internal static unsafe void LogOutput(byte* buffer, int count)
    {
        Log.WriteString(Encoding.UTF8.GetString(buffer, count));
    }

    /// <summary>
    /// The futex CoreLib's thread blocker waits on under Linux (<c>LowLevelLock</c>,
    /// the thread pool's semaphore), over the scheduler's monitors.
    /// </summary>
    [PlugMember]
    internal static unsafe void LowLevelFutex_WaitOnAddress(int* address, int comparand)
    {
        FutexTable.Wait(address, comparand);
    }

    [PlugMember]
    internal static unsafe bool LowLevelFutex_WaitOnAddressTimeout(int* address, int comparand, int timeoutMilliseconds)
    {
        return FutexTable.Wait(address, comparand, timeoutMilliseconds);
    }

    [PlugMember]
    internal static unsafe void LowLevelFutex_WakeByAddressSingle(int* address)
    {
        FutexTable.Wake(address);
    }

    [PlugMember]
    internal static IntPtr LowLevelMonitor_Create()
    {
        Monitor monitor = new();
        var gchandle = new GCHandle<Monitor>(monitor);

        return GCHandle<Monitor>.ToIntPtr(gchandle);
    }

    [PlugMember]
    internal static void LowLevelMonitor_Destroy(IntPtr monitor)
    {
        var gchandle = GCHandle<Monitor>.FromIntPtr(monitor);
        gchandle.Target.Dispose();
        gchandle.Dispose();
    }

    [PlugMember]
    internal static void LowLevelMonitor_Acquire(IntPtr monitor)
    {
        Log.Write("[LowLevelMonitor] Acquire BEGIN\n");
        var gchandle = GCHandle<Monitor>.FromIntPtr(monitor);
        gchandle.Target.Acquire();
        Log.Write("[LowLevelMonitor] Acquire END\n");
    }

    [PlugMember]
    internal static void LowLevelMonitor_Release(IntPtr monitor)
    {
        Log.Write("[LowLevelMonitor] Release\n");
        var gchandle = GCHandle<Monitor>.FromIntPtr(monitor);
        gchandle.Target.Release();
    }

    [PlugMember]
    internal static void LowLevelMonitor_Wait(IntPtr monitor)
    {
        Log.Write("[LowLevelMonitor] Wait BEGIN\n");
        var gchandle = GCHandle<Monitor>.FromIntPtr(monitor);
        gchandle.Target.Wait();
        Log.Write("[LowLevelMonitor] Wait END\n");
    }

    [PlugMember]
    internal static bool LowLevelMonitor_TimedWait(IntPtr monitor, int timeoutMilliseconds)
    {
        Log.Write("[LowLevelMonitor] LowLevelMonitor_TimedWait: BEGIN, timeout=");
        Log.WriteNumber(timeoutMilliseconds);
        Log.Write("ms\n");
        var mon = GCHandle<Monitor>.FromIntPtr(monitor).Target;

        if (timeoutMilliseconds < 0)
        {
            mon.Wait();
            return true;
        }

        mon.Wait(timeoutMilliseconds);

        return true;
    }

    [PlugMember]
    internal static void LowLevelMonitor_Signal_Release(IntPtr monitor)
    {
        Log.Write("[LowLevelMonitor] Signal_Release\n");
        var gchandle = GCHandle<Monitor>.FromIntPtr(monitor);
        gchandle.Target.Signal();
    }

}
