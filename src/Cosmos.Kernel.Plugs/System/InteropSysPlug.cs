// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Diagnostics;
using System.Text;
using Cosmos.Build.API.Attributes;
using Cosmos.Kernel.Core.Security;
using Cosmos.Kernel.System;
using Cosmos.Kernel.System.Diagnostics;
using Cosmos.Kernel.System.Network;
using Cosmos.Kernel.Plugs.System.IO;
using Microsoft.Win32.SafeHandles;
using FutexTable = Cosmos.Kernel.Core.Scheduler.FutexTable;
using Monitor = Cosmos.Kernel.Core.Scheduler.Monitor;
using System.Runtime.InteropServices;
using PalError = global::Interop.Error;
using PalSys = global::Interop.Sys;
using System.Runtime.CompilerServices;
using System.Diagnostics.CodeAnalysis;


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
    /// <summary>
    /// Tracks the backing memory for a shared file mapping, along with its capacity and reference count.
    /// </summary>
    private sealed class SharedFileMapping
    {
        public SharedFileMapping(IntPtr backing, nuint capacity, int fd)
        {
            Backing = backing;
            Capacity = capacity;
            Fd = fd;
            RefCount = 0;
        }

        public IntPtr Backing { get; set; }
        public nuint Capacity { get; set; }
        public int Fd { get; }
        public int RefCount { get; set; }
    }

    /// <summary>
    /// Memory mapping state class.
    /// </summary>
    private sealed class MappingState
    {
        public MappingState(IntPtr address, ulong length, int fd, long offset, bool writable, SharedFileMapping? sharedFileMapping)
        {
            Address = address;
            Length = length;
            Fd = fd;
            Offset = offset;
            Writable = writable;
            Shared = sharedFileMapping is not null;
            SharedFileMapping = sharedFileMapping;
        }

        public IntPtr Address { get; set; }
        public ulong Length { get; }
        public int Fd { get; }
        public long Offset { get; }
        public bool Writable { get; }
        [MemberNotNullWhen(true, nameof(SharedFileMapping))]
        public bool Shared { get; }
        public SharedFileMapping? SharedFileMapping { get; }
    }

    private static readonly List<MappingState> s_mappings = [];
    private static readonly List<SharedFileMapping> s_sharedFileMappings = [];

    // Simple LFSR-based pseudo-random number generator state
    private static ulong s_randomState = 0x853c49e6748fea9bUL;

    [PlugMember]
    internal static unsafe IntPtr MMap(IntPtr address, ulong length, PalSys.MemoryMappedProtections protections, PalSys.MemoryMappedFlags flags, SafeFileHandle fd, long offset)
    {
        if (fd is null)
        {
            return FailMappingPointer(PalError.EBADF);
        }

        return MMapCore(address, length, protections, flags,
            (int)fd.DangerousGetHandle(), offset);
    }

    [PlugMember]
    internal static unsafe IntPtr MMap(IntPtr address, ulong length, PalSys.MemoryMappedProtections protections, PalSys.MemoryMappedFlags flags, IntPtr fd, long offset)
    {
        return MMapCore(address, length, protections, flags, (int)fd, offset);
    }

    /// <summary>
    /// Unmaps a view and persists its bytes back to the file if it is shared.
    /// </summary>
    /// <param name="address">The base address of the view to unmap.</param>
    /// <param name="length">The length of the view to unmap.</param>
    [PlugMember]
    internal static unsafe int MUnmap(IntPtr address, ulong length)
    {
        MappingState? mapping = FindMapping(address);
        if (mapping is null || mapping.Length != length)
        {
            return FailMappingInt(PalError.EINVAL);
        }

        // Persist the view's bytes back to the file if it is shared.
        PalError error = SyncMapping(mapping, mapping.Length);
        if (error != PalError.SUCCESS)
        {
            return FailMappingInt(error);
        }

        s_mappings.Remove(mapping);
        ReleaseMapping(mapping);
        return 0;
    }

    /// <summary>
    /// Writes the requested amount of bytes from the view back to the file.
    /// </summary>
    /// <param name="address">The base address of the view to sync.</param>
    /// <param name="length">Number of bytes to write to the file.</param>
    /// <param name="flags">Currently ignored.</param>
    [PlugMember]
    internal static int MSync(IntPtr address, ulong length, PalSys.MemoryMappedSyncFlags flags)
    {
        MappingState? mapping = FindMapping(address);
        if (mapping is null || length > mapping.Length)
        {
            return FailMappingInt(PalError.EINVAL);
        }

        PalError error = SyncMapping(mapping, length);
        return error == PalError.SUCCESS ? 0 : FailMappingInt(error);
    }

    [PlugMember]
    internal static int MAdvise(IntPtr address, ulong length, PalSys.MemoryAdvice advice)
    {
        // Currently do nothing but validate that the mapping exists and that the range is valid.
        // TODO: Implement actual behaviou once Virtual Memory support is added.
        MappingState? mapping = FindMapping(address);
        if (mapping is null || length > mapping.Length)
        {
            return FailMappingInt(PalError.EINVAL);
        }

        return 0;
    }

    /// <summary>
    /// Creates a new memory mapping, either anonymous or backed by a file descriptor.
    /// </summary>
    /// <param name="address">The requested base address of the mapping, or IntPtr.Zero for any address.</param>
    /// <param name="length">The length of the mapping.</param>
    /// <param name="protections">The requested memory protections for the mapping.</param>
    /// <param name="flags">The requested mapping flags.</param>
    /// <param name="fd">The file descriptor backing the mapping, or -1 for anonymous mappings.</param>
    /// <param name="offset">The offset in the file backing the mapping.</param>
    private static unsafe IntPtr MMapCore(IntPtr address, ulong length, PalSys.MemoryMappedProtections protections, PalSys.MemoryMappedFlags flags, int fd, long offset)
    {
        _ = address;

        if (length == 0 || offset < 0 || length > long.MaxValue || offset > long.MaxValue - (long)length)
        {
            return FailMappingPointer(PalError.EINVAL);
        }

        bool anonymous = (flags & PalSys.MemoryMappedFlags.MAP_ANONYMOUS) != 0;
        bool shared = (flags & PalSys.MemoryMappedFlags.MAP_SHARED) != 0;
        if (!anonymous && fd < 0)
        {
            return FailMappingPointer(PalError.EBADF);
        }

        if (!anonymous && shared)
        {
            SharedFileMapping? sharedMapping = FindSharedFileMapping(fd);
            bool createdSharedMapping = sharedMapping is null;
            if (sharedMapping is null)
            {
                nuint capacity = (nuint)(offset + (long)length);
                sharedMapping = CreateSharedFileMapping(fd, capacity);
                if (sharedMapping is null)
                {
                    return FailMappingPointer(PalError.ENOMEM);
                }

                PalError readError = ReadSharedFileMapping(sharedMapping);
                if (readError != PalError.SUCCESS)
                {
                    RemoveSharedFileMapping(sharedMapping);
                    NativeMemory.Free((void*)sharedMapping.Backing);
                    return FailMappingPointer(readError);
                }
            }
            else
            {
                nuint required = (nuint)(offset + (long)length);
                if (required > sharedMapping.Capacity)
                {
                    PalError growError = GrowSharedFileMapping(sharedMapping, required);
                    if (growError != PalError.SUCCESS)
                    {
                        return FailMappingPointer(growError);
                    }
                }
            }

            IntPtr mappingAddress = (IntPtr)((byte*)sharedMapping.Backing + (nuint)offset);
            bool writable = (protections & PalSys.MemoryMappedProtections.PROT_WRITE) != 0;
            if (!TryAddMapping(mappingAddress, length, fd, offset, writable, sharedMapping))
            {
                if (createdSharedMapping)
                {
                    RemoveSharedFileMapping(sharedMapping);
                    NativeMemory.Free((void*)sharedMapping.Backing);
                }

                return FailMappingPointer(PalError.ENOMEM);
            }

            sharedMapping.RefCount++;
            return mappingAddress;
        }

        void* memory;
        try
        {
            memory = NativeMemory.Alloc((nuint)length);
        }
        catch (OutOfMemoryException)
        {
            return FailMappingPointer(PalError.ENOMEM);
        }

        if (memory == null)
        {
            return FailMappingPointer(PalError.ENOMEM);
        }

        NativeMemory.Clear(memory, (nuint)length);

        if (!anonymous)
        {
            ulong totalRead = 0;
            while (totalRead < length)
            {
                int chunk = (int)Math.Min(length - totalRead, int.MaxValue);

                var error = FileDescriptorTable.PRead(fd, (byte*)memory + totalRead, chunk, offset + (long)totalRead, out int bytesRead);

                if (error != PalError.SUCCESS)
                {
                    NativeMemory.Free(memory);
                    return FailMappingPointer(error);
                }

                if (bytesRead == 0)
                {
                    break;
                }

                totalRead += (ulong)bytesRead;
                if (bytesRead < chunk)
                {
                    break;
                }
            }
        }

        bool mappingWritable = (protections & PalSys.MemoryMappedProtections.PROT_WRITE) != 0;
        if (!TryAddMapping((IntPtr)memory, length, anonymous ? -1 : fd, offset, mappingWritable, null))
        {
            NativeMemory.Free(memory);
            return FailMappingPointer(PalError.ENOMEM);
        }

        return (IntPtr)memory;
    }

    /// <summary>
    /// Creates a new shared backing for a file descriptor.
    /// </summary>
    private static unsafe SharedFileMapping? CreateSharedFileMapping(int fd, nuint capacity)
    {
        void* backing;
        try
        {
            backing = NativeMemory.Alloc(capacity);
        }
        catch (OutOfMemoryException)
        {
            return null;
        }

        if (backing == null)
        {
            return null;
        }

        // Ensure there is no garbage in the newly allocated backing.
        NativeMemory.Clear(backing, capacity);

        SharedFileMapping mapping;
        try
        {
            mapping = new SharedFileMapping((IntPtr)backing, capacity, fd);
            s_sharedFileMappings.Add(mapping);
        }
        catch (OutOfMemoryException)
        {
            NativeMemory.Free(backing);
            return null;
        }

        return mapping;
    }

    /// <summary>
    /// Tries to adds one view to the mapping table.
    /// </summary>
    /// <param name="address">The base address of the view.</param>
    /// <param name="length">The length of the view.</param>
    /// <param name="fd">The file descriptor backing the view, or -1</param>
    /// <param name="offset">The offset in the file backing the view.</param>
    /// <param name="writable">Whether the view is writable.</param>
    /// <param name="sharedFileMapping">The shared backing for the view, or null if the view is private.</param>
    /// <returns>True if the mapping was added successfully; false if there was not enough memory.</returns>
    private static bool TryAddMapping(IntPtr address, ulong length, int fd, long offset, bool writable, SharedFileMapping? sharedFileMapping)
    {
        try
        {
            s_mappings.Add(new MappingState(address, length, fd, offset, writable, sharedFileMapping));
            return true;
        }
        catch (OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>
    /// Load the file content into the shared view. Stops at EOF or backing capacity.
    /// </summary>
    /// <param name="mapping">The shared view to read into.</param>
    private static unsafe PalError ReadSharedFileMapping(SharedFileMapping mapping)
    {
        return ReadSharedFileMapping(mapping, 0);
    }

    /// <summary>
    /// Load file content at the specified offset of the shared view. Stops at EOF or backing capacity.
    /// </summary>
    /// <param name="mapping">The shared view to read into.</param>
    /// <param name="offset">The offset in the backing to start reading into.</param>
    private static unsafe PalError ReadSharedFileMapping(SharedFileMapping mapping, nuint offset)
    {
        ulong totalRead = offset;
        while (totalRead < mapping.Capacity)
        {
            int chunk = (int)Math.Min(mapping.Capacity - totalRead, int.MaxValue);

            PalError error = FileDescriptorTable.PRead(mapping.Fd, (byte*)mapping.Backing + totalRead, chunk, (long)totalRead, out int bytesRead);

            if (error != PalError.SUCCESS)
            {
                return error;
            }

            if (bytesRead == 0)
            {
                break;
            }

            totalRead += (ulong)bytesRead;
            if (bytesRead < chunk)
            {
                break;
            }
        }

        return PalError.SUCCESS;
    }

    /// <summary>
    /// Grows the backing memory of the shared view to the requested capacity, preserving existing content.
    /// </summary>
    /// <param name="mapping">The shared view to grow.</param>
    /// <param name="required">The new required capacity.</param>
    private static unsafe PalError GrowSharedFileMapping(SharedFileMapping mapping, nuint required)
    {
        //TODO: Consider changing to virtual memory allocation/commiting once it is implemented.
        nuint oldCapacity = mapping.Capacity;
        void* newBacking;
        try
        {
            newBacking = NativeMemory.Alloc(required);
        }
        catch (OutOfMemoryException)
        {
            return PalError.ENOMEM;
        }

        if (newBacking == null)
        {
            return PalError.ENOMEM;
        }

        // Copy the existing content to the new backing.
        NativeMemory.Copy((void*)mapping.Backing, newBacking, oldCapacity);
        // Ensure there is no garbage in the newly allocated portion of the backing.
        NativeMemory.Clear((byte*)newBacking + oldCapacity, required - oldCapacity);

        IntPtr oldBacking = mapping.Backing;
        mapping.Backing = (IntPtr)newBacking;
        mapping.Capacity = required;

        // Loads the rest of the file contents into the new backing, starting from the old capacity.
        PalError readError = ReadSharedFileMapping(mapping, oldCapacity);
        if (readError != PalError.SUCCESS)
        {
            mapping.Backing = oldBacking;
            mapping.Capacity = oldCapacity;
            NativeMemory.Free(newBacking);
            return readError;
        }

        // Update the addresses of all mapping views that reference this shared backing.
        for (int i = 0; i < s_mappings.Count; i++)
        {
            MappingState existing = s_mappings[i];
            if (existing.SharedFileMapping == mapping)
            {
                existing.Address = (IntPtr)((byte*)newBacking + (nuint)existing.Offset);
            }
        }

        // Free the old memory block.
        NativeMemory.Free((void*)oldBacking);

        return PalError.SUCCESS;
    }

    /// <summary>
    /// Finds the shared file mapping associated with a descriptor.
    /// </summary>
    /// <param name="fd">The descriptor to look up.</param>
    /// <returns>The mapping record, or null if none exists.</returns>
    private static SharedFileMapping? FindSharedFileMapping(int fd)
    {
        for (int i = 0; i < s_sharedFileMappings.Count; i++)
        {
            SharedFileMapping mapping = s_sharedFileMappings[i];
            if (mapping.Fd == fd)
            {
                return mapping;
            }
        }

        return null;
    }

    /// <summary>
    /// Removes a shared file mapping from the known list of shared mappings.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RemoveSharedFileMapping(SharedFileMapping mapping)
    {
        s_sharedFileMappings.Remove(mapping);
    }

    /// <summary>
    /// Persists the requested amount of bytes of a shared view back to its file.
    /// </summary>
    /// <param name="mapping">Mapping of the shared view to sync.</param>
    /// <param name="length">Amount of bytes to write back.</param>
    private static unsafe PalError SyncMapping(MappingState mapping, ulong length)
    {
        if (!mapping.Shared || !mapping.Writable || mapping.Fd < 0 || length == 0)
        {
            return PalError.SUCCESS;
        }

        ulong totalWritten = 0;
        while (totalWritten < length)
        {
            int chunk = (int)Math.Min(length - totalWritten, int.MaxValue);
            PalError error = FileDescriptorTable.PWrite(mapping.Fd, (byte*)mapping.Address + totalWritten, chunk, mapping.Offset + (long)totalWritten, out int bytesWritten);
            if (error != PalError.SUCCESS)
            {
                return error;
            }

            if (bytesWritten == 0)
            {
                return PalError.EIO;
            }

            totalWritten += (ulong)bytesWritten;
        }

        return PalError.SUCCESS;
    }

    /// <summary>
    /// Finds a view by its currently recorded base address.
    /// </summary>
    private static MappingState? FindMapping(IntPtr address)
    {
        for (int i = 0; i < s_mappings.Count; i++)
        {
            MappingState mapping = s_mappings[i];
            if (mapping.Address == address)
            {
                return mapping;
            }
        }

        return null;
    }

    /// <summary>
    /// Releases the backing memory for a mapping view.
    /// </summary>
    private static unsafe void ReleaseMapping(MappingState mapping)
    {
        // If the mapping is not shared, then free the backing memory directly.
        if (!mapping.Shared)
        {
            NativeMemory.Free((void*)mapping.Address);
            return;
        }

        // Only free the shared backing if there is no other view using it.
        var sharedMapping = mapping.SharedFileMapping;

        sharedMapping.RefCount--;
        if (sharedMapping.RefCount == 0)
        {
            RemoveSharedFileMapping(sharedMapping);
            NativeMemory.Free((void*)sharedMapping.Backing);
        }
    }

    /// <summary>
    /// Sets the PAL error and returns the null mapping failure sentinel.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static IntPtr FailMappingPointer(PalError error)
    {
        Marshal.SetLastPInvokeError((int)error);
        return IntPtr.Zero;
    }

    /// <summary>
    /// Sets the PAL error and returns the integer failure sentinel.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int FailMappingInt(PalError error)
    {
        Marshal.SetLastPInvokeError((int)error);
        return -1;
    }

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
            Marshal.SetLastPInvokeError((int)PalError.ENAMETOOLONG);
            return -1;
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
