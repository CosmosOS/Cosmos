// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.System.FileSystem;
using PalError = global::Interop.Error;
using PalSys = global::Interop.Sys;

namespace Cosmos.Kernel.Plugs.System.IO;

/// <summary>
/// Backing tables for the <c>Interop.Sys</c> memory-mapping plugs: the views
/// <c>mmap</c> handed out and the memory behind them. Until the kernel has
/// virtual memory to map a file with, a view is a block of the kernel heap.
/// A private or anonymous view owns its block, loaded from the file for a
/// private one. The shared views of one file look into one block, which
/// holds the whole file and never moves, since a view keeps the address it
/// was given.
/// </summary>
/// <remarks>
/// A writable shared view reaches the file when it is synced or unmapped,
/// through the open file it was mapped from. It holds that open file until
/// it is unmapped: closing the descriptor frees the number alone. Like
/// <see cref="FileDescriptorTable"/>, this table assumes single-threaded
/// use and takes no locks. The block is sized to the file when its first
/// view is made: a view past it, of a file that grew while views were open,
/// is refused until the last of them is unmapped.
/// </remarks>
internal static unsafe class MemoryMappingTable
{
    private static readonly List<MappingState> s_mappings = [];
    private static readonly List<SharedFileMapping> s_sharedFileMappings = [];

    /// <summary>
    /// Creates a new memory mapping, either anonymous or backed by a file descriptor.
    /// </summary>
    /// <param name="length">The length of the mapping.</param>
    /// <param name="protections">The requested memory protections for the mapping.</param>
    /// <param name="flags">The requested mapping flags.</param>
    /// <param name="fd">The file descriptor backing the mapping, or -1 for anonymous mappings.</param>
    /// <param name="offset">The offset in the file backing the mapping.</param>
    /// <param name="address">The base address of the new view, or IntPtr.Zero when the mapping failed.</param>
    internal static PalError Map(ulong length, PalSys.MemoryMappedProtections protections, PalSys.MemoryMappedFlags flags, int fd, long offset, out IntPtr address)
    {
        address = IntPtr.Zero;

        if (length == 0 || offset < 0 || length > long.MaxValue || offset > long.MaxValue - (long)length)
        {
            return PalError.EINVAL;
        }

        bool anonymous = (flags & PalSys.MemoryMappedFlags.MAP_ANONYMOUS) != 0;
        bool shared = (flags & PalSys.MemoryMappedFlags.MAP_SHARED) != 0;
        if (!anonymous && fd < 0)
        {
            return PalError.EBADF;
        }

        if (!anonymous && shared)
        {
            FileDescriptorTable.OpenFileState? openFile = FileDescriptorTable.GetOpenFile(fd);
            if (openFile is null)
            {
                return PalError.EBADF;
            }

            // mmap(2): the descriptor is open for reading, and for writing
            // too when the shared view may write.
            bool writable = (protections & PalSys.MemoryMappedProtections.PROT_WRITE) != 0;
            if (!openFile.Readable || (writable && !openFile.Writable))
            {
                return PalError.EACCES;
            }

            PalError statError = FileDescriptorTable.StatDescriptor(fd, out PalSys.FileStatus status);
            if (statError != PalError.SUCCESS)
            {
                return statError;
            }

            UInt128 fileId = ((UInt128)unchecked((ulong)status.Dev) << 64) | unchecked((ulong)status.Ino);
            nuint required = (nuint)(offset + (long)length);

            SharedFileMapping? sharedMapping = FindSharedFileMapping(fileId);
            bool createdSharedMapping = sharedMapping is null;
            if (sharedMapping is null)
            {
                // The block is sized once, to the whole file: a view keeps the
                // address it was given, so the block can never move. The BCL
                // sets the file's length to a map's capacity before its first
                // view and refuses a view past it, so the views of one map fit.
                nuint capacity = Math.Max(required, (nuint)status.Size);
                sharedMapping = CreateSharedFileMapping(fileId, capacity);
                if (sharedMapping is null)
                {
                    return PalError.ENOMEM;
                }

                PalError readError = ReadSharedFileMapping(sharedMapping, openFile);
                if (readError != PalError.SUCCESS)
                {
                    RemoveSharedFileMapping(sharedMapping);
                    NativeMemory.Free((void*)sharedMapping.Backing);
                    return readError;
                }
            }
            else if (required > sharedMapping.Capacity)
            {
                // The file grew while views of it were open. Moving the block
                // would leave those views on freed memory.
                return PalError.ENOMEM;
            }

            IntPtr mappingAddress = (IntPtr)((byte*)sharedMapping.Backing + (nuint)offset);
            if (!TryAddMapping(mappingAddress, length, offset, writable, sharedMapping, openFile))
            {
                if (createdSharedMapping)
                {
                    RemoveSharedFileMapping(sharedMapping);
                    NativeMemory.Free((void*)sharedMapping.Backing);
                }

                return PalError.ENOMEM;
            }

            sharedMapping.RefCount++;
            address = mappingAddress;
            return PalError.SUCCESS;
        }

        void* memory;
        try
        {
            memory = NativeMemory.Alloc((nuint)length);
        }
        catch (OutOfMemoryException)
        {
            return PalError.ENOMEM;
        }

        if (memory == null)
        {
            return PalError.ENOMEM;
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
        }

        bool mappingWritable = (protections & PalSys.MemoryMappedProtections.PROT_WRITE) != 0;
        if (!TryAddMapping((IntPtr)memory, length, offset, mappingWritable, null, null))
        {
            NativeMemory.Free(memory);
            return PalError.ENOMEM;
        }

        address = (IntPtr)memory;
        return PalError.SUCCESS;
    }

    /// <summary>
    /// Unmaps a view and persists its bytes back to the file if it is shared.
    /// </summary>
    /// <param name="address">The base address of the view to unmap.</param>
    /// <param name="length">The length of the view to unmap.</param>
    internal static PalError Unmap(IntPtr address, ulong length)
    {
        MappingState? mapping = FindMapping(address, length, exact: true);
        if (mapping is null)
        {
            return PalError.EINVAL;
        }

        // Persist the view's bytes back to the file if it is shared.
        PalError error = SyncMapping(mapping, mapping.Length);
        if (error != PalError.SUCCESS)
        {
            return error;
        }

        s_mappings.Remove(mapping);
        ReleaseMapping(mapping);
        return PalError.SUCCESS;
    }

    /// <summary>
    /// Writes the requested amount of bytes from the view back to the file.
    /// </summary>
    /// <param name="address">The base address of the view to sync.</param>
    /// <param name="length">Number of bytes to write to the file.</param>
    internal static PalError Sync(IntPtr address, ulong length)
    {
        MappingState? mapping = FindMapping(address, length, exact: false);
        if (mapping is null)
        {
            return PalError.EINVAL;
        }

        if (length == 0)
        {
            // Nothing to sync.
            return PalError.SUCCESS;
        }

        // To avoid writing partial pages, we round up the length to the next page boundary.
        ulong extra = Math.Min(mapping.Length - length, PageAllocator.PageSize - 1);
        return SyncMapping(mapping, length + extra);
    }

    /// <summary>
    /// Takes advice about a range of a view: nothing but a check that the view exists
    /// and that the range is inside it.
    /// </summary>
    /// <param name="address">The base address of the view.</param>
    /// <param name="length">The length of the range.</param>
    internal static PalError Advise(IntPtr address, ulong length)
    {
        // TODO: Implement actual behavior once Virtual Memory support is added.
        MappingState? mapping = FindMapping(address, length, exact: false);
        if (mapping is null)
        {
            return PalError.EINVAL;
        }

        return PalError.SUCCESS;
    }

    /// <summary>
    /// Creates a new shared backing for a file.
    /// </summary>
    private static SharedFileMapping? CreateSharedFileMapping(UInt128 fileId, nuint capacity)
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
            mapping = new SharedFileMapping(fileId, (IntPtr)backing, capacity);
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
    /// <param name="offset">The offset in the file backing the view.</param>
    /// <param name="writable">Whether the view is writable.</param>
    /// <param name="sharedFileMapping">The shared backing for the view, or null if the view is private.</param>
    /// <param name="openFile">
    /// The open file a shared view is mapped from, or <see langword="null"/> for a private view.
    /// The view takes a reference on it here, which <see cref="ReleaseMapping"/> gives back.
    /// </param>
    /// <returns>
    /// True if the mapping was added successfully; false if there was not enough memory
    /// or the open file could not be held, and then no reference is left on it.
    /// </returns>
    private static bool TryAddMapping(IntPtr address, ulong length, long offset, bool writable, SharedFileMapping? sharedFileMapping, FileDescriptorTable.OpenFileState? openFile)
    {
        if (openFile is not null && !openFile.TryAddRef())
        {
            return false;
        }

        try
        {
            s_mappings.Add(new MappingState(address, length, offset, writable, sharedFileMapping, openFile));
            return true;
        }
        catch (OutOfMemoryException)
        {
            openFile?.Release();
            return false;
        }
    }

    /// <summary>
    /// Load the file content into the shared view. Stops at EOF or backing capacity.
    /// </summary>
    /// <param name="mapping">The shared view to read into.</param>
    /// <param name="openFile">The open file to read through, which <see cref="Map"/> checked is open for reading.</param>
    private static PalError ReadSharedFileMapping(SharedFileMapping mapping, FileDescriptorTable.OpenFileState openFile)
    {
        var fileHandle = openFile.Handle;

        long saved = fileHandle.Position;
        if (!fileHandle.TrySeek(0, SeekWhence.Set))
        {
            return PalError.EINVAL;
        }

        ulong totalRead = 0;
        while (totalRead < mapping.Capacity)
        {
            int chunk = (int)Math.Min(mapping.Capacity - totalRead, int.MaxValue);
            var buffer = new Span<byte>((byte*)mapping.Backing + totalRead, chunk);
            long bytesRead = fileHandle.Read(buffer);

            if (bytesRead == 0)
            {
                break;
            }

            totalRead += (ulong)bytesRead;
        }

        fileHandle.TrySeek(saved, SeekWhence.Set);

        return PalError.SUCCESS;
    }

    /// <summary>
    /// Finds the shared file mapping of a file.
    /// </summary>
    /// <param name="id">The identifier of the shared file mapping.</param>
    /// <returns>The mapping record, or null if none exists.</returns>
    private static SharedFileMapping? FindSharedFileMapping(UInt128 id)
    {
        for (int i = 0; i < s_sharedFileMappings.Count; i++)
        {
            SharedFileMapping mapping = s_sharedFileMappings[i];
            if (mapping.Id == id)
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
    /// Persists the requested amount of bytes of a shared view back to its file,
    /// through the open file the view was mapped from, which may write:
    /// <see cref="Map"/> refuses a writable view of one that may not.
    /// </summary>
    /// <param name="mapping">Mapping of the shared view to sync.</param>
    /// <param name="length">Amount of bytes to write back.</param>
    private static PalError SyncMapping(MappingState mapping, ulong length)
    {
        if (!mapping.Shared || !mapping.Writable || length == 0)
        {
            return PalError.SUCCESS;
        }

        var fileHandle = mapping.OpenFile.Handle;

        long saved = fileHandle.Position;
        if (!fileHandle.TrySeek(mapping.Offset, SeekWhence.Set))
        {
            return PalError.EINVAL;
        }

        ulong totalWritten = 0;
        while (totalWritten < length)
        {
            int chunk = (int)Math.Min(length - totalWritten, int.MaxValue);
            var buffer = new Span<byte>((byte*)mapping.Address + totalWritten, chunk);

            long bytesWritten = fileHandle.Write(buffer);

            if (bytesWritten == 0)
            {
                fileHandle.TrySeek(saved, SeekWhence.Set);
                return PalError.EIO;
            }

            totalWritten += (ulong)bytesWritten;
        }

        fileHandle.TrySeek(saved, SeekWhence.Set);
        return PalError.SUCCESS;
    }

    /// <summary>
    /// Finds the view a call names by its base address and a length. The shared
    /// views at one offset of a backing all have the same address, so the
    /// address alone does not say which one a call is about.
    /// </summary>
    /// <remarks>
    /// The length tells most of them apart. Two views of the very same range,
    /// one writable and one read-only, are left: <c>munmap</c> takes the
    /// read-only entry first and <c>msync</c> the writable one, so the entry
    /// that stays can write the range back for as long as a view of it may
    /// write. A read-only view that outlives its writable twin is therefore
    /// written back once more when it is unmapped, through the open file of
    /// the writable one, which that entry still holds.
    /// </remarks>
    /// <param name="address">The base address the call was given.</param>
    /// <param name="length">The length the call was given.</param>
    /// <param name="exact">
    /// <see langword="true"/> for <c>munmap</c>, which is given the view's own length;
    /// <see langword="false"/> for a call about a range the view only has to hold.
    /// </param>
    /// <returns>The view's record, or <see langword="null"/> when no view fits.</returns>
    private static MappingState? FindMapping(IntPtr address, ulong length, bool exact)
    {
        MappingState? found = null;
        for (int i = 0; i < s_mappings.Count; i++)
        {
            MappingState mapping = s_mappings[i];
            bool fits = exact ? mapping.Length == length : mapping.Length >= length;
            if (mapping.Address != address || !fits)
            {
                continue;
            }

            // munmap wants the read-only entry, msync the writable one.
            if (mapping.Writable != exact)
            {
                return mapping;
            }

            found ??= mapping;
        }

        return found;
    }

    /// <summary>
    /// Releases the backing memory for a mapping view, and a shared view's hold on its open file.
    /// </summary>
    private static void ReleaseMapping(MappingState mapping)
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

        // Release the file reference held by the view.
        mapping.OpenFile.Release();
    }
}
