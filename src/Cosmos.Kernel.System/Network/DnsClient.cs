// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

/*
* PROJECT:          Cosmos OS Development
* CONTENT:          DNS Client
* PROGRAMMERS:      Valentin Charbonnier <valentinbreiz@gmail.com>
*                   Port of Cosmos Code.
*/

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.System.Network.Protocols.Dns;
using Cosmos.Kernel.System.Network.Protocols.Udp;
using Cosmos.Kernel.System.Timers;

namespace Cosmos.Kernel.System.Network;

/// <summary>
/// Used to manage a DNS connection to a server.
/// </summary>
public sealed class DnsClient : UdpClient
{
    /// <summary>The class of an Internet question, the one every query asks (RFC 1035, section 3.2.4).</summary>
    private const ushort InternetClass = 1;

    // The last query sent and what it asked: a reply has to match them.
    private DnsPacketQuery? _query;
    private string _queryUrl = "";
    private ushort _queryType;

    /// <summary>
    /// Creates a client on a UDP port of its own, picked at random among the
    /// free ones, so that clients open at the same time each get the replies
    /// to their own queries.
    /// </summary>
    /// <exception cref="InvalidOperationException">No UDP port is free.</exception>
    public DnsClient()
    {
        if (!TryBindFreePort(Address4.Zero))
        {
            throw new InvalidOperationException("No UDP port of the dynamic range is free.");
        }
    }

    /// <summary>
    /// Connects to a DNS server on port 53.
    /// </summary>
    /// <param name="address">The DNS server address.</param>
    public void Connect(Address address)
    {
        Connect(address, DnsPacket.ServerPort);
    }

    /// <summary>
    /// Sends a DNS query for the given domain name string. The client then
    /// waits for the reply to this query alone: one to an earlier query is
    /// not read any more.
    /// </summary>
    /// <param name="url">The domain name string to query the DNS for, with or
    /// without the dot that ends a fully qualified name.</param>
    /// <param name="recordType">The record type to ask for, one of
    /// <see cref="DnsRecordType"/>. Defaults to <see cref="DnsRecordType.A"/>.
    /// Which version carries the query is decided by the server address passed
    /// to <see cref="Connect(Address)"/>, not by this.</param>
    /// <exception cref="InvalidOperationException">No DNS server has been set
    /// with Connect, or no configured interface can reach it.</exception>
    public void SendQuery(string url, ushort recordType = DnsRecordType.A)
    {
        if (_destination is null)
        {
            throw new InvalidOperationException("No network route to DNS server. Run 'netconfig' or 'dhcp' first.");
        }

        Address source = IPConfig.FindNetwork(_destination)
            ?? throw new InvalidOperationException("No network route to DNS server. Run 'netconfig' or 'dhcp' first.");
        DnsPacketQuery askPacket = new(source, _destination, LocalPort, url, recordType);
        _query = askPacket;
        _queryUrl = DnsPacketQuery.WithoutFinalDot(url);
        _queryType = recordType;

        askPacket.Network.Enqueue();
        NetworkStack.Update();
    }

    /// <summary>
    /// Receives data from the DNS remote host.
    /// </summary>
    /// <param name="timeout">The timeout value - by default 5000ms.</param>
    /// <returns>The first address for the queried name, or
    /// <see langword="null"/>. The null covers every way a lookup can fail
    /// (no reply before the timeout, a server error code, a name that does
    /// not exist, a reply carrying no address record), so a caller that needs
    /// to tell them apart must read the reply packet itself off the seam.</returns>
    public Address? Receive(int timeout = 5000)
    {
        List<Address>? addresses = ReceiveAll(timeout);
        return addresses is { Count: > 0 } ? addresses[0] : null;
    }

    /// <summary>
    /// Waits for the reply to the last query, resolves any CNAME chain in it
    /// and returns every address record for the final name. A datagram that
    /// does not answer that query, one to an earlier query or a forged one, is
    /// dropped and the wait goes on.
    /// </summary>
    /// <param name="timeout">The timeout value - by default 5000ms.</param>
    /// <returns>All resolved addresses, in server order, or
    /// <see langword="null"/> for any failure or timeout; see
    /// <see cref="Receive"/> for what the null covers.</returns>
    public List<Address>? ReceiveAll(int timeout = 5000)
    {
        if (_query is null)
        {
            return null;
        }

        // Checked every 10 ms, the timer's tick, as UdpClient.Receive does: a reply comes in a
        // few milliseconds, and checking every 100 ms made each lookup last 100 ms at least.
        long deadline = Stopwatch.GetTimestamp() + (timeout * Stopwatch.Frequency / 1000);
        DnsPacketAnswer? packet;
        while (!TryTakeReply(_query, out packet) && Stopwatch.GetTimestamp() - deadline < 0)
        {
            TimerManager.Wait(10);
        }

        if (packet is null)
        {
            return null;
        }

        if ((ushort)(packet.DnsFlags & 0x0F) != (ushort)ReplyCode.OK)
        {
            return null;
        }

        if (packet.Truncated)
        {
            // The parser stopped at a malformed section. The reply is dropped
            // whole, as a reply with a server error is: an address list cut
            // short would read as a shorter list.
            Serial.WriteString("[DNS] Malformed reply, dropping\n");
            return null;
        }

        if (packet.Answers is null || packet.Answers.Count == 0)
        {
            return null;
        }

        return ResolveAddresses(packet.Answers, _queryUrl);
    }

    /// <summary>
    /// Takes the datagrams queued so far, up to the one that answers
    /// <paramref name="query"/>; the ones before it are dropped.
    /// </summary>
    /// <param name="query">The last query sent.</param>
    /// <param name="reply">The reply, when one was queued.</param>
    /// <returns>True when the reply was queued.</returns>
    private bool TryTakeReply(DnsPacketQuery query, [NotNullWhen(true)] out DnsPacketAnswer? reply)
    {
        for (int queued = _rxBuffer.Count; queued > 0 && TryDequeue(out UdpPacket? received); queued--)
        {
            // Shorter than a DNS header, which the parser takes for granted.
            if (received.RawData.Length < received.Network.DataOffset + UdpPacket.UdpHeaderLength + DnsPacket.HeaderLength)
            {
                continue;
            }

            DnsPacketAnswer packet = new(received.RawData);
            if (IsReplyTo(packet, query))
            {
                reply = packet;
                return true;
            }
        }

        reply = null;
        return false;
    }

    /// <summary>
    /// Whether <paramref name="packet"/> answers <paramref name="query"/>, the
    /// last one sent, by the rules of RFC 5452, section 9.1: between the same
    /// two ends, with the same transaction ID and the same question. The
    /// client's port needs no look, since the datagram was queued on it. The
    /// parser reads no question from a reply with an error code, and may stop
    /// before it in a malformed one. No address is taken from either, so both
    /// match without it.
    /// </summary>
    private bool IsReplyTo(DnsPacketAnswer packet, DnsPacketQuery query)
    {
        if (packet.TransactionID != query.TransactionID || packet.SourcePort != query.DestinationPort
            || packet.SourceIP != query.DestinationIP || packet.DestinationIP != query.SourceIP)
        {
            return false;
        }

        if ((ushort)(packet.DnsFlags & 0x0F) != (ushort)ReplyCode.OK || packet.Truncated)
        {
            return true;
        }

        return packet.Queries is [DnsQuery question, ..]
            && question.Type == _queryType
            && question.Class == InternetClass
            && string.Equals(question.Name, _queryUrl, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Follows a CNAME chain from <paramref name="name"/>, then collects the final address records.
    /// </summary>
    private static List<Address>? ResolveAddresses(List<DnsAnswer> answers, string name)
    {
        string current = name;

        // Guards against a CNAME loop.
        HashSet<string> visited = new(StringComparer.OrdinalIgnoreCase);

        // At most one CNAME hop per answer record.
        for (int i = 0; i < answers.Count; i++)
        {
            DnsAnswer? cname = answers.Find(a =>
                a.Type == DnsRecordType.CNAME &&
                a.ResolvedName is not null &&
                string.Equals(a.ResolvedName, current, StringComparison.OrdinalIgnoreCase));

            if (cname?.CanonicalName is null)
            {
                break;
            }

            if (!visited.Add(current))
            {
                return null;
            }

            current = cname.CanonicalName;
        }

        // Collect the address records for the final name. A reply is free to
        // carry both types, and the record length is what decides which
        // address this is, so a record whose length disagrees with its type is
        // skipped rather than read past.
        List<Address> results = [];
        foreach (DnsAnswer record in answers)
        {
            if (record.ResolvedName is null ||
                !string.Equals(record.ResolvedName, current, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (record.Type == DnsRecordType.A && record.Address is { Length: 4 })
            {
                results.Add(new Address4(record.Address, 0));
            }
            else if (record.Type == DnsRecordType.AAAA && record.Address is { Length: 16 })
            {
                results.Add(new Address6(record.Address, 0));
            }
        }

        return results.Count > 0 ? results : null;
    }
}
