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
        private static readonly DEStandardLayout s_layout = new();

        [TestCase((byte)0x29, false, false, ExpectedResult = '^')]
        [TestCase((byte)0x2B, false, false, ExpectedResult = '#')]
        [TestCase((byte)0x2B, true, false, ExpectedResult = '\'')]
        [TestCase((byte)0x56, false, false, ExpectedResult = '<')]
        [TestCase((byte)0x56, true, false, ExpectedResult = '>')]
        [TestCase((byte)0x33, false, true, ExpectedResult = ',')]
        [TestCase((byte)0x34, false, true, ExpectedResult = '.')]
        [TestCase((byte)0x35, false, true, ExpectedResult = '-')]
        [TestCase((byte)0x1B, false, true, ExpectedResult = '+')]
        [TestCase((byte)0x33, true, true, ExpectedResult = ';')]
        [TestCase((byte)0x1E, false, true, ExpectedResult = 'A')]
        [TestCase((byte)0x53, false, false, ExpectedResult = '\0')]
        public char WhenKeyPressed_TypesTheCharacterPrintedOnAGermanKey(byte scanCode, bool shift, bool capsLock)
        {
            return s_layout.ConvertScanCode(scanCode, false, shift, false, false, capsLock)!.KeyChar;
        }

        [Test]
        public void WhenAltGr_LessThanKeyTypesPipe()
        {
            Assert.That(s_layout.ConvertScanCode(0x56, true, false, true, false, false)!.KeyChar, Is.EqualTo('|'));
        }

        [Test]
        public void WhenAltGr_FourTypesNothing()
        {
            Assert.That(s_layout.ConvertScanCode(0x05, true, false, true, false, false)!.KeyChar, Is.EqualTo('\0'));
        }

        [Test]
        public void WhenNumLock_NumpadDeleteTypesComma()
        {
            Assert.That(s_layout.ConvertScanCode(0x53, false, false, false, true, false)!.KeyChar, Is.EqualTo(','));
        }
    }
}
