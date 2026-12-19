using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VaultGuard.Models;
using VaultGuard.Services.Interfaces;
using VaultGuard.Services.Utilities;

namespace VaultGuard.Services.Services;

/// <summary>One thing Watchtower flags. <see cref="Key"/> identifies it across runs (item id + kind, never a secret).</summary>
public sealed record WatchtowerIssue(string Key, int ItemId, string Title, string Kind, string Detail);

/// <summary>What a Watchtower run found: everything flagged now, and what wasn't flagged last time.</summary>
public sealed record WatchtowerRun(
    DateTime RanAtUtc,
    IReadOnlyList<WatchtowerIssue> Issues,
    IReadOnlyList<WatchtowerIssue> NewIssues,
    bool FirstRun,
    bool BreachesChecked,
    bool BreachCheckFailed)
{
    /// <summary>One or two sentences for a notification, or null when there's nothing new to say.</summary>
    public string? Summary
    {
        get
        {
            if (NewIssues.Count == 0) return null;
            var first = NewIssues.OrderBy(i => WatchtowerAlerts.Rank(i.Kind)).First();
            var lead = $"{first.Title}: {first.Detail}.";
            if (NewIssues.Count == 1) return lead;
            var counts = string.Join(", ", NewIssues.GroupBy(i => i.Kind).OrderBy(g => WatchtowerAlerts.Rank(g.Key))
                .Select(g => $"{g.Count()} {WatchtowerAlerts.Describe(g.Key, g.Count())}"));
            return $"{(FirstRun ? "Watchtower found" : "New since last check:")} {counts}. {lead}";
        }
    }
}

/// <summary>Per-user Watchtower settings and memory (what it already told you about).</summary>
public sealed class WatchtowerState
{
    public bool Enabled { get; set; } = true;
    /// <summary>Check passwords against Have I Been Pwned (k-anonymity: only 5 characters of a hash are sent).</summary>
    public bool CheckBreaches { get; set; } = true;
    public DateTime? LastRunUtc { get; set; }
    public List<string> Known { get; set; } = new();
    public int LastIssueCount { get; set; }
    public int LastNewCount { get; set; }
}

/// <summary>Reads and writes <see cref="WatchtowerState"/>; one small JSON file per user (item ids only, no secrets).</summary>
public interface IWatchtowerStateStore
{
    WatchtowerState Load(string userId);
    void Save(string userId, WatchtowerState state);
}

public sealed class FileWatchtowerStateStore : IWatchtowerStateStore
{
    private readonly string _directory;

    public FileWatchtowerStateStore(string? directory = null) =>
        _directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VaultGuard", "watchtower");

    private string PathFor(string userId) =>
        Path.Combine(_directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(userId)))[..24].ToLowerInvariant() + ".json");

    public WatchtowerState Load(string userId)
    {
        try
        {
            var path = PathFor(userId);
            return File.Exists(path) ? JsonSerializer.Deserialize<WatchtowerState>(File.ReadAllText(path)) ?? new() : new();
        }
        catch (Exception ex)
        {
            VaultGuard.Services.Logging.AppLogger.Warning("Couldn't read Watchtower state", ex);
            return new();
        }
    }

    public void Save(string userId, WatchtowerState state)
    {
        try
        {
            Directory.CreateDirectory(_directory);
            var path = PathFor(userId);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(state));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Warning("Couldn't save Watchtower state", ex); }
    }
}

/// <summary>
/// Watchtower alerts: a weekly re-check of the vault that tells you only about problems that are new since the
/// last check — a password found in a data breach, a new weak or reused password, an http:// site, or a card /
/// document that has expired or expires within 30 days. Older passwords and missing 2FA stay in Security Center
/// (they'd be noise as alerts). Hosts decrypt the items first, as for the Security Center scan.
/// </summary>
public sealed class WatchtowerAlerts
{
    public const int IntervalDays = 7;
    /// <summary>At most this many distinct passwords are looked up per run (each is one small HTTPS request).</summary>
    public const int MaxBreachLookups = 1000;

    public const string Breached = "breached", Weak = "weak", Reused = "reused", Unsecured = "unsecured", Expiry = "expiry";

    private readonly ISecurityAuditService _audit;
    private readonly IBreachCheckService? _breaches;

    public WatchtowerAlerts(ISecurityAuditService audit, IBreachCheckService? breaches = null)
    {
        _audit = audit;
        _breaches = breaches;
    }

    public static bool IsDue(WatchtowerState state, DateTime nowUtc) =>
        state.Enabled && (state.LastRunUtc is not { } last || nowUtc - last >= TimeSpan.FromDays(IntervalDays) || last > nowUtc.AddDays(1));

    internal static int Rank(string kind) => kind switch { Breached => 0, Expiry => 1, Weak => 2, Reused => 3, _ => 4 };

    internal static string Describe(string kind, int n) => kind switch
    {
        Breached => n == 1 ? "password in a data breach" : "passwords in data breaches",
        Weak => n == 1 ? "weak password" : "weak passwords",
        Reused => n == 1 ? "reused password" : "reused passwords",
        Unsecured => n == 1 ? "site without https" : "sites without https",
        Expiry => n == 1 ? "card or document expiring" : "cards or documents expiring",
        _ => "issues"
    };

    /// <summary>Checks the (decrypted) items, compares with <paramref name="state"/> and updates it.</summary>
    public async Task<WatchtowerRun> RunAsync(IEnumerable<PasswordItem> items, WatchtowerState state, DateTime nowUtc, CancellationToken ct = default)
    {
        var list = items.Where(i => i != null && !i.IsDeleted).ToList();
        var report = _audit.Analyze(list);
        var issues = new List<WatchtowerIssue>();

        foreach (var e in report.WeakPasswords)
            issues.Add(new($"{Weak}:{e.ItemId}", e.ItemId, e.Title, Weak, "weak password" + (string.IsNullOrEmpty(e.Detail) ? "" : $" ({e.Detail.ToLowerInvariant()})")));
        foreach (var g in report.ReusedPasswords)
            foreach (var e in g.Items)
                issues.Add(new($"{Reused}:{e.ItemId}", e.ItemId, e.Title, Reused, $"same password as {g.Count - 1} other item{(g.Count == 2 ? "" : "s")}"));
        foreach (var e in report.UnsecuredWebsites)
            issues.Add(new($"{Unsecured}:{e.ItemId}", e.ItemId, e.Title, Unsecured, "website uses http:// (not encrypted)"));
        foreach (var r in ExpiryReminders.Find(list, DateOnly.FromDateTime(nowUtc.ToLocalTime())).Where(r => r.Status != ExpiryStatus.Upcoming))
            issues.Add(new($"{Expiry}:{r.ItemId}:{r.What}:{r.Date:yyyyMMdd}:{r.Status}", r.ItemId, r.ItemTitle, Expiry, $"{r.What.ToLowerInvariant()} {r.When}"));

        bool checkedBreaches = false, failed = false;
        if (state.CheckBreaches && _breaches != null)
        {
            checkedBreaches = true;
            var seen = new Dictionary<string, BreachCheckResult>(StringComparer.Ordinal);
            foreach (var item in list)
            {
                ct.ThrowIfCancellationRequested();
                var pwd = item.LoginItem?.Password ?? item.Password;
                if (string.IsNullOrEmpty(pwd)) continue;
                if (!seen.TryGetValue(pwd, out var result))
                {
                    if (seen.Count >= MaxBreachLookups) continue;
                    result = await _breaches.CheckPasswordAsync(pwd, ct).ConfigureAwait(false);
                    seen[pwd] = result;
                }
                if (result.CheckFailed) failed = true;
                else if (result.IsBreached)
                    issues.Add(new($"{Breached}:{item.Id}", item.Id, string.IsNullOrWhiteSpace(item.Title) ? "(untitled)" : item.Title!,
                        Breached, $"password found in data breaches ({result.TimesSeen:N0} times) — change it"));
            }
        }

        var known = new HashSet<string>(state.Known, StringComparer.Ordinal);
        var firstRun = state.LastRunUtc == null;
        var fresh = issues.Where(i => !known.Contains(i.Key)).ToList();

        // Remember what's flagged now. If the breach lookup couldn't run this time, keep the breach entries we
        // knew about, so they aren't reported as "new" again next week.
        var keep = issues.Select(i => i.Key).ToHashSet(StringComparer.Ordinal);
        if (!checkedBreaches || failed)
            foreach (var k in known.Where(k => k.StartsWith(Breached + ":", StringComparison.Ordinal))) keep.Add(k);
        state.Known = keep.OrderBy(k => k, StringComparer.Ordinal).ToList();
        state.LastRunUtc = nowUtc;
        state.LastIssueCount = issues.Count;
        state.LastNewCount = fresh.Count;

        return new WatchtowerRun(nowUtc, issues, fresh, firstRun, checkedBreaches, failed);
    }
}
