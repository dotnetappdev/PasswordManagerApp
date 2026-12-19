using System.Collections.Concurrent;
using System.Globalization;
using VaultGuard.Services.Interfaces;

namespace VaultGuard.Services.Security;

/// <summary>
/// "Ask for the authenticator code: every time / after 30 minutes / after 1 hour / once per sign-in". After a code
/// is accepted on this device, unlocking again within that window skips the code step. The master password (or
/// Windows Hello / biometrics) is still required, so a locked vault never opens with nothing. Desktop and phone
/// apps only: the web app always asks, because a server can't tell one browser from another.
/// </summary>
public static class TwoFactorRemember
{
    /// <summary>Settings key (minutes; 0 = every time; -1 = until you sign out of the device / close the app).</summary>
    public const string SettingKey = "TwoFactorRememberMinutes";
    public const int EveryTime = 0;
    public const int UntilSignOut = -1;
    public const int Default = EveryTime;

    public static readonly int[] Choices = { EveryTime, 30, 60, UntilSignOut };

    /// <summary>The choices to offer, without any longer than an organization allows.</summary>
    public static int[] ChoicesFor(VaultGuardPolicy? policy) =>
        Choices.Where(c => Resolve(c, policy ?? VaultGuardPolicy.None) == c).ToArray();

    public static int Stored(IAppSettingsService settings) => Sanitize(settings.GetInt(SettingKey, Default));

    public static int Sanitize(int minutes) => minutes == UntilSignOut || (minutes >= 0 && minutes <= 24 * 60) ? minutes : Default;

    /// <summary>The window that applies: the user's choice, capped by policy (TwoFactorRememberMaxMinutes; 0 = always ask).</summary>
    public static int Resolve(int stored, VaultGuardPolicy policy)
    {
        stored = Sanitize(stored);
        if (policy.TwoFactorRememberMaxMinutes is not { } max) return stored;
        return stored == UntilSignOut || stored > max ? max : stored;
    }

    public static string Describe(int minutes, bool windows = true) => minutes switch
    {
        EveryTime => "Every time I unlock",
        UntilSignOut => windows ? "Once until I sign out of Windows" : "Once until I close the app",
        60 => "Once an hour",
        _ when minutes % 60 == 0 => $"Once every {minutes / 60} hours",
        _ => $"Once every {minutes} minutes"
    };

    /// <summary>Whether a code accepted at <paramref name="verifiedAtUtc"/> still covers an unlock at <paramref name="nowUtc"/>.</summary>
    public static bool Covers(DateTime? verifiedAtUtc, int minutes, DateTime nowUtc)
    {
        if (verifiedAtUtc is not { } at || minutes == EveryTime) return false;
        if (at > nowUtc.AddMinutes(1)) return false;            // clock moved back, or a forged future time
        if (minutes == UntilSignOut) return true;                 // the store itself ends with the sign-in session
        return nowUtc - at < TimeSpan.FromMinutes(minutes);
    }
}

/// <summary>Where the "code accepted at" time is kept for each user. The WPF app uses a volatile, DPAPI-protected
/// registry key (gone when you sign out of Windows); the phone app keeps it in memory (gone when the app closes).</summary>
public interface ITwoFactorTrustStore
{
    string? Get(string userId);
    void Set(string userId, string? value);
}

public sealed class MemoryTwoFactorTrustStore : ITwoFactorTrustStore
{
    private readonly ConcurrentDictionary<string, string> _values = new();
    public string? Get(string userId) => _values.TryGetValue(userId, out var v) ? v : null;
    public void Set(string userId, string? value)
    {
        if (value == null) _values.TryRemove(userId, out _); else _values[userId] = value;
    }
}

/// <summary>Remembers accepted authenticator codes for the window the user chose.</summary>
public sealed class TwoFactorTrust
{
    private readonly ITwoFactorTrustStore _store;
    private readonly Func<int> _minutes;
    private readonly Func<DateTime> _clock;

    /// <param name="minutes">Reads the window in force each time (so a change in settings applies at once).</param>
    public TwoFactorTrust(ITwoFactorTrustStore store, Func<int> minutes, Func<DateTime>? utcNow = null)
    {
        _store = store;
        _minutes = minutes;
        _clock = utcNow ?? (() => DateTime.UtcNow);
    }

    public int Minutes => TwoFactorRemember.Sanitize(_minutes());

    /// <summary>True when the authenticator code can be skipped for this unlock.</summary>
    public bool IsTrusted(string? userId)
    {
        if (string.IsNullOrEmpty(userId)) return false;
        try
        {
            var raw = _store.Get(userId);
            DateTime? at = long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                           && ticks > 0 && ticks <= DateTime.MaxValue.Ticks
                ? new DateTime(ticks, DateTimeKind.Utc) : null;
            return TwoFactorRemember.Covers(at, Minutes, _clock());
        }
        catch (Exception ex)
        {
            VaultGuard.Services.Logging.AppLogger.Warning("Couldn't read the remembered authenticator check", ex);
            return false;
        }
    }

    /// <summary>Call after a code (or recovery code) is accepted.</summary>
    public void Remember(string? userId)
    {
        if (string.IsNullOrEmpty(userId)) return;
        try
        {
            if (Minutes == TwoFactorRemember.EveryTime) { _store.Set(userId, null); return; }
            _store.Set(userId, _clock().Ticks.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Warning("Couldn't remember the authenticator check", ex); }
    }

    public void Forget(string? userId)
    {
        if (string.IsNullOrEmpty(userId)) return;
        try { _store.Set(userId, null); } catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Warning("Couldn't clear the authenticator check", ex); }
    }
}
