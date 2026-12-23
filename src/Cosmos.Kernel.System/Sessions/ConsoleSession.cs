// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.Text;
using Cosmos.Kernel.Core.Scheduler;
using Cosmos.Kernel.HAL.Boot;
using Cosmos.Kernel.System.Graphics;
using Cosmos.Kernel.System.Input;
using SchedSpinLock = Cosmos.Kernel.Core.Scheduler.SpinLock;

namespace Cosmos.Kernel.System.Sessions;

/// <summary>
/// One console that <see cref="Console"/> can be bound to: a screen, and the
/// keys typed at it. The local virtual consoles and the connections of a
/// remote terminal server, such as the Cosmos.Network.Telnet package's, are
/// all sessions. <see cref="SessionManager"/> numbers them, shows one of
/// them on the display, and binds every thread to one, so the same
/// <see cref="Console"/> calls read and write whichever session the calling
/// thread belongs to.
/// </summary>
/// <remarks>
/// <para>Every session keeps its screen as a <see cref="KernelConsole"/>
/// grid, on the display's canvas but hidden until the session is shown, so
/// a session can be switched to at any time, a remote one included. Output
/// runs under the session's lock, with interrupts masked, so the screen and
/// a remote terminal see one thread's changes in the order it made them,
/// whichever CPUs the threads run on.</para>
/// <para>A library adds a remote session by deriving from this class: the
/// <see cref="ConsoleSession(int, int)"/> constructor gives it a screen,
/// <see cref="EnqueueInput"/> takes the keys its terminal sends, and the
/// <c>On</c> hooks tell it every change to send there. The hooks that report
/// a change run inside it, under the session's lock with interrupts masked:
/// they record what changed and return, without allocating, blocking,
/// waiting or doing I/O. Only <see cref="OnFlush"/> and
/// <see cref="OnClosed"/> run outside the lock.</para>
/// </remarks>
public abstract class ConsoleSession
{
    /// <summary>Columns between two tab stops, as the screen expands a tab.</summary>
    private const int TabWidth = 4;

    /// <summary>
    /// Keys the input ring holds: a burst of typing the reader has not
    /// caught up with. A key queued onto a full ring is dropped, since the
    /// keyboard's interrupt handler queues onto it under the session's lock
    /// and nothing allocates under a spinlock.
    /// </summary>
    private const int InputQueueCapacity = 64;

    /// <summary>
    /// The session's lock, IRQ-safe (SMP phase 4b, CosmosOS/Cosmos#3347):
    /// around the screen, the colours and the cursor, which the thread
    /// bound to the session writes while a switch repaints, and around the
    /// input ring, which the keyboard's handler or a remote server's thread
    /// fills while the session's reader drains it. Taken before the
    /// screen's own lock, never after it.
    /// </summary>
    private SchedSpinLock _lock;

    private readonly KeyEvent?[] _input = new KeyEvent?[InputQueueCapacity];
    private int _inputHead;
    private int _inputCount;
    private int _closed;

    /// <summary>
    /// What is left of the line <see cref="ReadChar"/> started on, its new
    /// line included: handed out a character at a time until it is empty.
    /// The session's, not the reader's, so a line entered on one session is
    /// never handed to a thread reading another.
    /// </summary>
    private readonly StringBuilder _pendingLine = new();

    /// <summary>
    /// The session's number, from 1: its slot in the session table, and the
    /// function key that shows it with Alt. Zero until the session is
    /// registered.
    /// </summary>
    public int Id { get; internal set; }

    /// <summary>
    /// The name the session is listed under: <c>tty</c> and the number for a
    /// virtual console, the peer's address for a remote session.
    /// </summary>
    public abstract string Name { get; }

    /// <summary>Whether the session's keys come from a remote terminal rather than the local keyboard.</summary>
    public abstract bool IsRemote { get; }

    /// <summary>Whether the session is the one on the display, the one the local keyboard types into.</summary>
    public bool IsActive => ReferenceEquals(SessionManager.Active, this);

    /// <summary>
    /// Whether the session was closed. A closed session drops what is
    /// written to it, and its reads report the end of input.
    /// </summary>
    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <summary>Width of the session's screen, in characters.</summary>
    public int Cols => Screen.Cols;

    /// <summary>Height of the session's screen, in characters.</summary>
    public int Rows => Screen.Rows;

    /// <summary>The grid the session draws into, shown while the session is active.</summary>
    internal KernelConsole Screen { get; }

    /// <summary>The text colour a program set, or null while the colours are the defaults. One of the sixteen console colours: the nearest one when the program set a colour outside them, which <see cref="ExplicitForegroundColor"/> holds.</summary>
    protected ConsoleColor? ExplicitForeground { get; private set; }

    /// <summary>The background colour a program set, or null while the colours are the defaults. One of the sixteen console colours: the nearest one when the program set a colour outside them, which <see cref="ExplicitBackgroundColor"/> holds.</summary>
    protected ConsoleColor? ExplicitBackground { get; private set; }

    /// <summary>The exact text colour a program set, by value, or null while the colours are the defaults.</summary>
    protected Color? ExplicitForegroundColor { get; private set; }

    /// <summary>The exact background colour a program set, by value, or null while the colours are the defaults.</summary>
    protected Color? ExplicitBackgroundColor { get; private set; }

    /// <summary>What a reader blocks on: signaled for every key queued, when the session closes, and by whatever else brings input, such as a remote session's connection.</summary>
    private protected InterruptEvent InputSignal { get; } = new();

    /// <summary>The text colour as a console colour; white until set, and the nearest console colour once <see cref="ExactForegroundColor"/> was set to a colour outside the sixteen.</summary>
    /// <exception cref="ArgumentException">The value set is not one of the sixteen console colours.</exception>
    internal ConsoleColor ForegroundColor
    {
        get => ExplicitForeground ?? ConsoleColor.White;
        set
        {
            ThrowIfUndefined(value);
            using (_lock.AcquireIrqSafe())
            {
                Screen.SetForegroundColor(value);
                ExplicitForeground = value;
                ExplicitForegroundColor = Screen.ForegroundColor;
                OnColorsChanged();
            }
        }
    }

    /// <summary>The background colour as a console colour; black until set, and the nearest console colour once <see cref="ExactBackgroundColor"/> was set to a colour outside the sixteen.</summary>
    /// <exception cref="ArgumentException">The value set is not one of the sixteen console colours.</exception>
    internal ConsoleColor BackgroundColor
    {
        get => ExplicitBackground ?? ConsoleColor.Black;
        set
        {
            ThrowIfUndefined(value);
            using (_lock.AcquireIrqSafe())
            {
                Screen.SetBackgroundColor(value);
                ExplicitBackground = value;
                ExplicitBackgroundColor = Screen.BackgroundColor;
                OnColorsChanged();
            }
        }
    }

    /// <summary>The exact text colour, by value. Setting it also sets <see cref="ForegroundColor"/> to the nearest console colour, in the one change <see cref="OnColorsChanged"/> reports.</summary>
    internal Color ExactForegroundColor
    {
        get => Screen.ForegroundColor;
        set
        {
            ConsoleColor nearest = KernelConsole.NearestConsoleColor(value);
            using (_lock.AcquireIrqSafe())
            {
                Screen.ForegroundColor = value;
                ExplicitForeground = nearest;
                ExplicitForegroundColor = Screen.ForegroundColor;
                OnColorsChanged();
            }
        }
    }

    /// <summary>The exact background colour, by value. Setting it also sets <see cref="BackgroundColor"/> to the nearest console colour, in the one change <see cref="OnColorsChanged"/> reports.</summary>
    internal Color ExactBackgroundColor
    {
        get => Screen.BackgroundColor;
        set
        {
            ConsoleColor nearest = KernelConsole.NearestConsoleColor(value);
            using (_lock.AcquireIrqSafe())
            {
                Screen.BackgroundColor = value;
                ExplicitBackground = nearest;
                ExplicitBackgroundColor = Screen.BackgroundColor;
                OnColorsChanged();
            }
        }
    }

    /// <summary>The cursor's column, from 0.</summary>
    protected internal int CursorLeft => Screen.CursorX;

    /// <summary>The cursor's row, from 0.</summary>
    protected internal int CursorTop => Screen.CursorY;

    /// <summary>Whether the cursor is drawn.</summary>
    internal bool CursorVisible
    {
        get => Screen.CursorVisible;
        set
        {
            using (_lock.AcquireIrqSafe())
            {
                Screen.CursorVisible = value;
                OnCursorVisibilityChanged(value);
            }
        }
    }

    /// <summary>
    /// Whether a key is waiting: one queued, or the rest of a line
    /// <see cref="ReadChar"/> started on. True as well once the session is
    /// closed, so a loop that polls for a key goes on to read it and learns
    /// that the input ended.
    /// </summary>
    internal bool KeyAvailable
    {
        get
        {
            if (_pendingLine.Length > 0)
            {
                return true;
            }

            PollInput();
            using (_lock.AcquireIrqSafe())
            {
                return _inputCount > 0 || IsClosed;
            }
        }
    }

    private protected ConsoleSession(KernelConsole screen)
    {
        Screen = screen;
    }

    /// <summary>
    /// Creates a session of a remote terminal: its screen is a grid of
    /// <paramref name="cols"/> by <paramref name="rows"/> characters in the
    /// kernel console's font, on the display's canvas but hidden until the
    /// session is shown. <see cref="SessionManager.TryRegister"/> lists the
    /// session, then <see cref="SessionManager.Start"/> runs a thread on it.
    /// </summary>
    /// <param name="cols">Width of the screen, in characters.</param>
    /// <param name="rows">Height of the screen, in characters.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cols"/> or <paramref name="rows"/> is less than 1.</exception>
    /// <exception cref="InvalidOperationException">The kernel console is not initialized.</exception>
    protected ConsoleSession(int cols, int rows)
        : this(CreateScreen(cols, rows))
    {
    }

    /// <summary>
    /// Closes the session. A remote session hangs up, and a session on the
    /// display gives it back to the primary console. The primary console
    /// itself cannot be closed.
    /// </summary>
    /// <exception cref="InvalidOperationException">The session is the primary console.</exception>
    public void Close()
    {
        if (ReferenceEquals(this, SessionManager.Primary))
        {
            throw new InvalidOperationException("The primary console cannot be closed.");
        }

        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        OnClosed();
        SessionManager.Unregister(this);

        // A reader blocked on the session learns that its input ended.
        InputSignal.Signal();
    }

    /// <summary>Writes a character at the cursor.</summary>
    internal void Write(char value)
    {
        using (_lock.AcquireIrqSafe())
        {
            WriteCore(value);
        }
    }

    /// <summary>Writes characters at the cursor.</summary>
    internal void Write(ReadOnlySpan<char> text)
    {
        using (_lock.AcquireIrqSafe())
        {
            foreach (char c in text)
            {
                WriteCore(c);
            }
        }
    }

    /// <summary>Clears the screen and homes the cursor.</summary>
    internal void Clear()
    {
        using (_lock.AcquireIrqSafe())
        {
            Screen.Clear();
            OnCleared();
        }
    }

    /// <summary>Puts back the default colours.</summary>
    internal void ResetColors()
    {
        using (_lock.AcquireIrqSafe())
        {
            Screen.ResetColors();
            ExplicitForeground = null;
            ExplicitBackground = null;
            ExplicitForegroundColor = null;
            ExplicitBackgroundColor = null;
            OnColorsChanged();
        }
    }

    /// <summary>Moves the cursor; a position off the screen is ignored.</summary>
    internal void SetCursorPosition(int left, int top)
    {
        using (_lock.AcquireIrqSafe())
        {
            Screen.SetCursorPosition(left, top);
            OnCursorMoved();
        }
    }

    /// <summary>Moves the cursor one column left; a no-op in the first column.</summary>
    internal void MoveCursorLeft()
    {
        using (_lock.AcquireIrqSafe())
        {
            Screen.MoveCursorLeft();
            OnCursorMoved();
        }
    }

    /// <summary>Moves the cursor one column right; a no-op in the last column.</summary>
    internal void MoveCursorRight()
    {
        using (_lock.AcquireIrqSafe())
        {
            Screen.MoveCursorRight();
            OnCursorMoved();
        }
    }

    /// <summary>
    /// Shows what was written: flushes the canvas while the session is on
    /// the display, and sends a remote session's pending output.
    /// </summary>
    internal void Flush()
    {
        if (Screen.IsVisible)
        {
            Screen.Canvas.Display();
        }

        OnFlush();
    }

    /// <summary>
    /// Queues a key for the session's reader and wakes it. Any context, the
    /// keyboard's interrupt handler included, on any CPU. The ring holds
    /// <see cref="InputQueueCapacity"/> keys the reader has not taken; one
    /// queued onto a full ring is dropped, and the reader is not woken for it.
    /// </summary>
    protected internal void EnqueueInput(KeyEvent key)
    {
        if (QueueInput(key))
        {
            InputSignal.Signal();
        }
    }

    /// <summary>
    /// Queues a key without waking the reader: what the session manager's
    /// drain does under its own lock, waking the reader once after it, so
    /// that no lock of the ring is held across the wake, a call into the
    /// scheduler.
    /// </summary>
    /// <returns>False when the ring was full and the key was dropped.</returns>
    internal bool QueueInput(KeyEvent key)
    {
        using (_lock.AcquireIrqSafe())
        {
            if (_inputCount == _input.Length)
            {
                return false;
            }

            _input[(_inputHead + _inputCount) % _input.Length] = key;
            _inputCount++;
            return true;
        }
    }

    /// <summary>Wakes the session's reader to look at its input again: the session was just shown, so it now polls the keyboards, or a key landed in the keyboard's own queue, which the primary console reads while nothing routes the keyboard.</summary>
    internal void WakeReader() => InputSignal.Signal();

    /// <summary>Takes the next key if one is waiting.</summary>
    internal bool TryReadKey([NotNullWhen(true)] out KeyEvent? key)
    {
        PollInput();
        using (_lock.AcquireIrqSafe())
        {
            if (_inputCount == 0)
            {
                key = null;
                return false;
            }

            key = _input[_inputHead]!;
            _input[_inputHead] = null;
            _inputHead = (_inputHead + 1) % _input.Length;
            _inputCount--;
            return true;
        }
    }

    /// <summary>Looks at the next key, if one is waiting, without taking it.</summary>
    internal bool TryPeekKey([NotNullWhen(true)] out KeyEvent? key)
    {
        PollInput();
        using (_lock.AcquireIrqSafe())
        {
            key = _inputCount == 0 ? null : _input[_inputHead];
            return key is not null;
        }
    }

    /// <summary>Waits for the next key.</summary>
    /// <returns>The key, or null once the session is closed.</returns>
    internal KeyEvent? WaitForKey()
    {
        while (true)
        {
            if (TryReadKey(out KeyEvent? key))
            {
                return key;
            }

            if (IsClosed)
            {
                return null;
            }

            WaitForInput();
        }
    }

    /// <summary>Waits for the next key.</summary>
    /// <exception cref="EndOfStreamException">The session was closed.</exception>
    internal KeyEvent ReadKey() => ReadKey(out _);

    /// <summary>
    /// Waits for the next key. The rest of a line <see cref="ReadChar"/>
    /// started on comes first, a character per key, as .NET's console reader
    /// hands the keys of a line it read ahead to <c>ReadKey</c>.
    /// </summary>
    /// <param name="echoed">Whether the key was echoed already, by the line editor that read its line.</param>
    /// <exception cref="EndOfStreamException">The session was closed.</exception>
    internal KeyEvent ReadKey(out bool echoed)
    {
        if (_pendingLine.Length > 0)
        {
            char value = _pendingLine[0];
            _pendingLine.Remove(0, 1);
            echoed = true;
            return value == '\n'
                ? new KeyEvent('\0', Key.Enter, shift: false, alt: false, control: false, KeyEvent.KeyEventType.Make)
                : new KeyEvent(value, Key.NoName, shift: false, alt: false, control: false, KeyEvent.KeyEventType.Make);
        }

        echoed = false;
        return WaitForKey() ?? throw new EndOfStreamException($"The console session {Name} was closed.");
    }

    /// <summary>
    /// Reads the next character the way .NET's console reader does: a whole
    /// line is read through the line editor, echoed and editable until
    /// Enter, then handed out one character at a time, the Enter that ended
    /// it as <c>'\n'</c>. Waits for a line when none is pending. The thread
    /// bound to the session calls this, through <see cref="Console.Read"/>.
    /// </summary>
    /// <returns>The character, or -1 once the session is closed.</returns>
    internal int ReadChar()
    {
        if (!FillPendingLine())
        {
            return -1;
        }

        char value = _pendingLine[0];
        _pendingLine.Remove(0, 1);
        return value;
    }

    /// <summary>
    /// Looks at the next character without taking it, waiting for a line
    /// when none is pending, as .NET's console reader does.
    /// </summary>
    /// <returns>The character, or -1 once the session is closed.</returns>
    internal int PeekChar()
    {
        return FillPendingLine() ? _pendingLine[0] : -1;
    }

    /// <summary>
    /// Reads a line: the rest of the one <see cref="ReadChar"/> started on,
    /// or the next one entered through the line editor.
    /// </summary>
    /// <returns>The line without its terminator, or null once the session is closed.</returns>
    internal string? ReadLine()
    {
        if (_pendingLine.Length > 0)
        {
            string rest = _pendingLine.ToString(0, _pendingLine.Length - 1);
            _pendingLine.Clear();
            return rest;
        }

        return LineEditor.ReadLine(this);
    }

    /// <summary>Makes sure a character is pending, reading the next line when none is.</summary>
    /// <returns>False once the session is closed.</returns>
    private bool FillPendingLine()
    {
        if (_pendingLine.Length > 0)
        {
            return true;
        }

        string? line = LineEditor.ReadLine(this);
        if (line is null)
        {
            return false;
        }

        _pendingLine.Append(line);
        _pendingLine.Append('\n');
        return true;
    }

    /// <summary>
    /// Resizes the screen, keeping the cells that fit: a remote session
    /// follows its terminal's window this way. When the screen loses rows the
    /// top ones go, so the cursor's line stays on screen, and
    /// <see cref="OnCursorMoved"/> reports where the cursor ended up. Any
    /// thread.
    /// </summary>
    /// <param name="cols">New width, in characters.</param>
    /// <param name="rows">New height, in characters.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cols"/> or <paramref name="rows"/> is less than 1.</exception>
    protected void Resize(int cols, int rows)
    {
        // The grid is allocated before the lock: nothing allocates under a
        // spinlock.
        Cell[] grid = Screen.NewGrid(cols, rows);
        using (_lock.AcquireIrqSafe())
        {
            Screen.Resize(grid, cols, rows);
            OnCursorMoved();
        }
    }

    /// <summary>Takes in whatever input arrived: keys from the keyboard or the network, window size changes. Called by every read.</summary>
    private protected virtual void PollInput()
    {
    }

    /// <summary>A character went to the screen: a printable one, a line feed, a carriage return or a backspace. Runs under the session's lock, with interrupts masked: no allocation.</summary>
    /// <param name="value">The character.</param>
    /// <param name="wrapped">Whether writing a printable character filled the line, so the cursor went on to the next one.</param>
    protected virtual void OnWritten(char value, bool wrapped)
    {
    }

    /// <summary>The screen was cleared and the cursor homed. Runs under the session's lock, with interrupts masked: no allocation.</summary>
    protected virtual void OnCleared()
    {
    }

    /// <summary>The cursor was moved without writing, or the screen was resized. Runs under the session's lock, with interrupts masked: no allocation.</summary>
    protected virtual void OnCursorMoved()
    {
    }

    /// <summary>The cursor was shown or hidden. Runs under the session's lock, with interrupts masked: no allocation.</summary>
    /// <param name="visible">Whether the cursor is now drawn.</param>
    protected virtual void OnCursorVisibilityChanged(bool visible)
    {
    }

    /// <summary>The colours changed; <see cref="ExplicitForeground"/> and <see cref="ExplicitBackground"/> hold them as console colours, <see cref="ExplicitForegroundColor"/> and <see cref="ExplicitBackgroundColor"/> exactly. Runs under the session's lock, with interrupts masked: no allocation.</summary>
    protected virtual void OnColorsChanged()
    {
    }

    /// <summary>A write finished and should be shown. Runs outside the lock, on the writing thread.</summary>
    protected virtual void OnFlush()
    {
    }

    /// <summary>The session was closed; releases what it holds. Runs once, outside the lock, on the thread that closed it, which may be any.</summary>
    protected virtual void OnClosed()
    {
    }

    /// <summary>A hidden screen of a remote session, in the kernel console's font.</summary>
    private static KernelConsole CreateScreen(int cols, int rows)
    {
        KernelConsole.ThrowIfKernelConsoleNotInitialized();

        KernelConsole console = KernelConsole.Default;
        return new KernelConsole(console.Canvas, console.Font, cols, rows);
    }

    /// <summary>Rejects a value outside the sixteen console colours, as .NET's console does.</summary>
    private static void ThrowIfUndefined(ConsoleColor value)
    {
        if (((int)value & ~0xF) != 0)
        {
            throw new ArgumentException("The ConsoleColor enum value was not defined on that enum. Please use a defined color from the enum.", nameof(value));
        }
    }

    /// <summary>Writes one character. The caller holds the session's lock.</summary>
    private void WriteCore(char value)
    {
        if (value == '\t')
        {
            // Expanded here rather than by the screen, so a remote terminal,
            // whose tab stops are 8 columns apart, receives spaces and ends
            // up where the screen's 4-column stops put the cursor.
            int spaces = TabWidth - Screen.CursorX % TabWidth;
            for (int i = 0; i < spaces; i++)
            {
                WriteCore(' ');
            }

            return;
        }

        Screen.Write(value);

        bool printable = value is not ('\n' or '\r' or '\b');
        OnWritten(value, printable && Screen.CursorX == 0);
    }

    /// <summary>
    /// Waits for input to arrive. A thread the scheduler may block sleeps on
    /// the session's signal until a key is queued. Code on a CPU's idle
    /// thread, which must stay runnable (a kernel whose scheduler was stopped
    /// at boot runs wholly there), and a kernel without the scheduler wait
    /// for the next interrupt instead, as
    /// <see cref="KeyboardManager.ReadKey"/> does.
    /// </summary>
    private void WaitForInput()
    {
        SchedulerThread? current = SchedulerManager.IsReady
            ? SchedulerManager.CurrentThread
            : null;

        if (current is null || current.IsIdle)
        {
            PlatformHAL.CpuOps?.Halt();
        }
        else
        {
            InputSignal.Wait();
        }
    }
}
