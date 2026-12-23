// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Runtime.InteropServices;

// Mirror of System.IO.Compression's ZLibNative.ZStream (see ZLibNative.cs for
// why these mirrors exist). InteropZLibPlug reads and writes its fields
// through a pointer the BCL hands over, so the field list, order and types
// must stay those of the original, which are those of PAL_ZStream in
// dotnet/runtime src/native/libs/System.IO.Compression.Native/pal_zlib.h.
// internalState is readonly upstream; here the plug stores its handle in it.
namespace System.IO.Compression
{
    internal static partial class ZLibNative
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct ZStream
        {
            internal IntPtr nextIn;
            internal IntPtr nextOut;
            internal IntPtr msg;
            internal IntPtr internalState;
            internal uint availIn;
            internal uint availOut;
        }
    }
}
