// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

// Mirror of the enums of System.IO.Compression's internal ZLibNative, which
// the signatures of its Interop.ZLib P/Invokes name. The patcher matches a
// plug's parameters against its target's by Cecil FullName
// ("System.IO.Compression.ZLibNative/ErrorCode"), so these types keep the
// namespace and nesting of the originals, and their values, which travel
// unchanged between the BCL and InteropZLibPlug. The struct is in
// ZLibNative.ZStream.cs, as upstream splits it. Source of truth:
// dotnet/runtime src/libraries/Common/src/System/IO/Compression/
// ZLibNative.cs and ZLibNative.CompressionLevel.cs.
namespace System.IO.Compression
{
    internal static partial class ZLibNative
    {
        internal enum FlushCode
        {
            NoFlush = 0,
            SyncFlush = 2,
            Finish = 4,
            Block = 5,
        }

        internal enum ErrorCode
        {
            Ok = 0,
            StreamEnd = 1,
            StreamError = -2,
            DataError = -3,
            MemError = -4,
            BufError = -5,
            VersionError = -6,
        }

        internal enum CompressionLevel
        {
            NoCompression = 0,
            BestSpeed = 1,
            DefaultCompression = -1,
            BestCompression = 9,
        }

        internal enum CompressionStrategy
        {
            DefaultStrategy = 0,
            Filtered = 1,
            HuffmanOnly = 2,
            RunLengthEncoding = 3,
            Fixed = 4,
        }

        internal enum CompressionMethod
        {
            Deflated = 8,
        }
    }
}
