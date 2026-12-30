// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Drivers.Input;

namespace Cosmos.Kernel.Drivers.Ps2.Input.Ps2Keyboard;

/// <summary>
/// Allocation-free, per-keyboard translated set-1 decoder. The dedicated
/// E0 navigation keys must not collapse to their unprefixed keypad aliases.
/// </summary>
internal struct Ps2Set1Decoder
{
    private bool _extendedPending;

    internal bool TryDecode(byte value, out byte scanCode, out bool released)
    {
        scanCode = 0;
        released = false;
        if (value == 0 || value == 0xFF)
        {
            // An invalid byte must not leave a stale prefix attached to
            // the next, unrelated key.
            _extendedPending = false;
            return false;
        }

        if (value == 0xE0)
        {
            _extendedPending = true;
            return false;
        }

        bool extended = _extendedPending;
        _extendedPending = false;
        released = (value & 0x80) != 0;
        byte code = (byte)(value & 0x7F);

        // The byte sink's virtual range is never a bare physical key.
        // Avoid translating unknown multimedia codes into navigation events.
        if (code is >= 0x60 and <= 0x6B)
        {
            return false;
        }

        scanCode = !extended ? code : code switch
        {
            // Fake shifts may surround navigation makes/breaks (particularly
            // with Num Lock on). They are not real modifier changes.
            0x2A or 0x36 or 0x37 => (byte)0, // also suppress PrintScreen's keypad-star alias
            0x38 => (byte)0x60, // existing right Alt convention
            0x35 => (byte)0x61, // existing keypad divide convention
            0x47 => KeyboardNavigationScanCodes.Home,
            0x48 => KeyboardNavigationScanCodes.Up,
            0x49 => KeyboardNavigationScanCodes.PageUp,
            0x4B => KeyboardNavigationScanCodes.Left,
            0x4D => KeyboardNavigationScanCodes.Right,
            0x4F => KeyboardNavigationScanCodes.End,
            0x50 => KeyboardNavigationScanCodes.Down,
            0x51 => KeyboardNavigationScanCodes.PageDown,
            0x52 => KeyboardNavigationScanCodes.Insert,
            0x53 => KeyboardNavigationScanCodes.Delete,
            _ => code // preserve existing other extended keys
        };
        return scanCode != 0;
    }
}
