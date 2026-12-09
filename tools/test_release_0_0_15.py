#!/usr/bin/env python3
"""Static release checks: inspect source contracts, not a replacement for .NET compilation."""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[1]

def source(relative):
    return (ROOT / relative).read_text(encoding='utf-8-sig')

class Cosmos015SourceChecks(unittest.TestCase):
    def test_qemu_script_uses_four_cpus_for_both_architectures(self):
        text = source('tools/RunCosmos-Qemu.ps1')
        self.assertEqual(text.count("'-smp', '4'"), 2)
        self.assertIn("'-M', 'q35'", text)
        self.assertIn("'-M', 'virt,highmem=off'", text)

    def test_qemu_launcher_uses_four_cpus_on_both_architectures(self):
        text = source('src/Cosmos.Tools/Launcher/QemuLauncher.cs')
        self.assertIn('public int CpuCount { get; init; } = 4;', text)
        self.assertEqual(text.count(' -smp {options.CpuCount}'), 2)
        self.assertIn('options.CpuCount is < 1 or > 256', text)

    def test_cli_cpu_option_forwarded_to_launcher(self):
        text = source('src/Cosmos.Tools/Commands/RunCommand.cs')
        self.assertIn('[CommandOption("--cpus <COUNT>")]', text)
        self.assertIn('CpuCount = settings.CpuCount', text)

    def test_runtime_count_tracks_actual_initialized_cores(self):
        text = source('src/Cosmos.Kernel.Core/Runtime/Stdllib.cs')
        self.assertIn('uint online = SchedulerManager.CpuCount;', text)
        self.assertIn('online == 0 ? 1 : (int)online', text)
        self.assertNotIn('RhGetProcessCpuCount()\n        {\n            return 1;', text)

    def test_runtime_test_checks_online_cpu_count(self):
        text = source('tests/Kernels/Cosmos.Kernel.Tests.Runtime/Kernel.cs')
        self.assertIn('Test_RhGetProcessCpuCount_ReportsOnlineCpus', text)
        self.assertIn('Assert.Equal((int)online, count', text)

    def test_qemu_unit_tests_exist(self):
        text = source('tests/Cosmos.Tests.Patcher/QemuLauncherTests.cs')
        self.assertIn('QemuLaunchOptions_DefaultToFourVirtualCpus', text)
        self.assertIn('AppendArm64Args_EmitsFourVirtualCpus', text)

    def test_audio_uses_system_log_not_core_serial(self):
        text = source('src/Cosmos.Kernel.System/Audio/KitAudioConsumer.cs')
        self.assertNotIn('Serial.', text)
        self.assertIn('Log.WriteNumber(', text)
        self.assertIn('Log.WriteString(', text)
        text = source('src/Cosmos.Kernel.System/Audio/AudioManager.cs')
        self.assertNotIn('using Cosmos.Kernel.Core;', text)
        self.assertIn('KernelFeatures.Audio', text)

    def test_audio_hal_bridge_owns_threading_only(self):
        text = source('src/Cosmos.Kernel.HAL/DriverKit/Threading/KernelThreadLauncher.cs')
        self.assertNotIn('KernelFeatures', text)
        self.assertIn('TryStart(Action entry)', text)
        self.assertIn('TrySleep(uint milliseconds)', text)

    def test_runtime_telemetry_records_all_six_event_classes(self):
        text = source('src/Cosmos.Kernel.Core/Runtime/NativeRuntimeEventTelemetry.cs')
        for name in ('ContentionLockCreated', 'ContentionStart', 'ContentionStop',
                     'WaitHandleStart', 'WaitHandleStop', 'ThreadPoolMinMaxThreads'):
            with self.subTest(name=name):
                self.assertIn(name, text)
        self.assertIn('private const int Capacity = 256;', text)
        self.assertIn('internal static bool TryRead(', text)

    def test_runtime_exports_now_write_telemetry(self):
        text = source('src/Cosmos.Kernel.Core/Runtime/Stdllib.cs')
        self.assertEqual(text.count('NativeRuntimeEventTelemetry.Record('), 5)
        self.assertEqual(text.count('NativeRuntimeEventTelemetry.RecordThreadPool('), 1)
        self.assertIn('lockID, declaringTypeID, methodName, lockLevel', text)

    def test_aligned_memory_retains_original_heap_pointer(self):
        text = source('src/Cosmos.Kernel.Plugs/System/Runtime/NativeMemoryPlug.cs')
        self.assertIn('private struct AlignedAllocationHeader', text)
        self.assertIn('header->Original = original;', text)
        self.assertIn('MemoryOp.Free(header->Original);', text)
        self.assertIn('header->ByteCount = byteCount;', text)
        self.assertIn('MemoryOp.MemMove(output, input, chunk);', text)
        self.assertIn('(alignment & (alignment - 1)) != 0', text)

    def test_native_memory_bounds_checked_before_narrowing(self):
        text = source('src/Cosmos.Kernel.Plugs/System/Runtime/NativeMemoryPlug.cs')
        self.assertIn('if (byteCount > uint.MaxValue)', text)
        self.assertIn('if (elementCount > uint.MaxValue / elementSize)', text)
        self.assertIn('[DoesNotReturn]', text)

    def test_file_copy_respects_requested_length(self):
        plug = source('src/Cosmos.Kernel.Plugs/System/IO/InteropSysFilePlug.cs')
        table = source('src/Cosmos.Kernel.Plugs/System/IO/FileDescriptorTable.cs')
        self.assertIn('DescriptorOf(destination), sourceLength)', plug)
        self.assertIn('long remaining = sourceLength;', table)
        self.assertIn('remaining -= read;', table)
        self.assertIn('source.Handle.Read(chunk.AsSpan(0, requested))', table)

    def test_file_locks_have_conflict_handling_and_close_cleanup(self):
        table = source('src/Cosmos.Kernel.Plugs/System/IO/FileDescriptorTable.cs')
        self.assertIn('internal static PalError LockDescriptor(', table)
        self.assertIn('internal static PalError LockRegion(', table)
        self.assertIn('return PalError.EAGAIN;', table)
        self.assertIn('s_advisoryLocks.RemoveAll(item => item.Descriptor == fd);', table)

    def test_file_allocation_extends_actual_file(self):
        plug = source('src/Cosmos.Kernel.Plugs/System/IO/InteropSysFilePlug.cs')
        self.assertIn('long desiredLength = offset + length;', plug)
        self.assertIn('FileDescriptorTable.Truncate(descriptor, desiredLength)', plug)

    def test_advisory_io_checks_values_and_fd(self):
        plug = source('src/Cosmos.Kernel.Plugs/System/IO/InteropSysFilePlug.cs')
        self.assertIn('(int)advice > 5', plug)
        self.assertIn('FileDescriptorTable.CheckDescriptor(DescriptorOf(fd))', plug)

    def test_timestamp_operations_report_unsupported_not_false_success(self):
        plug = source('src/Cosmos.Kernel.Plugs/System/IO/InteropSysFilePlug.cs')
        self.assertIn('public static int UTimensat(string path, PalSys.TimeSpec* times)\n    {', plug)
        self.assertIn('public static int FUTimens(SafeHandle fd, PalSys.TimeSpec* times)\n    {', plug)
        self.assertIn('PalError.ENOTSUP', plug)

    def test_link_operations_check_path_existence(self):
        plug = source('src/Cosmos.Kernel.Plugs/System/IO/InteropSysFilePlug.cs')
        self.assertIn('FileDescriptorTable.StatPath(source, out _)', plug)
        self.assertIn('FileDescriptorTable.StatPath(linkPath, out _)', plug)

    def test_socket_ctor_rejects_unsupported_family(self):
        text = source('src/Cosmos.Kernel.Plugs/System/Net/Sockets/SocketPlug.cs')
        self.assertIn('if (addressFamily != AddressFamily.InterNetwork)', text)
        self.assertIn('CheckSocket(aThis, socketType, protocolType);', text)

    def test_tcp_buffers_validate_inputs_and_restore_at_dispose(self):
        text = source('src/Cosmos.Kernel.Plugs/System/Net/Sockets/TcpClientPlug.cs')
        self.assertIn('s_receiveBufferSizes[GetId(aThis)] = value;', text)
        self.assertIn('s_sendBufferSizes[GetId(aThis)] = value;', text)
        self.assertIn('s_sendBufferSizes.Remove(id);', text)
        self.assertIn('if (value <= 0)', text)

    def test_dispose_false_skips_managed_disposers(self):
        for path in ('src/Cosmos.Kernel.Plugs/System/Net/Sockets/TcpClientPlug.cs',
                     'src/Cosmos.Kernel.Plugs/System/Net/Sockets/UdpClientPlug.cs'):
            with self.subTest(path=path):
                text = source(path)
                self.assertRegex(text, r'void Dispose\([^\n]*bool disposing\)\s*\{\s*(?:\/\/[^\n]*\n\s*)*if \(!disposing\)')

    def test_ipv6_no_longer_falsely_converts_to_any(self):
        text = source('src/Cosmos.Kernel.Plugs/System/Net/IPAddressPlug.cs')
        self.assertIn('throw new NotSupportedException("IPv6 addresses', text)
        self.assertNotIn('_addresses[id] = 0;', text)

    def test_no_warning_blanket_suppression_added(self):
        for path in (
            'src/Cosmos.Kernel.Core/Runtime/Stdllib.cs',
            'src/Cosmos.Kernel.Core/Runtime/NativeRuntimeEventTelemetry.cs',
            'src/Cosmos.Kernel.Plugs/System/IO/FileDescriptorTable.cs',
            'src/Cosmos.Kernel.Plugs/System/Runtime/NativeMemoryPlug.cs',
        ):
            with self.subTest(path=path):
                text = source(path)
                self.assertNotIn('#pragma warning disable', text)
                self.assertNotIn('NoWarn', text)

    def test_existing_updater_modes_remain(self):
        text = source('UpdateAndRun.bat').lower()
        self.assertIn('commit', text)
        self.assertIn('run', text)
        self.assertIn('runcosmos-qemu.ps1', text)

if __name__ == '__main__':
    unittest.main()
