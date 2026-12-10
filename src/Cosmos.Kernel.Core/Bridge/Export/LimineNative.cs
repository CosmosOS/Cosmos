using System.Runtime.InteropServices;
using Cosmos.Kernel.Boot.Limine;
using Cosmos.Kernel.Core.Utilities;

namespace Cosmos.Kernel.Core.Bridge;

/// <summary>Exports Limine boot information to the freestanding C bootstrap.</summary>
internal static unsafe class LimineNative
{
    [UnmanagedCallersOnly(EntryPoint = "__get_limine_rsdp_address")]
    public static void* GetRsdpAddress()
    {
        return Limine.Rsdp.Response != null ? Limine.Rsdp.Response->Address : null;
    }

    [UnmanagedCallersOnly(EntryPoint = "__get_limine_hhdm_offset")]
    public static ulong GetHhdmOffset()
    {
        return Limine.HHDM.Response != null ? Limine.HHDM.Response->Offset : 0;
    }

    [UnmanagedCallersOnly(EntryPoint = "__get_limine_cmd_line")]
    public static byte* GetCmdLine()
    {
        return Limine.ExecutableCmdline.Response != null ? Limine.ExecutableCmdline.Response->Cmdline : null;
    }

    [UnmanagedCallersOnly(EntryPoint = "__get_limine_smp_response")]
    public static void* GetSmpResponse()
    {
        return Limine.SMP.Response;
    }

    [UnmanagedCallersOnly(EntryPoint = "__build_argv")]
    public static byte** __build_argv(byte* input, int* argc)
    {
        return ArgvParser.BuildArgv(input, argc);
    }
}
