"""Cosmos 0.0.27 — static tests for NativeAOT socket address ABI completeness.

Tests read the bundled upstream P/Invoke contract rather than guessing the
argument order. They are source-contract tests, not Windows compile / QEMU tests.
"""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[1]
CORE = (ROOT / 'src/Cosmos.Kernel.Core/Bridge/Interop/libSystemNative.cs').read_text(encoding='utf-8-sig')
PAL = (ROOT / 'dotnet/runtime/src/libraries/Common/src/Interop/Unix/System.Native/Interop.SocketAddress.cs').read_text(encoding='utf-8-sig')

def method(name):
    match = re.search(r'\binternal static (?:unsafe )?int '+re.escape(name)+r'\([^\n]*\)\s*\{', CORE)
    assert match is not None, f'Missing implementation of {name}'
    beginning = match.end()
    depth = 1
    for i in range(beginning, len(CORE)):
        if CORE[i] == '{': depth += 1
        elif CORE[i] == '}':
            depth -= 1
            if depth == 0: return CORE[beginning:i]
    raise AssertionError(f'Unbalanced method {name}')

class SocketAddressNativeAotAbi027(unittest.TestCase):
    def test_all_upstream_socket_address_imports_have_native_exports(self):
        names = re.findall(r'EntryPoint = "(SystemNative_[a-zA-Z0-9]+)"', PAL)
        self.assertGreaterEqual(len(names), 8)
        for name in names:
            with self.subTest(name=name):
                self.assertIn(f'[UnmanagedCallersOnly(EntryPoint = "{name}")]', CORE)

    def test_ipv6_setter_has_exact_upstream_signature(self):
        self.assertIn('internal static unsafe partial Error SetIPv6Address(byte* socketAddress, int socketAddressLen, byte* address, int addressLen, uint scopeId);', PAL)
        self.assertIn('internal static int SystemNative_SetIPv6Address(byte* socketAddress, int socketAddressLen, byte* address, int addressLen, uint scopeId)', CORE)
        self.assertEqual(CORE.count('EntryPoint = "SystemNative_SetIPv6Address"'), 1)

    def test_ipv6_setter_checks_both_buffer_lengths_before_pointers(self):
        body = method('SystemNative_SetIPv6Address')
        self.assertIn('socketAddressLen < SockaddrIn6Size || addressLen < 16', body)
        self.assertIn('socketAddress == null || address == null', body)
        self.assertLess(body.index('socketAddressLen < SockaddrIn6Size'), body.index('socketAddress == null'))
        self.assertLess(body.index('socketAddress == null'), body.index('*(ushort*)socketAddress'))
        self.assertIn('return ErrorEinval;', body)
        self.assertIn('return ErrorEfault;', body)

    def test_ipv6_setter_matches_getter_layout(self):
        setter = method('SystemNative_SetIPv6Address')
        getter = method('SystemNative_GetIPv6Address')
        self.assertIn('*(ushort*)socketAddress = LinuxAfInet6;', setter)
        self.assertIn('socketAddress[8 + i] = address[i];', setter)
        self.assertIn('*(uint*)(socketAddress + 24) = scopeId;', setter)
        self.assertIn('address[i] = socketAddress[8 + i];', getter)
        self.assertIn('*scopeId = *(uint*)(socketAddress + 24);', getter)
        self.assertIn('return ErrorSuccess;', setter)
        self.assertIn('return ErrorSuccess;', getter)

    def test_ipv6_setter_does_not_clobber_port_or_flow_information(self):
        setter = method('SystemNative_SetIPv6Address')
        self.assertNotIn('socketAddress[2]', setter)
        self.assertNotIn('socketAddress[3]', setter)
        self.assertNotIn('socketAddress[4]', setter)
        self.assertNotIn('socketAddress[5]', setter)
        self.assertNotIn('socketAddress[6]', setter)
        self.assertNotIn('socketAddress[7]', setter)

    def test_no_suppression_or_fake_success(self):
        setter = method('SystemNative_SetIPv6Address')
        for disallowed in ('#pragma warning disable', 'SuppressMessage', 'NoWarn'):
            self.assertNotIn(disallowed, setter)
        self.assertIn('for (int i = 0; i < 16; i++)', setter)

if __name__ == '__main__': unittest.main()
