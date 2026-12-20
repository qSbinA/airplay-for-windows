// SPDX-License-Identifier: GPL-3.0-or-later
using System.Security.Cryptography;
using WinPlay.Core.Hap;
using Xunit;

namespace WinPlay.Core.Tests;

public sealed class CredentialStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "winplay-credtests-" + Guid.NewGuid().ToString("N"));
    private string StorePath => Path.Combine(_dir, "credentials.dat");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static HapPairingCredentials Creds() => new()
    {
        ReceiverPublicKey = RandomNumberGenerator.GetBytes(32),
        ReceiverId = RandomNumberGenerator.GetBytes(17),
        OurPrivateKey = RandomNumberGenerator.GetBytes(32),
        OurId = RandomNumberGenerator.GetBytes(36),
    };

    [Fact]
    public void Save_Load_ListDeviceIds_Remove_Clear()
    {
        var store = new CredentialStore(StorePath);
        Assert.Empty(store.ListDeviceIds());

        var a = Creds();
        store.Save("aa:bb:cc:dd:ee:ff", a);
        store.Save("11-22-33-44-55-66", Creds());

        // Ids come back normalized (no separators, upper case) and survive a new instance.
        var reopened = new CredentialStore(StorePath);
        Assert.Equal(new[] { "112233445566", "AABBCCDDEEFF" }, reopened.ListDeviceIds().OrderBy(x => x, StringComparer.Ordinal));
        var loaded = reopened.Load("AABBCCDDEEFF");
        Assert.NotNull(loaded);
        Assert.Equal(a.OurPrivateKey, loaded!.OurPrivateKey);
        Assert.Equal(a.ReceiverId, loaded.ReceiverId);

        reopened.Remove("AA:BB:CC:DD:EE:FF");
        Assert.Equal(new[] { "112233445566" }, reopened.ListDeviceIds());
        Assert.Null(reopened.Load("aabbccddeeff"));

        reopened.Clear();
        Assert.Empty(reopened.ListDeviceIds());
        Assert.False(File.Exists(StorePath));
        Assert.Null(reopened.Load("112233445566"));
        reopened.Clear(); // nothing to clear: no throw
    }

    [Fact]
    public void StoreIsNotPlaintext()
    {
        var store = new CredentialStore(StorePath);
        var c = Creds();
        store.Save("AABBCCDDEEFF", c);
        string raw = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(StorePath));
        Assert.DoesNotContain(Convert.ToHexString(c.OurPrivateKey), raw);
        Assert.DoesNotContain("AABBCCDDEEFF", raw);
    }

    [Fact]
    public void CorruptStore_ReadsAsEmpty()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(StorePath, [1, 2, 3, 4]);
        var store = new CredentialStore(StorePath);
        Assert.Empty(store.ListDeviceIds());
        Assert.Null(store.Load("AABBCCDDEEFF"));
    }
}
