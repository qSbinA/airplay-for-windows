// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net;
using WinPlay.Core.Diagnostics;
using WinPlay.Core.Dns;
using WinPlay.Core.Mdns;

namespace WinPlay.Core.Discovery;

/// <summary>
/// Browses `_airplay._tcp.local` and `_raop._tcp.local`, correlates PTR/SRV/TXT/A/AAAA
/// records into <see cref="AirPlayDevice"/>s, and raises <see cref="DevicesChanged"/>
/// snapshots. RAOP instances ("MAC@Name") and AirPlay instances are merged by device ID.
/// </summary>
public sealed class AirPlayBrowser : IDisposable
{
    public const string AirPlayService = "_airplay._tcp.local";
    public const string RaopService = "_raop._tcp.local";

    private sealed class ServiceEntry
    {
        public required string InstanceName;   // full, e.g. "Living Room._airplay._tcp.local"
        public required string ServiceType;
        public string? Host;
        public int Port;
        public IReadOnlyDictionary<string, string>? Txt;
        public long LastSeen;   // Environment.TickCount64
        public int SeenInSearch; // the _search it last answered in
        public DateTime LastProbeUtc;
        public int ProbeCount;
    }

    private readonly bool _ownsMdns;
    private readonly object _lock = new();
    private readonly Dictionary<string, ServiceEntry> _services = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<IPAddress>> _hostAddresses = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _cts = new();
    private IMdnsTransport? _mdns;
    private Task? _queryLoop;

    /// <summary>Fired with a full snapshot whenever the merged device list changes.</summary>
    public event Action<IReadOnlyList<AirPlayDevice>>? DevicesChanged;

    public AirPlayBrowser(IMdnsTransport? transport = null) : this(transport, TimeSpan.FromSeconds(1)) { }

    /// <param name="second">Length of one "second" of the schedule; tests shorten it.</param>
    internal AirPlayBrowser(IMdnsTransport? transport, TimeSpan second)
    {
        _second = second;
        _ownsMdns = transport is null;
        _mdns = transport;
        if (_mdns is not null) Attach(_mdns);
    }

    public void Start()
    {
        if (_mdns is null)
        {
            try
            {
                _mdns = new MdnsClient();
            }
            catch (Exception ex)
            {
                Log.Error(Cat, $"mDNS could not start: {ex.Message}", ex);
                throw;
            }
            Attach(_mdns);
        }
        _mdns.Start();
        if (_queryLoop is null) Log.Info(Cat, $"browsing {AirPlayService} and {RaopService}");
        _queryLoop ??= Task.Run(QueryLoopAsync);
    }

    private void Attach(IMdnsTransport mdns)
    {
        mdns.MessageReceived += OnMessage;
        mdns.NetworkChanged += OnNetworkChanged;
    }

    /// <summary>
    /// How long devices have to answer a new search (start, Refresh, network change).
    /// Whatever stays silent is removed at the end of it.
    /// </summary>
    public static readonly TimeSpan SearchWindow = TimeSpan.FromSeconds(4);

    /// <summary>Starts a new search (the Refresh button): adapters are read again and silent devices removed.</summary>
    public void Refresh()
    {
        Log.Info(Cat, "refresh: searching again");
        RequestSearch(SearchReason.Refresh);
    }

    private void OnNetworkChanged()
    {
        Log.Info(Cat, "network changed: searching again");
        RequestSearch(SearchReason.Network);
    }

    [Flags]
    private enum SearchReason { None = 0, Refresh = 1, Network = 2 }

    private readonly TimeSpan _second;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private int _requested; // SearchReason flags, taken by the query loop

    // Number of the running search, under _lock. A device is silent when it did not answer this one.
    // Counted, not timed: the clock moves in steps of about 15 ms, so a device heard just before a
    // search started could carry the same time as the search and look as if it had answered it.
    private int _search;

    private void RequestSearch(SearchReason reason)
    {
        Interlocked.Or(ref _requested, (int)reason);
        try { _wake.Release(); }
        catch (SemaphoreFullException) { } // the loop is already being woken
    }

    private const string Cat = "discovery";

    // Last published devices by id, compared to log appeared / changed / removed.
    private readonly Dictionary<string, string> _published = [];
    private readonly object _publishLock = new();

    private void Publish()
    {
        // The receive loop and the query loop both publish: keep the snapshots in order.
        lock (_publishLock)
        {
            var devices = Snapshot();
            LogDiff(devices);
            DevicesChanged?.Invoke(devices);
        }
    }

    private void LogDiff(IReadOnlyList<AirPlayDevice> devices)
    {
        lock (_published)
        {
            bool log = Log.IsEnabled(LogLevel.Debug);
            var seen = new HashSet<string>();
            foreach (var d in devices)
            {
                seen.Add(d.DeviceId);
                string summary = $"\"{d.Name}\" model={d.Model ?? "?"} ip={string.Join(",", d.Addresses)} " +
                                 $"airplay={d.AirPlayPort?.ToString() ?? "-"} raop={d.RaopPort?.ToString() ?? "-"} features=0x{d.RawFeatures:X}";
                if (!_published.TryGetValue(d.DeviceId, out string? old))
                {
                    if (log) Log.Debug(Cat, $"device appeared: {d.DeviceId} {summary}");
                }
                else if (old != summary)
                {
                    if (log) Log.Debug(Cat, $"device changed: {d.DeviceId} {summary}");
                }
                _published[d.DeviceId] = summary;
            }
            foreach (string id in _published.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                if (log) Log.Debug(Cat, $"device removed: {id} {_published[id]}");
                _published.Remove(id);
            }
        }
    }

    public IReadOnlyList<AirPlayDevice> Snapshot()
    {
        lock (_lock)
            return BuildDevicesLocked();
    }

    // Seconds between browse queries after a search starts: standard mDNS continuous-browse backoff.
    private static readonly int[] Backoff = [1, 1, 2, 4, 8, 16];

    // A device that missed every query for this long is gone (the usual SRV/A record lifetime).
    private const int ExpirySeconds = 120;

    private async Task QueryLoopAsync()
    {
        long Units(double seconds) => (long)(_second.TotalMilliseconds * seconds);
        long started = Environment.TickCount64;
        bool searching = true; // inside the search window, waiting for answers
        bool searchAgain = false; // Refresh was pressed during the window
        int step = 0;
        while (!_cts.IsCancellationRequested)
        {
            long now = Environment.TickCount64;
            long windowEnd = started + Units(SearchWindow.TotalSeconds);
            if (searching && now >= windowEnd)
            {
                RemoveWhere(e => e.SeenInSearch != _search);
                searching = searchAgain;
                searchAgain = false;
                if (searching)
                {
                    started = now;
                    windowEnd = started + Units(SearchWindow.TotalSeconds);
                    step = 0;
                    lock (_lock) _search++;
                }
            }
            else if (!searching)
            {
                long cutoff = now - Units(ExpirySeconds);
                RemoveWhere(e => e.LastSeen < cutoff);
            }

            try
            {
                _mdns!.Query(
                [
                    (AirPlayService, DnsType.Ptr, false),
                    (RaopService, DnsType.Ptr, false),
                ]);
                ProbeIncompleteEntries();
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            long wait = Units(Backoff[Math.Min(step, Backoff.Length - 1)]);
            step++;
            if (searching) wait = Math.Clamp(windowEnd - now, 1, wait);
            try { await _wake.WaitAsync(TimeSpan.FromMilliseconds(wait), _cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }

            var reason = (SearchReason)Interlocked.Exchange(ref _requested, 0);
            // A wait that took far too long means the PC slept, maybe somewhere else: check every
            // device again rather than expiring them all at once.
            if (Environment.TickCount64 - now > wait + Units(30)) reason |= SearchReason.Network;
            if (reason == SearchReason.None) continue;

            _mdns!.RejoinInterfaces();
            // Refresh during a search: query now, let that search finish, then run one more. Repeated
            // clicks therefore cannot keep postponing the removal of silent devices.
            if (searching && reason == SearchReason.Refresh) { searchAgain = true; continue; }
            searchAgain = false;
            started = Environment.TickCount64;
            searching = true;
            step = 0;
            lock (_lock)
            {
                _search++;
                foreach (var e in _services.Values) e.ProbeCount = 0;
            }
        }
    }

    /// <summary>Removes devices whose services are all <paramref name="isSilent"/>. One live service keeps its device whole.</summary>
    private void RemoveWhere(Func<ServiceEntry, bool> isSilent)
    {
        lock (_lock)
        {
            var silent = _services.Values.Where(isSilent).ToList();
            if (silent.Count == 0) return;
            var alive = _services.Values.Where(e => !isSilent(e)).Select(DeviceIdOf).OfType<string>().ToHashSet();
            silent.RemoveAll(e => DeviceIdOf(e) is { } id && alive.Contains(id));
            if (silent.Count == 0) return;
            foreach (var e in silent) _services.Remove(e.InstanceName);
            // Their addresses belong to the old network too.
            foreach (var e in silent)
                if (e.Host is { } host && !_services.Values.Any(s => string.Equals(s.Host, host, StringComparison.OrdinalIgnoreCase)))
                    _hostAddresses.Remove(host);
        }
        Publish();
    }

    /// <summary>
    /// Some responders answer a PTR query without SRV/TXT/A additionals; chase the
    /// missing records with direct instance queries (bounded per instance).
    /// </summary>
    private void ProbeIncompleteEntries()
    {
        List<(string, DnsType, bool)> questions = [];
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            foreach (var e in _services.Values)
            {
                bool incomplete = e.Host is null || e.Txt is null
                    || (e.Host is not null && !_hostAddresses.ContainsKey(e.Host));
                if (!incomplete || e.ProbeCount >= 5 || (now - e.LastProbeUtc) < TimeSpan.FromSeconds(1))
                    continue;
                e.LastProbeUtc = now;
                e.ProbeCount++;
                questions.Add((e.InstanceName, DnsType.Srv, false));
                questions.Add((e.InstanceName, DnsType.Txt, false));
                if (e.Host is not null)
                    questions.Add((e.Host, DnsType.A, false));
            }
        }
        if (questions.Count > 0)
            _mdns!.Query(questions);
    }

    private void OnMessage(DnsMessage msg, IPEndPoint from)
    {
        if (!msg.IsResponse) return;

        bool changed = false;
        lock (_lock)
        {
            foreach (var rr in msg.AllRecords)
            {
                switch (rr.Type)
                {
                    case DnsType.Ptr when rr.Data is PtrData ptr
                            && ServiceTypeOf(rr.Name) is { } svcFromPtr:
                        changed |= UpsertInstanceLocked(ptr.Target, svcFromPtr, rr.Ttl);
                        break;

                    case DnsType.Srv when rr.Data is SrvData srv
                            && ServiceTypeOf(rr.Name) is { } svcOfSrv:
                    {
                        var e = GetOrAddLocked(rr.Name, svcOfSrv);
                        if (rr.Ttl == 0) { changed |= _services.Remove(rr.Name); break; }
                        if (e.Host != srv.Target || e.Port != srv.Port) changed = true;
                        e.Host = srv.Target;
                        e.Port = srv.Port;
                        SeenLocked(e);
                        break;
                    }

                    case DnsType.Txt when rr.Data is TxtData txt
                            && ServiceTypeOf(rr.Name) is { } svcOfTxt:
                    {
                        var e = GetOrAddLocked(rr.Name, svcOfTxt);
                        if (rr.Ttl == 0) { changed |= _services.Remove(rr.Name); break; }
                        if (e.Txt is null || !TxtEquals(e.Txt, txt.Pairs)) changed = true;
                        e.Txt = txt.Pairs;
                        SeenLocked(e);
                        break;
                    }

                    case DnsType.A or DnsType.Aaaa when rr.Data is IPAddress ip:
                    {
                        if (!_hostAddresses.TryGetValue(rr.Name, out var list))
                            _hostAddresses[rr.Name] = list = [];
                        if (rr.CacheFlush)
                        {
                            // Cache-flush: replace addresses of the same family.
                            int removed = list.RemoveAll(a => a.AddressFamily == ip.AddressFamily && !a.Equals(ip));
                            changed |= removed > 0;
                        }
                        if (!list.Contains(ip)) { list.Add(ip); changed = true; }
                        break;
                    }
                }
            }
        }

        if (changed)
            Publish();
    }

    private static string? ServiceTypeOf(string name)
    {
        if (name.EndsWith(AirPlayService, StringComparison.OrdinalIgnoreCase)) return AirPlayService;
        if (name.EndsWith(RaopService, StringComparison.OrdinalIgnoreCase)) return RaopService;
        return null;
    }

    private bool UpsertInstanceLocked(string instanceName, string serviceType, uint ttl)
    {
        if (ttl == 0)
            return _services.Remove(instanceName);
        if (_services.ContainsKey(instanceName))
        {
            SeenLocked(_services[instanceName]);
            return false;
        }
        _services[instanceName] = new ServiceEntry
        {
            InstanceName = instanceName,
            ServiceType = serviceType,
            LastSeen = Environment.TickCount64,
            SeenInSearch = _search,
        };
        return true;
    }

    private void SeenLocked(ServiceEntry e)
    {
        e.LastSeen = Environment.TickCount64;
        e.SeenInSearch = _search;
    }

    private ServiceEntry GetOrAddLocked(string instanceName, string serviceType)
    {
        if (!_services.TryGetValue(instanceName, out var e))
            _services[instanceName] = e = new ServiceEntry
            {
                InstanceName = instanceName,
                ServiceType = serviceType,
                LastSeen = Environment.TickCount64,
                SeenInSearch = _search,
            };
        return e;
    }

    private static bool TxtEquals(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out string? v) && v == kv.Value);

    private List<AirPlayDevice> BuildDevicesLocked()
    {
        // Group service entries by normalized device ID.
        var byId = new Dictionary<string, (ServiceEntry? airplay, ServiceEntry? raop)>();

        foreach (var e in _services.Values)
        {
            string? id = DeviceIdOf(e);
            if (id is null) continue;
            byId.TryGetValue(id, out var pair);
            if (e.ServiceType == AirPlayService) pair.airplay = e;
            else pair.raop = e;
            byId[id] = pair;
        }

        List<AirPlayDevice> devices = [];
        foreach (var (id, (ap, raop)) in byId)
        {
            var apTxt = ap?.Txt ?? new Dictionary<string, string>();
            var raopTxt = raop?.Txt ?? new Dictionary<string, string>();
            string name = ap is not null
                ? StripSuffix(ap.InstanceName, AirPlayService)
                : StripRaopPrefix(StripSuffix(raop!.InstanceName, RaopService));

            string? host = ap?.Host ?? raop?.Host;
            List<IPAddress> addresses = host is not null && _hostAddresses.TryGetValue(host, out var addrs)
                ? [.. addrs] : [];

            devices.Add(new AirPlayDevice
            {
                DeviceId = id,
                Name = name,
                Model = Get(apTxt, "model") ?? Get(raopTxt, "am"),
                RawFeatures = AirPlayFeaturesExtensions.ParseFeatures(Get(apTxt, "features") ?? Get(raopTxt, "ft")),
                StatusFlags = AirPlayFeaturesExtensions.ParseFeatures(Get(apTxt, "flags") ?? Get(raopTxt, "sf")),
                Hostname = host,
                Addresses = addresses,
                AirPlayPort = ap is { Host: not null } ? ap.Port : null,
                RaopPort = raop is { Host: not null } ? raop.Port : null,
                GroupId = Get(apTxt, "gid"),
                GroupPublicName = Get(apTxt, "gpn"),
                IsGroupLeader = IsTruthy(Get(apTxt, "igl")),
                GroupContainsLeader = IsTruthy(Get(apTxt, "gcgl")),
                ParentGroupId = Get(apTxt, "pgid"),
                ParentGroupContainsLeader = IsTruthy(Get(apTxt, "pgcgl")),
                TightSyncId = Get(apTxt, "tsid"),
                PublicKey = Get(apTxt, "pk"),
                PairingIdentity = Get(apTxt, "pi"),
                SourceVersion = Get(apTxt, "srcvers") ?? Get(raopTxt, "vs"),
                AirPlayTxt = apTxt,
                RaopTxt = raopTxt,
            });
        }

        devices.Sort(static (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return devices;
    }

    private static string? DeviceIdOf(ServiceEntry e)
    {
        if (e.ServiceType == AirPlayService)
        {
            string? raw = e.Txt is not null && e.Txt.TryGetValue("deviceid", out string? v) ? v : null;
            return raw is null ? null : AirPlayDevice.NormalizeDeviceId(raw);
        }
        // RAOP instance name: "AABBCCDDEEFF@Living Room._raop._tcp.local"
        string instance = StripSuffix(e.InstanceName, RaopService);
        int at = instance.IndexOf('@');
        return at > 0 ? AirPlayDevice.NormalizeDeviceId(instance[..at]) : null;
    }

    private static string StripSuffix(string instanceName, string serviceType)
    {
        string s = instanceName;
        if (s.EndsWith(serviceType, StringComparison.OrdinalIgnoreCase))
            s = s[..^serviceType.Length].TrimEnd('.');
        return s;
    }

    private static string StripRaopPrefix(string instance)
    {
        int at = instance.IndexOf('@');
        return at >= 0 ? instance[(at + 1)..] : instance;
    }

    private static string? Get(IReadOnlyDictionary<string, string> txt, string key) =>
        txt.TryGetValue(key, out string? v) && v.Length > 0 ? v : null;

    private static bool IsTruthy(string? v) => v is "1" or "true" or "yes";

    public void Dispose()
    {
        _cts.Cancel();
        if (_mdns is not null)
        {
            _mdns.MessageReceived -= OnMessage;
            _mdns.NetworkChanged -= OnNetworkChanged;
            if (_ownsMdns) _mdns.Dispose();
        }
        _cts.Dispose();
    }
}
