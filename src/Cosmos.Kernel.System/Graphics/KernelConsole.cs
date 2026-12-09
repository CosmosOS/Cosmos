// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.System.Graphics.Fonts;

namespace Cosmos.Kernel.System.Graphics;

/// <summary>
/// Cell-based graphics console for kernel output.
/// Uses a character grid (cells) similar to Aura OS for efficient terminal rendering.
/// Can be instantiated on any canvas (hardware or virtual).
/// </summary>
public class KernelConsole
{
    private Cosmos.Kernel.Core.Scheduler.SpinLock _lock;

    // Cursor position in character coordinates (column, row)
    private int _cursorX;
    private int _cursorY;

    // Character dimensions from font
    private int _charWidth;
    private int _charHeight;

    // The live grid. These cells always represent the newest output, even while
    // the user is paging through older lines.
    private Cell[] _cells;

    // The most recent lines that have scrolled off the live grid. Preallocate
    // one bounded ring per console so scrolling never allocates while the
    // console spinlock is held and interrupts are disabled.
    private const int ScrollbackCapacity = 512;
    private Cell[] _scrollback = Array.Empty<Cell>();
    private int _scrollbackCount;
    private int _scrollbackNext;

    // Zero displays live output; positive values move the viewport backwards
    // by that many lines. Writes keep updating _cells while history is shown.
    private int _scrollbackOffset;

    // Current colors
    private uint _foregroundColor = (uint)Color.White.ToArgb();
    private uint _backgroundColor = (uint)Color.Black.ToArgb();

    private bool _cursorVisible = true;
    private bool _cursorDrawn = false;

    // Whether this console paints the canvas. A hidden console keeps its
    // cells and cursor current and draws nothing, so several consoles can
    // share one canvas with only the one on screen touching it.
    private bool _visible = true;

    // Console color palette (standard 16 colors)
    private static readonly uint[] s_palette =
    [
        0xFF000000, // Black
        0xFF000080, // DarkBlue
        0xFF008000, // DarkGreen
        0xFF008080, // DarkCyan
        0xFF800000, // DarkRed
        0xFF800080, // DarkMagenta
        0xFF808000, // DarkYellow
        0xFFC0C0C0, // Gray
        0xFF808080, // DarkGray
        0xFF0000FF, // Blue
        0xFF00FF00, // Green
        0xFF00FFFF, // Cyan
        0xFFFF0000, // Red
        0xFFFF00FF, // Magenta
        0xFFFFFF00, // Yellow
        0xFFFFFFFF  // White
    ];

    private Font _font;

    /// <summary>
    /// Gets the default (global) console instance, or <see langword="null"/>
    /// until <see cref="Initialize"/> has returned true. Test
    /// <see cref="IsInitialized"/> rather than this, which tells the compiler
    /// the same thing.
    /// </summary>
    public static KernelConsole? Default { get; private set; }

    /// <summary>
    /// Gets whether the default console has been initialized. When true,
    /// <see cref="Default"/> is non-null.
    /// </summary>
    [MemberNotNullWhen(true, nameof(Default))]
    public static bool IsInitialized => Default is not null;

    /// <summary>
    /// Gets the canvas this console renders to.
    /// </summary>
    public Canvas Canvas { get; }

    /// <summary>
    /// Gets the number of columns in the terminal.
    /// </summary>
    public int Cols { get; private set; }

    /// <summary>
    /// Gets the number of rows in the terminal.
    /// </summary>
    public int Rows { get; private set; }

    /// <summary>
    /// Gets or sets the font used in this console. Setting it resizes the
    /// terminal grid to the new cell size, clearing the screen and homing the
    /// cursor. Thread-safe.
    /// </summary>
    /// <exception cref="ArgumentException">The font yields no usable character
    /// cell, or a cell larger than the canvas.</exception>
    public Font Font
    {
        get => _font;
        set
        {
            // Under the lock, like every other mutator: this replaces the cell
            // buffer and both grid dimensions at once, and a concurrent write
            // indexes _cells with a position computed against the old grid.
            using (InternalCpu.DisableInterruptsScope())
            {
                _lock.Acquire();
                try
                {
                    ApplyFontMetrics(value);

                    _cursorX = 0;
                    _cursorY = 0;
                    _cursorDrawn = false;

                    Cols = Canvas.Width / _charWidth;
                    Rows = Canvas.Height / _charHeight;
                    _cells = new Cell[Cols * Rows];
                    ResetScrollback();

                    ClearCells();

                    if (_visible)
                    {
                        Canvas.Clear((int)_backgroundColor);
                        Canvas.Display();
                    }

                    _font = value;
                }
                finally
                {
                    _lock.Release();
                }
            }
        }
    }

    /// <summary>
    /// Gets or sets the cursor X position (column). Thread-safe; a column
    /// outside the terminal is ignored.
    /// </summary>
    internal int CursorX
    {
        get => _cursorX;
        set
        {
            using (InternalCpu.DisableInterruptsScope())
            {
                _lock.Acquire();
                try
                {
                    if (value >= 0 && value < Cols)
                    {
                        SetCursorLocked(value, _cursorY);
                    }
                }
                finally
                {
                    _lock.Release();
                }
            }
        }
    }

    /// <summary>
    /// Gets or sets the cursor Y position (row). Thread-safe; a row outside
    /// the terminal is ignored.
    /// </summary>
    internal int CursorY
    {
        get => _cursorY;
        set
        {
            using (InternalCpu.DisableInterruptsScope())
            {
                _lock.Acquire();
                try
                {
                    if (value >= 0 && value < Rows)
                    {
                        SetCursorLocked(_cursorX, value);
                    }
                }
                finally
                {
                    _lock.Release();
                }
            }
        }
    }

    /// <summary>
    /// Gets or sets whether the cursor is visible. Thread-safe.
    /// </summary>
    internal bool CursorVisible
    {
        get => _cursorVisible;
        set
        {
            using (InternalCpu.DisableInterruptsScope())
            {
                _lock.Acquire();
                try
                {
                    if (_cursorVisible != value)
                    {
                        if (_cursorVisible)
                        {
                            EraseCursor();
                        }

                        _cursorVisible = value;
                        if (_cursorVisible)
                        {
                            DrawCursor();
                        }
                    }
                }
                finally
                {
                    _lock.Release();
                }
            }
        }
    }

    /// <summary>
    /// Gets or sets whether this console paints its canvas. Showing a console
    /// repaints the whole canvas from its cells; hiding it leaves the canvas
    /// to whichever console is shown next, while writes keep updating the
    /// cells. The caller flushes the canvas. Thread-safe.
    /// </summary>
    internal bool IsVisible
    {
        get => _visible;
        set
        {
            using (InternalCpu.DisableInterruptsScope())
            {
                _lock.Acquire();
                try
                {
                    if (_visible == value)
                    {
                        return;
                    }

                    _visible = value;

                    // Whatever caret was painted now belongs to the canvas,
                    // which the next console shown paints over.
                    _cursorDrawn = false;

                    if (_visible)
                    {
                        RedrawInternal();
                    }
                }
                finally
                {
                    _lock.Release();
                }
            }
        }
    }

    /// <summary>
    /// Creates a new KernelConsole on the given canvas.
    /// </summary>
    /// <param name="canvas">The canvas to render to.</param>
    /// <param name="font">The font to use (defaults to PCScreenFont.DefaultFont).</param>
    internal KernelConsole(Canvas canvas, Font? font = null)
    {
        Canvas = canvas;
        _font = font ?? PCScreenFont.DefaultFont;
        ApplyFontMetrics(_font);

        Cols = canvas.Width / _charWidth;
        Rows = canvas.Height / _charHeight;
        _cells = new Cell[Cols * Rows];

        ClearCells();
        ResetScrollback();
    }

    /// <summary>
    /// Creates a hidden console with a grid of its own size on the given
    /// canvas: the screen of a console session, which keeps its cells while
    /// another session is on screen and paints them once
    /// <see cref="IsVisible"/> is set. A grid wider or taller than the canvas
    /// is kept whole and drawn clipped.
    /// </summary>
    /// <param name="canvas">The canvas to render to while visible.</param>
    /// <param name="font">The font to use.</param>
    /// <param name="cols">Number of columns.</param>
    /// <param name="rows">Number of rows.</param>
    internal KernelConsole(Canvas canvas, Font font, int cols, int rows)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(cols, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);

        Canvas = canvas;
        _font = font;
        ApplyFontMetrics(_font);

        Cols = cols;
        Rows = rows;
        _cells = new Cell[Cols * Rows];
        _visible = false;

        ClearCells();
        ResetScrollback();
    }

    /// <summary>
    /// Initializes the default (global) console on the primary display.
    /// Idempotent: a second call leaves the existing console in place, so a
    /// kernel that overrides <see cref="Kernel.OnBoot"/> may call this whether
    /// or not it also called <c>base.OnBoot()</c>.
    /// </summary>
    /// <returns>True when <see cref="Default"/> is available, false when
    /// graphics are compiled out, no display is published, or the display
    /// has no mode.</returns>
    [MemberNotNullWhen(true, nameof(Default))]
    public static bool Initialize()
    {
        if (!Core.CosmosFeatures.GraphicsEnabled)
        {
            return false;
        }

        if (Default is not null)
        {
            return true;
        }

        // No display, no console: the kernel has no framebuffer from the
        // bootloader and no display driver bound a device.
        if (DisplayManager.Primary is null)
        {
            return false;
        }

        Canvas canvas = Canvas.GetFullScreen();

        // A display without a mode gives a zero-sized canvas, which no font
        // cell fits.
        if (canvas.Width == 0 || canvas.Height == 0)
        {
            return false;
        }

        Default = new KernelConsole(canvas);

        canvas.Clear(Color.Blue);
        canvas.Clear((int)Default._backgroundColor);
        canvas.Display();

        return true;
    }

    /// <summary>
    /// Throws when <see cref="Initialize"/> has not run yet, guaranteeing
    /// <see cref="Default"/> is non-null to callers that return normally.
    /// </summary>
    /// <exception cref="InvalidOperationException">The kernel console is not initialized.</exception>
    [MemberNotNull(nameof(Default))]
    internal static void ThrowIfKernelConsoleNotInitialized()
    {
        if (Default is null)
        {
            throw new InvalidOperationException($"{nameof(KernelConsole)} is not initialized");
        }
    }

    /// <summary>
    /// Derives the character cell size from a font. Bitmap fonts have a fixed
    /// cell; TrueType fonts report Width/Height as zero, so the cell is taken
    /// from the line metrics and the widest ASCII glyph at the font's SizePx.
    /// </summary>
    /// <param name="font">The font to measure.</param>
    /// <exception cref="ArgumentException">Thrown when no usable cell size can
    /// be derived, or when a cell does not fit the canvas. Either would leave
    /// a terminal with no cells at all, which the first write would index
    /// past.</exception>
    private void ApplyFontMetrics(Font font)
    {
        _charWidth = font.GetMaxAdvance();
        _charHeight = font.GetLineHeight();

        if (_charWidth <= 0 || _charHeight <= 0)
        {
            throw new ArgumentException($"Font provides no usable character cell ({_charWidth}x{_charHeight}).", nameof(font));
        }

        if (_charWidth > Canvas.Width || _charHeight > Canvas.Height)
        {
            throw new ArgumentException($"Font cell {_charWidth}x{_charHeight} does not fit the {Canvas.Width}x{Canvas.Height} canvas.", nameof(font));
        }
    }

    /// <summary>
    /// Resizes the grid, keeping the cells that fit. When the grid loses rows
    /// the top ones go, so the cursor's line stays on screen, as a terminal
    /// window does when it shrinks. Thread-safe.
    /// </summary>
    /// <param name="cols">New number of columns.</param>
    /// <param name="rows">New number of rows.</param>
    internal void Resize(int cols, int rows)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(cols, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);

        using (InternalCpu.DisableInterruptsScope())
        {
            _lock.Acquire();
            try
            {
                if (cols == Cols && rows == Rows)
                {
                    return;
                }

                Cell[] cells = new Cell[cols * rows];
                for (int i = 0; i < cells.Length; i++)
                {
                    cells[i] = Cell.Empty(_foregroundColor, _backgroundColor);
                }

                int dropped = Math.Max(0, _cursorY + 1 - rows);
                int keptRows = Math.Min(rows, Rows - dropped);
                int keptCols = Math.Min(cols, Cols);
                for (int row = 0; row < keptRows; row++)
                {
                    for (int col = 0; col < keptCols; col++)
                    {
                        cells[row * cols + col] = _cells[GetIndex(row + dropped, col)];
                    }
                }

                _cells = cells;
                Cols = cols;
                Rows = rows;
                // An old history row has the old width. Discard history on a
                // resize rather than rendering it at the wrong cell stride.
                ResetScrollback();
                _cursorX = Math.Min(_cursorX, cols - 1);
                _cursorY -= dropped;
                _cursorDrawn = false;

                RedrawInternal();
            }
            finally
            {
                _lock.Release();
            }
        }
    }

    /// <summary>
    /// Sets the foreground color from ConsoleColor enum.
    /// </summary>
    internal void SetForegroundColor(ConsoleColor color)
    {
        _foregroundColor = s_palette[(int)color];
    }

    /// <summary>
    /// Sets the background color from ConsoleColor enum.
    /// </summary>
    internal void SetBackgroundColor(ConsoleColor color)
    {
        _backgroundColor = s_palette[(int)color];
    }

    /// <summary>
    /// Converts ConsoleColor to uint color.
    /// </summary>
    internal static uint ConsoleColorToUint(ConsoleColor color)
    {
        return s_palette[(int)color];
    }

    /// <summary>
    /// Gets the cell index for a given row and column.
    /// </summary>
    private int GetIndex(int row, int col)
    {
        return row * Cols + col;
    }

    /// <summary>
    /// Clears all cells to empty with current colors.
    /// </summary>
    private void ClearCells()
    {
        for (int i = 0; i < _cells.Length; i++)
        {
            _cells[i] = Cell.Empty(_foregroundColor, _backgroundColor);
        }
    }

    /// <summary>
    /// Clears the history and returns to live output. Called with the console
    /// lock held when a screen is cleared, resized or its font is changed.
    /// </summary>
    private void ResetScrollback()
    {
        // A screen clear only resets indexes; a font/size change rebuilds
        // storage for the new column stride. Neither scroll nor clear allocates.
        if (_scrollback.Length != ScrollbackCapacity * Cols)
        {
            _scrollback = new Cell[ScrollbackCapacity * Cols];
        }
        _scrollbackCount = 0;
        _scrollbackNext = 0;
        _scrollbackOffset = 0;
    }

    /// <summary>
    /// Saves the top live line before it is shifted off the grid. The caller
    /// holds the console lock; the stored cells retain their original colours.
    /// </summary>
    private void RememberTopLine()
    {
        Array.Copy(_cells, 0, _scrollback, _scrollbackNext * Cols, Cols);
        _scrollbackNext = (_scrollbackNext + 1) % ScrollbackCapacity;
        if (_scrollbackCount < ScrollbackCapacity)
        {
            _scrollbackCount++;
        }
    }

    /// <summary>
    /// Returns the cell visible at the requested screen coordinate. The
    /// history ring is ordered oldest to newest relative to _scrollbackNext.
    /// </summary>
    private Cell DisplayCell(int row, int col)
    {
        int logicalRow = _scrollbackCount - _scrollbackOffset + row;
        if (logicalRow >= _scrollbackCount)
        {
            return _cells[GetIndex(logicalRow - _scrollbackCount, col)];
        }

        int oldestSlot = (_scrollbackNext - _scrollbackCount + ScrollbackCapacity) % ScrollbackCapacity;
        int storedSlot = (oldestSlot + logicalRow) % ScrollbackCapacity;
        return _scrollback[storedSlot * Cols + col];
    }

    /// <summary>
    /// Scrolls the visible local console by one screenful. Positive is up,
    /// negative is down; the live cursor and output are never moved.
    /// </summary>
    internal void ScrollPage(int direction)
    {
        using (InternalCpu.DisableInterruptsScope())
        {
            _lock.Acquire();
            try
            {
                int page = Math.Max(1, Rows - 1);
                int requested = _scrollbackOffset + direction * page;
                int target = Math.Clamp(requested, 0, _scrollbackCount);
                if (target != _scrollbackOffset)
                {
                    EraseCursor();
                    _scrollbackOffset = target;
                    RedrawInternal();
                }
            }
            finally
            {
                _lock.Release();
            }
        }
    }

    /// <summary>Shows the newest output without altering the user's pending input.</summary>
    internal void ShowLatestOutput()
    {
        using (InternalCpu.DisableInterruptsScope())
        {
            _lock.Acquire();
            try
            {
                if (_scrollbackOffset != 0)
                {
                    _scrollbackOffset = 0;
                    RedrawInternal();
                }
            }
            finally
            {
                _lock.Release();
            }
        }
    }

    /// <summary>
    /// Sets the cursor position.
    /// Thread-safe.
    /// </summary>
    internal void SetCursorPosition(int x, int y)
    {
        using (InternalCpu.DisableInterruptsScope())
        {
            _lock.Acquire();
            try
            {
                if (x >= 0 && x < Cols && y >= 0 && y < Rows)
                {
                    SetCursorLocked(x, y);
                }
            }
            finally
            {
                _lock.Release();
            }
        }
    }

    /// <summary>
    /// Moves the cursor and repaints it at the new cell. The caller holds
    /// <see cref="_lock"/> with interrupts disabled, and has already checked
    /// that the position is inside the terminal.
    /// </summary>
    private void SetCursorLocked(int x, int y)
    {
        EraseCursor();
        _cursorX = x;
        _cursorY = y;
        DrawCursor();
    }

    /// <summary>
    /// Moves the cursor by a relative offset, reading and writing the position
    /// in a single locked section. An offset that would leave the terminal is
    /// ignored.
    /// </summary>
    private void MoveCursorBy(int dx, int dy)
    {
        using (InternalCpu.DisableInterruptsScope())
        {
            _lock.Acquire();
            try
            {
                int x = _cursorX + dx;
                int y = _cursorY + dy;
                if (x >= 0 && x < Cols && y >= 0 && y < Rows)
                {
                    SetCursorLocked(x, y);
                }
            }
            finally
            {
                _lock.Release();
            }
        }
    }

    /// <summary>
    /// Draws the cursor at the current position.
    /// </summary>
    private void DrawCursor()
    {
        if (!_visible || !_cursorVisible || _cursorDrawn || _scrollbackOffset != 0 || !FitsCanvas(_cursorX, _cursorY))
        {
            return;
        }

        // Draw cursor as an underline bar at the bottom of the character cell
        int pixelX = _cursorX * _charWidth;
        int pixelY = _cursorY * _charHeight + _charHeight - 2;

        Canvas.DrawFilledRectangle(Color.FromArgb((int)_foregroundColor), pixelX, pixelY, _charWidth, 2);
        _cursorDrawn = true;
    }

    /// <summary>
    /// Erases the cursor at the current position.
    /// </summary>
    private void EraseCursor()
    {
        if (!_cursorDrawn)
        {
            return;
        }

        // Erase cursor by redrawing background
        int pixelX = _cursorX * _charWidth;
        int pixelY = _cursorY * _charHeight + _charHeight - 2;

        // Get the background color of the current cell
        uint bgColor = _backgroundColor;
        if (_cursorY < Rows && _cursorX < Cols)
        {
            int index = GetIndex(_cursorY, _cursorX);
            bgColor = _cells[index].BackgroundColor;
        }

        Canvas.DrawFilledRectangle(Color.FromArgb((int)bgColor), pixelX, pixelY, _charWidth, 2);
        _cursorDrawn = false;
    }

    /// <summary>
    /// Draws a character at a specific cell position.
    /// </summary>
    private void DrawCharAt(int col, int row, bool fromViewport = false)
    {
        // Incremental writes must not overwrite the page of history the
        // user is reading. Full redraws explicitly render viewport cells.
        if (!_visible || (_scrollbackOffset != 0 && !fromViewport) || !FitsCanvas(col, row))
        {
            return;
        }

        Cell cell = fromViewport ? DisplayCell(row, col) : _cells[GetIndex(row, col)];
        int pixelX = col * _charWidth;
        int pixelY = row * _charHeight;

        Canvas.DrawFilledRectangle(Color.FromArgb((int)cell.BackgroundColor), pixelX, pixelY, _charWidth, _charHeight);

        if (cell.Char != '\0' && cell.Char != '\n')
        {
            Canvas.DrawChar(cell.Char, Font, Color.FromArgb((int)cell.ForegroundColor), pixelX, pixelY);
        }
    }

    /// <summary>
    /// Whether a cell lies wholly on the canvas. Always true for a console
    /// sized from its canvas; a session screen sized by a remote terminal can
    /// be larger, and its cells past the edge are not drawn.
    /// </summary>
    private bool FitsCanvas(int col, int row)
    {
        return (col + 1) * _charWidth <= Canvas.Width && (row + 1) * _charHeight <= Canvas.Height;
    }

    /// <summary>
    /// Internal redraw (must be called with lock held).
    /// </summary>
    private void RedrawInternal()
    {
        if (!_visible)
        {
            return;
        }

        EraseCursor();

        Canvas.Clear((int)_backgroundColor);

        // Draw all cells. DrawCharAt repaints the cell background from the
        // cell, not from the console's current one: a full repaint that used
        // _backgroundColor for every cell erased the per-cell colours that the
        // incremental painter had put there.
        for (int row = 0; row < Rows; row++)
        {
            for (int col = 0; col < Cols; col++)
            {
                DrawCharAt(col, row, fromViewport: true);
            }
        }

        DrawCursor();
    }

    /// <summary>
    /// Writes a character at the current cursor position.
    /// Thread-safe: uses spinlock with interrupt protection.
    /// </summary>
    internal void Write(char c)
    {
        using (InternalCpu.DisableInterruptsScope())
        {
            _lock.Acquire();
            try
            {
                EraseCursor();
                WriteInternal(c);
                DrawCursor();
            }
            finally
            {
                _lock.Release();
            }
        }
    }

    /// <summary>
    /// Internal write implementation (must be called with lock held).
    /// </summary>
    private void WriteInternal(char c)
    {
        EraseCursor();

        switch (c)
        {
            case '\n':
                DoLineFeed();
                break;
            case '\r':
                DoCarriageReturn();
                break;
            case '\t':
                DoTabInternal();
                break;
            case '\b':
                DoBackspace();
                break;
            default:
                int index = GetIndex(_cursorY, _cursorX);
                _cells[index] = new Cell(c, _foregroundColor, _backgroundColor);

                DrawCharAt(_cursorX, _cursorY);

                _cursorX++;
                if (_cursorX >= Cols)
                {
                    DoLineFeed();
                }
                break;
        }

        DrawCursor();
    }

    /// <summary>
    /// Internal tab (called with lock held, avoids recursive Write).
    /// </summary>
    private void DoTabInternal()
    {
        int spaces = 4 - (_cursorX % 4);
        for (int i = 0; i < spaces; i++)
        {
            WriteInternal(' ');
        }
    }

    /// <summary>
    /// Writes a string at the current cursor position.
    /// Thread-safe: uses spinlock with interrupt protection.
    /// </summary>
    internal void Write(string text)
    {
        Write(text.AsSpan());
    }

    /// <summary>
    /// Writes a span of characters at the current cursor position.
    /// Thread-safe: uses spinlock with interrupt protection.
    /// </summary>
    /// <param name="buffer">The characters to write.</param>
    internal void Write(ReadOnlySpan<char> buffer)
    {
        const int ChunkSize = 256;
        for (int i = 0; i < buffer.Length; i += ChunkSize)
        {
            int count = Math.Min(ChunkSize, buffer.Length - i);
            ReadOnlySpan<char> chunk = buffer.Slice(i, count);
            using (InternalCpu.DisableInterruptsScope())
            {
                _lock.Acquire();
                try
                {
                    EraseCursor();
                    foreach (char c in chunk)
                    {
                        WriteInternal(c);
                    }

                    DrawCursor();
                }
                finally
                {
                    _lock.Release();
                }
            }
        }
    }

    /// <summary>
    /// Writes a newline.
    /// Thread-safe.
    /// </summary>
    internal void WriteLine()
    {
        using (InternalCpu.DisableInterruptsScope())
        {
            _lock.Acquire();
            try
            {
                EraseCursor();
                DoLineFeed();
                DrawCursor();
            }
            finally
            {
                _lock.Release();
            }
        }
    }

    /// <summary>
    /// Performs a line feed (move to next line, column 0).
    /// Must be called with the lock held.
    /// </summary>
    private void DoLineFeed()
    {
        _cursorX = 0;
        _cursorY++;

        if (_cursorY >= Rows)
        {
            // Home the cursor before scrolling. Scroll repaints the screen,
            // which repaints the cursor, and an out-of-range row put it one
            // line below the canvas: clipped away, but still marked drawn, so
            // the caller's own repaint was then skipped and the caret vanished.
            _cursorY = Rows - 1;
            Scroll();
        }
    }

    /// <summary>
    /// Performs a carriage return (move to column 0).
    /// Must be called with the lock held.
    /// </summary>
    private void DoCarriageReturn()
    {
        _cursorX = 0;
    }

    /// <summary>
    /// Performs a backspace (move cursor back and clear character).
    /// Must be called with the lock held.
    /// </summary>
    private void DoBackspace()
    {
        if (_cursorX > 0)
        {
            _cursorX--;
        }
        else if (_cursorY > 0)
        {
            // Move to end of previous line
            _cursorY--;
            _cursorX = Cols - 1;
        }

        int index = GetIndex(_cursorY, _cursorX);
        _cells[index] = Cell.Empty(_foregroundColor, _backgroundColor);
        DrawCharAt(_cursorX, _cursorY);
    }

    /// <summary>
    /// Moves the cursor left by one position. Thread-safe; a no-op in the
    /// first column.
    /// </summary>
    internal void MoveCursorLeft()
    {
        MoveCursorBy(-1, 0);
    }

    /// <summary>
    /// Moves the cursor right by one position. Thread-safe; a no-op in the
    /// last column.
    /// </summary>
    internal void MoveCursorRight()
    {
        MoveCursorBy(1, 0);
    }

    /// <summary>
    /// Scrolls the terminal up by one line.
    /// Must be called with lock held.
    /// </summary>
    private void Scroll()
    {
        RememberTopLine();
        Array.Copy(_cells, Cols, _cells, 0, (Rows - 1) * Cols);
        Array.Fill(_cells, Cell.Empty(_foregroundColor, _backgroundColor), (Rows - 1) * Cols, Cols);

        if (_scrollbackOffset != 0)
        {
            // Freeze the same historical page while new output arrives. If
            // the finite ring overwrites its oldest line, refresh the view.
            int previousOffset = _scrollbackOffset;
            _scrollbackOffset = Math.Min(_scrollbackOffset + 1, _scrollbackCount);
            if (previousOffset == _scrollbackOffset)
            {
                RedrawInternal();
            }
            return;
        }

        if (!_visible)
        {
            return;
        }

        EraseCursor();

        int visibleCols = Math.Min(Cols, Canvas.Width / _charWidth);
        int visibleRows = Math.Min(Rows, Canvas.Height / _charHeight);
        if (visibleCols <= 0 || visibleRows <= 0)
        {
            return;
        }

        int width = visibleCols * _charWidth;
        int copyHeight = (visibleRows - 1) * _charHeight;

        if (copyHeight > 0)
        {
            Canvas.CopyPixels(0, _charHeight, 0, 0, width, copyHeight);
        }

        if (visibleRows == Rows)
        {
            Canvas.DrawFilledRectangle(Color.FromArgb((int)_backgroundColor), 0, copyHeight, width, _charHeight);
        }
        else
        {
            for (int col = 0; col < visibleCols; col++)
            {
                DrawCharAt(col, visibleRows - 1);
            }
        }
    }

    /// <summary>
    /// Clears the entire screen.
    /// Thread-safe.
    /// </summary>
    internal void Clear()
    {
        using (InternalCpu.DisableInterruptsScope())
        {
            _lock.Acquire();
            try
            {
                EraseCursor();
                ResetScrollback();
                ClearCells();
                if (_visible)
                {
                    Canvas.Clear((int)_backgroundColor);
                }

                _cursorX = 0;
                _cursorY = 0;
                DrawCursor();
            }
            finally
            {
                _lock.Release();
            }
        }
    }

    /// <summary>
    /// Resets colors to default (white on black).
    /// </summary>
    internal void ResetColors()
    {
        _foregroundColor = (uint)Color.White.ToArgb();
        _backgroundColor = (uint)Color.Black.ToArgb();
    }
}
