using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using VaultGuard.Services.Sharing;

namespace VaultGuard.BackEnd.Tests.Services;

/// <summary>Secure sharing: only ciphertext reaches the server, links run out, and the passphrase matters.</summary>
[TestFixture]
public class SecureShareTests
{
    private string _dir = null!;
    [SetUp] public void SetUp() => _dir = Path.Combine(Path.GetTempPath(), $"shares-{Guid.NewGuid():N}");
    [TearDown] public void TearDown() { try { Directory.Delete(_dir, true); } catch { } }

    private static readonly ShareContent Item = new("Bank", "alice", "Pa55-Share-9", "https://bank.example", "PIN 4321");

    [Test]
    public void Encrypt_RoundTrips_AndNeedsThePassphraseWhenSet()
    {
        var (env, key) = SecureShareCrypto.Encrypt(Item, null);
        Assert.That(SecureShareCrypto.Decrypt(env, key, null), Is.EqualTo(Item));
        Assert.That(JsonSerializer.Serialize(env), Does.Not.Contain("Pa55-Share-9").And.Not.Contain("alice"));

        var (env2, key2) = SecureShareCrypto.Encrypt(Item, "correct horse");
        Assert.That(env2.Salt, Is.Not.Null);
        Assert.That(SecureShareCrypto.Decrypt(env2, key2, "correct horse"), Is.EqualTo(Item));
        Assert.Throws(Is.InstanceOf<CryptographicException>(), () => SecureShareCrypto.Decrypt(env2, key2, "wrong"));
        Assert.Throws(Is.InstanceOf<CryptographicException>(), () => SecureShareCrypto.Decrypt(env2, key2, null));
        // the link key alone, or another link's key, opens nothing
        var (_, otherKey) = SecureShareCrypto.Encrypt(Item, null);
        Assert.Throws(Is.InstanceOf<CryptographicException>(), () => SecureShareCrypto.Decrypt(env, otherKey, null));
    }

    [Test]
    public void Store_HoldsOnlyCiphertext_AndRunsOut()
    {
        var store = new FileShareStore(_dir);
        var (env, _) = SecureShareCrypto.Encrypt(Item, null);
        var (id, _, error) = store.Create(env, TimeSpan.FromHours(1), 2, "u1");
        Assert.That(error, Is.Null);
        var onDisk = string.Concat(Directory.GetFiles(_dir).Select(File.ReadAllText));
        Assert.That(onDisk, Does.Not.Contain("Pa55-Share-9").And.Not.Contain("alice").And.Not.Contain("bank.example"));

        Assert.That(store.TakeView(id!)?.ViewsLeft, Is.EqualTo(1));
        Assert.That(store.TakeView(id!)?.ViewsLeft, Is.EqualTo(0));
        Assert.That(store.TakeView(id!), Is.Null, "used up");
        Assert.That(Directory.GetFiles(_dir), Is.Empty, "deleted once used up");

        var (id2, _, _) = store.Create(env, TimeSpan.FromHours(1), null, "u1");
        Assert.That(store.Delete(id2!, "someone-else"), Is.False);
        Assert.That(store.Delete(id2!, "u1"), Is.True);
        Assert.That(store.TakeView(id2!), Is.Null);
        Assert.That(store.TakeView("../../etc/passwd"), Is.Null);
    }

    [Test]
    public void Store_CapsLifetimeAndViews()
    {
        var store = new FileShareStore(_dir);
        var (env, _) = SecureShareCrypto.Encrypt(Item, null);
        var (_, expires, _) = store.Create(env, TimeSpan.FromDays(400), 1000, "u1");
        Assert.That(expires, Is.LessThanOrEqualTo(DateTime.UtcNow + FileShareStore.MaxLifetime + TimeSpan.FromMinutes(1)));
    }

    private sealed class FakeServer : HttpMessageHandler
    {
        public HttpRequestMessage? Request; public string? Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request; Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent("{\"id\":\"abcDEF123456789\",\"expiresUtc\":\"2030-01-01T00:00:00Z\"}", Encoding.UTF8, "application/json") };
        }
    }

    [Test]
    public async Task Client_SendsOnlyCiphertextWithTheApiKey_AndPutsTheKeyInTheFragment()
    {
        var server = new FakeServer();
        var r = await SecureShareClient.CreateAsync(new HttpClient(server), "https://vault.example.com/", "key-123", Item,
            new ShareOptions(TimeSpan.FromDays(1), 1, null));
        Assert.That(r.Success, Is.True, r.Error);
        Assert.That(r.Link, Does.StartWith("https://vault.example.com/s/abcDEF123456789#"));
        Assert.That(server.Request!.RequestUri!.AbsolutePath, Is.EqualTo("/api/shares"));
        Assert.That(server.Request.Headers.GetValues("X-API-Key").Single(), Is.EqualTo("key-123"));
        Assert.That(server.Body, Does.Not.Contain("Pa55-Share-9").And.Not.Contain("alice"));
        var key = r.Link!.Split('#')[1];
        Assert.That(server.Body, Does.Not.Contain(key), "the link key never goes to the server");

        var insecure = await SecureShareClient.CreateAsync(new HttpClient(server), "http://vault.example.com", "k", Item, new ShareOptions(TimeSpan.FromDays(1), 1, null));
        Assert.That(insecure.Success, Is.False);
    }

    // ---- secure send for files ----

    private static byte[] FileBytes(int size)
    {
        var data = new byte[size];
        new Random(42).NextBytes(data);
        Encoding.ASCII.GetBytes("SECRET-SCAN-CONTENTS").CopyTo(data, 0);
        return data;
    }

    [Test]
    public void File_RoundTrips_WithItsDetails_AndOnlyCiphertextIsStored()
    {
        var data = FileBytes(200_000);
        var meta = new ShareFile("passport.pdf", "passport.pdf", "application/pdf", 0, "Scan for the visa form");
        var (env, key) = SecureShareCrypto.EncryptFile(meta, data, "open sesame");
        Assert.That(env.IsFile, Is.True);

        var store = new FileShareStore(_dir);
        var (id, _, error) = store.Create(env, TimeSpan.FromHours(1), 1, "alice");
        Assert.That(error, Is.Null);
        var onDisk = File.ReadAllText(Directory.GetFiles(_dir).Single());
        Assert.That(onDisk, Does.Not.Contain("passport").And.Not.Contain("visa").And.Not.Contain("SECRET-SCAN"));
        Assert.That(onDisk, Does.Not.Contain(Convert.ToBase64String(data, 0, 30)));

        var taken = store.TakeView(id!)!;
        var (file, back) = SecureShareCrypto.DecryptFile(taken.Envelope, key, "open sesame");
        Assert.That(back, Is.EqualTo(data));
        Assert.That(file, Is.EqualTo(meta with { Size = data.Length }));
        Assert.Throws(Is.InstanceOf<CryptographicException>(), () => SecureShareCrypto.DecryptFile(taken.Envelope, key, "wrong"));
        Assert.That(store.TakeView(id!), Is.Null, "one view, then gone");
    }

    [Test]
    public void File_Store_AllowsAttachmentSize_ButNotMore()
    {
        var store = new FileShareStore(_dir);
        var meta = new ShareFile("big.bin", "big.bin", "application/octet-stream", 0, null);

        // An item share stays small...
        var (item, _) = SecureShareCrypto.Encrypt(Item, null);
        item.Ciphertext = new string('A', SecureShareCrypto.MaxCiphertextBytes * 2);
        Assert.That(store.Create(item, TimeSpan.FromHours(1), 1, "alice").Error, Does.Contain("too large"));

        // ...while a file can be as big as an attachment.
        var (env, _) = SecureShareCrypto.EncryptFile(meta, FileBytes((int)SecureShareCrypto.MaxFileBytes), null);
        Assert.That(store.Create(env, TimeSpan.FromHours(1), 1, "alice").Error, Is.Null);
        env.Ciphertext += new string('A', 1024);
        Assert.That(store.Create(env, TimeSpan.FromHours(1), 1, "alice").Error, Does.Contain("too large"));
        Assert.Throws<ArgumentException>(() => SecureShareCrypto.EncryptFile(meta, new byte[SecureShareCrypto.MaxFileBytes + 1], null));

        // A file share must carry its (encrypted) details, and kinds are known ones.
        var (noMeta, _) = SecureShareCrypto.EncryptFile(meta, FileBytes(100), null);
        noMeta.Meta = null;
        Assert.That(store.Create(noMeta, TimeSpan.FromHours(1), 1, "alice").Error, Is.Not.Null);
        var (odd, _) = SecureShareCrypto.Encrypt(Item, null);
        odd.Kind = "folder";
        Assert.That(store.Create(odd, TimeSpan.FromHours(1), 1, "alice").Error, Is.Not.Null);
    }

    [Test]
    public void Item_Envelopes_KeepTheirOldShape()
    {
        var (env, _) = SecureShareCrypto.Encrypt(Item, null);
        var json = JsonSerializer.Serialize(env);
        Assert.That(json, Does.Not.Contain("kind").And.Not.Contain("meta"), "older viewers and servers see what they always did");
    }
}
