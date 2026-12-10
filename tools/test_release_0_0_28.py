"""Cosmos 0.0.28 source-contract regression checks (not a compiler/QEMU test)."""
from pathlib import Path
import re
import unittest
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
CORE = (ROOT/'src/Cosmos.Kernel.Core/Bridge/Interop/libSystemNative.cs').read_text(encoding='utf-8-sig')
PAL = ROOT/'dotnet/runtime/src/libraries/Common/src/Interop/Unix/System.Native'
PACKAGE = ROOT/'src/Cosmos.Build.Ilc/Cosmos.Build.Ilc.csproj'


def get_body(name):
    match = re.search(r'\[UnmanagedCallersOnly\(EntryPoint = "'+re.escape(name)+r'"\)\]\s*internal static (?:int|nint) '+re.escape(name)+r'\([^\n]*\)\s*\{', CORE)
    assert match is not None, f'Missing export or detached attribute {name}'
    offset, depth = match.end(), 1
    for i in range(offset, len(CORE)):
        if CORE[i] == '{': depth += 1
        if CORE[i] == '}':
            depth -= 1
            if depth == 0: return CORE[offset:i]
    raise AssertionError('Unbalanced braces for '+name)


class NativeAot028(unittest.TestCase):
    def test_missing_externals_now_have_matching_exports(self):
        for file, name in [
            ('Interop.MulticastOption.cs','SystemNative_SetIPv6MulticastOption'),
            ('Interop.SetSockOpt.cs','SystemNative_SetRawSockOpt'),
            ('Interop.GetSockOpt.cs','SystemNative_GetRawSockOpt'),
            ('Interop.GetBytesAvailable.cs','SystemNative_GetAtOutOfBandMark'),
            ('Interop.Fcntl.cs','SystemNative_FcntlGetFD'),
            ('Interop.DynamicLoad.cs','SystemNative_GetDefaultSearchOrderPseudoHandle'),
        ]:
            with self.subTest(name=name):
                upstream = (PAL/file).read_text(encoding='utf-8-sig')
                self.assertIn('EntryPoint = "'+name+'"', upstream)
                self.assertEqual(CORE.count('EntryPoint = "'+name+'"'), 1)
                get_body(name)

    def test_multicast_parameter_contract_and_values(self):
        body = get_body('SystemNative_SetIPv6MulticastOption')
        self.assertIn('internal static int SystemNative_SetIPv6MulticastOption(nint socket, int multicastOption, void* option)',CORE)
        self.assertIn('option == null',body)
        self.assertIn('multicastOption < 0 || multicastOption > 2', body)
        self.assertIn('return ErrorEbadf;',body)
        self.assertNotIn('return ErrorSuccess;',body)

    def test_raw_get_option_buffer_length_cleared_on_failure(self):
        body = get_body('SystemNative_GetRawSockOpt')
        self.assertIn('optionLen == null',body)
        self.assertIn('int capacity = *optionLen;',body)
        self.assertIn('*optionLen = 0;',body)
        self.assertIn('capacity < 0 || optionLevel < 0 || optionName < 0',body)
        self.assertIn('capacity > 0 && optionValue == null',body)
        self.assertLess(body.index('*optionLen = 0;'),body.index('return ErrorEbadf;'))

    def test_raw_set_option_validates_pointer_and_length(self):
        body=get_body('SystemNative_SetRawSockOpt')
        self.assertIn('optionLen < 0 || optionLevel < 0 || optionName < 0',body)
        self.assertIn('optionLen > 0 && optionValue == null',body)
        self.assertIn('return ErrorEinval;',body)
        self.assertIn('return ErrorEfault;',body)
        self.assertIn('return ErrorEbadf;',body)

    def test_oob_output_initialised_before_invalid_descriptor(self):
        body=get_body('SystemNative_GetAtOutOfBandMark')
        self.assertIn('atMark == null',body)
        self.assertIn('*atMark = 0;',body)
        self.assertLess(body.index('*atMark = 0;'),body.index('return ErrorEbadf;'))

    def test_absent_file_descriptors_are_not_reported_success(self):
        body=get_body('SystemNative_FcntlGetFD')
        self.assertIn('return -1;',body)
        self.assertNotIn('return 0;',body)

    def test_no_fabricated_dynamic_loader(self):
        body=get_body('SystemNative_GetDefaultSearchOrderPseudoHandle')
        self.assertIn('return 0;',body)
        self.assertNotIn('NativeLibrary.Load(',body)

    def test_msbuild_task_declares_it_is_not_a_nuget_dependency_library(self):
        root=ET.parse(PACKAGE).getroot()
        self.assertEqual(root.findtext('.//SuppressDependenciesWhenPacking'),'true')
        self.assertEqual(root.findtext('.//BuildOutputTargetFolder'),'tasks')
        self.assertEqual(root.findtext('.//IncludeBuildOutput'),'true')
        self.assertEqual(root.findtext('.//CopyLocalLockFileAssemblies'),'true')
        self.assertIn('CopyProjectReferencesToPackage', PACKAGE.read_text(encoding='utf-8-sig'))
        self.assertNotIn('<NoWarn>',PACKAGE.read_text(encoding='utf-8-sig'))

    def test_task_usingtask_location_unchanged(self):
        props=(ROOT/'src/Cosmos.Build.Ilc/build/Cosmos.Build.Ilc.props').read_text(encoding='utf-8-sig')
        self.assertIn('tasks\\netstandard2.0\\Cosmos.Build.Ilc.dll',props)

    def test_no_diagnostic_suppression_or_abi_changes(self):
        prev = (ROOT/'tools/test_release_0_0_27.py').read_text(encoding='utf-8-sig')
        self.assertIn('SystemNative_SetIPv6Address',prev)
        self.assertNotIn('#pragma warning disable',CORE)
        for name in ['SystemNative_SetIPv6MulticastOption','SystemNative_GetRawSockOpt','SystemNative_SetRawSockOpt','SystemNative_GetAtOutOfBandMark','SystemNative_FcntlGetFD','SystemNative_GetDefaultSearchOrderPseudoHandle']:
            get_body(name)

if __name__ == '__main__': unittest.main()
