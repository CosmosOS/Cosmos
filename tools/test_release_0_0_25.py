"""Cosmos 0.0.25: structural checks of native ABI argument and output safety.

These are source-contract checks only. They do NOT replace a Windows build,
QEMU boot, or runtime tests of the unmanaged entry points.
"""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[1]
INTEROP = ROOT / 'src/Cosmos.Kernel.Core/Bridge/Interop/libSystemNative.cs'
SRC = INTEROP.read_text(encoding='utf-8-sig')


def method(name):
    # Extract a whole balanced C# method (including nested if braces).
    m = re.search(r'\binternal static (?:unsafe )?(?:int|double) '+re.escape(name)+r'\([^\n]*\)\s*\{', SRC)
    if not m:
        raise AssertionError(f'Method missing: {name}')
    start = m.end()
    braces = 1
    for pos in range(start, len(SRC)):
        if SRC[pos] == '{':
            braces += 1
        if SRC[pos] == '}':
            braces -= 1
            if braces == 0:
                return SRC[start:pos]
    raise AssertionError(f'Unterminated method: {name}')


class NativeInterop025(unittest.TestCase):
    def test_null_cpu_info_is_safe(self):
        body = method('SystemNative_GetCpuUtilization')
        self.assertIn('previousCpuInfo == null', body)
        self.assertLess(body.index('previousCpuInfo == null'), body.index('previousCpuInfo->_lastRecordedCurrentTime'))
        self.assertIn('currentTime <= lastTime', body)

    def test_socket_out_parameters_are_cleared_before_failure(self):
        for name, param in [('SystemNative_GetBytesAvailable', 'available'),
                            ('SystemNative_GetSocketErrorOption', 'socketError'),
                            ('SystemNative_Receive', 'received'),
                            ('SystemNative_Send', 'sent'),
                            ('SystemNative_ReceiveMessage', 'received'),
                            ('SystemNative_SendMessage', 'sent')]:
            with self.subTest(method=name):
                body = method(name)
                self.assertIn(f'{param} == null', body)
                self.assertIn(f'*{param} = 0;', body)
                self.assertIn('return ErrorEbadf;', body)

    def test_address_capacity_checked_before_clearing(self):
        body = SRC.split('private static int GetUnimplementedSocketAddress(', 1)[1].split('    [UnmanagedCallersOnly', 1)[0]
        self.assertIn('socketAddressLen == null', body)
        self.assertIn('int capacity = *socketAddressLen;', body)
        self.assertIn('*socketAddressLen = 0;', body)
        self.assertIn('capacity < 0', body)
        self.assertIn('capacity > 0 && socketAddress == null', body)
        for method_name in ('SystemNative_GetPeerName', 'SystemNative_GetSockName'):
            self.assertIn('GetUnimplementedSocketAddress(socketAddress, socketAddressLen)', method(method_name))

    def test_socket_options_validate_len_and_buffer(self):
        body_get = method('SystemNative_GetSockOpt')
        body_set = method('SystemNative_SetSockOpt')
        self.assertIn('optionLen == null', body_get)
        self.assertIn('int capacity = *optionLen;', body_get)
        self.assertIn('*optionLen = 0;', body_get)
        self.assertIn('capacity > 0 && optionValue == null', body_get)
        self.assertIn('optionLen > 0 && optionValue == null', body_set)
        for body in (body_get, body_set):
            self.assertIn('optionLevel < 0 || optionName < 0', body)

    def test_socket_type_get_initializes_all_outputs(self):
        body = method('SystemNative_GetSocketType')
        self.assertIn('addressFamily == null || socketType == null || protocolType == null || isListening == null', body)
        for assignment in ('*addressFamily = PalAfUnspec;', '*socketType = 0;',
                           '*protocolType = 0;', '*isListening = 0;'):
            self.assertIn(assignment, body)

    def test_buffer_and_flag_validation_not_fake_success(self):
        for name in ('SystemNative_Receive', 'SystemNative_Send'):
            with self.subTest(name=name):
                body = method(name)
                self.assertIn('bufferLen < 0 || flags < 0', body)
                self.assertIn('bufferLen > 0 && buffer == null', body)
                self.assertNotIn('return ErrorSuccess;', body)
        for name in ('SystemNative_ReceiveMessage', 'SystemNative_SendMessage'):
            with self.subTest(name=name):
                body = method(name)
                self.assertIn('flags < 0', body)
                self.assertIn('messageHeader == null', body)

    def test_event_port_validation(self):
        body = method('SystemNative_TryChangeSocketEventRegistration')
        self.assertIn('port == -1 || socket == -1', body)
        self.assertIn('currentEvents < 0 || newEvents < 0', body)
        self.assertIn('return ErrorEnotsup;', body)
        self.assertIn('onNetworkChange == null', method('SystemNative_ReadEvents'))
        self.assertIn('socket == null', method('SystemNative_CreateNetworkChangeListenerSocket'))

    def test_abi_entrypoints_unchanged(self):
        # The entry points and their parameter declarations are fixed P/Invoke ABI.
        declarations = [
            'SystemNative_Connect(nint socket, byte* socketAddress, int socketAddressLen)',
            'SystemNative_GetSocketType(nint socket, int* addressFamily, int* socketType, int* protocolType, int* isListening)',
            'SystemNative_GetSockOpt(nint socket, int optionLevel, int optionName, byte* optionValue, int* optionLen)',
            'SystemNative_SetSockOpt(nint socket, int optionLevel, int optionName, byte* optionValue, int optionLen)',
            'SystemNative_Receive(nint socket, byte* buffer, int bufferLen, int flags, int* received)',
            'SystemNative_Send(nint socket, byte* buffer, int bufferLen, int flags, int* sent)',
            'SystemNative_TryChangeSocketEventRegistration(nint port, nint socket, int currentEvents, int newEvents, nint data)',
        ]
        for declaration in declarations:
            with self.subTest(declaration=declaration):
                self.assertIn(declaration, SRC)
        for forbidden in ('#pragma warning disable', 'SuppressMessage', 'NoWarn'):
            self.assertNotIn(forbidden, SRC)


if __name__ == '__main__':
    unittest.main()
