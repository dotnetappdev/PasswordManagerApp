using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VaultGuard.Models;
using VaultGuard.Services.Interfaces;
using VaultGuard.Services.Utilities;
using Microsoft.Extensions.DependencyInjection;
using VaultGuard.WPF.Helpers;

namespace VaultGuard.WPF.Dialogs;

public sealed partial class AddPasswordDialog : ModernWpf.Controls.ContentDialog
{
    private readonly IPasswordItemService _passwordItemService;
    private readonly ICategoryInterface _categoryService;
    private readonly IPasskeyService _passkeyService;
    private readonly IAuthService _authService;
    private readonly IPasswordStrengthService _strengthService;
    private readonly IVaultService? _vaultService;
    private readonly IPasswordRevealService? _passwordRevealService;
    private readonly ISecureStorageService? _secureStorage;
    private readonly IServiceProvider _serviceProvider;
    // False while an existing passkey's encrypted notes haven't been decrypted into the form.
    private bool _passkeyNotesLoaded = true;
    private readonly Services.IWindowsHelloService _windowsHello = new Services.WindowsHelloService();
    private PasswordItem? _editingItem;
    private bool _isReadOnly = false;
    private List<CustomField> _customFields = new();
    private string? _brandIconDataUrl;
    private List<string> _knownUsernames = new();
    private static readonly Random _usernameRandom = new();

    public PasswordItem? Result { get; private set; }

    // When set, the saved item is attached to this vault (via its default collection).
    // When null, it falls back to the user's default vault so every item always belongs to a vault.
    public int? TargetVaultId { get; set; }

    public AddPasswordDialog(IServiceProvider serviceProvider, PasswordItem? editingItem = null, bool isReadOnly = false, int? targetVaultId = null)
    {
        this.InitializeComponent();

        // Must be set before LoadData() runs below — LoadData() is "async void" and its vault
        // pre-selection logic can run synchronously (if the vault query completes without truly
        // yielding), finishing before a caller's `{ TargetVaultId = ... }` object initializer would
        // otherwise get a chance to run. Taking it as a constructor parameter avoids that race.
        TargetVaultId = targetVaultId;

        _passwordItemService = serviceProvider.GetRequiredService<IPasswordItemService>();
        _categoryService = serviceProvider.GetRequiredService<ICategoryInterface>();
        _passkeyService = serviceProvider.GetRequiredService<IPasskeyService>();
        _authService = serviceProvider.GetRequiredService<IAuthService>();
        _strengthService = serviceProvider.GetRequiredService<IPasswordStrengthService>();
        _vaultService = serviceProvider.GetService<IVaultService>();
        _passwordRevealService = serviceProvider.GetService<IPasswordRevealService>();
        _secureStorage = serviceProvider.GetService<ISecureStorageService>();
        _serviceProvider = serviceProvider;
        _editingItem = editingItem;
        _isReadOnly = isReadOnly;
        NewAliasButton.Visibility = !isReadOnly && AliasService()?.IsConfigured == true ? Visibility.Visible : Visibility.Collapsed;

        Title = editingItem == null ? "Add Password Item" : "Edit Password Item";
        PrimaryButtonText = editingItem == null ? "Add" : "Save";
        CloseButtonText = "Cancel";

        LoadData();

        if (_editingItem != null)
        {
            PopulateFields();
            LoadCustomFields();
        }
        else
        {
            // Initialize with empty custom fields list
            _customFields = new List<CustomField>();
        }

        RefreshCustomFieldsUI();
        UpdateBrandIconStatus();

        // Apply read-only mode UI changes
        if (_isReadOnly)
        {
            // Primary button becomes Close
            PrimaryButtonText = "Close";

            // Hide all editable textboxes and show text displays where added
            ToggleReadOnlyUI(true);
        }

        // Live password strength meter
        PasswordTextBox.PasswordChanged += (_, _) => UpdateStrengthMeter();
        PasswordDisplayTextBox.TextChanged += (_, _) => UpdateStrengthMeter();
        UpdateStrengthMeter();

        // Ensure the dialog is centered on the main window
        TryConfigureCentering();
    }

    /// <summary>
    /// Recomputes and renders the password strength meter from the shared strength service.
    /// </summary>
    private void UpdateStrengthMeter()
    {
        try
        {
            if (PasswordStrengthPanel == null) return;

            var pwd = PasswordDisplayTextBox.Visibility == Visibility.Visible
                ? PasswordDisplayTextBox.Text
                : PasswordTextBox.Password;

            if (string.IsNullOrEmpty(pwd) || _isReadOnly)
            {
                PasswordStrengthPanel.Visibility = Visibility.Collapsed;
                return;
            }

            var result = _strengthService.Evaluate(pwd);
            PasswordStrengthPanel.Visibility = Visibility.Visible;

            var onBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(result.ColorHex));
            var offBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#333333"));

            int filled = Math.Max(1, result.Score); // 0..4 → always light at least one segment
            StrengthSeg1.Background = filled >= 1 ? onBrush : offBrush;
            StrengthSeg2.Background = filled >= 2 ? onBrush : offBrush;
            StrengthSeg3.Background = filled >= 3 ? onBrush : offBrush;
            StrengthSeg4.Background = filled >= 4 ? onBrush : offBrush;

            StrengthLabel.Text = result.Label;
            StrengthLabel.Foreground = onBrush;
            StrengthCrackTime.Text = $"Crack time: {result.CrackTimeDisplay}";
        }
        catch (Exception ex)
        {
            VaultGuard.Services.Logging.AppLogger.Error($"Failed to update password strength UI", ex);
        }
    }

    private void TryConfigureCentering()
    {
        try
        {
            // Apply modern dialog style if none is set
            if (this.Style == null && Application.Current.Resources.Contains("Modern1PasswordDialogStyle"))
            {
                this.Style = Application.Current.Resources["Modern1PasswordDialogStyle"] as Style;
            }

            // WPF ContentDialog centers automatically
        }
        catch (Exception ex)
        {
            VaultGuard.Services.Logging.AppLogger.Error($"Failed to configure dialog centering", ex);
        }
    }

    private void ToggleReadOnlyUI(bool readOnly)
    {
        // Title
        TitleTextBox.Visibility = readOnly ? Visibility.Collapsed : Visibility.Visible;
        TitleTextDisplay.Visibility = readOnly ? Visibility.Visible : Visibility.Collapsed;
        if (readOnly) TitleTextDisplay.Text = TitleTextBox.Text;

        // Description
        DescriptionTextBox.Visibility = readOnly ? Visibility.Collapsed : Visibility.Visible;
        DescriptionTextDisplay.Visibility = readOnly ? Visibility.Visible : Visibility.Collapsed;
        if (readOnly) DescriptionTextDisplay.Text = DescriptionTextBox.Text;

        // Username
        UsernameTextBox.Visibility = readOnly ? Visibility.Collapsed : Visibility.Visible;
        GenerateUsernameButton.Visibility = readOnly ? Visibility.Collapsed : Visibility.Visible;
        NewAliasButton.Visibility = !readOnly && AliasService()?.IsConfigured == true ? Visibility.Visible : Visibility.Collapsed;
        UsernameTextDisplay.Visibility = readOnly ? Visibility.Visible : Visibility.Collapsed;
        if (readOnly) UsernameTextDisplay.Text = UsernameTextBox.Text;

        // Make the surrounding border look like a label when read-only
        if (this.FindName("UsernameFieldBorder") is Border usernameBorder)
        {
            // Remove the surrounding input-style background and border when read-only so the ReadOnlyField looks like a label
            usernameBorder.Background = readOnly ? null : (Brush)Application.Current.Resources["ModernSurfaceBrush"];
            usernameBorder.BorderThickness = readOnly ? new Thickness(0) : new Thickness(1);
            usernameBorder.BorderBrush = readOnly ? null : (Brush)Application.Current.Resources["ModernBorderBrush"];
        }

        // Password
        PasswordTextBox.Visibility = readOnly ? Visibility.Collapsed : Visibility.Visible;
        PasswordDisplayTextBox.Visibility = readOnly ? Visibility.Collapsed : Visibility.Visible; // keep hidden when in edit
        PasswordTextDisplay.Visibility = readOnly ? Visibility.Visible : Visibility.Collapsed;
        if (readOnly) PasswordTextDisplay.Text = PasswordTextBox.Password == null || PasswordTextBox.Password.Length == 0 ? "" : new string('•', Math.Max(8, PasswordTextBox.Password.Length));

        if (this.FindName("PasswordFieldBorder") is Border passwordBorder)
        {
            passwordBorder.Background = readOnly ? null : (Brush)Application.Current.Resources["ModernSurfaceBrush"];
            passwordBorder.BorderThickness = readOnly ? new Thickness(0) : new Thickness(1);
            passwordBorder.BorderBrush = readOnly ? null : (Brush)Application.Current.Resources["ModernBorderBrush"];
        }

        // URL
        UrlTextBox.Visibility = readOnly ? Visibility.Collapsed : Visibility.Visible;
        UrlTextDisplay.Visibility = readOnly ? Visibility.Visible : Visibility.Collapsed;
        if (readOnly) UrlTextDisplay.Text = UrlTextBox.Text;

        if (this.FindName("UrlFieldBorder") is Border urlBorder)
        {
            urlBorder.Background = readOnly ? null : (Brush)Application.Current.Resources["ModernSurfaceBrush"];
            urlBorder.BorderThickness = readOnly ? new Thickness(0) : new Thickness(1);
            urlBorder.BorderBrush = readOnly ? null : (Brush)Application.Current.Resources["ModernBorderBrush"];
        }

        // Disable or hide editing-related controls
        TypeComboBox.IsEnabled = !readOnly;
        CategoryComboBox.IsEnabled = !readOnly;
        IsFavoriteCheckBox.IsEnabled = !readOnly;

        // Hide buttons used for editing/generation
        TogglePasswordVisibilityButton.Visibility = readOnly ? Visibility.Collapsed : Visibility.Visible;
        // GeneratePasswordButton may not be present in older XAML templates; find safely
        var genObjLocal = this.FindName("GeneratePasswordButton");
        if (genObjLocal is Button genBtnLocal)
        {
            genBtnLocal.Visibility = readOnly ? Visibility.Collapsed : Visibility.Visible;
        }
        AddWebsiteButton.Visibility = readOnly ? Visibility.Collapsed : Visibility.Visible;
        UploadBrandIconButton.Visibility = readOnly ? Visibility.Collapsed : Visibility.Visible;
        RemoveBrandIconButton.Visibility = readOnly || string.IsNullOrWhiteSpace(_brandIconDataUrl) ? Visibility.Collapsed : Visibility.Visible;
        AddMoreLoginButton.Visibility = readOnly ? Visibility.Collapsed : Visibility.Visible;
        AddCustomFieldButton.Visibility = readOnly ? Visibility.Collapsed : Visibility.Visible;
        AddMoreSecureNoteButton.Visibility = readOnly ? Visibility.Collapsed : Visibility.Visible;
        AddLocationButton.Visibility = readOnly ? Visibility.Collapsed : Visibility.Visible;

        // Disable custom fields editing
        // StackPanel doesn't expose IsEnabled in a way we can safely use everywhere in code-behind
        try
        {
            foreach (var child in CustomFieldsContainer.Children)
            {
                if (child is Control ctl)
                {
                    ctl.IsEnabled = !readOnly;
                }
            }
        }
        catch (Exception ex)
        {
            VaultGuard.Services.Logging.AppLogger.Error($"Failed to toggle read-only state on custom fields", ex);
        }

        // Safely show/hide the generate button if it's present in the template/XAML
        var genBtnObj = this.FindName("GeneratePasswordButton");
        if (genBtnObj is Button genBtn)
        {
            genBtn.Visibility = readOnly ? Visibility.Collapsed : Visibility.Visible;
        }

    }


    // Method to set initial item type from the selection dialog
    public void SetInitialItemType(ItemType itemType, string? categoryName = null)
    {
        // Set the type combo box selection
        TypeComboBox.SelectedIndex = (int)itemType - 1;

        // Update the title based on category name
        if (!string.IsNullOrEmpty(categoryName))
        {
            Title = $"Add {categoryName}";
        }

        // Show the appropriate fields panel
        // Note: TypeComboBox_SelectionChanged doesn't use the SelectionChangedEventArgs parameter,
        // it only checks TypeComboBox.SelectedIndex. Passing null! is safe here as the parameter is unused.
        TypeComboBox_SelectionChanged(TypeComboBox, null!);

        // Handle special category-based forms
        if (!string.IsNullOrEmpty(categoryName))
        {
            // If the category is "Identity"/"Identities" we prefer using the Login fields layout
            if (categoryName.Contains("Identit", StringComparison.OrdinalIgnoreCase))
            {
                // Show login fields instead of identity-specific layout
                LoginFieldsPanel.Visibility = Visibility.Visible;
                SecureNoteFieldsPanel.Visibility = Visibility.Collapsed;
                IdentityFieldsPanel.Visibility = Visibility.Collapsed;
            }
            else if (categoryName.Contains("API", StringComparison.OrdinalIgnoreCase) && itemType == ItemType.SecureNote)
            {
                SecureNoteFieldsPanel.Visibility = Visibility.Collapsed;
                APICredentialsFieldsPanel.Visibility = Visibility.Visible;
            }
            else if (categoryName.Contains("Identit") && itemType == ItemType.SecureNote)
            {
                // Fallback to previous behavior
                SecureNoteFieldsPanel.Visibility = Visibility.Collapsed;
                IdentityFieldsPanel.Visibility = Visibility.Visible;
            }
        }
    }

    private async void LoadData()
    {
        try
        {
            var textBrush = Application.Current.Resources.Contains("ModernTextPrimaryBrush")
                ? (System.Windows.Media.Brush)Application.Current.Resources["ModernTextPrimaryBrush"]
                : System.Windows.Media.Brushes.White;

            // The Category dropdown is a TYPE selector, not a DB-category browser.
            // GetAllAsync() returns every row the seeder ever inserted (24+) and can
            // also contain duplicates if the seeder ran more than once.
            // We always use the fixed 6-item list that mirrors the navigation sidebar.
            CategoryComboBox.Items.Clear();
            foreach (var category in GetDefaultCategories())
            {
                CategoryComboBox.Items.Add(new ComboBoxItem
                {
                    Content = $"{category.Icon} {category.Name}".Trim(),
                    Tag = category,
                    Foreground = textBrush
                });
            }


            await LoadVaultsAsync();
            await LoadKnownUsernamesAsync();

            // GeneratePasswordButton may not have an x:Name in XAML (older markup). Find safely and apply visibility based on current read-only state.
            var genBtnObj = this.FindName("GeneratePasswordButton");
            if (genBtnObj is Button genBtn)
            {
                genBtn.Visibility = _isReadOnly ? Visibility.Collapsed : Visibility.Visible;
            }

            // If LoadData completed after construction and we have an editing item,
            // ensure fields are populated and read-only UI is applied so display TextBlocks show values.
            try
            {
                if (_editingItem != null)
                {
                    // Populate fields again in case LoadData filled combo boxes used by selection logic
                    PopulateFields();
                    LoadCustomFields();
                    RefreshCustomFieldsUI();

                    if (_isReadOnly)
                    {
                        ToggleReadOnlyUI(true);
                    }
                }
            }
            catch (Exception innerEx)
            {
                VaultGuard.Services.Logging.AppLogger.Debug($"Failed to refresh fields after LoadData: {innerEx.Message}");
            }
        }
        catch (Exception ex)
        {
            VaultGuard.Services.Logging.AppLogger.Error($"Failed to load dialog data", ex);
        }
    }

    private async Task LoadVaultsAsync()
    {
        if (_vaultService == null) { VaultPickerPanel.Visibility = Visibility.Collapsed; return; }
        try
        {
            var vaults = await _vaultService.GetAllAsync();

            // No vaults yet — don't force the user to pick one; just hide the field
            // and save without a vault assignment.
            if (vaults.Count == 0)
            {
                VaultPickerPanel.Visibility = Visibility.Collapsed;
                return;
            }

            VaultComboBox.ItemsSource = vaults;

            int? selectedVaultId = TargetVaultId;

            if (_editingItem != null && _editingItem.CollectionId.HasValue)
            {
                foreach (var v in vaults)
                {
                    var defaultCollectionId = await _vaultService.GetDefaultCollectionIdAsync(v.Id);
                    if (defaultCollectionId == _editingItem.CollectionId)
                    {
                        selectedVaultId = v.Id;
                        break;
                    }
                }
            }

            if (!selectedVaultId.HasValue)
                selectedVaultId = (await _vaultService.GetDefaultVaultAsync())?.Id;

            VaultComboBox.SelectedItem = vaults.FirstOrDefault(v => v.Id == selectedVaultId) ?? vaults.FirstOrDefault();

            // Already know which vault this item belongs to (came in pre-selected from the vault the
            // user was viewing) — no need to make them confirm it again. Only show the picker when
            // we genuinely don't know, so the user can choose.
            VaultPickerPanel.Visibility = TargetVaultId.HasValue && _editingItem == null
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
        catch (Exception ex)
        {
            VaultGuard.Services.Logging.AppLogger.Error($"Failed to load vaults", ex);
        }
    }

    // Collects every distinct username/email already used across the vault, so the field can
    // suggest reusing one instead of forcing the user to retype it (or look it up elsewhere).
    private async Task LoadKnownUsernamesAsync()
    {
        try
        {
            var items = await _passwordItemService.GetAllAsync();
            _knownUsernames = items
                .Select(i => i.Username)
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Select(u => u!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(u => u, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            VaultGuard.Services.Logging.AppLogger.Error($"Failed to load known usernames", ex);
        }
    }

    private void UsernameTextBox_TextChanged(ModernWpf.Controls.AutoSuggestBox sender, ModernWpf.Controls.AutoSuggestBoxTextChangedEventArgs args)
    {
        try
        {
            if (args.Reason != ModernWpf.Controls.AutoSuggestionBoxTextChangeReason.UserInput) return;

            var query = sender.Text ?? string.Empty;
            sender.ItemsSource = string.IsNullOrEmpty(query)
                ? _knownUsernames
                : _knownUsernames.Where(u => u.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Error($"Failed to filter username suggestions", ex); }
    }

    private void UsernameTextBox_SuggestionChosen(ModernWpf.Controls.AutoSuggestBox sender, ModernWpf.Controls.AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is string chosen)
            sender.Text = chosen;
    }

    // Reddit-style random handle (adjective + noun + a few digits) for users who don't want
    // their real email/name attached to an account.
    private static readonly string[] _usernameAdjectives =
    {
        "Quiet", "Brave", "Lucky", "Mighty", "Silent", "Clever", "Swift", "Bold", "Calm", "Bright",
        "Wild", "Cosmic", "Frosty", "Golden", "Hidden", "Rogue", "Solar", "Lunar", "Crimson", "Electric"
    };
    private static readonly string[] _usernameNouns =
    {
        "Falcon", "Panther", "Otter", "Wolf", "Raven", "Tiger", "Comet", "Badger", "Phoenix", "Cobra",
        "Hawk", "Yeti", "Dragon", "Sparrow", "Wizard", "Knight", "Nomad", "Pilot", "Ranger", "Voyager"
    };

    private string GenerateRedditStyleUsername()
    {
        var adjective = _usernameAdjectives[_usernameRandom.Next(_usernameAdjectives.Length)];
        var noun = _usernameNouns[_usernameRandom.Next(_usernameNouns.Length)];
        var number = _usernameRandom.Next(0, 9999).ToString("D2");
        return $"{adjective}{noun}{number}";
    }

    private async Task<string> GetSessionIdAsync()
    {
        try { return (_secureStorage != null ? await _secureStorage.GetAsync("sessionId") : null) ?? string.Empty; }
        catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Warning("Couldn't read sessionId", ex); return string.Empty; }
    }

    private async Task LoadDecryptedPasswordAsync(LoginItem loginItem) => await LoadSecretsForEditAsync();

    /// <summary>
    /// Decrypts the item being edited (all secret fields) and fills any secret inputs that are still empty —
    /// never clobbering something the user typed while decryption was running.
    /// </summary>
    private async Task LoadSecretsForEditAsync()
    {
        if (_editingItem == null || _passwordRevealService == null) return;
        try
        {
            _passwordRevealService.OpenItem(_editingItem, await GetSessionIdAsync());
            if (_editingItem.LoginItem?.Password is { Length: > 0 } pw && string.IsNullOrEmpty(PasswordTextBox.Password))
                PasswordTextBox.Password = pw;
            if (_editingItem.CreditCardItem is { } cc)
            {
                if (!string.IsNullOrEmpty(cc.CardNumber) && string.IsNullOrEmpty(CardNumberTextBox.Text)) CardNumberTextBox.Text = cc.CardNumber;
                if (!string.IsNullOrEmpty(cc.CVV) && string.IsNullOrEmpty(CVVTextBox.Text)) CVVTextBox.Text = cc.CVV;
            }
            if (_editingItem.PasskeyItem?.Notes is { Length: > 0 } notes && string.IsNullOrEmpty(PasskeyNotesTextBox.Text))
            {
                PasskeyNotesTextBox.Text = notes;
                _passkeyNotesLoaded = true;
            }
            // Authenticator secret and password-type custom fields are encrypted too.
            if (TotpHelper.GetSecret(_editingItem) is { Length: > 0 } totp && string.IsNullOrEmpty(TotpSecretTextBox.Text))
                TotpSecretTextBox.Text = totp;
            RefreshCustomFieldsUI();
        }
        catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Error("Failed to decrypt item for editing", ex); }
    }

    private async Task LoadPasskeyNotesAsync(PasskeyItem pk)
    {
        try
        {
            await PasskeySecrets.HydrateAsync(pk, _serviceProvider);
            if (pk.Notes != null)
            {
                if (string.IsNullOrEmpty(PasskeyNotesTextBox.Text)) PasskeyNotesTextBox.Text = pk.Notes;
                _passkeyNotesLoaded = true;
            }
        }
        catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Error("Failed to decrypt passkey notes", ex); }
    }

    private VaultGuard.Services.Aliases.EmailAliasService? AliasService() =>
        _serviceProvider.GetService(typeof(VaultGuard.Services.Interfaces.IAppSettingsService)) is VaultGuard.Services.Interfaces.IAppSettingsService st
            ? new VaultGuard.Services.Aliases.EmailAliasService(st) : null;

    /// <summary>Fills the username with a fresh SimpleLogin / addy.io alias, noted with this item's site.</summary>
    private async void NewAliasButton_Click(object sender, RoutedEventArgs e)
    {
        var svc = AliasService();
        if (svc == null) return;
        string? site = UrlTextBox.Text?.Trim();
        if (!string.IsNullOrEmpty(site))
            site = Uri.TryCreate(site.Contains("://") ? site : "https://" + site, UriKind.Absolute, out var u) ? u.Host : site;
        if (string.IsNullOrEmpty(site)) site = TitleTextBox.Text?.Trim();
        NewAliasButton.IsEnabled = false;
        try
        {
            var r = await svc.CreateAsync(string.IsNullOrEmpty(site) ? null : site);
            if (r.Success) UsernameTextBox.Text = r.Email;
            else MessageBox.Show(r.Error ?? "Couldn't create an alias.", "Email alias", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { NewAliasButton.IsEnabled = true; }
    }

    private void GenerateUsernameButton_Click(object sender, RoutedEventArgs e)
    {
        UsernameTextBox.Text = GenerateRedditStyleUsername();
    }

    private void PopulateFields()
    {
        if (_editingItem == null) return;

        TitleTextBox.Text = _editingItem.Title;
        DescriptionTextBox.Text = _editingItem.Description ?? string.Empty;
        TypeComboBox.SelectedIndex = (int)_editingItem.Type - 1;
        IsFavoriteCheckBox.IsChecked = _editingItem.IsFavorite;

        // Set login-specific fields if applicable
        if (_editingItem.LoginItem != null)
        {
            UsernameTextBox.Text = _editingItem.LoginItem.Username;
            PasswordTextBox.Password = _editingItem.LoginItem.Password ?? string.Empty;
            UrlTextBox.Text = _editingItem.LoginItem.WebsiteUrl ?? string.Empty;
            // LoginItem.Password isn't persisted, so on a loaded item it's empty — decrypt the stored
            // password so the edit form shows (and re-saves) the real value.
            if (string.IsNullOrEmpty(_editingItem.LoginItem.Password))
                _ = LoadDecryptedPasswordAsync(_editingItem.LoginItem);
        }

        // Authenticator (TOTP) secret stored on the item
        TotpSecretTextBox.Text = TotpHelper.GetSecret(_editingItem) ?? string.Empty;
        // Secrets (password, card, TOTP, password-type custom fields…) are stored encrypted: decrypt them and
        // fill any of these inputs that are still empty.
        _ = LoadSecretsForEditAsync();

        // Protected-note flag
        ProtectNoteCheckBox.IsChecked = ProtectedItemHelper.IsProtected(_editingItem);

        // Set passkey-specific fields if applicable
        if (_editingItem.PasskeyItem != null)
        {
            PasskeyWebsiteTextBox.Text = _editingItem.PasskeyItem.Website ?? string.Empty;
            PasskeyUrlTextBox.Text = _editingItem.PasskeyItem.WebsiteUrl ?? string.Empty;
            PasskeyUsernameTextBox.Text = _editingItem.PasskeyItem.Username ?? string.Empty;
            PasskeyDisplayNameTextBox.Text = _editingItem.PasskeyItem.DisplayName ?? string.Empty;
            PasskeyDeviceTypeTextBox.Text = _editingItem.PasskeyItem.DeviceType ?? string.Empty;
            PasskeyRequiresVerificationCheckBox.IsChecked = _editingItem.PasskeyItem.RequiresUserVerification;
            PasskeyIsBackedUpCheckBox.IsChecked = _editingItem.PasskeyItem.IsBackedUp;
            PasskeyNotesTextBox.Text = _editingItem.PasskeyItem.Notes ?? string.Empty;
            if (string.IsNullOrEmpty(_editingItem.PasskeyItem.Notes) && !string.IsNullOrEmpty(_editingItem.PasskeyItem.EncryptedNotes))
            {
                _passkeyNotesLoaded = false;
                _ = LoadPasskeyNotesAsync(_editingItem.PasskeyItem);
            }
        }

        // Set credit card-specific fields if applicable
        if (_editingItem.CreditCardItem != null)
        {
            CardholderNameTextBox.Text = _editingItem.CreditCardItem.CardholderName ?? string.Empty;
            CardNumberTextBox.Text = _editingItem.CreditCardItem.CardNumber ?? string.Empty;
            CVVTextBox.Text = _editingItem.CreditCardItem.CVV ?? string.Empty;
            // Card number / CVV are stored encrypted — fill them in once decrypted.
            if (string.IsNullOrEmpty(_editingItem.CreditCardItem.CardNumber)) _ = LoadSecretsForEditAsync();
            ExpiryDateTextBox.Text = _editingItem.CreditCardItem.ExpiryDate ?? string.Empty;
            ValidFromTextBox.Text = _editingItem.CreditCardItem.ValidFrom ?? string.Empty;
            CreditCardNotesTextBox.Text = _editingItem.CreditCardItem.Notes ?? string.Empty;

            var cardTypeName = _editingItem.CreditCardItem.CardType.ToString();
            foreach (var obj in CardTypeComboBox.Items)
            {
                if (obj is ComboBoxItem cbi && string.Equals(cbi.Content?.ToString(), cardTypeName, StringComparison.OrdinalIgnoreCase))
                {
                    CardTypeComboBox.SelectedItem = cbi;
                    break;
                }
            }
        }

        // For generic 1Password-style types, populate the GenericFieldsContainer from CustomFields
        if (IsGenericType(_editingItem.Type))
        {
            GenericTypeFieldsPanel.Visibility = Visibility.Visible;
            PopulateGenericFieldsContainer(_editingItem.Type);
        }

        // If this item belongs to an "Identity" category (but isn't itself an Identity-typed
        // item, which now uses the generic CustomFields panel above), prefer the login-style layout
        try
        {
            var catName = _editingItem.Category?.Name ?? string.Empty;
            if (_editingItem.Type != ItemType.Identity &&
                !string.IsNullOrEmpty(catName) && catName.IndexOf("Identity", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                // Show login fields and hide other type-specific panels so Identity acts like a filtered Login form
                LoginFieldsPanel.Visibility = Visibility.Visible;
                CreditCardFieldsPanel.Visibility = Visibility.Collapsed;
                SecureNoteFieldsPanel.Visibility = Visibility.Collapsed;
                PasskeyFieldsPanel.Visibility = Visibility.Collapsed;
                IdentityFieldsPanel.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            VaultGuard.Services.Logging.AppLogger.Error($"Failed to apply Identity category layout", ex);
        }

        // Select category
        if (_editingItem.CategoryId.HasValue)
        {
            // The picker's Ids are fixed (1-6), not database Ids: match on the stored category's name first.
            var storedKey = CategoryKey(_editingItem.Category?.Name);
            int byName = -1, byId = -1;
            for (int i = 0; i < CategoryComboBox.Items.Count; i++)
            {
                if (CategoryComboBox.Items[i] is not ComboBoxItem item || item.Tag is not Category cat) continue;
                if (byName < 0 && storedKey.Length > 0 && CategoryKey(cat.Name) == storedKey) byName = i;
                if (byId < 0 && cat.Id == _editingItem.CategoryId) byId = i;
            }
            if (byName >= 0 || byId >= 0) CategoryComboBox.SelectedIndex = byName >= 0 ? byName : byId;
        }



        // If in read-only mode, populate the display TextBlocks
        if (_isReadOnly)
        {
            TitleTextDisplay.Text = TitleTextBox.Text;
            TitleTextDisplay.CopyText = TitleTextBox.Text;

            DescriptionTextDisplay.Text = DescriptionTextBox.Text;
            DescriptionTextDisplay.CopyText = DescriptionTextBox.Text;

            UsernameTextDisplay.Text = UsernameTextBox.Text;
            UsernameTextDisplay.CopyText = UsernameTextBox.Text;

            PasswordTextDisplay.Text = PasswordTextBox.Password == null || PasswordTextBox.Password.Length == 0 ? "" : new string('•', Math.Max(8, PasswordTextBox.Password.Length));
            PasswordTextDisplay.CopyText = PasswordTextBox.Password;

            UrlTextDisplay.Text = UrlTextBox.Text;
            UrlTextDisplay.CopyText = UrlTextBox.Text;

            ToggleReadOnlyUI(true);
        }
    }

    private void TypeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TypeComboBox.SelectedIndex < 0) return;

        var selectedType = (ItemType)(TypeComboBox.SelectedIndex + 1);

        // Show/hide legacy fields panels
        LoginFieldsPanel.Visibility          = selectedType is ItemType.Login or ItemType.Password ? Visibility.Visible : Visibility.Collapsed;
        CreditCardFieldsPanel.Visibility     = selectedType == ItemType.CreditCard  ? Visibility.Visible : Visibility.Collapsed;
        SecureNoteFieldsPanel.Visibility     = selectedType == ItemType.SecureNote  ? Visibility.Visible : Visibility.Collapsed;
        WiFiFieldsPanel.Visibility           = selectedType == ItemType.WiFi        ? Visibility.Visible : Visibility.Collapsed;
        PasskeyFieldsPanel.Visibility        = selectedType == ItemType.Passkey     ? Visibility.Visible : Visibility.Collapsed;
        IdentityFieldsPanel.Visibility       = Visibility.Collapsed; // superseded by the generic CustomFields-backed panel below
        APICredentialsFieldsPanel.Visibility = Visibility.Collapsed;
        GenericTypeFieldsPanel.Visibility    = Visibility.Collapsed;

        // API Credentials legacy panel
        if (selectedType == ItemType.SecureNote &&
            CategoryComboBox.SelectedItem is ComboBoxItem catItem && catItem.Tag is Category cat2 &&
            cat2.Name.Contains("API", StringComparison.OrdinalIgnoreCase))
        {
            SecureNoteFieldsPanel.Visibility     = Visibility.Collapsed;
            APICredentialsFieldsPanel.Visibility = Visibility.Visible;
        }

        // New 1Password-style generic types
        if (IsGenericType(selectedType))
        {
            GenericTypeFieldsPanel.Visibility = Visibility.Visible;
            PopulateGenericFieldsContainer(selectedType);
        }
    }

    private static bool IsGenericType(ItemType t) => t switch
    {
        ItemType.SshKey or ItemType.BankAccount or ItemType.Database or
        ItemType.DriversLicense or ItemType.EmailAccount or ItemType.MedicalRecord or
        ItemType.Membership or ItemType.OutdoorLicense or ItemType.Passport or
        ItemType.RewardsProgram or ItemType.Server or ItemType.SocialSecurityNumber or
        ItemType.SoftwareLicense or ItemType.WirelessRouter or ItemType.CryptoWallet or
        ItemType.Document or ItemType.ApiCredentials or ItemType.Identity => true,
        _ => false
    };

    private record FieldDef(string Name, string Placeholder = "", bool IsProtected = false, bool IsPaired = false, string[]? Choices = null);

    private static IReadOnlyList<FieldDef> GetFieldDefs(ItemType type) => type switch
    {
        ItemType.SshKey => [
            new("Private Key", "Paste your private key", IsProtected: true),
            new("Public Key",  "Paste your public key"),
            new("Filename",    "e.g. id_rsa"),
            new("Key Type",    "e.g. RSA, Ed25519"),
        ],
        ItemType.ApiCredentials => [
            new("Username",   "API username or key ID"),
            new("Credential", "API key or token", IsProtected: true),
            new("Type",       "e.g. Bearer, Basic"),
            new("Filename",   "Config file or alias"),
        ],
        ItemType.BankAccount => [
            new("Bank Name",       "e.g. Chase, Wells Fargo"),
            new("Account Type",    "e.g. Checking, Savings"),
            new("Routing Number",  "9-digit routing number"),
            new("Account Number",  "Your account number", IsProtected: true),
            new("SWIFT / BIC",     "International bank code"),
            new("IBAN",            "International account number"),
            new("PIN",             "ATM or phone PIN", IsProtected: true),
        ],
        ItemType.CryptoWallet => [
            new("Wallet Address", "Public wallet address"),
            new("Private Key",    "Private key or WIF", IsProtected: true),
            new("Seed Phrase",    "12 or 24 recovery words", IsProtected: true),
            new("Coin / Network", "e.g. Bitcoin, Ethereum"),
        ],
        ItemType.Database => [
            new("Type",               "e.g. PostgreSQL, MySQL"),
            new("Server",             "Host or IP address"),
            new("Port",               "e.g. 5432, 3306"),
            new("Database",           "Database name"),
            new("Username",           "DB username"),
            new("Password",           "DB password", IsProtected: true),
            new("Alias",              "Friendly connection name"),
            new("Connection Options", "Extra connection string params"),
        ],
        ItemType.DriversLicense => [
            new("Full Name",      "Name on license"),
            new("License Number", "License number"),
            new("License Class",  "e.g. Class C, CDL"),
            new("Date of Birth",  "MM/DD/YYYY"),
            new("Expiry Date",    "MM/DD/YYYY"),
            new("State / Province", "Issuing state or province"),
            new("Country",        "Issuing country"),
            new("Address",        "Address on license"),
        ],
        ItemType.EmailAccount => [
            new("Username",      "Email address"),
            new("Password",      "Account password", IsProtected: true),
            new("IMAP Server",   "e.g. imap.gmail.com"),
            new("IMAP Port",     "e.g. 993"),
            new("SMTP Server",   "e.g. smtp.gmail.com"),
            new("SMTP Port",     "e.g. 587"),
        ],
        ItemType.MedicalRecord => [
            new("Healthcare Provider", "Doctor or hospital name"),
            new("Patient",             "Patient name"),
            new("Date",                "Date of visit (MM/DD/YYYY)"),
            new("Location",            "Clinic or hospital address"),
            new("Reason for Visit",    "Brief description"),
            new("Medication",          "Medications prescribed"),
        ],
        ItemType.Membership => [
            new("Organization",    "Organization name"),
            new("Member Name",     "Name on membership"),
            new("Member ID",       "Membership ID or number"),
            new("Telephone",       "Customer service phone"),
            new("Member Since",    "Start date (MM/DD/YYYY)"),
            new("Expiry Date",     "Expiry date (MM/DD/YYYY)"),
            new("Membership URL",  "Member portal URL"),
        ],
        ItemType.OutdoorLicense => [
            new("Full Name",         "Name on license"),
            new("License Number",    "License number"),
            new("Valid From",        "Start date (MM/DD/YYYY)"),
            new("Expires",           "Expiry date (MM/DD/YYYY)"),
            new("Approved Wildlife", "Permitted species or activity"),
            new("Maximum Quota",     "Bag or catch limit"),
            new("State / Province",  "Issuing state or province"),
            new("Country",           "Issuing country"),
        ],
        ItemType.Passport => [
            new("Full Name",       "Name as on passport"),
            new("Passport Number", "Passport number"),
            new("Nationality",     "Nationality"),
            new("Date of Birth",   "MM/DD/YYYY"),
            new("Issuing Country", "Country of issue"),
            new("Issue Date",      "MM/DD/YYYY"),
            new("Expiry Date",     "MM/DD/YYYY"),
            new("Place of Birth",  "City and country"),
            new("Gender",          "As shown on passport"),
        ],
        ItemType.RewardsProgram => [
            new("Company Name",    "Airline, hotel, or retailer"),
            new("Member Name",     "Name on account"),
            new("Member ID",       "Rewards or frequent-flyer number"),
            new("PIN",             "Account PIN", IsProtected: true),
            new("Member Since",    "MM/DD/YYYY"),
            new("Customer Service","Support phone number"),
            new("Redemption URL",  "Portal to redeem rewards"),
        ],
        ItemType.Server => [
            new("Server Address", "Host, IP, or URL"),
            new("Port",           "e.g. 22, 443"),
            new("Username",       "Login username"),
            new("Password",       "Login password", IsProtected: true),
            new("Notes",          "Additional connection notes"),
        ],
        ItemType.SocialSecurityNumber => [
            new("Name",               "Full legal name"),
            new("Social Security No.", "XXX-XX-XXXX", IsProtected: true),
        ],
        ItemType.SoftwareLicense => [
            new("License Key",   "Activation key", IsProtected: true),
            new("Licensed To",   "Name or company"),
            new("Email",         "Registration email"),
            new("Company",       "Publisher company"),
            new("Version",       "Licensed version"),
            new("Expiry Date",   "License expiry (MM/DD/YYYY)"),
            new("Download Link", "Download page URL"),
            new("Support URL",   "Support or product URL"),
        ],
        ItemType.Identity => [
            new("First Name",        "First name"),
            new("Initial",           "M."),
            new("Last Name",         "Last name"),
            new("Gender",            "Gender"),
            new("Birth Date",        "MM/DD/YYYY"),
            new("Occupation",        "Occupation"),
            new("Company",           "Company name"),
            new("Department",        "Department"),
            new("Job Title",         "Job title"),
            new("Address",           "Street, City/Town, State/Province, ZIP/Postal Code, Country"),
            new("Home Phone",        "Home phone number"),
            new("Cell Phone",        "Cell phone number"),
            new("Business Phone",    "Business phone number"),
            new("Username",          "Internet username"),
            new("Reminder Question", "Password reminder question"),
            new("Reminder Answer",   "Password reminder answer"),
            new("Email",             "Email address"),
        ],
        ItemType.WirelessRouter => [
            new("Base Station Name",         "Router or access point name"),
            new("Base Station Password",     "Admin password", IsProtected: true),
            new("Server / IP Address",       "Router IP address"),
            new("AirPort ID",                "Router hardware (MAC) address"),
            new("Network Name",              "Wi-Fi SSID"),
            new("Wireless Security",         "e.g. WPA2, WPA3", Choices: [
                "WPA3", "WPA2", "WPA2/WPA3 Mixed", "WPA", "WEP", "None / Open",
                "2.4 GHz", "5 GHz", "6 GHz", "2.4 GHz + 5 GHz", "2.4 GHz + 5 GHz + 6 GHz",
            ]),
            new("Wireless Network Password", "Wi-Fi password", IsProtected: true),
            new("Attached Storage Password", "NAS or USB share password", IsProtected: true),
        ],
        ItemType.Document => [
            new("Document Type",  "e.g. Insurance, Certificate"),
            new("Reference No.",  "Document number or reference"),
            new("Issued By",      "Issuing authority or company"),
            new("Issue Date",     "MM/DD/YYYY"),
            new("Expiry Date",    "MM/DD/YYYY"),
        ],
        _ => []
    };

    private void PopulateGenericFieldsContainer(ItemType selectedType)
    {
        GenericFieldsContainer.Children.Clear();

        var defs = GetFieldDefs(selectedType);
        if (defs.Count == 0) return;

        GenericTypeHeader.Text = GetGenericTypeHeader(selectedType);

        // Retrieve existing custom field values (for edit mode)
        var existingValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (_editingItem != null)
        {
            foreach (var cf in _editingItem.CustomFields ?? [])
                existingValues[cf.Name] = cf.Value;
        }

        // Render fields: emit pairs side-by-side, singles full-width
        int i = 0;
        while (i < defs.Count)
        {
            var a = defs[i];
            var b = (i + 1 < defs.Count) ? defs[i + 1] : null;

            // Use 2-col row when both items are available and neither is a large protected field
            bool usePair = b != null && !a.IsProtected && !b.IsProtected;

            if (usePair)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 12) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var leftControl = BuildFieldControl(a, existingValues);
                var rightControl = BuildFieldControl(b!, existingValues);

                Grid.SetColumn(leftControl, 0);
                Grid.SetColumn(rightControl, 2);
                row.Children.Add(leftControl);
                row.Children.Add(rightControl);
                GenericFieldsContainer.Children.Add(row);
                i += 2;
            }
            else
            {
                var ctrl = BuildFieldControl(a, existingValues);
                (ctrl as FrameworkElement)!.Margin = new Thickness(0, 0, 0, 12);
                GenericFieldsContainer.Children.Add(ctrl);
                i++;
            }
        }
    }

    private UIElement BuildFieldControl(FieldDef def, Dictionary<string, string> values)
    {
        var panel = new StackPanel();
        var label = new TextBlock
        {
            Text = def.Name,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "ModernTextSecondaryBrush");
        panel.Children.Add(label);

        var border = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Height = 40 };
        border.SetResourceReference(Border.BackgroundProperty, "ModernSurfaceBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "ModernBorderBrush");

        values.TryGetValue(def.Name, out var existing);

        if (def.IsProtected)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var pb = new PasswordBox
            {
                Password = existing ?? "",
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(12, 0, 0, 0),
                FontSize = 14,
                VerticalContentAlignment = VerticalAlignment.Center,
                Tag = def.Name
            };
            var showTb = new TextBox
            {
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(12, 0, 0, 0),
                FontSize = 14,
                VerticalContentAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Text = existing ?? "",
                Tag = "reveal:" + def.Name
            };

            var eyeBtn = new Button
            {
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 6, 8, 6),
                VerticalAlignment = VerticalAlignment.Center,
                Content = new TextBlock { Text = "", FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"), FontSize = 14 }
            };
            eyeBtn.SetResourceReference(Button.ForegroundProperty, "ModernTextSecondaryBrush");
            eyeBtn.Click += (_, _) =>
            {
                if (pb.Visibility == Visibility.Visible)
                {
                    showTb.Text = pb.Password;
                    pb.Visibility = Visibility.Collapsed;
                    showTb.Visibility = Visibility.Visible;
                }
                else
                {
                    pb.Password = showTb.Text;
                    showTb.Visibility = Visibility.Collapsed;
                    pb.Visibility = Visibility.Visible;
                }
            };

            Grid.SetColumn(showTb, 0);
            Grid.SetColumn(pb, 0);
            Grid.SetColumn(eyeBtn, 1);
            grid.Children.Add(pb);
            grid.Children.Add(showTb);
            grid.Children.Add(eyeBtn);
            border.Child = grid;
        }
        else if (def.Choices is { Length: > 0 })
        {
            // Editable combo box: pick a preset (security type, Wi-Fi band, etc.) or type a custom value.
            var cb = new ComboBox
            {
                IsEditable = true,
                Text = existing ?? "",
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 0, 8, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = 14,
                Tag = def.Name
            };
            foreach (var choice in def.Choices)
                cb.Items.Add(choice);
            border.Child = cb;
        }
        else
        {
            var tb = new TextBox
            {
                Text = existing ?? "",
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(12, 0, 12, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = 14,
                Tag = def.Name
            };

            border.Child = tb;
        }

        panel.Children.Add(border);
        return panel;
    }

    private static string GetGenericTypeHeader(ItemType type) => type switch
    {
        ItemType.SshKey              => "SSH Key Details",
        ItemType.ApiCredentials      => "API Credential Details",
        ItemType.BankAccount         => "Bank Account Details",
        ItemType.CryptoWallet        => "Crypto Wallet Details",
        ItemType.Database            => "Database Details",
        ItemType.DriversLicense      => "Driver License Details",
        ItemType.EmailAccount        => "Email Account Details",
        ItemType.MedicalRecord       => "Medical Record Details",
        ItemType.Membership          => "Membership Details",
        ItemType.OutdoorLicense      => "Outdoor License Details",
        ItemType.Passport            => "Passport Details",
        ItemType.RewardsProgram      => "Rewards Program Details",
        ItemType.Server              => "Server Details",
        ItemType.SocialSecurityNumber=> "Social Security Details",
        ItemType.SoftwareLicense     => "Software License Details",
        ItemType.WirelessRouter      => "Wireless Router Details",
        ItemType.Document            => "Document Details",
        ItemType.Identity            => "Identity Details",
        _                            => "Details"
    };

    private void GeneratePasswordButton_Click(object sender, RoutedEventArgs e)
    {
        if (InlinePasswordGeneratorPanel.Visibility == Visibility.Visible)
        {
            InlinePasswordGeneratorPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            InlinePasswordGeneratorPanel.Visibility = Visibility.Visible;
            GenerateNewPassword();
        }
    }

    private void PasswordOption_Changed(object sender, RoutedEventArgs e)
    {
        if (InlinePasswordGeneratorPanel?.Visibility == Visibility.Visible)
            GenerateNewPassword();
    }

    private void TogglePasswordVisibility_Click(object sender, RoutedEventArgs e)
    {
        if (PasswordTextBox.Visibility == Visibility.Visible)
        {
            PasswordTextBox.Visibility = Visibility.Collapsed;
            PasswordDisplayTextBox.Visibility = Visibility.Visible;
            PasswordDisplayTextBox.Text = PasswordTextBox.Password;
            if (TogglePasswordVisibilityButton.Content is TextBlock tb1)
                tb1.Text = ""; // EyeHide
        }
        else
        {
            PasswordTextBox.Visibility = Visibility.Visible;
            PasswordDisplayTextBox.Visibility = Visibility.Collapsed;
            if (TogglePasswordVisibilityButton.Content is TextBlock tb2)
                tb2.Text = ""; // Eye
        }
    }

    private async void ContentDialog_PrimaryButtonClick(ModernWpf.Controls.ContentDialog sender, ModernWpf.Controls.ContentDialogButtonClickEventArgs args)
    {
        // If read-only, just close
        if (_isReadOnly)
        {
            args.Cancel = false; // allow close
            return;
        }

        args.Cancel = true; // Prevent immediate close for save flow

        try
        {
            // Clear any previous error messages
            ErrorMessageBorder.Visibility = Visibility.Collapsed;

            // Validate required fields with inline feedback
            bool isValid = true;

            // Clear previous validation messages
            TitleValidationMessage.Visibility = Visibility.Collapsed;
            TypeValidationMessage.Visibility = Visibility.Collapsed;

            if (string.IsNullOrWhiteSpace(TitleTextBox.Text))
            {
                TitleValidationMessage.Text = "Title is required";
                TitleValidationMessage.Visibility = Visibility.Visible;
                isValid = false;
            }

            // TypeComboBox is auto-driven by category selection — if still unset, default to Login
            if (TypeComboBox.SelectedIndex < 0)
                TypeComboBox.SelectedIndex = 0;

            // Show additional validation for login items
            if (TypeComboBox.SelectedIndex == 0 && LoginFieldsPanel.Visibility == Visibility.Visible)
            {
                if (string.IsNullOrWhiteSpace(UsernameTextBox.Text) && string.IsNullOrWhiteSpace(PasswordTextBox.Password))
                {
                    TitleValidationMessage.Text = "Username or password is required for login items";
                    TitleValidationMessage.Visibility = Visibility.Visible;
                    isValid = false;
                }
            }

            if (!isValid)
            {
                return;
            }

            // Validate services are available
            if (_passwordItemService == null)
            {
                await ShowErrorDialog("Password service is not initialized. Please restart the application.");
                return;
            }

            // Prefer asking the auth service for the current user id (works for configurable/auth modes)
            var currentUserId = await _authService.GetCurrentUserIdAsync();
            if (string.IsNullOrWhiteSpace(currentUserId))
            {
                await ShowErrorDialog("No authenticated user found. Please log in again.");
                return;
            }

            // Show loading indicator
            ShowLoadingIndicator(true, _editingItem == null ? "Creating item..." : "Updating item...");

            var selectedType = (ItemType)(TypeComboBox.SelectedIndex + 1);

            // Create or update password item
            var item = _editingItem ?? new PasswordItem();

            item.Title = TitleTextBox.Text.Trim();
            item.Description = DescriptionTextBox.Text?.Trim();
            item.Type = selectedType;
            item.IsFavorite = IsFavoriteCheckBox.IsChecked == true;
            item.LastModified = DateTime.UtcNow;

            // Set user ID from current authenticated user (use GetCurrentUserIdAsync result)
            item.UserId = currentUserId;

            // Set category
            if (CategoryComboBox.SelectedItem is ComboBoxItem categoryItem && categoryItem.Tag is Category category)
            {
                // The picker's list is fixed (GetDefaultCategories), so its Ids aren't database Ids: saving one
                // as-is failed with "FOREIGN KEY constraint failed" wherever that row doesn't exist. Use the
                // real category with that name (created if this database has none).
                var categoryId = await ResolveCategoryIdAsync(category, currentUserId);
                if (item.CategoryId != categoryId) item.Category = null; // else EF keeps the old navigation's Id
                item.CategoryId = categoryId;
            }

            // Attach the item to the vault chosen in the picker (via its default collection) so it always belongs to one.
            if (_vaultService != null)
            {
                try
                {
                    var vaultId = (VaultComboBox.SelectedItem as Vault)?.Id
                                  ?? TargetVaultId
                                  ?? (await _vaultService.GetDefaultVaultAsync())?.Id;
                    if (vaultId.HasValue)
                        item.CollectionId = await _vaultService.GetDefaultCollectionIdAsync(vaultId.Value);
                }
                catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Error($"Failed to assign item to vault", ex); }
            }



            // Handle type-specific fields
            await PopulateTypeSpecificFields(item, selectedType);

            // Update custom fields
            UpdateCustomFieldsInPasswordItem(item);

            // Plaintext secret properties (password, card number, CVV, PIN, Wi-Fi passwords, note content…)
            // are not database columns: encrypt them into the stored fields, or refuse to save.
            if (VaultGuard.Services.Security.VaultItemSecrets.HasPlaintext(item)
                && (_passwordRevealService == null || !_passwordRevealService.TrySealItem(item, await GetSessionIdAsync())))
            {
                throw new InvalidOperationException("Couldn't encrypt this item's secrets — the vault may be locked. Unlock it and try again.");
            }

            // Save item with better error handling
            if (_editingItem == null)
            {
                Result = await _passwordItemService.CreateAsync(item);
            }
            else
            {
                Result = await _passwordItemService.UpdateAsync(item);
            }

            // Verify the result
            if (Result == null)
            {
                throw new InvalidOperationException("Save operation completed but returned null result");
            }

            // Hide loading indicator and close dialog
            ShowLoadingIndicator(false);
            Hide();
        }
        catch (Exception ex)
        {
            // Hide loading indicator and show error
            ShowLoadingIndicator(false);

            var errorMessage = ex.InnerException?.Message ?? ex.Message;

            await ShowErrorDialog($"Error saving item: {errorMessage}");
        }
    }

    /// <summary>
    /// Populates type-specific fields for the password item
    /// </summary>
    private async Task PopulateTypeSpecificFields(PasswordItem item, ItemType selectedType)
    {
        // Handle login-specific fields
        if (selectedType == ItemType.Login)
        {
            if (item.LoginItem == null)
                item.LoginItem = new LoginItem();

            item.LoginItem.Username = UsernameTextBox.Text?.Trim() ?? string.Empty;
            item.LoginItem.Password = PasswordTextBox.Password;
            item.LoginItem.WebsiteUrl = UrlTextBox.Text?.Trim();

            // Set user ID for the login item
            if (_authService.CurrentUser != null)
            {
                item.LoginItem.UserId = _authService.CurrentUser.Id;
            }
        }

        // Handle passkey-specific fields
        if (selectedType == ItemType.Passkey)
        {
            if (item.PasskeyItem == null)
                item.PasskeyItem = new PasskeyItem();

            item.PasskeyItem.Website = PasskeyWebsiteTextBox.Text?.Trim();
            item.PasskeyItem.WebsiteUrl = PasskeyUrlTextBox.Text?.Trim();
            item.PasskeyItem.Username = PasskeyUsernameTextBox.Text?.Trim();
            item.PasskeyItem.DisplayName = PasskeyDisplayNameTextBox.Text?.Trim();
            item.PasskeyItem.DeviceType = PasskeyDeviceTypeTextBox.Text?.Trim();
            item.PasskeyItem.RequiresUserVerification = PasskeyRequiresVerificationCheckBox.IsChecked ?? true;
            item.PasskeyItem.IsBackedUp = PasskeyIsBackedUpCheckBox.IsChecked ?? false;
            item.PasskeyItem.Notes = PasskeyNotesTextBox.Text?.Trim();

            // Set user ID for the passkey item
            if (_authService.CurrentUser != null)
            {
                item.PasskeyItem.UserId = _authService.CurrentUser.Id;
            }

            // Persist the passkey into the native Windows 10/11 credential store (Windows Hello /
            // KeyCredentialManager — the same secure subsystem Windows uses for platform passkeys).
            // The resulting device-bound key name is stored as the CredentialId so the passkey can
            // be re-opened/verified later.
            var keyName = BuildPasskeyKeyName(item.PasskeyItem);
            item.PasskeyItem.CredentialId = keyName;

            // CredentialId and Notes aren't database columns — encrypt them into the stored fields,
            // or the Windows Hello key name and the notes are lost on save.
            await PasskeySecrets.ProtectAsync(item.PasskeyItem, _serviceProvider, _passkeyNotesLoaded);

            try
            {
                if (await _windowsHello.IsAvailableAsync())
                {
                    var registration = await _windowsHello.RegisterKeyAsync(keyName);
                    item.PasskeyItem.DeviceType = string.IsNullOrWhiteSpace(item.PasskeyItem.DeviceType)
                        ? "Windows Hello"
                        : item.PasskeyItem.DeviceType;
                    item.PasskeyItem.IsBackedUp = registration == Services.HelloResult.Success
                        || (PasskeyIsBackedUpCheckBox.IsChecked ?? false);
                }
            }
            catch (Exception ex)
            {
                VaultGuard.Services.Logging.AppLogger.Error($"Failed to register passkey with Windows Hello", ex);
            }
        }

        // Handle credit card-specific fields
        if (selectedType == ItemType.CreditCard)
        {
            if (item.CreditCardItem == null)
                item.CreditCardItem = new CreditCardItem();

            // Set user ID for the credit card item
            if (_authService.CurrentUser != null)
            {
                item.CreditCardItem.UserId = _authService.CurrentUser.Id;
            }

            item.CreditCardItem.CardholderName = CardholderNameTextBox.Text?.Trim();
            item.CreditCardItem.CardNumber = CardNumberTextBox.Text?.Trim();
            item.CreditCardItem.CVV = CVVTextBox.Text?.Trim();
            item.CreditCardItem.ExpiryDate = ExpiryDateTextBox.Text?.Trim();
            item.CreditCardItem.ValidFrom = ValidFromTextBox.Text?.Trim();
            item.CreditCardItem.Notes = CreditCardNotesTextBox.Text?.Trim();
            item.CreditCardItem.LastModified = DateTime.UtcNow;

            if (CardTypeComboBox.SelectedItem is ComboBoxItem cardTypeItem &&
                Enum.TryParse<CardType>((cardTypeItem.Content?.ToString() ?? string.Empty).Replace(" ", string.Empty), true, out var parsedCardType))
            {
                item.CreditCardItem.CardType = parsedCardType;
            }
        }

        // Handle secure note-specific fields
        if (selectedType == ItemType.SecureNote)
        {
            if (item.SecureNoteItem == null)
                item.SecureNoteItem = new SecureNoteItem();

            // Set user ID for the secure note item
            if (_authService.CurrentUser != null)
            {
                item.SecureNoteItem.UserId = _authService.CurrentUser.Id;
            }

            // Additional secure note fields would be set here when UI is implemented
        }

        // Handle WiFi-specific fields
        if (selectedType == ItemType.WiFi)
        {
            if (item.WiFiItem == null)
                item.WiFiItem = new WiFiItem();

            if (_authService.CurrentUser != null)
                item.WiFiItem.UserId = _authService.CurrentUser.Id;
        }

        // Handle generic 1Password-style types via CustomFields
        if (IsGenericType(selectedType))
        {
            var defs = GetFieldDefs(selectedType);
            // Remove any pre-existing custom fields for this type's fields so we don't duplicate
            item.CustomFields.RemoveAll(cf =>
                defs.Any(d => string.Equals(d.Name, cf.Name, StringComparison.OrdinalIgnoreCase)));

            int order = item.CustomFields.Count;
            foreach (var def in defs)
            {
                var value = ReadGenericFieldValue(def);
                if (string.IsNullOrEmpty(value)) continue;

                item.CustomFields.Add(new CustomField
                {
                    Name = def.Name,
                    Value = value,
                    Type = def.IsProtected ? CustomFieldType.Password : CustomFieldType.Text,
                    IsProtected = def.IsProtected,
                    DisplayOrder = order++,
                    PasswordItemId = item.Id
                });
            }
        }
    }

    private string ReadGenericFieldValue(FieldDef def)
    {
        foreach (UIElement child in GenericFieldsContainer.Children)
        {
            var panel = GetStackPanelChild(child);
            if (panel == null) continue;

            foreach (UIElement grandchild in panel.Children)
            {
                var value = TryReadFieldFromElement(grandchild, def.Name, def.IsProtected);
                if (value != null) return value;
            }
        }
        return "";
    }

    private static StackPanel? GetStackPanelChild(UIElement el)
    {
        if (el is StackPanel sp) return sp;
        if (el is Grid g)
        {
            foreach (UIElement c in g.Children)
                if (c is StackPanel sp2) return sp2;
        }
        return null;
    }

    private static string? TryReadFieldFromElement(UIElement el, string fieldName, bool isProtected)
    {
        if (el is Border b)
        {
            if (isProtected && b.Child is Grid g)
            {
                foreach (UIElement gc in g.Children)
                {
                    if (gc is PasswordBox pb && pb.Tag is string tag && string.Equals(tag, fieldName, StringComparison.OrdinalIgnoreCase))
                        return pb.Password;
                    if (gc is TextBox tb && tb.Tag is string tbTag && tbTag.StartsWith("reveal:") &&
                        string.Equals(tbTag["reveal:".Length..], fieldName, StringComparison.OrdinalIgnoreCase) &&
                        tb.Visibility == Visibility.Visible)
                        return tb.Text;
                }
            }
            else if (!isProtected && b.Child is TextBox textBox &&
                     textBox.Tag is string textTag &&
                     string.Equals(textTag, fieldName, StringComparison.OrdinalIgnoreCase))
            {
                return textBox.Text;
            }
            else if (!isProtected && b.Child is ComboBox comboBox &&
                     comboBox.Tag is string comboTag &&
                     string.Equals(comboTag, fieldName, StringComparison.OrdinalIgnoreCase))
            {
                return comboBox.Text;
            }
        }
        return null;
    }

    private void ShowLoadingIndicator(bool show, string message = "Loading...")
    {
        try
        {
            if (LoadingIndicator != null)
            {
                LoadingIndicator.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            }

            if (LoadingText != null && show)
            {
                LoadingText.Text = message;
            }

            // Disable primary button during loading
            this.IsPrimaryButtonEnabled = !show;
        }
        catch (Exception ex)
        {
            VaultGuard.Services.Logging.AppLogger.Error($"Failed to toggle loading indicator", ex);
        }
    }

    private async void RegisterPasskeyButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(PasskeyWebsiteTextBox.Text))
            {
                await ShowErrorDialog("Website is required for passkey registration");
                return;
            }

            if (string.IsNullOrWhiteSpace(PasskeyUsernameTextBox.Text))
            {
                await ShowErrorDialog("Username is required for passkey registration");
                return;
            }

            // Set device type automatically
            PasskeyDeviceTypeTextBox.Text = "Windows Hello";

            if (!await _windowsHello.IsAvailableAsync())
            {
                await ShowErrorDialog("Windows Hello isn't set up on this PC. Add a PIN or fingerprint in Windows Settings → Accounts → Sign-in options, then try again.");
                return;
            }

            // Register the passkey credential with the native Windows credential store.
            var keyName = BuildPasskeyKeyName(new PasskeyItem
            {
                Username = PasskeyUsernameTextBox.Text?.Trim(),
                Website = PasskeyWebsiteTextBox.Text?.Trim(),
                WebsiteUrl = PasskeyUrlTextBox.Text?.Trim()
            });

            var result = await _windowsHello.RegisterKeyAsync(keyName);
            switch (result)
            {
                case Services.HelloResult.Success:
                    PasskeyIsBackedUpCheckBox.IsChecked = true;
                    await ShowSuccessMessage("Passkey saved to the Windows credential store via Windows Hello.");
                    break;
                case Services.HelloResult.Cancelled:
                    await ShowErrorDialog("Windows Hello prompt was cancelled.");
                    break;
                default:
                    await ShowErrorDialog("Could not save the passkey to Windows. Please try again.");
                    break;
            }
        }
        catch (Exception ex)
        {
            await ShowErrorDialog($"Error registering passkey: {ex.Message}");
        }
    }

    /// <summary>
    /// Builds a stable, unique Windows credential key name for a passkey so it can be stored in and
    /// later opened from the native Windows 10/11 credential (Windows Hello) subsystem.
    /// </summary>
    private static string BuildPasskeyKeyName(PasskeyItem passkey)
    {
        var site = passkey.WebsiteUrl ?? passkey.Website ?? "site";
        var user = passkey.Username ?? "user";

        static string Clean(string value)
        {
            var cleaned = new string(value.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_').ToArray());
            return string.IsNullOrWhiteSpace(cleaned) ? "x" : cleaned;
        }

        return $"VaultGuard.Passkey.{Clean(site)}.{Clean(user)}";
    }

    /// <summary>
    /// Routes mouse-wheel input straight to the dialog's ScrollViewer. Without this the wheel is
    /// swallowed by inner controls (ComboBox, TextBox, the password generator panel, etc.) and the
    /// long form barely scrolls.
    /// </summary>
    private void DialogScrollViewer_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        if (sender is not ScrollViewer scrollViewer) return;
        scrollViewer.ScrollToVerticalOffset(scrollViewer.VerticalOffset - (e.Delta / 2.0));
        e.Handled = true;
    }

    private void CustomFieldsScrollViewer_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        if (sender is not ScrollViewer sv) return;
        sv.ScrollToVerticalOffset(sv.VerticalOffset - (e.Delta / 2.0));
        e.Handled = true;
    }

    private async Task ShowErrorDialog(string message)
    {
        ErrorMessageText.Text = message;
        ErrorMessageBorder.Visibility = Visibility.Visible;

        // Auto-hide error after 5 seconds
        await Task.Delay(5000);
        ErrorMessageBorder.Visibility = Visibility.Collapsed;
    }

    private async Task ShowSuccessMessage(string message)
    {
        SuccessMessageText.Text = message;
        SuccessMessageBorder.Visibility = Visibility.Visible;

        // Auto-hide success message after 5 seconds
        await Task.Delay(5000);
        SuccessMessageBorder.Visibility = Visibility.Collapsed;
    }

    // New methods for the updated UI
    private void ItemTypeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is string itemType)
        {
            // Hide the selection panel and show the detail panel
            if (ItemSelectionPanel != null)
                ItemSelectionPanel.Visibility = Visibility.Collapsed;
            if (LoginDetailPanel != null)
                LoginDetailPanel.Visibility = Visibility.Visible;

            // Update the dialog title - WPF handles this automatically
        }
    }

    private void ShowMoreButton_Click(object sender, RoutedEventArgs e)
    {
        // In a full implementation, this would show additional item types
        // For now, just a placeholder
    }

    private void ImportDataButton_Click(object sender, RoutedEventArgs e)
    {
        // Navigate to import functionality
        // For now, just a placeholder
    }

    private void ShowUsernameHistory_Click(object sender, RoutedEventArgs e)
    {
        // Show dropdown with previous usernames
        // For now, just a placeholder
    }

    private void RefreshPassword_Click(object sender, RoutedEventArgs e)
    {
        GenerateNewPassword();
    }

    private void ClosePasswordGenerator_Click(object sender, RoutedEventArgs e)
    {
        InlinePasswordGeneratorPanel.Visibility = Visibility.Collapsed;
    }

    private void CancelPasswordGenerator_Click(object sender, RoutedEventArgs e)
    {
        InlinePasswordGeneratorPanel.Visibility = Visibility.Collapsed;
    }

    private void UseGeneratedPassword_Click(object sender, RoutedEventArgs e)
    {
        if (GeneratedPasswordText?.Text is string password &&
            password != "Click Regenerate to generate a password")
        {
            PasswordTextBox.Password = password;
            if (PasswordDisplayTextBox.Visibility == Visibility.Visible)
                PasswordDisplayTextBox.Text = password;
        }
        InlinePasswordGeneratorPanel.Visibility = Visibility.Collapsed;
    }

    private void GenerateNewPassword()
    {
        int length = (int)(PasswordLengthSlider?.Value ?? 20);
        bool upper   = UppercaseToggle?.IsChecked ?? true;
        bool lower   = LowercaseToggle?.IsChecked ?? true;
        bool numbers = NumbersToggle?.IsChecked  ?? true;
        bool symbols = SymbolsToggle?.IsChecked  ?? true;

        string chars = "";
        if (upper)   chars += "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        if (lower)   chars += "abcdefghijklmnopqrstuvwxyz";
        if (numbers) chars += "0123456789";
        if (symbols) chars += "!@#$%^&*()-_=+[]{}|;:,.<>?";
        if (string.IsNullOrEmpty(chars)) chars = "abcdefghijklmnopqrstuvwxyz";

        var random = new Random();
        var password = new string(Enumerable.Repeat(chars, length)
            .Select(s => s[random.Next(s.Length)]).ToArray());

        if (GeneratedPasswordText != null)
            GeneratedPasswordText.Text = password;

        if (PasswordLengthText != null)
            PasswordLengthText.Text = length.ToString();
    }

    private void PasswordLengthSlider_ValueChanged(object sender, System.Windows.RoutedPropertyChangedEventArgs<double> e)
    {
        if (PasswordLengthText != null)
            PasswordLengthText.Text = ((int)e.NewValue).ToString();
        if (InlinePasswordGeneratorPanel?.Visibility == Visibility.Visible)
            GenerateNewPassword();
    }

    // Matches the type-based nav items — uses the same plural names as the seeders
    // (TestDataSeeder / IdentityDataSeeder) so the type selector and the DB-backed
    // category filter never show singular/plural duplicates.
    private static string CategoryKey(string? name) => VaultGuard.Services.Utilities.CategoryResolver.Key(name);

    /// <summary>The database Id of the category with the picked one's name, creating it if missing (null if that fails).</summary>
    private async Task<int?> ResolveCategoryIdAsync(Category picked, string userId)
    {
        try
        {
            return await VaultGuard.Services.Utilities.CategoryResolver.ResolveIdAsync(
                _categoryService, picked.Name, userId, picked.Icon, picked.Color, picked.Id);
        }
        catch (Exception ex)
        {
            // An item without a category still saves; a wrong Id doesn't.
            VaultGuard.Services.Logging.AppLogger.Warning("Couldn't resolve the item's category; saving without one", ex);
            return null;
        }
    }

    private static List<Category> GetDefaultCategories() =>
    [
        new() { Id = 1, Name = "Logins",        Icon = "🔐", Color = "#3b82f6" },
        new() { Id = 2, Name = "Credit Cards",  Icon = "💳", Color = "#10b981" },
        new() { Id = 3, Name = "Secure Notes",  Icon = "📝", Color = "#f59e0b" },
        new() { Id = 4, Name = "WiFi Networks", Icon = "📶", Color = "#06b6d4" },
        new() { Id = 5, Name = "Passkeys",      Icon = "🔑", Color = "#ec4899" },
        new() { Id = 6, Name = "Identities",    Icon = "👤", Color = "#10b981" },
    ];

    private void CategoryComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CategoryComboBox.SelectedItem is not ComboBoxItem ci || ci.Tag is not Category cat)
            return;

        // Map category name → item type so the correct field panels show
        var name = cat.Name ?? string.Empty;
        int typeIndex = name.ToLower() switch
        {
            var n when n.Contains("card") || n.Contains("credit") || n.Contains("payment") || n.Contains("debit") => 1,   // CreditCard
            var n when n.Contains("note") || n.Contains("memo") || n.Contains("document") || n.Contains("text") => 2,     // SecureNote
            var n when n.Contains("wifi") || n.Contains("network") || n.Contains("wireless") || n.Contains("router") => 3,// WiFi
            var n when n.Contains("password") || n.Contains("pwd") || n.Contains("credential") => 4,                      // Password
            var n when n.Contains("passkey") || n.Contains("biometric") || n.Contains("fido") => 5,                       // Passkey
            var n when n.Contains("identit") || n.Contains("person") || n.Contains("profile") => 6,                      // Identity
            _ => 0 // Login (default — covers "login", "social", "email", "banking", "work", etc.)
        };

        if (TypeComboBox.SelectedIndex != typeIndex)
            TypeComboBox.SelectedIndex = typeIndex;
        else
            TypeComboBox_SelectionChanged(TypeComboBox, null!); // force refresh if same index
    }

    // Custom Fields Methods
    private void LoadCustomFields()
    {
        if (_editingItem?.CustomFields != null)
        {
            _brandIconDataUrl = BrandIconHelper.GetCustomBrandIconDataUrl(_editingItem);
            _customFields = _editingItem.CustomFields
                .Where(field => !string.Equals(field.Name, BrandIconHelper.BrandIconCustomFieldName, StringComparison.OrdinalIgnoreCase)
                             && !string.Equals(field.Name, TotpHelper.TotpCustomFieldName, StringComparison.OrdinalIgnoreCase)
                             && !string.Equals(field.Name, VaultGuard.Services.Utilities.PasswordHistoryHelper.HistoryFieldName, StringComparison.OrdinalIgnoreCase)
                             && !string.Equals(field.Name, ProtectedItemHelper.ProtectedCustomFieldName, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        UpdateBrandIconStatus();
    }

    private void AddCustomField_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement anchor)
            CustomFieldHelper.ShowFieldTypeMenu(anchor, AddFieldOfType);
    }

    private void AddFieldOfType(CustomFieldType fieldType)
    {
        var newField = new CustomField
        {
            Name           = CustomFieldHelper.GetDefaultFieldName(fieldType),
            Value          = "",
            Type           = fieldType,
            DisplayOrder   = _customFields.Count,
            PasswordItemId = _editingItem?.Id ?? 0,
            CreatedAt      = DateTime.UtcNow,
            LastModified   = DateTime.UtcNow,
        };
        _customFields.Add(newField);
        RefreshCustomFieldsUI();
    }

    private void RefreshCustomFieldsUI()
    {
        CustomFieldsContainer.Children.Clear();

        foreach (var field in _customFields.OrderBy(f => f.DisplayOrder))
        {
            var row = CustomFieldHelper.CreateCustomFieldRow(
                field,
                CustomFieldsContainer,
                OnCustomFieldChanged,
                OnCustomFieldRemoved,
                OnCustomFieldReorder
            );
            CustomFieldsContainer.Children.Add(row);
        }

        // Update the Custom Fields tab badge
        var count = _customFields.Count;
        if (CustomFieldsTabBadge != null)
        {
            CustomFieldsTabBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (CustomFieldsTabCount != null) CustomFieldsTabCount.Text = count.ToString();
        }
    }

    private void OnCustomFieldReorder(CustomField dragged, int newIndex)
    {
        _customFields.Remove(dragged);
        newIndex = Math.Clamp(newIndex, 0, _customFields.Count);
        _customFields.Insert(newIndex, dragged);
        for (int i = 0; i < _customFields.Count; i++)
            _customFields[i].DisplayOrder = i;
        RefreshCustomFieldsUI();
    }

    private void OnCustomFieldChanged(CustomField field)
    {
        field.LastModified = DateTime.UtcNow;
    }

    private void OnCustomFieldRemoved(CustomField field)
    {
        _customFields.Remove(field);
        RefreshCustomFieldsUI();
    }

    private void UpdateCustomFieldsInPasswordItem(PasswordItem item)
    {
        int order = 0;
        foreach (var f in _customFields)
            f.DisplayOrder = order++;

        if (item.Id == 0)
        {
            // New item: populate the empty list; EF Core assigns PasswordItemId after the parent INSERT
            foreach (var field in _customFields)
                item.CustomFields.Add(field);
        }
        else
        {
            // Edit item: sync the tracked collection
            // Remove fields the user deleted
            var toRemove = item.CustomFields
                .Where(existing => !_customFields.Any(cf => cf.Id > 0 && cf.Id == existing.Id))
                .ToList();
            foreach (var f in toRemove)
                item.CustomFields.Remove(f);

            // Add brand-new fields (Id == 0)
            foreach (var field in _customFields.Where(cf => cf.Id == 0))
            {
                field.PasswordItemId = item.Id;
                item.CustomFields.Add(field);
            }
        }

        if (!string.IsNullOrWhiteSpace(_brandIconDataUrl))
            BrandIconHelper.SetCustomBrandIcon(item, _brandIconDataUrl);

        // Persist the authenticator (TOTP) secret (empty clears it).
        TotpHelper.SetSecret(item, TotpSecretTextBox?.Text);

        // Persist the "protected note" flag.
        ProtectedItemHelper.SetProtected(item, ProtectNoteCheckBox?.IsChecked == true);
    }

    private void UpdateBrandIconStatus()
    {
        if (BrandIconStatusText == null || RemoveBrandIconButton == null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_brandIconDataUrl))
        {
            BrandIconStatusText.Text = "We'll use the website icon automatically, or you can upload your own.";
            RemoveBrandIconButton.Visibility = Visibility.Collapsed;
            return;
        }

        BrandIconStatusText.Text = "A custom brand icon will be saved with this item.";
        RemoveBrandIconButton.Visibility = _isReadOnly ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void UploadBrandIcon_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Image Files|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp;*.svg",
                CheckFileExists = true,
                Multiselect = false
            };

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var fileInfo = new FileInfo(dialog.FileName);
            if (fileInfo.Length > BrandIconHelper.MaxBrandIconBytes)
            {
                await ShowErrorDialog("Brand icons must be 1 MB or smaller.");
                return;
            }

            var bytes = await File.ReadAllBytesAsync(dialog.FileName);
            var mimeType = GetImageMimeType(dialog.FileName);
            if (mimeType == null)
            {
                await ShowErrorDialog("Please choose a supported image file.");
                return;
            }

            _brandIconDataUrl = $"data:{mimeType};base64,{Convert.ToBase64String(bytes)}";
            UpdateBrandIconStatus();
        }
        catch (Exception ex)
        {
            await ShowErrorDialog($"Unable to load brand icon: {ex.Message}");
        }
    }

    private void RemoveBrandIcon_Click(object sender, RoutedEventArgs e)
    {
        _brandIconDataUrl = null;
        UpdateBrandIconStatus();
    }

    private static string? GetImageMimeType(string filePath)
    {
        return Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            ".webp" => "image/webp",
            ".svg" => "image/svg+xml",
            _ => null
        };
    }

    // Button Event Handlers for Form-Specific Actions
    private void AddWebsite_Click(object sender, RoutedEventArgs e)
    {
        // Add a new URL custom field for login items
        var websiteField = new CustomField
        {
            Name = "Website",
            Value = "",
            Type = CustomFieldType.Url,
            DisplayOrder = _customFields.Count,
            PasswordItemId = _editingItem?.Id ?? 0
        };

        _customFields.Add(websiteField);
        RefreshCustomFieldsUI();
    }

    private void AddMoreLogin_Click(object sender, RoutedEventArgs e)
    {
        // Add a generic text custom field for login items
        var moreField = new CustomField
        {
            Name = "Additional Information",
            Value = "",
            Type = CustomFieldType.Text,
            DisplayOrder = _customFields.Count,
            PasswordItemId = _editingItem?.Id ?? 0
        };

        _customFields.Add(moreField);
        RefreshCustomFieldsUI();
    }

    private void AddMoreSecureNote_Click(object sender, RoutedEventArgs e)
    {
        // Add a generic text custom field for secure notes
        var moreField = new CustomField
        {
            Name = "Additional Note",
            Value = "",
            Type = CustomFieldType.TextArea,
            DisplayOrder = _customFields.Count,
            PasswordItemId = _editingItem?.Id ?? 0
        };

        _customFields.Add(moreField);
        RefreshCustomFieldsUI();
    }

    private void AddLocation_Click(object sender, RoutedEventArgs e)
    {
        // Add a location custom field for secure notes
        var locationField = new CustomField
        {
            Name = "Location",
            Value = "",
            Type = CustomFieldType.Text,
            DisplayOrder = _customFields.Count,
            PasswordItemId = _editingItem?.Id ?? 0
        };

        _customFields.Add(locationField);
        RefreshCustomFieldsUI();
    }
}

