// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Kernel.System.Network.Protocols;

/// <summary>
/// What a pass over <see cref="OutgoingQueue"/> did with one packet, and, for
/// the whole pass, why its caller would make another one.
/// </summary>
internal enum PassOutcome
{
    /// <summary>The packet left the queue: the device took it, or it has no route. For a pass, nothing is left that its caller waits for.</summary>
    Left,

    /// <summary>The packet waits for its next hop's MAC address.</summary>
    Waiting,

    /// <summary>The device refused the frame, which stays queued for the next pass.</summary>
    Refused,
}
