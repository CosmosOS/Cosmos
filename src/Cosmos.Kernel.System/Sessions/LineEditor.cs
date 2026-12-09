// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Text;
using Cosmos.Kernel.System.Input;

namespace Cosmos.Kernel.System.Sessions;

/// <summary>
/// Reads one line from a session with the console's line editing: typing
/// inserts at the cursor, Backspace and Delete remove around it, the arrows
/// and Home and End move it. What is typed is echoed to the session, so a
/// remote terminal sees it the way the screen does.
/// </summary>
internal static class LineEditor
{
    /// <summary>Reads a line, echoing it, and ends it with a new line once Enter is pressed.</summary>
    /// <param name="session">The session to read from and echo to.</param>
    /// <returns>The line without its terminator, or null when the session closed first.</returns>
    public static string? ReadLine(ConsoleSession session)
    {
        StringBuilder line = new();

        // Position of the cursor within the line.
        int cursor = 0;
        int historyIndex = session.CommandHistory.Count;
        string unsentDraft = string.Empty;

        while (true)
        {
            KeyEvent? key = session.WaitForKey();
            if (key is null)
            {
                return null;
            }

            switch (key.Key)
            {
                case Key.PageUp:
                    if (!session.IsRemote)
                    {
                        session.ScrollPageUp();
                    }
                    break;

                case Key.PageDown:
                    if (!session.IsRemote)
                    {
                        session.ScrollPageDown();
                    }
                    break;

                case Key.Enter:
                    session.ShowLatestOutput();
                    session.Write('\n');
                    session.Flush();
                    string completed = line.ToString();
                    session.RecordCommandLine(completed);
                    return completed;

                case Key.Backspace:
                    if (cursor > 0)
                    {
                        session.ShowLatestOutput();
                        line.Remove(cursor - 1, 1);
                        cursor--;
                        session.MoveCursorLeft();
                        RedrawTail(session, line, cursor);
                        session.Flush();
                    }
                    break;

                case Key.Delete:
                    if (cursor < line.Length)
                    {
                        session.ShowLatestOutput();
                        line.Remove(cursor, 1);
                        RedrawTail(session, line, cursor);
                        session.Flush();
                    }
                    break;

                case Key.UpArrow:
                    if (session.IsCommandHistoryEnabled && historyIndex > 0)
                    {
                        if (historyIndex == session.CommandHistory.Count)
                        {
                            unsentDraft = line.ToString();
                        }
                        historyIndex--;
                        ReplaceLine(session, line, ref cursor, session.CommandHistory[historyIndex]);
                        session.Flush();
                    }
                    break;

                case Key.DownArrow:
                    if (session.IsCommandHistoryEnabled && historyIndex < session.CommandHistory.Count)
                    {
                        historyIndex++;
                        string next = historyIndex == session.CommandHistory.Count
                            ? unsentDraft : session.CommandHistory[historyIndex];
                        ReplaceLine(session, line, ref cursor, next);
                        session.Flush();
                    }
                    break;

                case Key.LeftArrow:
                    if (cursor > 0)
                    {
                        session.ShowLatestOutput();
                        cursor--;
                        session.MoveCursorLeft();
                        session.Flush();
                    }
                    break;

                case Key.RightArrow:
                    if (cursor < line.Length)
                    {
                        session.ShowLatestOutput();
                        cursor++;
                        session.MoveCursorRight();
                        session.Flush();
                    }
                    break;

                case Key.Home:
                    if (cursor > 0)
                    {
                        session.ShowLatestOutput();
                    }
                    while (cursor > 0)
                    {
                        cursor--;
                        session.MoveCursorLeft();
                    }

                    session.Flush();
                    break;

                case Key.End:
                    if (cursor < line.Length)
                    {
                        session.ShowLatestOutput();
                    }
                    while (cursor < line.Length)
                    {
                        cursor++;
                        session.MoveCursorRight();
                    }

                    session.Flush();
                    break;

                default:
                    if (key.KeyChar != '\0')
                    {
                        session.ShowLatestOutput();
                        Insert(session, line, ref cursor, key.KeyChar);
                        session.Flush();
                    }
                    break;
            }
        }
    }

    /// <summary>
    /// Replaces a recalled command and places the caret at its end. The
    /// writer already handles clearing cells and remote-terminal updates.
    /// </summary>
    private static void ReplaceLine(ConsoleSession session, StringBuilder line, ref int cursor, string replacement)
    {
        session.ShowLatestOutput();
        int oldLength = line.Length;
        int originColumn = session.CursorLeft - cursor;
        int originRow = session.CursorTop;
        // Move to the first editable column. Keep the normal unwrapped case
        // allocation-free except for the actual replacement string.
        while (originColumn < 0 && originRow > 0)
        {
            originColumn += session.Cols;
            originRow--;
        }
        if (originColumn < 0)
        {
            originColumn = 0;
        }
        session.SetCursorPosition(originColumn, originRow);
        line.Clear();
        line.Append(replacement);
        int drawLength = oldLength > line.Length ? oldLength : line.Length;
        for (int i = 0; i < drawLength; i++)
        {
            session.Write(i < line.Length ? line[i] : ' ');
        }
        cursor = line.Length;
        int cursorColumn = originColumn + cursor;
        int cursorRow = originRow + cursorColumn / session.Cols;
        if (cursorRow < session.Rows)
        {
            session.SetCursorPosition(cursorColumn % session.Cols, cursorRow);
        }
        // When an exceptionally long command scrolls, the current cursor is
        // already at the end; the shell remains editable normally.
    }

    /// <summary>Inserts a character at the cursor and moves the cursor past it.</summary>
    private static void Insert(ConsoleSession session, StringBuilder line, ref int cursor, char value)
    {
        if (cursor == line.Length)
        {
            line.Append(value);
            cursor++;
            session.Write(value);
            return;
        }

        line.Insert(cursor, value);
        cursor++;

        // Where the cursor goes once the rest of the line is redrawn.
        int left = session.CursorLeft + 1;
        int top = session.CursorTop;

        for (int i = cursor - 1; i < line.Length; i++)
        {
            session.Write(line[i]);
        }

        session.SetCursorPosition(left, top);
    }

    /// <summary>
    /// Redraws the line from the cursor on after a character was removed:
    /// the rest of the line moves one column left, and the column it leaves
    /// is blanked. The cursor stays where it was.
    /// </summary>
    private static void RedrawTail(ConsoleSession session, StringBuilder line, int cursor)
    {
        int left = session.CursorLeft;
        int top = session.CursorTop;

        for (int i = cursor; i < line.Length; i++)
        {
            session.Write(line[i]);
        }

        session.Write(' ');
        session.SetCursorPosition(left, top);
    }
}
