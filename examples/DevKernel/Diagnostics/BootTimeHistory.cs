using System;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.FileSystem;

namespace DevKernel.Diagnostics;

/// <summary>
/// Best-effort boot-time history on the logical Users volume. No filesystem
/// access is needed to collect the current kernel-to-shell measurement.
///
/// After the first primary-shell input, append this boot's measurement without
/// reading the file. The 'bootime' command is the only caller that reads the
/// history, which avoids disk I/O while the kernel is starting and preserves
/// the preceding boot even when other commands are executed first.
/// </summary>
internal static class BootTimeHistory
{
    private const string MountPoint = "/Users";
    private const string HistoryPath = "/Users/bootime.dat";

    // One unsigned 64-bit microsecond count uses at most 20 ASCII digits and
    // one newline. Reading 128 bytes from the end suffices for multiple
    // complete records even if the file contains years of historical boots.
    private const int MaxReadBytes = 128;
    private const int MaxRecordDigits = 20;
    private const ulong MicrosecondsPerMillisecond = 1000;

    private static readonly VfsMode s_historyMode = VfsMode.RegularFile | VfsMode.OwnerRead | VfsMode.OwnerWrite;
    private static bool s_saveAttempted;
    private static bool s_currentAppended;
    private static ulong s_currentMicroseconds;
    private static ulong s_previousMicroseconds;

    /// <summary>True if the last explicit history read found an earlier boot.</summary>
    public static bool HasPrevious { get; private set; }

    /// <summary>Elapsed milliseconds from the preceding complete boot.</summary>
    public static double PreviousMilliseconds => s_previousMicroseconds / (double)MicrosecondsPerMillisecond;

    /// <summary>
    /// Called only by the 'bootime' command. Read at most the last 128 bytes,
    /// skipping a partial first line, and return the most recent measurement
    /// that is not the entry appended by this running kernel.
    /// </summary>
    public static void TryLoadPrevious()
    {
        // Never retain an older answer after media has been removed or the
        // history file has changed between 'bootime' invocations.
        HasPrevious = false;
        s_previousMicroseconds = 0;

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
                if (!file.TryStat(out VfsStat stat) || stat.Size <= 0)
                {
                    return;
                }

                // VfsStat.Size is unsigned; VFS seeking is signed. Reject
                // impossible offsets rather than overflowing the conversion.
                if (stat.Size > (ulong)long.MaxValue)
                {
                    return;
                }

                long fileSize = (long)stat.Size;
                long start = fileSize > MaxReadBytes ? fileSize - MaxReadBytes : 0;
                if (!file.TrySeek(start, SeekWhence.Set))
                {
                    return;
                }

                Span<byte> bytes = stackalloc byte[MaxReadBytes];
                int wanted = (int)(fileSize - start);
                long read = file.Read(bytes[..wanted]);
                if (read != wanted)
                {
                    return;
                }

                // When reading the end of a long file, the first byte may be
                // halfway through an older number. Discard that first line.
                bool skipPartialFirstLine = start != 0;
                int lineStart = 0;
                ulong newest = 0;
                ulong previous = 0;
                int completeRecords = 0;

                for (int i = 0; i < (int)read; i++)
                {
                    if (bytes[i] != (byte)'\n')
                    {
                        continue;
                    }

                    if (skipPartialFirstLine)
                    {
                        skipPartialFirstLine = false;
                        lineStart = i + 1;
                        continue;
                    }

                    ReadOnlySpan<byte> line = bytes[lineStart..i];
                    if (!line.IsEmpty && line[^1] == (byte)'\r')
                    {
                        line = line[..^1];
                    }

                    if (!TryParseMicroseconds(line, out ulong measurement))
                    {
                        // Do not invent a previous time from corrupt data.
                        return;
                    }

                    previous = newest;
                    newest = measurement;
                    completeRecords++;
                    lineStart = i + 1;
                }

                if (completeRecords == 0)
                {
                    return;
                }

                // The shell appends this boot before executing its first
                // command. If that append succeeded, newest is the current
                // boot and the record immediately before it is the previous
                // boot. An old single-line file is handled automatically.
                if (s_currentAppended && newest == s_currentMicroseconds)
                {
                    if (completeRecords < 2)
                    {
                        return; // First-ever boot: no earlier measurement.
                    }

                    s_previousMicroseconds = previous;
                }
                else
                {
                    // A read-only/unmounted volume may have prevented the
                    // append; in that case the final entry is from a prior boot.
                    s_previousMicroseconds = newest;
                }

                HasPrevious = true;
            }
            finally
            {
                file.Dispose();
            }
        }
        catch (Exception)
        {
            // Optional comparison must not break the interactive shell.
        }
    }

    /// <summary>
    /// Append this boot once, after the first primary-shell input. Do not
    /// read or truncate the history: the previous entry must stay available
    /// until 'bootime' explicitly asks for it.
    /// </summary>
    public static void TrySaveCurrent()
    {
        if (s_saveAttempted || !BootTiming.IsComplete)
        {
            return;
        }

        if (!VfsManager.TryGetMount(MountPoint, out _))
        {
            // The user might format and activate Users later in this boot.
            // Check again after a later command rather than losing the sample.
            return;
        }

        s_saveAttempted = true;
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
                // Seeking to EOF preserves legacy 0.0.19-0.0.21 history and
                // all subsequent entries, without an eager disk read.
                if (!file.TrySeek(0, SeekWhence.End))
                {
                    return;
                }

                ulong microseconds = (ulong)(BootTiming.TotalMilliseconds * MicrosecondsPerMillisecond + 0.5);
                string text = microseconds.ToString();
                if (text.Length > MaxRecordDigits)
                {
                    return;
                }

                Span<byte> bytes = stackalloc byte[MaxRecordDigits + 1];
                for (int i = 0; i < text.Length; i++)
                {
                    bytes[i] = (byte)text[i];
                }

                bytes[text.Length] = (byte)'\n';
                ReadOnlySpan<byte> record = bytes[..(text.Length + 1)];
                if (file.Write(record) == record.Length)
                {
                    s_currentMicroseconds = microseconds;
                    s_currentAppended = true;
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
            // An unavailable/read-only Users volume does not prevent boot.
        }
    }

    private static bool TryParseMicroseconds(ReadOnlySpan<byte> line, out ulong result)
    {
        result = 0;
        if (line.IsEmpty || line.Length > MaxRecordDigits)
        {
            return false;
        }

        foreach (byte value in line)
        {
            if (value < (byte)'0' || value > (byte)'9')
            {
                return false;
            }

            ulong digit = (ulong)(value - (byte)'0');
            if (result > (ulong.MaxValue - digit) / 10)
            {
                return false;
            }

            result = result * 10 + digit;
        }

        return true;
    }
}
