// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core;

namespace Cosmos.Kernel.HAL.Boot;

/// <summary>Access to the existing Core feature switches, without exposing Core to System.</summary>
internal static class FeatureQuery
{
    internal static bool BootConsole => CosmosFeatures.BootConsoleEnabled;
    internal static bool Interrupts => CosmosFeatures.InterruptsEnabled;
    internal static bool Uart => CosmosFeatures.UARTEnabled;
    internal static bool Pci => CosmosFeatures.PCIEnabled;
    internal static bool Timer => CosmosFeatures.TimerEnabled;
    internal static bool Keyboard => CosmosFeatures.KeyboardEnabled;
    internal static bool Mouse => CosmosFeatures.MouseEnabled;
    internal static bool Network => CosmosFeatures.NetworkEnabled;
    internal static bool Scheduler => CosmosFeatures.SchedulerEnabled;
    internal static bool Graphics => CosmosFeatures.GraphicsEnabled;
    internal static bool Storage => CosmosFeatures.StorageEnabled;
    internal static bool Fat => CosmosFeatures.FatEnabled;
    internal static bool Usb => CosmosFeatures.UsbEnabled;
    internal static bool Audio => CosmosFeatures.AudioEnabled;
    internal static bool FinalizerThread => CosmosFeatures.FinalizerThreadEnabled;
}
