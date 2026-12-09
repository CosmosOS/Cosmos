"""Cosmos 0.0.13 architectural and runtime contract tests (source-level)."""
from pathlib import Path
import re
import unittest

ROOT=Path(__file__).resolve().parents[1]
def src(path):return (ROOT/path).read_text(encoding='utf-8-sig')

class Release013Tests(unittest.TestCase):
    def test_system_audio_uses_hal_worker_bridge(self):
        s=src('src/Cosmos.Kernel.System/Audio/AudioPlayback.cs')
        self.assertIn('KernelThreadLauncher.TryStart(started.Run)',s)
        self.assertNotIn('KernelThread.TryStart(',s)
        self.assertIn('using Cosmos.Kernel.HAL.DriverKit.Threading;',s)
        self.assertNotIn('using Cosmos.Kernel.Core', s)
        self.assertNotIn('Serial.WriteString(', s)
        self.assertIn('Log.WriteString(', s)
    def test_bridge_keeps_bounded_core_scheduler_start(self):
        s=src('src/Cosmos.Kernel.HAL/DriverKit/Threading/KernelThreadLauncher.cs')
        self.assertIn('internal static class KernelThreadLauncher',s)
        self.assertIn('KernelThread.TryStart(entry)',s)
        self.assertIn('<InternalsVisibleTo Include="Cosmos.Kernel.System" />',src('src/Cosmos.Kernel.HAL/Cosmos.Kernel.HAL.csproj'))
        self.assertIn('<InternalsVisibleTo Include="Cosmos.Kernel.HAL" />',src('src/Cosmos.Kernel.Core/Cosmos.Kernel.Core.csproj'))
    def test_errno_is_thread_local_and_readback_round_trips(self):
        s=src('src/Cosmos.Kernel.Plugs/System/InteropSysPlug.cs')
        self.assertRegex(s,r'\[ThreadStatic\]\s+private static int s_errno;')
        self.assertRegex(s,r'int GetErrNo\(\)\s*\{\s*return s_errno;')
        self.assertRegex(s,r'void SetErrNo\(int value\)\s*\{\s*s_errno = value;')
        self.assertNotIn('Marshal.GetLastPInvokeError()',s)
    def test_name_resolution_separates_request_name_from_returned_host_name(self):
        s=src('src/Cosmos.Kernel.Plugs/System/Net/NameResolutionPalPlug.cs')
        self.assertIn('hostName = justAddresses ? null : lookupName;',s)
        self.assertIn('TryGetCached(lookupName,',s)
        self.assertIn('Resolve(lookupName)',s)
        self.assertIn('Remember(lookupName, addresses)',s)
        self.assertNotIn('Resolve(hostName)',s)
    def test_reverse_lookup_rejects_null(self):
        s=src('src/Cosmos.Kernel.Plugs/System/Net/NameResolutionPalPlug.cs')
        self.assertRegex(s,r'TryGetNameInfo\(IPAddress addr,.*?\)\s*\{\s*ArgumentNullException.ThrowIfNull\(addr\);')
    def test_environment_name_validated(self):
        s=src('src/Cosmos.Kernel.Plugs/System/EnvironmentPlug.cs')
        self.assertIn('ArgumentException.ThrowIfNullOrEmpty(variable);',s)
    def test_no_warning_suppression(self):
        paths=['src/Cosmos.Kernel.System/Audio/AudioPlayback.cs','src/Cosmos.Kernel.HAL/DriverKit/Threading/KernelThreadLauncher.cs','src/Cosmos.Kernel.Plugs/System/InteropSysPlug.cs','src/Cosmos.Kernel.Plugs/System/Net/NameResolutionPalPlug.cs','src/Cosmos.Kernel.Plugs/System/EnvironmentPlug.cs']
        for path in paths:
            s=src(path)
            self.assertNotIn('#pragma warning disable',s)
            self.assertNotIn('[SuppressMessage(',s)
    def test_previous_regression_suite_present(self):
        self.assertTrue((ROOT/'tools/test_release_0_0_12.py').exists())

if __name__=='__main__': unittest.main()
