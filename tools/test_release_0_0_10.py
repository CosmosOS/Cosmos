"""Static regression checks for 0.0.10 warning fixes.

These assertions check the source contracts and absence of warning hiding;
they do not substitute for a Windows build of either architecture.
"""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[1]


def read(path):
    return (ROOT / path).read_text(encoding='utf-8-sig')


class Release010Tests(unittest.TestCase):
    WRITER = 'dotnet/runtime/src/coreclr/tools/Common/Internal/NativeFormat/NativeFormatWriter.cs'
    CODES = 'src/Cosmos.Build.Analyzer.Patcher.CodeFixes/PatcherCodeFixProvider.cs'
    AUDIO = 'src/Cosmos.Kernel.System/Audio/AudioPlayback.cs'

    def test_override_matches_nullable_system_object_equals_contract(self):
        writer = read(self.WRITER)
        self.assertEqual(writer.count('public override bool Equals(object? obj)'), 16)
        self.assertEqual(writer.count('public override bool Equals(object? other)'), 1)
        self.assertNotRegex(writer, r'override bool Equals\(object (?:other|obj)\)')

    def test_failed_as_cast_is_explicitly_nullable(self):
        writer = read(self.WRITER)
        for typ in ['Tuple', 'StringConstant', 'RelativeOffsetSignature',
                    'OffsetSignature', 'ExternalTypeSignature', 'MethodSignature',
                    'MethodSigSignature', 'ModifierTypeSignature', 'VariableTypeSignature',
                    'InstantiationTypeSignature', 'MDArrayTypeSignature']:
            with self.subTest(typ=typ):
                self.assertIn(f'{typ}? other = obj as {typ};', writer)
                self.assertNotIn(f'{typ} other = obj as {typ};', writer)

    def test_sparse_writer_still_supports_null_entries_and_children(self):
        writer = read(self.WRITER)
        self.assertIn('private List<Vertex?> _entries;', writer)
        self.assertIn('private Vertex? _first;', writer)
        self.assertIn('private Vertex? _second;', writer)
        self.assertIn('private Vertex? ExpandBlock(', writer)
        self.assertIn('private Vertex? _vertex;', writer)
        self.assertIn('_entries.Add(null)', writer)
        self.assertIn('new VertexLeaf(vertex: null, leafIndex: BlockSize)', writer)
        self.assertIn('_vertex?.Save(writer)', writer)
        self.assertIn('_first?.Save(writer)', writer)

    def test_nullable_branch_placement_is_guarded(self):
        writer = read(self.WRITER)
        self.assertIn('if (first == null && second is not null && secondIsLeaf)', writer)
        self.assertIn('if (second == null && first is not null && firstIsLeaf)', writer)
        self.assertIn('_section.Place(second);', writer)
        self.assertIn('_section.Place(first);', writer)

    def test_optional_tuple_element_matches_constructor(self):
        writer = read(self.WRITER)
        self.assertIn('private Vertex? _item3;', writer)
        self.assertIn('public Tuple(Vertex item1, Vertex item2, Vertex? item3 = null)', writer)
        self.assertIn('_item3?.Save(writer)', writer)

    def test_unifier_looks_up_non_null_values(self):
        writer = read(self.WRITER)
        self.assertIn('if (_unifier.TryGetValue(vertex, out existing) && existing is not null)', writer)
        self.assertIn('if (_placedMap.TryGetValue(vertex, out placedVertex) && placedVertex is not null)', writer)

    def test_codefix_provider_checks_nullable_project_path_and_names(self):
        code = read(self.CODES)
        self.assertIn('projectPath is null || string.IsNullOrWhiteSpace(projectPath)', code)
        self.assertIn('expectedName is null || string.IsNullOrWhiteSpace(expectedName)', code)
        self.assertIn('methodName is null || string.IsNullOrWhiteSpace(methodName)', code)
        self.assertIn('className is null || string.IsNullOrWhiteSpace(className)', code)

    def test_audio_uses_system_facade_for_scheduler(self):
        code = read(self.AUDIO)
        self.assertIn('using Cosmos.Kernel.System.Diagnostics;', code)
        self.assertIn('!KernelFeatures.Scheduler || !SchedulerDiagnostics.IsRunning', code)
        self.assertNotIn('CosmosFeatures.SchedulerEnabled', code)

    def test_no_added_warning_suppression(self):
        for name in [self.WRITER, self.CODES, self.AUDIO]:
            code = read(name)
            with self.subTest(path=name):
                self.assertNotIn('#pragma warning disable', code)
                self.assertNotIn('[SuppressMessage(', code)
                self.assertNotIn('NoWarn>', code)

    def test_manifest_targets_existing_dotnet_source(self):
        core = read('src/Cosmos.Kernel.Core/Cosmos.Kernel.Core.csproj')
        self.assertIn(r'Internal\NativeFormat\*.cs', core)
        self.assertTrue((ROOT / self.WRITER).is_file())


if __name__ == '__main__':
    unittest.main()
