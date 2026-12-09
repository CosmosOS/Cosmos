#!/usr/bin/env python3
"""Cosmos 0.0.22: source invariants and independent history-file format model.

These tests are deliberately structural/model tests, not a substitute for a
Windows .NET / NativeAOT compile or an actual QEMU boot.
"""
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1]

def source(name):
    return (ROOT / name).read_text(encoding='utf-8-sig')

HISTORY = 'examples/DevKernel/Diagnostics/BootTimeHistory.cs'
COMMANDS = 'examples/DevKernel/Commands/SystemCommands.cs'


def model_previous(records: bytes, current_written: bool, current_microseconds: int):
    """Independent reference behaviour for the on-disk newline-separated format.

    Treat an appended current boot as distinct from prior entries. A legacy
    single-line file plus appended new measurement works without migration.
    """
    tail = records[-128:]
    if len(records) > 128:
        tail = tail[tail.find(b'\n') + 1:] if b'\n' in tail else b''
    lines = tail.split(b'\n')
    if not tail.endswith(b'\n'):
        lines = lines[:-1]
    lines = [line.rstrip(b'\r') for line in lines if line]
    if not lines or any(not x.isdigit() or len(x) > 20 for x in lines):
        return None
    values = [int(x) for x in lines]
    if current_written and values[-1] == current_microseconds:
        return values[-2] if len(values) >= 2 else None
    return values[-1]


class Release022(unittest.TestCase):
    def test_history_is_not_read_during_initialization(self):
        kernel = source('examples/DevKernel/Kernel.cs')
        self.assertNotIn('BootTimeHistory.TryLoadPrevious()', kernel)
        self.assertIn('FatBootstrap.RegisterAndAutoMount();', kernel)
        self.assertIn('BootTiming.Mark("Filesystem mount attempted")', kernel)

    def test_only_bootime_command_requests_history_read(self):
        command = source(COMMANDS)
        self.assertEqual(command.count('BootTimeHistory.TryLoadPrevious();'), 1)
        self.assertLess(command.index('BootTimeHistory.TryLoadPrevious();'),
                        command.index('Terminal.Header("Managed Kernel Boot Timing:");'))
        self.assertIn('Name = "bootime"', command)
        self.assertIn('Usage = "bootime [details]"', command)
        self.assertIn('if (!BootTiming.IsComplete)', command)
        shell = source('examples/DevKernel/Shell/ShellLoop.cs')
        self.assertNotIn('TryLoadPrevious(', shell)
        self.assertLess(shell.index('BootTimeHistory.TrySaveCurrent();'),
                        shell.index('context.Shell.Execute(context, input);'))

    def test_append_preserves_previous_and_requires_no_read(self):
        code = source(HISTORY)
        save = code.split('public static void TrySaveCurrent()', 1)[1].split('private static bool TryParseMicroseconds', 1)[0]
        self.assertIn('file.TrySeek(0, SeekWhence.End)', save)
        self.assertIn('file.Write(record) == record.Length', save)
        self.assertIn('file.TryFlush()', save)
        self.assertNotIn('file.Read(', save)
        self.assertNotIn('TrySetAttr(', save)
        self.assertIn('s_currentAppended = true;', save)
        self.assertIn("bytes[text.Length] = (byte)'\\n';", save)
        self.assertIn('s_saveAttempted = true;', save)
        self.assertLess(save.index('VfsManager.TryGetMount(MountPoint, out _)'), save.index('s_saveAttempted = true;'))

    def test_load_reads_only_tail_with_invalid_record_rejection(self):
        code = source(HISTORY)
        load = code.split('public static void TryLoadPrevious()', 1)[1].split('public static void TrySaveCurrent()', 1)[0]
        self.assertIn('HasPrevious = false;', load)
        self.assertIn('s_previousMicroseconds = 0;', load)
        self.assertIn('file.TryStat(out VfsStat stat)', load)
        self.assertIn('stat.Size > (ulong)long.MaxValue', load)
        self.assertIn('fileSize > MaxReadBytes ? fileSize - MaxReadBytes : 0', load)
        self.assertIn('file.TrySeek(start, SeekWhence.Set)', load)
        self.assertIn('Span<byte> bytes = stackalloc byte[MaxReadBytes];', load)
        self.assertIn('skipPartialFirstLine = start != 0;', load)
        self.assertIn('TryParseMicroseconds(line, out ulong measurement)', load)
        self.assertIn('s_currentAppended && newest == s_currentMicroseconds', load)
        self.assertIn('if (completeRecords < 2)', load)
        parse = code.split('private static bool TryParseMicroseconds', 1)[1]
        self.assertIn('result > (ulong.MaxValue - digit) / 10', parse)
        self.assertIn("value < (byte)'0' || value > (byte)'9'", parse)
        self.assertIn('MaxRecordDigits = 20', code)

    def test_persistence_is_optional_but_comparison_is_live(self):
        code = source(HISTORY)
        self.assertIn('private const string HistoryPath = "/Users/bootime.dat";', code)
        self.assertIn('catch (Exception)', code)
        self.assertIn('IVfsFileHandle? file', code)
        self.assertIn('private static bool s_saveAttempted;', code)
        self.assertIn('PreviousMilliseconds =>', code)
        self.assertEqual(code.count('public static void TryLoadPrevious()'), 1)
        self.assertEqual(code.count('public static void TrySaveCurrent()'), 1)

    def test_bootime_output_has_spaced_columns_and_precise_missing_history_text(self):
        code = source(COMMANDS)
        self.assertIn('Terminal.InfoLine("Kernel to shell", BootTiming.TotalMilliseconds.ToString("F3") + " ms", 18);', code)
        self.assertIn('Terminal.InfoLine("Previous boot", previousMs.ToString("F3") + " ms", 18);', code)
        self.assertIn('no earlier saved result on Users', code)
        self.assertNotIn('requires a formatted Users volume', code)

    def test_legacy_one_line_upgrades_without_reformat(self):
        legacy = b'1541938\n'
        self.assertEqual(model_previous(legacy + b'1464910\n', True, 1464910), 1541938)

    def test_first_boot_has_no_previous(self):
        self.assertIsNone(model_previous(b'1464910\n', True, 1464910))

    def test_preceding_boot_not_first_boot(self):
        log = b'1541938\n1464910\n1400000\n'
        self.assertEqual(model_previous(log, True, 1400000), 1464910)

    def test_repeated_invocations_same_result(self):
        log = b'1541938\n1464910\n'
        self.assertEqual(model_previous(log, True, 1464910), model_previous(log, True, 1464910))

    def test_if_save_fails_latest_existing_record_is_previous(self):
        self.assertEqual(model_previous(b'1541938\n', False, 1464910), 1541938)

    def test_large_log_reads_tail_and_skips_partial_record(self):
        log = b''.join((str(1000000 + n).encode() + b'\n') for n in range(400))
        self.assertGreater(len(log), 128)
        self.assertEqual(model_previous(log, True, 1000399), 1000398)

    def test_no_analyzer_suppression_in_changed_files(self):
        for path in (HISTORY, COMMANDS, 'examples/DevKernel/Kernel.cs'):
            with self.subTest(path=path):
                text = source(path)
                self.assertNotIn('#pragma warning disable', text)
                self.assertNotIn('SuppressMessage(', text)
                self.assertNotIn('NoWarn', text)

    def test_launch_qemu_and_persistent_disk_untouched(self):
        launcher = source('tools/RunCosmos-Qemu.ps1')
        self.assertIn("'-smp', '4'", launcher)
        self.assertIn('DevKernel-x64.img', launcher)

if __name__ == '__main__':
    unittest.main()
