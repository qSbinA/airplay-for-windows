// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using WinPlay.Core.Diagnostics;
using WinPlay.Core.Dns;

namespace WinPlay.Core.Mdns;

/// <summary>
/// Bundled mDNS transport (IPv4): binds 0.0.0.0:5353 with address reuse (coexists with the
/// Windows mDNS responder), joins 224.0.0.251 on every eligible interface, sends QM
/// (multicast-response) queries, and raises an event per parsed message.
///
/// QM rather than QU questions are used deliberately: with several sockets sharing port
/// 5353 on Windows, unicast responses may be delivered to another process's socket,
/// whereas multicast responses reach every group member.
/// </summary>
public sealed class MdnsClient : IMdnsTransport
{
    public static readonly IPAddress MdnsGroup = IPAddress.Parse("224.0.0.251");
    public const int MdnsPort = 5353;

    private readonly Socket _socket;
    private readonly List<int> _interfaceIndexes = [];
    private readonly CancellationTokenSource _cts = new();
    private Task? _receiveLoop;
    private volatile bool _disposed;

    public event Action<DnsMessage, IPEndPoint>? MessageReceived;
    public event Action<Exception>? ReceiveError;
    public event Action? NetworkChanged;

    public MdnsClient()
    {
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _socket.ExclusiveAddressUse = false;
        _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
        _socket.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));

        // No network yet (started with Windows, before the Wi-Fi) is fine: the change event joins later.
        RejoinInterfaces();
        _settle = new Timer(_ => { if (!_disposed) NetworkChanged?.Invoke(); });
        NetworkChange.NetworkAddressChanged += OnAddressChanged;
    }

    // Windows raises several events while one network change settles (link, DHCP, IPv6): report the last one.
    private void OnAddressChanged(object? sender, EventArgs e)
    {
        try { _settle.Change(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Joins the group on every adapter that is up now. Adapters come, go and get new index
    /// numbers while the app runs (a driver update, a new Wi-Fi), so this runs on every search.
    /// Kept adapters leave and join again, which announces the membership to the new network.
    /// </summary>
    public void RejoinInterfaces()
    {
        lock (_sendLock)
        {
            if (_disposed) return;
            List<(IPAddress Address, int Index)> eligible;
            try { eligible = EnumerateEligibleInterfaces().ToList(); }
            catch (NetworkInformationException ex)
            {
                // Windows can fail to list the adapters while one is changing: keep what we have.
                Log.Warn(Cat, $"could not read the network adapters: {ex.Message}");
                return;
            }
            string before = string.Join(", ", _interfaceIndexes);
            foreach (int index in _interfaceIndexes)
            {
                try
                {
                    _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.DropMembership,
                        new MulticastOption(MdnsGroup, index));
                }
                catch (SocketException) { } // the adapter is gone, and the membership with it
            }
            _interfaceIndexes.Clear();
            foreach (var (_, index) in eligible)
            {
                try
                {
                    _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                        new MulticastOption(MdnsGroup, index));
                    _interfaceIndexes.Add(index);
                }
                catch (SocketException ex)
                {
                    // Interface refused the join (e.g. transient/virtual adapter) — skip it.
                    Log.Debug(Cat, $"interface {index} refused the multicast join: {ex.SocketErrorCode}");
                }
            }
            _failingInterfaces.RemoveWhere(i => !_interfaceIndexes.Contains(i));

            string after = string.Join(", ", _interfaceIndexes);
            if (_joinedOnce && before == after) return;
            _joinedOnce = true;
            if (after.Length == 0) Log.Info(Cat, "mDNS: no network right now, waiting for one");
            else Log.Info(Cat, $"mDNS listening on {MdnsPort}, joined {MdnsGroup} on {_interfaceIndexes.Count} interface(s): {after}");
        }
    }

    private const string Cat = "discovery";
    private readonly HashSet<int> _failingInterfaces = [];
    private readonly object _sendLock = new(); // guards the interface lists and the socket's outgoing interface
    private readonly Timer _settle;
    private bool _joinedOnce;

    public void Start()
    {
        _receiveLoop ??= Task.Run(ReceiveLoopAsync);
    }

    /// <summary>Sends one query datagram out of every joined interface.</summary>
    public void Query(IReadOnlyList<(string Name, DnsType Type, bool UnicastResponse)> questions)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        byte[] packet = DnsQueryWriter.BuildQuery(questions);
        var dest = new IPEndPoint(MdnsGroup, MdnsPort);
        lock (_sendLock)
        foreach (int index in _interfaceIndexes)
        {
            try
            {
                // IP_MULTICAST_IF takes the interface index in network byte order when < 2^24.
                _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface,
                    IPAddress.HostToNetworkOrder(index));
                _socket.SendTo(packet, dest);
                if (_failingInterfaces.Remove(index)) Log.Info(Cat, $"mDNS send on interface {index} works again");
            }
            catch (SocketException ex)
            {
                // Interface went away mid-session; keep trying the others. Warn once per outage.
                if (_failingInterfaces.Add(index)) Log.Warn(Cat, $"mDNS send on interface {index} failed: {ex.SocketErrorCode} ({ex.Message})");
            }
        }
    }

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[9000];
        EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
        while (!_cts.IsCancellationRequested)
        {
            SocketReceiveFromResult result;
            try
            {
                result = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, remote, _cts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException ex)
            {
                // ConnectionReset after an ICMP port-unreachable is routine on Windows UDP.
                if (ex.SocketErrorCode == SocketError.ConnectionReset) Log.Debug(Cat, "mDNS receive: connection reset (ignored)");
                else Log.Warn(Cat, $"mDNS receive failed: {ex.SocketErrorCode} ({ex.Message})");
                ReceiveError?.Invoke(ex);
                if (ex.SocketErrorCode != SocketError.ConnectionReset)
                {
                    // Avoid a hot loop when the socket is permanently broken.
                    try { await Task.Delay(250, _cts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                }
                continue;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            try
            {
                var msg = DnsMessage.Parse(buffer.AsSpan(0, result.ReceivedBytes));
                MessageReceived?.Invoke(msg, (IPEndPoint)result.RemoteEndPoint);
            }
            catch (FormatException)
            {
                // Malformed or non-DNS datagram on 5353 — ignore.
            }
        }
    }

    private static IEnumerable<(IPAddress Address, int Index)> EnumerateEligibleInterfaces()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            if (!nic.SupportsMulticast) continue;

            IPInterfaceProperties props;
            try { props = nic.GetIPProperties(); }
            catch (NetworkInformationException) { continue; }

            int index;
            try { index = props.GetIPv4Properties()?.Index ?? -1; }
            catch (NetworkInformationException) { continue; }
            if (index < 0) continue;

            foreach (var ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    yield return (ua.Address, index);
                    break;
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        NetworkChange.NetworkAddressChanged -= OnAddressChanged;
        _settle.Dispose();
        _cts.Cancel();
        lock (_sendLock) _socket.Dispose();
        _cts.Dispose();
    }
}
