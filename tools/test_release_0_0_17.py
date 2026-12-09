#!/usr/bin/env python3
"""Regression checks for 0.0.17: file-PAL error and brace corrections.

These source checks do not replace running the Roslyn compiler on Windows.
"""
from pathlib import Path
import re
import unittest

ROOT = Path(__file__).resolve().parents[1]
TABLE = ROOT / 'src/Cosmos.Kernel.Plugs/System/IO/FileDescriptorTable.cs'
PLUG = ROOT / 'src/Cosmos.Kernel.Plugs/System/IO/InteropSysFilePlug.cs'

class FilePalRegression(unittest.TestCase):
    def test_exact_copy_length_returns_success(self):
        text = TABLE.read_text(encoding='utf-8-sig')
        copy = text.split('internal static PalError CopyDescriptor(', 1)[1].split('internal static void WriteConsole(', 1)[0]
        self.assertRegex(copy, r'remaining\s*-=\s*read;')
        self.assertRegex(copy, r'total\s*\+=\s*\(int\)written;')
        self.assertRegex(copy, r'\n\s*return PalError.SUCCESS;\n\s*}\n\s*/// <summary>Routes')

    def test_copy_rejects_bad_descriptors_and_negative_counts(self):
        copy = TABLE.read_text(encoding='utf-8-sig').split('internal static PalError CopyDescriptor(', 1)[1].split('internal static void WriteConsole(',1)[0]
        self.assertIn('!source.Readable || !destination.Writable', copy)
        self.assertIn('return PalError.EBADF;', copy)
        self.assertIn('if (sourceLength < 0)', copy)
        self.assertIn('return PalError.EINVAL;', copy)
        self.assertIn('return PalError.ENOSPC;', copy)

    def test_lock_paths_have_braces(self):
        text=TABLE.read_text(encoding='utf-8-sig')
        for condition in ('if (file is null)', 'if (unlock ? (exclusive || shared) : (exclusive == shared))',
                          'if ((operation & ~(Shared | Exclusive | NonBlocking | Unlock)) != 0)',
                          'if (offset < 0 || length < 0 || length > long.MaxValue - offset ||'):
            with self.subTest(condition=condition):
                self.assertIn(condition, text)
        self.assertEqual(len(re.findall(r'(?m)^\s*if \(file is null\)\s*return',text)),0)
        self.assertIn('if (held.Descriptor != fd && held.Path == file.Path &&', text)
        self.assertRegex(text, r'\(held.Exclusive \|\| exclusive\)\)\n\s*\{\n\s*return PalError.EAGAIN;')

    def test_file_pal_runtime_checks_have_braces(self):
        text=PLUG.read_text(encoding='utf-8-sig')
        for body in ('return Fail(PalError.EINVAL);', 'return Fail(error);', 'return Fail(PalError.EEXIST);', 'return 0;', 'return false;'):
            with self.subTest(body=body):
                self.assertIn(body, text)
        # No inline one-line if returns remain in the revised file.
        self.assertFalse(re.search(r'(?m)^\s*if \(.*\)\s+return\s',text))
        self.assertIn('if (times == null)\n        {\n            return false;\n        }', text)

    def test_every_if_in_repaired_files_uses_braces(self):
        for path in (TABLE, PLUG):
            lines = path.read_text(encoding='utf-8-sig').splitlines()
            for index, line in enumerate(lines):
                stripped = line.strip()
                if not (stripped.startswith('if (') or stripped.startswith('else if (')):
                    continue
                depth = 0
                end_line = end_col = None
                for j in range(index, len(lines)):
                    col = lines[j].index('if (') + 4 if j == index else 0
                    for k in range(col, len(lines[j])):
                        ch = lines[j][k]
                        if ch == '(':
                            depth += 1
                        elif ch == ')':
                            if depth == 0:
                                end_line, end_col = j, k
                                break
                            depth -= 1
                    if end_line is not None:
                        break
                self.assertIsNotNone(end_line, f'{path.name}:{index + 1} unmatched if')
                remainder = lines[end_line][end_col + 1:].strip()
                if not remainder:
                    remainder = next((x.strip() for x in lines[end_line + 1:] if x.strip()), '')
                self.assertTrue(remainder.startswith('{'), f'{path.name}:{index + 1} missing braces')

    def test_no_warning_suppressions_were_added(self):
        for path in (TABLE,PLUG):
            text=path.read_text(encoding='utf-8-sig')
            self.assertNotIn('#pragma warning disable',text)
            self.assertNotIn('SuppressMessage(',text)

if __name__=='__main__':
    unittest.main()
