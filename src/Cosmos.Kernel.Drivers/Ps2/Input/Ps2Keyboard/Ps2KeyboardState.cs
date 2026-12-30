// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Diagnostics.CodeAnalysis;
using Cosmos.Kernel.HAL.Devices.Input;
using Cosmos.Kernel.HAL.DriverKit;
using Cosmos.Kernel.HAL.DriverKit.Buses.Ps2;
using Cosmos.Kernel.HAL.DriverKit.Interrupts;

namespace Cosmos.Kernel.Drivers.Ps2.Input.Ps2Keyboard;

/// <summary>
/// Everything <see cref="Ps2KeyboardDriver"/> holds for one bound keyboard
/// port, hung off <see cref="DeviceBinding.DriverState"/>, and the keyboard
/// it publishes: the port's access, the sink, the 0xE0 prefix pending
/// between two bytes and the counters the Drivers suite reads.
/// <see cref="OnInterrupt"/> runs in interrupt context, raised by the 8042
/// driver's delivery, and is allocation-free; <see cref="SetLeds"/> is
/// thread context, the ring's indicator work item on the kit worker.
/// </summary>
internal sealed class Ps2KeyboardState : IKeyboard
{
    // --- Constants ---

    /// <summary>Device command: set the indicators; the byte follows.</summary>
    private const byte SetIndicators = 0xED;

    /// <summary>The bound on the indicator exchange.</summary>
    private const uint CommandTimeoutMilliseconds = 100;

    // --- Private fields ---

    private readonly Ps2Access _access;
    private Ps2Set1Decoder _decoder;
    private volatile int _bytesReceived;
    private volatile int _keyEvents;
    private volatile int _ledWrites;
    private volatile byte _lastLedByte;
    private volatile bool _lastLedAcknowledged;

    // --- Constructor ---

    /// <summary>Takes the access and what the probe learned from the identify reply. Thread context, from the probe.</summary>
    /// <param name="access">The keyboard port's access.</param>
    /// <param name="isAtKeyboard">True when the keyboard answered Identify with nothing.</param>
    /// <param name="identityByte">The second identify byte of an MF2 keyboard, 0 for an AT keyboard.</param>
    internal Ps2KeyboardState(Ps2Access access, bool isAtKeyboard, byte identityByte)
    {
        _access = access;
        IsAtKeyboard = isAtKeyboard;
        IdentityByte = identityByte;
    }

    // --- IKeyboard ---

    /// <inheritdoc/>
    public string Name => "ps2-keyboard";

    /// <summary>
    /// Lights the indicators: 0xED then the byte with scroll lock in bit 0,
    /// num lock in bit 1 and caps lock in bit 2, which is
    /// <see cref="KeyboardLeds"/>' own bit order. Thread context, the ring's
    /// indicator work item on the kit worker; the outcome is recorded in
    /// <see cref="LastLedAcknowledged"/>, not logged. The two
    /// acknowledgements are consumed by the exchange, never parsed as scan
    /// codes.
    /// </summary>
    /// <param name="leds">The indicators to light.</param>
    public void SetLeds(KeyboardLeds leds)
    {
        byte value = (byte)(leds & (KeyboardLeds.ScrollLock | KeyboardLeds.NumLock | KeyboardLeds.CapsLock));
        _lastLedByte = value;
        _lastLedAcknowledged = _access.TryCommand(SetIndicators, [value], [], out _, CommandTimeoutMilliseconds);
        _ledWrites++;
    }

    // --- Properties the suites read ---

    /// <summary>The sink scan codes go to, set by the probe before scanning is enabled. Any context.</summary>
    public KeyboardSink? Sink { get; internal set; }

    /// <summary>True when the keyboard answered Identify with nothing. Any context.</summary>
    public bool IsAtKeyboard { get; }

    /// <summary>The second identify byte of an MF2 keyboard (0x41, 0xC1 or 0x83), 0 for an AT keyboard. Any context.</summary>
    public byte IdentityByte { get; }

    /// <summary>How many bytes the handler took off the port's ring. Any context.</summary>
    public int BytesReceived => _bytesReceived;

    /// <summary>How many key presses and releases the handler reported to the sink. Any context.</summary>
    public int KeyEvents => _keyEvents;

    /// <summary>How many times <see cref="SetLeds"/> wrote the indicators. Any context.</summary>
    public int LedWrites => _ledWrites;

    /// <summary>The last indicator byte <see cref="SetLeds"/> sent. Any context.</summary>
    public byte LastLedByte => _lastLedByte;

    /// <summary>Whether the keyboard acknowledged the last indicator exchange. Any context.</summary>
    public bool LastLedAcknowledged => _lastLedAcknowledged;

    // --- The handler ---

    /// <summary>Drains the port's ring and decodes each byte. Interrupt context, raised by the 8042 driver's delivery; allocation-free.</summary>
    /// <param name="context">The kit's handler context, unused.</param>
    [SuppressMessage("Style", "IDE0060:Remove unused parameter", Justification = "The method has the InterruptHandler shape; the ring is drained and the sink called, nothing is scheduled.")]
    internal void OnInterrupt(InterruptContext context)
    {
        while (_access.TryReceive(out byte value))
        {
            _bytesReceived++;
            Decode(value);
        }
    }

    /// <summary>Reports a decoded make or break, preserving dedicated navigation keys.</summary>
    private void Decode(byte value)
    {
        if (!_decoder.TryDecode(value, out byte scanCode, out bool released))
        {
            return;
        }

        _keyEvents++;
        KeyboardSink? sink = Sink;
        sink?.Report(scanCode, released);
    }
}
