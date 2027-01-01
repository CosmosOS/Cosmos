// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.Network;

/// <summary>
/// The addresses clients and listeners are bound to on one port: which two
/// cannot share it, and which one a packet sent to the port is for. The
/// unspecified address, <c>0.0.0.0</c> or <c>::</c>, stands for every address
/// of its IP version.
/// </summary>
internal static class LocalBinding
{
    /// <summary>
    /// Whether two addresses cannot be bound on the same port: they are of
    /// the same IP version, and equal or one of them unspecified. An IPv4 and
    /// an IPv6 one share a port, as two .NET sockets do.
    /// </summary>
    public static bool Conflicts(Address first, Address second)
    {
        return first.IsIpv4 == second.IsIpv4 && (first.IsZero || second.IsZero || first.Equals(second));
    }

    /// <summary>
    /// How close <paramref name="bound"/> is to the address a packet was sent
    /// to; the closest of a port's takes the packet. From 3 down: that
    /// address, every address of its IP version, every address of the other
    /// one, another address. None is refused: what is bound alone to a port
    /// gets all that comes to it.
    /// </summary>
    public static int Closeness(Address bound, Address destination)
    {
        if (bound.IsZero)
        {
            return bound.IsIpv4 == destination.IsIpv4 ? 2 : 1;
        }

        return bound.Equals(destination) ? 3 : 0;
    }
}
