using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using NUnit.Framework;
using VaultGuard.DAL;
using VaultGuard.Models;
using VaultGuard.Services.Interfaces;
using VaultGuard.Services;
using VaultGuard.Services.Services;
using VaultGuard.Services.Utilities;

namespace VaultGuard.BackEnd.Tests.Services;

/// <summary>
/// The WPF item dialog's Category picker is a fixed list with Ids 1-6. Saving that Id as the item's CategoryId failed
/// with "SQLite Error 19: FOREIGN KEY constraint failed" in any database whose categories have other Ids. These save
/// a credit card item the way the dialog does, on SQLite with foreign keys on, before and after resolving the Id.
/// </summary>
[TestFixture]
public class CategoryResolverTests
{
    private const string UserId = "user-1";
    private string _dbFile = null!;
    private DbContextOptions<VaultGuardDbContext> _options = null!;
    private int _creditCardsId, _loginsId;

    [SetUp]
    public void SetUp()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"cat-{Guid.NewGuid():N}.db");
        _options = new DbContextOptionsBuilder<VaultGuardDbContext>().UseSqlite($"Data Source={_dbFile};Pooling=False").Options;
        using var db = new VaultGuardDbContext(_options);
        db.Database.EnsureCreated();
        db.Users.Add(new ApplicationUser { Id = UserId, UserName = "me", Email = "me@example.com" });
        // Categories whose Ids aren't 1-6, as in a database that has had categories added and removed.
        for (var i = 0; i < 20; i++) db.Categories.Add(new Category { Name = $"Old {i}" });
        db.SaveChanges();
        db.Categories.RemoveRange(db.Categories.ToList());
        db.SaveChanges();
        var cards = new Category { Name = "Credit Cards", UserId = UserId };
        var logins = new Category { Name = "Logins", UserId = UserId };
        db.Categories.AddRange(cards, logins);
        db.SaveChanges();
        (_creditCardsId, _loginsId) = (cards.Id, logins.Id);
        Assert.That(db.Categories.Any(c => c.Id == 2), Is.False);
    }

    [TearDown]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools();
        try { File.Delete(_dbFile); } catch { /* temp file */ }
    }

    private CategoryService Categories(VaultGuardDbContext db) => new(db, Mock.Of<IAuthService>());

    private async Task<int> CreateCardAsync()
    {
        using var db = new VaultGuardDbContext(_options);
        var item = new PasswordItem
        {
            Title = "Bupa", Type = ItemType.CreditCard, UserId = UserId, CategoryId = _creditCardsId,
            CreditCardItem = new CreditCardItem { UserId = UserId, CardholderName = "Me", ExpiryDate = "", ValidFrom = "", CardNumber = "", CVV = "" }
        };
        return (await new PasswordItemService(db).CreateAsync(item)).Id;
    }

    [Test]
    public async Task Saving_the_pickers_fixed_id_fails_with_the_foreign_key_error()
    {
        var id = await CreateCardAsync();
        using var db = new VaultGuardDbContext(_options);
        var svc = new PasswordItemService(db);
        var item = (await svc.GetByIdAsync(id))!;
        item.CategoryId = 2; // "Credit Cards" in the dialog's fixed list
        item.Category = null;
        var ex = Assert.ThrowsAsync<DbUpdateException>(() => svc.UpdateAsync(item));
        Assert.That(ex!.InnerException?.Message, Does.Contain("FOREIGN KEY constraint failed"));
    }

    [Test]
    public async Task Resolving_by_name_saves_with_the_real_category()
    {
        var id = await CreateCardAsync();
        using (var db = new VaultGuardDbContext(_options))
        {
            var svc = new PasswordItemService(db);
            var item = (await svc.GetByIdAsync(id))!;
            var resolved = await CategoryResolver.ResolveIdAsync(Categories(db), "Credit Cards", UserId, preferredId: 2);
            Assert.That(resolved, Is.EqualTo(_creditCardsId));
            item.CategoryId = resolved;
            item.CreditCardItem!.CardholderName = "Me Updated";
            await svc.UpdateAsync(item);
        }
        using var check = new VaultGuardDbContext(_options);
        var saved = check.PasswordItems.Include(p => p.CreditCardItem).Single(p => p.Id == id);
        Assert.That(saved.CategoryId, Is.EqualTo(_creditCardsId));
        Assert.That(saved.CreditCardItem!.CardholderName, Is.EqualTo("Me Updated"));
    }

    [Test]
    public async Task Changing_the_category_of_a_loaded_item_sticks()
    {
        var id = await CreateCardAsync();
        using (var db = new VaultGuardDbContext(_options))
        {
            var svc = new PasswordItemService(db);
            var item = (await svc.GetAllAsync()).Single(p => p.Id == id); // includes Category, like the list page
            Assert.That(item.Category, Is.Not.Null);
            var resolved = await CategoryResolver.ResolveIdAsync(Categories(db), "Logins", UserId);
            item.Category = null; // what the dialog now does when the category changes
            item.CategoryId = resolved;
            await svc.UpdateAsync(item);
        }
        using var check = new VaultGuardDbContext(_options);
        Assert.That(check.PasswordItems.Single(p => p.Id == id).CategoryId, Is.EqualTo(_loginsId));
    }

    [Test]
    public async Task A_missing_category_is_created_once()
    {
        using var db = new VaultGuardDbContext(_options);
        var first = await CategoryResolver.ResolveIdAsync(Categories(db), "WiFi Networks", UserId, "📶");
        var second = await CategoryResolver.ResolveIdAsync(Categories(db), "Wi-Fi network", UserId);
        Assert.That(second, Is.EqualTo(first));
        Assert.That(db.Categories.AsEnumerable().Count(c => CategoryResolver.Key(c.Name) == "wifinetwork"), Is.EqualTo(1));
    }
}
