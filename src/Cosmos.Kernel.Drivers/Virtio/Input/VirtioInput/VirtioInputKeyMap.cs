// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Drivers.Input;

namespace Cosmos.Kernel.Drivers.Virtio.Input.VirtioInput;

/// <summary>
/// Maps the Linux key codes a virtio-input keyboard reports
/// (linux/input-event-codes.h, passed through verbatim by the device) to the
/// PS/2 scan code set 1 values the ring's keyboard manager decodes. A key
/// the table does not know maps to 0. Any context; allocation-free.
/// </summary>
internal static class VirtioInputKeyMap
{
    /// <summary>
    /// The scan code every keyboard device reports for the right Alt key,
    /// the value the ring's <c>KeyboardLayout.RightAltScanCode</c> keeps and
    /// every keyboard driver reports, so the manager's AltGr handling applies
    /// to this keyboard as to the others.
    /// </summary>
    internal const byte RightAltScanCode = 0x60;

    /// <summary>Converts one Linux key code to a PS/2 scan code set 1 value. Any context; allocation-free.</summary>
    /// <param name="linuxCode">The code field of an EV_KEY event.</param>
    /// <returns>The scan code, or 0 for a key the table does not know.</returns>
    internal static byte ToScanCode(ushort linuxCode)
    {
        // Linux keycodes are mostly similar to PS/2 scan codes for basic keys
        // This is a simplified mapping for common keys
        return linuxCode switch
        {
            // Function row
            1 => 0x01,   // KEY_ESC -> Esc
            59 => 0x3B,  // KEY_F1 -> F1
            60 => 0x3C,  // KEY_F2 -> F2
            61 => 0x3D,  // KEY_F3 -> F3
            62 => 0x3E,  // KEY_F4 -> F4
            63 => 0x3F,  // KEY_F5 -> F5
            64 => 0x40,  // KEY_F6 -> F6
            65 => 0x41,  // KEY_F7 -> F7
            66 => 0x42,  // KEY_F8 -> F8
            67 => 0x43,  // KEY_F9 -> F9
            68 => 0x44,  // KEY_F10 -> F10

            // Number row
            2 => 0x02,   // KEY_1 -> 1
            3 => 0x03,   // KEY_2 -> 2
            4 => 0x04,   // KEY_3 -> 3
            5 => 0x05,   // KEY_4 -> 4
            6 => 0x06,   // KEY_5 -> 5
            7 => 0x07,   // KEY_6 -> 6
            8 => 0x08,   // KEY_7 -> 7
            9 => 0x09,   // KEY_8 -> 8
            10 => 0x0A,  // KEY_9 -> 9
            11 => 0x0B,  // KEY_0 -> 0
            12 => 0x0C,  // KEY_MINUS -> -
            13 => 0x0D,  // KEY_EQUAL -> =
            14 => 0x0E,  // KEY_BACKSPACE -> Backspace

            // Top letter row
            15 => 0x0F,  // KEY_TAB -> Tab
            16 => 0x10,  // KEY_Q -> Q
            17 => 0x11,  // KEY_W -> W
            18 => 0x12,  // KEY_E -> E
            19 => 0x13,  // KEY_R -> R
            20 => 0x14,  // KEY_T -> T
            21 => 0x15,  // KEY_Y -> Y
            22 => 0x16,  // KEY_U -> U
            23 => 0x17,  // KEY_I -> I
            24 => 0x18,  // KEY_O -> O
            25 => 0x19,  // KEY_P -> P
            26 => 0x1A,  // KEY_LEFTBRACE -> [
            27 => 0x1B,  // KEY_RIGHTBRACE -> ]
            28 => 0x1C,  // KEY_ENTER -> Enter

            // Middle letter row
            29 => 0x1D,  // KEY_LEFTCTRL -> Left Ctrl
            30 => 0x1E,  // KEY_A -> A
            31 => 0x1F,  // KEY_S -> S
            32 => 0x20,  // KEY_D -> D
            33 => 0x21,  // KEY_F -> F
            34 => 0x22,  // KEY_G -> G
            35 => 0x23,  // KEY_H -> H
            36 => 0x24,  // KEY_J -> J
            37 => 0x25,  // KEY_K -> K
            38 => 0x26,  // KEY_L -> L
            39 => 0x27,  // KEY_SEMICOLON -> ;
            40 => 0x28,  // KEY_APOSTROPHE -> '
            41 => 0x29,  // KEY_GRAVE -> `

            // Bottom letter row
            42 => 0x2A,  // KEY_LEFTSHIFT -> Left Shift
            43 => 0x2B,  // KEY_BACKSLASH -> \
            44 => 0x2C,  // KEY_Z -> Z
            45 => 0x2D,  // KEY_X -> X
            46 => 0x2E,  // KEY_C -> C
            47 => 0x2F,  // KEY_V -> V
            48 => 0x30,  // KEY_B -> B
            49 => 0x31,  // KEY_N -> N
            50 => 0x32,  // KEY_M -> M
            51 => 0x33,  // KEY_COMMA -> ,
            52 => 0x34,  // KEY_DOT -> .
            53 => 0x35,  // KEY_SLASH -> /
            54 => 0x36,  // KEY_RIGHTSHIFT -> Right Shift

            // Bottom row
            56 => 0x38,  // KEY_LEFTALT -> Left Alt
            57 => 0x39,  // KEY_SPACE -> Space
            58 => 0x3A,  // KEY_CAPSLOCK -> Caps Lock
            100 => RightAltScanCode, // KEY_RIGHTALT -> Right Alt

            // Dedicated navigation keys; do not alias the keypad.
            102 => KeyboardNavigationScanCodes.Home,
            103 => KeyboardNavigationScanCodes.Up,
            104 => KeyboardNavigationScanCodes.PageUp,
            105 => KeyboardNavigationScanCodes.Left,
            106 => KeyboardNavigationScanCodes.Right,
            107 => KeyboardNavigationScanCodes.End,
            108 => KeyboardNavigationScanCodes.Down,
            109 => KeyboardNavigationScanCodes.PageDown,
            110 => KeyboardNavigationScanCodes.Insert,
            111 => KeyboardNavigationScanCodes.Delete,

            // Linux keypad codes 71 through 83 match unprefixed set 1.
            69 => 0x45, // NumLock
            >= 71 and <= 83 => (byte)linuxCode,
            55 => 0x37, // keypad star
            96 => 0x1C, // keypad Enter
            98 => 0x61, // keypad divide

            _ => 0x00    // Unknown key
        };
    }
}
