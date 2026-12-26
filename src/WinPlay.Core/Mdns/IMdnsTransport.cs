// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net;
using WinPlay.Core.Dns;

namespace WinPlay.Core.Mdns;

/// <summary>mDNS send/receive abstraction — <see cref="MdnsClient"/> in production, fakes in tests.</summary>
public interface IMdnsTransport : IDisposable
{
    event Action<DnsMessage, IPEndPoint>? MessageReceived;

    /// <summary>The PC's network addresses changed (new Wi-Fi, cable, VPN). Raised once per burst of changes.</summary>
    event Action? NetworkChanged;

    void Start();

    /// <summary>Joins the multicast group again on the adapters that are up now, and forgets the others.</summary>
    void RejoinInterfaces();

    void Query(IReadOnlyList<(string Name, DnsType Type, bool UnicastResponse)> questions);
}
