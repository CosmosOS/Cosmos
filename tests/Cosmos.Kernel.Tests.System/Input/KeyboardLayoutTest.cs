// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.System.Input;
using Cosmos.Kernel.System.Input.Layouts;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Input;

public class KeyboardLayoutTest
{
    // The code the keyboard drivers report for the keypad divide, written out
    // rather than read from the layout: each driver holds its own copy, so a
    // layout that moved away from it would lose the key.
    private const byte KeypadDivide = 0x61;

    // Every shipped layout, so a new one cannot ship without saying what its right Alt is.
    private static readonly KeyboardLayout[] s_shippedLayouts =
    [
        new USStandardLayout(),
        new FRStandardLayout(),
        new DEStandardLayout(),
        new ESStandardLayout(),
        new GBStandardLayout(),
        new TRStandardLayout(),
        new USDvorakLayout(),
    ];

    // A layout written before the keypad divide had a code of its own: it lists nothing for it.
    private sealed class LegacyLayout : KeyboardLayout
    {
        protected override void InitializeKeys()
        {
            Keys.Add(new KeyMapping(0x1E, 'a', Key.A));
        }
    }

    // A layout that gives the keypad divide one key with Num Lock off and another with it on.
    private sealed class CustomNumDivideLayout : KeyboardLayout
    {
        protected override void InitializeKeys()
        {
            Keys.Add(new KeyMapping(KeypadDivide, '/', Key.A, Key.B));
        }
    }

    [TestFixture]
    public class ConvertScanCode : KeyboardLayoutTest
    {
        [Test]
        public void WhenNumDivideIsNotMapped_ReturnsNumDivideForLegacyLayouts()
        {
            KeyEvent? result = new LegacyLayout().ConvertScanCode(KeypadDivide, false, false, false, false, false);

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Key, Is.EqualTo(Key.NumDivide));
            Assert.That(result.KeyChar, Is.EqualTo('/'));
        }

        // The shipped layouts list the key with no Control column, so it
        // types nothing while Control is held, AltGr included (it converts
        // as Control and Alt). A layout with no entry must behave the same.
        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void WhenNumDivideIsNotMapped_AndControlIsHeld_ResultIsNoCharacter(bool shift, bool alt)
        {
            KeyEvent? result = new LegacyLayout().ConvertScanCode(KeypadDivide, ctrl: true, shift, alt, numLock: false, capsLock: false);

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Key, Is.EqualTo(Key.NumDivide));
            Assert.That(result.KeyChar, Is.EqualTo('\0'));
        }

        [Test]
        public void WhenNumDivideIsMapped_UsesMappingWithoutNumLock()
        {
            KeyEvent? result = new CustomNumDivideLayout().ConvertScanCode(KeypadDivide, false, false, false, false, false);

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Key, Is.EqualTo(Key.A));
        }

        [Test]
        public void WhenNumDivideIsMapped_UsesNumLockMapping()
        {
            KeyEvent? result = new CustomNumDivideLayout().ConvertScanCode(KeypadDivide, false, false, false, true, false);

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Key, Is.EqualTo(Key.B));
        }
    }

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
        [TestCase(typeof(TRStandardLayout), ExpectedResult = true)]
        [TestCase(typeof(USStandardLayout), ExpectedResult = false)]
        [TestCase(typeof(USDvorakLayout), ExpectedResult = false)]
        public bool WhenRightAlt_LayoutsWithAThirdLevelMapItToAltGr(Type layoutType)
        {
            KeyboardLayout layout = (KeyboardLayout)Activator.CreateInstance(layoutType)!;

            return layout.ScanCodeMatchesKey(KeyboardLayout.RightAltScanCode, Key.AltGr);
        }
    }
}
