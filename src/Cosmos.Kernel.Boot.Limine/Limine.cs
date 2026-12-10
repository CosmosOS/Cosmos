namespace Cosmos.Kernel.Boot.Limine;

public static class Limine
{
    public static readonly LimineFramebufferRequest Framebuffer = new();
    public static readonly LimineHHDMRequest HHDM = new();
    public static readonly LimineMemmapRequest MemoryMap = new();
    public static readonly LimineRsdpRequest Rsdp = new();
    public static readonly LimineDTBRequest DTB = new();
    public static readonly LimineBootTimeRequest BootTime = new();
    public static readonly LimineEfiSystemTableRequest EfiSystemTable = new();
    public static readonly LimineExecutableCmdlineRequest ExecutableCmdline = new();
    public static readonly LimineStackSizeRequest StackSize = new(LimineStackSizeRequest.DefaultRequestedSize);
    public static readonly LimineSmpRequest SMP = new();

    /// <summary>Limine's command line or null when unavailable.</summary>
    public static unsafe byte* Cmdline
    {
        get
        {
            if (ExecutableCmdline.Response == null)
            {
                return null;
            }
            return ExecutableCmdline.Response->Cmdline;
        }
    }
}
