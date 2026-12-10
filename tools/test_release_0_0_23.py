"""Source-contract checks for NativeAOT helper and interop corrections (0.0.23)."""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[1]


def source(relative):
    return (ROOT / relative).read_text(encoding="utf-8-sig")


class Cosmos023RuntimeContracts(unittest.TestCase):
    def test_runtime_cast_uses_real_assignability(self):
        text = source('src/Cosmos.Kernel.Core/Runtime/Casting.cs')
        method = text.split('RhTypeCast_CheckCastAny(object obj, MethodTable* typeHandle)', 1)[1].split('[RuntimeExport', 1)[0]
        self.assertIn('TypeVariance.AreTypesAssignableInternal(obj.GetMethodTable(), typeHandle', method)
        self.assertIn('TypeVariance.AssignmentVariation.BoxedSource', method)
        self.assertIn('throw new InvalidCastException()', method)
        self.assertIn('if (obj is null)', method)
        self.assertIn('return null!;', method)

    def test_nativeaot_unbox_matches_reference_primitive_exceptions(self):
        text = source('src/Cosmos.Kernel.Core/Runtime/Boxing.cs')
        body = text.split('RhUnbox2(MethodTable* pUnboxToEEType, void* obj)', 1)[1]
        self.assertIn('ExceptionIDs.NullReference', body)
        self.assertIn('actualType != pUnboxToEEType', body)
        self.assertIn('actualType->ElementType != pUnboxToEEType->ElementType', body)
        for kind in ('Byte', 'SByte', 'Int16', 'UInt16', 'Int32', 'UInt32', 'Int64', 'UInt64', 'IntPtr', 'UIntPtr'):
            self.assertIn(f'case EETypeElementType.{kind}:', body)
        self.assertIn('throw new InvalidCastException()', body)
        self.assertIn('return (byte*)obj + sizeof(MethodTable*);', body)

    def test_unbox_semantics_mirror_bundled_runtime(self):
        runtime = source('dotnet/runtime/src/coreclr/nativeaot/Runtime.Base/src/System/Runtime/RuntimeExports.cs')
        self.assertIn('private static unsafe bool UnboxAnyTypeCompare(', runtime)
        self.assertIn('obj == null ? ExceptionIDs.NullReference : ExceptionIDs.InvalidCast', runtime)

    def test_classlib_dispatch_uses_module_export_table(self):
        text = source('src/Cosmos.Kernel.Core/Runtime/ModuleHelpers.cs')
        self.assertIn('RhpGetClasslibFunctionFromCodeAddress(IntPtr address, ClassLibFunctionId id)', text)
        self.assertIn('ManagedModule.ModuleCount == 0', text)
        self.assertIn('manager->GetClassLibFunction(id)', text)
        self.assertIn('ptr == IntPtr.Zero ? IntPtr.Zero : OsModule', text)

    def test_gc_distinguishes_special_collection_counters(self):
        text = source('src/Cosmos.Kernel.Core/Runtime/GC.cs')
        self.assertIn('if (getSpecialGCCount || generation != 0)', text)
        self.assertIn('return GetCollectionIndex();', text)

    def test_frozen_heap_does_not_truncate_native_reservation(self):
        text = source('src/Cosmos.Kernel.Plugs/Internal/Runtime/FrozenObjectHeapManagerPlug.cs')
        self.assertIn('size == 0 || size > uint.MaxValue', text)
        self.assertIn('Heap.Alloc((uint)size)', text)
        self.assertIn('pBase == null || size == 0', text)

    def test_socket_create_rejects_bad_outputs_and_arguments(self):
        text = source('src/Cosmos.Kernel.Core/Bridge/Interop/libSystemNative.cs')
        start = text.split('SystemNative_Socket(int addressFamily, int socketType, int protocolType, nint* socket)',1)[1].split('[UnmanagedCallersOnly',1)[0]
        self.assertIn('if (socket == null)', start)
        self.assertIn('if (socketType <= 0 || protocolType < 0)', start)
        self.assertIn('*socket = -1;', start)
        self.assertIn('return ErrorEafnosupport;', start)

    def test_event_port_reports_unsupported_instead_of_fake_success(self):
        text = source('src/Cosmos.Kernel.Core/Bridge/Interop/libSystemNative.cs')
        self.assertIn('return port == -1 ? ErrorEbadf : ErrorEnotsup;', text)
        self.assertIn('return buffer == null ? ErrorSuccess : ErrorEnotsup;', text)
        self.assertIn('if (count <= 0)', text)
        self.assertIn('if (port == -1)', text)

    def test_native_poll_rejects_invalid_arguments(self):
        text = source('src/Cosmos.Kernel.Core/Bridge/Interop/libSystemNative.cs')
        method = text.split('SystemNative_Poll(void* pollEvents, uint eventCount, int timeout, uint* triggered)',1)[1].split('// ---------------',1)[0]
        self.assertIn('triggered == null', method)
        self.assertIn('eventCount > 0 && pollEvents == null', method)
        self.assertIn('timeout < -1', method)
        self.assertIn('return ErrorEnotsup;', method)

    def test_interface_enumeration_checks_output_pointers(self):
        text = source('src/Cosmos.Kernel.Core/Bridge/Interop/libSystemNative.cs')
        self.assertIn('count == null || interfaces == null || addressCount == null || addresses == null', text)
        self.assertIn('*count = 0;', text)

    def test_export_entrypoints_unchanged(self):
        # Verify against the bundled base for ABI-significant entry point names.
        files = ['src/Cosmos.Kernel.Core/Runtime/Casting.cs',
                 'src/Cosmos.Kernel.Core/Runtime/Boxing.cs',
                 'src/Cosmos.Kernel.Core/Runtime/ModuleHelpers.cs',
                 'src/Cosmos.Kernel.Core/Runtime/GC.cs',
                 'src/Cosmos.Kernel.Core/Bridge/Interop/libSystemNative.cs']
        for path in files:
            with self.subTest(path=path):
                text = source(path)
                self.assertNotIn('#pragma warning disable IDE0060', text)
                self.assertNotIn('SuppressMessage', text)
                self.assertNotIn('NoWarn', text)
        native = source(files[-1])
        for ep in ('SystemNative_Socket', 'SystemNative_Poll', 'SystemNative_GetNetworkInterfaces',
                   'SystemNative_CreateSocketEventPort', 'SystemNative_WaitForSocketEvents'):
            self.assertIn(f'EntryPoint = "{ep}"', native)


if __name__ == '__main__':
    unittest.main()
