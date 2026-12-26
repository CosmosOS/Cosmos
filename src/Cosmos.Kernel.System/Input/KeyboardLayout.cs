// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
// Ported from Cosmos.System2/Keyboard/ScanMapBase.cs

namespace Cosmos.Kernel.System.Input;

/// <summary>
/// Represents the base class for keyboard layouts.
/// </summary>
public abstract class KeyboardLayout
{
    /// <summary>Mappings a layout is expected to declare, reserved up front.</summary>
    private const int InitialKeyCapacity = 106;

    /// <summary>
    /// Scan code the keyboard devices report for the right Alt key. A layout
    /// maps it to <see cref="Key.AltGr"/> when the key selects its
    /// third level, and to <see cref="Key.RAlt"/> when it is a second
    /// Alt. On the wire it is the extended form of the left Alt (E0 38),
    /// which every keyboard driver folds to this value, one set 1 assigns to
    /// no key.
    /// </summary>
    internal const byte RightAltScanCode = 0x60;

    /// <summary>
    /// Virtual scan code for the numpad divide key (<see cref="Key.NumDivide"/>),
    /// folded from extended scan code <c>E0 35</c> so it does not collide with
    /// the main layout's <c>0x35</c> key mapping.
    /// </summary>
    internal const byte NumDivideScanCode = 0x61;

    // Reserved byte-valued keyboard-sink codes (0x62-0x6B), matching
    // KeyboardNavigationScanCodes in the drivers assembly. These are
    // physical navigation keys, independent of Num Lock and layout.
    private static Key NavigationKey(byte scanCode) => scanCode switch
    {
        0x62 => Key.Home,
        0x63 => Key.UpArrow,
        0x64 => Key.PageUp,
        0x65 => Key.LeftArrow,
        0x66 => Key.RightArrow,
        0x67 => Key.End,
        0x68 => Key.DownArrow,
        0x69 => Key.PageDown,
        0x6A => Key.Insert,
        0x6B => Key.Delete,
        _ => Key.NoName
    };

    private bool _keysInitialized;

    /// <summary>
    /// The available key mappings. The list is created here and stays the
    /// same instance for the life of the layout; <see cref="InitializeKeys"/>
    /// adds to it.
    /// </summary>
    protected List<KeyMapping> Keys { get; } = new(InitialKeyCapacity);

    /// <summary>
    /// Adds this layout's mappings to <see cref="Keys"/>. Called once, the
    /// first time a scan code reaches the layout, so a derived layout's own
    /// field initializers and constructor have already run by then.
    /// </summary>
    protected abstract void InitializeKeys();

    /// <summary>
    /// Runs <see cref="InitializeKeys"/> the first time the mappings are
    /// needed. The base constructor deliberately does not call it: a virtual
    /// call from a constructor reaches a derived layout before its own state
    /// exists.
    /// </summary>
    private void EnsureKeysInitialized()
    {
        if (_keysInitialized)
        {
            return;
        }

        _keysInitialized = true;
        InitializeKeys();
    }

    /// <summary>
    /// Converts the given scan code to a <see cref="KeyEvent"/> instance.
    /// </summary>
    /// <param name="scanKey">The scanned (pressed) key.</param>
    /// <param name="ctrl">Whether the Control (Ctrl) key is pressed.</param>
    /// <param name="shift">Whether the Shift key is pressed.</param>
    /// <param name="alt">Whether the Alt key is pressed.</param>
    /// <param name="numLock">Whether num-lock is active.</param>
    /// <param name="capsLock">Whether caps-lock is active.</param>
    /// <returns>The translated <see cref="KeyEvent"/>, an empty one for scan code 0,
    /// or <see langword="null"/> when no mapping matches the scan code. The keypad
    /// divide (<see cref="NumDivideScanCode"/>) is the exception: a layout that lists
    /// nothing for it gets <see cref="Key.NumDivide"/> and a slash.</returns>
    internal KeyEvent? ConvertScanCode(byte scanKey, bool ctrl, bool shift, bool alt, bool numLock, bool capsLock)
    {
        EnsureKeysInitialized();

        KeyEvent keyEvent = new();
        bool found = false;

        if (scanKey == 0)
        {
            return keyEvent;
        }

        byte scan = scanKey;

        if (alt)
        {
            keyEvent.Modifiers |= ConsoleModifiers.Alt;
        }

        if (ctrl)
        {
            keyEvent.Modifiers |= ConsoleModifiers.Control;
        }

        if (shift)
        {
            keyEvent.Modifiers |= ConsoleModifiers.Shift;
        }

        keyEvent.Type = (scan & 0x80) != 0 ? KeyEvent.KeyEventType.Break : KeyEvent.KeyEventType.Make;

        if ((scan & 0x80) != 0)
        {
            scan = (byte)(scan ^ 0x80);
        }

        Key navigation = NavigationKey(scan);
        if (navigation != Key.NoName)
        {
            keyEvent.Key = navigation;
            keyEvent.KeyChar = '\0';
            return keyEvent;
        }

        for (int index = 0; index < Keys.Count; index++)
        {
            KeyMapping map = Keys[index];

            if (map.ScanCode == scan)
            {
                found = true;
                char key;

                if (ctrl)
                {
                    if (alt)
                    {
                        key = shift ^ capsLock ? map.ControlAltShift : map.ControlAlt;
                    }
                    else
                    {
                        key = shift ^ capsLock ? map.ControlShift : map.Control;
                    }
                }
                else if (shift)
                {
                    key = capsLock ? map.ShiftCapsLock
                        : numLock ? map.ShiftNumLock
                        : map.Shift;
                }
                else if (capsLock)
                {
                    key = map.CapsLock;
                }
                else
                {
                    key = numLock ? map.NumLock : map.Value;
                }

                keyEvent.KeyChar = key;
                keyEvent.Key = numLock ? map.NumLockKey : map.Key;
                break;
            }
        }

        // A layout with no entry for the keypad divide gets what the shipped
        // layouts list for it: a slash, and no character while Control is
        // held, so the key reads the same whoever wrote the layout.
        if (!found && scan == NumDivideScanCode)
        {
            keyEvent.KeyChar = ctrl ? '\0' : '/';
            keyEvent.Key = Key.NumDivide;
            return keyEvent;
        }

        return found ? keyEvent : null;
    }

    /// <summary>
    /// Checks if the given scan code matches the specified key.
    /// </summary>
    /// <param name="scanCode">The physical keyboard scan-code.</param>
    /// <param name="key">The virtual mapping key.</param>
    internal bool ScanCodeMatchesKey(byte scanCode, Key key)
    {
        EnsureKeysInitialized();

        Key navigation = NavigationKey(scanCode);
        if (navigation != Key.NoName)
        {
            return navigation == key;
        }

        for (int i = 0; i < Keys.Count; i++)
        {
            if (Keys[i].ScanCode == scanCode && Keys[i].Key == key)
            {
                return true;
            }
        }

        return false;
    }
}
