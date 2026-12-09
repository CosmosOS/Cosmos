#!/usr/bin/env python3
"""Structural regression for managed-entry-to-primary-shell boot timing.

Run on Linux without the Windows NativeAOT toolchain; these checks are NOT a
substitute for the Windows build and QEMU boot test.
"""
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1]
def read(rel): return (ROOT/rel).read_text(encoding='utf-8-sig')

class BootTimingRelease(unittest.TestCase):
    def test_timer_is_first_instruction_in_csharp_entry(self):
        text = read('src/Cosmos.Kernel.SourceGenerators/CSharpSourceWriter.cs')
        self.assertLess(text.index('BootTiming.Begin(global::System.Diagnostics.Stopwatch.GetTimestamp())'), text.index('".DriverManifest.Register()'))
        self.assertIn('BootTiming.Mark(\\\"Driver manifest registered\\\")', text)

    def test_vb_generator_is_equivalent(self):
        text = read('src/Cosmos.Kernel.SourceGenerators/VisualBasicSourceWriter.cs')
        self.assertLess(text.index('BootTiming.Begin(Global.System.Diagnostics.Stopwatch.GetTimestamp())'), text.index('".DriverManifest.Register()'))
        self.assertIn('BootTiming.Mark(\\\"Driver manifest registered\\\")', text)

    def test_generator_golden_text_and_stubs_updated(self):
        text=read('tests/Cosmos.Tests.SourceGenerators/GeneratedText.cs')
        stub=read('tests/Cosmos.Tests.SourceGenerators/KitStubs.cs')
        self.assertEqual(text.count('BootTiming.Begin('),2)
        self.assertEqual(text.count('BootTiming.Mark('),2)
        self.assertIn('namespace Cosmos.Kernel.System.Diagnostics',stub)
        self.assertIn('public static void Begin(long timestamp)',stub)

    def test_boot_stages_are_recorded_at_real_lifecycle_points(self):
        kernel=read('src/Cosmos.Kernel.System/Kernel.cs')
        self.assertLess(kernel.index('new MonolithicDriverHost().Start();'),kernel.index('BootTiming.Mark("Driver initialization complete")'))
        self.assertLess(kernel.index('BeforeRun();'),kernel.index('BootTiming.Mark("BeforeRun complete")'))
        dev=read('examples/DevKernel/Kernel.cs')
        self.assertLess(dev.index('FatBootstrap.RegisterAndAutoMount();'),dev.index('BootTiming.Mark("Filesystem mount attempted")'))
        self.assertLess(dev.index('OpenVirtualConsoles();'),dev.index('BootTiming.Mark("Virtual consoles initialized")'))
        self.assertIn('ShellLoop.RunOnce(_shell, isPrimary: true)',dev)

    def test_timer_finishes_once_and_snapshots_stages(self):
        text=read('src/Cosmos.Kernel.System/Diagnostics/BootTiming.cs')
        self.assertIn('private const int MaxStages = 24',text)
        self.assertIn('if (!s_started || IsComplete || s_count >= MaxStages)',text)
        self.assertIn('Volatile.Write(ref s_finished, true);',text)
        self.assertIn('Stopwatch.Frequency',text)
        self.assertIn('s_startTimestamp = startTimestamp;',text)
        self.assertIn('StageDurationMilliseconds(int index)',text)
        self.assertIn('TotalMilliseconds',text)

    def test_shell_completes_after_prompt_and_before_read(self):
        loop=read('examples/DevKernel/Shell/ShellLoop.cs')
        self.assertLess(loop.index('Terminal.WritePrompt(context.Prompt, VfsPath.Display(context.Cwd));'),loop.index('BootTiming.Complete("Primary shell accepting input")'))
        self.assertLess(loop.index('BootTiming.Complete("Primary shell accepting input")'),loop.index('input = Console.ReadLine();'))
        self.assertIn('if (isPrimary)',loop)
        self.assertLess(loop.index('input = Console.ReadLine();'),loop.index('BootTimeHistory.TrySaveCurrent();'))
        self.assertNotIn('Log.WriteString("[BootTiming]',loop)

    def test_bootime_and_detail_command_in_help(self):
        text=read('examples/DevKernel/Commands/SystemCommands.cs')
        for value in ('Name = "bootime"','Usage = "bootime [details]"','MaxArgs = 1','BootTiming.StageDurationMilliseconds(i)','BootTiming.ElapsedMilliseconds(i)','BootTimeHistory.HasPrevious'):
            self.assertIn(value,text)

    def test_history_is_optional_and_saves_after_input(self):
        text=read('examples/DevKernel/Diagnostics/BootTimeHistory.cs')
        self.assertIn('VfsManager.TryGetMount(MountPoint, out _)',text)
        self.assertIn('"/Users/bootime.dat"',text)
        self.assertIn('SeekWhence.Set',text)
        self.assertIn('file.TryFlush()',text)
        self.assertIn('s_saveAttempted',text)
        self.assertIn('catch (Exception)',text)

    def test_public_api_updated(self):
        text=read('src/Cosmos.Kernel.System/PublicAPI.Unshipped.txt')
        for item in ('Cosmos.Kernel.System.Diagnostics.BootTiming', 'BootTiming.StageName(int index)', 'BootTiming.Complete(string! name)', 'BootTiming.TotalMilliseconds.get'):
            self.assertIn(item,text)

    def test_no_warning_suppressions_in_new_source(self):
        paths=('src/Cosmos.Kernel.System/Diagnostics/BootTiming.cs', 'examples/DevKernel/Diagnostics/BootTimeHistory.cs','examples/DevKernel/Commands/SystemCommands.cs')
        for path in paths:
            with self.subTest(path=path):
                source=read(path)
                self.assertNotIn('#pragma warning disable',source)
                self.assertNotIn('SuppressMessage(',source)
                self.assertNotIn('NoWarn',source)

    def test_four_cpu_launch_remains(self):
        text=read('tools/RunCosmos-Qemu.ps1')
        self.assertIn('-smp',text)
        self.assertIn('4',text)

if __name__=='__main__': unittest.main()
