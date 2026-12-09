"""Source-level and layout regressions for Cosmos 0.0.20.

The Windows compiler, Limine BIOS installer and QEMU are NOT available here.
Tests check invariants that must hold before publishing the incremental ZIP.
"""
from pathlib import Path
import re
import unittest

ROOT=Path(__file__).resolve().parents[1]

def source(name): return (ROOT/name).read_text(encoding='utf-8')

class BootDiskRelease(unittest.TestCase):
    def test_builder_uses_fat32_elf_and_non_efi_kernel(self):
        s=source('tools/Cosmos.BootDiskBuilder/Program.cs')
        for token in ('BootSectors = 1_048_576', 'BootStart = 2_048', 'TotalSectors = 4_194_304',
                      'SectorSize = 512','0x0C, BootStart','0x0C, DataStart',
                      '"DevKernel.elf"', '"limine.conf"', '"limine-bios.sys"',
                      '"BOOTX64.EFI"','kernelBytes[0] != 0x7F','WriteFat32BootVolume(stream)',
                      'WritePayload(stream, s_files[0].Data)', 'private static int AddEntry('):
            self.assertIn(token,s)
        self.assertLess(s.index('private static void WritePartitionTable('),s.index('private static void ValidateExistingDisk('))

    def test_fixed_partitions_do_not_overlap_and_fat32_cluster_count(self):
        total=4_194_304; first=2048; boot=1_048_576; second=first+boot
        self.assertEqual(boot*512,512*1024*1024)
        self.assertGreater(total-second,0)
        self.assertEqual(total*512,2*1024**3)
        clusters=(boot-32-2*1024)//8
        self.assertGreaterEqual(clusters,65525)
        self.assertLessEqual(clusters+2,1024*512//4)

    def test_data_part_never_written_on_refresh(self):
        s=source('tools/Cosmos.BootDiskBuilder/Program.cs')
        self.assertIn('if (create)\n            {\n                stream.SetLength',s)
        self.assertIn('else\n            {\n                ValidateExistingDisk(stream);',s)
        self.assertIn('WriteFat32BootVolume(stream);',s)
        self.assertIn('if (create && File.Exists(imagePath))',s)
        self.assertIn('refusing to refresh.',s)
        self.assertIn('BootStart + ReservedSectors',s)
        self.assertIn('ReadExactly(result)',s)

    def test_guest_disk_protection_is_independent_of_disk_index(self):
        p=source('examples/DevKernel/Storage/BootDiskSafety.cs')
        self.assertIn('BootBlocks = 1_048_576',p)
        self.assertIn('ReadBlock(0, 1, mbr)',p)
        self.assertNotIn('diskNumber == 0',p)
        partitions=source('examples/DevKernel/Commands/PartitionCommands.cs')
        self.assertIn('if (BootDiskSafety.IsProtectedDisk(device))',partitions)
        self.assertIn('if (BootDiskSafety.IsProtectedPartition(partition))',partitions)
        self.assertIn('Partition is mounted; unmount it before deleting it.',partitions)

    def test_disk_raw_write_and_format_cannot_damage_boot(self):
        disk=source('examples/DevKernel/Commands/DiskCommands.cs')
        mount=source('examples/DevKernel/Commands/MountCommands.cs')
        self.assertGreaterEqual(disk.count('BootDiskSafety.IsProtectedDisk(device)'),2)
        self.assertGreaterEqual(mount.count('BootDiskSafety.IsProtectedPartition(target)'),2)
        self.assertIn('format A 2 fat32',source('examples/DevKernel/Commands/UsersCommands.cs'))

    def test_qemu_boots_fixed_disk_four_cpus_not_iso(self):
        launcher=source('tools/RunCosmos-Qemu.ps1')
        self.assertIn("Join-Path $env:LOCALAPPDATA 'Cosmos\\Disks'",launcher)
        self.assertIn('DevKernel-x64.img',launcher)
        self.assertIn('if (Test-Path -LiteralPath $disk -PathType Leaf)',launcher)
        self.assertIn('refresh $disk $Stage',launcher)
        self.assertIn('create $candidate $Stage | Out-Host',launcher)
        self.assertIn('refresh $disk $Stage | Out-Host',launcher)
        self.assertIn('bios-install $candidate | Out-Host',launcher)
        self.assertIn('bios-install $candidate',launcher)
        self.assertIn('ide-hd,drive=cosmosdisk,bus=cosmosahci.0,bootindex=0',launcher)
        self.assertIn("'-boot', 'c'",launcher)
        self.assertIn("'-smp', '4'",launcher)
        self.assertIn("'-boot', 'd'",launcher) # ARM64 old ISO preserved

    def test_blank_data_partition_is_displayed_as_unformatted(self):
        source_code=source('examples/DevKernel/Storage/StorageView.cs')
        self.assertIn('return anyData ? "unknown" : "UNFORMATTED";',source_code)

    def test_logical_users_volume_and_optional_persistence(self):
        shell=source('examples/DevKernel/Shell/VfsPath.cs')
        self.assertIn('path.StartsWith("Users:"',shell)
        self.assertIn('return "Users:";',shell)
        bootstrap=source('examples/DevKernel/Storage/FatBootstrap.cs')
        self.assertIn('private',source('examples/DevKernel/Storage/BootDiskSafety.cs'))
        self.assertIn('"/Users"',bootstrap)
        self.assertIn('partitions[1]',bootstrap)
        self.assertIn('VfsManager.TryMount',bootstrap)
        self.assertNotIn('AutoMountPoint = "/mnt"',bootstrap)
        self.assertIn('Name = "users"',source('examples/DevKernel/Commands/UsersCommands.cs'))
        history=source('examples/DevKernel/Diagnostics/BootTimeHistory.cs')
        self.assertIn('"/Users/bootime.dat"',history)
        self.assertIn('s_saveAttempted',history)

    def test_regression_checks_cover_all_modifications(self):
        registry=source('examples/DevKernel/Commands/CommandRegistry.cs')
        self.assertIn('UsersCommands.Register(shell);',registry)
        boot=source('examples/DevKernel/Kernel.cs')
        self.assertIn('_shell.Cwd = FatBootstrap.UsersMountPoint',boot)
        self.assertIn('BootTiming.Mark("Filesystem mount attempted")',boot)
        self.assertIn('FatBootstrap.UsersReady',boot)

    def test_git_never_stages_persistent_data_disk(self):
        self.assertIn('*.img',source('.gitignore'))
        self.assertIn('*.qcow2',source('.gitignore'))
        self.assertIn('key|iso|img|raw|qcow2',source('tools/CommitCosmos-GitHub.ps1'))

    def test_no_new_diagnostic_suppression(self):
        files=('tools/Cosmos.BootDiskBuilder/Program.cs','examples/DevKernel/Storage/BootDiskSafety.cs',
              'examples/DevKernel/Storage/FatBootstrap.cs','examples/DevKernel/Commands/UsersCommands.cs')
        for file in files:
            s=source(file)
            self.assertNotIn('#pragma warning disable',s)
            self.assertNotIn('SuppressMessage',s)
            self.assertNotIn('NoWarn',s)

if __name__=='__main__': unittest.main()
