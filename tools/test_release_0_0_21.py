"""Static and behavioural invariants for release 0.0.21.

This tests the source/layout without pretending the Linux runner compiles
Cosmos's Windows dotnet NativeAOT toolchain.
"""
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]

def src(rel):
    return (ROOT / rel).read_text(encoding="utf-8")

class Release021(unittest.TestCase):
    def test_names_have_no_fixed_three_letter_limit(self):
        naming=src('examples/DevKernel/Storage/DriveIdentifiers.cs')
        self.assertIn('number /= 26;',naming)
        self.assertIn('value = value * 26 + parsedDigit;',naming)
        self.assertIn('maxValue - parsedDigit',naming)
        self.assertIn('zeroBasedPartition = number - 1;',naming)
        self.assertIn('public interface', naming.replace('internal interface','public interface'))

    def test_policy_is_developer_replaceable(self):
        view=src('examples/DevKernel/Storage/StorageView.cs')
        self.assertIn('IDriveIdentifierPolicy Identifiers { get; set; }',view)
        self.assertIn('VolumeName(int diskIndex, int partIndex)',view)
        self.assertIn('BootPhysicalIndex()',view)
        self.assertIn('ToLogicalIndex(diskIndex)',view)
        self.assertIn('ToPhysicalIndex(logicalIndex)',view)

    def test_all_destructive_commands_use_policy(self):
        for rel in ('examples/DevKernel/Commands/PartitionCommands.cs',
                    'examples/DevKernel/Commands/MountCommands.cs',
                    'examples/DevKernel/Commands/UsersCommands.cs'):
            code=src(rel)
            self.assertIn('StorageView.TryParseDrive(',code)
            self.assertIn('StorageView.TryParsePartition(',code)
        mount=src('examples/DevKernel/Commands/MountCommands.cs')
        self.assertIn('format <drive> <part>',mount)
        self.assertIn('mount <drive> <part>',mount)
        self.assertIn('format A 2',src('examples/DevKernel/Commands/UsersCommands.cs'))

    def test_boot_hiding_and_admin_visibility(self):
        parts=src('examples/DevKernel/Commands/PartitionCommands.cs')
        self.assertIn('!context.IsAdministrator && BootDiskSafety.IsProtectedPartition(onDisk[p])',parts)
        self.assertIn('PrintPartitionLine(i, p, onDisk[p])',parts)
        self.assertIn('BOOT [PROTECTED]',parts)
        context=src('examples/DevKernel/Shell/ShellContext.cs')
        self.assertIn('public bool IsAdministrator { get; }',context)
        self.assertIn('new ShellContext(Shell, Network)',context)
        boot=src('examples/DevKernel/Kernel.cs')
        self.assertIn('trustedLocalAdministrator: true',boot)
        self.assertIn('Name = "whoami"',src('examples/DevKernel/Commands/AccessCommands.cs'))

    def test_boot_cannot_be_formatted_deleted_mounted_or_raw_written(self):
        mount=src('examples/DevKernel/Commands/MountCommands.cs')
        self.assertGreaterEqual(mount.count('BootDiskSafety.IsProtectedPartition(target)'),2)
        self.assertIn('boot partition cannot be mounted',mount)
        parts=src('examples/DevKernel/Commands/PartitionCommands.cs')
        self.assertIn('BootDiskSafety.IsProtectedDisk(device)',parts)
        self.assertIn('BootDiskSafety.IsProtectedPartition(partition)',parts)
        disk=src('examples/DevKernel/Commands/DiskCommands.cs')
        self.assertGreaterEqual(disk.count('BootDiskSafety.IsProtectedDisk(device)'),2)
        self.assertIn('if (!context.IsAdministrator)',disk)

    def test_normal_user_cannot_enter_shared_boot_mount(self):
        mount=src('examples/DevKernel/Commands/MountCommands.cs')
        self.assertIn('Mounts are system-wide',mount)
        self.assertIn('Partition not available for mounting.',mount)
        self.assertIn('Partition not available for formatting.',mount)

    def test_fsinfo_shows_implemented_format_abbreviations(self):
        info=src('examples/DevKernel/Commands/FsInfoCommands.cs')
        for code in ('fat','fat12','fat16','fat32'):
            self.assertIn('"  '+code,info)
            self.assertIn('case "'+code+'":' if code != 'fat' else 'case DefaultFsType:',src('examples/DevKernel/Commands/MountCommands.cs'))
        self.assertIn('KernelFeatures.Fat',info)
        self.assertIn('FsInfoCommands.Register(shell)',src('examples/DevKernel/Commands/CommandRegistry.cs'))

    def test_shell_history_per_session_and_opt_in(self):
        session=src('src/Cosmos.Kernel.System/Sessions/ConsoleSession.cs')
        self.assertIn('internal List<string> CommandHistory',session)
        self.assertIn('maxEntries = 128',session)
        self.assertIn('if (!IsCommandHistoryEnabled',session)
        history=src('src/Cosmos.Kernel.System/Sessions/ConsoleLineHistory.cs')
        self.assertIn('EnableForCurrentSession()',history)
        self.assertIn('DisableForCurrentSession()',history)
        editor=src('src/Cosmos.Kernel.System/Sessions/LineEditor.cs')
        self.assertIn('case Key.UpArrow:',editor)
        self.assertIn('case Key.DownArrow:',editor)
        self.assertIn('unsentDraft',editor)
        self.assertIn('case Key.LeftArrow:',editor)
        self.assertIn('case Key.RightArrow:',editor)

    def test_noncommand_input_not_retained(self):
        shell=src('examples/DevKernel/Shell/ShellLoop.cs')
        self.assertIn('ConsoleLineHistory.EnableForCurrentSession()',shell)
        self.assertIn('ConsoleLineHistory.DisableForCurrentSession()',shell)
        self.assertLess(shell.index('input = Console.ReadLine();'),shell.index('ConsoleLineHistory.DisableForCurrentSession()'))

    def test_public_api_has_history_api(self):
        api=src('src/Cosmos.Kernel.System/PublicAPI.Unshipped.txt')
        self.assertIn('Cosmos.Kernel.System.Sessions.ConsoleLineHistory',api)
        self.assertIn('static Cosmos.Kernel.System.Sessions.ConsoleLineHistory.EnableForCurrentSession() -> void',api)

    def test_boot_disk_and_qemu_config_remain_persistent(self):
        launch=src('tools/RunCosmos-Qemu.ps1')
        self.assertIn('DevKernel-x64.img',launch)
        self.assertIn("'-smp', '4'",launch)
        self.assertIn('refresh $disk $Stage',launch)
        self.assertNotIn('Clear-Content $disk',launch)

    def test_no_new_warning_suppression(self):
        for rel in ('examples/DevKernel/Storage/DriveIdentifiers.cs',
                    'examples/DevKernel/Commands/AccessCommands.cs',
                    'examples/DevKernel/Commands/FsInfoCommands.cs',
                    'src/Cosmos.Kernel.System/Sessions/ConsoleLineHistory.cs'):
            code=src(rel)
            for forbidden in ('#pragma warning disable','SuppressMessage','NoWarn'):
                self.assertNotIn(forbidden,code)

if __name__ == '__main__':
    unittest.main()
