using System.Diagnostics.CodeAnalysis;

namespace Cosmos.Kernel.Core;

/// <summary>
/// Centralized feature flags for Cosmos kernel components.
/// These flags can be set via RuntimeHostConfigurationOption in csproj
/// and are used by ILC for trimming.
/// </summary>
internal static class CosmosFeatures
{
    /// <summary>
    /// Controls whetever serial is outputed as verbose during boot.
    /// Set via CosmosEnableBootConsole property in csproj
    /// </summary>
    [FeatureSwitchDefinition("Cosmos.Kernel.Core.BootConsole.Enabled")]
    public static bool BootConsoleEnabled =>
        AppContext.TryGetSwitch("Cosmos.Kernel.Core.BootConsole.Enabled", out bool enabled) ? enabled : true;

    /// <summary>
    /// Controls interrupt setup (IDT/IRQ). Disabling this also disables Timer, Keyboard,
    /// Mouse, Network, Scheduler, and Graphics via the MSBuild cascade in Sdk.targets.
    /// Set via CosmosEnableInterrupts property in csproj.
    /// </summary>
    [FeatureSwitchDefinition("Cosmos.Kernel.HAL.Interrupts.Enabled")]
    public static bool InterruptsEnabled =>
        AppContext.TryGetSwitch("Cosmos.Kernel.HAL.Interrupts.Enabled", out bool enabled) ? enabled : true;

    /// <summary>
    /// Controls UART support initialization.
    /// Set via CosmosEnableUART property in csproj.
    /// </summary>
    [FeatureSwitchDefinition("Cosmos.Kernel.HAL.UART.Enabled")]
    public static bool UARTEnabled =>
        AppContext.TryGetSwitch("Cosmos.Kernel.HAL.UART.Enabled", out bool enabled) ? enabled : true;

    /// <summary>
    /// Controls PCI support initialization.
    /// Set via CosmosEnablePCI property in csproj.
    /// </summary>
    [FeatureSwitchDefinition("Cosmos.Kernel.HAL.PCI.Enabled")]
    public static bool PCIEnabled =>
        AppContext.TryGetSwitch("Cosmos.Kernel.HAL.PCI.Enabled", out bool enabled) ? enabled : true;

    /// <summary>
    /// Controls timer (PIT/HPET) initialization. Disabling this also disables Scheduler.
    /// Set via CosmosEnableTimer property in csproj.
    /// </summary>
    [FeatureSwitchDefinition("Cosmos.Kernel.System.Timer.Enabled")]
    public static bool TimerEnabled =>
        AppContext.TryGetSwitch("Cosmos.Kernel.System.Timer.Enabled", out bool enabled) ? enabled : true;

    /// <summary>
    /// Controls keyboard support initialization.
    /// Set via CosmosEnableKeyboard property in csproj.
    /// </summary>
    [FeatureSwitchDefinition("Cosmos.Kernel.System.Input.Keyboard.Enabled")]
    public static bool KeyboardEnabled =>
        AppContext.TryGetSwitch("Cosmos.Kernel.System.Input.Keyboard.Enabled", out bool enabled) ? enabled : true;

    /// <summary>
    /// Controls network support initialization.
    /// Set via CosmosEnableNetwork property in csproj.
    /// </summary>
    [FeatureSwitchDefinition("Cosmos.Kernel.System.Network.Enabled")]
    public static bool NetworkEnabled =>
        AppContext.TryGetSwitch("Cosmos.Kernel.System.Network.Enabled", out bool enabled) ? enabled : true;

    /// <summary>
    /// Controls scheduler/threading support initialization.
    /// Set via CosmosEnableScheduler property in csproj.
    /// </summary>
    [FeatureSwitchDefinition("Cosmos.Kernel.Core.Scheduler.Enabled")]
    public static bool SchedulerEnabled =>
        AppContext.TryGetSwitch("Cosmos.Kernel.Core.Scheduler.Enabled", out bool enabled) ? enabled : true;

    /// <summary>
    /// Controls graphics support initialization.
    /// Set via CosmosEnableGraphics property in csproj.
    /// </summary>
    [FeatureSwitchDefinition("Cosmos.Kernel.System.Graphics.Enabled")]
    public static bool GraphicsEnabled =>
        AppContext.TryGetSwitch("Cosmos.Kernel.System.Graphics.Enabled", out bool enabled) ? enabled : true;

    /// <summary>
    /// Controls mouse support initialization.
    /// Set via CosmosEnableMouse property in csproj.
    /// </summary>
    [FeatureSwitchDefinition("Cosmos.Kernel.System.Input.Mouse.Enabled")]
    public static bool MouseEnabled =>
        AppContext.TryGetSwitch("Cosmos.Kernel.System.Input.Mouse.Enabled", out bool enabled) ? enabled : true;

    /// <summary>
    /// Controls block storage support initialization (AHCI/SATA, etc.).
    /// Requires PCI and Interrupts; the MSBuild cascade in Sdk.targets disables this when either is off.
    /// Set via CosmosEnableStorage property in csproj.
    /// </summary>
    [FeatureSwitchDefinition("Cosmos.Kernel.System.Storage.Enabled")]
    public static bool StorageEnabled =>
        AppContext.TryGetSwitch("Cosmos.Kernel.System.Storage.Enabled", out bool enabled) ? enabled : true;

    /// <summary>
    /// Controls FAT filesystem driver registration. Requires Storage; the
    /// MSBuild cascade in Sdk.targets disables this when Storage is off.
    /// Set via CosmosEnableFat property in csproj.
    /// </summary>
    [FeatureSwitchDefinition("Cosmos.Kernel.System.Filesystems.Fat.Enabled")]
    public static bool FatEnabled =>
        AppContext.TryGetSwitch("Cosmos.Kernel.System.Filesystems.Fat.Enabled", out bool enabled) ? enabled : true;

    /// <summary>
    /// Controls USB: the kit's xHCI, EHCI and OHCI host controller drivers,
    /// the hub driver and the USB keyboard, mouse and mass storage class
    /// drivers, which the driver manifest registers under this switch.
    /// Requires PCI; the MSBuild cascade in Sdk.targets disables this when
    /// PCI is off. When the property is not set, Sdk.targets enables it only
    /// if Keyboard, Mouse or Storage is on.
    /// Set via CosmosEnableUsb property in csproj.
    /// </summary>
    [FeatureSwitchDefinition("Cosmos.Kernel.HAL.Usb.Enabled")]
    public static bool UsbEnabled =>
        AppContext.TryGetSwitch("Cosmos.Kernel.HAL.Usb.Enabled", out bool enabled) ? enabled : true;

    /// <summary>
    /// Controls the audio stack: the HD Audio controller driver and the
    /// audio manager the ring reaches it through. Requires PCI; the MSBuild
    /// cascade in Sdk.targets disables this when PCI is off.
    /// Set via CosmosEnableAudio property in csproj.
    /// </summary>
    [FeatureSwitchDefinition("Cosmos.Kernel.System.Audio.Enabled")]
    public static bool AudioEnabled =>
        AppContext.TryGetSwitch("Cosmos.Kernel.System.Audio.Enabled", out bool enabled) ? enabled : true;

    /// <summary>
    /// Controls the finalizer thread: whether <c>Kernel.Start</c> turns
    /// <c>GarbageCollector.ThreadedFinalizer</c> on once the driver stage is done, so
    /// finalizers run on a thread of their own, as in .NET, rather than on the thread that
    /// collected or allocated. Requires Scheduler; the MSBuild cascade in Sdk.targets
    /// disables this when the scheduler is off.
    /// Set via CosmosEnableFinalizerThread property in csproj.
    /// </summary>
    [FeatureSwitchDefinition("Cosmos.Kernel.Core.FinalizerThread.Enabled")]
    public static bool FinalizerThreadEnabled =>
        AppContext.TryGetSwitch("Cosmos.Kernel.Core.FinalizerThread.Enabled", out bool enabled) ? enabled : true;

    /// <summary>
    /// Enables indexed unwind lookups when the kernel has an <c>.eh_frame_hdr</c> table.
    /// Set <c>UseExceptionFrameIndex</c> to false to always scan <c>.eh_frame</c>.
    /// </summary>
    [FeatureSwitchDefinition("Cosmos.Kernel.Core.ExceptionFrameIndex.Enabled")]
    public static bool ExceptionFrameIndexEnabled =>
        AppContext.TryGetSwitch("Cosmos.Kernel.Core.ExceptionFrameIndex.Enabled", out bool enabled) ? enabled : true;
}
