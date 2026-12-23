// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.Compression;

/// <summary>
/// What <see cref="ZLibInflater.Inflate"/> reports. The values are zlib's
/// return codes, so the System.IO.Compression plug hands them to .NET
/// unchanged.
/// </summary>
internal enum InflateStatus
{
    /// <summary>Progress was made: input was consumed or output written.</summary>
    Ok = 0,

    /// <summary>The stream ended and its trailer, if any, checked out.</summary>
    StreamEnd = 1,

    /// <summary>The zlib header asks for a preset dictionary, which .NET
    /// never supplies.</summary>
    NeedDictionary = 2,

    /// <summary>The caller broke the contract: it dropped input it was told
    /// had not been consumed.</summary>
    StreamError = -2,

    /// <summary>The data is not valid DEFLATE, zlib or gzip, or a check value
    /// does not match.</summary>
    DataError = -3,

    /// <summary>Memory ran out while decoding.</summary>
    MemoryError = -4,

    /// <summary>No progress was possible: no input left, or no room for
    /// output.</summary>
    BufferError = -5,
}
