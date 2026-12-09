#!/usr/bin/env python3
"""Cosmos 0.0.16 regression: do not introduce a System type into HAL.

Static check only. Windows compiler/QEMU verification remains required.
"""
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1]

class AudioFeatureLayerRegression(unittest.TestCase):
    def test_system_owns_audio_feature_gate(self):
        audio = (ROOT / 'src/Cosmos.Kernel.System/Audio/AudioManager.cs').read_text(encoding='utf-8-sig')
        self.assertIn('public static bool IsEnabled => KernelFeatures.Audio;', audio)
        self.assertNotIn('KernelThreadLauncher.AudioEnabled', audio)
        self.assertNotIn('using Cosmos.Kernel.Core;', audio)

    def test_hal_does_not_use_system_feature_symbol(self):
        hal = (ROOT / 'src/Cosmos.Kernel.HAL/DriverKit/Threading/KernelThreadLauncher.cs').read_text(encoding='utf-8-sig')
        self.assertNotIn('KernelFeatures', hal)
        self.assertNotIn('using Cosmos.Kernel.System;', hal)
        self.assertNotIn('internal static bool AudioEnabled', hal)

    def test_hal_thread_start_and_sleep_remain(self):
        hal = (ROOT / 'src/Cosmos.Kernel.HAL/DriverKit/Threading/KernelThreadLauncher.cs').read_text(encoding='utf-8-sig')
        self.assertIn('KernelThread.TryStart(entry)', hal)
        self.assertIn('SchedulerManager.Sleep(milliseconds);', hal)
        self.assertIn('current is null || current.IsIdle', hal)

    def test_previous_release_suite_tracks_current_layer_boundary(self):
        tests = (ROOT / 'tools/test_release_0_0_15.py').read_text(encoding='utf-8-sig')
        self.assertIn("self.assertNotIn('KernelFeatures', text)", tests)
        self.assertIn("self.assertIn('KernelFeatures.Audio', text)", tests)

if __name__ == '__main__':
    unittest.main()
