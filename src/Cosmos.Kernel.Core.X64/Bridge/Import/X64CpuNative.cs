using System.Runtime.InteropServices;

namespace Cosmos.Kernel.Core.X64.Bridge;

internal static partial class X64CpuNative
{
    [LibraryImport("*", EntryPoint = "_native_cpu_rdtsc")]
    [SuppressGCTransition]
    public static partial ulong ReadTsc();

    [LibraryImport("*", EntryPoint = "_native_cpu_read_cr3")]
    [SuppressGCTransition]
    public static partial ulong ReadCr3();

    [LibraryImport("*", EntryPoint = "_native_cpu_read_cr4")]
    [SuppressGCTransition]
    public static partial ulong ReadCr4();

    [LibraryImport("*", EntryPoint = "_native_cpu_probe_process_root")]
    [SuppressGCTransition]
    public static partial uint ProbeProcessRoot(ulong kernelRoot, ulong processRoot);

    [LibraryImport("*", EntryPoint = "_native_cpu_probe_elf_words")]
    [SuppressGCTransition]
    public static partial uint ProbeElfWords(ulong kernelRoot, ulong processRoot,
        ulong codeAddress, ulong stackAddress, ulong expectedCode, ulong expectedArgc);

    [LibraryImport("*", EntryPoint = "_native_cpu_run_elf_user_probe")]
    [SuppressGCTransition]
    internal static partial uint RunElfUserProbe(ulong kernelRoot, ulong processRoot,
        ulong codeAddress, ulong stackAddress, ulong expectedCode, ulong expectedArgc);

    [LibraryImport("*", EntryPoint = "_native_cpu_resume_elf_budget")]
    [SuppressGCTransition]
    internal static unsafe partial uint ResumeElfBudget(ulong kernelRoot, ulong processRoot,
        ulong codeAddress, ulong stackAddress, ulong expectedCode, ulong expectedArgc, ulong* context);

    [LibraryImport("*", EntryPoint = "_native_cpu_copy_syscall_output")]
    [SuppressGCTransition]
    internal static unsafe partial uint CopySyscallOutput(byte* destination, ulong length);

    [LibraryImport("*", EntryPoint = "_native_cpu_read_user_entry_state")]
    [SuppressGCTransition]
    internal static unsafe partial void ReadUserEntryState(ulong* words);

    [LibraryImport("*", EntryPoint = "_native_cpu_user_entry_storage")]
    [SuppressGCTransition]
    internal static unsafe partial void ReadUserEntryStorage(ulong* words);

    [LibraryImport("*", EntryPoint = "_native_cpu_install_user_entry")]
    [SuppressGCTransition]
    internal static unsafe partial uint InstallUserEntry(ulong* state, ulong* plan);

    [LibraryImport("*", EntryPoint = "_native_cpu_verify_user_entry")]
    [SuppressGCTransition]
    internal static unsafe partial uint VerifyUserEntry(ulong* words);

    [LibraryImport("*", EntryPoint = "_native_cpu_flush_process_tlb")]
    [SuppressGCTransition]
    public static partial uint FlushProcessTlb(ulong expectedKernelRoot);

    [LibraryImport("*", EntryPoint = "_native_cpu_invlpg")]
    [SuppressGCTransition]
    public static partial void InvalidatePage(ulong virtualAddress);

    [LibraryImport("*", EntryPoint = "_native_cpu_rdmsr")]
    [SuppressGCTransition]
    public static partial ulong ReadMsr(uint index);
}
