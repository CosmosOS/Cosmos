// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.System.Input;
using Cosmos.Kernel.System.Input.Layouts;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Input;

public class KeyboardLayoutTest
{
    // Every shipped layout, so a new one cannot ship without saying what its right Alt is.
    private static readonly KeyboardLayout[] s_shippedLayouts =
    [
        new USStandardLayout(),
        new FRStandardLayout(),
        new DEStandardLayout(),
        new ESStandardLayout(),
        new GBStandardLayout(),
        new ITStandardLayout(),
        new TRStandardLayout(),
        new USDvorakLayout(),
    ];

    [TestFixture]
    public class ScanCodeMatchesKey : KeyboardLayoutTest
    {
        [TestCaseSource(nameof(s_shippedLayouts))]
        public void WhenRightAlt_EveryShippedLayoutMapsItToAltGrOrRAlt(KeyboardLayout layout)
        {
            bool altGr = layout.ScanCodeMatchesKey(KeyboardLayout.RightAltScanCode, Key.AltGr);
            bool rAlt = layout.ScanCodeMatchesKey(KeyboardLayout.RightAltScanCode, Key.RAlt);

            Assert.That(altGr ^ rAlt, Is.True, $"{layout.GetType().Name} maps the right Alt to {(altGr ? "AltGr" : "RAlt")} {(altGr == rAlt ? "and the other" : "")}");
        }

        [TestCase(typeof(DEStandardLayout), ExpectedResult = true)]
        [TestCase(typeof(ESStandardLayout), ExpectedResult = true)]
        [TestCase(typeof(ITStandardLayout), ExpectedResult = true)]
        [TestCase(typeof(TRStandardLayout), ExpectedResult = true)]
        [TestCase(typeof(USStandardLayout), ExpectedResult = false)]
        [TestCase(typeof(USDvorakLayout), ExpectedResult = false)]
        public bool WhenRightAlt_LayoutsWithAThirdLevelMapItToAltGr(Type layoutType)
        {
            KeyboardLayout layout = (KeyboardLayout)Activator.CreateInstance(layoutType)!;

            return layout.ScanCodeMatchesKey(KeyboardLayout.RightAltScanCode, Key.AltGr);
        }
    }

    [TestFixture]
    public class NumpadDivide : KeyboardLayoutTest
    {
        // The key produces the same / whatever the layout and the two modifier
        // states that change a keypad key's meaning, so a layout that gives one
        // of its own keys the bare code cannot hide it.
        [TestCaseSource(nameof(s_shippedLayouts))]
        public void WhenNumpadDivide_EveryShippedLayoutReportsSlash(KeyboardLayout layout)
        {
            KeyEvent plain = Convert(layout, shift: false, numLock: false);
            KeyEvent shifted = Convert(layout, shift: true, numLock: false);
            KeyEvent numLocked = Convert(layout, shift: false, numLock: true);

            Assert.That(plain.KeyChar, Is.EqualTo('/'), $"{layout.GetType().Name} maps the keypad divide to '{plain.KeyChar}'");
            Assert.That(shifted.KeyChar, Is.EqualTo('/'), $"{layout.GetType().Name} maps Shift to '{shifted.KeyChar}'");
            Assert.That(numLocked.KeyChar, Is.EqualTo('/'), $"{layout.GetType().Name} maps Num Lock to '{numLocked.KeyChar}'");
            Assert.That(plain.Key, Is.EqualTo(Key.NumDivide));
        }

        private static KeyEvent Convert(KeyboardLayout layout, bool shift, bool numLock)
        {
            KeyEvent? keyEvent = layout.ConvertScanCode(
                KeyboardLayout.NumpadDivideScanCode,
                ctrl: false,
                shift: shift,
                alt: false,
                numLock: numLock,
                capsLock: false);

            return keyEvent ?? throw new AssertionException($"{layout.GetType().Name} did not convert the keypad divide");
        }
    }
}
