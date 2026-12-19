using NUnit.Framework;
using VaultGuard.Models;
using VaultGuard.Services.BrowserLink;
using VaultGuard.Services.Services;
using VaultGuard.Services.Utilities;

namespace VaultGuard.BackEnd.Tests.Services;

/// <summary>Watchtower "duplicate logins" and the linked-websites rule in SiteMatcher.</summary>
[TestFixture]
public class DuplicatesAndLinkedSitesTests
{
    private static PasswordItem Login(int id, string website, string username, DateTime? modified = null, ItemType type = ItemType.Login) => new()
    {
        Id = id, Title = $"Item {id}", Type = type, LastModified = modified ?? DateTime.UtcNow,
        LoginItem = new LoginItem { Username = username, WebsiteUrl = website, Password = "pw-" + id }
    };

    [Test]
    public void Same_site_and_username_saved_twice_is_a_duplicate_newest_first()
    {
        var items = new[]
        {
            Login(1, "https://www.example.com/login", "Me@Example.com", DateTime.UtcNow.AddDays(-30)),
            Login(2, "example.com", " me@example.com ", DateTime.UtcNow),
            Login(3, "https://example.com", "someone-else"),        // different username
            Login(4, "https://other.com", "me@example.com"),         // different site
            Login(5, "https://shop.example.com", "me@example.com"),  // different host
        };
        var groups = SecurityAuditService.FindDuplicateLogins(items);
        Assert.That(groups, Has.Count.EqualTo(1));
        Assert.That(groups[0].Items.Select(e => e.ItemId), Is.EqualTo(new[] { 2, 1 }));
        Assert.That(groups[0].Items[0].Detail, Does.Contain("newest"));
    }

    [Test]
    public void Logins_without_site_or_username_deleted_items_and_non_logins_are_ignored()
    {
        var deleted = Login(2, "https://example.com", "me");
        deleted.IsDeleted = true;
        var items = new[]
        {
            Login(1, "https://example.com", "me"), deleted,
            Login(3, "", "me"), Login(4, "", "me"),
            Login(5, "https://a.com", ""), Login(6, "https://a.com", ""),
            Login(7, "https://b.com", "me", type: ItemType.Passkey), Login(8, "https://b.com", "me", type: ItemType.Passkey),
        };
        Assert.That(SecurityAuditService.FindDuplicateLogins(items), Is.Empty);
    }

    [Test]
    public void Duplicates_are_in_the_report_but_do_not_lower_the_score()
    {
        var svc = new SecurityAuditService(new PasswordStrengthService());
        var strong = "c0rrect-Horse-battery-Staple-9!";
        var a = Login(1, "https://example.com", "me"); a.LoginItem!.Password = strong;
        var b = Login(2, "https://example.com", "me"); b.LoginItem!.Password = strong + "x";
        var report = svc.Analyze(new[] { a, b });
        Assert.That(report.DuplicateLogins, Has.Count.EqualTo(1));
        Assert.That(report.DuplicateCount, Is.EqualTo(2));

        // The same two logins on different sites (no duplicate) score and count exactly the same.
        var c = Login(2, "https://example.org", "me"); c.LoginItem!.Password = strong + "x";
        var baseline = svc.Analyze(new[] { a, c });
        Assert.That(baseline.DuplicateLogins, Is.Empty);
        Assert.That(report.Score, Is.EqualTo(baseline.Score));
        Assert.That(report.TotalIssues, Is.EqualTo(baseline.TotalIssues));
    }

    [TestCase("https://amazon.co.uk", "www.amazon.com")]
    [TestCase("amazon.com", "smile.amazon.co.uk")]
    [TestCase("https://live.com", "login.microsoftonline.com")]
    [TestCase("https://outlook.com", "account.live.com")]
    [TestCase("icloud.com", "appleid.apple.com")]
    [TestCase("https://steamcommunity.com", "store.steampowered.com")]
    public void Linked_sites_match(string saved, string page) =>
        Assert.That(SiteMatcher.Matches(saved, page), Is.True);

    [TestCase("https://smile.amazon.com", "amazon.co.uk")]      // saved on a subdomain: stays on that host
    [TestCase("https://amazon.com", "amazon-login.com")]         // look-alike, not in the list
    [TestCase("https://amazon.com", "amazon.co.uk.evil.com")]    // a linked domain as a subdomain of another site
    [TestCase("https://paypal.com", "ebay.com")]                 // different groups
    [TestCase("https://example.com", "example.co.uk")]           // not a linked group
    [TestCase("https://evil.com", "amazon.com")]
    public void Unlinked_or_lookalike_sites_do_not_match(string saved, string page) =>
        Assert.That(SiteMatcher.Matches(saved, page), Is.False);

    [Test]
    public void Existing_rules_still_hold()
    {
        Assert.That(SiteMatcher.Matches("example.com", "login.example.com"), Is.True);
        Assert.That(SiteMatcher.Matches("login.example.com", "example.com"), Is.False);
        Assert.That(SiteMatcher.Matches("me.github.io", "you.github.io"), Is.False);
    }

    [Test]
    public void Every_linked_domain_appears_in_only_one_group()
    {
        var all = SiteMatcher.LinkedSites.SelectMany(g => g).ToList();
        Assert.That(all, Is.Unique);
    }
}
