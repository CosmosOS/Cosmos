// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.HAL.Processes;
using Cosmos.Kernel.System.Processes.Elf;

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
    /// Executes the fixed SYSCALL write/unknown/exit probe on the boot CPU.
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
}
