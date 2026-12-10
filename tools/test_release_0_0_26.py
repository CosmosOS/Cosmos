"""0.0.26 source-contract tests; not a substitute for compilation or QEMU."""
from pathlib import Path
import re
import unittest

SOURCE = (Path(__file__).resolve().parents[1] / 'src/Cosmos.Kernel.Core/Bridge/Interop/libSystemNative.cs').read_text()

def body(name):
    match = re.search(r'\binternal static (?:unsafe )?\w+ '+re.escape(name)+r'\([^\n]*\)\s*\{', SOURCE)
    if match is None:
        raise AssertionError(f'Missing method {name}')
    depth=1
    for i in range(match.end(), len(SOURCE)):
        if SOURCE[i]=='{': depth+=1
        elif SOURCE[i]=='}': depth-=1
        if depth==0: return SOURCE[match.end():i]
    raise AssertionError('Unterminated '+name)

class NativeAddressContract026(unittest.TestCase):
    def test_cpu_sample_avoids_unsigned_multiplication_overflow(self):
        code=body('SystemNative_GetCpuUtilization')
        self.assertIn('double availableCpuTime = (double)(currentTime - lastTime) * SchedulerManager.CpuCount;',code)
        self.assertNotIn('ulong totalElapsed = (currentTime - lastTime) * SchedulerManager.CpuCount;',code)
        self.assertIn('if (availableCpuTime > 0.0',code)

    def test_void_domain_size_query_checks_all_outputs(self):
        code=body('SystemNative_GetDomainSocketSizes')
        self.assertIn('pathOffset == null || pathSize == null || addressSize == null',code)
        self.assertLess(code.index('if (pathOffset'), code.index('*pathOffset ='))

    def test_socket_address_readers_zero_outputs_on_failure(self):
        for name, param, value in [
            ('SystemNative_GetAddressFamily','addressFamily','PalAfUnspec'),
            ('SystemNative_GetPort','port','0'),
            ('SystemNative_GetIPv4Address','address','0'),
            ('SystemNative_GetIPv6Address','scopeId','0')]:
            with self.subTest(name=name):
                code=body(name)
                self.assertIn(f'{param} == null',code)
                self.assertIn(f'*{param} = {value};',code)
                self.assertLess(code.index(f'*{param} = {value};'),code.index('socketAddress == null'))
                self.assertIn('return ErrorEinval;',code)
                self.assertIn('return ErrorEfault;',code)

    def test_address_setters_check_lengths_before_dereference(self):
        for name in ('SystemNative_SetAddressFamily','SystemNative_SetPort','SystemNative_SetIPv4Address'):
            with self.subTest(name=name):
                code=body(name)
                self.assertIn('return ErrorEinval;',code)
                self.assertIn('socketAddress == null',code)
                self.assertLess(code.index('socketAddress == null'),code.index('*(ushort*)socketAddress'))

    def test_abi_exports_and_parameters_unchanged(self):
        expected={'SystemNative_GetAddressFamily':'byte* socketAddress, int socketAddressLen, int* addressFamily',
                  'SystemNative_GetIPv6Address':'byte* socketAddress, int socketAddressLen, byte* address, int addressLen, uint* scopeId',
                  'SystemNative_GetDomainSocketSizes':'int* pathOffset, int* pathSize, int* addressSize'}
        for name, signature in expected.items():
            self.assertIn(f'{name}({signature})',SOURCE)
            self.assertIn(f'EntryPoint = "{name}"',SOURCE)

    def test_no_warning_suppression_added(self):
        self.assertNotIn('#pragma warning disable',SOURCE)
        self.assertNotIn('NoWarn',SOURCE)

if __name__=='__main__': unittest.main()
