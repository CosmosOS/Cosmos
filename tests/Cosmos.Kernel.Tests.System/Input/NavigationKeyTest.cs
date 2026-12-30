// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Drivers.Ps2.Input.Ps2Keyboard;
using Cosmos.Kernel.Drivers.Usb.Input.UsbKeyboard;
using Cosmos.Kernel.Drivers.Virtio.Input.VirtioInput;
using Cosmos.Kernel.System.Input;
using Cosmos.Kernel.System.Input.Layouts;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Input;

[TestFixture]
public sealed class NavigationKeyTest
{
    [TestCase(0x47, 0x4A, 102, Key.Home)]
    [TestCase(0x48, 0x52, 103, Key.UpArrow)]
    [TestCase(0x49, 0x4B, 104, Key.PageUp)]
    [TestCase(0x4B, 0x50, 105, Key.LeftArrow)]
    [TestCase(0x4D, 0x4F, 106, Key.RightArrow)]
    [TestCase(0x4F, 0x4D, 107, Key.End)]
    [TestCase(0x50, 0x51, 108, Key.DownArrow)]
    [TestCase(0x51, 0x4E, 109, Key.PageDown)]
    [TestCase(0x52, 0x49, 110, Key.Insert)]
    [TestCase(0x53, 0x4C, 111, Key.Delete)]
    public void DedicatedNavigationAgreesAcrossDriversAndLayouts(
        int physical, int usage, int linuxCode, Key expected)
    {
        Ps2Set1Decoder decoder = new();
        Assert.That(decoder.TryDecode(0xE0, out _, out _), Is.False);
        Assert.That(decoder.TryDecode((byte)physical, out byte make, out bool released), Is.True);
        Assert.That(released, Is.False);
        Assert.That(make, Is.Not.EqualTo(physical));
        Assert.That(decoder.TryDecode(0xE0, out _, out _), Is.False);
        Assert.That(decoder.TryDecode((byte)(physical | 0x80), out byte up, out released), Is.True);
        Assert.That(released, Is.True);
        Assert.That(up, Is.EqualTo(make));
        Assert.That(UsbKeyboardKeyMap.UsageScanCodes[usage], Is.EqualTo(make));
        Assert.That(VirtioInputKeyMap.ToScanCode((ushort)linuxCode), Is.EqualTo(make));

        KeyboardLayout[] layouts =
        [
            new USStandardLayout(), new GBStandardLayout(), new FRStandardLayout(),
            new DEStandardLayout(), new ESStandardLayout(), new ITStandardLayout(),
            new TRStandardLayout(), new USDvorakLayout()
        ];
        foreach (KeyboardLayout layout in layouts)
        {
            foreach (bool numLock in new[] { false, true })
            {
                foreach (int modifiers in new[] { 0, 1, 2, 4, 7 })
                {
                    bool ctrl = (modifiers & 1) != 0;
                    bool shift = (modifiers & 2) != 0;
                    bool alt = (modifiers & 4) != 0;
                    ConsoleModifiers expectedMods = 0;
                    if (ctrl)
                    {
                        expectedMods |= ConsoleModifiers.Control;
                    }

                    if (shift)
                    {
                        expectedMods |= ConsoleModifiers.Shift;
                    }

                    if (alt)
                    {
                        expectedMods |= ConsoleModifiers.Alt;
                    }
                    KeyEvent key = layout.ConvertScanCode(make, ctrl, shift, alt, numLock, false)!;
                    Assert.That(key.Key, Is.EqualTo(expected));
                    Assert.That(key.KeyChar, Is.EqualTo('\0'));
                    Assert.That(key.Modifiers, Is.EqualTo(expectedMods));
                    Assert.That(key.Type, Is.EqualTo(KeyEvent.KeyEventType.Make));
                    Assert.That(layout.ScanCodeMatchesKey(make, expected), Is.True);
                    Assert.That(layout.ScanCodeMatchesKey(make, Key.NumLock), Is.False);
                    Assert.That(layout.ConvertScanCode((byte)(make | 0x80), ctrl, shift, alt, numLock, false)!.Type,
                        Is.EqualTo(KeyEvent.KeyEventType.Break));
                }
            }
        }
    }

    [Test]
    public void NumericKeypadKeepsItsOwnMeaning()
    {
        Ps2Set1Decoder decoder = new();
        Assert.That(decoder.TryDecode(0x48, out byte code, out bool released), Is.True);
        Assert.That(released, Is.False);
        Assert.That(code, Is.EqualTo(0x48));
        Assert.That(UsbKeyboardKeyMap.UsageScanCodes[0x60], Is.EqualTo(code));
        Assert.That(VirtioInputKeyMap.ToScanCode(72), Is.EqualTo(code));
        KeyboardLayout layout = new USStandardLayout();
        KeyEvent numeric = layout.ConvertScanCode(code, false, false, false, true, false)!;
        Assert.That(numeric.Key, Is.EqualTo(Key.Num8));
        Assert.That(numeric.KeyChar, Is.EqualTo('8'));
        KeyEvent navigation = layout.ConvertScanCode(code, false, false, false, false, false)!;
        Assert.That(navigation.Key, Is.EqualTo(Key.UpArrow));
        Assert.That(navigation.KeyChar, Is.EqualTo('\0'));
    }

    [Test]
    public void FakeShiftDoesNotLeakAndInvalidByteClearsPrefix()
    {
        Ps2Set1Decoder decoder = new();
        Assert.That(decoder.TryDecode(0xE0, out _, out _), Is.False);
        Assert.That(decoder.TryDecode(0x2A, out _, out _), Is.False);
        Assert.That(decoder.TryDecode(0xE0, out _, out _), Is.False);
        Assert.That(decoder.TryDecode(0x48, out byte code, out _), Is.True);
        Assert.That(code, Is.EqualTo(UsbKeyboardKeyMap.UsageScanCodes[0x52]));
        Assert.That(decoder.TryDecode(0xE0, out _, out _), Is.False);
        Assert.That(decoder.TryDecode(0xC8, out _, out bool released), Is.True);
        Assert.That(released, Is.True);
        Assert.That(decoder.TryDecode(0xE0, out _, out _), Is.False);
        Assert.That(decoder.TryDecode(0xAA, out _, out _), Is.False);
        Assert.That(decoder.TryDecode(0x2A, out code, out released), Is.True);
        Assert.That(code, Is.EqualTo(0x2A));
        Assert.That(released, Is.False);

        Assert.That(decoder.TryDecode(0xE0, out _, out _), Is.False);
        Assert.That(decoder.TryDecode(0xFF, out _, out _), Is.False);
        Assert.That(decoder.TryDecode(0x48, out code, out _), Is.True);
        Assert.That(code, Is.EqualTo(0x48));
        Assert.That(decoder.TryDecode(0xE0, out _, out _), Is.False);
        Assert.That(decoder.TryDecode(0x6A, out _, out _), Is.False);

        Assert.That(decoder.TryDecode(0xE0, out _, out _), Is.False);
        Assert.That(decoder.TryDecode(0x38, out code, out _), Is.True);
        Assert.That(code, Is.EqualTo(0x60));
        Assert.That(decoder.TryDecode(0xE0, out _, out _), Is.False);
        Assert.That(decoder.TryDecode(0x35, out code, out _), Is.True);
        Assert.That(code, Is.EqualTo(0x61));
    }
}
