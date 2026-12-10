"""Cosmos 0.0.30: static checks for the optional native IPv4 UDP bridge.

These checks validate wiring and ABI shape; only a Windows build and a QEMU
network test can establish runtime correctness.
"""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[1]
CORE = (ROOT/'src/Cosmos.Kernel.Core/Bridge/Interop/libSystemNative.cs').read_text()
REGISTRY = (ROOT/'src/Cosmos.Kernel.Core/Bridge/Interop/NativeSocketDescriptors.cs').read_text()
UDP = (ROOT/'src/Cosmos.Kernel.System/Network/NativeUdpSocketBackend.cs').read_text()
INIT = (ROOT/'src/Cosmos.Kernel.System/Internal/Runtime/CompilerHelpers/LibraryInitializer.cs').read_text()
PAL = ROOT/'dotnet/runtime/src/libraries/Common/src/Interop/Unix/System.Native'
ERRORS = (ROOT/'dotnet/runtime/src/libraries/Common/src/Interop/Unix/Interop.Errors.cs').read_text()


def body(name):
    pat=r'\[UnmanagedCallersOnly\(EntryPoint = "'+re.escape(name)+r'"\)\]\s*internal static (?:unsafe )?int '+re.escape(name)+r'\([^\n]*\)\s*\{'
    m=re.search(pat,CORE)
    assert m, 'Missing export or body: '+name
    depth=1
    for i in range(m.end(), len(CORE)):
        if CORE[i]=='{': depth+=1
        if CORE[i]=='}':
            depth-=1
            if depth==0:return CORE[m.end():i]
    raise AssertionError('Unterminated: '+name)


class NativeUdpBridge030(unittest.TestCase):
    def test_core_is_independent_from_system(self):
        self.assertNotIn('using Cosmos.Kernel.System',REGISTRY)
        self.assertIn('interface INativeDatagramSocketFactory',REGISTRY)
        self.assertIn('interface INativeDatagramSocket',REGISTRY)
        self.assertIn('class NativeUdpSocketBackend : INativeDatagramSocketFactory',UDP)
        self.assertIn('using Cosmos.Kernel.Core.Bridge.Interop;',UDP)

    def test_registration_is_optional_and_follows_network_initialisation(self):
        self.assertIn('if (NetworkManager.IsEnabled)',INIT)
        self.assertLess(INIT.index('NetworkManager.Initialize();'),INIT.index('NativeSocketDescriptors.RegisterFactory(new NativeUdpSocketBackend());'))
        self.assertIn('if (s_factory is null)', REGISTRY)
        self.assertIn('return NotSupported;',REGISTRY)

    def test_socket_creation_only_supports_ipv4_udp_and_unset_out_is_negative(self):
        b=body('SystemNative_Socket')
        for f in ['*socket = -1;', 'addressFamily != PalAfInet', 'socketType != 2', 'protocolType != 17','NativeSocketDescriptors.Open(out nint descriptor)', '*socket = descriptor;']:
            self.assertIn(f,b)
        self.assertIn('return ErrorEafnosupport;',b)
        self.assertIn('socket?.Dispose();',REGISTRY)
        self.assertIn('s_entries.Add(descriptor, new Entry(socket));',REGISTRY)

    def test_descriptor_allocation_and_close_own_socket_lifetime(self):
        self.assertIn('private static nint s_nextDescriptor = 0x10000;',REGISTRY)
        self.assertIn('s_entries.ContainsKey(s_nextDescriptor)',REGISTRY)
        self.assertIn('descriptor = s_nextDescriptor++;',REGISTRY)
        self.assertIn('s_entries.Remove(descriptor, out Entry? entry)',REGISTRY)
        self.assertIn('entry.Socket.Dispose();',REGISTRY)
        self.assertIn('lock (s_gate)', REGISTRY)
        self.assertIn('return NativeSocketDescriptors.Close(fd) == ErrorSuccess ? 0 : -1;',body('SystemNative_Close'))
        self.assertIn('EntryPoint = "SystemNative_Close"',CORE)
        self.assertIn('EntryPoint = "SystemNative_Close"',(PAL/'Interop.Close.cs').read_text())

    def test_address_parsing_checks_bounds_and_network_order(self):
        self.assertIn('length < SockaddrInSize',CORE)
        self.assertIn('*(ushort*)bytes != LinuxAfInet',CORE)
        self.assertIn('port = (ushort)((bytes[2] << 8) | bytes[3]);',CORE)
        self.assertIn('address = ((uint)bytes[4] << 24)',CORE)
        self.assertIn('bytes[2] = (byte)(port >> 8);',CORE)
        self.assertIn('bytes[7] = (byte)address;',CORE)
        self.assertIn('socketProtocolType != 0 && socketProtocolType != 17',body('SystemNative_Bind'))

    def test_send_receive_do_not_expose_native_pointers_to_system(self):
        for method,name in [('SystemNative_Send','sent'),('SystemNative_Receive','received')]:
            b=body(method)
            self.assertIn(name+' == null',b)
            self.assertIn('*'+name+' = 0;',b)
            self.assertIn('bufferLen < 0',b)
            self.assertIn('bufferLen > 0 && buffer == null',b)
            self.assertIn('flags != 0',b)
            self.assertIn('NativeSocketDescriptors.'+('Send' if method.endswith('Send') else 'Receive'),b)
        self.assertNotIn('unsafe', UDP)
        self.assertIn('ReadOnlySpan<byte> data',UDP)
        self.assertIn('Span<byte> buffer',UDP)

    def test_bytes_available_are_read_from_real_udp_receive_queue(self):
        self.assertIn('GetBytesAvailable(out int available)', REGISTRY)
        self.assertIn('entry.Socket.GetBytesAvailable(out available)', REGISTRY)
        self.assertIn('NativeSocketDescriptors.GetBytesAvailable(socket, out int count)',body('SystemNative_GetBytesAvailable'))
        self.assertIn('foreach (UdpPacket packet in _client._rxBuffer)',UDP)
        self.assertIn('available = packet.UdpDataLength;',UDP)
        self.assertIn('using (NetworkStackLock.Enter())', UDP)

    def test_udp_has_real_bind_connect_and_send(self):
        for token in ['UdpClient.GetDynamicPort()', 'UdpClient.GetClient(port)', 'new UdpClient(port)',
                      'new Address4(remoteAddress)', '_client.Send(data.ToArray());',
                      'NativeSocketDescriptors.NetworkUnreachable', '_client?.Dispose();']:
            self.assertIn(token,UDP)
        self.assertIn('return NativeSocketDescriptors.AddressNotAvailable;',UDP)
        self.assertIn('return NativeSocketDescriptors.AddressInUse;',UDP)
        self.assertIn('return NativeSocketDescriptors.MessageTooLong;',UDP)
        self.assertIn('source.Address is not Address4 ip || ip.Segment1 != _remoteAddress',UDP)

    def test_receive_dequeues_once_without_busy_wait(self):
        self.assertIn('_client.Receive(ref source, timeoutMs: 0);',UDP)
        self.assertIn('return NativeSocketDescriptors.Again;',UDP)
        self.assertIn('received = Math.Min(packet.Length, buffer.Length);',UDP)
        self.assertIn('packet.AsSpan(0, received).CopyTo(buffer);',UDP)
        self.assertNotIn('Thread.Sleep(',UDP)

    def test_blocking_mode_is_not_falsely_supported(self):
        self.assertIn('value = 1;',REGISTRY)
        self.assertIn('return value == 1 ? Success : NotSupported;',REGISTRY)
        self.assertIn('NativeSocketDescriptors.SetIsNonBlocking(fd, isNonBlocking)',CORE)

    def test_socket_flags_and_unregistered_handles_do_not_report_success(self):
        for name in ['SystemNative_Send','SystemNative_Receive']:
            b=body(name)
            self.assertIn('!NativeSocketDescriptors.Contains(socket)',b)
            self.assertIn('return ErrorEbadf;',b)
            self.assertIn('return ErrorEnotsup;',b)
        for name in ['SystemNative_Listen','SystemNative_Accept','SystemNative_Shutdown']:
            self.assertIn('NativeSocketUnavailable(socket)',body(name))
        self.assertIn('return ErrorEnotsup;',body('SystemNative_CreateSocketEventPort'))

    def test_pinvoke_signatures_preserved(self):
        entries={'SystemNative_Socket':'Interop.Socket.cs','SystemNative_Bind':'Interop.Bind.cs',
                 'SystemNative_Connect':'Interop.Connect.cs','SystemNative_Send':'Interop.Send.cs',
                 'SystemNative_Receive':'Interop.Receive.cs','SystemNative_GetSockName':'Interop.GetSockName.cs',
                 'SystemNative_GetPeerName':'Interop.GetPeerName.cs'}
        for symbol,source in entries.items():
            with self.subTest(symbol=symbol):
                self.assertEqual(CORE.count('EntryPoint = "'+symbol+'"'),1)
                self.assertIn('EntryPoint = "'+symbol+'"',(PAL/source).read_text())
        self.assertIn('EAGAIN           = 0x10006',ERRORS)
        self.assertIn('internal const int Again = 0x10006;',REGISTRY)

    def test_no_compiler_warning_suppression_or_disk_mutations(self):
        for text in [CORE,REGISTRY,UDP,INIT]:
            self.assertNotIn('#pragma warning disable',text)
            self.assertNotIn('[SuppressMessage(',text)
        for text in [REGISTRY,UDP]:
            self.assertNotIn('DiskManager',text)
            self.assertNotIn('FileSystem',text)


if __name__=='__main__':unittest.main()
