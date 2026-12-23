// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

// Mirror of the Interop.BOOL enum that the BCL's Interop.Brotli functions
// return. See Interop.Sys.cs for how the global-namespace mirrors work. Source
// of truth: dotnet/runtime src/libraries/Common/src/Interop/Windows/
// Interop.BOOL.cs.
internal static partial class Interop
{
    /// <summary>A C BOOL: an int that is 0 for false.</summary>
    internal enum BOOL
    {
        FALSE = 0,
        TRUE = 1,
    }
}
