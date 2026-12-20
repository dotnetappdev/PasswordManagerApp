using Microsoft.EntityFrameworkCore;
using VaultGuard.DAL;
using VaultGuard.Services;
using VaultGuard.Services.Interfaces;
using VaultGuard.Services.Services;
using VaultGuard.Imports.Interfaces;
using VaultGuard.Imports.Services;
using Microsoft.Extensions.Configuration;
using VaultGuard.Crypto.Extensions;
using VaultGuard.App.Services;
using Microsoft.AspNetCore.Identity;
using VaultGuard.Models;
using Microsoft.Extensions.Logging;
using MudBlazor.Services;
using VaultGuard.Components.Shared.Services;
using VaultGuard.ExceptionReporting.Sentry;

namespace VaultGuard.App;

public static class MauiProgram
{



	public static MauiApp CreateMauiApp()
	{

		AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
		{
			var ex = (Exception)e.ExceptionObject;
			// Log or handle ex here

			SentrySdk.CaptureException(ex);

		};
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			 .UseSentry(options =>
			 {
				 // The DSN is the only required setting.
				 options.Dsn = "https://2568541e9ea54d5f8065ac285c9dc960@o4503936128909312.ingest.us.sentry.io/4509779753762816";

				 // Use debug mode if you want to see what the SDK is doing.
				 // Debug messages are written to stdout with Console.Writeline,
				 // and are viewable in your IDE's debug console or with 'adb logcat', etc.
				 // This option is not recommended when deploying your application.
				 options.Debug = true;

				 // Other Sentry options can be set here.
			 })
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
				fonts.AddFont("Segoe-UI.ttf", "SegoeUI");
			});

		builder.Services.AddMauiBlazorWebView();

		// Add MudBlazor services
		builder.Services.AddMudServices();

		// Add configuration
		builder.Configuration.AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);

		// Exception reporting (Sentry-backed, swappable via IExceptionReporter)
		builder.Services.AddSentryExceptionReporting(builder.Configuration["ExceptionReporting:SentryDsn"], "Mobile");

		// Register crypto services (needed for database configuration)
		builder.Services.AddCryptographyServices();

		// Register platform service
		builder.Services.AddSingleton<ThemeService>();
		builder.Services.AddSingleton<IPlatformService, MauiPlatformService>();
		builder.Services.AddSingleton<ISecureStorageService, MauiSecureStorageService>();

		// Register database configuration service
		builder.Services.AddScoped<IDatabaseConfigurationService, DatabaseConfigurationService>();
		builder.Services.AddSingleton<IAppSettingsService, AppSettingsService>();
		builder.Services.AddScoped<DynamicDatabaseContextFactory>();

		// Configure database context with default SQLite (will be reconfigured after setup)
		// Create a temporary platform service to get the default path
		var tempPlatformService = new MauiPlatformService();
		var appDataDir = tempPlatformService.GetAppDataDirectory();
		var defaultDbPath = Path.Combine(appDataDir, "passwordmanager.db");
		
		// Ensure directory exists
		if (!Directory.Exists(appDataDir))
		{
			Directory.CreateDirectory(appDataDir);
		}

		builder.Services.AddDbContext<VaultGuardDbContext>(options =>
			options.UseSqlite($"Data Source={defaultDbPath}"));

		// Map the DbContext interfaces to the single concrete context (mirrors VaultGuard.Web/Program.cs) so
		// services that depend on them resolve — notably TwoFactorService, which injects
		// IVaultGuardDbContext and otherwise fails to activate when the 2FA code step renders.
		builder.Services.AddScoped<VaultGuard.DAL.Interfaces.IVaultGuardDbContext>(sp =>
			sp.GetRequiredService<VaultGuardDbContext>());
		builder.Services.AddScoped<VaultGuard.DAL.Interfaces.IVaultGuardDbContextApp>(sp =>
			sp.GetRequiredService<VaultGuardDbContext>());

		// Add Identity services
		builder.Services.AddIdentityCore<ApplicationUser>(options =>
		{
			options.SignIn.RequireConfirmedAccount = false;
			options.Password.RequireDigit = true;
			options.Password.RequiredLength = 8;
			options.Password.RequireNonAlphanumeric = false;
			options.Password.RequireUppercase = true;
			options.Password.RequireLowercase = true;
		})
		.AddRoles<ApplicationRole>()
		.AddEntityFrameworkStores<VaultGuardDbContext>();

		// Fix for CS0246: Correct the interface name from 'IPasswordItemIterface' to 'IPasswordItemService'  
		builder.Services.AddScoped<IPasswordItemService, PasswordItemService>();
		builder.Services.AddScoped<IAttachmentService, VaultGuard.Services.Services.AttachmentService>();
		builder.Services.AddScoped<VaultGuard.Services.Services.IItemHistoryService, VaultGuard.Services.Services.ItemHistoryService>();
		builder.Services.AddScoped<VaultGuard.Services.Sharing.SharedVaultService>();
		// "Ask for the authenticator code" window: remembered in memory, so closing the app always asks again.
		builder.Services.AddSingleton(sp => new VaultGuard.Services.Security.TwoFactorTrust(
			new VaultGuard.Services.Security.MemoryTwoFactorTrustStore(),
			() => VaultGuard.Services.Security.TwoFactorRemember.Resolve(
				VaultGuard.Services.Security.TwoFactorRemember.Stored(sp.GetRequiredService<IAppSettingsService>()),
				VaultGuard.Services.Security.VaultGuardPolicy.Read())));
		builder.Services.AddSingleton<VaultGuard.Components.Shared.Services.IAttachmentOpener, VaultGuard.App.Services.MauiAttachmentOpener>();
		VaultGuard.App.Services.MauiAttachmentOpener.CleanUp();
		// Register services
		builder.Services.AddScoped<ITagService, TagService>();
		builder.Services.AddScoped<ICategoryInterface, CategoryService>();
		builder.Services.AddScoped<ICollectionService, CollectionService>();
		builder.Services.AddScoped<IAuthService, IdentityAuthService>();
		builder.Services.AddScoped<IPasswordRevealService, PasswordRevealService>();
		// Security Center: vault health and the Have I Been Pwned breach check (as in WPF and Web).
		builder.Services.AddSingleton<IPasswordStrengthService, VaultGuard.Services.Services.PasswordStrengthService>();
		builder.Services.AddSingleton<ISecurityAuditService, VaultGuard.Services.Services.SecurityAuditService>();
		builder.Services.AddSingleton<VaultGuard.Services.Services.ISiteSecurityDirectory>(_ => new VaultGuard.Services.Services.SiteSecurityDirectory(Path.Combine(FileSystem.CacheDirectory, "VaultGuard")));
		builder.Services.AddSingleton<IBreachCheckService, VaultGuard.Services.Services.HibpBreachCheckService>();
		// Copies vault values and wipes them after the "Clear clipboard after" setting.
		builder.Services.AddScoped<VaultGuard.Components.Shared.Services.SecureClipboard>();
		// Lets platform code (device lock, app backgrounded) lock the vault UI.
		builder.Services.AddSingleton<VaultGuard.Services.Security.VaultLockSignal>();
		// Scope every vault query to the owner of the unlocked session (profiles share this database).
		builder.Services.AddScoped<VaultGuard.Services.Security.ICurrentVaultUser, VaultGuard.Services.Security.SessionVaultUser>();
		builder.Services.AddScoped<IAppSyncService, AppSyncService>();
		builder.Services.AddScoped<IAppStartupService, AppStartupService>();
		builder.Services.AddScoped<IDatabaseMigrationService, DatabaseMigrationService>();
		builder.Services.AddScoped<IUserProfileService, UserProfileService>();
		// Singleton: one person's device, and the browser link (MauiBrowserLink) must see the vault the user
		// unlocked in the UI — a scoped store would be a different, empty instance outside the BlazorWebView.
		builder.Services.AddSingleton<IVaultSessionService, VaultSessionService>();
		builder.Services.AddScoped<IPasscodeService, PasscodeService>();
		builder.Services.AddScoped<IVaultService, VaultService>();
		builder.Services.AddScoped<IAuditLogService, AuditLogService>();
		builder.Services.AddScoped<ITwoFactorService, TwoFactorService>();
		builder.Services.AddScoped<IDeviceService, DeviceService>();
		// Injected by shared pages MAUI routes to (Vault, Settings, ChildManagement) but previously never
		// registered here, so opening those pages threw "An unhandled error has occurred". Mirrors Web.
		builder.Services.AddSingleton<ITotpService, TotpService>();
		// QR codes (sharing Wi-Fi with guests, authenticator setup).
		builder.Services.AddSingleton<IQrCodeService, QrCodeService>();
		builder.Services.AddScoped<IApiKeySqliteMirror, ApiKeySqliteMirrorService>();
		builder.Services.AddScoped<IApiKeyService, ApiKeyService>();
		builder.Services.AddScoped<IDatabaseResetService, DatabaseResetService>();
		builder.Services.AddScoped<IPermissionService, PermissionService>();
		// PasskeyService needs IPasswordEncryptionService and CustomFieldService needs IDatabaseContextFactory;
		// neither was registered, so the passkey and custom-field screens failed to open.
		builder.Services.AddScoped<IPasswordEncryptionService, PasswordEncryptionService>();
		builder.Services.AddScoped<IDatabaseContextFactory>(_ => new SqliteFileDatabaseContextFactory(defaultDbPath));

		// Identity data seeder + the on-demand default-account seeder (used by the shared login screen's
		// "Create default accounts" button — mirrors VaultGuard.Web's registration exactly).
		builder.Services.AddScoped<VaultGuard.DAL.Seed.IdentityDataSeeder>();
		builder.Services.AddScoped<VaultGuard.Services.Interfaces.IDefaultAccountSeeder, VaultGuard.App.Services.MauiDefaultAccountSeeder>();

		// "Remember this device" master-key cache (platform SecureStorage) so a 2FA-enabled
		// account can sign in code-only on a trusted device.
		builder.Services.AddScoped<VaultGuard.Components.Shared.Services.IMasterKeyCacheService, VaultGuard.App.Services.MauiMasterKeyCacheService>();
		// Emergency access between accounts in this app's database (records next to it, under AppData/emergency).
		builder.Services.AddSingleton(sp => new VaultGuard.Services.Emergency.EmergencyAccessService(
			Path.Combine(appDataDir, "emergency"), sp.GetRequiredService<VaultGuard.Crypto.Interfaces.IPasswordCryptoService>()));
		builder.Services.AddScoped<VaultGuard.Components.Shared.Services.EmergencySession>();
		// Secure sharing: links are created on the Vault Guard server set in Settings → Sync (with the app's API key).
		builder.Services.AddScoped<VaultGuard.Components.Shared.Services.ISecureShareService>(sp =>
			new VaultGuard.Components.Shared.Services.ApiSecureShareService(sp.GetRequiredService<IAppSettingsService>(), new HttpClient()));
#if WINDOWS
		// Unlock with Windows Hello (as in the WPF app); the master key stays in DPAPI-backed SecureStorage.
		builder.Services.AddSingleton<VaultGuard.Components.Shared.Services.IDeviceUnlock, VaultGuard.App.Services.WindowsHelloUnlock>();
		// SSH agent (Settings → SSH agent), as in the WPF app: serves vault SSH keys to ssh / git on the openssh-ssh-agent pipe.
		builder.Services.AddSingleton<VaultGuard.Components.Shared.Services.SshAgentHost>();
#elif ANDROID
		// Unlock with fingerprint / face (BiometricPrompt); the master key stays in Keystore-backed SecureStorage.
		builder.Services.AddSingleton<VaultGuard.Components.Shared.Services.IDeviceUnlock, VaultGuard.App.Services.AndroidBiometricUnlock>();
#elif IOS
		// Unlock with Face ID / Touch ID (LocalAuthentication); the master key stays in Keychain-backed SecureStorage.
		builder.Services.AddSingleton<VaultGuard.Components.Shared.Services.IDeviceUnlock, VaultGuard.App.Services.AppleBiometricUnlock>();
#endif
		// Fido2 (WebAuthn) — required by PasskeyService. MAUI runs as a Blazor hybrid WebView, so
		// the "origin" is the WebView's local origin; full platform WebAuthn in a hybrid WebView is
		// limited, but registering this keeps the DI graph valid so IPasskeyService resolves (vault/
		// site passkeys, passkey status and local biometric unlock all work).
		builder.Services.AddScoped<Fido2NetLib.IFido2>(_ =>
			new Fido2NetLib.Fido2(new Fido2NetLib.Fido2Configuration
			{
				ServerDomain = "0.0.0.0",
				ServerName = "VaultGuard",
				Origins = new HashSet<string> { "https://0.0.0.0", "app://0.0.0.0", "https://localhost" },
				TimestampDriftTolerance = 300000
			}));
		builder.Services.AddScoped<IPasskeyService, PasskeyService>();
		builder.Services.AddScoped<ICustomFieldService, CustomFieldService>();

		// Register sync services
		builder.Services.AddHttpClient();

		// Register import services
		builder.Services.AddSingleton<PluginDiscoveryService>();
		builder.Services.AddScoped<IImportService, ImportService>();
		// The importers this app ships (registered explicitly so the Import page always lists them).
		builder.Services.AddSingleton<IPasswordImportProvider, VaultGuardImports.OnePassword.Providers.OnePasswordImportProvider>();

		// Add QuickGrid

#if DEBUG
		builder.Services.AddBlazorWebViewDeveloperTools();
		builder.Logging.SetMinimumLevel(LogLevel.Debug);
#endif
		builder.Logging.AddProvider(new VaultGuard.Services.Logging.FileLoggerProvider(minLevel: LogLevel.Debug));

		var app = builder.Build();

		// Route the AppLogger facade through the configured logging pipeline (Debug + durable file logs).
		VaultGuard.Services.Logging.AppLogger.Initialize(
			app.Services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>());

		// Ensure the local SQLite schema exists and seed demo data (default accounts + Personal vault +
		// sample passwords) on first run, mirroring VaultGuard.Web's startup so the account switcher and
		// dashboard aren't empty on a fresh install. Unlike the web host (which seeds roles only and lets
		// the user click "Create default accounts"), mobile seeds the default accounts immediately since
		// there's no shared desktop database to fall back to.
		SeedDatabaseAsync(app.Services).GetAwaiter().GetResult();

		// Travel mode: hide vaults not marked safe for travel (see VaultGuard.Services/Security/TravelMode).
		VaultGuard.Services.Security.TravelMode.Load(app.Services.GetRequiredService<IAppSettingsService>());

		// Browser extension link (Windows): registered with the browsers on every start, so updates keep it current.
		VaultGuard.App.Services.MauiBrowserLink.Start(app.Services);
#if WINDOWS
		_ = app.Services.GetRequiredService<VaultGuard.Components.Shared.Services.SshAgentHost>().ApplyAsync();
#endif
		// Lock when Windows locks / the PC sleeps, or (phones) when the app goes to the background.
		VaultGuard.App.Services.MauiDeviceLock.Start(app.Services);

		return app;
	}

	private static async Task SeedDatabaseAsync(IServiceProvider services)
	{
		using var scope = services.CreateScope();
		var sp = scope.ServiceProvider;

		try
		{
			var dbContext = sp.GetRequiredService<VaultGuardDbContext>();
			await dbContext.Database.EnsureCreatedAsync();

			// EnsureCreated is a no-op on an existing database, so a local DB created by an older build is
			// missing newer columns/tables (e.g. AspNetUsers.TenantId, Tenants). Every Identity
			// query then throws "no such column" and the BlazorWebView shows "An unhandled error has occurred".
			// Apply the same idempotent schema upgrade WPF and the Web host run on every startup. Kept in its
			// own try/catch so a guard failure is logged without skipping seeding.
			try
			{
				await SqliteSchemaGuard.EnsureVaultSchemaAsync(
					dbContext,
					sp.GetService<ILoggerFactory>()?.CreateLogger("SqliteSchemaGuard"));
			}
			catch (Exception guardEx)
			{
				VaultGuard.Services.Logging.AppLogger.Error("MAUI schema upgrade failed", guardEx);
			}

			var migrationService = sp.GetService<IDatabaseMigrationService>();
			if (migrationService != null)
			{
				await migrationService.EnsurePasswordItemTagsTableExistsAsync();
			}

			var identitySeeder = sp.GetRequiredService<VaultGuard.DAL.Seed.IdentityDataSeeder>();
			await identitySeeder.SeedAsync(includeDefaultUsers: true);

			if (!await dbContext.PasswordItems.AnyAsync())
			{
				var seedUserId =
					await dbContext.Users
						.Where(u => u.Email == "user@passwordmanager.local")
						.Select(u => u.Id)
						.FirstOrDefaultAsync()
					?? await dbContext.Users.Select(u => u.Id).FirstOrDefaultAsync()
					?? VaultGuard.DAL.Seed.TestDataSeeder.TestUserId;

				VaultGuard.DAL.Seed.TestDataSeeder.SeedTestData(dbContext, seedUserId);
			}

			VaultGuard.Services.Logging.AppLogger.Info("MAUI database schema ensured and demo data seeded");
		}
		catch (Exception ex)
		{
			VaultGuard.Services.Logging.AppLogger.Error("MAUI startup seeding failed", ex);
		}
	}

}
