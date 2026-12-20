using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;
using VaultGuard.DAL;
using VaultGuard.Models;
using VaultGuard.Services;
using VaultGuard.Services.Services;
using VaultGuard.Services.Utilities;

namespace VaultGuard.BackEnd.Tests.Services;

/// <summary>
/// The WPF app shares one database context, so reloading after an edit returned the same object and the list row
/// never redrew. These check, on SQLite with one context the way the app runs, that forgetting the edited item makes
/// the reload return a fresh object for it (and only it), and that later edits to the fresh object still save,
/// including removing a tag or a custom field.
/// </summary>
[TestFixture]
public class TrackedItemsTests
{
    private const string UserId = "user-1";
    private string _dbFile = null!;
    private DbContextOptions<VaultGuardDbContext> _options = null!;
    private int _itemId, _otherId;

    [SetUp]
    public void SetUp()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"tracked-{Guid.NewGuid():N}.db");
        _options = new DbContextOptionsBuilder<VaultGuardDbContext>().UseSqlite($"Data Source={_dbFile};Pooling=False").Options;
        using var db = new VaultGuardDbContext(_options);
        db.Database.EnsureCreated();
        db.Users.Add(new ApplicationUser { Id = UserId, UserName = "me", Email = "me@example.com" });
        var work = new Tag { Name = "work", UserId = UserId, Color = "#111111" };
        var home = new Tag { Name = "home", UserId = UserId, Color = "#222222" };
        var item = new PasswordItem
        {
            Title = "Old title", Type = ItemType.Login, UserId = UserId,
            LoginItem = new LoginItem { UserId = UserId, Username = "old@example.com" },
            Tags = new List<Tag> { work, home },
            CustomFields = new List<CustomField> { new() { Name = "PIN hint", Value = "x", Type = CustomFieldType.Text } }
        };
        var other = new PasswordItem { Title = "Other", Type = ItemType.Login, UserId = UserId, Tags = new List<Tag> { work },
            LoginItem = new LoginItem { UserId = UserId, Username = "other@example.com" } };
        db.PasswordItems.AddRange(item, other);
        db.SaveChanges();
        (_itemId, _otherId) = (item.Id, other.Id);
    }

    [TearDown]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_dbFile); } catch { /* temp file */ }
    }

    [Test]
    public async Task Without_forgetting_the_reload_returns_the_same_object()
    {
        using var db = new VaultGuardDbContext(_options);
        var svc = new PasswordItemService(db);
        var before = (await svc.GetAllAsync()).Single(p => p.Id == _itemId);
        before.Title = "New title";
        await svc.UpdateAsync(before);
        var after = (await svc.GetAllAsync()).Single(p => p.Id == _itemId);
        Assert.That(after, Is.SameAs(before), "this is why the list row didn't redraw");
    }

    [Test]
    public async Task Forgetting_gives_a_fresh_object_for_that_item_only_and_edits_still_save()
    {
        using var db = new VaultGuardDbContext(_options);
        var svc = new PasswordItemService(db);
        var all = (await svc.GetAllAsync()).ToList();
        var before = all.Single(p => p.Id == _itemId);
        var otherBefore = all.Single(p => p.Id == _otherId);

        before.Title = "New title";
        before.LoginItem!.Username = "new@example.com";
        await svc.UpdateAsync(before);

        TrackedItems.Forget(db, _itemId);
        var reloaded = (await svc.GetAllAsync()).ToList();
        var fresh = reloaded.Single(p => p.Id == _itemId);
        Assert.Multiple(() =>
        {
            Assert.That(fresh, Is.Not.SameAs(before));
            Assert.That(reloaded.Single(p => p.Id == _otherId), Is.SameAs(otherBefore));
            Assert.That(fresh.Title, Is.EqualTo("New title"));
            Assert.That(fresh.LoginItem!.Username, Is.EqualTo("new@example.com"));
            Assert.That(fresh.Tags.Select(t => t.Name), Is.EquivalentTo(new[] { "work", "home" }));
            Assert.That(fresh.CustomFields, Has.Count.EqualTo(1));
        });

        // Later edits on the fresh object: remove a tag and the custom field, rename again.
        fresh.Tags.Remove(fresh.Tags.Single(t => t.Name == "home"));
        fresh.CustomFields.Remove(fresh.CustomFields.Single());
        fresh.Title = "Third title";
        await svc.UpdateAsync(fresh);

        using var check = new VaultGuardDbContext(_options);
        var saved = await check.PasswordItems.Include(p => p.Tags).Include(p => p.CustomFields).Include(p => p.LoginItem)
            .SingleAsync(p => p.Id == _itemId);
        Assert.Multiple(() =>
        {
            Assert.That(saved.Title, Is.EqualTo("Third title"));
            Assert.That(saved.LoginItem!.Username, Is.EqualTo("new@example.com"));
            Assert.That(saved.Tags.Select(t => t.Name), Is.EquivalentTo(new[] { "work" }));
            Assert.That(saved.CustomFields, Is.Empty);
            Assert.That(check.LoginItems.Count(l => l.PasswordItemId == _itemId), Is.EqualTo(1));
            Assert.That(check.PasswordItems.Include(p => p.Tags).Single(p => p.Id == _otherId).Tags, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task A_tag_added_without_a_colour_saves()
    {
        // The WPF item details "add tag" box creates tags with only a name; the Color column is NOT NULL.
        using var db = new VaultGuardDbContext(_options);
        var tag = await new TagService(db).CreateAsync(new Tag { Name = "new one", UserId = UserId });
        Assert.That(tag.Id, Is.GreaterThan(0));
        Assert.That(tag.Color, Is.EqualTo(TagService.DefaultColor));
    }

    [Test]
    public async Task Saving_a_partial_copy_the_old_dashboard_way_fails()
    {
        // The WPF Dashboard's inline edit saved a hand-made copy (same item Id, new login row without its Id)
        // while the app already had the item loaded in the same context.
        using var db = new VaultGuardDbContext(_options);
        var svc = new PasswordItemService(db);
        var loaded = (await svc.GetAllAsync()).Single(p => p.Id == _itemId);
        var copy = new PasswordItem { Id = loaded.Id, Title = "Edited", Type = loaded.Type, UserId = UserId,
            LoginItem = new LoginItem { UserId = UserId, Username = "edited@example.com" } };
        // A second login row for the item: refused (unique PasswordItemId), and nothing is written.
        Assert.CatchAsync<Exception>(() => svc.UpdateAsync(copy));
        using var check = new VaultGuardDbContext(_options);
        Assert.That(check.PasswordItems.Single(p => p.Id == _itemId).Title, Is.Not.EqualTo("Edited"));
        Assert.That(check.LoginItems.Count(l => l.PasswordItemId == _itemId), Is.EqualTo(1));
    }
}
