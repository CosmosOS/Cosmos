// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.HAL.Processes;
using Cosmos.Kernel.System.FileSystem;
using System.IO;
using Cosmos.Kernel.System.Processes.Elf;
using Cosmos.Kernel.System.Timers;

namespace Cosmos.Kernel.System.Diagnostics;

/// <summary>Opt-in development diagnostics for isolated process address spaces.</summary>
public static class ProcessAddressSpaceDiagnostics
{
    /// <summary>
    /// Tests a local x64 private-root round trip and retirement IPI. Does not
    /// run user instructions or enable scheduler process switching. Returns
    /// a diagnostic message indicating success, failure or unsupported hardware.
    /// Call only from kernel thread context with interrupts enabled.
    /// </summary>
    public static string RunX64RootProbe() => ProcessRootDiagnostics.Run();

    /// <summary>
    /// Loads a minimal static ELF image using the actual loader and verifies
    /// its entry bytes and initial argument count through a native private
    /// root round trip. Does not execute the image or publish a process.
    /// Call only from kernel thread context with interrupts enabled.
    /// </summary>
    public static string RunX64ElfProbe()
    {
        ulong? address = ProcessRootDiagnostics.SelectElfAddress();
        if (!address.HasValue)
        {
            return "FAIL vmelf: no available diagnostic address on this architecture.";
        }
        ElfLoadStatus status = Elf64DiagnosticImage.Prepare(address.Value,
            policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit),
            out var process, out var metadata);
        using var prepared = process;
        if (status != ElfLoadStatus.Success || prepared is null || !metadata.HasValue)
        {
            return "FAIL vmelf: ELF preparation failed: " + status + ".";
        }
        return ProcessRootDiagnostics.RunElf(prepared, Elf64DiagnosticImage.CodeWord,
            Elf64DiagnosticImage.ArgumentCount);
    }

    /// <summary>
    /// Reads live x64 descriptor state and prepares an IRETQ frame from a
    /// sealed ELF image when valid user segments exist. Does not enter Ring 3.
    /// Call from kernel thread context with interrupts enabled.
    /// </summary>
    public static string RunX64UserEntryCheck()
    {
        ulong? address = ProcessRootDiagnostics.SelectElfAddress();
        if (!address.HasValue)
        {
            return "FAIL vmring3check: no available diagnostic address on this architecture.";
        }
        ElfLoadStatus status = Elf64DiagnosticImage.Prepare(address.Value,
            policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit),
            out var process, out var metadata);
        using var prepared = process;
        if (status != ElfLoadStatus.Success || prepared is null || !metadata.HasValue)
        {
            return "FAIL vmring3check: ELF preparation failed: " + status + ".";
        }
        return ProcessRootDiagnostics.CheckUserEntry(prepared);
    }

    /// <summary>
    /// Opt-in BSP GDT/TSS bootstrap for a future user transition.
    /// Preserves kernel selectors and refuses incompatible live state.
    /// Does not execute user code. Call from kernel thread context.
    /// </summary>
    public static string SetupX64UserEntry() => ProcessRootDiagnostics.SetupUserEntry();

    /// <summary>
    /// Loads and executes the fixed ELF privilege-transition diagnostic.
    /// Requires the explicitly installed BSP GDT/TSS. Does not admit arbitrary
    /// executables, scheduler publication or user interrupts.
    /// </summary>
    public static string RunX64UserElfProbe()
    {
        ulong? address = ProcessRootDiagnostics.SelectElfAddress();
        if (!address.HasValue)
        {
            return "FAIL vmring3: no available diagnostic address on this architecture.";
        }
        ElfLoadStatus status = Elf64DiagnosticImage.Prepare(address.Value,
            policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit),
            out var process, out var metadata, execute: true);
        using var prepared = process;
        if (status != ElfLoadStatus.Success || prepared is null || !metadata.HasValue)
        {
            return "FAIL vmring3: ELF preparation failed: " + status + ".";
        }
        return ProcessRootDiagnostics.RunUserElf(prepared, Elf64DiagnosticImage.UserCodeWord,
            Elf64DiagnosticImage.ArgumentCount);
    }

    /// <summary>
    /// Checks bounded copies via real owned frames of a sealed inactive ELF.
    /// Does not enter user mode or change the active root.
    /// </summary>
    public static string RunX64UserCopyProbe()
    {
        ulong? address = ProcessRootDiagnostics.SelectElfAddress();
        if (!address.HasValue)
        {
            return "FAIL vmuaccess: no available diagnostic address.";
        }
        ElfLoadStatus status = Elf64DiagnosticImage.Prepare(address.Value,
            policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit),
            out var process, out var metadata);
        using var prepared = process;
        if (status != ElfLoadStatus.Success || prepared is null || !metadata.HasValue)
        {
            return "FAIL vmuaccess: ELF preparation failed: " + status + ".";
        }

        var layout = metadata.Value;
        Span<byte> read = stackalloc byte[8];
        if (!prepared.TryCopyFromInactiveUser(layout.EntryPoint, read) ||
            global::System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(read) != Elf64DiagnosticImage.CodeWord ||
            !prepared.TryCopyFromInactiveUser(layout.StackPointer, read) ||
            global::System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(read) != Elf64DiagnosticImage.ArgumentCount)
        {
            return "FAIL vmuaccess: entry or argc copy.";
        }

        // Scratch area straddles two mapped stack pages, below initial SP.
        ulong scratch = layout.StackStart + 4094;
        if (scratch + 4 > layout.StackPointer ||
            !prepared.TryCopyToInactiveUser(scratch, [0x12, 0x34, 0x56, 0x78]) ||
            !prepared.TryCopyFromInactiveUser(scratch, read[..4]) ||
            read[0] != 0x12 || read[1] != 0x34 || read[2] != 0x56 || read[3] != 0x78)
        {
            return "FAIL vmuaccess: cross-page stack copy.";
        }

        Span<byte> tail = stackalloc byte[2];
        if (!prepared.TryCopyFromInactiveUser(layout.StackTop - 2, tail))
        {
            return "FAIL vmuaccess: stack boundary read.";
        }
        read.Fill(0xa5);
        if (prepared.TryCopyToInactiveUser(layout.EntryPoint, [0]) ||
            prepared.TryCopyFromInactiveUser(layout.GuardStart, read) ||
            prepared.TryCopyToInactiveUser(layout.StackTop - 2, [1, 2, 3, 4]) ||
            prepared.TryCopyFromInactiveUser(ulong.MaxValue, read))
        {
            return "FAIL vmuaccess: invalid range or RX write accepted.";
        }
        foreach (byte value in read)
        {
            if (value != 0xa5)
            {
                return "FAIL vmuaccess: rejected copy changed destination.";
            }
        }
        if (!prepared.TryCopyFromInactiveUser(layout.StackTop - 2, read[..2]) ||
            read[0] != tail[0] || read[1] != tail[1] ||
            !prepared.TryCopyFromInactiveUser(layout.EntryPoint, read) ||
            global::System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(read) != Elf64DiagnosticImage.CodeWord)
        {
            return "FAIL vmuaccess: rejected write changed memory.";
        }
        return "PASS vmuaccess: ELF code/argc, cross-page RW copy, RX/guard/unmapped/overflow rejection.";
    }

    /// <summary>
    /// Executes the fixed SYSCALL dispatch and error-return probe on the boot CPU.
    /// The bounded write is staged in native memory and published on return.
    /// Not a general application launcher or syscall service.
    /// </summary>
    public static string RunX64SyscallProbe()
    {
        ulong? address = ProcessRootDiagnostics.SelectElfAddress();
        if (!address.HasValue)
        {
            return "FAIL vmsyscall: no available diagnostic address on this architecture.";
        }
        ElfLoadStatus status = Elf64DiagnosticImage.Prepare(address.Value,
            policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit),
            out var process, out var metadata, execute: true, syscall: true);
        using var prepared = process;
        if (status != ElfLoadStatus.Success || prepared is null || !metadata.HasValue)
        {
            return "FAIL vmsyscall: ELF preparation failed: " + status + ".";
        }
        return ProcessRootDiagnostics.RunSyscallElf(prepared, Elf64DiagnosticImage.SyscallCodeWord,
            Elf64DiagnosticImage.ArgumentCount);
    }

    /// <summary>
    /// Creates a new on-disk copy of the approved x64 diagnostic ELF.
    /// Requires an existing writable directory; never overwrites a file.
    /// </summary>
    public static string InstallX64SyscallProbeFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path[0] != '/' || path.IndexOf('\0') >= 0)
        {
            return "FAIL vmelfinstall: absolute VFS file path required.";
        }
        int separator = path.LastIndexOf('/');
        string leaf = path[(separator + 1)..];
        if (leaf.Length == 0 || leaf is "." or ".." || VfsManager.IsReadOnlyPath(path))
        {
            return "FAIL vmelfinstall: invalid or read-only path.";
        }
        ulong? address = ProcessRootDiagnostics.SelectElfAddress();
        if (!address.HasValue || !Elf64DiagnosticImage.TryCreate(address.Value, out byte[] image,
            out _, out _, execute: true, syscall: true))
        {
            return "FAIL vmelfinstall: no available x64 diagnostic address.";
        }
        try
        {
            string parentPath = separator == 0 ? "/" : path[..separator];
            if (!VfsManager.TryOpenDirectory(parentPath, out IVfsDirectoryHandle? parent))
            {
                return "FAIL vmelfinstall: parent directory unavailable.";
            }
            using (parent)
            {
                if (parent.TryLookup(leaf, out IVfsNodeHandle? existing))
                {
                    existing.Dispose();
                    return "FAIL vmelfinstall: path already exists (not overwritten).";
                }
                if (!parent.TryCreateFile(leaf, VfsMode.RegularFile | VfsMode.OwnerRead | VfsMode.OwnerWrite,
                    out IVfsNodeHandle? created))
                {
                    return "FAIL vmelfinstall: create failed.";
                }
                using (created)
                {
                    if (created is not IVfsFileHandle file ||
                        file.Write(image) != image.Length || !file.TryFlush())
                    {
                        return "FAIL vmelfinstall: write or flush failed; remove incomplete file before retry.";
                    }
                }
            }
            ElfLoadStatus status = ElfExecutableFile.Read(path, image.Length, out byte[]? readback);
            if (status != ElfLoadStatus.Success || readback is null || !readback.AsSpan().SequenceEqual(image))
            {
                return "FAIL vmelfinstall: file readback failed; remove incomplete file before retry.";
            }
            return "PASS vmelfinstall: " + image.Length + " ELF bytes written and verified.";
        }
        catch (IOException)
        {
            return "FAIL vmelfinstall: file I/O failed; inspect the destination before retry.";
        }
        catch (UnauthorizedAccessException)
        {
            return "FAIL vmelfinstall: access denied.";
        }
        catch (ObjectDisposedException)
        {
            return "FAIL vmelfinstall: file handle closed unexpectedly.";
        }
    }

    /// <summary>
    /// Reads an approved fixed ELF from VFS and runs the existing bounded
    /// hardware diagnostic. Other binaries are never admitted to execution.
    /// </summary>
    public static string RunX64SyscallFileProbe(string path)
    {
        ulong? address = ProcessRootDiagnostics.SelectElfAddress();
        if (!address.HasValue)
        {
            return "FAIL vmsyscallfile: no available x64 diagnostic address.";
        }
        ElfLoadStatus status = ElfExecutableFile.Read(path, 4096, out byte[]? image);
        if (status != ElfLoadStatus.Success || image is null)
        {
            return "FAIL vmsyscallfile: file snapshot failed: " + status + ".";
        }
        status = Elf64DiagnosticImage.PrepareApprovedSyscallSnapshot(address.Value, image,
            policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit),
            out var process, out var metadata);
        using var prepared = process;
        if (status != ElfLoadStatus.Success || prepared is null || !metadata.HasValue)
        {
            return "FAIL vmsyscallfile: approved ELF preparation failed: " + status + ".";
        }
        string result = ProcessRootDiagnostics.RunSyscallElf(prepared, Elf64DiagnosticImage.SyscallCodeWord,
            Elf64DiagnosticImage.ArgumentCount);
        return result.StartsWith("Hello, Cosmos!\nPASS vmsyscall:", StringComparison.Ordinal)
            ? result + "\nPASS vmsyscallfile: approved VFS snapshot executed."
            : "FAIL vmsyscallfile: " + result;
    }

    /// <summary>
    /// Launches a supported disk ELF with automatic BSP user-entry setup.
    /// Uses a single immutable file snapshot and bounded native execution profiles.
    /// </summary>
    public static string RunX64ExternalCommand(string path) => RunX64ExternalCommand(path, []);

    /// <summary>Launches a supported static ELF with validated shell arguments.</summary>
    public static string RunX64ExternalCommand(string path, string[] arguments) =>
        RunX64ExternalCommand(path, arguments, out _);

    /// <summary>Runs a supported external command; exitCode is -1 when there is no normal process exit.</summary>
    public static string RunX64ExternalCommand(string path, string[] arguments, out int exitCode)
    {
        ExternalCommandResult result = ExecuteX64ExternalCommand(path, arguments);
        exitCode = result.ExitCode ?? -1;
        return result.Diagnostic;
    }

    /// <summary>Executes a supported external ELF and returns its verified, typed outcome.</summary>
    public static ExternalCommandResult ExecuteX64ExternalCommand(string path, string[] arguments)
    {
        ulong? address = ProcessRootDiagnostics.SelectElfAddress();
        if (!address.HasValue)
        {
            return ExternalCommandResult.Failed("FAIL external: no available x64 execution address.");
        }
        ElfLoadStatus status = ElfExecutableFile.Read(path, 4096, out byte[]? image);
        if (status != ElfLoadStatus.Success || image is null)
        {
            return ExternalCommandResult.Failed("FAIL external: file snapshot failed: " + status + ".");
        }
        // Host-built commands may carry a different diagnostic slot than the
        // running kernel. Only exact approved profiles can be rebased.
        if (!Gen3StaticElfImage.TryRebaseApprovedCommand(address.Value, image, out byte[] rebased))
        {
            return ExternalCommandResult.Failed("FAIL external: unsupported or invalid ELF: InvalidExecutable.");
        }
        image = rebased;
        if (Gen3StaticElfImage.IsLoopImage(address.Value, image))
        {
            return RunCancellableLoop(address.Value, image, path, arguments);
        }
        if (Gen3StaticElfImage.IsBudgetImage(address.Value, image))
        {
            if (!Gen3StaticElfImage.TryGetInstructionBudget(arguments, out int expectedSteps))
            {
                return ExternalCommandResult.Failed("FAIL external: budget requires one decimal argument from 1 to 255.");
            }
            return RunBudgetSlice(address.Value, image, path, arguments, expectedSteps);
        }
        if (Gen3StaticElfImage.IsScriptImage(address.Value, image))
        {
            if (arguments.Length != 0)
            {
                return ExternalCommandResult.Failed("FAIL external: finite script accepts no arguments.");
            }
            status = Elf64DiagnosticImage.PrepareScriptSnapshot(address.Value, image, path,
                policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit),
                out var scriptProcess, out var scriptMetadata);
            using var preparedScript = scriptProcess;
            if (status != ElfLoadStatus.Success || preparedScript is null || !scriptMetadata.HasValue)
            {
                return ExternalCommandResult.Failed("FAIL external: script ELF preparation failed: " + status + ".");
            }
            string scriptSetup = ProcessRootDiagnostics.SetupUserEntry();
            if (!scriptSetup.StartsWith("PASS vmring3setup:", StringComparison.Ordinal))
            {
                return ExternalCommandResult.Failed("FAIL external: " + scriptSetup);
            }
            string scriptResult = ProcessRootDiagnostics.RunSyscallElf(preparedScript, Gen3StaticElfImage.ScriptCodeWord, 1);
            const string scriptPrefix = "PASS vmscript: boot state restored and frames reclaimed.\n";
            if (!scriptResult.StartsWith(scriptPrefix, StringComparison.Ordinal))
            {
                return ExternalCommandResult.Failed(scriptResult);
            }
            int separator = scriptResult.IndexOf('\n', scriptPrefix.Length);
            if (separator < 0 || !int.TryParse(scriptResult.AsSpan(scriptPrefix.Length, separator - scriptPrefix.Length), out int actualCode) ||
                actualCode < 0 || actualCode > 255)
            {
                return ExternalCommandResult.Failed("FAIL vmscript: invalid captured exit status.");
            }
            return ExternalCommandResult.Exited(actualCode, scriptResult[(separator + 1)..], scriptResult);
        }
        if (Gen3StaticElfImage.IsFaultImage(address.Value, image))
        {
            if (!Gen3StaticElfImage.TryGetExpectedFaultVector(arguments, out int expectedVector))
            {
                return ExternalCommandResult.Failed("FAIL external: fault requires ud, gp or pf.");
            }
            status = Elf64DiagnosticImage.PrepareFaultSnapshot(address.Value, image, path, arguments,
                policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit),
                out var faultProcess, out var faultMetadata);
            using var preparedFault = faultProcess;
            if (status != ElfLoadStatus.Success || preparedFault is null || !faultMetadata.HasValue)
            {
                return ExternalCommandResult.Failed("FAIL external: fault ELF preparation failed: " + status + ".");
            }
            string faultSetup = ProcessRootDiagnostics.SetupUserEntry();
            if (!faultSetup.StartsWith("PASS vmring3setup:", StringComparison.Ordinal))
            {
                return ExternalCommandResult.Failed("FAIL external: " + faultSetup);
            }
            string faultResult = ProcessRootDiagnostics.RunSyscallElf(preparedFault, Gen3StaticElfImage.FaultCodeWord, 2);
            const string faultPrefix = "PASS vmfault: boot state restored and frames reclaimed.\n";
            if (!faultResult.StartsWith(faultPrefix, StringComparison.Ordinal))
            {
                return ExternalCommandResult.Failed(faultResult);
            }
            if (!int.TryParse(faultResult[faultPrefix.Length..], out int actualVector) || actualVector != expectedVector)
            {
                return ExternalCommandResult.Failed("FAIL vmfault: captured hardware vector differed.");
            }
            // A recovered exception is not a normal process exit.
            return ExternalCommandResult.Faulted(actualVector, faultResult);
        }
        if (Gen3StaticElfImage.IsExitImage(address.Value, image))
        {
            if (!Gen3StaticElfImage.TryGetExpectedExitCode(arguments, out int expectedExitCode))
            {
                return ExternalCommandResult.Failed("FAIL external: retcode requires one decimal argument from 0 to 255.");
            }
            status = Elf64DiagnosticImage.PrepareExitSnapshot(address.Value, image, path, arguments,
                policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit),
                out var exitProcess, out var exitMetadata);
            using var preparedExit = exitProcess;
            if (status != ElfLoadStatus.Success || preparedExit is null || !exitMetadata.HasValue)
            {
                return ExternalCommandResult.Failed("FAIL external: exit ELF preparation failed: " + status + ".");
            }
            string exitSetup = ProcessRootDiagnostics.SetupUserEntry();
            if (!exitSetup.StartsWith("PASS vmring3setup:", StringComparison.Ordinal))
            {
                return ExternalCommandResult.Failed("FAIL external: " + exitSetup);
            }
            string exitResult = ProcessRootDiagnostics.RunSyscallElf(preparedExit, Gen3StaticElfImage.ExitCodeWord, 2);
            const string exitPrefix = "PASS vmexit: boot state restored and frames reclaimed.\n";
            if (!exitResult.StartsWith(exitPrefix, StringComparison.Ordinal))
            {
                return ExternalCommandResult.Failed(exitResult);
            }
            if (!int.TryParse(exitResult[exitPrefix.Length..], out int actualExitCode) || actualExitCode != expectedExitCode)
            {
                return ExternalCommandResult.Failed("FAIL vmexit: captured exit code differed.");
            }
            return ExternalCommandResult.Exited(actualExitCode, string.Empty, exitResult);
        }
        bool args = Gen3StaticElfImage.IsArgsImage(address.Value, image);
        if (args)
        {
            if (!Gen3StaticElfImage.TryGetExpectedArguments(arguments, out string expectedArgs))
            {
                return ExternalCommandResult.Failed("FAIL external: args requires 1-8 nonempty printable ASCII arguments, at most 512 output bytes including newlines.");
            }
            status = Elf64DiagnosticImage.PrepareArgsSnapshot(address.Value, image, path, arguments,
                policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit),
                out var argsProcess, out var argsMetadata, out _);
            using var preparedArgs = argsProcess;
            if (status != ElfLoadStatus.Success || preparedArgs is null || !argsMetadata.HasValue)
            {
                return ExternalCommandResult.Failed("FAIL external: argument ELF preparation failed: " + status + ".");
            }
            string argsSetup = ProcessRootDiagnostics.SetupUserEntry();
            if (!argsSetup.StartsWith("PASS vmring3setup:", StringComparison.Ordinal))
            {
                return ExternalCommandResult.Failed("FAIL external: " + argsSetup);
            }
            string argsResult = ProcessRootDiagnostics.RunSyscallElf(preparedArgs, Gen3StaticElfImage.ArgsCodeWord,
                (ulong)arguments.Length + 1);
            const string argsPrefix = "PASS vmargs: boot state restored and frames reclaimed.\n";
            if (!argsResult.StartsWith(argsPrefix, StringComparison.Ordinal))
            {
                return ExternalCommandResult.Failed(argsResult);
            }
            if (argsResult != argsPrefix + expectedArgs)
            {
                return ExternalCommandResult.Failed("FAIL vmargs: captured output differed.");
            }
            return ExternalCommandResult.Exited(0, argsResult[argsPrefix.Length..], argsResult);
        }
        if (arguments.Length != 0)
        {
            return ExternalCommandResult.Failed("FAIL external: this execution profile accepts no arguments.");
        }
        status = Elf64DiagnosticImage.PrepareApprovedSyscallSnapshot(address.Value, image,
            policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit),
            out var process, out var metadata);
        bool print = false;
        string expected = string.Empty;
        if (status == ElfLoadStatus.InvalidExecutable && process is null)
        {
            print = true;
            status = Elf64DiagnosticImage.PreparePrintSnapshot(address.Value, image,
                policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit),
                out process, out metadata, out expected);
        }
        using var prepared = process;
        if (status != ElfLoadStatus.Success || prepared is null || !metadata.HasValue)
        {
            return ExternalCommandResult.Failed("FAIL external: unsupported or invalid ELF: " + status + ".");
        }
        string setup = ProcessRootDiagnostics.SetupUserEntry();
        if (!setup.StartsWith("PASS vmring3setup:", StringComparison.Ordinal))
        {
            return ExternalCommandResult.Failed("FAIL external: " + setup);
        }
        string result = ProcessRootDiagnostics.RunSyscallElf(prepared, Elf64DiagnosticImage.SyscallCodeWord,
            print ? 1UL : Elf64DiagnosticImage.ArgumentCount);
        if (print)
        {
            const string prefix = "PASS vmprint: boot state restored and frames reclaimed.\n";
            if (!result.StartsWith(prefix, StringComparison.Ordinal))
            {
                return ExternalCommandResult.Failed(result);
            }
            if (result != prefix + expected)
            {
                return ExternalCommandResult.Failed("FAIL vmprint: captured output differed.");
            }
            return ExternalCommandResult.Exited(0, result[prefix.Length..], result);
        }
        if (result.StartsWith("Hello, Cosmos!\nPASS vmsyscall:", StringComparison.Ordinal))
        {
            return ExternalCommandResult.Exited(0, "Hello, Cosmos!\n", result + "\nPASS vmsyscallfile: VFS snapshot executed.");
        }
        return ExternalCommandResult.Failed(result);
    }

    // Every slice uses the original immutable native instruction-budget
    // admission and fully retires its address space before this method returns.
    private static ExternalCommandResult RunBudgetSlice(ulong address, byte[] image, string path,
        string[] arguments, int expectedSteps)
    {
        ElfLoadStatus status = Elf64DiagnosticImage.PrepareBudgetSnapshot(address, image, path, arguments,
            policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit),
            out var budgetProcess, out var budgetMetadata);
        using var preparedBudget = budgetProcess;
        if (status != ElfLoadStatus.Success || preparedBudget is null || !budgetMetadata.HasValue)
        {
            return ExternalCommandResult.Failed("FAIL external: budget ELF preparation failed: " + status + ".");
        }
        string budgetSetup = ProcessRootDiagnostics.SetupUserEntry();
        if (!budgetSetup.StartsWith("PASS vmring3setup:", StringComparison.Ordinal))
        {
            return ExternalCommandResult.Failed("FAIL external: " + budgetSetup);
        }
        string budgetResult = ProcessRootDiagnostics.RunSyscallElf(preparedBudget, Gen3StaticElfImage.BudgetCodeWord, 2);
        const string budgetPrefix = "PASS vmbudget: boot state restored and frames reclaimed.\n";
        if (!budgetResult.StartsWith(budgetPrefix, StringComparison.Ordinal))
        {
            return ExternalCommandResult.Failed(budgetResult);
        }
        if (!int.TryParse(budgetResult.AsSpan(budgetPrefix.Length), out int actualSteps) || actualSteps != expectedSteps)
        {
            return ExternalCommandResult.Failed("FAIL vmbudget: captured hardware step count differed.");
        }
        // Watchdog termination is not a normal user exit.
        return ExternalCommandResult.BudgetExhausted(actualSteps, budgetResult);
    }

    // Persistent cooperative foreground workload, NOT general process
    // preemption. Between slices the original IDT/root and IRQ handlers
    // are active, so Ctrl-C can be received without polling the keyboard.
    private static ExternalCommandResult RunCancellableLoop(ulong address, byte[] image, string path, string[] arguments)
    {
        const int MaxSteps = 300 * 255;
        const uint SliceDelayMs = 100;
        const uint VerifySliceDelayMs = 10;
        bool verify = arguments.Length == 1 && arguments[0] == "verify";
        if (arguments.Length != 0 && !verify)
        {
            return ExternalCommandResult.Failed("FAIL external: usage: loop [verify].");
        }
        if (!TimerManager.IsEnabled || !TimerManager.IsInitialized)
        {
            return ExternalCommandResult.Failed("FAIL external: loop requires an initialized kernel timer.");
        }
        using var cancellation = ForegroundCommandCancellation.TryBegin();
        if (cancellation is null)
        {
            return ExternalCommandResult.Failed("FAIL external: loop requires the active local keyboard session.");
        }

        const string cancelledPrefix = "cancelled\n";
        const string budgetPrefix = "budget\n";
        int runs = verify ? 2 : 1;
        for (int run = 1; run <= runs; run++)
        {
            // One immutable snapshot, but a freshly prepared and independently
            // retired root per run. The prior using scope ends before restart.
            if (cancellation.IsCancellationRequested)
            {
                return ExternalCommandResult.Cancelled("CANCELLED vmloop: before run " + run + ".");
            }
            ElfLoadStatus status = Elf64DiagnosticImage.PrepareBudgetSnapshot(address, image, path, ["255"],
                policy => PreparedUserProcess.CreateX64Inactive(policy, Elf64DiagnosticImage.TableLimit),
                out var process, out var metadata);
            using var prepared = process;
            if (status != ElfLoadStatus.Success || prepared is null || !metadata.HasValue)
            {
                return ExternalCommandResult.Failed("FAIL vmloop: persistent ELF preparation failed: " + status + ".");
            }
            string setup = ProcessRootDiagnostics.SetupUserEntry();
            if (!setup.StartsWith("PASS vmring3setup:", StringComparison.Ordinal))
            {
                return ExternalCommandResult.Failed(setup);
            }

            Console.WriteLine(verify ? "Persistent loop verification " + run + "/" + runs +
                ". Press Ctrl-C to cancel." : "Persistent loop running. Press Ctrl-C to cancel.");
            string result = ProcessRootDiagnostics.RunPersistentBudget(prepared,
                () => cancellation.IsCancellationRequested,
                () => TimerManager.Wait(verify ? VerifySliceDelayMs : SliceDelayMs));
            if (result.StartsWith(cancelledPrefix, StringComparison.Ordinal))
            {
                return ExternalCommandResult.Cancelled(result.Substring(cancelledPrefix.Length));
            }
            if (!result.StartsWith(budgetPrefix, StringComparison.Ordinal))
            {
                return ExternalCommandResult.Failed(result);
            }
            if (!verify)
            {
                return ExternalCommandResult.BudgetExhausted(MaxSteps, result.Substring(budgetPrefix.Length));
            }
            Console.WriteLine("PASS vmloopverify: run " + run + "/" + runs + " reached the full bound and retired.");
        }
        // Report the actual outcome of the final native workload, not a
        // fabricated ELF exit code. Both runs must have reached the limit.
        return ExternalCommandResult.BudgetExhausted(MaxSteps,
            "PASS vmloopverify: 2 independent runs, 600 persistent slices, 153000 verified instructions; " +
            "fresh TLS pages verified and both roots reclaimed.");
    }

    /// <summary>
    /// Prepares a bounded static x64 ELF from VFS in an inactive address
    /// space, checks the initial stack and retires it without execution.
    /// </summary>
    public static string PrepareX64ElfFile(string path)
    {
        if (!ProcessRootDiagnostics.SelectElfAddress().HasValue)
        {
            return "FAIL vmelfload: x64 preparation provider unavailable.";
        }
        const int maxFileBytes = 8 * 1024 * 1024;
        const ulong maxImageBytes = 8 * 1024 * 1024;
        const int stackBytes = 64 * 1024;
        const ulong stackTop = 0x00007ffffff00000;
        var policy = new ElfLoadPolicy(ElfMachine.X64, 4096, 0x0000800000000000, 4096, maxImageBytes);
        // Diagnostic only: no executable runs with these deterministic auxv bytes.
        ElfLoadStatus status = Elf64ProcessLoader.PrepareX64FromPath(path, maxFileBytes,
            policy, maxImageBytes + stackBytes, 128, stackTop, stackBytes,
            [path], [], new byte[16], out var process, out var metadata);
        using var prepared = process;
        if (status != ElfLoadStatus.Success || prepared is null || !metadata.HasValue)
        {
            return "FAIL vmelfload: ELF preparation failed: " + status + ".";
        }
        var layout = metadata.Value;
        Span<byte> argc = stackalloc byte[8];
        if (!prepared.IsSealed || prepared.ResidentBytes != layout.MappedBytes ||
            !prepared.TryCopyFromInactiveUser(layout.StackPointer, argc) ||
            global::System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(argc) != 1 ||
            prepared.TryCopyFromInactiveUser(layout.GuardStart, argc))
        {
            return "FAIL vmelfload: sealed image, argc or guard verification failed.";
        }
        prepared.Dispose();
        return "PASS vmelfload: entry=0x" + layout.EntryPoint.ToString("X") +
            "; mapped=" + layout.MappedBytes + " bytes; inactive image retired without execution.";
    }

}
