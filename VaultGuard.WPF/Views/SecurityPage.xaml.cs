using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using VaultGuard.Models;
using VaultGuard.Services.Interfaces;
using VaultGuard.Services.Services;

namespace VaultGuard.WPF.Views;

public sealed partial class SecurityPage : Page
{
    private IServiceProvider? _serviceProvider;
    private IPasswordItemService? _passwordItemService;
    private ISecurityAuditService? _auditService;
    private IBreachCheckService? _breachService;

    // Kept between the audit scan and the (on-demand, network) breach scan so we can re-render together.
    private List<PasswordItem> _items = new();
    private VaultHealthReport? _report;
    private List<SecurityAuditEntry> _breachedEntries = new();
    private bool _breachScanned;
    private int _unreadable;

    /// <summary>Decrypts every item's secrets into memory for the checks; returns how many couldn't be read.</summary>
    private async Task<int> OpenAllAsync(List<PasswordItem> items)
    {
        var reveal = _serviceProvider?.GetService<IPasswordRevealService>();
        var storage = _serviceProvider?.GetService<ISecureStorageService>();
        if (reveal == null) return items.Count;
        var sessionId = storage != null ? await storage.GetAsync("sessionId") ?? string.Empty : string.Empty;
        var failed = 0;
        foreach (var item in items)
            if (!reveal.OpenItem(item, sessionId)) failed++;
        if (failed > 0)
            VaultGuard.WPF.Services.ToastService.Instance.Show(
                $"{failed} item(s) couldn't be decrypted, so they weren't checked. Unlock Vault Guard and scan again.",
                VaultGuard.WPF.Services.ToastType.Warning);
        return failed;
    }

    // Lightweight view model for the issue-section template.
    private sealed class IssueSection
    {
        public string Icon { get; init; } = "";
        public string Heading { get; init; } = "";
        public string Subtitle { get; init; } = "";
        public Brush Color { get; init; } = Brushes.Gray;
        public List<SecurityAuditEntry> Entries { get; init; } = new();
    }

    public SecurityPage() => InitializeComponent();

    public async void OnNavigatedTo(System.Windows.Navigation.NavigationEventArgs e)
    {
        if (e.ExtraData is IServiceProvider sp)
        {
            _serviceProvider = sp;
            _passwordItemService = sp.GetService<IPasswordItemService>();
            _auditService = sp.GetService<ISecurityAuditService>();
            _breachService = sp.GetService<IBreachCheckService>();
        }
        RenderWatchtower();
        await LoadAsync();
    }

    private async void RescanButton_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    // ── Watchtower alerts ──
    private string? CurrentUserId => _serviceProvider?.GetService<IAuthService>()?.CurrentUser?.Id;

    private void RenderWatchtower()
    {
        if (CurrentUserId is not { } userId) { WatchtowerBorder.Visibility = Visibility.Collapsed; return; }
        var s = VaultGuard.WPF.Services.WpfWatchtower.Store.Load(userId);
        WatchtowerEnabledCheck.IsChecked = s.Enabled;
        WatchtowerBreachCheck.IsChecked = s.CheckBreaches;
        WatchtowerBreachCheck.IsEnabled = s.Enabled;
        WatchtowerStatusText.Text = s.LastRunUtc is { } last
            ? $"Last checked {last.ToLocalTime():d MMM yyyy, HH:mm}: {s.LastIssueCount} issue(s), {s.LastNewCount} new." +
              (s.Enabled ? $" Next check after {last.AddDays(VaultGuard.Services.Services.WatchtowerAlerts.IntervalDays).ToLocalTime():d MMM}." : "")
            : s.Enabled ? "Not checked yet: the first check runs shortly after you unlock." : "Weekly checks are off.";
    }

    private void WatchtowerSetting_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentUserId is not { } userId) return;
        var s = VaultGuard.WPF.Services.WpfWatchtower.Store.Load(userId);
        s.Enabled = WatchtowerEnabledCheck.IsChecked == true;
        s.CheckBreaches = WatchtowerBreachCheck.IsChecked == true;
        VaultGuard.WPF.Services.WpfWatchtower.Store.Save(userId, s);
        RenderWatchtower();
    }

    private async void WatchtowerRunButton_Click(object sender, RoutedEventArgs e)
    {
        if (_serviceProvider == null || CurrentUserId is not { } userId) return;
        WatchtowerRunButton.IsEnabled = false;
        WatchtowerRunButton.Content = "Checking…";
        try
        {
            var run = await VaultGuard.WPF.Services.WpfWatchtower.RunAsync(_serviceProvider, userId, force: true);
            VaultGuard.WPF.Services.WpfWatchtower.Notify(run, manual: true);
            if (run == null) VaultGuard.WPF.Services.ToastService.Instance.Show("Watchtower couldn't run: unlock your vault and try again.", VaultGuard.WPF.Services.ToastType.Warning);
        }
        finally
        {
            WatchtowerRunButton.IsEnabled = true;
            WatchtowerRunButton.Content = "Check now";
            RenderWatchtower();
        }
    }

    /// <summary>Opens a fix-it link (the site's change-password page or its 2FA / passkey instructions) in the browser.</summary>
    private void EntryLink_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string url || !url.StartsWith("https://", StringComparison.Ordinal)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Warning("Couldn't open link", ex); }
    }

    private async Task LoadAsync()
    {
        if (_passwordItemService == null || _auditService == null) return;

        // A fresh audit invalidates any earlier breach results.
        _breachScanned = false;
        _breachedEntries = new List<SecurityAuditEntry>();

        try
        {
            var items = await _passwordItemService.GetAllAsync();
            _items = items?.ToList() ?? new List<PasswordItem>();
            // Passwords are stored encrypted: decrypt them first, or every check (weak, reused, breached) sees
            // empty passwords and wrongly reports a clean vault.
            _unreadable = await OpenAllAsync(_items);
            // What each site supports (2fa.directory, cached on this computer): sharper 2FA and passkey advice.
            var directory = _serviceProvider?.GetService<ISiteSecurityDirectory>();
            if (directory != null) await directory.EnsureLoadedAsync();
            _report = _auditService.Analyze(_items, directory);
            Render(_report);
            RenderExpiry(_items);
        }
        catch
        {
            _items = new List<PasswordItem>();
            _report = _auditService.Analyze(Array.Empty<PasswordItem>());
            Render(_report);
        }
    }

    private sealed record ExpiryRow(string ItemTitle, string What, string DateText, string When, System.Windows.Media.Brush Brush);

    /// <summary>"Coming up": cards, passports and anything with an expiry/renewal date, soonest first.</summary>
    private void RenderExpiry(IEnumerable<PasswordItem> items)
    {
        var reminders = VaultGuard.Services.Utilities.ExpiryReminders.Find(items, DateOnly.FromDateTime(DateTime.Today));
        System.Windows.Media.Brush BrushFor(VaultGuard.Services.Utilities.ExpiryStatus s) => s switch
        {
            VaultGuard.Services.Utilities.ExpiryStatus.Expired => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xDC, 0x26, 0x26)),
            VaultGuard.Services.Utilities.ExpiryStatus.Soon => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xD9, 0x77, 0x06)),
            _ => (System.Windows.Media.Brush)FindResource("ModernTextSecondaryBrush")
        };
        ExpiryList.ItemsSource = reminders.Select(r => new ExpiryRow(r.ItemTitle, r.What, r.Date.ToString("d MMM yyyy"), r.When, BrushFor(r.Status))).ToList();
        ExpiryBorder.Visibility = reminders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // On-demand Have I Been Pwned scan (k-anonymity). Network call, so it's a separate button.
    private async void BreachScanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_breachService == null || _report == null) return;

        BreachScanButton.IsEnabled = false;
        BreachScanButtonText.Text = "Checking…";
        try
        {
            var found = new List<SecurityAuditEntry>();
            var seen = new Dictionary<string, BreachCheckResult>(StringComparer.Ordinal);
            var checkFailed = false;

            foreach (var item in _items)
            {
                var pwd = item.LoginItem?.Password ?? item.Password;
                if (string.IsNullOrEmpty(pwd)) continue;

                if (!seen.TryGetValue(pwd, out var result))
                {
                    result = await _breachService.CheckPasswordAsync(pwd);
                    seen[pwd] = result;
                }

                if (result.CheckFailed) checkFailed = true;
                else if (result.IsBreached)
                    found.Add(new SecurityAuditEntry
                    {
                        ItemId = item.Id,
                        Title = item.Title ?? "(untitled)",
                        Detail = $"seen {result.TimesSeen:N0} time(s) in breaches",
                        Link = SiteSecurityDirectory.ChangePasswordUrl(item.LoginItem?.WebsiteUrl ?? item.WebsiteUrl ?? item.LoginItem?.Website),
                        LinkText = "Change password"
                    });
            }

            _breachedEntries = found.OrderByDescending(f =>
            {
                var digits = new string(f.Detail.Where(char.IsDigit).ToArray());
                return long.TryParse(digits, out var n) ? n : 0L;
            }).ToList();
            _breachScanned = true;

            Render(_report);

            if (checkFailed)
                VaultGuard.WPF.Services.ToastService.Instance.Show(
                    "Some passwords couldn't be checked — the breach service was unreachable.",
                    VaultGuard.WPF.Services.ToastType.Warning, "Breach check");
            else if (_breachedEntries.Count == 0)
                VaultGuard.WPF.Services.ToastService.Instance.Success(
                    "None of your passwords were found in known data breaches.", "Breach check");
        }
        finally
        {
            BreachScanButton.IsEnabled = true;
            BreachScanButtonText.Text = "Check for breaches";
        }
    }

    // ── Fix next (shared VaultHealthFixes): one-click https / duplicate removal, otherwise open the item ──
    private void RenderFixNext(VaultHealthReport report)
    {
        var breached = _breachedEntries.Count > 0 ? _breachedEntries : KnownBreaches();
        var fixes = VaultGuard.Services.Services.VaultHealthFixes.Next(report, breached, max: 6);
        FixNextBorder.Visibility = fixes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FixNextSubtitle.Text = $"  ·  {VaultGuard.Services.Services.VaultHealthFixes.Total(report, breached.Count)} thing(s) to improve";
        FixNextList.Children.Clear();
        var secondary = (Brush)FindResource("ModernTextSecondaryBrush");
        foreach (var fix in fixes)
        {
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = fix.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = fix.Problem, FontSize = 12, Foreground = secondary });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (!fix.OneClick && fix.Url is { } url)
            {
                var site = new Button { Content = fix.Kind == VaultGuard.Services.Services.HealthFixKind.TwoFactor ? "How to" : "Open site", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(6, 0, 0, 0), Tag = url };
                site.Click += EntryLink_Click;
                buttons.Children.Add(site);
            }
            var main = new Button
            {
                Content = fix.OneClick ? fix.ActionLabel : fix.Kind == VaultGuard.Services.Services.HealthFixKind.TwoFactor ? "Add code" : "Change password",
                Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(6, 0, 0, 0),
                Style = (Style)FindResource("ModernPrimaryButtonStyle")
            };
            var captured = fix;
            main.Click += async (_, _) => await FixAsync(captured, main);
            buttons.Children.Add(main);
            Grid.SetColumn(buttons, 1);
            row.Children.Add(text); row.Children.Add(buttons);
            FixNextList.Children.Add(row);
        }
    }

    /// <summary>Breached passwords from the last Watchtower check (no network call).</summary>
    private List<SecurityAuditEntry> KnownBreaches()
    {
        if (CurrentUserId is not { } userId) return new();
        var byId = _items.ToDictionary(i => i.Id);
        const string prefix = VaultGuard.Services.Services.WatchtowerAlerts.Breached + ":";
        return VaultGuard.WPF.Services.WpfWatchtower.Store.Load(userId).Known
            .Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
            .Select(k => int.TryParse(k[prefix.Length..], out var id) && byId.TryGetValue(id, out var it) ? it : null)
            .Where(it => it != null)
            .Select(it => new SecurityAuditEntry { ItemId = it!.Id, Title = it.Title ?? "(untitled)", Link = SiteSecurityDirectory.ChangePasswordUrl(it.WebsiteUrl) })
            .ToList();
    }

    private async Task FixAsync(VaultGuard.Services.Services.HealthFix fix, Button button)
    {
        if (!fix.OneClick)
        {
            (Application.Current.MainWindow as MainWindow)?.OpenItem(fix.ItemId);
            return;
        }
        if (_serviceProvider == null) return;
        button.IsEnabled = false;
        try
        {
            // Through a fresh database context (the items here are decrypted in memory), then drop the stale
            // copies from the app's shared context so every page shows the change.
            using var scope = _serviceProvider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<VaultGuard.DAL.VaultGuardDbContext>();
            var service = new VaultGuard.Services.PasswordItemService(db, _serviceProvider.GetService<VaultGuard.Services.Security.ICurrentVaultUser>());
            var message = await VaultGuard.Services.Services.VaultHealthFixes.ApplyAsync(fix, service);
            if (_serviceProvider.GetService<VaultGuard.DAL.VaultGuardDbContext>() is { } shared)
                foreach (var id in (fix.Others ?? Array.Empty<int>()).Append(fix.ItemId))
                    VaultGuard.Services.Utilities.TrackedItems.Forget(shared, id);
            VaultGuard.WPF.Services.ToastService.Instance.Success(message);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            VaultGuard.Services.Logging.AppLogger.Warning("Health fix failed", ex);
            VaultGuard.WPF.Services.ToastService.Instance.Error($"Couldn't fix {fix.Title}: {ex.Message}");
            button.IsEnabled = true;
        }
    }

    private void Render(VaultHealthReport report)
    {
        RenderFixNext(report);
        var color = ParseBrush(report.ColorHex);

        ScoreText.Text = report.Score.ToString();
        ScoreText.Foreground = color;
        RatingText.Text = report.Rating;
        RatingText.Foreground = color;
        CredentialsText.Text = $"{report.TotalCredentials} credentials analysed";

        ScoreCircle.BorderBrush = color;

        WeakCountText.Text = report.WeakCount.ToString();
        ReusedCountText.Text = report.ReusedCount.ToString();
        UnsecuredCountText.Text = report.UnsecuredCount.ToString();
        OldCountText.Text = report.OldCount.ToString();
        No2faCountText.Text = report.MissingTwoFactorCount.ToString();

        var sections = new List<IssueSection>();

        // Compromised (breach) results go first — they're the most urgent. Only shown after a scan.
        if (_breachScanned && _breachedEntries.Count > 0)
            sections.Add(new IssueSection
            {
                Color = ParseBrush("#DC2626"),
                Heading = $"Compromised passwords ({_breachedEntries.Count})",
                Subtitle = "These appear in known data breaches (Have I Been Pwned — only a partial hash was sent). Change them as soon as possible.",
                Entries = _breachedEntries
            });

        if (report.WeakCount > 0)
            sections.Add(new IssueSection
            {
                Icon = "", Color = ParseBrush("#EA580C"),
                Heading = $"Weak passwords ({report.WeakCount})",
                Subtitle = "These are easy to guess — replace them with stronger ones.",
                Entries = report.WeakPasswords.ToList()
            });

        if (report.ReusedPasswords.Count > 0)
            sections.Add(new IssueSection
            {
                Icon = "", Color = ParseBrush("#D97706"),
                Heading = $"Reused passwords ({report.ReusedPasswords.Count} groups)",
                Subtitle = "The same password is used on multiple items — a breach on one exposes them all.",
                Entries = report.ReusedPasswords
                    .SelectMany(g => g.Items.Select(i => new SecurityAuditEntry
                    {
                        ItemId = i.ItemId,
                        Title = i.Title,
                        Detail = $"shared by {g.Count}",
                        Link = i.Link,
                        LinkText = i.LinkText
                    }))
                    .ToList()
            });

        if (report.UnsecuredCount > 0)
            sections.Add(new IssueSection
            {
                Color = ParseBrush("#DC2626"),
                Heading = $"Unsecured websites ({report.UnsecuredCount})",
                Subtitle = "These logins use an unencrypted http:// address - credentials can be intercepted. Switch them to https://.",
                Entries = report.UnsecuredWebsites.ToList()
            });

        if (report.OldCount > 0)
            sections.Add(new IssueSection
            {
                Icon = "", Color = ParseBrush("#0891B2"),
                Heading = $"Old passwords ({report.OldCount})",
                Subtitle = "Not changed in over a year — consider rotating them.",
                Entries = report.OldPasswords.ToList()
            });

        if (report.MissingTwoFactorCount > 0)
            sections.Add(new IssueSection
            {
                Icon = "", Color = ParseBrush("#7C3AED"),
                Heading = $"Logins without 2FA ({report.MissingTwoFactorCount})",
                Subtitle = report.TwoFactorFromDirectory
                    ? "These sites offer authenticator codes, but none is saved here. Turn on 2FA at the site, then add the code to the login."
                    : "These sites have a login but no authenticator code — add one for stronger protection.",
                Entries = report.MissingTwoFactor.ToList()
            });

        if (report.PasskeysAvailable.Count > 0)
            sections.Add(new IssueSection
            {
                Icon = "\uE8D7", Color = ParseBrush("#2563EB"),
                Heading = $"Passkeys available ({report.PasskeysAvailable.Count})",
                Subtitle = "These sites let you sign in with a passkey instead of a password: faster, and it can't be phished. Vault Guard can keep the passkey for you.",
                Entries = report.PasskeysAvailable.ToList()
            });

        if (report.DuplicateLogins.Count > 0)
            sections.Add(new IssueSection
            {
                Icon = "\uE8C8", Color = ParseBrush("#64748B"),
                Heading = $"Duplicate logins ({report.DuplicateLogins.Count} groups)",
                Subtitle = "The same login (website and username) is saved more than once, often after importing from another password manager. Keep the newest and delete the others.",
                Entries = report.DuplicateLogins.SelectMany(g => g.Items).ToList()
            });

        IssueSectionsList.ItemsSource = sections;
        AllClearBorder.Visibility = (report.TotalIssues == 0 && report.MissingTwoFactorCount == 0 && _breachedEntries.Count == 0)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private static SolidColorBrush ParseBrush(string hex)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        catch (System.Exception logEx) { VaultGuard.Services.Logging.AppLogger.Warning("Recovered from a suppressed exception", logEx); return new SolidColorBrush(Colors.Gray); }
    }
}
