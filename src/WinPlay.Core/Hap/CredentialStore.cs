// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using WinPlay.Core.Diagnostics;

namespace WinPlay.Core.Hap;

/// <summary>
/// Persists pairing credentials per receiver device id, DPAPI-protected for the current
/// user (%APPDATA%\WinPlay\credentials.dat). The long-term Ed25519 private key must
/// never touch disk in the clear — it authenticates us to every paired Apple TV.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class CredentialStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _path;
    private readonly object _lock = new();

    public CredentialStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "WinPlay", "credentials.dat");
    }

    private sealed record Entry(string ReceiverPublicKey, string ReceiverId, string OurPrivateKey, string OurId);

    public HapPairingCredentials? Load(string deviceId)
    {
        lock (_lock)
        {
            var entries = ReadAll();
            if (!entries.TryGetValue(Normalize(deviceId), out var e)) return null;
            return new HapPairingCredentials
            {
                ReceiverPublicKey = Convert.FromHexString(e.ReceiverPublicKey),
                ReceiverId = Convert.FromHexString(e.ReceiverId),
                OurPrivateKey = Convert.FromHexString(e.OurPrivateKey),
                OurId = Convert.FromHexString(e.OurId),
            };
        }
    }

    public void Save(string deviceId, HapPairingCredentials credentials)
    {
        lock (_lock)
        {
            var entries = ReadAll();
            entries[Normalize(deviceId)] = new Entry(
                Convert.ToHexString(credentials.ReceiverPublicKey),
                Convert.ToHexString(credentials.ReceiverId),
                Convert.ToHexString(credentials.OurPrivateKey),
                Convert.ToHexString(credentials.OurId));
            WriteAll(entries);
        }
        Log.Info(Cat, $"saved pairing for device {Normalize(deviceId)}");
    }

    public void Remove(string deviceId)
    {
        bool removed;
        lock (_lock)
        {
            var entries = ReadAll();
            removed = entries.Remove(Normalize(deviceId));
            if (removed)
                WriteAll(entries);
        }
        if (removed) Log.Info(Cat, $"forgot pairing for device {Normalize(deviceId)}");
    }

    /// <summary>Device ids (normalized: upper-case hex, no separators) that have stored pairing credentials.</summary>
    public IReadOnlyList<string> ListDeviceIds() { lock (_lock) return ReadAll().Keys.ToList(); }

    /// <summary>Forgets every paired device.</summary>
    public void Clear()
    {
        lock (_lock) { if (File.Exists(_path)) File.Delete(_path); }
        Log.Info(Cat, "forgot all paired devices");
    }

    private const string Cat = "pairing";

    private static string Normalize(string deviceId) =>
        deviceId.Replace(":", "").Replace("-", "").ToUpperInvariant();

    private Dictionary<string, Entry> ReadAll()
    {
        if (!File.Exists(_path)) return [];
        try
        {
            byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(_path), null,
                DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<Dictionary<string, Entry>>(plain, JsonOptions) ?? [];
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException)
        {
            // Unreadable store (different user profile, corruption): treat as empty
            // rather than blocking every connection; a re-pair rewrites it.
            Log.Warn(Cat, $"pairing store unreadable ({ex.GetType().Name}); treating it as empty");
            return [];
        }
    }

    private void WriteAll(Dictionary<string, Entry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(entries, JsonOptions);
        File.WriteAllBytes(_path, ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser));
    }
}
