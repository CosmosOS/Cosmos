"""Source-contract regression checks for the Cosmos 0.0.9 warning/correctness slice.

These do not substitute for compiling both x64 and ARM64 on Windows.
"""
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1]


def source(relative):
    return (ROOT / relative).read_text(encoding="utf-8-sig")


class Release009Tests(unittest.TestCase):
    def test_idle_timer_wakes_sleepers_before_early_return(self):
        code = source("src/Cosmos.Kernel.Core/Scheduler/SchedulerManager.cs")
        begin = code.index("internal static void OnTimerInterrupt(")
        section = code[begin:code.index("private static void CheckSleepingThreads()", begin)]
        self.assertLess(section.index("CheckSleepingThreads();"), section.index("if (state.CurrentThread is null)"))
        self.assertNotIn("CheckSleepingThreads(elapsedNs)", code)

    def test_pinned_heap_drops_only_the_unused_private_flag_parameter(self):
        code = source("src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.PinnedHeap.cs")
        caller = source("src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.cs")
        self.assertIn("AllocPinnedObject(nint size)", code)
        self.assertIn("AllocPinnedObject(size);", caller)
        self.assertIn("GC_ALLOC_FLAGS.GC_ALLOC_PINNED_OBJECT_HEAP", caller)
        self.assertIn("RegisterNewObject", caller)

    def test_arm64_fatal_log_writes_interrupt_identifier(self):
        code = source("src/Cosmos.Kernel.Core.ARM64/Cpu/ARM64InterruptController.cs")
        fragment = code[code.index("private static void HandleFatalException("):]
        self.assertIn("Serial.WriteHex(interrupt)", fragment)

    def test_font_data_is_readonly_span_and_consumer_matches(self):
        font = source("src/Cosmos.Kernel.System/Graphics/Fonts/Font.cs")
        canvas = source("src/Cosmos.Kernel.System/Graphics/Canvas.cs")
        api = source("src/Cosmos.Kernel.System/PublicAPI.Unshipped.txt")
        self.assertIn("public ReadOnlySpan<byte> Data => _data;", font)
        self.assertIn("ReadOnlySpan<byte> data = font.Data;", canvas)
        self.assertIn("Font.Data.get -> System.ReadOnlySpan<byte>", api)
        self.assertNotIn("Font.Data.get -> byte[]!", api)

    def test_synthetic_data_is_writable_span_and_api_matches(self):
        code = source("src/Cosmos.Kernel.HAL/DriverKit/Buses/Synthetic/SyntheticAccess.cs")
        api = source("src/Cosmos.Kernel.HAL/PublicAPI.Unshipped.txt")
        self.assertIn("public Span<byte> Data => _data;", code)
        self.assertIn("SyntheticAccess.Data.get -> System.Span<byte>", api)
        self.assertNotIn("SyntheticAccess.Data.get -> byte[]!", api)

    def test_no_new_warning_disabling_in_changed_sources(self):
        changed = [
            "src/Cosmos.Kernel.Core/Scheduler/SchedulerManager.cs",
            "src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.cs",
            "src/Cosmos.Kernel.Core/Memory/GarbageCollector/GarbageCollector.PinnedHeap.cs",
            "src/Cosmos.Kernel.Core.ARM64/Cpu/ARM64InterruptController.cs",
            "src/Cosmos.Kernel.System/Graphics/Canvas.cs",
            "src/Cosmos.Kernel.System/Graphics/Fonts/Font.cs",
            "src/Cosmos.Kernel.HAL/DriverKit/Buses/Synthetic/SyntheticAccess.cs",
        ]
        for path in changed:
            with self.subTest(path=path):
                code = source(path)
                # GC's CS8500 pragma predates this release and was not added here.
                existing = 1 if path.endswith("GarbageCollector/GarbageCollector.cs") else 0
                self.assertEqual(code.count("#pragma warning disable"), existing)
                self.assertNotIn("SuppressMessage(", code)


if __name__ == "__main__":
    unittest.main()
