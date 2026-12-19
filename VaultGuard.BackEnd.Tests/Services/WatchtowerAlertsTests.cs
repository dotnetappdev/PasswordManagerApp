using NUnit.Framework;
using VaultGuard.Models;
using VaultGuard.Services.Interfaces;
using VaultGuard.Services.Services;

namespace VaultGuard.BackEnd.Tests.Services;

[TestFixture]
public class WatchtowerAlertsTests
{
    private static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    private sealed class FakeBreaches : IBreachCheckService
    {
        public HashSet<string> Breached { get; } = new();
        public bool Fail { get; set; }
        public int Calls { get; private set; }
        public Task<BreachCheckResult> CheckPasswordAsync(string password, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(Fail ? BreachCheckResult.Failed : new BreachCheckResult { TimesSeen = Breached.Contains(password) ? 42 : 0 });
        }
    }

    private static PasswordItem Login(int id, string password, string site = "https://example.com") => new()
    {
        Id = id, Title = $"Item {id}", Type = ItemType.Login, LastModified = Now,
        LoginItem = new LoginItem { Username = "me", WebsiteUrl = site + "/" + id, Password = password }
    };

    private static WatchtowerAlerts Make(FakeBreaches b) => new(new SecurityAuditService(new PasswordStrengthService()), b);

    [Test]
    public async Task OnlyNewIssuesAreReported_AfterTheFirstRun()
    {
        var b = new FakeBreaches();
        var items = new List<PasswordItem> { Login(1, "Xq7!vR2#pLm9$Tz4"), Login(2, "password") };
        var state = new WatchtowerState();
        var w = Make(b);

        var first = await w.RunAsync(items, state, Now);
        Assert.That(first.FirstRun, Is.True);
        Assert.That(first.NewIssues.Select(i => i.Key), Does.Contain("weak:2"));
        Assert.That(first.Summary, Is.EqualTo("Item 2: weak password (very weak)."));

        var again = await w.RunAsync(items, state, Now.AddDays(7));
        Assert.That(again.NewIssues, Is.Empty, "nothing changed, nothing to say");
        Assert.That(again.Summary, Is.Null);

        b.Breached.Add("Xq7!vR2#pLm9$Tz4");
        items.Add(Login(3, "Xq7!vR2#pLm9$Tz4", "https://other.org"));
        var third = await w.RunAsync(items, state, Now.AddDays(14));
        Assert.That(third.NewIssues.Select(i => i.Key), Is.EquivalentTo(new[] { "breached:1", "breached:3", "reused:1", "reused:3" }));
        Assert.That(third.Summary, Does.StartWith("New since last check:"));
        Assert.That(third.Summary, Does.Contain("data breach"));
        Assert.That(b.Calls, Is.EqualTo(2 + 2 + 2), "one lookup per distinct password per run");
    }

    [Test]
    public async Task FixedIssues_ComeBackAsNew_IfTheyReturn()
    {
        var b = new FakeBreaches();
        var item = Login(1, "password");
        var state = new WatchtowerState();
        var w = Make(b);
        await w.RunAsync(new[] { item }, state, Now);
        item.LoginItem!.Password = "Xq7!vR2#pLm9$Tz4";
        Assert.That((await w.RunAsync(new[] { item }, state, Now.AddDays(7))).Issues, Is.Empty);
        item.LoginItem.Password = "123456";
        Assert.That((await w.RunAsync(new[] { item }, state, Now.AddDays(14))).NewIssues.Select(i => i.Key), Is.EqualTo(new[] { "weak:1" }));
    }

    [Test]
    public async Task FailedBreachLookup_DoesNotForgetOrRepeatBreaches()
    {
        var b = new FakeBreaches();
        b.Breached.Add("Xq7!vR2#pLm9$Tz4");
        var items = new[] { Login(1, "Xq7!vR2#pLm9$Tz4") };
        var state = new WatchtowerState();
        var w = Make(b);
        Assert.That((await w.RunAsync(items, state, Now)).NewIssues.Single().Kind, Is.EqualTo(WatchtowerAlerts.Breached));
        b.Fail = true;
        var offline = await w.RunAsync(items, state, Now.AddDays(7));
        Assert.That(offline.BreachCheckFailed, Is.True);
        b.Fail = false;
        Assert.That((await w.RunAsync(items, state, Now.AddDays(14))).NewIssues, Is.Empty, "known breach isn't reported again");
    }

    [Test]
    public async Task ExpiringCards_AndHttpSites_AreReported_BreachCheckCanBeOff()
    {
        var b = new FakeBreaches();
        var card = new PasswordItem { Id = 9, Title = "Visa", Type = ItemType.CreditCard, CreditCardItem = new CreditCardItem { ExpiryDate = "12/26" } };
        var http = Login(4, "Xq7!vR2#pLm9$Tz4", "http://intranet.local");
        var state = new WatchtowerState { CheckBreaches = false };
        var run = await Make(b).RunAsync(new[] { card, http }, state, Now);
        Assert.That(run.NewIssues.Select(i => i.Kind), Is.EquivalentTo(new[] { WatchtowerAlerts.Expiry, WatchtowerAlerts.Unsecured }));
        Assert.That(run.BreachesChecked, Is.False);
        Assert.That(b.Calls, Is.Zero);
    }

    [Test]
    public void Schedule_IsWeekly_AndCanBeTurnedOff()
    {
        var s = new WatchtowerState();
        Assert.That(WatchtowerAlerts.IsDue(s, Now), Is.True);
        s.LastRunUtc = Now;
        Assert.That(WatchtowerAlerts.IsDue(s, Now.AddDays(6)), Is.False);
        Assert.That(WatchtowerAlerts.IsDue(s, Now.AddDays(7)), Is.True);
        Assert.That(WatchtowerAlerts.IsDue(s, Now.AddDays(-3)), Is.True, "clock moved back a lot");
        s.Enabled = false;
        Assert.That(WatchtowerAlerts.IsDue(s, Now.AddDays(30)), Is.False);
    }

    [Test]
    public void StateStore_RoundTrips_PerUser()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vg-wt-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileWatchtowerStateStore(dir);
            store.Save("alice", new WatchtowerState { CheckBreaches = false, LastRunUtc = Now, Known = { "weak:1" } });
            var back = store.Load("alice");
            Assert.That(back.CheckBreaches, Is.False);
            Assert.That(back.Known, Is.EqualTo(new[] { "weak:1" }));
            Assert.That(store.Load("bob").LastRunUtc, Is.Null);
            Assert.That(Directory.GetFiles(dir).Single(), Does.Not.Contain("alice"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
