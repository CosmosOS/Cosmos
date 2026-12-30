// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.IO;

namespace Cosmos.Kernel.System.Network;

/// <summary>
/// Represents IPv4 configuration.
/// </summary>
public class IPConfig
{
    /// <summary>
    /// One device and the configuration in force on it.
    /// </summary>
    private sealed class Entry
    {
        internal INetworkDevice Device { get; }

        internal IPConfig Config { get; }

        internal Entry(INetworkDevice device, IPConfig config)
        {
            Device = device;
            Config = config;
        }
    }

    /// <summary>
    /// Every configured interface. This is the only store: routing lookups and
    /// per-device lookups read the same list, so neither can drift from the
    /// other.
    /// </summary>
    private static readonly List<Entry> s_configs = [];

    /// <summary>
    /// The IPv4 address assigned to the device this configuration belongs to.
    /// </summary>
    public Address Address { get; }

    /// <summary>
    /// The subnet mask.
    /// </summary>
    public Address SubnetMask { get; }

    /// <summary>
    /// The default gateway address.
    /// </summary>
    public Address DefaultGateway { get; }

    /// <summary>
    /// Creates a IPv4 Configuration. Internal: a kernel reads a configuration
    /// back from <see cref="NetworkAdapter.IPConfig"/> and applies one with
    /// <see cref="Enable(Address, Address, Address)"/>; it never supplies the
    /// object itself, and the only caller is this class's own Enable.
    /// </summary>
    /// <param name="address">The IPv4 address to assign.</param>
    /// <param name="subnetMask">The subnet mask.</param>
    /// <param name="defaultGateway">The default gateway.</param>
    internal IPConfig(Address address, Address subnetMask, Address defaultGateway)
    {
        Address = address;
        SubnetMask = subnetMask;
        DefaultGateway = defaultGateway;
    }

    /// <summary>
    /// Record the configuration now in force on a device, replacing any
    /// earlier one so a reconfigured device leaves no stale route behind.
    /// </summary>
    /// <param name="device">The configured device.</param>
    /// <param name="config">The configuration applied to it.</param>
    internal static void Set(INetworkDevice device, IPConfig config)
    {
        for (int i = 0; i < s_configs.Count; i++)
        {
            if (s_configs[i].Device == device)
            {
                s_configs[i] = new Entry(device, config);
                return;
            }
        }

        s_configs.Add(new Entry(device, config));
    }

    /// <summary>
    /// Forget every configured interface. Internal: this drops the routing
    /// list alone, leaving the stack's address and MAC maps behind.
    /// <see cref="NetworkStack.RemoveAllConfigIP"/> is the complete reset and
    /// the only caller.
    /// </summary>
    internal static void RemoveAll()
    {
        s_configs.Clear();
    }

    /// <summary>
    /// Forget one device's configuration. Internal: like <see cref="RemoveAll"/>
    /// this drops the routing entry alone; <see cref="NetworkStack.RemoveConfigIP"/>
    /// drops the stack's maps with it and is the only caller.
    /// </summary>
    /// <param name="device">The device to forget.</param>
    internal static void Remove(INetworkDevice device)
    {
        for (int i = 0; i < s_configs.Count; i++)
        {
            if (s_configs[i].Device == device)
            {
                s_configs.RemoveAt(i);
                return;
            }
        }
    }

    /// <summary>
    /// The configuration in force on a device, or null when it has none.
    /// </summary>
    /// <param name="device">The device to look up.</param>
    internal static IPConfig? Get(INetworkDevice device)
    {
        foreach (Entry entry in s_configs)
        {
            if (entry.Device == device)
            {
                return entry.Config;
            }
        }

        return null;
    }

    /// <summary>
    /// Finds the source address to send to the specified destination from.
    /// Internal: every caller is a client inside this assembly choosing its own
    /// source address, and a kernel names an interface with a
    /// <see cref="NetworkAdapter"/> instead.
    /// </summary>
    /// <param name="destination">The destination IP address.</param>
    internal static Address? FindNetwork(Address destination)
    {
        if (destination is Address6)
        {
            return FindNetwork6();
        }

        Address? defaultRouteSource = null;

        foreach (Entry entry in s_configs)
        {
            IPConfig ipConfig = entry.Config;

            if (ipConfig.IsOnLink(destination))
            {
                return ipConfig.Address;
            }

            if (defaultRouteSource is null && !ipConfig.DefaultGateway.IsZero)
            {
                defaultRouteSource = ipConfig.Address;
            }

            if (!IsLocalAddress(destination))
            {
                return ipConfig.Address;
            }
        }

        return defaultRouteSource;
    }

    /// <summary>
    /// The IPv6 address to send from. There is no IPv6 routing table and no
    /// address configuration beyond the link-local address every device comes
    /// up with, so every IPv6 destination is sourced from the primary
    /// device's link-local address.
    /// </summary>
    /// <returns>The link-local address, or null when no device has one yet.</returns>
    private static Address? FindNetwork6()
    {
        INetworkDevice? device = NetworkManager.PrimaryDevice;
        return device is null ? null : NetworkStack.LinkLocalOf(device);
    }

    /// <summary>
    /// Enables a network device with the specified IP configuration.
    /// </summary>
    /// <param name="device">The network device to enable.</param>
    /// <param name="address">The IP address to assign to the device.</param>
    /// <param name="subnetMask">The subnet mask to use for the device.</param>
    /// <param name="defaultGateway">The default gateway address to use for the device.</param>
    internal static void Enable(INetworkDevice device, Address address, Address subnetMask, Address defaultGateway)
    {
        IPConfig config = new(address, subnetMask, defaultGateway);
        NetworkStack.ConfigIP(device, config);
        Serial.WriteString("[IPConfig] Config OK.\n");
    }

    /// <summary>
    /// Assign an IPv4 configuration to the primary network device.
    /// </summary>
    /// <param name="address">The IP address to assign.</param>
    /// <param name="subnetMask">The subnet mask to use.</param>
    /// <param name="defaultGateway">The default gateway address to use.</param>
    /// <returns><see langword="true"/> if the configuration was applied, <see langword="false"/> when there is no device.</returns>
    public static bool Enable(Address address, Address subnetMask, Address defaultGateway)
    {
        INetworkDevice? device = NetworkManager.PrimaryDevice;
        if (device is null)
        {
            return false;
        }

        Enable(device, address, subnetMask, defaultGateway);
        return true;
    }

    /// <summary>
    /// Assign an IPv4 configuration to a named network device.
    /// </summary>
    /// <param name="adapter">Handle to the device, from <see cref="NetworkManager.GetAdapter(int)"/>.</param>
    /// <param name="address">The IP address to assign.</param>
    /// <param name="subnetMask">The subnet mask to use.</param>
    /// <param name="defaultGateway">The default gateway address to use.</param>
    /// <returns><see langword="true"/> if the configuration was applied, <see langword="false"/> when the handle names no device.</returns>
    public static bool Enable(NetworkAdapter adapter, Address address, Address subnetMask, Address defaultGateway)
    {
        INetworkDevice? device = adapter.Device;
        if (device is null)
        {
            return false;
        }

        Enable(device, address, subnetMask, defaultGateway);
        return true;
    }

    /// <summary>
    /// Check if the given address is a local address.
    /// </summary>
    /// <param name="destIP">The address to check.</param>
    internal static bool IsLocalAddress(Address destIP)
    {
        for (int c = 0; c < s_configs.Count; c++)
        {
            if (s_configs[c].Config.IsOnLink(destIP))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an address is on this interface's link: in the subnet of the
    /// interface's own address.
    /// </summary>
    /// <param name="address">The address to check.</param>
    private bool IsOnLink(Address address)
    {
        return (Address & SubnetMask) == (address & SubnetMask);
    }

    /// <summary>
    /// Find the interface by the given IP address.
    /// </summary>
    /// <param name="sourceIP">Source IP.</param>
    internal static INetworkDevice? FindInterface(Address sourceIP)
    {
        return NetworkStack.AddressMap.TryGetValue(sourceIP, out INetworkDevice? device) ? device : null;
    }

    /// <summary>
    /// Finds where a packet that leaves by a device goes first: to its
    /// destination when that is on the device's link, to the device's
    /// default gateway otherwise (RFC 1122, section 3.3.1.1). The networks
    /// and the gateways of the other devices do not count, since the packet
    /// does not leave by them.
    /// </summary>
    /// <param name="device">The device the packet leaves by.</param>
    /// <param name="destination">The packet's destination.</param>
    /// <returns>The next hop, or null when the destination is off the link and the device has no gateway, or when the device has no configuration.</returns>
    internal static Address? FindNextHop(INetworkDevice device, Address destination)
    {
        IPConfig? config = Get(device);
        if (config is null)
        {
            return null;
        }

        if (config.IsOnLink(destination))
        {
            return destination;
        }

        return config.DefaultGateway.IsZero ? null : config.DefaultGateway;
    }
}
