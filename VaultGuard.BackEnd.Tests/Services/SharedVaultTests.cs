using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using VaultGuard.Crypto.Extensions;
using VaultGuard.Crypto.Interfaces;
using VaultGuard.DAL;
using VaultGuard.Models;
using VaultGuard.Services;
using VaultGuard.Services.Emergency;
using VaultGuard.Services.Security;
using VaultGuard.Services.Services;
using VaultGuard.Services.Sharing;

namespace VaultGuard.BackEnd.Tests.Services;

/// <summary>Shared vaults on SQLite: members read only the shared vault, edits flow back to the owner, removal re-keys.</summary>
[TestFixture]
public class SharedVaultTests
{
    private sealed class FakeUser : ICurrentVaultUser
    {
        public string Id = ""; public byte[]? Key; public IPasswordCryptoService Crypto = null!;
        public Task<string?> GetUserIdAsync() => Task.FromResult<string?>(Id);
        public Task<VaultCipher?> GetSessionCipherAsync() => Task.FromResult(Key == null ? null : VaultCipher.ForKey(Crypto, Key));
    }

    private string _dir = null!;
    private DbContextOptions<VaultGuardDbContext> _options = null!;
    private IPasswordCryptoService _crypto = null!;
    private readonly Dictionary<string, byte[]> _keys = new();
    private int _familyVault, _familyItem, _privateItem;

    [SetUp]
    public async Task SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"sv-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
        _options = new DbContextOptionsBuilder<VaultGuardDbContext>().UseSqlite($"Data Source={Path.Combine(_dir, "v.db")};Pooling=False").Options;
        _crypto = new ServiceCollection().AddLogging().AddCryptographyServices().BuildServiceProvider().GetRequiredService<IPasswordCryptoService>();
        foreach (var u in new[] { "alice", "bob", "carol" }) _keys[u] = _crypto.DeriveMasterKey(u + "-pw", _crypto.GenerateUserSalt());

        using var db = Db();
        db.Database.EnsureCreated();
        foreach (var u in new[] { "alice", "bob", "carol" })
            db.Users.Add(new ApplicationUser { Id = u, UserName = u, Email = $"{u}@x.test" });
        var family = new Vault { Name = "Family", UserId = "alice" };
        var personal = new Vault { Name = "Personal", UserId = "alice", IsDefault = true };
        db.Vaults.AddRange(family, personal);
        await db.SaveChangesAsync();
        var familyCol = new Collection { Name = "Family", VaultId = family.Id, UserId = "alice", IsDefault = true };
        var personalCol = new Collection { Name = "Personal", VaultId = personal.Id, UserId = "alice", IsDefault = true };
        db.Collections.AddRange(familyCol, personalCol);
        await db.SaveChangesAsync();
        _familyVault = family.Id;

        var items = Items(db, "alice");
        var netflix = new PasswordItem { Title = "Netflix", Type = ItemType.Login, UserId = "alice", CollectionId = familyCol.Id,
            LoginItem = new LoginItem { UserId = "alice", Username = "family@x.test", Password = "Netflix-Pw-1", WebsiteUrl = "https://netflix.example" } };
        var bank = new PasswordItem { Title = "Bank", Type = ItemType.Login, UserId = "alice", CollectionId = personalCol.Id,
            LoginItem = new LoginItem { UserId = "alice", Username = "alice", Password = "Private-Bank-Pw" } };
        await items.CreateAsync(netflix);
        await items.CreateAsync(bank);
        _familyItem = netflix.Id;
        _privateItem = bank.Id;

        // Everyone has signed in once since sharing arrived (that's when key pairs are made).
        foreach (var u in new[] { "alice", "bob", "carol" }) Keys().OnUnlocked(u, _keys[u]);
    }

    [TearDown] public void TearDown() { SqliteConnection.ClearAllPools(); try { Directory.Delete(_dir, true); } catch { } }

    private VaultGuardDbContext Db() => new(_options);
    private EmergencyAccessService Keys() => new(Path.Combine(_dir, "keys"), _crypto);
    private FakeUser User(string id, bool locked = false) => new() { Id = id, Key = locked ? null : _keys[id], Crypto = _crypto };
    private PasswordItemService Items(VaultGuardDbContext db, string user) => new(db, User(user));
    private SharedVaultService Sharing(VaultGuardDbContext db, string user, bool locked = false) => new(db, Keys(), User(user, locked));

    private async Task<IReadOnlyList<SharedItem>> OpenAsBobAsync()
    {
        using var db = Db();
        var bob = Sharing(db, "bob");
        var share = (await bob.SharedWithMeAsync()).Single();
        var (items, error) = await bob.OpenAsync(share.ShareId);
        Assert.That(error, Is.Null);
        return items;
    }

    [Test]
    public async Task ReadOnly_member_sees_only_the_shared_vault_and_owner_changes()
    {
        using (var db = Db())
            Assert.That(await Sharing(db, "alice").ShareAsync(_familyVault, "bob@x.test", canEdit: false), Is.Null);

        var seen = await OpenAsBobAsync();
        Assert.That(seen.Select(i => i.Item.Title), Is.EqualTo(new[] { "Netflix" }), "not the owner's other vaults");
        Assert.That(seen[0].Item.LoginItem!.Password, Is.EqualTo("Netflix-Pw-1"));

        using (var db = Db())
        {
            Assert.That(db.SharedVaultItems.Single().Payload, Does.Not.Contain("Netflix"), "stored encrypted");
            var bob = Sharing(db, "bob");
            var share = (await bob.SharedWithMeAsync()).Single();
            Assert.That(share.CanEdit, Is.False);
            Assert.That(await bob.SaveAsync(share.ShareId, seen[0].RowId, seen[0].Item), Does.Contain("not change"));
        }

        // The owner changes the item, then moves her bank login into the shared vault.
        using (var db = Db())
        {
            var items = Items(db, "alice");
            var netflix = (await items.GetByIdAsync(_familyItem))!;
            VaultCipher.ForKey(_crypto, _keys["alice"]).Open(netflix);
            netflix.LoginItem!.Password = "Netflix-Pw-2";
            await items.UpdateAsync(netflix);
            var bank = (await items.GetByIdAsync(_privateItem))!;
            bank.CollectionId = netflix.CollectionId;
            await items.UpdateAsync(bank);
        }
        seen = await OpenAsBobAsync();
        Assert.That(seen.Select(i => i.Item.Title), Is.EqualTo(new[] { "Bank", "Netflix" }));
        Assert.That(seen.Single(i => i.Item.Title == "Netflix").Item.LoginItem!.Password, Is.EqualTo("Netflix-Pw-2"));

        using (var db = Db()) await Items(db, "alice").DeleteAsync(_privateItem);
        Assert.That((await OpenAsBobAsync()).Select(i => i.Item.Title), Is.EqualTo(new[] { "Netflix" }), "deleted items leave the share");

        using (var db = Db())
            Assert.That((await Sharing(db, "carol").SharedWithMeAsync()), Is.Empty, "not shared with Carol");
    }

    [Test]
    public async Task Full_access_member_changes_are_applied_to_the_owners_items()
    {
        using (var db = Db())
            Assert.That(await Sharing(db, "alice").ShareAsync(_familyVault, "bob@x.test", canEdit: true), Is.Null);

        var seen = await OpenAsBobAsync();
        using (var db = Db())
        {
            var bob = Sharing(db, "bob");
            var shareId = (await bob.SharedWithMeAsync()).Single().ShareId;
            var netflix = seen.Single().Item;
            netflix.LoginItem!.Password = "Changed-By-Bob";
            Assert.That(await bob.SaveAsync(shareId, seen.Single().RowId, netflix), Is.Null);
            var added = new PasswordItem { Title = "Disney", Type = ItemType.Login,
                LoginItem = new LoginItem { Username = "family@x.test", Password = "Disney-Pw" } };
            Assert.That(await bob.SaveAsync(shareId, 0, added), Is.Null);
        }
        seen = await OpenAsBobAsync();
        Assert.That(seen.Select(i => i.Item.Title), Is.EqualTo(new[] { "Disney", "Netflix" }));
        Assert.That(seen.All(i => i.Pending), "waiting for the owner");

        // The owner's app applies them the next time it lists her items.
        using (var db = Db())
        {
            var all = (await Items(db, "alice").GetAllAsync()).ToList();
            Assert.That(all.Select(i => i.Title), Is.EquivalentTo(new[] { "Netflix", "Bank", "Disney" }));
        }
        using (var db = Db())
        {
            var items = Items(db, "alice");
            var netflix = (await items.GetByIdAsync(_familyItem))!;
            VaultCipher.ForKey(_crypto, _keys["alice"]).Open(netflix);
            Assert.That(netflix.LoginItem!.Password, Is.EqualTo("Changed-By-Bob"));
            var history = await new ItemHistoryService(db, User("alice")).ListAsync(_familyItem);
            Assert.That(history.Single().Changes, Does.Contain("Password"), "the owner can undo it");
            var disney = (await items.GetAllAsync()).Single(i => i.Title == "Disney");
            Assert.That(disney.CollectionId, Is.EqualTo(netflix.CollectionId), "added to the shared vault");
        }
        seen = await OpenAsBobAsync();
        Assert.That(seen.Count, Is.EqualTo(2));
        Assert.That(seen.Any(i => i.Pending), Is.False);

        // Bob deletes Disney: it goes to the owner's Recently Deleted.
        using (var db = Db())
        {
            var bob = Sharing(db, "bob");
            var shareId = (await bob.SharedWithMeAsync()).Single().ShareId;
            Assert.That(await bob.DeleteAsync(shareId, seen.Single(i => i.Item.Title == "Disney").RowId), Is.Null);
        }
        Assert.That((await OpenAsBobAsync()).Select(i => i.Item.Title), Is.EqualTo(new[] { "Netflix" }));
        using (var db = Db())
        {
            await Items(db, "alice").GetAllAsync();
            Assert.That(db.PasswordItems.IgnoreQueryFilters().Single(p => p.Title == "Disney").IsDeleted, Is.True);
        }
    }

    [Test]
    public async Task Removing_a_member_changes_the_key()
    {
        int bobsRowId;
        using (var db = Db())
        {
            var alice = Sharing(db, "alice");
            await alice.ShareAsync(_familyVault, "bob@x.test", false);
            await alice.ShareAsync(_familyVault, "carol@x.test", true);
            var share = (await alice.MySharesAsync()).Single();
            Assert.That(share.Members.Select(m => m.Email), Is.EqualTo(new[] { "bob@x.test", "carol@x.test" }));
            Assert.That(share.Members.All(m => m.Ready));
            bobsRowId = share.Members.Single(m => m.Email == "bob@x.test").Id;
        }
        // Bob's copy of the key, as he could have kept it.
        byte[] oldKey;
        using (var db = Db())
        {
            var member = db.SharedVaultMembers.Single(m => m.UserId == "bob");
            oldKey = Keys().Unwrap("bob", VaultCipher.ForKey(_crypto, _keys["bob"]), member.WrappedKey!, member.KeyId)!;
            Assert.That(SharedVaultSync.Open(oldKey, db.SharedVaultItems.Single().Payload), Does.Contain("Netflix-Pw-1"));
        }

        using (var db = Db()) Assert.That(await Sharing(db, "alice").RemoveMemberAsync(bobsRowId), Is.Null);

        using (var db = Db())
        {
            Assert.That(await Sharing(db, "bob").SharedWithMeAsync(), Is.Empty);
            Assert.Throws<System.Security.Cryptography.AuthenticationTagMismatchException>(
                () => SharedVaultSync.Open(oldKey, db.SharedVaultItems.Single().Payload), "re-encrypted with a new key");
            var carol = Sharing(db, "carol");
            var (items, error) = await carol.OpenAsync((await carol.SharedWithMeAsync()).Single().ShareId);
            Assert.That(error, Is.Null);
            Assert.That(items.Single().Item.LoginItem!.Password, Is.EqualTo("Netflix-Pw-1"), "Carol still reads it");
        }

        using (var db = Db())
        {
            var alice = Sharing(db, "alice");
            var share = (await alice.MySharesAsync()).Single();
            await alice.RemoveMemberAsync(share.Members.Single().Id);
            Assert.That(await alice.MySharesAsync(), Is.Empty, "last member removed: no longer shared");
            Assert.That(db.SharedVaultItems.Count(), Is.Zero);
        }
    }

    [Test]
    public async Task Someone_who_has_not_signed_in_yet_gets_access_after_the_owner_next_syncs()
    {
        File.Delete(Directory.GetFiles(Path.Combine(_dir, "keys", "keys")).Single(f => File.ReadAllText(f).Contains("\"carol\"")));
        using (var db = Db())
        {
            Assert.That(await Sharing(db, "alice").ShareAsync(_familyVault, "carol@x.test", false), Is.Null);
            var carol = Sharing(db, "carol");
            var mine = (await carol.SharedWithMeAsync()).Single();
            Assert.That(mine.Ready, Is.False);
            Assert.That((await carol.OpenAsync(mine.ShareId)).Error, Does.Contain("alice@x.test"));
        }
        Keys().OnUnlocked("carol", _keys["carol"]); // Carol signs in
        using (var db = Db()) await Sharing(db, "alice").SyncAsync(); // then Alice does
        using (var db = Db())
        {
            var carol = Sharing(db, "carol");
            var (items, error) = await carol.OpenAsync((await carol.SharedWithMeAsync()).Single().ShareId);
            Assert.That(error, Is.Null);
            Assert.That(items.Single().Item.Title, Is.EqualTo("Netflix"));
        }
    }

    [Test]
    public async Task Only_the_owner_can_share_and_a_locked_vault_shares_nothing()
    {
        using var db = Db();
        Assert.That(await Sharing(db, "bob").ShareAsync(_familyVault, "carol@x.test", true), Is.EqualTo("Choose one of your vaults."));
        Assert.That(await Sharing(db, "alice", locked: true).ShareAsync(_familyVault, "bob@x.test", true), Does.Contain("Unlock"));
        Assert.That(await Sharing(db, "alice").ShareAsync(_familyVault, "alice@x.test", true), Does.Contain("other than yourself"));
        Assert.That(await Sharing(db, "alice").ShareAsync(_familyVault, "nobody@x.test", true), Does.Contain("no Vault Guard account"));
        Assert.That(db.SharedVaults.Count(), Is.Zero);
    }
}
