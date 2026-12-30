// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;

namespace Cosmos.Kernel.Tests.TypeCasting;

/// <summary>An exception of the kernel's own, with a field to tell one from another.</summary>
internal sealed class CodedException : Exception
{
    public int Code { get; }

    public CodedException(int code)
        : base("Coded")
    {
        Code = code;
    }
}
