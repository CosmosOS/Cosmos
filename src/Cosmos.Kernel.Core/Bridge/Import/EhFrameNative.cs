// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.InteropServices;

namespace Cosmos.Kernel.Core.Bridge;

/// <summary>
/// Exposes linker-defined unwind section bounds through the architecture runtime stubs.
/// </summary>
internal static unsafe partial class EhFrameNative
{
    [LibraryImport("*", EntryPoint = "get_eh_frame_start")]
    [SuppressGCTransition]
    public static partial byte* GetStart();

    [LibraryImport("*", EntryPoint = "get_eh_frame_end")]
    [SuppressGCTransition]
    public static partial byte* GetEnd();

    [LibraryImport("*", EntryPoint = "get_eh_frame_header")]
    [SuppressGCTransition]
    public static partial byte* GetHeader(byte** end);
}
