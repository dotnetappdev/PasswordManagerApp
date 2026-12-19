using NUnit.Framework;
using VaultGuard.Models;
using VaultGuard.Services.Interfaces;
using VaultGuard.Services.Services;

namespace VaultGuard.BackEnd.Tests.Services;

[TestFixture]
public class VaultHealthFixesTests
{
    private static PasswordItem Login(int id, string password, string site, string user = "me", int ageDays = 0) => new()
    {
        Id = id, Title = $"Item {id}", Type = ItemType.Login, LastModified = DateTime.UtcNow.AddDays(-ageDays),
        LoginItem = new LoginItem { Username = user, WebsiteUrl = site, Password = password }
    };

    private static VaultHealthReport Report(params PasswordItem[] items) =>
        new SecurityAuditService(new PasswordStrengthService()).Analyze(items);

    [Test]
    public void Fixes_AreOrdered_BreachedFirst_OnePerItem()
    {
        var items = new[]
        {
            Login(1, "password", "https://a.com"),
            Login(2, "Xq7!vR2#pLm9$Tz4", "http://b.com"),
            Login(3, "Kd8@wQ1^nBv6&Hs3", "https://c.com", ageDays: 5),
            Login(4, "Kd8@wQ1^nBv6&Hs3", "https://c.com"),
        };
        var breached = new[] { new SecurityAuditEntry { ItemId = 2, Title = "Item 2" } };
        var fixes = VaultHealthFixes.Next(Report(items), breached, max: 10);

        Assert.That(fixes[0].Kind, Is.EqualTo(HealthFixKind.Breached));
        Assert.That(fixes[0].ItemId, Is.EqualTo(2));
        Assert.That(fixes[1].Kind, Is.EqualTo(HealthFixKind.Weak));
        Assert.That(fixes.Any(f => f.Kind == HealthFixKind.Unsecured && f.ItemId == 2), Is.True, "one-click fixes always offered");
        Assert.That(fixes.Count(f => f.ItemId == 1), Is.EqualTo(1), "one change-password fix per item");
        var dup = fixes.Single(f => f.Kind == HealthFixKind.Duplicate);
        Assert.That(dup.ItemId, Is.EqualTo(4), "newest kept");
        Assert.That(dup.Others, Is.EqualTo(new[] { 3 }));
        Assert.That(dup.OneClick, Is.True);
        Assert.That(VaultHealthFixes.Next(Report(items), breached, max: 2), Has.Count.EqualTo(2));
    }

    [Test]
    public void UpgradeToHttps_ChangesOnlyHttpAddresses()
    {
        var item = Login(1, "x", "http://intranet.example/login");
        Assert.That(VaultHealthFixes.UpgradeToHttps(item), Is.True);
        Assert.That(item.LoginItem!.WebsiteUrl, Is.EqualTo("https://intranet.example/login"));
        Assert.That(VaultHealthFixes.UpgradeToHttps(item), Is.False);

        var note = new PasswordItem { Id = 2, Type = ItemType.SecureNote, Website = "HTTP://x.org" };
        Assert.That(VaultHealthFixes.UpgradeToHttps(note), Is.True);
        Assert.That(note.Website, Is.EqualTo("https://x.org"));
        Assert.That(note.LoginItem, Is.Null, "no login data created on a note");
    }
}
