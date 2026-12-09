using System;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.FileSystem;

namespace DevKernel.Diagnostics;

/// <summary>
/// Optional last-boot comparison stored on the logical Users data volume.
/// No filesystem is required to collect or display the current boot timing.
/// Loading occurs after the FAT mount attempt; saving occurs only once the
/// primary shell has accepted its first input, outside the measured interval.
/// </summary>
internal static class BootTimeHistory
{
    private const string MountPoint = "/Users";
    private const string HistoryPath = "/Users/bootime.dat";
    private const int MaxStoredBytes = 32;
    private const ulong MicrosecondsPerMillisecond = 1000;
    private static readonly VfsMode s_historyMode = VfsMode.RegularFile | VfsMode.OwnerRead | VfsMode.OwnerWrite;
    private static bool s_saveAttempted;
    private static ulong s_previousMicroseconds;

    /// <summary>True when a valid timing was read from a preceding boot.</summary>
    public static bool HasPrevious { get; private set; }

    /// <summary>Elapsed milliseconds from the previous complete boot.</summary>
    public static double PreviousMilliseconds => s_previousMicroseconds / (double)MicrosecondsPerMillisecond;

    /// <summary>Read a previous result, without modifying the disk.</summary>
    public static void TryLoadPrevious()
    {
        if (!VfsManager.TryGetMount(MountPoint, out _))
        {
            return;
        }

        try
        {
            if (!VfsManager.TryOpenFile(HistoryPath, out IVfsFileHandle? file))
            {
                return;
            }

            try
            {
                Span<byte> bytes = stackalloc byte[MaxStoredBytes];
                long read = file.Read(bytes);
                if (read <= 0 || read > bytes.Length)
                {
                    return;
                }

                ulong number = 0;
                bool foundDigit = false;
                for (int i = 0; i < (int)read; i++)
                {
                    byte value = bytes[i];
                    if (value == (byte)'\n' || value == (byte)'\r')
                    {
                        break;
                    }

                    if (value < (byte)'0' || value > (byte)'9')
                    {
                        return;
                    }

                    ulong digit = (ulong)(value - (byte)'0');
                    if (number > (ulong.MaxValue - digit) / 10)
                    {
                        return;
                    }

                    number = number * 10 + digit;
                    foundDigit = true;
                }

                if (foundDigit)
                {
                    s_previousMicroseconds = number;
                    HasPrevious = true;
                }
            }
            finally
            {
                file.Dispose();
            }
        }
        catch (Exception)
        {
            // History is optional and may be unavailable on read-only media.
            // A broken/unmounted disk must never stop the interactive shell.
        }
    }

    /// <summary>Persist the completed result after the primary shell accepts its first input.</summary>
    public static void TrySaveCurrent()
    {
        if (s_saveAttempted || !BootTiming.IsComplete)
        {
            return;
        }

        s_saveAttempted = true;
        if (!VfsManager.TryGetMount(MountPoint, out _))
        {
            return;
        }

        try
        {
            if (!VfsManager.TryOpenFile(HistoryPath, out IVfsFileHandle? file))
            {
                if (!VfsManager.TryCreateFile(HistoryPath, s_historyMode)
                    || !VfsManager.TryOpenFile(HistoryPath, out file))
                {
                    return;
                }
            }

            try
            {
                VfsStat empty = default;
                empty.Mode = VfsMode.RegularFile;
                empty.Size = 0;
                if (!file.TrySetAttr(SetAttrFlags.Size, empty)
                    || !file.TrySeek(0, SeekWhence.Set))
                {
                    return;
                }

                ulong microseconds = (ulong)(BootTiming.TotalMilliseconds * MicrosecondsPerMillisecond + 0.5);
                string text = microseconds.ToString();
                if (text.Length + 1 > MaxStoredBytes)
                {
                    return;
                }

                Span<byte> bytes = stackalloc byte[MaxStoredBytes];
                for (int i = 0; i < text.Length; i++)
                {
                    bytes[i] = (byte)text[i];
                }

                bytes[text.Length] = (byte)'\n';
                ReadOnlySpan<byte> result = bytes[..(text.Length + 1)];
                if (file.Write(result) == result.Length)
                {
                    file.TryFlush();
                }
            }
            finally
            {
                file.Dispose();
            }
        }
        catch (Exception)
        {
            // History is best-effort; never fail shell input due to a disk.
        }
    }
}
