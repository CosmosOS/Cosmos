#!/usr/bin/env python3
"""BSD-3-Clause. Gen3 persistent command disk.
FAT32 geometry, MBR and directory initialization adapted from Cosmospolitan
0.2.79 tools/Cosmos.BootDiskBuilder/Program.cs (ProjectLithos).

Run from the repository root. No physical-disk access, third-party packages,
administrator privileges, or guest filesystem reformatting. Host installation
is offline, takes the updater lock and commits a verified shadow image.
"""
import argparse
import contextlib
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import struct
import sys
import subprocess
import tempfile

SECTOR = 512
START = 2048
SECTORS = 1048576
SIZE = (START + SECTORS) * SECTOR
RESERVED = 32
FAT_SECTORS = 1024
FAT_BYTES = FAT_SECTORS * SECTOR
SPC = 8
CLUSTER = SECTOR * SPC
DATA_START = START + RESERVED + 2 * FAT_SECTORS
LAST_CLUSTER = (SECTORS - RESERVED - 2 * FAT_SECTORS) // SPC + 1
OEM = b'GEN3CMD '
LABEL = b'GEN3COMMAND'
SERIAL = 0x33444D43
MASK = 0x0FFFFFFF
EOC = MASK
MAX_ELF = 8 * 1024 * 1024
DISK_REL = Path('Disks/Gen3-Commands.img')


def put16(buf, offset, val):
    struct.pack_into('<H', buf, offset, val)


def put32(buf, offset, val):
    struct.pack_into('<I', buf, offset, val)


def u16(buf, offset):
    return struct.unpack_from('<H', buf, offset)[0]


def u32(buf, offset):
    return struct.unpack_from('<I', buf, offset)[0]


def read_at(f, pos, count):
    f.seek(pos)
    data = f.read(count)
    if len(data) != count:
        raise ValueError('Short image read')
    return data


def write_at(f, pos, data):
    if pos < 0 or pos + len(data) > SIZE:
        raise ValueError('Image write outside command disk')
    f.seek(pos)
    f.write(data)


def cluster_pos(cluster):
    if not 2 <= cluster <= LAST_CLUSTER:
        raise ValueError('Cluster out of range')
    return (DATA_START + (cluster - 2) * SPC) * SECTOR


def mbr():
    b = bytearray(SECTOR)
    p = 446
    b[p+1:p+4] = b'\xfe\xff\xff'
    b[p+4] = 0x0c
    b[p+5:p+8] = b'\xfe\xff\xff'
    put32(b, p+8, START)
    put32(b, p+12, SECTORS)
    b[510:512] = b'\x55\xaa'
    return b


def boot_sector():
    b = bytearray(SECTOR)
    b[0:3] = b'\xeb\x58\x90'
    b[3:11] = OEM
    put16(b, 11, SECTOR)
    b[13] = SPC
    put16(b, 14, RESERVED)
    b[16] = 2
    b[21] = 0xf8
    put16(b, 24, 63)
    put16(b, 26, 255)
    put32(b, 28, START)
    put32(b, 32, SECTORS)
    put32(b, 36, FAT_SECTORS)
    put32(b, 44, 2)
    put16(b, 48, 1)
    put16(b, 50, 6)
    b[64], b[66] = 0x80, 0x29
    put32(b, 67, SERIAL)
    b[71:82] = LABEL
    b[82:90] = b'FAT32   '
    b[510:512] = b'\x55\xaa'
    return b


def fsinfo():
    b = bytearray(SECTOR)
    put32(b, 0, 0x41615252)
    put32(b, 484, 0x61417272)
    # Unknown counts: guest or host can allocate from the actual FAT.
    put32(b, 488, 0xffffffff)
    put32(b, 492, 0xffffffff)
    put32(b, 508, 0xaa550000)
    return b


def entry(name, attrs, cluster, size=0):
    if len(name) != 11:
        raise ValueError('Expected 11-byte FAT short name')
    b = bytearray(32)
    b[:11] = name
    b[11] = attrs
    put16(b, 20, cluster >> 16)
    put16(b, 26, cluster & 0xffff)
    put32(b, 28, size)
    # 2026-01-01, 00:00, valid DOS date rather than an invalid zero date.
    for p in (16, 18, 24):
        put16(b, p, ((2026 - 1980) << 9) | (1 << 5) | 1)
    return b


def directory(*entries):
    data = b''.join(entries)
    if len(data) >= CLUSTER:
        raise ValueError('Initial directory too large')
    return data.ljust(CLUSTER, b'\0')


def write_fat(f, fat):
    for i in range(2):
        write_at(f, (START + RESERVED + i * FAT_SECTORS) * SECTOR, fat)
    for i in (1, 7):
        write_at(f, (START + i) * SECTOR, fsinfo())


def initialize(f):
    f.truncate(SIZE)
    write_at(f, 0, mbr())
    for i in (0, 6):
        write_at(f, (START + i) * SECTOR, boot_sector())
    fat = bytearray(FAT_BYTES)
    put32(fat, 0, 0x0ffffff8)
    for c in (1, 2, 3, 4, 5):
        put32(fat, c*4, EOC)
    write_fat(f, fat)
    write_at(f, cluster_pos(2), directory(entry(LABEL, 8, 0),
              entry(b'COMMAND    ', 0x10, 3), entry(b'CONFIG     ', 0x10, 4)))
    write_at(f, cluster_pos(3), directory(entry(b'.          ', 0x10, 3),
              entry(b'..         ', 0x10, 0)))
    config = b'/System/Command\r\n'
    write_at(f, cluster_pos(4), directory(entry(b'.          ', 0x10, 4),
              entry(b'..         ', 0x10, 0), entry(b'PATH    CFG', 0x20, 5, len(config))))
    write_at(f, cluster_pos(5), config.ljust(CLUSTER, b'\0'))
    f.flush()
    os.fsync(f.fileno())


def validate(f):
    if os.fstat(f.fileno()).st_size != SIZE:
        raise ValueError('Existing disk has unexpected length; no changes made')
    m = read_at(f, 0, SECTOR)
    if m[446:] != mbr()[446:]:
        raise ValueError('Existing disk partition geometry changed; no changes made')
    expected = boot_sector()
    for sector in (0, 6):
        b = read_at(f, (START + sector) * SECTOR, SECTOR)
        # Complete BPB layout/identity; boot code outside the BPB is irrelevant.
        if b[3:90] != expected[3:90] or b[510:512] != expected[510:512]:
            raise ValueError('Existing disk identity or FAT32 geometry changed; no changes made')
    fat = bytearray(read_at(f, (START + RESERVED) * SECTOR, FAT_BYTES))
    if fat != read_at(f, (START + RESERVED + FAT_SECTORS) * SECTOR, FAT_BYTES):
        raise ValueError('FAT mirrors differ; no changes made')
    if u32(fat, 0) & MASK != 0x0ffffff8 or u32(fat, 2*4) & MASK == 0:
        raise ValueError('Invalid reserved FAT entries')
    return fat


def chain(fat, first):
    seen = set()
    c = first
    while True:
        cluster_pos(c)
        if c in seen:
            raise ValueError('FAT chain cycles')
        seen.add(c)
        yield c
        n = u32(fat, c*4) & MASK
        if n >= 0x0ffffff8:
            return
        if not 2 <= n <= LAST_CLUSTER:
            raise ValueError('Invalid FAT chain link')
        c = n


def lfn_checksum(short):
    checksum = 0
    for byte in short:
        checksum = (((checksum & 1) << 7) + (checksum >> 1) + byte) & 255
    return checksum


def short_display(raw):
    raw = (b'\xe5' + raw[1:]) if raw[0] == 5 else raw
    stem = raw[:8].rstrip(b' ').decode('cp437')
    extension = raw[8:].rstrip(b' ').decode('cp437')
    return stem + ('.' + extension if extension else '')


def decode_lfn(rows, short):
    if not rows:
        return None
    count = len(rows)
    if count > 20 or rows[0][0] != (0x40 | count):
        raise ValueError('Malformed FAT long-filename sequence')
    checksum = lfn_checksum(short)
    for i, row in enumerate(rows):
        expected = (count - i) | (0x40 if i == 0 else 0)
        if row[0] != expected or row[12] != 0 or row[13] != checksum or row[26:28] != b'\0\0':
            raise ValueError('Malformed FAT long-filename metadata or checksum')
    raw = b''.join(row[1:11] + row[14:26] + row[28:32] for row in reversed(rows))
    units = struct.unpack('<' + 'H' * (len(raw)//2), raw)
    if 0 in units:
        end = units.index(0)
        if any(unit not in (0xffff, 0) for unit in units[end+1:]):
            raise ValueError('Malformed FAT long-filename padding')
        units = units[:end]
    if not 1 <= len(units) <= 255 or 0xffff in units:
        raise ValueError('Malformed FAT long-filename length')
    name = struct.pack('<' + 'H'*len(units), *units).decode('utf-16-le', errors='strict')
    if any(c in name for c in '/\\:*?"<>|') or any(ord(c) < 32 for c in name):
        raise ValueError('Invalid FAT long-filename characters')
    return name


def scan_directory(f, fat, start, aliases=None):
    """Preserve all existing LFN rows and return short records/free slot/chain.
    If supplied, aliases maps case-folded short and validated long names to
    their short records. Malformed or ambiguous directory metadata is refused.
    """
    clusters = list(chain(fat, start))
    live = {}
    names = {} if aliases is None else aliases
    first_free = None
    pending = []
    for c in clusters:
        base = cluster_pos(c)
        data = read_at(f, base, CLUSTER)
        for i in range(0, CLUSTER, 32):
            row = data[i:i+32]
            if row[0] in (0, 0xe5) and pending:
                raise ValueError('Orphaned FAT long-filename sequence')
            if row[0] == 0:
                if first_free is None and i + 32 < CLUSTER:
                    first_free = base+i
                return live, first_free, clusters
            if row[0] == 0xe5:
                if first_free is None:
                    first_free = base+i
                continue
            if row[11] == 0x0f:
                pending.append(row)
                if len(pending) > 20:
                    raise ValueError('Oversized FAT long-filename chain')
                continue
            name = row[:11]
            if name in live:
                raise ValueError('Duplicate directory entry')
            long_name = decode_lfn(pending, name)
            pending.clear()
            live[name] = row
            if row[11] & 8:  # volume label is not an executable namespace entry
                continue
            for alias in (short_display(name), long_name):
                if alias is None:
                    continue
                key = alias.casefold()
                if key in names and names[key] != name:
                    raise ValueError('Ambiguous FAT directory name: ' + alias)
                names[key] = name
    if pending:
        raise ValueError('Orphaned FAT long-filename sequence')
    return live, first_free, clusters


def entry_cluster(row):
    return ((u16(row, 20) << 16) | u16(row, 26)) & MASK


def read_payload(f, fat, row):
    length = u32(row, 28)
    if length > MAX_ELF or not length:
        raise ValueError('Invalid executable length')
    clusters = list(chain(fat, entry_cluster(row)))
    if len(clusters) != (length+CLUSTER-1)//CLUSTER:
        raise ValueError('File size and allocation disagree')
    return b''.join(read_at(f, cluster_pos(c), CLUSTER) for c in clusters)[:length]


def install_on_shadow(f, data, name):
    fat = validate(f)
    root, _, root_chain = scan_directory(f, fat, 2)
    row = root.get(b'COMMAND    ')
    if row is None or row[11] != 0x10:
        raise ValueError('COMMAND directory absent')
    aliases = {}
    command, slot, command_chain = scan_directory(f, fat, entry_cluster(row), aliases)
    if set(root_chain) & set(command_chain):
        raise ValueError('Overlapping directory chains')
    if name in command or short_display(name).casefold() in aliases:
        raise ValueError('File exists; remove it explicitly from Cosmos before redeploying')
    if slot is None:
        raise ValueError('COMMAND directory has no safe free slot')
    count = (len(data)+CLUSTER-1)//CLUSTER
    available = []
    for c in range(2, LAST_CLUSTER+1):
        if u32(fat, c*4) & MASK == 0:
            available.append(c)
            if len(available) == count:
                break
    if len(available) != count:
        raise ValueError('Insufficient free space')
    for i, c in enumerate(available):
        write_at(f, cluster_pos(c), data[i*CLUSTER:(i+1)*CLUSTER].ljust(CLUSTER, b'\0'))
        put32(fat, 4*c, available[i+1] if i+1 < count else EOC)
    write_fat(f, fat)
    if read_at(f, slot, 1) == b"\0":
        write_at(f, slot+32, b"\0")  # preserve the directory end marker
    write_at(f, slot, entry(name, 0x20, available[0], len(data)))
    f.flush()
    os.fsync(f.fileno())
    fat = validate(f)
    command, _, _ = scan_directory(f, fat, entry_cluster(row))
    if read_payload(f, fat, command[name]) != data:
        raise ValueError('Host deployment readback mismatch')


def valid_image_path(root):
    if not (root/'src').is_dir() or not (root/'global.json').is_file():
        raise ValueError('Run from the Cosmos-Gen3 repository root')
    disk = root / DISK_REL
    if disk.parent.is_symlink() or disk.is_symlink():
        raise ValueError('Symlinked disk paths are refused')
    disk.parent.mkdir(exist_ok=True)
    if disk.exists() and (not disk.is_file() or not stat.S_ISREG(disk.stat().st_mode)):
        raise ValueError('Command disk must be a regular image file')
    return disk


def ensure(disk):
    if disk.exists():
        with disk.open('rb') as f:
            validate(f)
        print('PASS command disk: existing FAT32 image retained')
        return
    temp = disk.with_suffix('.img.creating')
    # O_EXCL prevents overwriting an interrupted or foreign image.
    with temp.open('xb') as f:
        initialize(f)
    with temp.open('rb') as f:
        validate(f)
    # The caller holds the updater lock. Never replace an existing disk.
    if disk.exists():
        raise ValueError('Disk appeared during creation; refusing replacement')
    temp.rename(disk)
    print('PASS command disk: created persistent FAT32 image')


@contextlib.contextmanager
def updater_lock(root):
    lock = root/'artifacts/.updater-lock'
    lock.parent.mkdir(exist_ok=True)
    try:
        lock.mkdir()
    except FileExistsError:
        raise ValueError('Updater/QEMU active or stale lock: close QEMU and inspect lock before deploying')
    try:
        yield
    finally:
        lock.rmdir()


def validate_elf(data, dest):
    if not re.fullmatch(r'[A-Z0-9_]{1,8}\.ELF', dest):
        raise ValueError('Destination must be an uppercase 8.3 ELF filename, e.g. HELLO.ELF')
    if (len(data) < 64 or len(data) > MAX_ELF or data[:7] != b'\x7fELF\x02\x01\x01'
            or u16(data,16) != 2 or u16(data,18) != 62):
        raise ValueError('Expected a bounded static x64 ET_EXEC ELF file (not a Windows EXE)')
    return dest[:-4].ljust(8).encode('ascii') + b'ELF', data


def read_elf(source, dest):
    with source.open('rb') as f:
        data = f.read(MAX_ELF+1)
    return validate_elf(data, dest)


def command_entries(f):
    fat = validate(f)
    root, _, root_chain = scan_directory(f, fat, 2)
    row = root.get(b'COMMAND    ')
    if row is None or row[11] != 0x10:
        raise ValueError('COMMAND directory absent')
    aliases = {}
    rows, _, clusters = scan_directory(f, fat, entry_cluster(row), aliases)
    if set(root_chain) & set(clusters):
        raise ValueError('Overlapping directory chains')
    return fat, rows, aliases


def verify_cluster_ownership(f, fat):
    # Refuse cross-linked files or directories anywhere on the command volume
    # before replacing file data. Never traverse "." or ".." aliases.
    owned = set()
    directories = [2]
    while directories:
        start = directories.pop()
        rows, _, clusters = scan_directory(f, fat, start)
        for cluster in clusters:
            if cluster in owned:
                raise ValueError('Cross-linked FAT allocation; no replacement made')
            owned.add(cluster)
        for name, row in rows.items():
            if name in (b'.          ', b'..         ') or row[11] & 8:
                continue
            first = entry_cluster(row)
            if row[11] & 0x10:
                directories.append(first)
                continue
            length = u32(row, 28)
            if not length and not first:
                continue
            file_chain = list(chain(fat, first))
            if len(file_chain) != (length+CLUSTER-1)//CLUSTER:
                raise ValueError('File size and allocation disagree; no replacement made')
            for cluster in file_chain:
                if cluster in owned:
                    raise ValueError('Cross-linked FAT allocation; no replacement made')
                owned.add(cluster)


def replace_on_shadow(f, name, previous, data):
    # Today's two manifest profiles are always 1024 bytes. Preserve the FAT,
    # directory entry and any long-filename alias instead of reallocating.
    fat, rows, aliases = command_entries(f)
    short = aliases.get(short_display(name).casefold())
    if short is None:
        raise ValueError('Replacement target disappeared')
    row = rows[short]
    if (row[11] & 0x18 or read_payload(f, fat, row) != previous or
            len(previous) != len(data)):
        raise ValueError('Replacement target changed or size differs')
    for i, cluster in enumerate(chain(fat, entry_cluster(row))):
        write_at(f, cluster_pos(cluster), data[i*CLUSTER:(i+1)*CLUSTER])
    f.flush()
    os.fsync(f.fileno())
    fat, rows, _ = command_entries(f)
    if read_payload(f, fat, rows[short]) != data:
        raise ValueError('Replacement readback mismatch')


def deploy_many(disk, items, identical_ok=False, replacements=None):
    """Verified batch; exact previous bytes authorize manifest replacements."""
    replacements = replacements or {}
    if not disk.is_file():
        raise ValueError('Create the command disk by running update build first')
    needed = []
    with disk.open('rb') as original:
        fat, rows, aliases = command_entries(original)
        seen = set()
        for name, data in items:
            label = short_display(name)
            key = label.casefold()
            if key in seen:
                raise ValueError('Duplicate requested command: ' + label)
            seen.add(key)
            existing = aliases.get(key)
            if existing is not None:
                row = rows[existing]
                if identical_ok and (row[11] & 0x18) == 0 and read_payload(original, fat, row) == data:
                    print('PASS host deployment: unchanged /System/Command/' + label)
                    continue
                previous = replacements.get(key)
                if (previous is not None and (row[11] & 0x18) == 0 and
                        read_payload(original, fat, row) == previous and
                        len(previous) == len(data)):
                    needed.append((name, data, previous))
                    continue
                raise ValueError('File exists with conflicting or unapproved contents: ' + label +
                                 '; preserve it or explicitly remove it before deploying')
            needed.append((name, data, None))
    if not needed:
        return
    shadow = disk.with_suffix('.img.installing')
    owned = False
    try:
        with disk.open('rb') as old:
            validate(old)
            with shadow.open('xb+') as new:
                owned = True
                new.truncate(SIZE)
                old.seek(0)
                pos = 0
                zero_block = bytes(1024*1024)
                while pos < SIZE:
                    block = old.read(min(1024*1024, SIZE-pos))
                    if not block:
                        raise ValueError('Original image changed during read')
                    if block != zero_block[:len(block)]:
                        write_at(new, pos, block)
                    pos += len(block)
                if any(previous is not None for _, _, previous in needed):
                    verify_cluster_ownership(new, validate(new))
                for name, data, previous in needed:
                    if previous is None:
                        install_on_shadow(new, data, name)
                    else:
                        replace_on_shadow(new, name, previous, data)
        # Original remains untouched if any build, admission or readback fails.
        os.replace(shadow, disk)
        owned = False
    finally:
        if owned:
            shadow.unlink()
    for name, _, previous in needed:
        action = 'replaced ' if previous is not None else ''
        print('PASS host deployment: ' + action + '/System/Command/' + short_display(name))


def deploy(disk, source, dest):
    deploy_many(disk, [read_elf(source, dest)])


def profile_entry(data, name):
    # Current manifest modes are the fixed-slot static x64 profiles.
    validate_elf(data, name.upper())
    if len(data) != 1024:
        raise ValueError('Invalid command profile size: ' + name)
    entry = struct.unpack_from('<Q', data, 24)[0]
    base = entry - 0x100
    if base < 0x400000 or base >= 0x800000000000 or base % (1 << 39) != 0x400000:
        raise ValueError('Invalid diagnostic slot in ' + name)
    return entry


def select_entry(disk, fallback=None):
    # Keep the verified manifest slot stable across builds, even if a guest
    # diagnostic reference uses a different slot. The kernel validates and
    # rebases approved command profiles when launching them.
    if fallback is not None:
        return fallback
    with disk.open('rb') as f:
        fat, rows, aliases = command_entries(f)
        for key in ('hello.elf', 'host.elf'):
            short = aliases.get(key)
            if short is None:
                continue
            row = rows[short]
            if row[11] & 0x18:
                raise ValueError('Diagnostic reference is not a regular ELF: ' + key)
            return profile_entry(read_payload(f, fat, row), key)
    print('INFO command deployment: using portable command slot 0x400100; live gate validates and rebases')
    return 0x400100


def cache_directory(root):
    # Generated outputs are deliberately outside the Git source tree.
    artifacts = root/'artifacts'
    cache = artifacts/'gen3-command-cache'
    for path in (artifacts, cache):
        if path.is_symlink() or (path.exists() and not path.is_dir()):
            raise ValueError('Invalid or linked command cache directory: ' + str(path))
        path.mkdir(exist_ok=True)
    return cache


def cached_command(path, name):
    if path.is_symlink() or (path.exists() and not path.is_file()):
        raise ValueError('Invalid or linked cached executable: ' + name)
    if not path.exists():
        return None
    return read_elf(path, name)[1]


def save_cached_command(path, data):
    # All callers hold the updater lock. Write and validate a new file
    # before publishing it; never silently overwrite a pre-existing cache.
    with tempfile.TemporaryDirectory(prefix='.command-', dir=path.parent) as temporary:
        staged = Path(temporary)/path.name
        with staged.open('xb') as f:
            f.write(data)
            f.flush()
            os.fsync(f.fileno())
        if read_elf(staged, path.name)[1] != data:
            raise ValueError('Cached command readback mismatch: ' + path.name)
        if path.exists() or path.is_symlink():
            raise ValueError('Command cache appeared during build: ' + path.name)
        staged.rename(path)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def digest_valid(value):
    return isinstance(value, str) and re.fullmatch(r'[0-9a-f]{64}', value) is not None


def regular_bytes(path):
    if path.is_symlink() or not path.is_file():
        raise ValueError('Expected regular build input: ' + str(path))
    return path.read_bytes()


def fingerprint(root, project, command, extra, entry):
    # Hash individual manifest records, not the whole manifest: adding an
    # unrelated command must not invalidate existing artifacts.
    files = {
        project/'Program.cs', project/'Gen3ElfBuilder.csproj',
        project/'Directory.Build.props', project/'Directory.Build.targets',
        Path('src/Cosmos.Kernel.System/Processes/Elf/Gen3StaticElfImage.cs'),
        Path('global.json'),
    }
    # Include additional project C# source files as the host tool evolves.
    for folder, dirs, names in os.walk(root/project, followlinks=False):
        dirs[:] = sorted(n for n in dirs if n not in ('bin', 'obj', '.git', 'Messages'))
        for name in names:
            if name.endswith('.cs'):
                files.add((Path(folder)/name).relative_to(root))
    files.update(Path(name) for name in extra)
    inputs = {name.as_posix(): sha(regular_bytes(root/name)) for name in sorted(files)}
    descriptor = {'schema': 1, 'entry': entry, 'command': command, 'inputs': inputs}
    return sha(json.dumps(descriptor, sort_keys=True, separators=(',', ':')).encode('utf-8'))


def atomic_file(path, data):
    # The updater lock covers the whole operation. Persist a complete file
    # before replacing an output/receipt; reject linked/non-file targets.
    if path.is_symlink() or (path.exists() and not path.is_file()):
        raise ValueError('Invalid or linked cache path: ' + str(path))
    with tempfile.TemporaryDirectory(prefix='.command-', dir=path.parent) as temporary:
        staged = Path(temporary)/path.name
        with staged.open('xb') as f:
            f.write(data)
            f.flush()
            os.fsync(f.fileno())
        if staged.read_bytes() != data:
            raise ValueError('Cache readback mismatch: ' + path.name)
        os.replace(staged, path)


def load_state(cache):
    path = cache/'state.json'
    if not path.exists() and not path.is_symlink():
        return {}
    state = json.loads(regular_bytes(path))
    if not isinstance(state, dict):
        raise ValueError('Invalid external command build state')
    for name, record in state.items():
        if (not re.fullmatch(r'[A-Z0-9_]{1,8}\.ELF', name) or not isinstance(record, dict)
                or set(record) != {'input', 'output', 'previous'}
                or not digest_valid(record['input']) or not digest_valid(record['output'])
                or not isinstance(record['previous'], list) or len(record['previous']) > 2
                or not all(digest_valid(x) for x in record['previous'])):
            raise ValueError('Invalid external command build receipt: ' + name)
    return state


def save_state(cache, state):
    atomic_file(cache/'state.json', (json.dumps(state, sort_keys=True, indent=2)+'\n').encode('utf-8'))


def immutable_object(objects, data):
    key = sha(data)
    path = objects/(key+'.elf')
    if path.is_symlink() or (path.exists() and not path.is_file()):
        raise ValueError('Invalid cached command object')
    if path.exists():
        if read_elf(path, 'OBJECT.ELF')[1] != data:
            raise ValueError('Cached command object hash mismatch')
    else:
        atomic_file(path, data)
    return key


def load_object(objects, key, name, copies):
    path = objects/(key+'.elf')
    data = cached_command(path, name)
    if data is not None:
        if sha(data) != key:
            raise ValueError('Cached command object hash mismatch: ' + name)
        return data
    for copy in copies:
        if copy is not None and sha(copy) == key:
            immutable_object(objects, copy)
            return copy
    return None


def automatic(root, disk, dotnet):
    """Incrementally build changed manifest commands, then deploy as a batch.

    Receipts and immutable objects are persisted before disk deployment. Each
    pending receipt records the exact prior host/guest hashes. If a batch or
    cache publication is interrupted, retry can reuse the completed build and
    reconcile either prior or new bytes without treating them as foreign.
    """
    project = Path('examples/HostTools/Gen3ElfBuilder')
    manifest_path = root/project/'commands.json'
    manifest_bytes = regular_bytes(manifest_path)
    manifest = json.loads(manifest_bytes)
    if not isinstance(manifest, list) or not 1 <= len(manifest) <= 64:
        raise ValueError('Command manifest must contain 1–64 entries')
    entries = []
    seen = set()
    for command in manifest:
        if not isinstance(command, dict):
            raise ValueError('Invalid command manifest entry')
        name, mode = command.get('name'), command.get('mode')
        if not isinstance(name, str) or not re.fullmatch(r'[A-Z0-9_]{1,8}\.ELF', name) or name in seen:
            raise ValueError('Invalid or duplicate command manifest filename')
        if mode not in ('probe', 'print', 'args', 'exit', 'fault', 'script', 'budget', 'loop'):
            raise ValueError('Invalid command build mode: ' + str(mode))
        extra = []
        if mode in ('print', 'script'):
            source = command.get('source')
            if not isinstance(source, str) or not re.fullmatch(r'[A-Za-z0-9_-]+\.txt', source):
                raise ValueError('Invalid manifest message filename')
            extra = [(project/'Messages'/source).as_posix()]
        seen.add(name)
        entries.append((name, mode, extra, command))
    ensure(disk)
    cache = cache_directory(root)
    objects = cache/'objects'
    if objects.is_symlink() or (objects.exists() and not objects.is_dir()):
        raise ValueError('Invalid command object cache')
    objects.mkdir(exist_ok=True)
    state = load_state(cache)
    installed = {}
    with disk.open('rb') as f:
        fat, rows, aliases = command_entries(f)
        for name, _, _, _ in entries:
            short = aliases.get(name.casefold())
            if short is None:
                continue
            row = rows[short]
            if row[11] & 0x18:
                raise ValueError('Existing command is not a regular ELF: ' + name)
            installed[name] = read_payload(f, fat, row)
    host = {}
    candidates = {}
    slots = set()
    # Resolve all existing copies and refuse foreign bytes before compilation.
    for name, _, _, _ in entries:
        cached = cached_command(cache/name, name)
        guest = installed.get(name)
        host[name] = cached
        copies = (cached, guest)
        for data in copies:
            if data is not None:
                slots.add(profile_entry(data, name))
        record = state.get(name)
        if record is None:
            if cached is not None and guest is not None and cached != guest:
                raise ValueError('Cached executable differs from installed command: ' + name +
                                 '; neither copy was replaced')
        else:
            allowed = {record['output'], *record['previous']}
            if any(data is not None and sha(data) not in allowed for data in copies):
                raise ValueError('External command changed outside the manifest builder: ' + name +
                                 '; neither copy was replaced')
            candidate = load_object(objects, record['output'], name, copies)
            if candidate is not None:
                slots.add(profile_entry(candidate, name))
                candidates[name] = candidate
    if len(slots) > 1:
        raise ValueError('Existing command ELF entry slots disagree; no executable replaced')
    entry = select_entry(disk, next(iter(slots), None))
    fingerprints = {name: fingerprint(root, project, command, extra, entry)
                    for name, _, extra, command in entries}
    items = []
    replacements = {}
    outputs = {}
    built = rebuilt = reused = restored = 0
    with tempfile.TemporaryDirectory(prefix='gen3-command-build-', dir=root/'artifacts') as staging:
        for name, mode, extra, command in entries:
            record = state.get(name)
            data = candidates.get(name)
            current = fingerprints[name]
            if record is None or record['input'] != current or data is None:
                # 0.0.63 had no source fingerprints. Rebuild once to establish
                # provenance rather than guessing that legacy ELF is current.
                old = [copy for copy in (host[name], installed.get(name)) if copy is not None]
                temporary = Path(staging)/name
                relative = temporary.relative_to(root).as_posix()
                subprocess.run([dotnet, 'run', '--project', project.as_posix(), '--',
                                mode, f'0x{entry:X}', *extra, relative], cwd=root, check=True)
                data = read_elf(temporary, name)[1]
                if profile_entry(data, name) != entry:
                    raise ValueError('Builder produced unexpected entry: ' + name)
                if fingerprint(root, project, command, extra, entry) != current:
                    raise ValueError('Command source changed during build: ' + name)
                key = immutable_object(objects, data)
                state[name] = {'input': current, 'output': key,
                               'previous': sorted({sha(copy) for copy in old} - {key})}
                save_state(cache, state)
                if old or record is not None:
                    rebuilt += 1
                    print('PASS external command rebuilt: ' + name, flush=True)
                else:
                    built += 1
                    print('PASS external command built: ' + name, flush=True)
            elif name in installed and installed[name] == data:
                reused += 1
                print('PASS external command unchanged: ' + name, flush=True)
            else:
                restored += 1
                print('PASS external command reused from verified build cache: ' + name, flush=True)
            outputs[name] = data
            items.append(validate_elf(data, name))
            if name in installed and installed[name] != data:
                replacements[name.casefold()] = installed[name]
        # No guest or published host executable is changed until every build
        # succeeded and all build inputs still match their original snapshot.
        if regular_bytes(manifest_path) != manifest_bytes or any(
                fingerprint(root, project, command, extra, entry) != fingerprints[name]
                for name, _, extra, command in entries):
            raise ValueError('External command build inputs changed; rerun build')
        deploy_many(disk, items, identical_ok=True, replacements=replacements)
        for name, data in outputs.items():
            if host[name] != data:
                atomic_file(cache/name, data)
            state[name]['previous'] = []
        save_state(cache, state)
    print(f'PASS automatic external commands: built={built}, rebuilt={rebuilt}, '
          f'unchanged={reused}, restored={restored}')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest='action', required=True)
    sub.add_parser('ensure', help='internal updater operation; create once or validate')
    auto = sub.add_parser('auto', help='internal updater operation; build and deploy command manifest')
    auto.add_argument('--dotnet', choices=('dotnet', 'dotnet.exe'), default='dotnet')
    install = sub.add_parser('install', help='offline copy of an ELF into COMMAND')
    install.add_argument('source', type=Path)
    install.add_argument('destination')
    args = parser.parse_args()
    root = Path.cwd()
    disk = valid_image_path(root)
    if args.action in ('ensure', 'auto'):
        # The updater is already holding the same cross-platform lock.
        if not (root/'artifacts/.updater-lock').is_dir():
            raise ValueError('Use update.bat build or update.sh build to create the disk')
        if args.action == 'auto':
            automatic(root, disk, args.dotnet)
        else:
            ensure(disk)
    else:
        with updater_lock(root):
            deploy(disk, args.source, args.destination)


if __name__ == '__main__':
    try:
        main()
    except (OSError, ValueError, subprocess.CalledProcessError) as ex:
        print('FAIL command disk: ' + str(ex), file=sys.stderr)
        sys.exit(1)
