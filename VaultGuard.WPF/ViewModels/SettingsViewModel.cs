using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VaultGuard.Models.DTOs;
using VaultGuard.Services.Interfaces;
using VaultGuard.Services.Services;
using VaultGuard.WPF.Services;
using VaultGuard.ExceptionReporting;
using System.IO;
using System.Text.Json;

namespace VaultGuard.WPF.ViewModels;

public class SettingsViewModel : BaseViewModel
{
    private bool _enableSync = false;
    private bool _enableTwoFactor = false;
    private bool _requirePasscode = false;
    private bool _enablePasskeys = false;
    private bool _requireCodeOnVaultDelete = false;
    private bool _numberMatchApprovals = true;
    private bool _requireCodeOnItemDelete = false;
    private string _exportPath = string.Empty;
    private string _selectedTheme = "System";
    private int _sessionTimeoutMinutes = VaultGuard.Services.Security.VaultSecuritySettings.DefaultAutoLockMinutes;
    private int _clipboardClearSeconds = VaultGuard.Services.Security.VaultSecuritySettings.DefaultClipboardClearSeconds;
    private bool _lockOnSystemLock = VaultGuard.Services.Security.VaultSecuritySettings.DefaultLockOnSystemLock;
    private string _authenticationMode = "Local Database";
    private string _apiBaseUrl = "https://localhost:7001/api";
    private string _apiKey = string.Empty;
    private string _apiClientId = string.Empty;
    private string _apiClientSecret = string.Empty;
    private string _onePasswordHost = string.Empty;
    private string _onePasswordToken = string.Empty;
    private string _apiDbServer = string.Empty;
    private string _apiDbName = string.Empty;
    private string _apiDbUser = string.Empty;
    private string _apiDbPassword = string.Empty;
    private string _databaseProvider = "SQLite";
    private string _databaseConnectionString = "";
    private string _sqliteDatabasePath = "passwordmanager.db";
    private int _selectedDatabaseProviderIndex = 0;
    private string _sentryDsn = string.Empty;
    private string _updateManifestUrl = VaultGuard.WPF.Services.UpdateService.DefaultManifestUrl;

    public string SentryDsn
    {
        get => _sentryDsn;
        set => SetProperty(ref _sentryDsn, value);
    }

    /// <summary>URL of the JSON version manifest used by the in-app updater (configurable here and
    /// seeded from appsettings.json's "UpdateManifestUrl" when present).</summary>
    public string UpdateManifestUrl
    {
        get => _updateManifestUrl;
        set => SetProperty(ref _updateManifestUrl, value);
    }

    // Cloud backup properties
    private bool _enableCloudBackup = false;
    private DateTime? _nextScheduledBackup;
    private CloudBackupProvider _selectedCloudProvider = CloudBackupProvider.None;
    private string _networkPath = string.Empty;
    private string _backupScheduleInterval = "Daily";
    private bool _autoBackupEnabled = false;
    private string _googleDriveClientId = string.Empty;
    private string _googleDriveClientSecret = string.Empty;
    private bool _googleDriveConnected = false;
    private string _googleDriveAccountInfo = string.Empty;
    private bool _oneDriveConnected = false;
    private string _oneDriveAccountInfo = string.Empty;
    // NAS / network-drive backup target (separate from FTP)
    private bool _nasRequireAuth = false;
    private string _nasUsername = string.Empty;
    private string _nasPassword = string.Empty;
    private string _nasStatus = string.Empty;
    private string _ftpHost = string.Empty;
    private int _ftpPort = 21;
    private string _ftpUsername = string.Empty;
    private string _ftpPassword = string.Empty;
    private string _ftpRemoteDirectory = "/";
    private bool _ftpUseFtps = true;
    private string _ftpStatus = string.Empty;

    private static string SettingsFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VaultGuard", "settings.json");

    // Reads the optional "UpdateManifestUrl" key from appsettings.json next to the executable so the
    // update source can be baked into a build; falls back to the service's default URL.
    private static string ReadAppSettingsManifestUrl()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("UpdateManifestUrl", out var el) &&
                    el.ValueKind == JsonValueKind.String)
                {
                    var url = el.GetString();
                    if (!string.IsNullOrWhiteSpace(url)) return url!;
                }
            }
        }
        catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Error($"Failed to read update manifest URL", ex); }
        return VaultGuard.WPF.Services.UpdateService.DefaultManifestUrl;
    }

    internal static Dictionary<string, string> LoadLocalSettings()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var stored = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(SettingsFilePath)) ?? new();
                // Secrets (NAS/FTP passwords, API secret, tokens…) are DPAPI-encrypted on disk; hand back plaintext.
                return stored.ToDictionary(kv => kv.Key, kv => VaultGuard.Services.Security.LocalSettingsProtector.Unprotect(kv.Key, kv.Value));
            }
        }
        catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Error($"Failed to load local settings", ex); }
        return new();
    }

    internal static void SaveLocalSettings(Dictionary<string, string> values)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFilePath)!);
            // Never write secrets in plain text (they used to be): encrypt them for this Windows user.
            var stored = values.ToDictionary(kv => kv.Key, kv => VaultGuard.Services.Security.LocalSettingsProtector.Protect(kv.Key, kv.Value));
            File.WriteAllText(SettingsFilePath, JsonSerializer.Serialize(stored));
        }
        catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Error($"Failed to save local settings", ex); }
    }

    private readonly IServiceProvider _serviceProvider;

    public SettingsViewModel(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
        _ = LoadSettingsAsync();
    }

    public bool EnableSync
    {
        get => _enableSync;
        set => SetProperty(ref _enableSync, value);
    }

    public bool EnableTwoFactor
    {
        get => _enableTwoFactor;
        set => SetProperty(ref _enableTwoFactor, value);
    }

    public bool RequirePasscode
    {
        get => _requirePasscode;
        set => SetProperty(ref _requirePasscode, value);
    }

    public bool EnablePasskeys
    {
        get => _enablePasskeys;
        set => SetProperty(ref _enablePasskeys, value);
    }

    /// <summary>When on (and 2FA is enabled), deleting a vault requires an authenticator/recovery code.</summary>
    public bool RequireCodeOnVaultDelete
    {
        get => _requireCodeOnVaultDelete;
        set { if (SetProperty(ref _requireCodeOnVaultDelete, value)) _ = SaveSettingsAsync(); }
    }

    /// <summary>When on (and 2FA is enabled), deleting a password item requires an authenticator/recovery code.</summary>
    public bool RequireCodeOnItemDelete
    {
        get => _requireCodeOnItemDelete;
        set { if (SetProperty(ref _requireCodeOnItemDelete, value)) _ = SaveSettingsAsync(); }
    }

    /// <summary>GitHub-style number-matching push approval on sign-in (approved on the phone within 60s).</summary>
    public bool NumberMatchApprovals
    {
        get => _numberMatchApprovals;
        set { if (SetProperty(ref _numberMatchApprovals, value)) _ = SaveSettingsAsync(); }
    }

    public string ExportPath
    {
        get => _exportPath;
        set => SetProperty(ref _exportPath, value);
    }

    public string SelectedTheme
    {
        get => _selectedTheme;
        set => SetProperty(ref _selectedTheme, value);
    }

    /// <summary>Auto-lock after this many idle minutes (0 = never). Enforced by WpfAutoLock.</summary>
    public int SessionTimeoutMinutes
    {
        get => _sessionTimeoutMinutes;
        set
        {
            if (SetProperty(ref _sessionTimeoutMinutes, value)) OnPropertyChanged(nameof(AutoLockExplanation));
        }
    }

    /// <summary>The organization policy in force (Group Policy: HKLM/HKCU\SOFTWARE\Policies\VaultGuard).</summary>
    public VaultGuard.Services.Security.VaultGuardPolicy Policy { get; } = VaultGuard.Services.Security.VaultGuardPolicy.Read();

    /// <summary>One line under the auto-lock choice saying what will actually happen on this PC.</summary>
    public string AutoLockExplanation => VaultGuard.WPF.Services.WpfSecuritySettings.Resolve(SessionTimeoutMinutes).Explanation;

    public string ClipboardExplanation => VaultGuard.Services.Security.VaultSecuritySettings.ResolveClipboard(ClipboardClearSeconds, Policy).Explanation;

    /// <summary>True when policy requires locking whenever Windows locks (the box is then ticked and disabled).</summary>
    public bool LockOnSystemLockForced => Policy.ForceLockOnWindowsLock;
    public bool LockOnSystemLockEditable => !Policy.ForceLockOnWindowsLock;

    /// <summary>Wipe copied values from the clipboard after this many seconds (0 = never).</summary>
    public int ClipboardClearSeconds
    {
        get => _clipboardClearSeconds;
        set
        {
            if (SetProperty(ref _clipboardClearSeconds, value)) OnPropertyChanged(nameof(ClipboardExplanation));
        }
    }

    private string _quickAccessHotkey = VaultGuard.WPF.Services.QuickAccess.Default;

    /// <summary>System-wide shortcut that opens Quick Access ("Off" to disable).</summary>
    public string QuickAccessHotkey
    {
        get => _quickAccessHotkey;
        set => SetProperty(ref _quickAccessHotkey, value);
    }

    public List<string> QuickAccessHotkeyOptions { get; } =
        VaultGuard.WPF.Services.GlobalHotkey.Choices.Select(c => c.Name).Append(VaultGuard.WPF.Services.QuickAccess.Off).ToList();

    /// <summary>Also lock when Windows locks, sleeps or switches user.</summary>
    public bool LockOnSystemLock
    {
        get => _lockOnSystemLock;
        set => SetProperty(ref _lockOnSystemLock, value);
    }

    public string AuthenticationMode
    {
        get => _authenticationMode;
        set => SetProperty(ref _authenticationMode, value);
    }

    public string ApiBaseUrl
    {
        get => _apiBaseUrl;
        set => SetProperty(ref _apiBaseUrl, value);
    }

    public string ApiKey
    {
        get => _apiKey;
        set => SetProperty(ref _apiKey, value);
    }

    public string ApiClientId
    {
        get => _apiClientId;
        set => SetProperty(ref _apiClientId, value);
    }

    public string ApiClientSecret
    {
        get => _apiClientSecret;
        set => SetProperty(ref _apiClientSecret, value);
    }

    /// <summary>1Password Connect server URL used by the mobile API importer. Stored in shared settings.</summary>
    public string OnePasswordHost
    {
        get => _onePasswordHost;
        set => SetProperty(ref _onePasswordHost, value);
    }

    /// <summary>1Password Connect access token / Service Account token for the mobile API importer.</summary>
    public string OnePasswordToken
    {
        get => _onePasswordToken;
        set => SetProperty(ref _onePasswordToken, value);
    }

    public string ApiDbServer
    {
        get => _apiDbServer;
        set => SetProperty(ref _apiDbServer, value);
    }

    public string ApiDbName
    {
        get => _apiDbName;
        set => SetProperty(ref _apiDbName, value);
    }

    public string ApiDbUser
    {
        get => _apiDbUser;
        set => SetProperty(ref _apiDbUser, value);
    }

    public string ApiDbPassword
    {
        get => _apiDbPassword;
        set => SetProperty(ref _apiDbPassword, value);
    }

    public string DatabaseProvider
    {
        get => _databaseProvider;
        set => SetProperty(ref _databaseProvider, value);
    }

    public string DatabaseConnectionString
    {
        get => _databaseConnectionString;
        set => SetProperty(ref _databaseConnectionString, value);
    }

    public string SqliteDatabasePath
    {
        get => _sqliteDatabasePath;
        set => SetProperty(ref _sqliteDatabasePath, value);
    }

    public int SelectedDatabaseProviderIndex
    {
        get => _selectedDatabaseProviderIndex;
        set
        {
            if (SetProperty(ref _selectedDatabaseProviderIndex, value))
            {
                // Update database provider based on index
                DatabaseProvider = value switch
                {
                    0 => "SQLite",
                    1 => "SQL Server",
                    2 => "MySQL",
                    3 => "PostgreSQL",
                    _ => "SQLite"
                };
            }
        }
    }

    public bool EnableCloudBackup
    {
        get => _enableCloudBackup;
        set => SetProperty(ref _enableCloudBackup, value);
    }


    public DateTime? NextScheduledBackup
    {
        get => _nextScheduledBackup;
        set => SetProperty(ref _nextScheduledBackup, value);
    }

    public string NextScheduledBackupFormatted =>
        NextScheduledBackup?.ToString("Next backup: yyyy-MM-dd HH:mm UTC") ?? string.Empty;

    public CloudBackupProvider SelectedCloudProvider
    {
        get => _selectedCloudProvider;
        set
        {
            if (SetProperty(ref _selectedCloudProvider, value))
            {
                // Drive the provider sub-panels' visibility purely by binding (these notify) instead
                // of toggling Visibility in code during the combo's SelectionChanged — doing the latter
                // mutates the visual tree mid-measure and throws "Visual already has a parent".
                OnPropertyChanged(nameof(IsGoogleDriveSelected));
                OnPropertyChanged(nameof(IsOneDriveSelected));
                OnPropertyChanged(nameof(IsNetworkLocationSelected));
                OnPropertyChanged(nameof(IsFtpSelected));
            }
        }
    }

    public bool IsGoogleDriveSelected => _selectedCloudProvider == CloudBackupProvider.GoogleDrive;
    public bool IsOneDriveSelected => _selectedCloudProvider == CloudBackupProvider.OneDrive;
    public bool IsNetworkLocationSelected => _selectedCloudProvider == CloudBackupProvider.NetworkLocation;
    public bool IsFtpSelected => _selectedCloudProvider == CloudBackupProvider.Ftp;

    public string NetworkPath
    {
        get => _networkPath;
        set => SetProperty(ref _networkPath, value);
    }

    public string BackupScheduleInterval
    {
        get => _backupScheduleInterval;
        set => SetProperty(ref _backupScheduleInterval, value);
    }

    public bool AutoBackupEnabled
    {
        get => _autoBackupEnabled;
        set => SetProperty(ref _autoBackupEnabled, value);
    }

    public string GoogleDriveClientId
    {
        get => _googleDriveClientId;
        set => SetProperty(ref _googleDriveClientId, value);
    }

    public string GoogleDriveClientSecret
    {
        get => _googleDriveClientSecret;
        set => SetProperty(ref _googleDriveClientSecret, value);
    }

    public bool GoogleDriveConnected
    {
        get => _googleDriveConnected;
        set => SetProperty(ref _googleDriveConnected, value);
    }

    public string GoogleDriveAccountInfo
    {
        get => _googleDriveAccountInfo;
        set => SetProperty(ref _googleDriveAccountInfo, value);
    }

    public bool OneDriveConnected
    {
        get => _oneDriveConnected;
        set => SetProperty(ref _oneDriveConnected, value);
    }

    public string OneDriveAccountInfo
    {
        get => _oneDriveAccountInfo;
        set => SetProperty(ref _oneDriveAccountInfo, value);
    }

    // Reachability of OneDrive itself (separate from OneDriveConnected, which only means "we have a
    // token on disk"). null = unknown/not connected yet, true = green "Online", false = red "Offline".
    private bool? _oneDriveOnline;
    public bool? OneDriveOnline
    {
        get => _oneDriveOnline;
        set => SetProperty(ref _oneDriveOnline, value);
    }

    /// <summary>Pings Microsoft Graph and updates <see cref="OneDriveOnline"/>. Safe to call on a timer.</summary>
    public async Task RefreshOneDriveStatusAsync()
    {
        if (!OneDriveConnected) { OneDriveOnline = null; return; }
        var od = _serviceProvider.GetService<IOneDriveBackupService>();
        if (od == null) { OneDriveOnline = null; return; }
        OneDriveOnline = await od.PingAsync();
    }

    // ─── NAS / network-drive target (separate from FTP) ───────────────────────
    public bool NasRequireAuth
    {
        get => _nasRequireAuth;
        set => SetProperty(ref _nasRequireAuth, value);
    }

    public string NasUsername
    {
        get => _nasUsername;
        set => SetProperty(ref _nasUsername, value);
    }

    public string NasPassword
    {
        get => _nasPassword;
        set => SetProperty(ref _nasPassword, value);
    }

    public string NasStatus
    {
        get => _nasStatus;
        set => SetProperty(ref _nasStatus, value);
    }

    /// <summary>Network drives currently mapped on this machine, offered in the NAS target picker.</summary>
    public List<MappedDriveInfo> MappedDrives { get; private set; } = new();

    public string FtpHost
    {
        get => _ftpHost;
        set => SetProperty(ref _ftpHost, value);
    }

    public int FtpPort
    {
        get => _ftpPort;
        set => SetProperty(ref _ftpPort, value);
    }

    public string FtpUsername
    {
        get => _ftpUsername;
        set => SetProperty(ref _ftpUsername, value);
    }

    public string FtpPassword
    {
        get => _ftpPassword;
        set => SetProperty(ref _ftpPassword, value);
    }

    public string FtpRemoteDirectory
    {
        get => _ftpRemoteDirectory;
        set => SetProperty(ref _ftpRemoteDirectory, value);
    }

    public bool FtpUseFtps
    {
        get => _ftpUseFtps;
        set => SetProperty(ref _ftpUseFtps, value);
    }

    public string FtpStatus
    {
        get => _ftpStatus;
        set => SetProperty(ref _ftpStatus, value);
    }

    // Static provider list for the ComboBox
    public List<CloudProviderDisplayItem> AvailableCloudProviders { get; } = new()
    {
        new() { Provider = CloudBackupProvider.OneDrive,   DisplayName = "OneDrive" },
        new() { Provider = CloudBackupProvider.GoogleDrive, DisplayName = "Google Drive" },
        new() { Provider = CloudBackupProvider.NetworkLocation, DisplayName = "NAS / Network Drive" },
        new() { Provider = CloudBackupProvider.Ftp, DisplayName = "FTP / FTPS" },
    };

    public List<BackupScheduleItem> ScheduleIntervalOptions { get; } = new()
    {
        new() { Interval = "Hourly",  DisplayName = "Every hour" },
        new() { Interval = "Daily",   DisplayName = "Once a day" },
        new() { Interval = "Weekly",  DisplayName = "Once a week" },
        new() { Interval = "Monthly", DisplayName = "Once a month" },
    };

    public List<CloudBackupInfo> AvailableBackups { get; set; } = new();

    // Drives the "no backups yet" empty-state placeholder under the save-points list.
    public bool HasNoBackups => AvailableBackups == null || AvailableBackups.Count == 0;

    // NOTE: these must be cached single instances, NOT new lists per get. A ComboBox with a
    // TwoWay SelectedItem binding compares the selected value against the *current* ItemsSource;
    // if the getter hands back a fresh collection each time, the selector loses sync and the
    // saved value (e.g. "Dark") is not selected on startup.
    public List<string> AvailableThemes { get; } = new() { "Light", "Dark", "System", "High Contrast", "Windows" };

    public List<string> AuthenticationModes { get; } = new() { "Local Database", "API Server" };

    public sealed record Choice(int Value, string Label);

    // "Same as Windows" first; nothing longer than an organization's maximum (which also removes "Never").
    public List<Choice> TimeoutOptions => VaultGuard.Services.Security.VaultSecuritySettings.AutoLockChoicesFor(windows: true, Policy)
        .Select(m => new Choice(m, VaultGuard.Services.Security.VaultSecuritySettings.DescribeAutoLock(m))).ToList();

    public List<Choice> TwoFactorRememberOptions => VaultGuard.Services.Security.TwoFactorRemember.ChoicesFor(Policy)
        .Select(m => new Choice(m, VaultGuard.Services.Security.TwoFactorRemember.Describe(m))).ToList();

    private int _twoFactorRememberMinutes = VaultGuard.Services.Security.TwoFactorRemember.Default;

    /// <summary>Ask for the authenticator code every unlock (0), once per N minutes, or once per Windows sign-in (-1).</summary>
    public int TwoFactorRememberMinutes
    {
        get => _twoFactorRememberMinutes;
        set { if (SetProperty(ref _twoFactorRememberMinutes, value)) OnPropertyChanged(nameof(TwoFactorRememberExplanation)); }
    }

    public string TwoFactorRememberExplanation =>
        Policy.TwoFactorRememberMaxMinutes is { } max && VaultGuard.Services.Security.TwoFactorRemember.Resolve(VaultGuard.Services.Security.TwoFactorRemember.UntilSignOut, Policy) == max
            ? (max == 0 ? "Your organization requires the code at every unlock." : $"Your organization allows remembering the code for at most {max} minutes.")
            : TwoFactorRememberMinutes == VaultGuard.Services.Security.TwoFactorRemember.EveryTime
                ? "If two-step sign-in is on, the code is asked for every time you unlock."
                : "After you enter the code, unlocking needs only your master password or Windows Hello until then.";

    public List<Choice> ClipboardOptions => VaultGuard.Services.Security.VaultSecuritySettings.ClipboardChoicesFor(Policy)
        .Select(s => new Choice(s, VaultGuard.Services.Security.VaultSecuritySettings.DescribeClipboard(s))).ToList();

    private async Task LoadSettingsAsync()
    {
        try
        {
            IsLoading = true;

            // Load theme setting from application data
            var localSettings = LoadLocalSettings();
            SelectedTheme = localSettings.TryGetValue("SelectedTheme", out var theme) ? theme : "System";
            SessionTimeoutMinutes = localSettings.TryGetValue(VaultGuard.Services.Security.VaultSecuritySettings.AutoLockMinutesKey, out var timeout) && int.TryParse(timeout, out var tm)
                ? VaultGuard.Services.Security.VaultSecuritySettings.Sanitize(tm, VaultGuard.Services.Security.VaultSecuritySettings.SameAsWindows, 24 * 60, VaultGuard.Services.Security.VaultSecuritySettings.DefaultAutoLockMinutes) : VaultGuard.Services.Security.VaultSecuritySettings.DefaultAutoLockMinutes;
            ClipboardClearSeconds = localSettings.TryGetValue(VaultGuard.Services.Security.VaultSecuritySettings.ClipboardClearSecondsKey, out var clip) && int.TryParse(clip, out var cs)
                ? VaultGuard.Services.Security.VaultSecuritySettings.Sanitize(cs, 0, 3600, VaultGuard.Services.Security.VaultSecuritySettings.DefaultClipboardClearSeconds) : VaultGuard.Services.Security.VaultSecuritySettings.DefaultClipboardClearSeconds;
            LockOnSystemLock = VaultGuard.Services.Security.VaultSecuritySettings.ResolveLockOnSystemLock(
                localSettings.TryGetValue(VaultGuard.Services.Security.VaultSecuritySettings.LockOnSystemLockKey, out var lsl) && bool.TryParse(lsl, out var lb)
                    ? lb : VaultGuard.Services.Security.VaultSecuritySettings.DefaultLockOnSystemLock, Policy);
            QuickAccessHotkey = VaultGuard.WPF.Services.QuickAccess.Current;
            TwoFactorRememberMinutes = VaultGuard.WPF.Services.WpfSecuritySettings.TwoFactorRememberMinutes; // capped by policy
            // A choice the policy no longer allows (e.g. "Never") shows as the policy's maximum.
            if (!TimeoutOptions.Any(o => o.Value == SessionTimeoutMinutes) && Policy.AutoLockMaxMinutes is { } maxLock) SessionTimeoutMinutes = maxLock;
            if (!ClipboardOptions.Any(o => o.Value == ClipboardClearSeconds) && Policy.ClipboardClearMaxSeconds is { } maxClip) ClipboardClearSeconds = maxClip;
            AuthenticationMode = localSettings.TryGetValue("AuthMode", out var authMode) ? authMode : "Local Database";
            ApiBaseUrl = localSettings.TryGetValue("ApiBaseUrl", out var apiUrl) ? apiUrl : "https://localhost:7001/api";
            ApiKey = localSettings.TryGetValue("ApiKey", out var apiKey) ? apiKey : string.Empty;
            ApiClientId = localSettings.TryGetValue("ApiClientId", out var apiClientId) ? apiClientId : string.Empty;
            ApiClientSecret = localSettings.TryGetValue("ApiClientSecret", out var apiClientSecret) ? apiClientSecret : string.Empty;
            OnePasswordHost = localSettings.TryGetValue("OnePasswordConnectHost", out var opHost) ? opHost : string.Empty;
            OnePasswordToken = localSettings.TryGetValue("OnePasswordConnectToken", out var opTok) ? opTok : string.Empty;
            ApiDbServer = localSettings.TryGetValue("dbserver", out var dbServer) ? dbServer : string.Empty;
            ApiDbName = localSettings.TryGetValue("dbname", out var dbName) ? dbName : string.Empty;
            ApiDbUser = localSettings.TryGetValue("dbusername", out var dbUser) ? dbUser : string.Empty;
            ApiDbPassword = localSettings.TryGetValue("dbpassword", out var dbPassword) ? dbPassword : string.Empty;
            DatabaseProvider = localSettings.TryGetValue("DatabaseProvider", out var dbProvider) ? dbProvider : "SQLite";
            SqliteDatabasePath = localSettings.TryGetValue("SqliteDatabasePath", out var dbPath) ? dbPath : "passwordmanager.db";
            DatabaseConnectionString = localSettings.TryGetValue("DatabaseConnectionString", out var dbConn) ? dbConn : string.Empty;
            ExportPath = localSettings.TryGetValue("ExportPath", out var exportPath) ? exportPath
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "VaultGuardExport");
            SentryDsn = localSettings.TryGetValue("SentryDsn", out var sentryDsn) ? sentryDsn : string.Empty;
            UpdateManifestUrl = localSettings.TryGetValue("UpdateManifestUrl", out var umu) && !string.IsNullOrWhiteSpace(umu)
                ? umu
                : ReadAppSettingsManifestUrl();
            GoogleDriveClientId = localSettings.TryGetValue("GDriveClientId", out var gdId) ? gdId : string.Empty;
            NetworkPath = localSettings.TryGetValue("NetworkPath", out var np) ? np : string.Empty;
            NasRequireAuth = localSettings.TryGetValue("NasRequireAuth", out var nra) && bool.TryParse(nra, out var nraVal) && nraVal;
            NasUsername = localSettings.TryGetValue("NasUsername", out var nu) ? nu : string.Empty;
            NasPassword = localSettings.TryGetValue("NasPassword", out var npw) ? npw : string.Empty;
            FtpHost = localSettings.TryGetValue("FtpHost", out var fh) ? fh : string.Empty;
            FtpPort = localSettings.TryGetValue("FtpPort", out var fp) && int.TryParse(fp, out var fpVal) ? fpVal : 21;
            FtpUsername = localSettings.TryGetValue("FtpUsername", out var fu) ? fu : string.Empty;
            FtpPassword = localSettings.TryGetValue("FtpPassword", out var fpw) ? fpw : string.Empty;
            FtpRemoteDirectory = localSettings.TryGetValue("FtpRemoteDirectory", out var fd) ? fd : "/";
            FtpUseFtps = !localSettings.TryGetValue("FtpUseFtps", out var fs) || !bool.TryParse(fs, out var fsVal) || fsVal;
            EnableCloudBackup = localSettings.TryGetValue("EnableCloudBackup", out var ecb) && bool.TryParse(ecb, out var ecbVal) && ecbVal;
            if (localSettings.TryGetValue("SelectedCloudProvider", out var provStr) && int.TryParse(provStr, out var provInt))
                SelectedCloudProvider = (CloudBackupProvider)provInt;
            BackupScheduleInterval = localSettings.TryGetValue("BackupScheduleInterval", out var bsi) ? bsi : "Daily";
            EnablePasskeys = localSettings.TryGetValue("EnablePasskeys", out var ep) && bool.TryParse(ep, out var epVal) && epVal;
            RequireCodeOnVaultDelete = localSettings.TryGetValue("RequireCodeOnVaultDelete", out var rcv) && bool.TryParse(rcv, out var rcvVal) && rcvVal;
            NumberMatchApprovals = !localSettings.TryGetValue("NumberMatchApprovals", out var nma) || !bool.TryParse(nma, out var nmaVal) || nmaVal;
            RequireCodeOnItemDelete = localSettings.TryGetValue("RequireCodeOnItemDelete", out var rci) && bool.TryParse(rci, out var rciVal) && rciVal;

            // Check if Google Drive is already connected
            try
            {
                var gd = _serviceProvider.GetService<IGoogleDriveBackupService>();
                if (gd != null && await gd.HasStoredTokenAsync())
                {
                    GoogleDriveConnected = true;
                    GoogleDriveAccountInfo = gd.AccountInfo != null
                        ? $"Connected: {gd.AccountInfo.Email}"
                        : "Connected to Google Drive";
                }
            }
            catch (Exception ex) { _serviceProvider.GetService<ILogger<SettingsViewModel>>()?.LogWarning(ex, "Failed to check Google Drive connection status"); }

            // Check if OneDrive is already connected
            try
            {
                var od = _serviceProvider.GetService<IOneDriveBackupService>();
                if (od != null && await od.HasStoredTokenAsync())
                {
                    OneDriveConnected = true;
                    OneDriveAccountInfo = od.AccountInfo != null
                        ? $"Connected: {od.AccountInfo.Email}"
                        : "Connected to OneDrive";
                    _ = RefreshOneDriveStatusAsync();
                }
            }
            catch (Exception ex) { _serviceProvider.GetService<ILogger<SettingsViewModel>>()?.LogWarning(ex, "Failed to check OneDrive connection status"); }

            // Load existing save points if any cloud provider is already connected, so backups
            // made in a previous session show up immediately instead of only after a manual refresh.
            if (OneDriveConnected || GoogleDriveConnected)
                _ = LoadAvailableBackupsAsync();

            // Push the loaded FTP connection settings into the service so it's ready to use
            // immediately, without requiring the user to re-enter/re-test anything this session.
            try
            {
                var ftp = _serviceProvider.GetService<IFtpBackupService>();
                if (ftp != null && !string.IsNullOrWhiteSpace(FtpHost))
                {
                    ftp.SetConnectionSettings(new FtpConnectionSettings
                    {
                        Host = FtpHost,
                        Port = FtpPort,
                        Username = FtpUsername,
                        Password = FtpPassword,
                        RemoteDirectory = FtpRemoteDirectory,
                        UseFtps = FtpUseFtps
                    });
                }
            }
            catch (Exception ex) { _serviceProvider.GetService<ILogger<SettingsViewModel>>()?.LogWarning(ex, "Failed to apply saved FTP connection settings"); }

            // Enumerate mapped network drives and push any saved NAS connection into the service.
            try
            {
                RefreshMappedDrives();
                var nas = _serviceProvider.GetService<INetworkLocationBackupService>();
                if (nas != null && !string.IsNullOrWhiteSpace(NetworkPath))
                {
                    nas.SetConnectionSettings(new NetworkConnectionSettings
                    {
                        Path = NetworkPath,
                        RequireAuthentication = NasRequireAuth,
                        Username = NasUsername,
                        Password = NasPassword
                    });
                }
            }
            catch (Exception ex) { _serviceProvider.GetService<ILogger<SettingsViewModel>>()?.LogWarning(ex, "Failed to apply saved network location connection settings"); }

            ApplyTheme();
        }
        catch (Exception ex)
        {
            // Use defaults on error
            SelectedTheme = "System";
            SessionTimeoutMinutes = VaultGuard.Services.Security.VaultSecuritySettings.DefaultAutoLockMinutes;
            AuthenticationMode = "Local Database";
            ApiBaseUrl = "https://localhost:7001/api";
            ApiKey = string.Empty;
            ApiClientId = string.Empty;
            ApiClientSecret = string.Empty;
            ApiDbServer = string.Empty;
            ApiDbName = string.Empty;
            ApiDbUser = string.Empty;
            ApiDbPassword = string.Empty;
            DatabaseProvider = "SQLite";
            ExportPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "VaultGuardExport");
            ApplyTheme();
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task<bool> SaveSettingsAsync()
    {
        try
        {
            IsLoading = true;

            // Save settings to application data
            var localSettings = LoadLocalSettings();
            localSettings["SelectedTheme"] = SelectedTheme;
            localSettings[VaultGuard.Services.Security.VaultSecuritySettings.AutoLockMinutesKey] = SessionTimeoutMinutes.ToString();
            localSettings[VaultGuard.Services.Security.VaultSecuritySettings.ClipboardClearSecondsKey] = ClipboardClearSeconds.ToString();
            localSettings[VaultGuard.Services.Security.VaultSecuritySettings.LockOnSystemLockKey] = LockOnSystemLock.ToString();
            localSettings[VaultGuard.WPF.Services.QuickAccess.SettingKey] = QuickAccessHotkey;
            localSettings[VaultGuard.Services.Security.TwoFactorRemember.SettingKey] = TwoFactorRememberMinutes.ToString();
            localSettings["AuthMode"] = AuthenticationMode;
            localSettings["ApiBaseUrl"] = ApiBaseUrl;
            localSettings["ApiKey"] = ApiKey;
            localSettings["ApiClientId"] = ApiClientId;
            localSettings["ApiClientSecret"] = ApiClientSecret;
            localSettings["OnePasswordConnectHost"] = OnePasswordHost;
            localSettings["OnePasswordConnectToken"] = OnePasswordToken;
            localSettings["dbserver"] = ApiDbServer;
            localSettings["dbname"] = ApiDbName;
            localSettings["dbusername"] = ApiDbUser;
            localSettings["dbpassword"] = ApiDbPassword;
            localSettings["DatabaseProvider"] = DatabaseProvider;
            localSettings["SqliteDatabasePath"] = SqliteDatabasePath;
            localSettings["DatabaseConnectionString"] = DatabaseConnectionString;
            localSettings["ExportPath"] = ExportPath;
            localSettings["SentryDsn"] = SentryDsn;
            localSettings["UpdateManifestUrl"] = UpdateManifestUrl;
            localSettings["GDriveClientId"] = GoogleDriveClientId;
            localSettings["NetworkPath"] = NetworkPath;
            localSettings["NasRequireAuth"] = NasRequireAuth.ToString();
            localSettings["NasUsername"] = NasUsername;
            localSettings["NasPassword"] = NasPassword;
            localSettings["FtpHost"] = FtpHost;
            localSettings["FtpPort"] = FtpPort.ToString();
            localSettings["FtpUsername"] = FtpUsername;
            localSettings["FtpPassword"] = FtpPassword;
            localSettings["FtpRemoteDirectory"] = FtpRemoteDirectory;
            localSettings["FtpUseFtps"] = FtpUseFtps.ToString();
            localSettings["EnableCloudBackup"] = EnableCloudBackup.ToString();
            localSettings["SelectedCloudProvider"] = ((int)SelectedCloudProvider).ToString();
            localSettings["BackupScheduleInterval"] = BackupScheduleInterval;
            localSettings["EnablePasskeys"] = EnablePasskeys.ToString();
            localSettings["RequireCodeOnVaultDelete"] = RequireCodeOnVaultDelete.ToString();
            localSettings["NumberMatchApprovals"] = NumberMatchApprovals.ToString();
            localSettings["RequireCodeOnItemDelete"] = RequireCodeOnItemDelete.ToString();
            SaveLocalSettings(localSettings);

            // Apply theme immediately
            ApplyTheme();
            
            return true;
        }
        catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Warning("Recovered from a suppressed exception", ex); return false; }
        finally
        {
            IsLoading = false;
        }
    }

    private void ApplyTheme()
    {
        var theme = SelectedTheme switch
        {
            "Light" => AppTheme.Light,
            "Dark" => AppTheme.Dark,
            "System" => AppTheme.System,
            "High Contrast" => AppTheme.HighContrast,
            "Windows" => AppTheme.WindowsCustom,
            _ => AppTheme.System
        };

        ThemeHelper.SetTheme(theme);
    }

    public async Task<bool> ExportDataAsync()
    {
        try
        {
            IsLoading = true;
            await Task.Delay(2000); // Simulate export
            return true;
        }
        catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Warning("Recovered from a suppressed exception", ex); return false; }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task<bool> ChangePasswordAsync(string currentPassword, string newPassword)
    {
        try
        {
            IsLoading = true;
            // Simplified password change
            await Task.Delay(1000);
            return true;
        }
        catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Warning("Recovered from a suppressed exception", ex); return false; }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task<bool> ClearAllDataAsync()
    {
        try
        {
            IsLoading = true;
            // Simplified data clearing
            await Task.Delay(1000);
            return true;
        }
        catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Warning("Recovered from a suppressed exception", ex); return false; }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task LoadAvailableBackupsAsync()
    {
        try
        {
            var manager = _serviceProvider.GetService<CloudBackupManager>();
            if (manager == null) return;
            AvailableBackups = await manager.ListAllBackupsAsync();
            OnPropertyChanged(nameof(AvailableBackups));
            OnPropertyChanged(nameof(HasNoBackups));
        }
        catch (Exception ex)
        {
            ReportBackupError("LoadAvailableBackups", ex);
            AvailableBackups = new();
            OnPropertyChanged(nameof(AvailableBackups));
            OnPropertyChanged(nameof(HasNoBackups));
        }
    }

    // Set on every CreateCloudBackupAsync() failure — the real reason, surfaced by SettingsPage
    // instead of a generic message. Cleared at the start of each call.
    public string? LastBackupErrorMessage { get; private set; }
    public Exception? LastBackupException { get; private set; }

    public async Task<bool> CreateCloudBackupAsync(string masterPassword)
    {
        LastBackupErrorMessage = null;
        LastBackupException = null;
        try
        {
            IsLoading = true;
            var manager = _serviceProvider.GetService<CloudBackupManager>();
            if (manager == null)
            {
                LastBackupErrorMessage = "CloudBackupManager is not registered.";
                _serviceProvider.GetService<ILogger<SettingsViewModel>>()?.LogError("CreateCloudBackupAsync failed: CloudBackupManager is not registered.");
                return false;
            }
            var fileName = $"VaultGuard_{DateTime.UtcNow:yyyyMMdd_HHmmss}.pwmbackup";
            var result = await manager.CreateAndUploadBackupAsync(SelectedCloudProvider, masterPassword, fileName, "Manual backup");
            if (result.Success) await LoadAvailableBackupsAsync();
            else
            {
                LastBackupErrorMessage = result.ErrorMessage;
                _serviceProvider.GetService<ILogger<SettingsViewModel>>()?.LogError("CreateCloudBackupAsync failed: {Error}", result.ErrorMessage);
            }
            return result.Success;
        }
        catch (Exception ex)
        {
            LastBackupErrorMessage = ex.Message;
            LastBackupException = ex;
            _serviceProvider.GetService<ILogger<SettingsViewModel>>()?.LogError(ex, "CreateCloudBackupAsync failed");
            _serviceProvider.GetService<IExceptionReporter>()?.CaptureException(ex, new Dictionary<string, string> { ["operation"] = "CreateCloudBackup" });
            return false;
        }
        finally { IsLoading = false; }
    }

    public async Task<bool> ConnectGoogleDriveAsync()
    {
        try
        {
            IsLoading = true;
            var gd = _serviceProvider.GetService<IGoogleDriveBackupService>();
            if (gd == null) return false;
            var ok = await gd.ConnectWithOAuthAsync(GoogleDriveClientId, GoogleDriveClientSecret);
            if (ok)
            {
                GoogleDriveConnected = true;
                GoogleDriveAccountInfo = gd.AccountInfo != null
                    ? $"Connected: {gd.AccountInfo.Email}"
                    : "Connected to Google Drive";
                SaveCloudSettings();
            }
            return ok;
        }
        catch (Exception ex) { _serviceProvider.GetService<ILogger<SettingsViewModel>>()?.LogError(ex, "Failed to connect Google Drive"); return false; }
        finally { IsLoading = false; }
    }

    public async Task DisconnectGoogleDriveAsync()
    {
        var gd = _serviceProvider.GetService<IGoogleDriveBackupService>();
        if (gd != null) await gd.DisconnectAsync();
        GoogleDriveConnected = false;
        GoogleDriveAccountInfo = string.Empty;
        SaveCloudSettings();
    }

    // Set after every ConnectOneDriveAsync() call that returns false — the real reason from
    // IOneDriveBackupService.LastError, surfaced by SettingsPage instead of a generic message.
    public string? LastOneDriveError { get; private set; }

    public async Task<bool> ConnectOneDriveAsync()
    {
        LastOneDriveError = null;
        try
        {
            IsLoading = true;
            var od = _serviceProvider.GetService<IOneDriveBackupService>();
            if (od == null) { LastOneDriveError = "OneDrive backup service is not available."; return false; }
            // Personal accounts sign in seamlessly through VaultGuard's built-in app registration —
            // no client id/secret entry needed from the user.
            var ok = await od.ConnectPersonalAsync();
            if (ok)
            {
                OneDriveConnected = true;
                OneDriveAccountInfo = od.AccountInfo != null
                    ? $"Connected: {od.AccountInfo.Email}"
                    : "Connected to OneDrive";
                SaveCloudSettings();
                _ = RefreshOneDriveStatusAsync();
            }
            else
            {
                LastOneDriveError = od.LastError;
            }
            return ok;
        }
        catch (Exception ex) { LastOneDriveError = ex.Message; return false; }
        finally { IsLoading = false; }
    }

    public async Task DisconnectOneDriveAsync()
    {
        var od = _serviceProvider.GetService<IOneDriveBackupService>();
        if (od != null) await od.DisconnectAsync();
        OneDriveConnected = false;
        OneDriveAccountInfo = string.Empty;
        OneDriveOnline = null;
        SaveCloudSettings();
    }

    public async Task<bool> TestFtpConnectionAsync()
    {
        try
        {
            IsLoading = true;
            var ftp = _serviceProvider.GetService<IFtpBackupService>();
            if (ftp == null) return false;

            ftp.SetConnectionSettings(new FtpConnectionSettings
            {
                Host = FtpHost,
                Port = FtpPort,
                Username = FtpUsername,
                Password = FtpPassword,
                RemoteDirectory = FtpRemoteDirectory,
                UseFtps = FtpUseFtps
            });

            var ok = await ftp.TestConnectionAsync();
            FtpStatus = ok ? "Connected — ready to back up." : "Connection failed — check host, credentials, and port.";
            if (ok) SaveCloudSettings();
            return ok;
        }
        catch (Exception ex)
        {
            FtpStatus = $"Connection failed: {ex.Message}";
            return false;
        }
        finally { IsLoading = false; }
    }

    public Task ChooseNetworkLocationAsync() => Task.CompletedTask;

    /// <summary>Re-reads the machine's mapped network drives so the NAS target picker is current.</summary>
    public void RefreshMappedDrives()
    {
        try
        {
            var nas = _serviceProvider.GetService<INetworkLocationBackupService>();
            MappedDrives = nas?.GetMappedDrives().ToList() ?? new List<MappedDriveInfo>();
        }
        catch (Exception ex) { _serviceProvider.GetService<ILogger<SettingsViewModel>>()?.LogWarning(ex, "Failed to refresh mapped drives"); MappedDrives = new List<MappedDriveInfo>(); }
        OnPropertyChanged(nameof(MappedDrives));
    }

    /// <summary>Applies the NAS path + optional credentials and confirms the share is reachable.</summary>
    public async Task<bool> TestNasConnectionAsync()
    {
        try
        {
            IsLoading = true;
            var nas = _serviceProvider.GetService<INetworkLocationBackupService>();
            if (nas == null) return false;

            if (string.IsNullOrWhiteSpace(NetworkPath))
            {
                NasStatus = "Enter a UNC path (\\\\server\\share) or pick a mapped drive first.";
                return false;
            }

            nas.SetConnectionSettings(new NetworkConnectionSettings
            {
                Path = NetworkPath,
                RequireAuthentication = NasRequireAuth,
                Username = NasUsername,
                Password = NasPassword
            });

            var ok = await nas.TestConnectionAsync();
            NasStatus = ok ? "Connected — ready to back up." : "Could not reach the location — check the path and credentials.";
            if (ok) SaveCloudSettings();
            return ok;
        }
        catch (Exception ex)
        {
            NasStatus = $"Connection failed: {ex.Message}";
            return false;
        }
        finally { IsLoading = false; }
    }

    public async Task<bool> RestoreFromFileAsync(string filePath, string masterPassword)
    {
        try
        {
            IsLoading = true;
            var manager = _serviceProvider.GetService<CloudBackupManager>();
            if (manager == null) return false;
            return await manager.RestoreFromFileAsync(filePath, masterPassword);
        }
        catch (Exception ex)
        {
            ReportBackupError("RestoreFromFile", ex);
            return false;
        }
        finally { IsLoading = false; }
    }

    public async Task<bool> RestoreCloudBackupAsync(CloudBackupInfo backup, string masterPassword)
    {
        try
        {
            IsLoading = true;
            var manager = _serviceProvider.GetService<CloudBackupManager>();
            if (manager == null) return false;
            var rawData = await manager.DownloadBackupDataAsync(backup);
            if (rawData == null) return false;
            var backupSvc = _serviceProvider.GetService<IDatabaseBackupService>();
            if (backupSvc == null) return false;
            return await backupSvc.RestoreFullAsync(rawData, masterPassword);
        }
        catch (Exception ex)
        {
            ReportBackupError("RestoreCloudBackup", ex);
            return false;
        }
        finally { IsLoading = false; }
    }

    public async Task<bool> DeleteCloudBackupAsync(CloudBackupInfo backup)
    {
        try
        {
            if (!await VaultGuard.WPF.Helpers.SecurityGateHelper.RequireCodeForActionAsync(
                    _serviceProvider, VaultGuard.WPF.Helpers.SecurityGateHelper.GateAction.CloudBackupDelete))
            {
                return false;
            }

            var manager = _serviceProvider.GetService<CloudBackupManager>();
            if (manager == null) return false;
            var ok = await manager.DeleteBackupAsync(backup.Provider, backup.Id);
            if (ok) await LoadAvailableBackupsAsync();
            return ok;
        }
        catch (Exception ex)
        {
            ReportBackupError("DeleteCloudBackup", ex);
            return false;
        }
    }

    // Logs + Sentry-reports a backup failure from the view-model layer.
    private void ReportBackupError(string operation, Exception ex)
    {
        _serviceProvider.GetService<ILogger<SettingsViewModel>>()?.LogError(ex, "{Operation} failed", operation);
        _serviceProvider.GetService<IExceptionReporter>()?.CaptureException(ex,
            new Dictionary<string, string> { ["operation"] = operation });
    }

    /// <summary>
    /// Exports the signed-in user's logins to a browser-importable CSV and asks where to save it. (This was a
    /// stub that reported success without exporting anything.) The CSV is plaintext by nature — the caller
    /// warns the user first.
    /// </summary>
    public async Task<ExportResult> ExportToBrowserAsync(string format)
    {
        if (!Enum.TryParse<BrowserExportFormat>(format, ignoreCase: true, out var fmt))
            return new ExportResult { Success = false, ErrorMessage = $"Unsupported browser: {format}" };
        var svc = _serviceProvider.GetService<IDatabaseBackupService>();
        if (svc == null) return new ExportResult { Success = false, ErrorMessage = "Export is unavailable." };

        var result = await svc.ExportToBrowserAsync(fmt);
        if (!result.Success || result.ExportData == null)
            return new ExportResult { Success = false, ErrorMessage = result.ErrorMessage ?? "Export failed." };

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = $"Save passwords for {format}",
            FileName = $"VaultGuard-{format}-passwords-{DateTime.Now:yyyyMMdd}.csv",
            Filter = "CSV file (*.csv)|*.csv",
            DefaultExt = ".csv"
        };
        if (dialog.ShowDialog() != true)
            return new ExportResult { Success = false, ErrorMessage = "Export cancelled." };

        await System.IO.File.WriteAllTextAsync(dialog.FileName, result.ExportData, new System.Text.UTF8Encoding(false));
        return new ExportResult { Success = true, ExportedCount = result.ExportedCount };
    }

    private void SaveCloudSettings()
    {
        var s = LoadLocalSettings();
        s["GDriveClientId"] = GoogleDriveClientId;
        s["GDriveClientSecret"] = GoogleDriveClientSecret;
        s["NetworkPath"] = NetworkPath;
        s["NasRequireAuth"] = NasRequireAuth.ToString();
        s["NasUsername"] = NasUsername;
        s["NasPassword"] = NasPassword;
        s["FtpHost"] = FtpHost;
        s["FtpPort"] = FtpPort.ToString();
        s["FtpUsername"] = FtpUsername;
        s["FtpPassword"] = FtpPassword;
        s["FtpRemoteDirectory"] = FtpRemoteDirectory;
        s["FtpUseFtps"] = FtpUseFtps.ToString();
        s["EnableCloudBackup"] = EnableCloudBackup.ToString();
        s["SelectedCloudProvider"] = ((int)SelectedCloudProvider).ToString();
        s["BackupScheduleInterval"] = BackupScheduleInterval;
        SaveLocalSettings(s);
    }

    public class ExportResult
    {
        public bool Success { get; set; }
        public int ExportedCount { get; set; }
        public string? ErrorMessage { get; set; }
    }
}

public class CloudProviderDisplayItem
{
    public CloudBackupProvider Provider { get; set; }
    public string DisplayName { get; set; } = string.Empty;
}

public class BackupScheduleItem
{
    public string Interval { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
}
