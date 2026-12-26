using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.X64.Bridge;

namespace Cosmos.Kernel.Core.X64.Cpu;

internal class X64CpuOps : ICpuOps
{
    public void Halt() => InternalCpu.Halt();

    public void DisableInterrupts() => InternalCpu.DisableInterrupts();

    public void EnableInterrupts() => InternalCpu.EnableInterrupts();

    /// <summary>
    /// TSC (Time Stamp Counter) frequency in Hz.
    /// Default is 1 GHz as a reasonable estimate for modern CPUs.
    /// Calibrated during kernel initialization using PIT as reference.
    /// </summary>
    public static long TscFrequency { get; private set; } = 1_000_000_000;

    /// <summary>
    /// Gets whether the TSC frequency has been calibrated.
    /// </summary>
    public static bool IsTscCalibrated { get; private set; }

    /// <summary>
    /// Reads the Time Stamp Counter (TSC).
    /// Returns a 64-bit value representing CPU cycles since reset.
    /// </summary>
    public static ulong ReadTSC() => X64CpuNative.ReadTsc();

    // Native import lives in Cosmos.Kernel.Core.X64/Bridge/Import/X64CpuNative.cs.

    /// <summary>
    /// Calibrates the TSC frequency using LAPIC timer as a reference.
    /// Must be called after LAPIC timer is calibrated.
    /// Must be called before any code accesses Stopwatch.Frequency.
    /// </summary>
    public static void CalibrateTsc()
    {
        if (!LocalApic.IsTimerCalibrated)
        {
            Serial.Write("[TSC] ERROR: LAPIC timer not calibrated\n");
            return;
        }

        const uint calibrationMs = 10;

        // Read TSC before
        ulong tscStart = X64CpuNative.ReadTsc();

        // Wait using calibrated LAPIC timer
        LocalApic.Wait(calibrationMs);

        // Read TSC after
        ulong tscEnd = X64CpuNative.ReadTsc();

        ulong tscElapsed = tscEnd - tscStart;
        ulong ticksPerMs = tscElapsed / calibrationMs;

        TscFrequency = (long)(ticksPerMs * 1000);
        IsTscCalibrated = true;
    }

    /// <summary>
    /// Calibrates the TSC against a polled PIT channel 2 one-shot, without
    /// initializing the APIC or delivering any interrupts. Boot-only, before
    /// drivers own the PIT or speaker. Keep the existing default on failure.
    /// </summary>
    public static void CalibrateTscWithoutInterrupts()
    {
        const ushort speakerPort = 0x61;
        const ushort pitCommand = 0x43;
        const ushort pitChannel2 = 0x42;
        const byte gate = 0x01;
        const byte speakerEnable = 0x02;
        const byte output = 0x20;
        const byte channel2OneShot = 0xB0;
        const ushort count = 11932;
        const uint pitFrequency = 1193182;
        const int maxPolls = 1_000_000;

        byte original = Native.IO.Read8(speakerPort);
        byte stopped = (byte)(original & ~(gate | speakerEnable));
        Native.IO.Write8(speakerPort, stopped);
        try
        {
            Native.IO.Write8(pitCommand, channel2OneShot);
            Native.IO.Write8(pitChannel2, (byte)(count & 0xFF));
            Native.IO.Write8(pitChannel2, (byte)(count >> 8));

            // Mode 0 drives OUT low when the count is loaded. Reject a
            // permanently high output rather than accepting a zero interval.
            if ((Native.IO.Read8(speakerPort) & output) != 0)
            {
                Serial.Write("[TSC] WARNING: PIT channel 2 did not arm; using default frequency\n");
                return;
            }

            ulong start = ReadTSC();
            Native.IO.Write8(speakerPort, (byte)(stopped | gate));
            for (int i = 0; i < maxPolls; i++)
            {
                if ((Native.IO.Read8(speakerPort) & output) != 0)
                {
                    ulong elapsed = ReadTSC() - start;
                    ulong frequency = elapsed * pitFrequency / count;
                    if (frequency > 0 && frequency <= long.MaxValue)
                    {
                        TscFrequency = (long)frequency;
                        IsTscCalibrated = true;
                        return;
                    }

                    break;
                }
            }

            Serial.Write("[TSC] WARNING: PIT channel 2 calibration failed; using default frequency\n");
        }
        finally
        {
            Native.IO.Write8(speakerPort, original);
        }
    }
}
