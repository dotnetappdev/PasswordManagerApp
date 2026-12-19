using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using VaultGuard.Crypto.Services;
using VaultGuard.DAL;
using VaultGuard.Models;
using VaultGuard.Services;
using VaultGuard.Services.Interfaces;
using VaultGuard.Services.Security;
using VaultGuard.Services.Services;

namespace VaultGuard.BackEnd.Tests.Services;

/// <summary>File attachments on SQLite (foreign keys on, like the apps): encryption, ownership, limits, cleanup.</summary>
[TestFixture]
public class AttachmentServiceTests
{
    private sealed class FakeUser : ICurrentVaultUser
    {
        public string? Id; public byte[]? Key;
        public Task<string?> GetUserIdAsync() => Task.FromResult(Id);
        public Task<VaultCipher?> GetSessionCipherAsync() =>
            Task.FromResult(Key == null ? null : VaultCipher.ForKey(new PasswordCryptoService(new CryptographyService()), Key));
    }

    private string _dbFile = null!;
    private DbContextOptions<VaultGuardDbContext> _options = null!;
    private readonly byte[] _aliceKey = RandomNumberGenerator.GetBytes(32), _bobKey = RandomNumberGenerator.GetBytes(32);
    private int _aliceItem, _bobItem;

    [SetUp]
    public void SetUp()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"att-{Guid.NewGuid():N}.db");
        _options = new DbContextOptionsBuilder<VaultGuardDbContext>().UseSqlite($"Data Source={_dbFile};Pooling=False").Options;
        using var db = new VaultGuardDbContext(_options);
        db.Database.EnsureCreated();
        db.Users.AddRange(new ApplicationUser { Id = "alice", UserName = "alice", Email = "a@example.com" },
                          new ApplicationUser { Id = "bob", UserName = "bob", Email = "b@example.com" });
        var a = new PasswordItem { Title = "Passport", Type = ItemType.SecureNote, UserId = "alice" };
        var b = new PasswordItem { Title = "Bob's", Type = ItemType.SecureNote, UserId = "bob" };
        db.PasswordItems.AddRange(a, b);
        db.SaveChanges();
        (_aliceItem, _bobItem) = (a.Id, b.Id);
    }

    [TearDown]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_dbFile); } catch { /* temp file */ }
    }

    private (VaultGuardDbContext Db, AttachmentService Svc) As(string user, byte[]? key)
    {
        var db = new VaultGuardDbContext(_options);
        return (db, new AttachmentService(db, new FakeUser { Id = user, Key = key }));
    }

    [Test]
    public async Task A_file_round_trips_and_is_encrypted_at_rest()
    {
        var content = Encoding.UTF8.GetBytes("Passport number 123456789 — very secret");
        var (db, svc) = As("alice", _aliceKey);
        using (db)
        {
            var info = await svc.AddAsync(_aliceItem, @"C:\Users\me\Documents\passport scan.pdf", "application/pdf", content);
            Assert.That(info.FileName, Is.EqualTo("passport scan.pdf"));
            Assert.That(info.Size, Is.EqualTo(content.Length));

            var list = await svc.ListAsync(_aliceItem);
            Assert.That(list.Select(l => (l.FileName, l.ContentType)), Is.EqualTo(new[] { ("passport scan.pdf", "application/pdf") }));

            var (opened, bytes) = await svc.OpenAsync(info.Id);
            Assert.That(bytes, Is.EqualTo(content));
            Assert.That(opened.FileName, Is.EqualTo("passport scan.pdf"));
        }

        // What's in the database: no file name, no content.
        using var raw = new VaultGuardDbContext(_options);
        var row = await raw.ItemAttachments.SingleAsync();
        Assert.Multiple(() =>
        {
            Assert.That(Encoding.UTF8.GetString(row.Data), Does.Not.Contain("Passport number"));
            Assert.That(row.EncryptedName, Does.Not.Contain("passport"));
            Assert.That(row.WrappedKey, Is.Not.Empty);
            Assert.That(row.Data.Length, Is.EqualTo(content.Length + 28));
        });
    }

    [Test]
    public async Task Tampered_data_is_rejected()
    {
        var (db, svc) = As("alice", _aliceKey);
        using (db)
        {
            var info = await svc.AddAsync(_aliceItem, "a.txt", "text/plain", Encoding.UTF8.GetBytes("hello"));
            var data = (await db.ItemAttachments.AsNoTracking().SingleAsync()).Data;
            data[^1] ^= 0xFF; // flip a byte of the ciphertext, straight in the database
            await db.Database.ExecuteSqlRawAsync("UPDATE ItemAttachments SET Data = {0}", data);
            Assert.ThrowsAsync(Is.InstanceOf<CryptographicException>(), () => svc.OpenAsync(info.Id));
        }
    }

    [Test]
    public async Task Other_users_cannot_add_list_open_or_delete()
    {
        int id;
        var (db, svc) = As("alice", _aliceKey);
        using (db) id = (await svc.AddAsync(_aliceItem, "a.txt", null, new byte[] { 1, 2, 3 })).Id;

        var (bdb, bob) = As("bob", _bobKey);
        using (bdb)
        {
            Assert.ThrowsAsync<UnauthorizedAccessException>(() => bob.AddAsync(_aliceItem, "x.txt", null, new byte[] { 1 }));
            Assert.That(await bob.ListAsync(_aliceItem), Is.Empty);
            Assert.ThrowsAsync<InvalidOperationException>(() => bob.OpenAsync(id));
            await bob.DeleteAsync(id);
        }
        using var check = new VaultGuardDbContext(_options);
        Assert.That(await check.ItemAttachments.CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public void A_locked_vault_or_no_user_is_refused()
    {
        var (db, locked) = As("alice", null);
        using (db) Assert.ThrowsAsync<VaultKeyRequiredException>(() => locked.AddAsync(_aliceItem, "a.txt", null, new byte[] { 1 }));
        var (db2, nobody) = As(null!, _aliceKey);
        using (db2) Assert.ThrowsAsync<UnauthorizedAccessException>(() => nobody.ListAsync(_aliceItem));
    }

    [Test]
    public void Files_over_the_limit_are_refused()
    {
        var (db, svc) = As("alice", _aliceKey);
        using (db)
        {
            var ex = Assert.ThrowsAsync<InvalidOperationException>(() =>
                svc.AddAsync(_aliceItem, "big.bin", null, new byte[IAttachmentService.MaxFileBytes + 1]));
            Assert.That(ex!.Message, Does.Contain("25 MB"));
        }
    }

    [Test]
    public async Task Deleting_an_attachment_and_permanently_deleting_its_item_remove_the_files()
    {
        var (db, svc) = As("alice", _aliceKey);
        using (db)
        {
            var first = await svc.AddAsync(_aliceItem, "one.txt", null, new byte[] { 1 });
            await svc.AddAsync(_aliceItem, "two.txt", null, new byte[] { 2 });
            await svc.DeleteAsync(first.Id);
            Assert.That((await svc.ListAsync(_aliceItem)).Select(a => a.FileName), Is.EqualTo(new[] { "two.txt" }));

            // Moving the item to the trash keeps its files; deleting it for good removes them.
            var items = new PasswordItemService(db);
            await items.DeleteAsync(_aliceItem);
            Assert.That(await svc.ListAsync(_aliceItem), Has.Count.EqualTo(1));
            Assert.That(await items.PermanentlyDeleteAsync(_aliceItem), Is.True);
        }
        using var check = new VaultGuardDbContext(_options);
        Assert.That(await check.ItemAttachments.CountAsync(), Is.EqualTo(0));
    }

    [Test]
    public void The_table_is_added_to_a_database_created_before_attachments_existed()
    {
        using var db = new VaultGuardDbContext(_options);
        db.Database.ExecuteSqlRaw("DROP TABLE ItemAttachments");
        Assert.That(ModelTableCreator.TableExistsAsync(db, "ItemAttachments").Result, Is.False);
        Assert.That(ModelTableCreator.EnsureTableAsync(db, "ItemAttachments").Result, Is.True);
        Assert.That(ModelTableCreator.EnsureTableAsync(db, "ItemAttachments").Result, Is.False); // already there
        Assert.That(db.ItemAttachments.Count(), Is.EqualTo(0));
    }

    [TestCase(@"C:\a\b\report.pdf", "report.pdf")]
    [TestCase("../../etc/passwd", "passwd")]
    [TestCase("we<ir>d:na|me?.txt", "we_ir_d_na_me_.txt")]
    [TestCase("   ", "file")]
    [TestCase("..", "file")]
    public void File_names_are_cleaned(string input, string expected) =>
        Assert.That(AttachmentService.CleanName(input), Is.EqualTo(expected));
}
