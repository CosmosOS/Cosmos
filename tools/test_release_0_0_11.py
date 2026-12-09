"""Cosmos 0.0.11 static regression tests; not a substitute for a dotnet build."""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[1]

def read(p):
    return (ROOT/p).read_text(encoding='utf-8-sig')

class Release011Tests(unittest.TestCase):
    def test_nullable_method_context_consistent(self):
        name='dotnet/runtime/src/coreclr/nativeaot/System.Private.StackTraceMetadata/src/Internal/StackTraceMetadata/MethodNameFormatter.cs'
        s=read(name)
        for expected in ('private readonly object? _methodContext;', 'SigTypeContext(object typeContext, object? methodContext)',
                         'object? methodContext = null;', 'if (_methodContext is null)', 'return default(Handle);'):
            self.assertIn(expected,s)
        self.assertNotIn('object methodContext = null;',s)

    def test_writable_live_image_and_network_buffers_are_returned_not_copied(self):
        signatures=[
            ('src/Cosmos.Kernel.System/Graphics/Image.cs','int'),
            ('src/Cosmos.Kernel.System/Network/Protocols/EthernetPacket.cs','byte'),
            ('src/Cosmos.Kernel.System/Network/Protocols/Tcp/TcpPacket.cs','byte'),
            ('src/Cosmos.Kernel.System/Network/Protocols/Udp/UdpPacket.cs','byte'),
        ]
        for name,kind in signatures:
            with self.subTest(name=name):
                src=read(name)
                self.assertIn(f'internal {kind}[] RawData', src)
                self.assertIn(f'public {kind}[] GetRawData() => RawData;',src)
                self.assertNotIn(f'public {kind}[] RawData',src)
                self.assertNotIn('GetRawData() => RawData.ToArray()',src)

    def test_explicit_public_api_methods_match_source(self):
        api=read('src/Cosmos.Kernel.System/PublicAPI.Unshipped.txt')
        for entry in (
            'Graphics.Image.GetRawData() -> int[]!',
            'Protocols.EthernetPacket.GetRawData() -> byte[]!',
            'Protocols.Tcp.TcpPacket.GetRawData() -> byte[]!',
            'Protocols.Udp.UdpPacket.GetRawData() -> byte[]!'
        ):
            self.assertIn(entry,api)
        self.assertNotIn('RawData.get ->',api)

    def test_network_option_payloads_are_read_only_snapshots(self):
        dns=read('src/Cosmos.Kernel.System/Network/Protocols/Dns/DnsPacket.cs')
        dhcp=read('src/Cosmos.Kernel.System/Network/Protocols/IPv4/Dhcp/DhcpPacket.cs')
        tcp=read('src/Cosmos.Kernel.System/Network/Protocols/Tcp/TcpPacket.cs')
        self.assertIn('public ReadOnlyMemory<byte>? Address { get; internal set; }',dns)
        self.assertIn('new ReadOnlyMemory<byte>(RawData.AsSpan(index, answer.DataLength).ToArray())', dns)
        self.assertIn('public required ReadOnlyMemory<byte> Data { get; init; }',dhcp)
        self.assertIn('RawData.AsSpan(282 + i + 2, payloadLength).CopyTo(payload);',dhcp)
        self.assertIn('new Address4(option.Data.Span[..4])',dhcp)
        self.assertIn('public ReadOnlyMemory<byte>? Data { get; internal set; }',tcp)
        self.assertIn('option.Data = new ReadOnlyMemory<byte>(payload);',tcp)
        self.assertNotIn('option.Data[j] =',tcp+dhcp)

    def test_public_api_payload_types(self):
        api=read('src/Cosmos.Kernel.System/PublicAPI.Unshipped.txt')
        for s in (
            'Dns.DnsAnswer.Address.get -> System.ReadOnlyMemory<byte>?',
            'Dhcp.DhcpOption.Data.get -> System.ReadOnlyMemory<byte>',
            'Tcp.TcpOption.Data.get -> System.ReadOnlyMemory<byte>?'
        ):
            self.assertIn(s,api)
        for s in ('DnsAnswer.Address.get -> byte[]?', 'DhcpOption.Data.get -> byte[]!', 'TcpOption.Data.get -> byte[]?'):
            self.assertNotIn(s,api)

    def test_all_image_drivers_and_graphics_tests_use_explicit_accessor(self):
        for name in (
            'src/Cosmos.Kernel.Drivers/Pci/Display/VmwareSvga/VmwareSvgaCanvas3D.cs',
            'tests/Kernels/Cosmos.Kernel.Tests.Graphic/Kernel.cs',
            'tests/Kernels/Cosmos.Kernel.Tests.Graphic/Svga3DTests.cs'
        ):
            src=read(name)
            self.assertIn('.GetRawData()',src)
            self.assertNotIn('.RawData',src)

    def test_outside_network_tests_use_buffer_method(self):
        for name in (
            'Dns/DnsPacketTest.cs','IPv6/Icmpv6PacketTest.cs',
            'Tcp/TcpPacketTest.cs','Udp/UdpPacketTest.cs'
        ):
            src=read('tests/Cosmos.Kernel.Tests.System/Network/Protocols/'+name)
            self.assertIn('.GetRawData()',src)
            self.assertNotIn('.RawData',src)

    def test_dns_regression_tests_unwrap_nullable_memory_before_compare(self):
        source=read('tests/Cosmos.Kernel.Tests.System/Network/Protocols/Dns/DnsPacketTest.cs')
        self.assertIn('Address!.Value.Length',source)
        self.assertIn('Address!.Value.ToArray()',source)
        self.assertNotRegex(source,r'\.Address, Is.EqualTo\(new byte\[\]')

    def test_no_new_warning_suppression(self):
        files = [
            'dotnet/runtime/src/coreclr/nativeaot/System.Private.StackTraceMetadata/src/Internal/StackTraceMetadata/MethodNameFormatter.cs',
            'src/Cosmos.Kernel.System/Graphics/Image.cs',
            'src/Cosmos.Kernel.System/Network/Protocols/EthernetPacket.cs',
            'src/Cosmos.Kernel.System/Network/Protocols/Udp/UdpPacket.cs',
            'src/Cosmos.Kernel.System/Network/Protocols/Tcp/TcpPacket.cs',
            'src/Cosmos.Kernel.System/Network/Protocols/Dns/DnsPacket.cs',
            'src/Cosmos.Kernel.System/Network/Protocols/IPv4/Dhcp/DhcpPacket.cs',
        ]
        for name in files:
            with self.subTest(name=name):
                s=read(name)
                self.assertNotIn('#pragma warning disable',s)
                self.assertNotIn('[SuppressMessage(',s)
                self.assertNotIn('<NoWarn>',s)

if __name__=='__main__':unittest.main()
