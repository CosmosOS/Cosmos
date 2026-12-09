#!/usr/bin/env python3
"""Unit tests for audit_cosmos_runtime. Run: python -m unittest discover -s tools -p 'test_audit_cosmos_runtime.py'."""
from __future__ import annotations

import struct
import tempfile
import unittest
from pathlib import Path

from audit_cosmos_runtime import ROOT, AuditError, collect_source_audit, inspect_elf_bytes


def elf_fixture(*, machine=62, interpreter=False, needed=False,
                instruction=b'\x90\x90\x90\x90', undefined=False):
    """Small synthetic ELF64 with one executable PT_LOAD and optional dynamic/interpreter.

    The sections are only included when an undefined symbol needs testing.
    """
    data = bytearray(1024)
    data[:16] = b'\x7fELF\x02\x01\x01' + b'\0' * 9
    phnum = 1 + int(interpreter) + int(needed)
    shnum = 3 if undefined else 0
    # Elf64_Ehdr: e_type=ET_EXEC, e_machine, e_version, entry=0x400100
    struct.pack_into('<HHIQQQIHHHHHH', data, 16, 2, machine, 1,
                     0x400100, 64, 640 if undefined else 0, 0,
                     64, 56, phnum, 64 if undefined else 0, shnum, 0)
    # PT_LOAD, PF_X|PF_R
    struct.pack_into('<IIQQQQQQ', data, 64, 1, 5, 256, 0x400100, 0,
                     len(instruction), len(instruction), 0x1000)
    data[256:256 + len(instruction)] = instruction
    i = 1
    if interpreter:
        struct.pack_into('<IIQQQQQQ', data, 64 + 56 * i, 3, 4, 320,
                         0x400200, 0, 28, 28, 1)
        data[320:348] = b'/lib64/ld-linux-x86-64.so.2\0'
        i += 1
    if needed:
        struct.pack_into('<IIQQQQQQ', data, 64 + 56 * i, 2, 4, 400,
                         0x400300, 0, 32, 32, 8)
        struct.pack_into('<qQ', data, 400, 1, 1)  # DT_NEEDED
        struct.pack_into('<qQ', data, 416, 0, 0)  # DT_NULL
    if undefined:
        # SHT_STRTAB (index 1), SHT_SYMTAB (index 2)
        names = b'\0unresolved\0'
        data[500:500 + len(names)] = names
        # symbols: null entry, then a strong/global undefined symbol
        struct.pack_into('<IBBHQQ', data, 550 + 24, 1, 0x10, 0, 0, 0, 0)
        struct.pack_into('<IIQQQQIIQQ', data, 640 + 64, 0, 3, 0, 0, 500,
                         len(names), 0, 0, 1, 0)
        struct.pack_into('<IIQQQQIIQQ', data, 640 + 128, 0, 2, 0, 0, 550,
                         48, 1, 0, 8, 24)
    return bytes(data)


class ElfAuditTests(unittest.TestCase):
    def test_static_x64_passes_structural_checks(self):
        out = inspect_elf_bytes(elf_fixture(), 'x64')
        self.assertEqual(out['structural_check'], 'PASS')
        self.assertFalse(out['has_pt_interp'])
        self.assertEqual(out['dt_needed_count'], 0)
        self.assertFalse(out['syscall_freedom_verified'])

    def test_wrong_architecture_rejected(self):
        out = inspect_elf_bytes(elf_fixture(machine=183), 'x64')
        self.assertEqual(out['structural_check'], 'FAIL')
        self.assertIn('expected x64', '; '.join(out['structural_issues']))

    def test_interpreter_rejected(self):
        out = inspect_elf_bytes(elf_fixture(interpreter=True), 'x64')
        self.assertEqual(out['structural_check'], 'FAIL')
        self.assertTrue(out['has_pt_interp'])

    def test_shared_library_dependency_rejected(self):
        out = inspect_elf_bytes(elf_fixture(needed=True), 'x64')
        self.assertEqual(out['structural_check'], 'FAIL')
        self.assertEqual(out['dt_needed_count'], 1)

    def test_undefined_global_symbol_rejected(self):
        out = inspect_elf_bytes(elf_fixture(undefined=True), 'x64')
        self.assertEqual(out['structural_check'], 'FAIL')
        self.assertEqual(out['strong_undefined_symbols'], ['unresolved'])

    def test_x64_syscall_opcode_is_review_not_automatic_failure(self):
        out = inspect_elf_bytes(elf_fixture(instruction=b'\x90\x0f\x05\xc3'), 'x64')
        self.assertEqual(out['structural_check'], 'PASS')
        self.assertEqual(out['service_call_opcode_candidate_count'], 1)
        self.assertEqual(out['service_call_opcode_candidates'][0]['virtual_address'], '0x400101')

    def test_arm64_svc_opcode_is_review_not_automatic_failure(self):
        ins = struct.pack('<II', 0xD503201F, 0xD4000001)
        out = inspect_elf_bytes(elf_fixture(machine=183, instruction=ins), 'arm64')
        self.assertEqual(out['structural_check'], 'PASS')
        self.assertEqual(out['service_call_opcode_candidate_count'], 1)
        self.assertEqual(out['service_call_opcode_candidates'][0]['instruction'], 'svc')

    def test_invalid_elf_rejected(self):
        with self.assertRaises(AuditError):
            inspect_elf_bytes(b'not an elf')

    def test_truncated_program_headers_rejected(self):
        with self.assertRaises(AuditError):
            inspect_elf_bytes(elf_fixture()[:65])

    def test_source_inspection_tracks_real_repository(self):
        report = collect_source_audit(ROOT)
        self.assertEqual(report['missing_files'], [])
        ilc = next(x for x in report['evidence'] if x['finding'].startswith('ILC uses'))
        self.assertTrue(ilc['observed'])
        self.assertGreater(ilc['line'], 1)


if __name__ == '__main__':
    unittest.main()
