// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Text;
using Cosmos.Kernel.System.Input;

namespace Cosmos.Kernel.System.Sessions;

/// <summary>Edits input at the live cursor, with optional shell history and local scrollback.</summary>
internal static class LineEditor
{
    /// <summary>Reads a line, echoing it, or returns null when the session closes.</summary>
    public static string? ReadLine(ConsoleSession session, CommandHistory? history = null)
    {
        StringBuilder line = new();
        int cursor = 0;
        history?.Begin();

        while (true)
        {
            KeyEvent? key = session.WaitForKey();
            if (key is null)
            {
                return null;
            }

            // Page keys only change the local viewport, not the pending input.
            if (key.Key is Key.PageUp or Key.PageDown)
            {
                if (!session.IsRemote)
                {
                    session.Screen.ScrollPage(key.Key == Key.PageUp ? 1 : -1);
                    session.Flush();
                }
                continue;
            }

            // Editing always happens at the live prompt.
            session.Screen.ShowLatestOutput();
            switch (key.Key)
            {
                case Key.Enter:
                    MoveBy(session, line.Length - cursor);
                    session.Write('\n');
                    session.Flush();
                    string completed = line.ToString();
                    history?.Record(completed);
                    return completed;

                case Key.Backspace:
                    if (cursor > 0)
                    {
                        line.Remove(--cursor, 1);
                        MoveBy(session, -1);
                        RedrawTail(session, line, cursor, 1);
                    }
                    break;

                case Key.Delete:
                    if (cursor < line.Length)
                    {
                        line.Remove(cursor, 1);
                        RedrawTail(session, line, cursor, 1);
                    }
                    break;

                case Key.UpArrow:
                    if (history?.Previous(line.ToString()) is { } previous)
                    {
                        ReplaceLine(session, line, ref cursor, previous);
                    }
                    break;

                case Key.DownArrow:
                    if (history?.Next() is { } next)
                    {
                        ReplaceLine(session, line, ref cursor, next);
                    }
                    break;

                case Key.LeftArrow:
                    if (cursor > 0)
                    {
                        cursor--;
                        MoveBy(session, -1);
                    }
                    break;

                case Key.RightArrow:
                    if (cursor < line.Length)
                    {
                        cursor++;
                        MoveBy(session, 1);
                    }
                    break;

                case Key.Home:
                    MoveBy(session, -cursor);
                    cursor = 0;
                    break;

                case Key.End:
                    MoveBy(session, line.Length - cursor);
                    cursor = line.Length;
                    break;

                default:
                    char value = key.KeyChar;
                    if (value != '\0')
                    {
                        // A shell command remains short enough to edit on a single
                        // live screen, even when it wraps at the right margin.
                        // Keep normal Console.ReadLine input free of this shell limit.
                        if (history is null || line.Length < MaxCommandLength(session))
                        {
                            // A shell tab is whitespace, not an invisible multi-cell edit.
                            if (history is not null && value == '\t')
                            {
                                value = ' ';
                            }

                            if (history is null || !char.IsControl(value))
                            {
                                line.Insert(cursor, value);
                                cursor++;
                                RedrawTail(session, line, cursor - 1, 0, advance: 1);
                            }
                        }
                    }
                    break;
            }

            session.Flush();
        }
    }

    // Leave one complete row for the prompt and one cell for the end caret.
    private static int MaxCommandLength(ConsoleSession session) =>
        Math.Max(1, Math.Min(4096, (session.Rows - 1) * session.Cols - 1));

    /// <summary>Moves across row boundaries without modifying screen cells.</summary>
    private static void MoveBy(ConsoleSession session, int amount)
    {
        if (amount == 0)
        {
            return;
        }

        int position = session.CursorTop * session.Cols + session.CursorLeft;
        position = Math.Clamp(position + amount, 0, session.Rows * session.Cols - 1);
        session.SetCursorPosition(position % session.Cols, position / session.Cols);
    }

    /// <summary>Replaces the current input, erases surplus characters and ends at the new caret.</summary>
    private static void ReplaceLine(ConsoleSession session, StringBuilder line, ref int cursor, string replacement)
    {
        // If a terminal has been resized, do not silently truncate a command.
        // Leave the current editable input in place rather than recall an oversized line.
        if (replacement.Length > MaxCommandLength(session))
        {
            return;
        }

        MoveBy(session, -cursor);
        int surplus = Math.Max(0, line.Length - replacement.Length);
        // Write the replacement and erase the old tail. Work back from the
        // resulting live cursor, so a redraw that scrolls stays correctly aligned.
        line.Clear();
        line.Append(replacement);
        RedrawTail(session, line, 0, surplus, advance: line.Length);
        cursor = line.Length;
    }

    /// <summary>Redraws from the caret and backs up from the resulting screen position.</summary>
    private static void RedrawTail(ConsoleSession session, StringBuilder line, int start, int blanks, int advance = 0)
    {
        for (int i = start; i < line.Length; i++)
        {
            session.Write(line[i]);
        }

        for (int i = 0; i < blanks; i++)
        {
            session.Write(' ');
        }

        MoveBy(session, -(line.Length - start + blanks - advance));
    }
}
