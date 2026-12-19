using Microsoft.Extensions.DependencyInjection;
using VaultGuard.DAL;
using VaultGuard.Services.Interfaces;
using VaultGuard.Services.Security;
using VaultGuard.Services.Services;

namespace VaultGuard.WPF.Services;

/// <summary>
/// Runs the weekly Watchtower check in the desktop app: after unlocking, and every few hours while the vault stays
/// open. It reads the vault through its own database context (so it never collides with the page you're on),
/// decrypts in memory, and shows a notification only for problems that are new since the last check.
/// </summary>
internal static class WpfWatchtower
{
    public static readonly IWatchtowerStateStore Store = new FileWatchtowerStateStore();
    private static int _running;

    public static async Task<WatchtowerRun?> RunAsync(IServiceProvider services, string userId, bool force, CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return null;
        try
        {
            var state = Store.Load(userId);
            if (!force && !WatchtowerAlerts.IsDue(state, DateTime.UtcNow)) return null;

            var audit = services.GetService<ISecurityAuditService>();
            var reveal = services.GetService<IPasswordRevealService>();
            if (audit == null || reveal == null) return null;

            using var scope = services.CreateScope();
            var items = (await new VaultGuard.Services.PasswordItemService(
                scope.ServiceProvider.GetRequiredService<VaultGuardDbContext>(),
                services.GetService<ICurrentVaultUser>()).GetAllAsync()).ToList();
            var sessionId = await (services.GetService<ISecureStorageService>()?.GetAsync("sessionId") ?? Task.FromResult<string?>(null)) ?? "";
            var readable = items.Where(i => reveal.OpenItem(i, sessionId)).ToList();
            if (readable.Count == 0) return null; // empty or locked meanwhile: don't count it as this week's check

            var run = await new WatchtowerAlerts(audit, services.GetService<IBreachCheckService>())
                .RunAsync(readable, state, DateTime.UtcNow, ct);
            Store.Save(userId, state);
            return run;
        }
        catch (Exception ex)
        {
            VaultGuard.Services.Logging.AppLogger.Warning("Watchtower check failed", ex);
            return null;
        }
        finally { Interlocked.Exchange(ref _running, 0); }
    }

    /// <summary>Shows what a run found (nothing when there's nothing new).</summary>
    public static void Notify(WatchtowerRun? run, bool manual = false)
    {
        if (run == null) return;
        if (run.Summary is { } text)
        {
            ToastService.Instance.Show(text + " Open Security Center to fix.", ToastType.Warning, "Watchtower", 9000);
            TrayNotify?.Invoke("Watchtower", text);
        }
        else if (manual)
            ToastService.Instance.Success(run.Issues.Count == 0 ? "Watchtower: all clear." : $"Watchtower: nothing new ({run.Issues.Count} known issue(s) in Security Center).");
        if (manual && run.BreachCheckFailed)
            ToastService.Instance.Show("The breach check couldn't reach Have I Been Pwned; it will try again next time.", ToastType.Info);
    }

    /// <summary>Set by the main window to also show a Windows notification from the tray icon.</summary>
    public static Action<string, string>? TrayNotify { get; set; }
}
