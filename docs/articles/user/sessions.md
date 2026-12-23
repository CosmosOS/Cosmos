# Console Sessions and Telnet

In this article, we will discuss console sessions on Cosmos Gen3: running several shells side by side on the local display, switching between them the way Linux switches ttys, giving their text colours beyond the sixteen console colours, and serving a shell to remote terminals over Telnet.

A console session is one console that `System.Console` can be bound to: a screen, and the keys typed at it. `Console` follows the calling thread. A thread started on a session reads that session's keys and writes to its screen, so the same `Console.ReadLine()` and `Console.WriteLine()` code runs unchanged on every session, local or remote.

| Kind | Keys from | Screen shown on | Created by |
|---|---|---|---|
| Primary console, `tty1` | Local keyboard | The display | The kernel, on `KernelConsole.Default` |
| Virtual console, `tty2` onward | Local keyboard | The display, while it is the active session | `SessionManager.CreateVirtualConsole()` |
| Telnet session | The Telnet client | The client's terminal, and the display while it is the active session | `TelnetServer` of the [Cosmos.Network.Telnet](https://github.com/CosmosOS/Cosmos.Network.Telnet) package, one per connection |

The snippets below rely on `using Cosmos.Kernel.System.Sessions;`.

Sessions need the scheduler (`CosmosEnableScheduler`), since every session other than the primary console runs on a thread of its own. They also need the kernel console, since every screen is a grid on the display's canvas. The Telnet server also needs networking (`CosmosEnableNetwork`).

## The primary console

`tty1` is the console every kernel already has. The kernel's main loop (`Run()`) runs on it, so does every thread that was not started on another session, and it cannot be closed. A kernel that never opens a session behaves exactly as before: `Console` and `KeyboardManager` read the keyboard directly.

## Virtual consoles

`SessionManager.CreateVirtualConsole()` opens a local console the size of the primary one. It starts hidden, and `SessionManager.Start` starts a thread on it:

```csharp
ConsoleSession session = SessionManager.CreateVirtualConsole();

SessionManager.Start(session, () =>
{
    Console.WriteLine("Hello from " + session.Name);

    while (Console.ReadLine() is { } line)
    {
        Console.WriteLine("You typed: " + line);
    }
});
```

The thread's `Console` is the session. When the body returns, the session closes: a virtual console goes away, and a remote session hangs up. An exception that escapes the body is logged to the serial port and ends the session the same way.

Threads the body starts are not bound to the session: their `Console` is the primary console. Bind them with `SessionManager.Start` if they should write to the session.

## Switching sessions

Sessions are numbered from 1 to 12 (`SessionManager.MaxSessions`), and the number is also the function key that shows it:

| Keys | Shows |
|---|---|
| Alt+F1 … Alt+F12 | Session 1 … 12 |
| Alt+Left, Alt+Right | The previous or next open session |

The session on the display is `SessionManager.Active`. The local keyboard types into it, whether it is local or remote, so you can take over a Telnet session from the machine itself. From code:

```csharp
foreach (ConsoleSession session in SessionManager.GetSessions())
{
    Console.WriteLine(session.Id + "  " + session.Name + (session.IsActive ? "  (on the display)" : ""));
}

SessionManager.Switch(2);   // show tty2
```

Once a second session exists, the keyboard is routed: each key goes straight to the session on the display. From then on the read members of `KeyboardManager` (`KeyAvailable`, `TryReadKey`, `ReadKey`, `Peek`) read the calling thread's session too, like `Console`.

When QEMU runs in a window, the host desktop may catch Alt with a function key before the guest sees it; Alt+F4 in particular can close the window. Alt with the arrows, or `SessionManager.Switch` from a shell command, avoid that.

## Console colours

A session draws its text on the display's canvas, not in VGA text mode, so its colours are not limited to the sixteen of `ConsoleColor`. `Console.ForegroundColor`, `Console.BackgroundColor` and `Console.ResetColor()` work as they do everywhere else in .NET, and the `ConsoleExtensions` class of `Cosmos.Kernel.System` adds four members to `Console` that take and return a `System.Drawing.Color`:

```csharp
using System.Drawing;
using Cosmos.Kernel.System;

Console.SetBackgroundColor(Color.FromArgb(18, 18, 18));
Console.SetForegroundColor(Color.FromArgb(212, 212, 212));
Console.Clear();   // fills the screen with the background
Console.WriteLine("Charcoal and soft white");

Console.SetForegroundColor(Color.Orange);
Console.WriteLine("A colour ConsoleColor does not have");

Color text = Console.GetForegroundColor();
Console.ResetColor();   // white on black again
```

The four are extension members, so they need `using Cosmos.Kernel.System;` itself: the `using Sys = Cosmos.Kernel.System;` alias a new kernel starts with does not bring them into scope.

`Console.ForegroundColor` and `Console.BackgroundColor` still read one of the sixteen after such a call, the nearest one. Code that saves a colour and puts it back therefore keeps working, and restores that nearest colour rather than the exact one. Setting either property to a value outside the sixteen throws `ArgumentException`, as in .NET.

`GetForegroundColor()` and `GetBackgroundColor()` return the colour by value. Compare it through `ToArgb()`, since a named colour such as `Color.Orange` only equals itself: `Console.GetForegroundColor() == Color.Orange` is false after the call above. The alpha of a text colour counts as well: `Color.FromArgb(67, 37, 21)` is opaque, while `Color.FromArgb(0x432515)` has an alpha of 0 and text in it is not drawn.

Colours belong to the session, like the rest of `Console`: a thread changes the colours of its own session and leaves the others as they were.

## Serving a shell over Telnet

The Telnet server is a package of its own, [Cosmos.Network.Telnet](https://github.com/CosmosOS/Cosmos.Network.Telnet). Add it to your kernel:

```xml
<ItemGroup>
    <PackageReference Include="Cosmos.Network.Telnet" Version="1.0.0" />
</ItemGroup>
```

`TelnetServer` listens on a TCP port and gives every client a session of its own, with a thread that runs the shell you pass in:

```csharp
using Cosmos.Network.Telnet;

TelnetServer server = new(session =>
{
    Console.WriteLine("Welcome, " + session.Name);

    while (Console.ReadLine() is { } line && line != "exit")
    {
        Console.WriteLine("You typed: " + line);
    }
});

server.Start();   // port 23 by default: new TelnetServer(shell, 2323) picks another
```

`Start()` returns at once; the server accepts connections on its own thread until `Stop()`, which leaves the sessions already open connected. Set `Log` to receive a line for every connection, disconnection and failure, for example `Log = message => Cosmos.Kernel.System.Diagnostics.Log.WriteString(message + "\n")`. The network must be configured, by DHCP or by hand ([Network](network.md#configure-ipv4)), for a client to reach it.

The server negotiates the way a terminal expects:

- It echoes what is typed and suppresses go-ahead, which puts the client in character-at-a-time mode, so the line editor works remotely: arrows, Home and End, Backspace and Delete.
- It asks for the window size (NAWS), so the session's `Console.WindowWidth` and `WindowHeight` are the client's, and follow it when the window is resized.
- Output is sent as VT100 sequences: colours, cursor moves and `Console.Clear()` show on the client as they do on the display. A colour outside the sixteen console colours is the exception: the client shows the nearest of the sixteen.

Under QEMU user networking, forward a host port to the guest's port 23, then connect from the host:

```
$ cosmos run --nic e1000e --hostfwd tcp::2323-:23
$ telnet localhost 2323
```

With plain QEMU, the forward is an option of the user-mode NIC: `-nic user,model=e1000e,hostfwd=tcp::2323-:23`.

> [!WARNING]
> Telnet sends everything in the clear, and the server asks for no password: anyone who reaches the port gets a shell. Serve it on a network you trust, such as QEMU's private user network.

## Current limitations

- There is no login: a Telnet client gets a shell as soon as it connects.
- There is no SSH yet. Telnet is a first transport over the same sessions; SSH needs a key exchange, a cipher and a random source the kernel does not have.
- A session's screen lives on the display's canvas, so a kernel without a display has no sessions, remote ones included.
- Ctrl+C reaches the session as a key; nothing interrupts a running command.

## Remote sessions in a library

A server for another kind of remote terminal is a class derived from `ConsoleSession`, the way the Telnet server's is. The `ConsoleSession(int cols, int rows)` constructor gives the session its screen, hidden until it is shown, and the class overrides `Name`, the name it is listed under, and `IsRemote`, true. Keys come in through `EnqueueInput(KeyEvent)`, which queues a key the terminal sent and wakes the session's reader, from any thread on any CPU; the session holds 64 keys its reader has not taken, and a key queued past that is dropped without `EnqueueInput` reporting it, so a client that types faster than the session's thread reads loses keys. `Resize(cols, rows)` follows the terminal's window. Changes go out through the `On` hooks, which report every one to send to the terminal: `OnWritten` for each character, `OnCleared`, `OnCursorMoved`, `OnCursorVisibilityChanged` and `OnColorsChanged`, with `CursorLeft`, `CursorTop`, `ExplicitForeground` and `ExplicitBackground` to read the state from. Those two colours are always among the sixteen console colours, the nearest ones when a program set a colour outside them, so they can index a table of sixteen terminal codes; `ExplicitForegroundColor` and `ExplicitBackgroundColor` hold the exact colours, for a terminal that can show them. The hooks run inside the change, under the session's lock with interrupts masked, so a hook records what changed into a buffer sized ahead of time and returns, without allocating, blocking or doing I/O; `OnFlush` and `OnClosed` run outside the lock. Once the class exists, `SessionManager.TryRegister(session)` lists the session and `SessionManager.Start(session, body)` runs a thread on it.

The kernel's sockets are not safe to use from two threads at once, so the Telnet server reads and writes all its connections on one thread of its own: its hooks append to a buffer that thread sends.

## How it works

Every session keeps its screen as a `KernelConsole` grid on the display's canvas. Only the grid of the active session paints the canvas; the others keep their cells up to date and repaint the whole display when shown. A Telnet session also sends every change to its client as it happens: each character, and the escape sequence for each cursor move and colour change, taken from the grid. The two therefore agree on where every line wraps: the grid wraps as soon as a line is full, and the session ends the line explicitly on the client.

A session's reader blocks on an event that is signalled when a key is queued for it. Keys come either from the keyboard's decoder, which queues them on the active session, possibly in interrupt context, or from a remote session's server: the Telnet server's thread looks at its connections every 10 ms while they are idle, and queues the keys a client sent. The session's input queue and screen are guarded by the session's interrupt-safe spinlock and the session table by the manager's, so a key queued on one CPU and read on another, or a switch showing a screen while its thread writes it, are safe whichever CPUs the threads run on. A switch key wakes a thread that is otherwise blocked. The primary console's reader blocks the same way, since the kernel's main loop runs on a thread of its own. While a kernel has one session, nothing routes the keyboard: a key lands in the keyboard's queue and wakes the reader, which takes it from there. On a kernel without the scheduler the reader has no thread to block, and waits for the next interrupt instead.

## Summary

| Task | Call |
|---|---|
| Open a virtual console | `SessionManager.CreateVirtualConsole()` |
| Run a thread on a session | `SessionManager.Start(session, body)` |
| Read and write the session from its thread | `Console.ReadLine()`, `Console.WriteLine()` |
| List the open sessions | `SessionManager.GetSessions()` |
| Find the session on the display | `SessionManager.Active` |
| Show a session on the display | `SessionManager.Switch(id)` |
| Set a console colour outside the sixteen | `Console.SetForegroundColor(color)`, `Console.SetBackgroundColor(color)` |
| Read the exact console colours | `Console.GetForegroundColor()`, `Console.GetBackgroundColor()` |
| Serve a shell over Telnet | `new TelnetServer(shell)`, `server.Start()`, `server.Stop()` |
| Write a session class for a remote terminal | `ConsoleSession(cols, rows)`, `Name`, `IsRemote` |
| Queue a key the terminal sent | `EnqueueInput(key)` |
| Follow the terminal's window size | `Resize(cols, rows)` |
| Spot the changes to send to the terminal | `OnWritten`, `OnCleared`, `OnCursorMoved`, `OnCursorVisibilityChanged`, `OnColorsChanged` |
| Read the cursor position and the colours | `CursorLeft`, `CursorTop`, `ExplicitForeground`, `ExplicitBackground`, `ExplicitForegroundColor`, `ExplicitBackgroundColor` |
| List a remote session and start its thread | `SessionManager.TryRegister(session)`, `SessionManager.Start(session, body)` |
