"""Cosmos 0.0.31: source-level tests for the optional TCP client bridge.

These tests check signature preservation, transport isolation, nonblocking state,
close/port semantics, and safety checks. They do not substitute for Windows
compilation or QEMU packet testing.
"""
from pathlib import Path
import re
import unittest

ROOT=Path(__file__).resolve().parents[1]
CORE=(ROOT/'src/Cosmos.Kernel.Core/Bridge/Interop/libSystemNative.cs').read_text()
REG=(ROOT/'src/Cosmos.Kernel.Core/Bridge/Interop/NativeTcpSocketDescriptors.cs').read_text()
UDP_REG=(ROOT/'src/Cosmos.Kernel.Core/Bridge/Interop/NativeSocketDescriptors.cs').read_text()
TCP=(ROOT/'src/Cosmos.Kernel.System/Network/NativeTcpSocketBackend.cs').read_text()
INIT=(ROOT/'src/Cosmos.Kernel.System/Internal/Runtime/CompilerHelpers/LibraryInitializer.cs').read_text()
PAL=ROOT/'dotnet/runtime/src/libraries/Common/src/Interop/Unix/System.Native'

def body(name):
    m=re.search(r'\[UnmanagedCallersOnly\(EntryPoint = "'+re.escape(name)+r'"\)\]\s*internal static int '+re.escape(name)+r'\([^\n]*\)\s*\{',CORE)
    if not m:raise AssertionError('Missing entry point '+name)
    depth=1
    for i in range(m.end(),len(CORE)):
        if CORE[i]=='{':depth+=1
        elif CORE[i]=='}':
            depth-=1
            if depth==0:return CORE[m.end():i]
    raise AssertionError('Unclosed entry point '+name)

class NativeTcpClient031(unittest.TestCase):
    def test_network_service_registration_is_optional(self):
        self.assertIn('if (NetworkManager.IsEnabled)',INIT)
        self.assertLess(INIT.index('NetworkManager.Initialize();'),INIT.index('NativeTcpSocketDescriptors.RegisterFactory(new NativeTcpSocketBackend());'))
        self.assertIn('if (s_factory is null)',REG)
        self.assertNotIn('using Cosmos.Kernel.System',REG)
        self.assertIn('class NativeTcpSocketBackend : INativeTcpSocketFactory',TCP)

    def test_tcp_socket_creation_and_udp_fallback(self):
        b=body('SystemNative_Socket')
        self.assertIn('socketType == 1',b)
        self.assertIn('protocolType == 6',b)
        self.assertIn('NativeTcpSocketDescriptors.Open(out nint tcpDescriptor)',b)
        self.assertIn('socketType != 2',b)
        self.assertIn('NativeSocketDescriptors.Open(out nint descriptor)',b)
        self.assertIn('*socket = -1;',b)
        self.assertIn('s_nextDescriptor = 0x20000000',REG)
        self.assertIn('s_nextDescriptor >= 0x20000000',UDP_REG)

    def test_bind_separates_udp_and_tcp_protocol_validation(self):
        b=body('SystemNative_Bind')
        self.assertIn('socketProtocolType != 0 && socketProtocolType != 6',b)
        self.assertIn('socketProtocolType != 0 && socketProtocolType != 17',b)
        self.assertIn('NativeTcpSocketDescriptors.Bind(socket, tcpAddress, tcpPort)',b)
        self.assertIn('TryReadIPv4Address(socketAddress, socketAddressLen',b)
        self.assertIn('s_reservedPorts.Add(chosen)',TCP)
        self.assertIn('s_reservedPorts.Remove(_localPort)',TCP)
        self.assertIn('AddressNotAvailable',TCP)

    def test_connect_starts_syn_and_does_not_poll(self):
        b=body('SystemNative_Connect')
        self.assertIn('NativeTcpSocketDescriptors.Connect(socket, address, port)',b)
        self.assertIn('connection.Status = Status.SYN_SENT;',TCP)
        self.assertIn('connection.SendEmptyPacket(TcpFlags.SYN);',TCP)
        self.assertIn('NativeSocketDescriptors.InProgress',TCP)
        self.assertIn('Status.ESTABLISHED => NativeSocketDescriptors.Success',TCP)
        self.assertNotIn('WaitStatus(',TCP)
        self.assertNotIn('Thread.Sleep(',TCP)
        self.assertIn('if (configured is null) { return NativeSocketDescriptors.NetworkUnreachable; }',TCP)

    def test_native_send_uses_tcp_window_and_one_segment(self):
        b=body('SystemNative_Send')
        self.assertIn('NativeTcpSocketDescriptors.Send(socket',b)
        self.assertIn('NativeSocketDescriptors.Send(socket',b)
        self.assertIn('outstanding >= connection.TCB.SndWnd',TCP)
        self.assertIn('Math.Min(536u',TCP)
        self.assertIn('connection.TCB.SndNxt += (uint)count;',TCP)
        self.assertIn('(ushort)connection.TCB.RcvWnd, 0, payload)',TCP)
        self.assertIn('NetworkStack.Update();',TCP)
        self.assertIn('Status.ESTABLISHED',TCP)
        self.assertIn('return NativeSocketDescriptors.NotConnected;',TCP)

    def test_recv_and_available_do_not_spin(self):
        b=body('SystemNative_Receive')
        self.assertIn('NativeTcpSocketDescriptors.Receive(socket',b)
        self.assertIn('NativeSocketDescriptors.Receive(socket',b)
        self.assertIn('connection.ReadData(buffer);',TCP)
        self.assertIn('if (buffer.Length == 0) { return NativeSocketDescriptors.Success; }',TCP)
        self.assertIn('return NativeSocketDescriptors.Again;',TCP)
        self.assertIn('available = _connection?.DataLength ?? 0;',TCP)
        self.assertIn('connection.Status is Status.CLOSE_WAIT',TCP)

    def test_out_parameters_and_native_pointer_validation_remain(self):
        for name,parameter in [('SystemNative_Send','sent'),('SystemNative_Receive','received')]:
            b=body(name)
            self.assertIn(parameter+' == null',b)
            self.assertIn('*'+parameter+' = 0;',b)
            self.assertIn('bufferLen < 0',b)
            self.assertIn('bufferLen > 0 && buffer == null',b)
            self.assertIn('flags != 0',b)
        self.assertNotIn('unsafe',TCP)
        self.assertIn('Span<byte> buffer',TCP)
        self.assertIn('ReadOnlySpan<byte> data',TCP)

    def test_getsockname_getpeername_and_socket_type(self):
        self.assertIn('NativeTcpSocketDescriptors.GetAddress(socket, peer',CORE)
        self.assertIn('NativeTcpSocketDescriptors.Contains(socket)',body('SystemNative_GetSockName'))
        self.assertIn('NativeTcpSocketDescriptors.Contains(socket)',body('SystemNative_GetPeerName'))
        b=body('SystemNative_GetSocketType')
        self.assertIn('*socketType = 1;',b)
        self.assertIn('*protocolType = 6;',b)
        self.assertIn('*socketType = 2;',b)
        self.assertIn('*protocolType = 17;',b)

    def test_socket_error_tracks_handshake(self):
        b=body('SystemNative_GetSocketErrorOption')
        self.assertIn('NativeTcpSocketDescriptors.GetConnectionError',b)
        self.assertIn('*socketError = currentError;',b)
        self.assertIn('error = NativeSocketDescriptors.InProgress;',TCP)
        self.assertIn('error = NativeSocketDescriptors.ConnectionRefused;',TCP)

    def test_close_and_fcntl_are_independent_of_udp(self):
        b=body('SystemNative_Close')
        self.assertIn('NativeTcpSocketDescriptors.Close(fd)',b)
        self.assertIn('NativeSocketDescriptors.Close(fd)',b)
        self.assertIn('s_entries.Remove(descriptor, out Entry? entry)',REG)
        self.assertIn('entry.Socket.Dispose();',REG)
        self.assertIn('connection.Detached = true;',TCP)
        self.assertIn('TcpConnection.RemoveConnection(connection);',TCP)
        for name,api in [('SystemNative_FcntlSetIsNonBlocking','NativeTcpSocketDescriptors.SetIsNonBlocking'),
                         ('SystemNative_FcntlGetIsNonBlocking','NativeTcpSocketDescriptors.GetIsNonBlocking'),
                         ('SystemNative_FcntlGetFD','NativeTcpSocketDescriptors.GetDescriptorFlags'),
                         ('SystemNative_FcntlSetFD','NativeTcpSocketDescriptors.SetDescriptorFlags')]:
            self.assertIn(api,body(name))
        self.assertIn('return value == 1 ? NativeSocketDescriptors.Success : NativeSocketDescriptors.NotSupported;',REG)

    def test_unsupported_tcp_server_and_event_paths_still_fail(self):
        for name in ['SystemNative_Listen','SystemNative_Accept','SystemNative_Shutdown']:
            self.assertIn('return NativeSocketUnavailable(socket);',body(name))
        self.assertIn('return ErrorEnotsup;',body('SystemNative_CreateSocketEventPort'))
        self.assertNotIn('INativeTcpListener',REG)

    def test_pinvoke_abi_kept(self):
        export_files={'SystemNative_Socket':'Interop.Socket.cs','SystemNative_Connect':'Interop.Connect.cs',
                      'SystemNative_Send':'Interop.Send.cs','SystemNative_Receive':'Interop.Receive.cs',
                      'SystemNative_Bind':'Interop.Bind.cs','SystemNative_GetSockName':'Interop.GetSockName.cs',
                      'SystemNative_GetPeerName':'Interop.GetPeerName.cs'}
        for sym,filename in export_files.items():
            with self.subTest(sym=sym):
                self.assertEqual(CORE.count('EntryPoint = "'+sym+'"'),1)
                self.assertIn('EntryPoint = "'+sym+'"',(PAL/filename).read_text())
        errors=(ROOT/'dotnet/runtime/src/libraries/Common/src/Interop/Unix/Interop.Errors.cs').read_text()
        self.assertIn('EINPROGRESS      = 0x1001A',errors)
        self.assertIn('ECONNREFUSED     = 0x1000E',errors)
        self.assertIn('InProgress = 0x1001A',UDP_REG)

    def test_no_warning_suppression_or_drive_changes(self):
        for text in [CORE,REG,TCP,UDP_REG,INIT]:
            self.assertNotIn('#pragma warning disable',text)
            self.assertNotIn('[SuppressMessage(',text)
        for text in [REG,TCP,UDP_REG]:
            self.assertNotIn('DiskManager',text)
            self.assertNotIn('FileSystem',text)

if __name__=='__main__':unittest.main()
