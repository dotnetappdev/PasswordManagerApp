using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using VaultGuard.Models;
using VaultGuard.Services.Backup;
using VaultGuard.Services.Sharing;
using VaultGuard.WPF.Services;

namespace VaultGuard.WPF.Views;

/// <summary>
/// Shared vaults in the desktop app: share one of your vaults with other accounts in this app (on this PC, or on the
/// same shared database), view only or with edit access, and open vaults others shared with you. Same rules and
/// storage as the Web and MAUI apps (VaultGuard.Services/Services/SharedVaults.cs).
/// </summary>
public sealed class SharedVaultsPage : Page
{
    private IServiceProvider? _sp;

    private readonly ComboBox _vault = new() { MinWidth = 160, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBox _email = new() { MinWidth = 220, Padding = new Thickness(6), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ComboBox _access = new() { MinWidth = 130, Margin = new Thickness(8, 0, 8, 0) };
    private readonly StackPanel _mine = new(), _theirs = new(), _opened = new() { Margin = new Thickness(0, 16, 0, 0) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12), Opacity = 0.85 };

    public SharedVaultsPage()
    {
        if (Application.Current.TryFindResource("ModernBackgroundBrush") is Brush bg) Background = bg;
        _access.Items.Add(new ComboBoxItem { Content = "View only", Tag = false });
        _access.Items.Add(new ComboBoxItem { Content = "View and edit", Tag = true });
        _access.SelectedIndex = 0;

        var root = new StackPanel { Margin = new Thickness(24, 16, 24, 24) };
        root.Children.Add(new TextBlock { Text = "Shared vaults", FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Brush("ModernTextPrimaryBrush") });
        root.Children.Add(Para("Share a vault with family or a team: they see the items in it, and with edit access they can add and change " +
                               "them too. Only that vault is shared. It stays encrypted, with a key only the people you share with can open. " +
                               "They need their own Vault Guard account in this app (on this PC, or on the same shared database), and to have signed in once."));
        root.Children.Add(_status);

        var add = new WrapPanel { Margin = new Thickness(0, 8, 0, 8) };
        add.Children.Add(_vault);
        add.Children.Add(_email);
        add.Children.Add(_access);
        add.Children.Add(Btn("Share", ShareAsync, primary: true));
        root.Children.Add(Card("Vaults you share", add, _mine));
        root.Children.Add(Card("Shared with you", _theirs));
        root.Children.Add(_opened);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };
    }

    private SharedVaultService? Sharing => _sp?.GetService<SharedVaultService>();

    public async void OnNavigatedTo(System.Windows.Navigation.NavigationEventArgs e)
    {
        if (e.ExtraData is IServiceProvider sp) _sp = sp;
        if (Sharing is not { } sharing) return;
        try
        {
            var applied = await sharing.SyncAsync();
            if (applied > 0) ToastService.Instance.Show($"Applied {applied} change(s) people made in vaults you share.", ToastType.Info);
        }
        catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Warning("Shared vault sync failed", ex); }
        await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        if (Sharing is not { } sharing) return;
        var vaults = await sharing.MyVaultsAsync();
        var selected = (_vault.SelectedItem as ComboBoxItem)?.Tag as int?;
        _vault.Items.Clear();
        foreach (var v in vaults) _vault.Items.Add(new ComboBoxItem { Content = v.Name, Tag = v.Id });
        _vault.SelectedIndex = Math.Max(0, vaults.ToList().FindIndex(v => v.Id == selected));
        _status.Text = vaults.Count == 0 ? "You don't have a vault to share yet. Make one in Vaults first." : "";

        _mine.Children.Clear();
        foreach (var s in await sharing.MySharesAsync())
        {
            var row = Row(s.VaultName, $"{Count(s.ItemCount, "item")} · shared with {Count(s.Members.Count, "person", "people")}");
            foreach (var m in s.Members)
            {
                var line = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
                var remove = Btn("Stop sharing with them", () => RemoveAsync(m));
                DockPanel.SetDock(remove, Dock.Right);
                line.Children.Add(remove);
                var access = new ComboBox { MinWidth = 130, Margin = new Thickness(8, 0, 8, 0) };
                access.Items.Add(new ComboBoxItem { Content = "View only", Tag = false });
                access.Items.Add(new ComboBoxItem { Content = "View and edit", Tag = true });
                access.SelectedIndex = m.CanEdit ? 1 : 0;
                access.SelectionChanged += async (_, _) =>
                {
                    var canEdit = (access.SelectedItem as ComboBoxItem)?.Tag as bool? ?? false;
                    if (canEdit == m.CanEdit) return;
                    var error = await sharing.SetCanEditAsync(m.Id, canEdit);
                    if (error != null) ToastService.Instance.Show(error, ToastType.Warning);
                    await ReloadAsync();
                };
                DockPanel.SetDock(access, Dock.Right);
                line.Children.Add(access);
                var who = new StackPanel();
                who.Children.Add(new TextBlock { Text = m.Email, Foreground = Brush("ModernTextPrimaryBrush"), VerticalAlignment = VerticalAlignment.Center });
                if (!m.Ready) who.Children.Add(Para("Waiting for them to sign in to Vault Guard once"));
                line.Children.Add(who);
                row.Children.Add(line);
            }
            var stop = Btn("Stop sharing this vault", () => StopAsync(s));
            stop.Margin = new Thickness(0, 8, 0, 0);
            row.Children.Add(stop);
            _mine.Children.Add(Boxed(row));
        }

        _theirs.Children.Clear();
        var theirs = await sharing.SharedWithMeAsync();
        if (theirs.Count == 0) _theirs.Children.Add(Para("Nobody has shared a vault with you yet."));
        foreach (var s in theirs)
        {
            var row = Row(s.VaultName, $"From {s.OwnerEmail} · {(s.CanEdit ? "you can view and edit" : "view only")} · {Count(s.ItemCount, "item")}");
            if (!s.Ready) row.Children.Add(Para($"Ready once {s.OwnerEmail} next opens Vault Guard."));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            var open = Btn("Open", () => OpenAsync(s), primary: true);
            open.IsEnabled = s.Ready;
            buttons.Children.Add(open);
            buttons.Children.Add(Btn("Leave", () => LeaveAsync(s)));
            row.Children.Add(buttons);
            _theirs.Children.Add(Boxed(row));
        }
    }

    private static string Count(int n, string one, string? many = null) => n == 1 ? $"1 {one}" : $"{n} {many ?? one + "s"}";

    private async Task ShareAsync()
    {
        if (Sharing is not { } sharing) return;
        if ((_vault.SelectedItem as ComboBoxItem)?.Tag is not int vaultId) { ToastService.Instance.Show("Choose a vault to share.", ToastType.Warning); return; }
        var canEdit = (_access.SelectedItem as ComboBoxItem)?.Tag as bool? ?? false;
        var email = _email.Text.Trim();
        var error = await sharing.ShareAsync(vaultId, email, canEdit);
        if (error != null) { ToastService.Instance.Show(error, ToastType.Warning); return; }
        ToastService.Instance.Show($"Shared with {email}.", ToastType.Success);
        _email.Text = "";
        await ReloadAsync();
    }

    private async Task RemoveAsync(ShareMemberInfo m)
    {
        if (!await ConfirmAsync("Stop sharing?", $"{m.Email} won't see this vault any more. Items they already copied stay with them.", "Stop sharing")) return;
        var error = await Sharing!.RemoveMemberAsync(m.Id);
        ToastService.Instance.Show(error ?? $"Stopped sharing with {m.Email}.", error == null ? ToastType.Info : ToastType.Warning);
        await ReloadAsync();
    }

    private async Task StopAsync(OwnedShareInfo s)
    {
        if (!await ConfirmAsync("Stop sharing this vault?", $"Nobody else will see {s.VaultName} any more. Your items aren't changed.", "Stop sharing")) return;
        var error = await Sharing!.StopSharingAsync(s.ShareId);
        ToastService.Instance.Show(error ?? $"{s.VaultName} is no longer shared.", error == null ? ToastType.Info : ToastType.Warning);
        await ReloadAsync();
    }

    private async Task LeaveAsync(SharedWithMeInfo s)
    {
        if (!await ConfirmAsync("Leave this vault?", $"You won't see {s.VaultName} any more. {s.OwnerEmail} can share it with you again.", "Leave")) return;
        await Sharing!.LeaveAsync(s.ShareId);
        _opened.Children.Clear();
        await ReloadAsync();
    }

    private async Task OpenAsync(SharedWithMeInfo s)
    {
        var (items, error) = await Sharing!.OpenAsync(s.ShareId);
        if (error != null) { ToastService.Instance.Show(error, ToastType.Warning); return; }
        ShowItems(s, items);
    }

    // Secrets are copied (and auto-cleared like everywhere else), not shown.
    private void ShowItems(SharedWithMeInfo share, IReadOnlyList<SharedItem> items)
    {
        _opened.Children.Clear();
        var list = new StackPanel();
        foreach (var entry in items)
        {
            var item = entry.Item;
            var user = item.LoginItem?.Username ?? item.WiFiItem?.NetworkName;
            var secret = item.LoginItem?.Password ?? item.WiFiItem?.Password ?? item.CreditCardItem?.CardNumber;
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            if (!string.IsNullOrEmpty(user))
                buttons.Children.Add(Btn("Copy username", () => Copy(user, "Username")));
            if (!string.IsNullOrEmpty(secret))
                buttons.Children.Add(Btn("Copy password", () => Copy(secret, "Password")));
            if (share.CanEdit)
            {
                buttons.Children.Add(Btn("Edit", () => EditAsync(share, entry)));
                buttons.Children.Add(Btn("Delete", () => DeleteAsync(share, entry)));
            }
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = item.Title, FontWeight = FontWeights.SemiBold, Foreground = Brush("ModernTextPrimaryBrush") });
            var website = new[] { item.LoginItem?.WebsiteUrl, item.LoginItem?.Website, item.Website }.FirstOrDefault(w => !string.IsNullOrWhiteSpace(w));
            var sub = string.Join(" · ", new[] { user, website }.Where(x => !string.IsNullOrWhiteSpace(x)));
            if (sub.Length > 0) text.Children.Add(Para(sub));
            if (entry.Pending) text.Children.Add(Para($"Changed by {entry.ChangedBy}. {share.OwnerEmail}'s copy is updated next time they open Vault Guard.", warn: true));
            row.Children.Add(text);
            list.Children.Add(row);
        }
        if (items.Count == 0) list.Children.Add(Para("There's nothing in this vault yet."));
        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        if (share.CanEdit) top.Children.Add(Btn("Add item", () => EditAsync(share, null), primary: true));
        top.Children.Add(Btn("Close", () => { _opened.Children.Clear(); return Task.CompletedTask; }));
        _opened.Children.Add(Card($"{share.VaultName} from {share.OwnerEmail}{(share.CanEdit ? "" : " (view only)")}", top, list));
    }

    private static Task Copy(string text, string what)
    {
        if (Helpers.SecureClipboard.Copy(text)) ToastService.Instance.Success(Helpers.SecureClipboard.CopiedMessage(what));
        else ToastService.Instance.Error("Couldn't copy — the clipboard is busy. Try again.");
        return Task.CompletedTask;
    }

    private async Task EditAsync(SharedWithMeInfo share, SharedItem? entry)
    {
        // Edit a copy: the list keeps the saved values until the save succeeds.
        var item = entry == null
            ? new PasswordItem { Type = ItemType.Login, LoginItem = new LoginItem() }
            : EncryptedVaultBackup.FromSnapshot(EncryptedVaultBackup.Snapshot(entry.Item).ToJsonString());

        var title = new TextBox { Text = item.Title };
        var form = new StackPanel { MinWidth = 380 };
        void Field(string label, UIElement input)
        {
            form.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 8, 0, 2), Foreground = Brush("ModernTextSecondaryBrush") });
            form.Children.Add(input);
        }
        Field("Title", title);
        TextBox? username = null, website = null, notes = null, content = null;
        PasswordBox? password = null;
        if (item.LoginItem != null)
        {
            Field("Username / Email", username = new TextBox { Text = item.LoginItem.Username ?? "" });
            Field("Password", password = new PasswordBox { Password = item.LoginItem.Password ?? "" });
            Field("Website", website = new TextBox { Text = item.LoginItem.WebsiteUrl ?? item.LoginItem.Website ?? "" });
            Field("Notes", notes = new TextBox { Text = item.LoginItem.Notes ?? "", AcceptsReturn = true, MinHeight = 60, TextWrapping = TextWrapping.Wrap });
        }
        else if (item.SecureNoteItem != null)
            Field("Note", content = new TextBox { Text = item.SecureNoteItem.Content ?? "", AcceptsReturn = true, MinHeight = 100, TextWrapping = TextWrapping.Wrap });
        form.Children.Add(Para($"Everyone you share with sees this straight away. {share.OwnerEmail}'s own copy is updated the next time they open Vault Guard."));

        var dialog = new ModernWpf.Controls.ContentDialog
        {
            Title = entry == null ? "New item" : "Edit item",
            Content = form, PrimaryButtonText = "Save", CloseButtonText = "Cancel",
            DefaultButton = ModernWpf.Controls.ContentDialogButton.Primary
        };
        if (await dialog.ShowAsync() != ModernWpf.Controls.ContentDialogResult.Primary) return;

        item.Title = title.Text.Trim();
        if (item.LoginItem != null)
        {
            item.LoginItem.Username = username!.Text;
            item.LoginItem.Password = password!.Password;
            item.LoginItem.WebsiteUrl = item.LoginItem.Website = website!.Text.Trim();
            item.LoginItem.Notes = notes!.Text;
        }
        if (item.SecureNoteItem != null && content != null) item.SecureNoteItem.Content = content.Text;

        var error = await Sharing!.SaveAsync(share.ShareId, entry?.RowId ?? 0, item);
        if (error != null) { ToastService.Instance.Show(error, ToastType.Warning); return; }
        ToastService.Instance.Show("Saved.", ToastType.Success);
        await OpenAsync(share);
    }

    private async Task DeleteAsync(SharedWithMeInfo share, SharedItem entry)
    {
        if (!await ConfirmAsync("Delete this item?",
                $"{entry.Item.Title} is removed for everyone. It goes to {share.OwnerEmail}'s Recently Deleted, so they can bring it back.", "Delete")) return;
        var error = await Sharing!.DeleteAsync(share.ShareId, entry.RowId);
        if (error != null) { ToastService.Instance.Show(error, ToastType.Warning); return; }
        await OpenAsync(share);
    }

    private static async Task<bool> ConfirmAsync(string title, string text, string yes)
    {
        var dialog = new ModernWpf.Controls.ContentDialog
        {
            Title = title, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
            PrimaryButtonText = yes, CloseButtonText = "Cancel", DefaultButton = ModernWpf.Controls.ContentDialogButton.Close
        };
        return await dialog.ShowAsync() == ModernWpf.Controls.ContentDialogResult.Primary;
    }

    // ── small UI helpers (as on the Emergency Access page) ──
    private static Brush? Brush(string key) => Application.Current?.TryFindResource(key) as Brush;

    private static TextBlock Para(string text, bool warn = false) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2),
        Foreground = warn ? Brushes.Orange : Brush("ModernTextSecondaryBrush")
    };

    private static StackPanel Row(string title, string caption)
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Foreground = Brush("ModernTextPrimaryBrush") });
        p.Children.Add(Para(caption));
        return p;
    }

    private static Border Boxed(UIElement child) => new()
    {
        Child = child, Padding = new Thickness(10), Margin = new Thickness(0, 8, 0, 0), CornerRadius = new CornerRadius(6),
        BorderThickness = new Thickness(1), BorderBrush = Brush("ModernBorderBrush") ?? Brushes.Gray
    };

    private static Border Card(string title, params UIElement[] children)
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6), Foreground = Brush("ModernTextPrimaryBrush") });
        foreach (var c in children) p.Children.Add(c);
        var card = new Border { Child = p, Margin = new Thickness(0, 0, 0, 16), Padding = new Thickness(16) };
        if (Application.Current?.TryFindResource("ModernCardStyle") is Style s && s.TargetType.IsAssignableFrom(typeof(Border))) card.Style = s;
        return card;
    }

    private static Button Btn(string text, Func<Task> onClick, bool primary = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 5, 12, 5), HorizontalAlignment = HorizontalAlignment.Left };
        var style = Application.Current?.TryFindResource(primary ? "ModernPrimaryButtonStyle" : "ModernSecondaryButtonStyle") as Style;
        if (style != null) b.Style = style;
        b.Click += async (_, _) =>
        {
            b.IsEnabled = false;
            try { await onClick(); }
            catch (Exception ex)
            {
                VaultGuard.Services.Logging.AppLogger.Error("Shared vault action failed", ex);
                ToastService.Instance.Show($"That didn't work: {ex.Message}", ToastType.Error);
            }
            finally { b.IsEnabled = true; }
        };
        return b;
    }
}
