using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using VaultGuard.Crypto.Services;
using VaultGuard.DAL;
using VaultGuard.Models;
using VaultGuard.Services;
using VaultGuard.Services.Security;
using VaultGuard.Services.Services;

namespace VaultGuard.BackEnd.Tests.Services;

/// <summary>Item history on SQLite: versions are kept on real edits only, encrypted, capped, owner-only, and restorable.</summary>
[TestFixture]
public class ItemHistoryTests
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
    private int _itemId;

    [SetUp]
    public async Task SetUp()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"hist-{Guid.NewGuid():N}.db");
        _options = new DbContextOptionsBuilder<VaultGuardDbContext>().UseSqlite($"Data Source={_dbFile};Pooling=False").Options;
        using (var db = new VaultGuardDbContext(_options))
        {
            db.Database.EnsureCreated();
            db.Users.AddRange(new ApplicationUser { Id = "alice", UserName = "alice", Email = "a@example.com" },
                              new ApplicationUser { Id = "bob", UserName = "bob", Email = "b@example.com" });
            db.SaveChanges();
        }
        using (var db = new VaultGuardDbContext(_options))
        {
            var item = new PasswordItem
            {
                Title = "Bank", Type = ItemType.Login, UserId = "alice",
                LoginItem = new LoginItem { UserId = "alice", Username = "alice", Website = "https://bank.example", WebsiteUrl = "https://bank.example",
                    Password = "First-Pw-111", Notes = "first notes" },
                CustomFields = { new CustomField { Name = "Memorable word", Value = "Paddington", Type = CustomFieldType.Password } }
            };
            await Items(db, "alice", _aliceKey).CreateAsync(item);
            _itemId = item.Id;
        }
    }

    [TearDown]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_dbFile); } catch { /* temp file */ }
    }

    private PasswordItemService Items(VaultGuardDbContext db, string user, byte[]? key) => new(db, new FakeUser { Id = user, Key = key });
    private ItemHistoryService History(VaultGuardDbContext db, string user, byte[]? key) => new(db, new FakeUser { Id = user, Key = key });

    /// <summary>Loads the item in a fresh context, optionally opens it, changes it, saves it.</summary>
    private async Task EditAsync(Action<PasswordItem> change, bool open = true)
    {
        using var db = new VaultGuardDbContext(_options);
        var items = Items(db, "alice", _aliceKey);
        var item = (await items.GetByIdAsync(_itemId))!;
        if (open) VaultCipher.ForKey(new PasswordCryptoService(new CryptographyService()), _aliceKey).Open(item);
        change(item);
        await items.UpdateAsync(item);
    }

    private async Task<PasswordItem> ReadAsync()
    {
        using var db = new VaultGuardDbContext(_options);
        var item = (await Items(db, "alice", _aliceKey).GetByIdAsync(_itemId))!;
        VaultCipher.ForKey(new PasswordCryptoService(new CryptographyService()), _aliceKey).Open(item);
        return item;
    }

    private async Task<IReadOnlyList<ItemVersionInfo>> ListAsync(string user = "alice", bool locked = false)
    {
        using var db = new VaultGuardDbContext(_options);
        return await History(db, user, locked ? null : user == "alice" ? _aliceKey : _bobKey).ListAsync(_itemId);
    }

    [Test]
    public async Task Edits_are_kept_newest_first_with_what_changed()
    {
        await EditAsync(i => { i.LoginItem!.Password = "Second-Pw-222"; });
        await EditAsync(i => { i.Title = "My Bank"; i.LoginItem!.Notes = "second notes"; });

        var list = await ListAsync();
        Assert.That(list, Has.Count.EqualTo(2));
        Assert.That(list[0].Title, Is.EqualTo("Bank"), "newest version: before the rename");
        Assert.That(list[0].Changes, Is.EquivalentTo(new[] { "Title", "Notes" }));
        Assert.That(list[1].Changes, Is.EquivalentTo(new[] { "Password" }));
    }

    [Test]
    public async Task Saves_that_change_nothing_add_no_version()
    {
        await EditAsync(i => i.IsFavorite = true);                 // favourite
        await EditAsync(i => i.IsFavorite = false, open: false);   // saved without opening: secrets empty
        await EditAsync(_ => { });                                 // plain re-save
        Assert.That((await ListAsync()).Select(v => string.Join(",", v.Changes)), Is.Empty);

        await EditAsync(i => i.Title = "Renamed", open: false);    // a real edit without opening the secrets
        var list = await ListAsync();
        Assert.That(list.Single().Changes, Is.EqualTo(new[] { "Title" }));
    }

    [Test]
    public async Task Restore_brings_back_every_value_and_can_be_undone()
    {
        await EditAsync(i =>
        {
            i.Title = "My Bank"; i.LoginItem!.Password = "Second-Pw-222"; i.LoginItem.Notes = "second notes";
            i.LoginItem.Username = "alice2"; i.CustomFields.Single(f => f.Name == "Memorable word").Value = "Marmalade";
            i.CustomFields.Add(new CustomField { Name = "Branch", Value = "Leeds" });
        });
        var original = (await ListAsync()).Single();

        using (var db = new VaultGuardDbContext(_options))
            Assert.That(await History(db, "alice", _aliceKey).RestoreAsync(_itemId, original.Id), Is.True);

        var item = await ReadAsync();
        Assert.Multiple(() =>
        {
            Assert.That(item.Title, Is.EqualTo("Bank"));
            Assert.That(item.LoginItem!.Password, Is.EqualTo("First-Pw-111"));
            Assert.That(item.LoginItem.Notes, Is.EqualTo("first notes"));
            Assert.That(item.LoginItem.Username, Is.EqualTo("alice"));
            Assert.That(item.CustomFields.Where(f => !ItemHistory.IsInternal(f)).Select(f => (f.Name, f.Value)),
                Is.EqualTo(new[] { ("Memorable word", "Paddington") }));
        });

        // The version the restore replaced is in the history, so the restore can be undone.
        var list = await ListAsync();
        Assert.That(list, Has.Count.EqualTo(2));
        Assert.That(list[0].Title, Is.EqualTo("My Bank"));
        using (var db = new VaultGuardDbContext(_options))
            await History(db, "alice", _aliceKey).RestoreAsync(_itemId, list[0].Id);
        Assert.That((await ReadAsync()).LoginItem!.Password, Is.EqualTo("Second-Pw-222"));
    }

    [Test]
    public async Task Versions_are_encrypted_capped_and_owner_only()
    {
        for (var n = 0; n < ItemHistory.MaxVersions + 5; n++)
            await EditAsync(i => i.LoginItem!.Password = $"Pw-number-{n:00}");
        Assert.That(await ListAsync(), Has.Count.EqualTo(ItemHistory.MaxVersions));

        SqliteConnection.ClearAllPools();
        var raw = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(_dbFile));
        foreach (var secret in new[] { "First-Pw-111", "Pw-number-03", "first notes", "Paddington" })
            Assert.That(raw, Does.Not.Contain(secret), secret);

        Assert.That(await ListAsync("bob"), Is.Empty, "someone else's item");
        Assert.That(await ListAsync(locked: true), Is.Empty, "vault locked");
        var id = (await ListAsync())[0].Id;
        using var db = new VaultGuardDbContext(_options);
        Assert.That(await History(db, "bob", _bobKey).RestoreAsync(_itemId, id), Is.False);
    }

    /// <summary>
    /// The web page edits a copy of the item while the original is still tracked by the same (circuit-scoped)
    /// context; saving the copy used to fail with "another instance with the same key value is already being tracked".
    /// </summary>
    [Test]
    public async Task SavingAnEditedCopyWhileTheOriginalIsTrackedWorks()
    {
        using (var db = new VaultGuardDbContext(_options))
        {
            var items = Items(db, "alice", _aliceKey);
            var shown = (await items.GetByIdAsync(_itemId))!; // details pane: tracked
            await History(db, "alice", _aliceKey).ListAsync(_itemId);

            using var other = new VaultGuardDbContext(_options); // the edit dialog's copy
            var copy = (await other.PasswordItems.AsNoTracking().Include(p => p.LoginItem).Include(p => p.CustomFields)
                .FirstAsync(p => p.Id == _itemId));
            VaultCipher.ForKey(new PasswordCryptoService(new CryptographyService()), _aliceKey).Open(copy);
            copy.Title = "Bank (edited copy)";
            copy.LoginItem!.Password = "Copy-Pw-333";
            await items.UpdateAsync(copy);
            Assert.That(shown, Is.Not.SameAs(copy));
        }

        var saved = await ReadAsync();
        Assert.That(saved.Title, Is.EqualTo("Bank (edited copy)"));
        Assert.That(saved.LoginItem!.Password, Is.EqualTo("Copy-Pw-333"));
        using var check = new VaultGuardDbContext(_options);
        Assert.That(await History(check, "alice", _aliceKey).ListAsync(_itemId), Has.Count.EqualTo(1));
    }

    /// <summary>The web edit dialog's copy reuses the original's LoginItem, whose back-link points at the tracked original.</summary>
    [Test]
    public async Task SavingACopyThatSharesTheOriginalsLoginWorks()
    {
        using (var db = new VaultGuardDbContext(_options))
        {
            var items = Items(db, "alice", _aliceKey);
            var shown = (await items.GetByIdAsync(_itemId))!;
            VaultCipher.ForKey(new PasswordCryptoService(new CryptographyService()), _aliceKey).Open(shown);
            var copy = new PasswordItem
            {
                Id = shown.Id, Title = "Bank (dialog)", Type = shown.Type, UserId = shown.UserId,
                CreatedAt = shown.CreatedAt, LoginItem = shown.LoginItem,
                CustomFields = shown.CustomFields.Select(f => new CustomField
                    { Id = f.Id, Name = f.Name, StoredValue = f.StoredValue, Type = f.Type, PasswordItemId = f.PasswordItemId }).ToList()
            };
            copy.LoginItem!.Password = "Dialog-Pw-444";
            await items.UpdateAsync(copy);
        }

        var saved = await ReadAsync();
        Assert.That(saved.Title, Is.EqualTo("Bank (dialog)"));
        Assert.That(saved.LoginItem!.Password, Is.EqualTo("Dialog-Pw-444"));
        Assert.That(saved.CustomFields.Single(f => f.Name == "Memorable word").Value, Is.EqualTo("Paddington"));
        var versions = await ListAsync();
        Assert.That(versions, Has.Count.EqualTo(1));
        Assert.That(versions[0].Title, Is.EqualTo("Bank"));
    }
}
