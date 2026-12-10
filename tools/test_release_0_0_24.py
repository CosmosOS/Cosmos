"""0.0.24: verifies the CS0104 repair does not alter NativeAOT exports."""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[1]
BOXING = ROOT / 'src/Cosmos.Kernel.Core/Runtime/Boxing.cs'

class Cosmos024BoxingContracts(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.source = BOXING.read_text(encoding='utf-8-sig')

    def test_cosmos_exception_id_fully_qualified(self):
        self.assertIn('global::Cosmos.Kernel.Core.Runtime.ExceptionHandling.ExceptionIDs.NullReference',self.source)

    def test_no_unqualified_ambiguous_exception_ids(self):
        self.assertNotRegex(self.source,r'(?<![\w.])ExceptionIDs\.NullReference')

    def test_rhunbox2_signature_is_stable(self):
        self.assertIn('[RuntimeExport("RhUnbox2")]',self.source)
        self.assertRegex(self.source, r'public static unsafe byte\* RhUnbox2\(MethodTable\* pUnboxToEEType, void\* obj\)')

    def test_unboxing_checks_remain(self):
        self.assertIn('if (obj == null)',self.source)
        self.assertIn('if (actualType->ElementType != pUnboxToEEType->ElementType)',self.source)
        self.assertIn('throw new InvalidCastException();',self.source)

    def test_no_suppression(self):
        for marker in ('#pragma warning disable', 'SuppressMessage', 'NoWarn'):
            self.assertNotIn(marker,self.source)

if __name__ == '__main__': unittest.main()
