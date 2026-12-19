using VaultGuard.Models;
using VaultGuard.Services.Interfaces;

namespace VaultGuard.Services.Services;

public enum HealthFixKind { Breached, Weak, Reused, Unsecured, Duplicate, TwoFactor }

/// <summary>One suggested fix for the vault health card: what's wrong, and the button that fixes it.</summary>
/// <param name="Url">For change-password / 2FA fixes: the site's page for it, when known.</param>
/// <param name="Others">For duplicates: the older copies the one-click fix moves to Recently Deleted.</param>
public sealed record HealthFix(HealthFixKind Kind, int ItemId, string Title, string Problem, string ActionLabel, string? Url = null,
                               IReadOnlyList<int>? Others = null)
{
    /// <summary>True when the button does the whole fix itself (no trip to the website).</summary>
    public bool OneClick => Kind is HealthFixKind.Unsecured or HealthFixKind.Duplicate;
}

/// <summary>
/// Picks the most useful fixes from a health report (breached first, then weak, reused, http://, duplicates, 2FA),
/// and applies the ones that can be done in one click: switching a saved http:// address to https://, and moving
/// older duplicate copies of a login to Recently Deleted (restorable).
/// </summary>
public static class VaultHealthFixes
{
    public static IReadOnlyList<HealthFix> Next(VaultHealthReport report, IEnumerable<SecurityAuditEntry>? breached = null, int max = 5)
    {
        var fixes = new List<HealthFix>();
        var seen = new HashSet<int>();
        // One "change password"-type fix per item; one-click fixes are always offered (they cost nothing).
        void Add(HealthFix f) { if (f.OneClick || seen.Add(f.ItemId)) fixes.Add(f); }

        foreach (var e in breached ?? Enumerable.Empty<SecurityAuditEntry>())
            Add(new(HealthFixKind.Breached, e.ItemId, e.Title, "Password found in a data breach", "Change password", e.Link));
        foreach (var e in report.WeakPasswords)
            Add(new(HealthFixKind.Weak, e.ItemId, e.Title, "Weak password", "Change password", e.Link));
        foreach (var g in report.ReusedPasswords)
            foreach (var e in g.Items.Take(1))
                Add(new(HealthFixKind.Reused, e.ItemId, e.Title, $"Same password used for {g.Count} items", "Change password", e.Link));
        foreach (var e in report.UnsecuredWebsites)
            Add(new(HealthFixKind.Unsecured, e.ItemId, e.Title, "Website saved as http:// (not encrypted)", "Use https"));
        foreach (var g in report.DuplicateLogins)
            if (g.Items.Count > 1)
                Add(new(HealthFixKind.Duplicate, g.Items[0].ItemId, g.Items[0].Title,
                    $"Saved {g.Count} times", g.Count == 2 ? "Remove older copy" : $"Remove {g.Count - 1} older copies", null,
                    g.Items.Skip(1).Select(i => i.ItemId).ToList()));
        foreach (var e in report.MissingTwoFactor)
            Add(new(HealthFixKind.TwoFactor, e.ItemId, e.Title, e.Detail ?? "No authenticator code saved", "Set up 2FA", e.Link));

        return fixes.Take(max).ToList();
    }

    /// <summary>All issues that a fix list could include (for "N more" counts).</summary>
    public static int Total(VaultHealthReport report, int breached = 0) =>
        breached + report.WeakCount + report.ReusedPasswords.Count + report.UnsecuredCount + report.DuplicateLogins.Count + report.MissingTwoFactorCount;

    /// <summary>Switches the item's saved http:// addresses to https://. Returns false when there was nothing to change.</summary>
    public static bool UpgradeToHttps(PasswordItem item)
    {
        var changed = false;
        string? Up(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return url;
            var t = url.Trim();
            if (!t.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return url;
            changed = true;
            return "https://" + t[7..];
        }
        // (Not item.WebsiteUrl: its setter creates login data on any item.)
        item.Website = Up(item.Website);
        if (item.LoginItem != null)
        {
            item.LoginItem.WebsiteUrl = Up(item.LoginItem.WebsiteUrl);
            item.LoginItem.Website = Up(item.LoginItem.Website);
        }
        return changed;
    }

    /// <summary>Applies a one-click fix through the item service. Returns a short message for the user.</summary>
    public static async Task<string> ApplyAsync(HealthFix fix, IPasswordItemService items)
    {
        switch (fix.Kind)
        {
            case HealthFixKind.Unsecured:
                var item = await items.GetByIdAsync(fix.ItemId) ?? throw new InvalidOperationException("That item no longer exists.");
                if (!UpgradeToHttps(item)) return $"{fix.Title} already uses https.";
                await items.UpdateAsync(item);
                return $"{fix.Title} now uses https.";
            case HealthFixKind.Duplicate:
                foreach (var id in fix.Others ?? Array.Empty<int>()) await items.DeleteAsync(id);
                var n = fix.Others?.Count ?? 0;
                return $"Moved {n} older cop{(n == 1 ? "y" : "ies")} of {fix.Title} to Recently Deleted.";
            default:
                throw new InvalidOperationException("This fix needs you to change the password on the website.");
        }
    }
}
