#!/usr/bin/env python3
"""Cosmos Gen3 source/ELF architecture audit (Python 3.8+, stdlib only).

This is an evidence-collection tool, NOT a proof of syscall freedom or a boot test.
An ELF may contain indirect calls or undecoded instructions that this tool cannot
classify. Keep architectural conclusions separate from build/link/boot evidence.
"""
from __future__ import annotations

import argparse
import datetime as dt
import json
import struct
import sys
from pathlib import Path
from typing import Any, Dict, List, Optional

ROOT = Path(__file__).resolve().parents[1]

SOURCES = {
    'ilc': 'src/Cosmos.Build.Ilc/build/Cosmos.Build.Ilc.targets',
    'sdk': 'src/Cosmos.Sdk/Sdk/Sdk.targets',
    'linker': 'src/Cosmos.Build.Common/build/Cosmos.Build.Common.targets',
    'interop_list': 'src/Cosmos.Kernel.Core/build/InteropAPI.txt',
    'file_plug': 'src/Cosmos.Kernel.Plugs/System/IO/InteropSysFilePlug.cs',
    'native_pal': 'src/Cosmos.Kernel.Core/Bridge/Interop/libSystemNative.cs',
    'architecture': 'src/Cosmos.Kernel.Contracts/KernelArchitecture.cs',
    'driver_host': 'src/Cosmos.Kernel.System/Hosting/MonolithicDriverHost.cs',
    'startup': 'src/Cosmos.Kernel.System/Kernel.cs',
}


def collect_source_audit(root: Path) -> Dict[str, Any]:
    """Report actual source evidence, including features that remain unverified."""
    evidence: List[Dict[str, Any]] = []
    missing = []
    sources = {}
    for key, relative in SOURCES.items():
        path = root / relative
        try:
            sources[key] = path.read_text(encoding='utf-8-sig')
        except OSError:
            sources[key] = ''
            missing.append(relative)

    def record(title: str, key: str, needle: str, meaning: str) -> None:
        lines = sources[key].splitlines()
        number = next((i for i, line in enumerate(lines, 1)
                       if (line.strip() == needle if key == 'interop_list' else needle in line)), None)
        evidence.append({
            'finding': title,
            'observed': number is not None,
            'file': SOURCES[key],
            'line': number,
            'meaning': meaning,
        })

    record('ILC uses a Linux target OS', 'ilc', '--targetos:linux',
           'Linux-targeted NativeAOT code paths are selected; this is more than a NuGet package label.')
    record('SDK resolves Linux-identified NativeAOT runtime pack', 'sdk',
           'Microsoft.NETCore.App.Runtime.NativeAOT.$(RuntimeIdentifier)',
           'Runtime pack follows the requested RID; its platform interfaces must be accounted for.')
    record('Kernel ELF linked without standard system libraries', 'linker', '-nostdlib',
           'Link command requests no default standard libraries; final ELF still requires independent checking.')
    record('Kernel ELF linked statically', 'linker', '-static',
           'Link command requests static linking; this alone does not establish syscall freedom.')
    record('Interop library requested as direct P/Invoke', 'interop_list', 'libSystem.Native',
           'Direct P/Invoke list is intended to resolve libSystem.Native imports at link time.')
    record('File I/O replaced by Cosmos descriptor table', 'file_plug',
           'FileDescriptorTable.Read(', 'Existing file adapter calls the Cosmos descriptor table.')
    record('Sockets currently unsupported by native PAL', 'native_pal',
           'SystemNative_Socket(', 'Existing native PAL reports socket support unavailable.')
    record('Memory-mapped files currently unsupported by native PAL', 'native_pal',
           'SystemNative_MMap(', 'Existing native PAL reports mmap support unavailable.')
    record('Microkernel is declared as an architecture', 'architecture', 'Microkernel = 1',
           'An enum value is NOT a protected microkernel implementation.')
    record('Hybrid is declared as an architecture', 'architecture', 'Hybrid = 2',
           'An enum value is NOT a functioning hybrid kernel.')
    record('Monolithic driver host invokes existing driver engine', 'driver_host',
           'DriverEngine.Start();', 'The current driver host executes within the kernel.')
    record('Kernel starts the monolithic driver host', 'startup',
           'new MonolithicDriverHost().Start();', 'Current startup does not select a microkernel or hybrid host.')

    return {
        'repository_root': str(root),
        'missing_files': missing,
        'evidence': evidence,
        'conclusion': (
            'Architecture types are declared, but isolated user-space services, IPC and '
            'separate-address-space operation have NOT been verified by this audit. '
            'Linux-targeted runtime compatibility remains a source-level dependency.'
        ),
    }


class AuditError(ValueError):
    """ELF format invalid or incomplete for structural analysis."""


def _range(data: bytes, offset: int, size: int, what: str) -> bytes:
    if offset < 0 or size < 0 or offset > len(data) or size > len(data) - offset:
        raise AuditError(f'{what}: offset/size outside file ({offset}, {size})')
    return data[offset:offset + size]


def inspect_elf_bytes(data: bytes, expected_arch: Optional[str] = None) -> Dict[str, Any]:
    """Parse ELF64 structural dependencies; scan for *candidate* service-call opcodes.

    This does not disassemble variable-length x86 instructions. Any opcode scan hit
    is a candidate (could be an immediate embedded in another instruction).
    """
    _range(data, 0, 64, 'ELF header')
    if data[:4] != b'\x7fELF':
        raise AuditError('Not an ELF file')
    if data[4] != 2:
        raise AuditError('Only ELF64 supported')
    if data[5] not in (1, 2):
        raise AuditError('Invalid ELF endianness')
    endian = '<' if data[5] == 1 else '>'
    e_type, e_machine = struct.unpack_from(endian + 'HH', data, 16)
    e_entry = struct.unpack_from(endian + 'Q', data, 24)[0]
    e_phoff, e_shoff = struct.unpack_from(endian + 'QQ', data, 32)
    e_phentsize, e_phnum, e_shentsize, e_shnum = struct.unpack_from(endian + 'HHHH', data, 54)
    arch = {62: 'x64', 183: 'arm64'}.get(e_machine, f'unknown-{e_machine}')
    issues: List[str] = []
    notes: List[str] = []
    if expected_arch and arch != expected_arch:
        issues.append(f'ELF machine is {arch}, expected {expected_arch}')
    if e_type not in (2, 3):
        issues.append(f'ELF type {e_type} is neither ET_EXEC nor ET_DYN')
    if e_phnum == 0 or e_phentsize < 56:
        raise AuditError('Missing or malformed program-header table')
    _range(data, e_phoff, e_phentsize * e_phnum, 'Program headers')

    phdrs = []
    for i in range(e_phnum):
        off = e_phoff + i * e_phentsize
        p_type, flags, offset, address, _, file_size, mem_size, _ = struct.unpack_from(
            endian + 'IIQQQQQQ', data, off)
        _range(data, offset, file_size, f'Program header {i}')
        if file_size > mem_size and p_type == 1:
            issues.append(f'PT_LOAD {i} has file size greater than memory size')
        phdrs.append({'type': p_type, 'flags': flags, 'offset': offset,
                      'vaddr': address, 'filesz': file_size})

    load_segments = [p for p in phdrs if p['type'] == 1]
    interp = [p for p in phdrs if p['type'] == 3]
    dynamics = [p for p in phdrs if p['type'] == 2]
    if not load_segments:
        issues.append('ELF has no PT_LOAD segment')
    if interp:
        issues.append('ELF has PT_INTERP: an external executable loader would be required')
    needed_count = 0
    for segment in dynamics:
        dynamic_data = _range(data, segment['offset'], segment['filesz'], 'PT_DYNAMIC')
        if len(dynamic_data) % 16 != 0:
            issues.append('PT_DYNAMIC size is not multiple of ELF64 dynamic-entry size')
        for off in range(0, len(dynamic_data) - 15, 16):
            tag, _ = struct.unpack_from(endian + 'qQ', dynamic_data, off)
            if tag == 0:
                break
            if tag == 1:  # DT_NEEDED
                needed_count += 1
    if needed_count:
        issues.append(f'ELF contains {needed_count} DT_NEEDED entry/entries (shared libraries required)')

    undefined = []
    symbol_tables = 0
    if e_shnum:
        if e_shentsize < 64:
            raise AuditError('Malformed section-header entry size')
        _range(data, e_shoff, e_shentsize * e_shnum, 'Section headers')
        shdrs = []
        for i in range(e_shnum):
            off = e_shoff + i * e_shentsize
            name, typ, flags, addr, sec_off, sec_size, link, info, alignment, entry_size = struct.unpack_from(
                endian + 'IIQQQQIIQQ', data, off)
            if typ != 8:  # SHT_NOBITS has no bytes in ELF file
                _range(data, sec_off, sec_size, f'Section header {i}')
            shdrs.append({'type': typ, 'offset': sec_off, 'size': sec_size,
                          'link': link, 'entsize': entry_size})
        for i, sec in enumerate(shdrs):
            if sec['type'] not in (2, 11):
                continue  # SHT_SYMTAB / SHT_DYNSYM
            symbol_tables += 1
            if sec['entsize'] < 24 or sec['size'] % sec['entsize']:
                raise AuditError(f'Malformed symbol table section {i}')
            if sec['link'] >= len(shdrs):
                raise AuditError(f'Symbol table {i} has invalid string table index')
            strings = shdrs[sec['link']]
            if strings['type'] != 3:  # SHT_STRTAB
                raise AuditError(f'Symbol table {i} does not reference a string table')
            table = _range(data, strings['offset'], strings['size'], 'String table')
            for j in range(sec['size'] // sec['entsize']):
                off = sec['offset'] + j * sec['entsize']
                name, info, _, shndx, _, _ = struct.unpack_from(endian + 'IBBHQQ', data, off)
                binding = info >> 4
                if shndx != 0 or binding not in (1, 10):  # STB_GLOBAL / STB_GNU_UNIQUE
                    continue  # Weak unresolved symbols need not be errors
                if name >= len(table):
                    raise AuditError(f'Symbol {j} has invalid string offset')
                end = table.find(b'\0', name)
                if end == -1:
                    raise AuditError(f'Symbol {j} has unterminated name')
                value = table[name:end].decode('utf-8', errors='replace')
                if value:
                    undefined.append(value)
    else:
        notes.append('No section headers; strong undefined-symbol audit unavailable')
    if symbol_tables == 0:
        notes.append('No symbol table; strong undefined-symbol audit unavailable')
    if undefined:
        issues.append(f'ELF has {len(undefined)} strong undefined symbol(s)')

    candidates = []
    executable = [p for p in load_segments if p['flags'] & 1]  # PF_X
    if arch == 'x64':
        patterns = [(b'\x0f\x05', 'syscall'), (b'\x0f\x34', 'sysenter'),
                    (b'\xcd\x80', 'int 0x80')]
        for p in executable:
            segment = _range(data, p['offset'], p['filesz'], 'Executable PT_LOAD')
            for pattern, name in patterns:
                cursor = 0
                while True:
                    found = segment.find(pattern, cursor)
                    if found < 0:
                        break
                    candidates.append({'instruction': name,
                                       'virtual_address': f"0x{p['vaddr'] + found:x}"})
                    cursor = found + 1
    elif arch == 'arm64':
        for p in executable:
            segment = _range(data, p['offset'], p['filesz'], 'Executable PT_LOAD')
            alignment = (-p['vaddr']) % 4
            for off in range(alignment, len(segment) - 3, 4):
                word = struct.unpack_from(endian + 'I', segment, off)[0]
                if (word & 0xFFE0001F) == 0xD4000001:
                    candidates.append({'instruction': 'svc',
                                       'virtual_address': f"0x{p['vaddr'] + off:x}"})
    if candidates:
        notes.append('Service-call opcode candidates need disassembly and classification; '
                     'raw opcode bytes alone are NOT proof of actual syscalls')

    return {
        'architecture': arch,
        'type': {2: 'ET_EXEC', 3: 'ET_DYN'}.get(e_type, f'OTHER_{e_type}'),
        'entry_point': f'0x{e_entry:x}',
        'program_headers': e_phnum,
        'load_segments': len(load_segments),
        'has_pt_interp': bool(interp),
        'dt_needed_count': needed_count,
        'strong_undefined_symbols': sorted(set(undefined))[:100],
        'symbol_tables_examined': symbol_tables,
        'service_call_opcode_candidates': candidates[:100],
        'service_call_opcode_candidate_count': len(candidates),
        'structural_issues': issues,
        'notes': notes,
        'structural_check': 'FAIL' if issues else 'PASS',
        'syscall_freedom_verified': False,
        'boot_verified': False,
    }


def render_markdown(report: Dict[str, Any]) -> str:
    source = report['source']
    out = [
        '# Cosmos Gen3: Runtime architecture audit', '',
        f"Generated: {report['generated_utc']} UTC", '',
        '## Source inspection', '',
        '| Finding | Observation | Location |', '|---|---|---|',
    ]
    for finding in source['evidence']:
        label = 'FOUND' if finding['observed'] else 'NOT FOUND'
        loc = finding['file']
        if finding['line']:
            loc += f":{finding['line']}"
        out.append(f"| {finding['finding']} | {label} | `{loc}` |")
    out.extend(['', source['conclusion'], ''])
    if source['missing_files']:
        out.extend(['**Missing required source files:**'] +
                   [f"- `{p}`" for p in source['missing_files']] + [''])
    if 'elf' in report:
        e = report['elf']
        out.extend(['## Linked ELF inspection', '',
                    f"- ELF file: `{report['elf_path']}`",
                    f"- Machine/type: {e['architecture']} / {e['type']}",
                    f"- Entry point: {e['entry_point']}",
                    f"- PT_INTERP present: {e['has_pt_interp']}",
                    f"- DT_NEEDED entries: {e['dt_needed_count']}",
                    f"- Strong undefined symbols: {', '.join(e['strong_undefined_symbols']) or '(none found)'}",
                    f"- Service-call opcode candidates: {e['service_call_opcode_candidate_count']}",
                    f"- Structural check: **{e['structural_check']}**", ''])
        for entry in e['structural_issues']:
            out.append(f'- **ISSUE:** {entry}')
        for entry in e['service_call_opcode_candidates'][:20]:
            out.append(f"- REVIEW: `{entry['instruction']}` candidate at {entry['virtual_address']}")
        for entry in e['notes']:
            out.append(f'- NOTE: {entry}')
        out.append('')
    else:
        out.extend(['## Linked ELF inspection', '',
                    '**NOT RUN:** No linked kernel ELF was supplied. Compilation/linkage independence '
                    'and boot are not established.', ''])
    out.extend(['## Verification limits', '',
                '- Source inspection is not compilation or a QEMU boot test.',
                '- No dynamic loader or shared-library dependency is a necessary check, not a '
                'complete demonstration of bare-metal correctness.',
                '- The opcode scan is heuristic, especially for x86: candidates must be '
                'disassembled and traced before concluding they are Linux system calls.',
                '- Real microkernel requirements still include protected user-mode address '
                'spaces, kernel/user transitions, IPC, drivers in isolated processes, and tests.',
                ''])
    return '\n'.join(out)


def main(argv: Optional[List[str]] = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--repo', type=Path, default=ROOT, help='Cosmos source directory')
    parser.add_argument('--elf', type=Path, help='Linked .elf to structurally inspect')
    parser.add_argument('--arch', choices=('x64', 'arm64'), help='Expected ELF architecture')
    parser.add_argument('--json', dest='json_out', type=Path, help='Write JSON report')
    parser.add_argument('--markdown', type=Path, help='Write Markdown report')
    args = parser.parse_args(argv)
    report: Dict[str, Any] = {
        'generated_utc': dt.datetime.now(dt.timezone.utc).strftime('%Y-%m-%d %H:%M:%S'),
        'source': collect_source_audit(args.repo.resolve()),
        'status': 'EVIDENCE_ONLY_NOT_ARCHITECTURE_CERTIFICATION',
    }
    if args.elf:
        try:
            report['elf'] = inspect_elf_bytes(args.elf.read_bytes(), args.arch)
            report['elf_path'] = str(args.elf.resolve())
        except (OSError, AuditError) as exc:
            print(f'ELF AUDIT FAILED: {exc}', file=sys.stderr)
            return 2
    md = render_markdown(report)
    if args.json_out:
        args.json_out.parent.mkdir(parents=True, exist_ok=True)
        args.json_out.write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    if args.markdown:
        args.markdown.parent.mkdir(parents=True, exist_ok=True)
        args.markdown.write_text(md, encoding='utf-8')
    print(md)
    if report['source']['missing_files']:
        return 2
    if 'elf' in report and report['elf']['structural_check'] != 'PASS':
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())
