// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net;
using WinPlay.Core.Discovery;
using WinPlay.Core.Dns;
using WinPlay.Core.Mdns;
using Xunit;

namespace WinPlay.Core.Tests;

public class AirPlayBrowserTests
{
    private sealed class FakeTransport : IMdnsTransport
    {
        public event Action<DnsMessage, IPEndPoint>? MessageReceived;
        public List<IReadOnlyList<(string Name, DnsType Type, bool UnicastResponse)>> Queries { get; } = [];

        public event Action? NetworkChanged;
        public int Rejoins;
        /// <summary>Devices on the "network": sent back for every browse query.</summary>
        public volatile DnsMessage[] Answers = [];

        public void Start() { }
        /// <summary>Heard once more while the adapters are being switched, just before the new search starts.</summary>
        public DnsMessage? LastWords;
        public void RejoinInterfaces()
        {
            Interlocked.Increment(ref Rejoins);
            if (Interlocked.Exchange(ref LastWords, null) is { } late) Raise(late);
        }
        public void ChangeNetwork() => NetworkChanged?.Invoke();
        public void Query(IReadOnlyList<(string Name, DnsType Type, bool UnicastResponse)> questions)
        {
            lock (Queries) Queries.Add(questions);
            foreach (var answer in Answers) Raise(answer);
        }
        public void Raise(DnsMessage msg) => MessageReceived?.Invoke(msg, new IPEndPoint(IPAddress.Loopback, 5353));
        public void Dispose() { }
    }

    private static DnsMessage Response(params DnsResourceRecord[] records)
    {
        var msg = new DnsMessage { Flags = 0x8400 };
        msg.Answers.AddRange(records);
        return msg;
    }

    private static DnsResourceRecord Ptr(string service, string instance) => new()
    {
        Name = service, Type = DnsType.Ptr, Class = 1, Ttl = 4500, Data = new PtrData(instance),
    };

    private static DnsResourceRecord Srv(string instance, string host, ushort port) => new()
    {
        Name = instance, Type = DnsType.Srv, Class = 0x8001, Ttl = 120, Data = new SrvData(0, 0, port, host),
    };

    private static DnsResourceRecord Txt(string instance, params (string K, string V)[] pairs) => new()
    {
        Name = instance, Type = DnsType.Txt, Class = 0x8001, Ttl = 4500,
        Data = new TxtData(pairs.ToDictionary(p => p.K, p => p.V)),
    };

    private static DnsResourceRecord A(string host, string ip) => new()
    {
        Name = host, Type = DnsType.A, Class = 0x8001, Ttl = 120, Data = IPAddress.Parse(ip),
    };

    private static readonly TimeSpan FastSecond = TimeSpan.FromMilliseconds(40);

    private static DnsMessage Device(string name, string id, string ip) => Response(
        Ptr("_airplay._tcp.local", $"{name}._airplay._tcp.local"),
        Srv($"{name}._airplay._tcp.local", $"{name}.local", 7000),
        Txt($"{name}._airplay._tcp.local", ("deviceid", id), ("model", "AppleTV14,1")),
        A($"{name}.local", ip));

    private static async Task<bool> Eventually(Func<bool> condition)
    {
        for (int i = 0; i < 250; i++)
        {
            if (condition()) return true;
            await Task.Delay(20);
        }
        return condition();
    }

    private static string Names(AirPlayBrowser browser) => string.Join(",", browser.Snapshot().Select(d => d.Name));

    [Fact]
    public async Task Network_Change_Drops_Silent_Devices_And_Finds_New_Ones()
    {
        var transport = new FakeTransport { Answers = [Device("Home", "11:22:33:44:55:66", "192.0.2.10")] };
        using var browser = new AirPlayBrowser(transport, FastSecond);
        string published = "";
        browser.DevicesChanged += d => published = string.Join(",", d.Select(x => x.Name));
        browser.Start();
        Assert.True(await Eventually(() => Names(browser) == "Home"));

        transport.Answers = [Device("Cafe", "AA:BB:CC:DD:EE:FF", "198.51.100.7")];
        transport.ChangeNetwork();

        Assert.True(await Eventually(() => Names(browser) == "Cafe"), Names(browser));
        Assert.True(await Eventually(() => published == "Cafe"), published);
        Assert.Equal(1, transport.Rejoins);
    }

    [Fact]
    public async Task Refresh_Reads_The_Adapters_Again_And_Drops_Silent_Devices()
    {
        var transport = new FakeTransport { Answers = [Device("Home", "11:22:33:44:55:66", "192.0.2.10")] };
        using var browser = new AirPlayBrowser(transport, FastSecond);
        browser.Start();
        Assert.True(await Eventually(() => Names(browser) == "Home"));
        await Task.Delay(FastSecond * 5); // past the first search window

        transport.Answers = [];
        browser.Refresh();

        Assert.True(await Eventually(() => Names(browser) == ""), Names(browser));
        Assert.True(transport.Rejoins >= 1);
    }

    [Fact]
    public async Task Refresh_During_A_Search_Still_Drops_A_Device_That_Just_Went_Silent()
    {
        var transport = new FakeTransport { Answers = [Device("Home", "11:22:33:44:55:66", "192.0.2.10")] };
        using var browser = new AirPlayBrowser(transport, TimeSpan.FromMilliseconds(200));
        browser.Start();
        Assert.True(await Eventually(() => Names(browser) == "Home"));

        transport.Answers = []; // it answered this search, then went away
        browser.Refresh();

        // Two windows are 1.6 s; the 120 s expiry would take 24 s here.
        Assert.True(await Eventually(() => Names(browser) == ""), Names(browser));
    }

    [Fact]
    public async Task Device_That_Still_Answers_Survives_A_New_Search_Whole()
    {
        var transport = new FakeTransport { Answers = [Device("Home", "11:22:33:44:55:66", "192.0.2.10")] };
        using var browser = new AirPlayBrowser(transport, FastSecond);
        browser.Start();
        // Its RAOP half was heard once and is not repeated.
        transport.Raise(Response(
            Ptr("_raop._tcp.local", "112233445566@Home._raop._tcp.local"),
            Srv("112233445566@Home._raop._tcp.local", "Home.local", 7001)));
        Assert.True(await Eventually(() => browser.Snapshot() is [{ RaopPort: 7001, AirPlayPort: 7000 }]));
        bool everEmpty = false;
        browser.DevicesChanged += d => everEmpty |= d.Count == 0;

        transport.ChangeNetwork();
        await Task.Delay(FastSecond * 10);

        var device = Assert.Single(browser.Snapshot());
        Assert.Equal(7001, device.RaopPort);
        Assert.Equal(IPAddress.Parse("192.0.2.10"), Assert.Single(device.Addresses));
        Assert.False(everEmpty);
    }

    [Fact]
    public async Task Device_That_Stops_Answering_Expires_Without_A_Goodbye()
    {
        var transport = new FakeTransport { Answers = [Device("Home", "11:22:33:44:55:66", "192.0.2.10")] };
        using var browser = new AirPlayBrowser(transport, TimeSpan.FromMilliseconds(10));
        browser.Start();
        Assert.True(await Eventually(() => Names(browser) == "Home"));
        await Task.Delay(100);

        transport.Answers = [];

        Assert.True(await Eventually(() => Names(browser) == ""), Names(browser));
    }

    [Fact]
    public async Task Device_That_Answers_While_The_Network_Changes_Is_Still_Dropped()
    {
        // The normal expiry (120 "seconds") is 12 s here, well past the 5 s this test waits, so only
        // the search that follows the network change can remove the device.
        var home = Device("Home", "11:22:33:44:55:66", "192.0.2.10");
        var transport = new FakeTransport { Answers = [home] };
        using var browser = new AirPlayBrowser(transport, TimeSpan.FromMilliseconds(100));
        browser.Start();
        Assert.True(await Eventually(() => Names(browser) == "Home"));

        transport.Answers = [Device("Cafe", "AA:BB:CC:DD:EE:FF", "198.51.100.7")];
        transport.LastWords = home;
        transport.ChangeNetwork();

        Assert.True(await Eventually(() => Names(browser) == "Cafe"), Names(browser));
    }

    [Fact]
    public void Mdns_Client_Rejoins_The_Real_Adapters_Without_Throwing()
    {
        using var client = new MdnsClient();
        client.RejoinInterfaces();
        client.Query([("_airplay._tcp.local", DnsType.Ptr, false)]);
    }

    [Fact]
    public void Merges_AirPlay_And_Raop_Advertisements_Into_One_Device()
    {
        var transport = new FakeTransport();
        using var browser = new AirPlayBrowser(transport);

        transport.Raise(Response(
            Ptr("_airplay._tcp.local", "Living Room._airplay._tcp.local"),
            Srv("Living Room._airplay._tcp.local", "Living-Room.local", 7000),
            Txt("Living Room._airplay._tcp.local",
                ("deviceid", "AA:BB:CC:DD:EE:FF"),
                ("model", "AudioAccessory5,1"),
                ("features", "0x00000A00,0x00080200"),
                ("gid", "11111111-2222-3333-4444-555555555555"),
                ("gpn", "Living Room"),
                ("igl", "1"),
                ("tsid", "99999999-8888-7777-6666-555555555555")),
            A("Living-Room.local", "192.0.2.50")));

        transport.Raise(Response(
            Ptr("_raop._tcp.local", "AABBCCDDEEFF@Living Room._raop._tcp.local"),
            Srv("AABBCCDDEEFF@Living Room._raop._tcp.local", "Living-Room.local", 7000),
            Txt("AABBCCDDEEFF@Living Room._raop._tcp.local", ("cn", "0,1,2"), ("et", "0,3,5"), ("tp", "UDP"))));

        var device = Assert.Single(browser.Snapshot());
        Assert.Equal("AABBCCDDEEFF", device.DeviceId);
        Assert.Equal("Living Room", device.Name);
        Assert.Equal(AirPlayDeviceSubtype.HomePod, device.Subtype);
        Assert.Equal(7000, device.AirPlayPort);
        Assert.Equal(7000, device.RaopPort);
        Assert.Equal(IPAddress.Parse("192.0.2.50"), Assert.Single(device.Addresses));
        Assert.True(device.IsGroupLeader);
        Assert.Equal("11111111-2222-3333-4444-555555555555", device.GroupId);
        Assert.Equal("99999999-8888-7777-6666-555555555555", device.TightSyncId);
        Assert.Equal("0,1,2", device.RaopTxt["cn"]);
        Assert.True(device.SupportsAudio);
        Assert.False(device.IsMirroringCandidate);
    }

    [Fact]
    public void Goodbye_Ttl_Zero_Removes_Instance()
    {
        var transport = new FakeTransport();
        using var browser = new AirPlayBrowser(transport);

        transport.Raise(Response(
            Ptr("_airplay._tcp.local", "Den._airplay._tcp.local"),
            Srv("Den._airplay._tcp.local", "Den.local", 7000),
            Txt("Den._airplay._tcp.local", ("deviceid", "11:22:33:44:55:66"), ("model", "AppleTV14,1"))));
        Assert.Single(browser.Snapshot());

        var goodbye = Srv("Den._airplay._tcp.local", "Den.local", 7000);
        transport.Raise(Response(new DnsResourceRecord
        {
            Name = goodbye.Name, Type = DnsType.Srv, Class = 0x8001, Ttl = 0, Data = goodbye.Data,
        }));
        Assert.Empty(browser.Snapshot());
    }

    [Fact]
    public void Raop_Only_Device_Still_Appears()
    {
        var transport = new FakeTransport();
        using var browser = new AirPlayBrowser(transport);

        transport.Raise(Response(
            Ptr("_raop._tcp.local", "112233445566@Old Speaker._raop._tcp.local"),
            Srv("112233445566@Old Speaker._raop._tcp.local", "old-speaker.local", 5000),
            Txt("112233445566@Old Speaker._raop._tcp.local", ("cn", "0,1"), ("am", "ShairportSync"))));

        var device = Assert.Single(browser.Snapshot());
        Assert.Equal("112233445566", device.DeviceId);
        Assert.Equal("Old Speaker", device.Name);
        Assert.Equal("ShairportSync", device.Model);
        Assert.Equal(5000, device.RaopPort);
        Assert.Null(device.AirPlayPort);
        Assert.True(device.SupportsAudio);
    }
}
