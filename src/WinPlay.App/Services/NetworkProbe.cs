// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using WinPlay.Core.Diagnostics;
using WinPlay.Core.Mirror;

namespace WinPlay.App.Services;

/// <summary>
/// Reads the link this PC uses to reach a receiver, once at mirror connect time: the adapter
/// Windows routes to it (GetBestInterface), then its Wi-Fi transmit rate and signal quality
/// (WLAN API) or its Ethernet link speed. Never throws; anything unknown comes back as
/// <see cref="LinkKind.Unknown"/> (no network cap).
/// </summary>
public static class NetworkProbe
{
    private const string Cat = "bitrate";

    public static LinkInfo Probe(IPAddress receiver)
    {
        LinkInfo link = default;
        string adapter = "";
        try
        {
            link = ProbeCore(receiver, out adapter);
        }
        catch (Exception ex)
        {
            Log.Debug(Cat, $"link probe failed: {ex.Message}");
            link = default;
        }
        string text = link.Kind switch
        {
            LinkKind.WiFi => $"Wi-Fi, transmit rate {(link.RateMbps > 0 ? $"{link.RateMbps} Mbps" : "unknown")}"
                + (link.SignalPercent > 0 ? $", signal {link.SignalPercent}%" : ""),
            LinkKind.Ethernet => $"Ethernet, {(link.RateMbps > 0 ? $"{link.RateMbps} Mbps" : "speed unknown")}",
            _ => "unknown (no network cap)",
        };
        Log.Info(Cat, $"link to {receiver}: {text}{(adapter.Length > 0 ? $" via {adapter}" : "")}");
        return link;
    }

    private static LinkInfo ProbeCore(IPAddress receiver, out string adapter)
    {
        adapter = "";
        if (receiver.AddressFamily != AddressFamily.InterNetwork) return default;

        // IPAddr is the address in network byte order: the raw bytes read as a native uint.
        uint dest = BitConverter.ToUInt32(receiver.GetAddressBytes(), 0);
        if (GetBestInterface(dest, out uint ifIndex) != 0) return default;

        NetworkInterface? nic = null;
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                if (n.GetIPProperties().GetIPv4Properties()?.Index == ifIndex) { nic = n; break; }
            }
            catch (NetworkInformationException) { /* adapter without IPv4 */ }
        }
        if (nic is null) return default;
        adapter = nic.Name;

        // A virtual switch (Hyper-V vEthernet, VirtualBox, VMware) reports as Ethernet at a
        // made-up speed (often 10 Gbps) even when it is bridged over Wi-Fi: no network cap.
        if (IsVirtual(nic))
        {
            adapter += " (virtual adapter, link not measurable)";
            return default;
        }

        int speedMbps = SpeedMbps(nic);
        if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
        {
            if (Guid.TryParse(nic.Id, out var guid) && TryQueryWlan(guid, out int txMbps, out int signal))
                return new LinkInfo(LinkKind.WiFi, txMbps > 0 ? txMbps : speedMbps, signal);
            return new LinkInfo(LinkKind.WiFi, speedMbps, 0);
        }
        if (nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit)
            return new LinkInfo(LinkKind.Ethernet, speedMbps, 0);
        return default;
    }

    private static readonly string[] VirtualAdapterMarks =
        ["Hyper-V Virtual", "vEthernet", "VirtualBox", "VMware", "Virtual Ethernet", "TAP-Windows", "WireGuard"];

    private static bool IsVirtual(NetworkInterface nic)
    {
        foreach (string mark in VirtualAdapterMarks)
            if (nic.Description.Contains(mark, StringComparison.OrdinalIgnoreCase)
                || nic.Name.Contains(mark, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static int SpeedMbps(NetworkInterface nic)
    {
        try
        {
            long bps = nic.Speed;
            return bps > 0 ? (int)Math.Min(int.MaxValue, bps / 1_000_000) : 0;
        }
        catch (Exception) { return 0; }
    }

    // WLAN_CONNECTION_ATTRIBUTES (all members 4-byte aligned, same layout on x86 and x64):
    //   0   WLAN_INTERFACE_STATE isState
    //   4   WLAN_CONNECTION_MODE wlanConnectionMode
    //   8   WCHAR strProfileName[256]                       (512 bytes)
    //   520 WLAN_ASSOCIATION_ATTRIBUTES:
    //         +0  DOT11_SSID (ULONG length + UCHAR[32])     (36)
    //         +36 DOT11_BSS_TYPE
    //         +40 DOT11_MAC_ADDRESS (6) + 2 bytes padding
    //         +48 DOT11_PHY_TYPE
    //         +52 ULONG uDot11PhyIndex
    //         +56 WLAN_SIGNAL_QUALITY (ULONG, 0..100)
    //         +60 ULONG ulRxRate (kbps)
    //         +64 ULONG ulTxRate (kbps)                      (association block = 68 bytes)
    //   588 WLAN_SECURITY_ATTRIBUTES (16)                    total 604
    private const int AssocOffset = 520;
    private const int SignalOffset = AssocOffset + 56;
    private const int TxRateOffset = AssocOffset + 64;
    private const int MinConnectionAttributesSize = TxRateOffset + 4;
    private const int WlanIntfOpcodeCurrentConnection = 7;
    private const int WlanInterfaceStateConnected = 1;

    private static bool TryQueryWlan(Guid interfaceGuid, out int txMbps, out int signalPercent)
    {
        txMbps = 0;
        signalPercent = 0;
        IntPtr handle = IntPtr.Zero;
        IntPtr data = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out handle) != 0) return false;
            if (WlanQueryInterface(handle, ref interfaceGuid, WlanIntfOpcodeCurrentConnection, IntPtr.Zero,
                    out uint size, out data, out _) != 0 || data == IntPtr.Zero) return false;
            if (size < MinConnectionAttributesSize) return false;
            if (Marshal.ReadInt32(data, 0) != WlanInterfaceStateConnected) return false;

            uint signal = unchecked((uint)Marshal.ReadInt32(data, SignalOffset));
            uint txKbps = unchecked((uint)Marshal.ReadInt32(data, TxRateOffset));
            signalPercent = signal <= 100 ? (int)signal : 0;
            txMbps = (int)Math.Min(int.MaxValue, txKbps / 1000);
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false; // WLAN service components not installed (e.g. Server SKUs)
        }
        finally
        {
            if (data != IntPtr.Zero) WlanFreeMemory(data);
            if (handle != IntPtr.Zero) WlanCloseHandle(handle, IntPtr.Zero);
        }
    }

    [DllImport("iphlpapi.dll")]
    private static extern int GetBestInterface(uint dwDestAddr, out uint pdwBestIfIndex);

    [DllImport("wlanapi.dll")]
    private static extern int WlanOpenHandle(uint dwClientVersion, IntPtr pReserved, out uint pdwNegotiatedVersion, out IntPtr phClientHandle);

    [DllImport("wlanapi.dll")]
    private static extern int WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);

    [DllImport("wlanapi.dll")]
    private static extern int WlanQueryInterface(IntPtr hClientHandle, ref Guid pInterfaceGuid, int opCode, IntPtr pReserved,
        out uint pdwDataSize, out IntPtr ppData, out int pWlanOpcodeValueType);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr pMemory);
}
