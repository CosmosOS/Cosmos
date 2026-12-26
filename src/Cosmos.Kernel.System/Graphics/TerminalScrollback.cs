// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.Graphics;

/// <summary>
/// Stores whole rows in a bounded ring, retaining their cell colours. The viewport
/// is independent from the live cursor and grid. The console lock protects this
/// object; no allocations occur during paging or scrolling.
/// </summary>
internal sealed class TerminalScrollback<T> where T : struct
{
    private const int MaxRows = 512;
    private const int MaxCells = 65536;
    private T[] _storage = Array.Empty<T>();
    private int _cols;
    private int _capacity;
    private int _count;
    private int _next;

    internal int Offset { get; private set; }

    internal void Reset(int cols)
    {
        _cols = cols;
        _capacity = Math.Min(MaxRows, MaxCells / cols);
        if (_storage.Length != _capacity * cols)
        {
            _storage = new T[_capacity * cols];
        }

        _count = 0;
        _next = 0;
        Offset = 0;
    }

    /// <summary>Saves the departing top row. True if the historical viewport must repaint.</summary>
    internal bool RememberTopRow(T[] live)
    {
        if (_capacity == 0)
        {
            return false;
        }

        Array.Copy(live, 0, _storage, _next * _cols, _cols);
        _next = (_next + 1) % _capacity;
        _count = Math.Min(_count + 1, _capacity);

        if (Offset == 0)
        {
            return false;
        }

        int old = Offset;
        Offset = Math.Min(Offset + 1, _count);
        return old == Offset;
    }

    internal bool Page(int direction, int rows)
    {
        int target = Math.Clamp(Offset + direction * Math.Max(1, rows - 1), 0, _count);
        if (target == Offset)
        {
            return false;
        }

        Offset = target;
        return true;
    }

    internal bool ShowLatest()
    {
        if (Offset == 0)
        {
            return false;
        }

        Offset = 0;
        return true;
    }

    internal T DisplayCell(T[] live, int row, int col)
    {
        int logicalRow = _count - Offset + row;
        if (logicalRow >= _count)
        {
            return live[(logicalRow - _count) * _cols + col];
        }

        int oldest = (_next - _count + _capacity) % _capacity;
        int slot = (oldest + logicalRow) % _capacity;
        return _storage[slot * _cols + col];
    }
}
