// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.Processes;

namespace Cosmos.Kernel.HAL.Processes;

// Architecture registration seam; no public HAL API and no dependency on
// Core.X64 from System or the architecture-neutral HAL.
internal static class ProcessRootDiagnostics
{
    private static Func<string>? s_probe;
    private static Func<UnpublishedUserProcess, Func<bool>, Action, string>? s_persistentBudget;

    internal static void RegisterPersistentBudget(Func<UnpublishedUserProcess, Func<bool>, Action, string> run) =>
        s_persistentBudget = run;

    internal static string RunPersistentBudget(PreparedUserProcess process, Func<bool> cancelled, Action wait) =>
        s_persistentBudget?.Invoke(process.CoreOwner, cancelled, wait) ?? "FAIL vmloop: persistent context provider unavailable.";
    private static Func<UnpublishedUserProcess, ulong, ulong, string>? s_syscallElfProbe;
    private static Func<UnpublishedUserProcess, ulong, ulong, string>? s_userElfProbe;
    private static Func<string>? s_entrySetup;
    private static Func<UnpublishedUserProcess, string>? s_entryCheck;
    private static Func<ulong?>? s_selectElfAddress;
    private static Func<UnpublishedUserProcess, ulong, ulong, string>? s_elfProbe;

    internal static void Register(Func<string> probe) => s_probe = probe;

    internal static void RegisterElf(Func<ulong?> select,
        Func<UnpublishedUserProcess, ulong, ulong, string> probe)
    {
        s_selectElfAddress = select;
        s_elfProbe = probe;
    }

    internal static void RegisterUserEntrySetup(Func<string> setup) => s_entrySetup = setup;

    internal static string SetupUserEntry() =>
        s_entrySetup?.Invoke() ?? "FAIL vmring3setup: no x64 setup provider.";

    internal static void RegisterUserEntryCheck(Func<UnpublishedUserProcess, string> check) => s_entryCheck = check;

    internal static string CheckUserEntry(PreparedUserProcess process) =>
        s_entryCheck?.Invoke(process.CoreOwner) ?? "FAIL vmring3check: no x64 descriptor diagnostic.";

    internal static void RegisterUserElf(Func<UnpublishedUserProcess, ulong, ulong, string> probe) =>
        s_userElfProbe = probe;

    internal static string RunUserElf(PreparedUserProcess process, ulong code, ulong argc) =>
        s_userElfProbe?.Invoke(process.CoreOwner, code, argc) ?? "FAIL vmring3: no x64 user execution provider.";

    internal static void RegisterSyscallElf(Func<UnpublishedUserProcess, ulong, ulong, string> probe) =>
        s_syscallElfProbe = probe;

    internal static string RunSyscallElf(PreparedUserProcess process, ulong code, ulong argc) =>
        s_syscallElfProbe?.Invoke(process.CoreOwner, code, argc) ?? "FAIL vmsyscall: no x64 syscall diagnostic.";

    internal static ulong? SelectElfAddress() => s_selectElfAddress?.Invoke();

    internal static string RunElf(PreparedUserProcess process, ulong code, ulong argc) =>
        s_elfProbe?.Invoke(process.CoreOwner, code, argc) ?? "FAIL vmelf: no ELF hardware diagnostic.";

    internal static string Run() =>
        s_probe?.Invoke() ?? "FAIL vmroot: no root diagnostic for this architecture.";
}
