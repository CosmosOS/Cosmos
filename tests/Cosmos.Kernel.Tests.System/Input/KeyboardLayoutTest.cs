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

    [TestFixture]
    public class GermanLayout : KeyboardLayoutTest
    {
        [TestCase((byte)0x2B, Key.Backslash, '#', '\'')]
        [TestCase((byte)0x56, Key.OEM102, '<', '>')]
        [TestCase((byte)0x1B, Key.RBracket, '+', '*')]
        [TestCase((byte)0x33, Key.Comma, ',', ';')]
        [TestCase((byte)0x34, Key.Period, '.', ':')]
        [TestCase((byte)0x35, Key.Slash, '-', '_')]
        public void Punctuation_IsUnaffectedByCapsLockAndNumLock(byte scanCode, Key key, char normal, char shifted)
        {
            DEStandardLayout layout = new();

            AssertMapping(layout, scanCode, key, normal);
            AssertMapping(layout, scanCode, key, shifted, shift: true);
            AssertMapping(layout, scanCode, key, normal, capsLock: true);
            AssertMapping(layout, scanCode, key, shifted, shift: true, capsLock: true);
            AssertMapping(layout, scanCode, key, normal, numLock: true);
            AssertMapping(layout, scanCode, key, shifted, shift: true, numLock: true);
            AssertMapping(layout, scanCode, key, normal, numLock: true, capsLock: true);
            AssertMapping(layout, scanCode, key, shifted, shift: true, numLock: true, capsLock: true);
        }

        [Test]
        public void CaretAndDegree_RetainTheirOwnScanCode()
        {
            DEStandardLayout layout = new();

            AssertMapping(layout, 0x29, Key.Backquote, '^');
            AssertMapping(layout, 0x29, Key.Backquote, '°', shift: true);
            AssertMapping(layout, 0x29, Key.Backquote, '^', capsLock: true);
            AssertMapping(layout, 0x29, Key.Backquote, '°', shift: true, capsLock: true);
        }

        [TestCase((byte)0x1E, Key.A, 'a', 'A')]
        [TestCase((byte)0x1A, Key.LBracket, 'ü', 'Ü')]
        [TestCase((byte)0x27, Key.Semicolon, 'ö', 'Ö')]
        [TestCase((byte)0x28, Key.Apostrophe, 'ä', 'Ä')]
        public void Letters_StillRespectCapsLock(byte scanCode, Key key, char lower, char upper)
        {
            DEStandardLayout layout = new();

            AssertMapping(layout, scanCode, key, lower);
            AssertMapping(layout, scanCode, key, upper, shift: true);
            AssertMapping(layout, scanCode, key, upper, capsLock: true);
            AssertMapping(layout, scanCode, key, lower, shift: true, capsLock: true);
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void AltGr_IsoKeyTypesPipeAndFourTypesNothing(bool shift, bool capsLock)
        {
            DEStandardLayout layout = new();

            // KeyboardManager represents AltGr as Control + Alt.
            AssertMapping(layout, 0x56, Key.OEM102, '|', shift: shift, capsLock: capsLock, altGr: true);
            AssertMapping(layout, 0x05, Key.D4, '\0', shift: shift, capsLock: capsLock, altGr: true);
        }

        [Test]
        public void AltGr_OtherGermanMappingsStillWork()
        {
            DEStandardLayout layout = new();

            AssertMapping(layout, 0x10, Key.Q, '@', altGr: true);
            AssertMapping(layout, 0x12, Key.E, '€', altGr: true);
            AssertMapping(layout, 0x1B, Key.RBracket, '~', altGr: true);
        }

        [Test]
        public void DeleteAndNumpadComma_RespectNumLock()
        {
            DEStandardLayout layout = new();

            AssertMapping(layout, 0x53, Key.Delete, '\0');
            AssertMapping(layout, 0x53, Key.Delete, '\0', shift: true);
            AssertMapping(layout, 0x53, Key.Delete, '\0', capsLock: true);
            AssertMapping(layout, 0x53, Key.Delete, '\0', shift: true, capsLock: true);
            AssertMapping(layout, 0x53, Key.NumPeriod, ',', numLock: true);
        }

        private static void AssertMapping(DEStandardLayout layout, byte scanCode, Key key, char character,
            bool shift = false, bool numLock = false, bool capsLock = false, bool altGr = false)
        {
            KeyEvent? result = layout.ConvertScanCode(scanCode, ctrl: altGr, shift: shift, alt: altGr,
                numLock: numLock, capsLock: capsLock);

            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Key, Is.EqualTo(key));
            Assert.That(result.KeyChar, Is.EqualTo(character));
        }
    }
}
