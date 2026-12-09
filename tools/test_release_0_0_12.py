"""0.0.12 compile-site contract regression tests (source checks only)."""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[1]

def read(path):
    return (ROOT / path).read_text(encoding='utf-8-sig')

class Release012Tests(unittest.TestCase):
    DNS = 'src/Cosmos.Kernel.System/Network/DnsClient.cs'
    DNS_PACKET = 'src/Cosmos.Kernel.System/Network/Protocols/Dns/DnsPacket.cs'

    def test_ipv4_address_constructed_from_non_nullable_span(self):
        source = read(self.DNS)
        self.assertRegex(source,
            r'if \(record\.Type == DnsRecordType\.A && record\.Address is \{ Length: 4 \} ipv4Data\)'
            r'\s*\{\s*results\.Add\(new Address4\(ipv4Data\.Span\)\);')

    def test_ipv6_address_constructed_from_non_nullable_span(self):
        source = read(self.DNS)
        self.assertRegex(source,
            r'else if \(record\.Type == DnsRecordType\.AAAA && record\.Address is \{ Length: 16 \} ipv6Data\)'
            r'\s*\{\s*results\.Add\(new Address6\(ipv6Data\.Span\)\);')

    def test_dns_answer_contract_remains_read_only_nullable_memory(self):
        self.assertIn('public ReadOnlyMemory<byte>? Address { get; internal set; }', read(self.DNS_PACKET))
        self.assertIn('Dns.DnsAnswer.Address.get -> System.ReadOnlyMemory<byte>?',
                      read('src/Cosmos.Kernel.System/PublicAPI.Unshipped.txt'))
        self.assertIn('public Address4(ReadOnlySpan<byte> buffer)',
                      read('src/Cosmos.Kernel.System/Network/Address4.cs'))
        self.assertIn('public Address6(ReadOnlySpan<byte> buffer)',
                      read('src/Cosmos.Kernel.System/Network/Address6.cs'))

    def test_no_legacy_nullable_byte_array_constructor_calls(self):
        src = read(self.DNS)
        self.assertNotRegex(src, r'new Address[46]\(record\.Address\s*,\s*0\)')
        self.assertNotIn('record.Address.Value.ToArray()', src)

    def test_no_diagnostic_suppression_introduced(self):
        src = read(self.DNS)
        for forbidden in ('#pragma warning disable', '[SuppressMessage(', '<NoWarn>'):
            self.assertNotIn(forbidden, src)

    def test_previous_011_regression_suite_still_present(self):
        self.assertTrue((ROOT/'tools/test_release_0_0_11.py').is_file())

if __name__=='__main__':
    unittest.main()
