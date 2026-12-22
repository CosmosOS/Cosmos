// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Buffers;

namespace Cosmos.Kernel.HAL.Structures;

/// <summary>
/// </summary>
/// <typeparam name="T"></typeparam>
public struct RentedMemory<T> : IDisposable
{
    private T[]? _data;

    internal RentedMemory(T[] data, int index, int size)
    {
        _data = data;
        Memory = new Memory<T>(data, index, size);
    }

    internal RentedMemory(int size)
    {
        T[] data = ArrayPool<T>.Shared.Rent(size);
        _data = data;
        Memory = new Memory<T>(data, 0, size);
    }

    /// <summary>
    /// </summary>
    public Memory<T> Memory { get; internal set; }

    /// <summary>
    /// </summary>
    public void Dispose()
    {
        T[]? data = _data;
        if (data is null)
        {
            return; // Disposed or default-initialized; never return the same array twice.
        }

        _data = null;
        Memory = Memory<T>.Empty;
        ArrayPool<T>.Shared.Return(data);
    }
}
