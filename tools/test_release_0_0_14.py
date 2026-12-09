"""Regression checks for Cosmos 0.0.14 (static; not a Windows build)."""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[1]

def source(name: str) -> str:
    return (ROOT / name).read_text(encoding='utf-8-sig')

class Release014Tests(unittest.TestCase):
    def test_audio_playback_stays_at_hal_boundary(self):
        for name in ('AudioPlayer.cs', 'AudioPlayback.cs'):
            text = source('src/Cosmos.Kernel.System/Audio/' + name)
            self.assertNotIn('using Cosmos.Kernel.Core', text)
            self.assertNotIn('SchedulerManager.', text)
            self.assertNotIn('KernelThread.TryStart(', text)
        player = source('src/Cosmos.Kernel.System/Audio/AudioPlayer.cs')
        self.assertIn('KernelThreadLauncher.TrySleep(milliseconds)', player)
        self.assertIn('TimerManager.Wait(milliseconds);', player)
        playback = source('src/Cosmos.Kernel.System/Audio/AudioPlayback.cs')
        self.assertIn('KernelThreadLauncher.TryStart(started.Run)', playback)

    def test_hal_sleep_bridge_never_sleeps_idle_thread(self):
        text = source('src/Cosmos.Kernel.HAL/DriverKit/Threading/KernelThreadLauncher.cs')
        self.assertIn('SchedulerManager.CurrentCpuState?.CurrentThread', text)
        self.assertIn('current is null || current.IsIdle', text)
        self.assertRegex(text, r'SchedulerManager\.Sleep\(milliseconds\);\s*return true;')
        self.assertIn('return false;', text)

    def test_socket_flags_are_explicitly_validated(self):
        text = source('src/Cosmos.Kernel.Plugs/System/Net/Sockets/SocketPlug.cs')
        self.assertIn('if (flags != SocketFlags.None)', text)
        self.assertIn('throw new NotSupportedException(', text)
        for method in ('Send', 'SendTo', 'Receive', 'ReceiveFrom'):
            pat = rf'public static int {method}\(Socket aThis, byte\[\] buffer, int offset, int size, SocketFlags socketFlags[^)]*\)\s*\{{\s*RequireSupportedFlags\(socketFlags\);'
            self.assertRegex(text, pat)
        self.assertIn('return Send(aThis, buffer.ToArray(), 0, buffer.Length, socketFlags);', text)
        self.assertIn('Receive(aThis, received, 0, received.Length, socketFlags);', text)

    def test_listen_rejects_negative_backlog(self):
        text = source('src/Cosmos.Kernel.Plugs/System/Net/Sockets/SocketPlug.cs')
        self.assertRegex(text, r'public static void Listen\(Socket aThis, int backlog\)\s*\{\s*//.*?\n(?:.*\n)*?\s*if \(backlog < 0\)')
        self.assertIn('throw new ArgumentOutOfRangeException(nameof(backlog));', text)

    def test_debug_logs_are_separated_without_losing_diagnostics(self):
        text = source('tools/BuildCosmos-Windows.ps1')
        native = text[text.index('if ($line -match'):text.index('$nativeExitCode = $LASTEXITCODE')]
        self.assertRegex(native, r"if \(\$line -match .*DEBUG.*\) \{\s*\$debugWriter\.WriteLine\(\$line\);?\s*\} else \{\s*\$nativeWriter\.WriteLine\(\$line\)")
        self.assertIn("if ($line -notmatch '^\\s*\\[DEBUG\\]')", text)
        self.assertIn('$writer.WriteLine($line)', text)
        self.assertLess(text.index('Move-Item -LiteralPath $filteredPath'), text.index('Get-Content -LiteralPath $MSBuildOutputPath | Add-Content'))
        self.assertLess(text.index('Move-Item -LiteralPath $filteredPath'), text.index('$MSBuildWarnings ='))
        self.assertIn('if ($nativeExitCode -ne 0)', text)

    def test_no_new_warning_suppression(self):
        for name in ('src/Cosmos.Kernel.HAL/DriverKit/Threading/KernelThreadLauncher.cs',
                     'src/Cosmos.Kernel.System/Audio/AudioPlayer.cs',
                     'src/Cosmos.Kernel.Plugs/System/Net/Sockets/SocketPlug.cs'):
            text = source(name)
            self.assertNotIn('#pragma warning disable', text)
            self.assertNotIn('[SuppressMessage(', text)
            self.assertNotIn('NoWarn', text)

    def test_prior_release_suite_is_present(self):
        self.assertTrue((ROOT/'tools/test_release_0_0_13.py').exists())

if __name__ == '__main__':
    unittest.main()
