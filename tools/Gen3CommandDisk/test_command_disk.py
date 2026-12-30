"""Host-only regression checks; run python3 tools/Gen3CommandDisk/test_command_disk.py."""
import hashlib
import json
import os
from pathlib import Path
import struct
import tempfile
import unittest
from unittest.mock import patch

import command_disk as cd


def digest(path):
    with path.open('rb') as f:
        # Works on Python 3.8+.
        h = hashlib.sha256()
        for b in iter(lambda: f.read(1024*1024), b''):
            h.update(b)
        return h.digest()


def sample_elf(payload=b'A'*9000):
    header = bytearray(64)
    header[:7] = b'\x7fELF\x02\x01\x01'
    struct.pack_into('<HH', header, 16, 2, 62)
    # Host tool checks transport identity only. Kernel owns full ELF validation.
    return bytes(header)+payload


class DiskTest(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name)
        (self.root/'src').mkdir()
        (self.root/'global.json').write_text('{}')
        self.disk = cd.valid_image_path(self.root)
        with cd.updater_lock(self.root):
            cd.ensure(self.disk)

    def tearDown(self):
        self.temp.cleanup()

    def test_geometry_and_reuse(self):
        with self.disk.open('rb') as f:
            fat = cd.validate(f)
            root, _, _ = cd.scan_directory(f, fat, 2)
            self.assertEqual(set(root), {cd.LABEL,b'COMMAND    ',b'CONFIG     '})
            config, _, _ = cd.scan_directory(f, fat, 4)
            self.assertEqual(cd.read_payload(f, fat, config[b'PATH    CFG']), b'/System/Command\r\n')
        before = digest(self.disk)
        with cd.updater_lock(self.root):
            cd.ensure(self.disk)
        self.assertEqual(before, digest(self.disk))

    def test_install_preserve_and_duplicate(self):
        first = self.root/'one.elf'
        second = self.root/'two.elf'
        first.write_bytes(sample_elf())
        second.write_bytes(sample_elf(b'B'*32))
        with cd.updater_lock(self.root):
            cd.deploy(self.disk, first, 'ONE.ELF')
            cd.deploy(self.disk, second, 'TWO.ELF')
            before = digest(self.disk)
            with self.assertRaisesRegex(ValueError, 'File exists'):
                cd.deploy(self.disk, second, 'ONE.ELF')
            self.assertFalse(self.disk.with_suffix('.img.installing').exists())
            self.assertEqual(before, digest(self.disk))
            cd.ensure(self.disk)
        with self.disk.open('rb') as f:
            fat = cd.validate(f)
            rows, _, _ = cd.scan_directory(f, fat, 3)
            self.assertEqual(cd.read_payload(f, fat, rows[b'ONE     ELF']), first.read_bytes())
            self.assertEqual(cd.read_payload(f, fat, rows[b'TWO     ELF']), second.read_bytes())
            config, _, _ = cd.scan_directory(f, fat, 4)
            self.assertEqual(cd.read_payload(f, fat, config[b'PATH    CFG']), b'/System/Command\r\n')

    def test_wrong_format_and_lock(self):
        source = self.root/'not.elf'
        source.write_bytes(b'MZ'+bytes(200))
        before = digest(self.disk)
        with cd.updater_lock(self.root):
            with self.assertRaisesRegex(ValueError, 'Updater/QEMU active'):
                with cd.updater_lock(self.root):
                    self.fail('nested lock succeeded')
            with self.assertRaisesRegex(ValueError, 'Expected a bounded'):
                cd.deploy(self.disk, source, 'BAD.ELF')
            with self.assertRaisesRegex(ValueError, 'uppercase 8.3'):
                cd.deploy(self.disk, source, 'TooLongName.elf')
        self.assertEqual(before, digest(self.disk))

    def test_corrupted_disk_refused_without_write(self):
        with self.disk.open('r+b') as f:
            cd.write_at(f, cd.START*cd.SECTOR+3, b'NOTGEN3!')
        before = digest(self.disk)
        with self.assertRaisesRegex(ValueError, 'identity'):
            cd.ensure(self.disk)
        self.assertEqual(before, digest(self.disk))

    def test_existing_install_shadow_not_overwritten(self):
        src = self.root/'file.elf'
        src.write_bytes(sample_elf())
        shadow = self.disk.with_suffix('.img.installing')
        shadow.write_bytes(b'existing temporary image')
        with cd.updater_lock(self.root):
            with self.assertRaises(FileExistsError):
                cd.deploy(self.disk, src, 'ONE.ELF')
        self.assertEqual(shadow.read_bytes(), b'existing temporary image')

    def test_fat_mirror_corruption_refused(self):
        with self.disk.open('r+b') as f:
            cd.write_at(f, (cd.START+cd.RESERVED+cd.FAT_SECTORS)*cd.SECTOR+28, b'\xff')
        with self.assertRaisesRegex(ValueError, 'mirrors differ'):
            cd.ensure(self.disk)

    def install_lfn(self, name, raw, data):
        """Make a valid guest-like LFN record immediately before its alias."""
        with self.disk.open('r+b') as f:
            cd.install_on_shadow(f, data, raw)
            offset = cd.cluster_pos(3) + 64
            row = cd.read_at(f, offset, 32)
            self.assertEqual(row[:11], raw)
            encoded = name.encode('utf-16-le') + b'\0\0'
            encoded += b'\xff\xff' * ((26-len(encoded))//2)
            self.assertEqual(len(encoded), 26)
            lfn = bytearray(32)
            lfn[0], lfn[11], lfn[13] = 0x41, 0x0f, cd.lfn_checksum(raw)
            lfn[1:11], lfn[14:26], lfn[28:32] = encoded[:10], encoded[10:22], encoded[22:]
            cd.write_at(f, offset, lfn)
            cd.write_at(f, offset+32, row)
            cd.write_at(f, offset+64, bytes(32))
            f.flush()

    def test_guest_lfn_preserved_and_collision_refused(self):
        payload = sample_elf(b'guest')
        self.install_lfn('hello.elf', b'HELLO~1 ELF', payload)
        source = self.root/'host.elf'
        source.write_bytes(sample_elf(b'host'))
        with cd.updater_lock(self.root):
            cd.deploy(self.disk, source, 'HOST.ELF')
            before = digest(self.disk)
            with self.assertRaisesRegex(ValueError, 'File exists'):
                cd.deploy(self.disk, source, 'HELLO.ELF')
            self.assertEqual(before, digest(self.disk))
        with self.disk.open('rb') as f:
            fat, rows, aliases = cd.command_entries(f)
            self.assertEqual(aliases['hello.elf'], b'HELLO~1 ELF')
            self.assertEqual(cd.read_payload(f, fat, rows[aliases['hello.elf']]), payload)
            self.assertEqual(cd.read_payload(f, fat, rows[aliases['host.elf']]), source.read_bytes())

    def test_malformed_lfn_refused_without_writing(self):
        self.install_lfn('hello.elf', b'HELLO~1 ELF', sample_elf(b'guest'))
        with self.disk.open('r+b') as f:
            offset = cd.cluster_pos(3) + 64 + 13
            old = cd.read_at(f, offset, 1)[0]
            cd.write_at(f, offset, bytes([old ^ 1]))
        before = digest(self.disk)
        with cd.updater_lock(self.root):
            with self.assertRaisesRegex(ValueError, 'checksum'):
                cd.deploy_many(self.disk, [(b'HOST    ELF', sample_elf())])
        self.assertEqual(before, digest(self.disk))

    def test_batch_idempotent_and_conflict_is_atomic(self):
        first = (b'HOST    ELF', sample_elf(b'host'))
        second = (b'PRINT   ELF', sample_elf(b'print'))
        with cd.updater_lock(self.root):
            cd.deploy_many(self.disk, [first, second], identical_ok=True)
            before = digest(self.disk)
            cd.deploy_many(self.disk, [first, second], identical_ok=True)
            self.assertEqual(before, digest(self.disk))
            with self.assertRaisesRegex(ValueError, 'File exists'):
                cd.deploy_many(self.disk, [(b'NEW     ELF', sample_elf()), (first[0], sample_elf(b'changed'))], identical_ok=True)
            self.assertEqual(before, digest(self.disk))

    def manifest(self, names):
        project = self.root/'examples/HostTools/Gen3ElfBuilder'
        project.mkdir(parents=True, exist_ok=True)
        (project/'Messages').mkdir(exist_ok=True)
        for name in ('Program.cs','Gen3ElfBuilder.csproj','Directory.Build.props','Directory.Build.targets','Messages/Print.txt','Messages/Script.txt'):
            path = project/name
            if not path.exists():
                path.write_text('initial ' + name)
        shared = self.root/'src/Cosmos.Kernel.System/Processes/Elf/Gen3StaticElfImage.cs'
        shared.parent.mkdir(parents=True, exist_ok=True)
        if not shared.exists():
            shared.write_text('shared builder source')
        (project/'commands.json').write_text(json.dumps([
            {'name':name, 'mode':'probe'} if name == 'HOST.ELF' else
            {'name':name, 'mode':'args'} if name == 'ARGS.ELF' else
            {'name':name, 'mode':'exit'} if name == 'RETCODE.ELF' else
            {'name':name, 'mode':'fault'} if name == 'FAULT.ELF' else
            {'name':name, 'mode':'budget'} if name == 'BUDGET.ELF' else
            {'name':name, 'mode':'loop'} if name == 'LOOP.ELF' else
            {'name':name, 'mode':'script', 'source':'Script.txt'} if name == 'SCRIPT.ELF' else
            {'name':name, 'mode':'print', 'source':'Print.txt'} for name in names]))
        return project

    @staticmethod
    def profile(name, entry=0x400100):
        data = bytearray(1024)
        data[:7] = b'\x7fELF\x02\x01\x01'
        struct.pack_into('<HH', data, 16, 2, 62)
        struct.pack_into('<Q', data, 24, entry)
        data[256:256+len(name)] = name.encode()
        return bytes(data)

    def fake_run(self, args, *, cwd, check):
        self.assertEqual(args[:4], ['dotnet', 'run', '--project', 'examples/HostTools/Gen3ElfBuilder'])
        name = Path(args[-1]).name
        (cwd/args[-1]).write_bytes(self.profile(name, int(args[6], 16)))

    def verify_installed(self, names, entry=0x400100):
        with self.disk.open('rb') as f:
            fat, rows, aliases = cd.command_entries(f)
            for name in names:
                data = self.profile(name, entry)
                self.assertEqual(cd.read_payload(f, fat, rows[aliases[name.casefold()]]), data)
                self.assertEqual((self.root/'artifacts/gen3-command-cache'/name).read_bytes(), data)

    def test_automatic_manifest_build_and_deploy(self):
        names = ['HOST.ELF','PRINT.ELF']
        self.manifest(names)
        with cd.updater_lock(self.root), patch.object(cd.subprocess, 'run', side_effect=self.fake_run) as run:
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 2)
            before = digest(self.disk)
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 2)
            self.assertEqual(before, digest(self.disk))
            names.append('ARGS.ELF')
            self.manifest(names)
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 3)
            self.assertEqual(Path(run.call_args.args[0][-1]).name, 'ARGS.ELF')
            names.append('RETCODE.ELF')
            self.manifest(names)
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 4)
            self.assertEqual(Path(run.call_args.args[0][-1]).name, 'RETCODE.ELF')
            names.append('FAULT.ELF')
            self.manifest(names)
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 5)
            self.assertEqual(Path(run.call_args.args[0][-1]).name, 'FAULT.ELF')
            names.append('SCRIPT.ELF')
            self.manifest(names)
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 6)
            self.assertEqual(Path(run.call_args.args[0][-1]).name, 'SCRIPT.ELF')
            names.append('BUDGET.ELF')
            self.manifest(names)
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 7)
            self.assertEqual(Path(run.call_args.args[0][-1]).name, 'BUDGET.ELF')
            names.append('LOOP.ELF')
            self.manifest(names)
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 8)
            self.assertEqual(Path(run.call_args.args[0][-1]).name, 'LOOP.ELF')
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 8)
        self.verify_installed(names)

    def test_migrate_previously_installed_then_restore_without_compiler(self):
        names = ['HOST.ELF','PRINT.ELF']
        self.manifest(names)
        # Non-default slot proves recovery can reuse the cache when the disk
        # is recreated, not silently recompile for a different address.
        entry = 0x8000400100
        with cd.updater_lock(self.root), patch.object(cd.subprocess, 'run', side_effect=self.fake_run) as run:
            cd.deploy_many(self.disk, [cd.validate_elf(self.profile(n, entry), n) for n in names])
            before = digest(self.disk)
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 2)  # no prior source receipts
            self.assertEqual(before, digest(self.disk))  # identical output, no rewrite
            self.verify_installed(names, entry)
            self.disk.unlink()  # test-created temporary image only
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 2)
            self.verify_installed(names, entry)

    def test_guest_reference_at_different_slot_preserves_verified_commands(self):
        names = ['HOST.ELF', 'PRINT.ELF']
        self.manifest(names)
        with cd.updater_lock(self.root), patch.object(cd.subprocess, 'run', side_effect=self.fake_run) as run:
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 2)
            hello = self.profile('HELLO.ELF', 0x10000400100)
            cd.deploy_many(self.disk, [cd.validate_elf(hello, 'HELLO.ELF')])
            before = digest(self.disk)
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 2)
            self.assertEqual(before, digest(self.disk))
            self.assertEqual(self.installed_bytes('HELLO.ELF'), hello)
            self.verify_installed(names)

    def test_conflicting_cache_refused_before_build(self):
        self.manifest(['HOST.ELF','EXTRA.ELF'])
        with cd.updater_lock(self.root), patch.object(cd.subprocess, 'run') as run:
            cd.deploy_many(self.disk, [cd.validate_elf(self.profile('HOST.ELF'), 'HOST.ELF')])
            cache = cd.cache_directory(self.root)
            modified = bytearray(self.profile('HOST.ELF'))
            modified[-1] = 1
            cd.save_cached_command(cache/'HOST.ELF', bytes(modified))
            before = digest(self.disk)
            with self.assertRaisesRegex(ValueError, 'differs from installed'):
                cd.automatic(self.root, self.disk, 'dotnet')
            run.assert_not_called()
            self.assertEqual(before, digest(self.disk))
            self.assertEqual((cache/'HOST.ELF').read_bytes(), modified)

    def test_invalid_cache_refused_before_build(self):
        self.manifest(['HOST.ELF'])
        with cd.updater_lock(self.root), patch.object(cd.subprocess, 'run') as run:
            cache = cd.cache_directory(self.root)
            (cache/'HOST.ELF').write_bytes(b'not an elf')
            before = digest(self.disk)
            with self.assertRaisesRegex(ValueError, 'Expected a bounded'):
                cd.automatic(self.root, self.disk, 'dotnet')
            run.assert_not_called()
            self.assertEqual(before, digest(self.disk))

    def test_failed_batch_retains_successful_cache_and_retries_only_missing(self):
        self.manifest(['HOST.ELF','PRINT.ELF'])
        calls = []
        def fail_second(args, *, cwd, check):
            name = Path(args[-1]).name
            calls.append(name)
            if name == 'PRINT.ELF':
                raise cd.subprocess.CalledProcessError(1, args)
            self.fake_run(args, cwd=cwd, check=check)
        with cd.updater_lock(self.root):
            before = digest(self.disk)
            with patch.object(cd.subprocess, 'run', side_effect=fail_second):
                with self.assertRaises(cd.subprocess.CalledProcessError):
                    cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(calls, ['HOST.ELF','PRINT.ELF'])
            self.assertEqual(before, digest(self.disk))
            cache = self.root/'artifacts/gen3-command-cache'
            self.assertFalse((cache/'HOST.ELF').exists())  # publication is deferred
            record = cd.load_state(cache)['HOST.ELF']
            self.assertTrue((cache/'objects'/(record['output']+'.elf')).is_file())
            with patch.object(cd.subprocess, 'run', side_effect=self.fake_run) as run:
                cd.automatic(self.root, self.disk, 'dotnet')
                self.assertEqual(run.call_count, 1)
                self.assertEqual(Path(run.call_args.args[0][-1]).name, 'PRINT.ELF')
        self.verify_installed(['HOST.ELF','PRINT.ELF'])

    def installed_bytes(self, name):
        with self.disk.open('rb') as f:
            fat, rows, aliases = cd.command_entries(f)
            return cd.read_payload(f, fat, rows[aliases[name.casefold()]])

    def source_aware_builder(self, args, *, cwd, check):
        name = Path(args[-1]).name
        result = bytearray(self.profile(name, int(args[6], 16)))
        shared = (cwd/'examples/HostTools/Gen3ElfBuilder/Program.cs').read_bytes()
        message = (cwd/args[-2]).read_bytes() if args[5] in ('print', 'script') else b''
        result[512:544] = hashlib.sha256(shared + message).digest()
        (cwd/args[-1]).write_bytes(result)

    def test_changed_message_rebuilds_only_print_and_replaces_both_outputs(self):
        project = self.manifest(['HOST.ELF','PRINT.ELF'])
        cache = self.root/'artifacts/gen3-command-cache'
        with cd.updater_lock(self.root), patch.object(cd.subprocess, 'run', side_effect=self.source_aware_builder) as run:
            cd.automatic(self.root, self.disk, 'dotnet')
            old_host = self.installed_bytes('HOST.ELF')
            old_print = self.installed_bytes('PRINT.ELF')
            old_disk = digest(self.disk)
            message = project/'Messages/Print.txt'
            os.utime(message, None)
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 2)
            self.assertEqual(old_disk, digest(self.disk))
            message.write_text('Changed print source')
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 3)
            self.assertEqual(Path(run.call_args.args[0][-1]).name, 'PRINT.ELF')
            self.assertEqual(old_host, self.installed_bytes('HOST.ELF'))
            self.assertNotEqual(old_print, self.installed_bytes('PRINT.ELF'))
            self.assertEqual((cache/'PRINT.ELF').read_bytes(), self.installed_bytes('PRINT.ELF'))
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 3)
            (project/'Program.cs').write_text('changed shared compiler source')
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 5)
            self.assertNotEqual(old_host, self.installed_bytes('HOST.ELF'))

    def test_changed_script_source_rebuilds_only_script(self):
        project = self.manifest(['HOST.ELF','SCRIPT.ELF'])
        cache = self.root/'artifacts/gen3-command-cache'
        with cd.updater_lock(self.root), patch.object(cd.subprocess, 'run', side_effect=self.source_aware_builder) as run:
            cd.automatic(self.root, self.disk, 'dotnet')
            original_host = self.installed_bytes('HOST.ELF')
            original_script = self.installed_bytes('SCRIPT.ELF')
            original_disk = digest(self.disk)
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 2)
            self.assertEqual(digest(self.disk), original_disk)
            (project/'Messages/Script.txt').write_text('write new command\nexit 9\n')
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 3)
            self.assertEqual(Path(run.call_args.args[0][-1]).name, 'SCRIPT.ELF')
            self.assertEqual(original_host, self.installed_bytes('HOST.ELF'))
            self.assertNotEqual(original_script, self.installed_bytes('SCRIPT.ELF'))
            self.assertEqual((cache/'SCRIPT.ELF').read_bytes(), self.installed_bytes('SCRIPT.ELF'))

    def test_failed_rebuild_preserves_published_copies_then_retries_missing(self):
        project = self.manifest(['HOST.ELF','PRINT.ELF'])
        cache = self.root/'artifacts/gen3-command-cache'
        with cd.updater_lock(self.root):
            with patch.object(cd.subprocess, 'run', side_effect=self.source_aware_builder):
                cd.automatic(self.root, self.disk, 'dotnet')
            before = digest(self.disk)
            old = {name:(cache/name).read_bytes() for name in ('HOST.ELF','PRINT.ELF')}
            (project/'Program.cs').write_text('new shared source')
            def failed(args, *, cwd, check):
                if Path(args[-1]).name == 'PRINT.ELF':
                    raise cd.subprocess.CalledProcessError(1, args)
                self.source_aware_builder(args, cwd=cwd, check=check)
            with patch.object(cd.subprocess, 'run', side_effect=failed):
                with self.assertRaises(cd.subprocess.CalledProcessError):
                    cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(before, digest(self.disk))
            for name, data in old.items():
                self.assertEqual(data, (cache/name).read_bytes())
            with patch.object(cd.subprocess, 'run', side_effect=self.source_aware_builder) as run:
                cd.automatic(self.root, self.disk, 'dotnet')
                self.assertEqual(run.call_count, 1)
                self.assertEqual(Path(run.call_args.args[0][-1]).name, 'PRINT.ELF')
            for name, data in old.items():
                self.assertNotEqual(data, self.installed_bytes(name))
                self.assertEqual((cache/name).read_bytes(), self.installed_bytes(name))

    def test_recover_after_disk_commit_before_host_publication(self):
        project = self.manifest(['PRINT.ELF'])
        cache = self.root/'artifacts/gen3-command-cache'
        with cd.updater_lock(self.root), patch.object(cd.subprocess, 'run', side_effect=self.source_aware_builder) as run:
            cd.automatic(self.root, self.disk, 'dotnet')
            old = (cache/'PRINT.ELF').read_bytes()
            (project/'Messages/Print.txt').write_text('new text')
            original_atomic = cd.atomic_file
            def fail_publish(path, data):
                if path == cache/'PRINT.ELF':
                    raise OSError('simulated host publication failure')
                original_atomic(path, data)
            with patch.object(cd, 'atomic_file', side_effect=fail_publish):
                with self.assertRaisesRegex(OSError, 'publication failure'):
                    cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(old, (cache/'PRINT.ELF').read_bytes())
            self.assertNotEqual(old, self.installed_bytes('PRINT.ELF'))
            cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 2)
            self.assertEqual((cache/'PRINT.ELF').read_bytes(), self.installed_bytes('PRINT.ELF'))
            self.assertEqual(cd.load_state(cache)['PRINT.ELF']['previous'], [])

    def test_replacement_preserves_lfn_record_and_unrelated_file(self):
        old = self.profile('PRINT.ELF')
        new = bytearray(old)
        new[700] = 123
        self.install_lfn('print.elf', b'PRINT~1 ELF', old)
        with cd.updater_lock(self.root):
            cd.deploy_many(self.disk, [cd.validate_elf(self.profile('OTHER.ELF'), 'OTHER.ELF')])
            with self.disk.open('rb') as f:
                metadata = cd.read_at(f, cd.cluster_pos(3), cd.CLUSTER)
                fat_before = bytes(cd.validate(f))
            cd.deploy_many(self.disk, [cd.validate_elf(bytes(new), 'PRINT.ELF')],
                           identical_ok=True, replacements={'print.elf':old})
            with self.disk.open('rb') as f:
                self.assertEqual(metadata, cd.read_at(f, cd.cluster_pos(3), cd.CLUSTER))
                self.assertEqual(fat_before, bytes(cd.validate(f)))
            self.assertEqual(self.installed_bytes('PRINT.ELF'), new)
            self.assertEqual(self.installed_bytes('OTHER.ELF'), self.profile('OTHER.ELF'))

    def test_replacement_refuses_crosslinked_files(self):
        data = self.profile('PRINT.ELF')
        with cd.updater_lock(self.root):
            cd.deploy_many(self.disk, [cd.validate_elf(data, 'PRINT.ELF')])
            with self.disk.open('r+b') as f:
                row = cd.read_at(f, cd.cluster_pos(3)+64, 32)
                alias = bytearray(row)
                alias[:11] = b'OTHER   ELF'
                cd.write_at(f, cd.cluster_pos(3)+96, alias)
                f.flush()
            before = digest(self.disk)
            new = bytearray(data)
            new[700] = 123
            with self.assertRaisesRegex(ValueError, 'Cross-linked'):
                cd.deploy_many(self.disk, [cd.validate_elf(bytes(new), 'PRINT.ELF')],
                               identical_ok=True, replacements={'print.elf':data})
            self.assertEqual(before, digest(self.disk))

    def test_unexpected_guest_modification_refused(self):
        self.manifest(['PRINT.ELF'])
        with cd.updater_lock(self.root), patch.object(cd.subprocess, 'run', side_effect=self.fake_run) as run:
            cd.automatic(self.root, self.disk, 'dotnet')
            with self.disk.open('r+b') as f:
                fat, rows, aliases = cd.command_entries(f)
                row = rows[aliases['print.elf']]
                cd.write_at(f, cd.cluster_pos(cd.entry_cluster(row))+700, b'x')
                f.flush()
            before = digest(self.disk)
            with self.assertRaisesRegex(ValueError, 'outside the manifest builder'):
                cd.automatic(self.root, self.disk, 'dotnet')
            self.assertEqual(run.call_count, 1)
            self.assertEqual(before, digest(self.disk))


if __name__ == '__main__':
    unittest.main(verbosity=2)
