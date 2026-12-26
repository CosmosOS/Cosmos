// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.Sessions;

/// <summary>Bounded, session-local shell history, with a draft for each new prompt.</summary>
internal sealed class CommandHistory
{
    internal const int Capacity = 128;
    private readonly List<string> _entries = new();
    private int _index;
    private string _draft = string.Empty;

    internal void Begin()
    {
        _index = _entries.Count;
        _draft = string.Empty;
    }

    internal string? Previous(string line)
    {
        if (_index == 0)
        {
            return null;
        }

        if (_index == _entries.Count)
        {
            _draft = line;
        }

        return _entries[--_index];
    }

    internal string? Next()
    {
        if (_index == _entries.Count)
        {
            return null;
        }

        _index++;
        return _index == _entries.Count ? _draft : _entries[_index];
    }

    internal void Record(string line)
    {
        if (string.IsNullOrWhiteSpace(line) ||
            (_entries.Count != 0 && _entries[^1] == line))
        {
            return;
        }

        if (_entries.Count == Capacity)
        {
            _entries.RemoveAt(0);
        }

        _entries.Add(line);
    }
}
