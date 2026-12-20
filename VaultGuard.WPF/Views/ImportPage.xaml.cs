using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using VaultGuard.WPF.ViewModels;
using VaultGuard.WPF.Services;

namespace VaultGuard.WPF.Views;

public sealed partial class ImportPage : Page
{
    private ImportViewModel? _viewModel;
    private IServiceProvider? _serviceProvider;

    public ImportPage()
    {
        this.InitializeComponent();
    }

    public void OnNavigatedTo(System.Windows.Navigation.NavigationEventArgs e)
    {
        // Note: WPF Page doesn't have base.OnNavigatedTo
        if (e.ExtraData is IServiceProvider serviceProvider)
        {
            _serviceProvider = serviceProvider;
            _viewModel = new ImportViewModel(serviceProvider);
            this.DataContext = _viewModel;
        }
    }

    private void ImportTypeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // ViewModel binding will handle this automatically
    }

    private async void BrowseFileButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // Use WPF's OpenFileDialog instead of WinUI's FilePicker
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select Import File",
                Filter = "All Supported Files|*.csv;*.1pux;*.json;*.txt;*.vgbackup|Vault Guard backup (*.vgbackup)|*.vgbackup|CSV Files (*.csv)|*.csv|1Password Files (*.1pux)|*.1pux|JSON Files (*.json)|*.json|Text Files (*.txt)|*.txt",
                FilterIndex = 1,
                DefaultExt = ".csv",
                CheckFileExists = true,
                CheckPathExists = true
            };

            var result = dialog.ShowDialog();
            if (result == true && _viewModel != null)
            {
                _viewModel.SelectedFilePath = dialog.FileName;
            }
        }
        catch (Exception ex)
        {
            var errorDialog = new ModernWpf.Controls.ContentDialog
            {
                Title = "File Selection Error",
                Content = $"Failed to open file picker: {ex.Message}",
                CloseButtonText = "OK"
            };

            await errorDialog.ShowAsync();
        }
    }

    private async void ImportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null) return;
        var success = await _viewModel.ImportAsync();
        if (success && _viewModel.IsBackupSelected) BackupPasswordBox.Clear();

        if (success)
        {
            ToastService.Instance.Show(
                $"Import complete — {_viewModel.ImportedItemsCount} item{(_viewModel.ImportedItemsCount == 1 ? "" : "s")} added to vault.",
                ToastType.Success, "Import");
        }
        else
        {
            ToastService.Instance.Show(
                string.IsNullOrEmpty(_viewModel.ImportStatus) ? "Import failed." : _viewModel.ImportStatus,
                ToastType.Error, "Import Error");
        }
    }

    private void BackupPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null) _viewModel.BackupPassword = BackupPasswordBox.Password;
    }

    /// <summary>Asks for a backup password (twice), where to save, then writes the encrypted backup.</summary>
    private async void SaveBackupButton_Click(object sender, RoutedEventArgs e)
    {
        if (_serviceProvider == null) return;
        var first = new PasswordBox { MinWidth = 320, Margin = new Thickness(0, 4, 0, 10) };
        var second = new PasswordBox { MinWidth = 320, Margin = new Thickness(0, 4, 0, 6) };
        var problem = new TextBlock { Foreground = System.Windows.Media.Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
        ModernWpf.Controls.Primitives.ControlHelper.SetPlaceholderText(first, $"At least {VaultGuard.Services.Backup.EncryptedVaultBackup.MinPasswordLength} characters");
        var panel = new StackPanel { MaxWidth = 380 };
        panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
            Text = "Choose a password for this backup. You'll need it to restore the backup, and it can't be recovered, so keep it somewhere safe. It doesn't have to be your master password." });
        panel.Children.Add(new TextBlock { Text = "Backup password", FontWeight = FontWeights.SemiBold });
        panel.Children.Add(first);
        panel.Children.Add(new TextBlock { Text = "Type it again", FontWeight = FontWeights.SemiBold });
        panel.Children.Add(second);
        panel.Children.Add(problem);
        var dialog = new ModernWpf.Controls.ContentDialog
        {
            Title = "Save encrypted backup",
            Content = panel,
            PrimaryButtonText = "Choose where to save…",
            CloseButtonText = "Cancel",
            DefaultButton = ModernWpf.Controls.ContentDialogButton.Primary
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var check = VaultGuard.Services.Backup.EncryptedVaultBackup.CheckPassword(first.Password, second.Password);
            if (check != null) { problem.Text = check; args.Cancel = true; }
        };
        dialog.Opened += (_, _) => first.Focus();
        if (await dialog.ShowAsync() != ModernWpf.Controls.ContentDialogResult.Primary) return;
        var password = first.Password;
        first.Clear(); second.Clear();

        var save = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save encrypted backup",
            FileName = VaultGuard.Services.Backup.EncryptedVaultBackup.SuggestedFileName(DateTime.Now),
            Filter = "Vault Guard backup (*.vgbackup)|*.vgbackup",
            DefaultExt = VaultGuard.Services.Backup.EncryptedVaultBackup.FileExtension
        };
        if (save.ShowDialog() != true) return;

        SaveBackupButton.IsEnabled = false;
        try
        {
            var services = _serviceProvider;
            var reveal = services.GetRequiredService<VaultGuard.Services.Interfaces.IPasswordRevealService>();
            var sessionId = await (services.GetService<VaultGuard.Services.Interfaces.ISecureStorageService>()?.GetAsync("sessionId") ?? Task.FromResult<string?>(null)) ?? "";
            // A context of its own: the opened (decrypted) items must never reach the app's shared context.
            using var scope = services.CreateScope();
            var items = new VaultGuard.Services.PasswordItemService(
                scope.ServiceProvider.GetRequiredService<VaultGuard.DAL.VaultGuardDbContext>(),
                services.GetService<VaultGuard.Services.Security.ICurrentVaultUser>());
            var written = await VaultGuard.Services.Backup.EncryptedVaultBackup.CreateFromVaultAsync(
                items, item => Task.FromResult(reveal.OpenItem(item, sessionId)), password, DateTime.UtcNow);
            await System.IO.File.WriteAllBytesAsync(save.FileName, written.File);
            var note = written.Unreadable > 0 ? $" {written.Unreadable} item{(written.Unreadable == 1 ? "" : "s")} couldn't be opened and were left out." : "";
            ToastService.Instance.Show($"Backed up {written.Items} item{(written.Items == 1 ? "" : "s")} to {System.IO.Path.GetFileName(save.FileName)}.{note}",
                written.Unreadable > 0 ? ToastType.Warning : ToastType.Success, "Backup saved", 7000);
        }
        catch (Exception ex)
        {
            VaultGuard.Services.Logging.AppLogger.Error("Couldn't save the encrypted backup", ex);
            ToastService.Instance.Show($"Couldn't save the backup: {ex.Message}", ToastType.Error, "Backup");
        }
        finally { SaveBackupButton.IsEnabled = true; }
    }

    private void NewImportButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel?.ClearResults();
        if (_viewModel != null)
            _viewModel.SelectedFilePath = string.Empty;
    }

    private void SaveReportButton_Click(object sender, RoutedEventArgs e)
    {
        var text = _viewModel?.BuildReportText();
        if (string.IsNullOrEmpty(text)) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save import report",
            FileName = $"Vault Guard import report {DateTime.Now:yyyy-MM-dd HHmm}.txt",
            Filter = "Text file (*.txt)|*.txt",
            DefaultExt = ".txt"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            System.IO.File.WriteAllText(dialog.FileName, text);
            VaultGuard.WPF.Services.ToastService.Instance.Success("Import report saved.");
        }
        catch (Exception ex)
        {
            VaultGuard.Services.Logging.AppLogger.Error("Couldn't save the import report", ex);
            VaultGuard.WPF.Services.ToastService.Instance.Show($"Couldn't save the report: {ex.Message}", VaultGuard.WPF.Services.ToastType.Error);
        }
    }

    private void ClearResultsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.ClearResults();
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.SelectedFilePath = string.Empty;
            _viewModel.ClearResults();
        }
    }

    private async void ClearDataButton_Click(object sender, RoutedEventArgs e)
    {
        await RunMaintenanceAsync(
            "Clear Vault Data",
            "This permanently deletes all vault items, categories, collections and tags. User accounts are kept. Continue?",
            service => service.ResetDataTablesAsync());
    }

    private async System.Threading.Tasks.Task RunMaintenanceAsync(
        string title,
        string message,
        Func<VaultGuard.Services.Interfaces.IDatabaseResetService,
             System.Threading.Tasks.Task<VaultGuard.Services.Interfaces.DatabaseResetResult>> operation)
    {
        var serviceProvider = _serviceProvider ?? (App.Current as App)?.Services;
        if (serviceProvider == null) return;

        var confirm = new ModernWpf.Controls.ContentDialog
        {
            Title = title,
            Content = message,
            PrimaryButtonText = "Yes, continue",
            CloseButtonText = "Cancel"
        };

        if (await confirm.ShowAsync() != ModernWpf.Controls.ContentDialogResult.Primary)
            return;

        try
        {
            using var scope = serviceProvider.CreateScope();
            var resetService = scope.ServiceProvider
                .GetRequiredService<VaultGuard.Services.Interfaces.IDatabaseResetService>();
            var result = await operation(resetService);

            var resultDialog = new ModernWpf.Controls.ContentDialog
            {
                Title = result.Success ? "Done" : "Completed with errors",
                Content = result.Message,
                CloseButtonText = "OK"
            };
            await resultDialog.ShowAsync();
        }
        catch (Exception ex)
        {
            var errorDialog = new ModernWpf.Controls.ContentDialog
            {
                Title = "Error",
                Content = ex.Message,
                CloseButtonText = "OK"
            };
            await errorDialog.ShowAsync();
        }
    }
}
