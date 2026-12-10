"""Cosmos 0.0.29: verify the NativeAOT socket ABI against bundled .NET source.

These are static contract checks; they don't compile a Windows native image.
"""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[1]
CORE = (ROOT/'src/Cosmos.Kernel.Core/Bridge/Interop/libSystemNative.cs').read_text(encoding='utf-8-sig')
PAL = ROOT/'dotnet/runtime/src/libraries/Common/src/Interop/Unix/System.Native'

NEW_EXPORTS = {
    'SystemNative_Bind': ('Interop.Bind.cs', 'nint socket, int socketProtocolType, byte* socketAddress, int socketAddressLen'),
    'SystemNative_Listen': ('Interop.Listen.cs', 'nint socket, int backlog'),
    'SystemNative_Accept': ('Interop.Accept.cs', 'nint socket, byte* socketAddress, int* socketAddressLen, nint* acceptedFd'),
    'SystemNative_Shutdown': ('Interop.Shutdown.cs', 'nint socket, int how'),
    'SystemNative_Disconnect': ('Interop.Disconnect.cs', 'nint socket'),
    'SystemNative_GetControlMessageBufferSize': ('Interop.IPPacketInformation.cs', 'int isIPv4, int isIPv6'),
    'SystemNative_TryGetIPPacketInformation': ('Interop.IPPacketInformation.cs', 'void* messageHeader, int isIPv4, void* packetInfo'),
    'SystemNative_MapTcpState': ('Interop.MapTcpState.cs', 'int nativeState'),
}


def body(name):
    m = re.search(r'\[UnmanagedCallersOnly\(EntryPoint = "'+re.escape(name)+r'"\)\]\s*internal static int '+re.escape(name)+r'\([^\n]*\)\s*\{',CORE)
    assert m, f'No matching export and method body for {name}'
    depth=1
    for i in range(m.end(),len(CORE)):
        if CORE[i]=='{':depth+=1
        if CORE[i]=='}':
            depth-=1
            if depth==0:return CORE[m.end():i]
    raise AssertionError('Unclosed body '+name)


class NativePal029(unittest.TestCase):
    def test_eight_missing_exports_match_upstream_entry_points(self):
        for name,(filename,signature) in NEW_EXPORTS.items():
            with self.subTest(name=name):
                text=(PAL/filename).read_text(encoding='utf-8-sig')
                self.assertIn('EntryPoint = "'+name+'"',text)
                self.assertEqual(CORE.count('EntryPoint = "'+name+'"'),1)
                self.assertIn('internal static int '+name+'('+signature+')',CORE)
                self.assertTrue(body(name).strip())

    def test_accepted_socket_and_capacity_are_initialised_before_failure(self):
        b=body('SystemNative_Accept')
        for fragment in ['socketAddressLen == null','acceptedFd == null','int capacity = *socketAddressLen;', '*socketAddressLen = 0;', '*acceptedFd = -1;', 'capacity < 0','capacity > 0 && socketAddress == null']:
            self.assertIn(fragment,b)
        self.assertLess(b.index('*socketAddressLen = 0;'),b.index('return ErrorEinval;'))
        self.assertLess(b.index('*acceptedFd = -1;'),b.index('return ErrorEinval;'))

    def test_socket_errors_remain_errors_not_success(self):
        for name in ['SystemNative_Bind','SystemNative_Listen','SystemNative_Accept','SystemNative_Shutdown','SystemNative_Disconnect']:
            with self.subTest(name=name):
                b=body(name)
                self.assertIn('NativeSocketUnavailable(socket)',b)
                self.assertNotIn('return ErrorSuccess;',b)
        self.assertIn('socket < 0 ? ErrorEbadf : ErrorEnotsup;',CORE)

    def test_bind_rejects_bad_protocol_and_address(self):
        b=body('SystemNative_Bind')
        self.assertIn('socketProtocolType < 0 || socketAddressLen < 2',b)
        self.assertIn('socketAddress == null',b)

    def test_shutdown_rejects_unknown_mode(self):
        b=body('SystemNative_Shutdown')
        self.assertIn('how < 0 || how > 2',b)
        self.assertIn('ErrorEinval',b)

    def test_control_messages_follow_64bit_linux_alignment(self):
        b=body('SystemNative_GetControlMessageBufferSize')
        self.assertIn('IPv4PacketInfoCmsgSize = 32;',b)
        self.assertIn('IPv6PacketInfoCmsgSize = 40;',b)
        self.assertIn('isIPv4 != 0',b)
        self.assertIn('isIPv6 != 0',b)

    def test_packet_information_not_claimed_when_recvmsg_unsupported(self):
        b=body('SystemNative_TryGetIPPacketInformation')
        self.assertIn('messageHeader == null',b)
        self.assertIn('packetInfo == null',b)
        self.assertIn('return 0;',b)
        self.assertNotIn('return 1;',b)
        self.assertIn('return ErrorEbadf;',body('SystemNative_ReceiveMessage'))

    def test_tcp_states_map_to_managed_enum_including_unknown(self):
        b=body('SystemNative_MapTcpState')
        expected={1:5,2:3,3:4,4:6,5:7,6:11,7:1,8:8,9:10,10:2,11:9,12:4}
        for key,value in expected.items():
            self.assertRegex(b,rf'\b{key}\s*=>\s*{value}\s*,')
        self.assertRegex(b,r'_\s*=>\s*0\s*,')

    def test_runtime_is_not_given_fake_native_backend(self):
        for token in ['#pragma warning disable', '[SuppressMessage(']:
            self.assertNotIn(token,CORE)
        self.assertIn('return ErrorEafnosupport;',body('SystemNative_Socket'))

    def test_existing_networking_abi_preserved(self):
        for name in ['SystemNative_Connect','SystemNative_Send','SystemNative_Receive','SystemNative_GetRawSockOpt','SystemNative_SetIPv6Address','SystemNative_SetIPv6MulticastOption']:
            self.assertEqual(CORE.count('EntryPoint = "'+name+'"'),1)


if __name__=='__main__': unittest.main()
