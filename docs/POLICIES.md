# Auto-lock, clipboard and organization policies

Vault Guard locks the vault after a period of inactivity and wipes copied values from the clipboard. Users
choose both under **Settings → Security** (WPF), **Settings → Lock & Clipboard** (MAUI), or **Settings →
Security → Session & Lock** (web). On Windows an administrator can also enforce limits through Group Policy.

## "Same as Windows"

In the Windows apps, **Auto-lock after → Same as Windows** makes Vault Guard follow the lock timeout Windows
itself enforces:

| Windows setting | Where it's set | Read from |
|---|---|---|
| **Interactive logon: Machine inactivity limit** | Group Policy: Computer Configuration → Windows Settings → Security Settings → Local Policies → Security Options | `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\InactivityTimeoutSecs` |
| **Password-protected screen saver** ("On resume, display logon screen") and its wait time | Settings → Personalization → Lock screen → Screen saver, or Group Policy (User Configuration → Administrative Templates → Control Panel → Personalization) | The effective values Windows reports (`SystemParametersInfo`), so Group Policy overrides are included |

If both are set, the shorter one applies, because that's when Windows actually locks. If neither is set,
Windows doesn't lock on its own after a period of inactivity, so Vault Guard uses its default (15 minutes).
Settings shows a line explaining which timeout is in force.

Separately, **Lock when Windows locks or the PC sleeps** (on by default in WPF) locks Vault Guard whenever
Windows locks for any reason: Win+L, sleep, "require sign-in after the display turns off", Dynamic Lock or
switching user.

> In the MAUI app, "Same as Windows" uses Windows' timeout, but measures inactivity inside the app.

## Locking when Windows or the device locks

| App | Locks when | Setting |
|---|---|---|
| WPF | Windows is locked (Win+L, Ctrl+Alt+Del → Lock, screen-saver lock), the PC sleeps, the user switches account or a remote session disconnects | Settings → Security → **Lock when Windows locks or the PC sleeps** (on by default) |
| MAUI on Windows | The same Windows events | Settings → Lock & Clipboard → **Lock when Windows locks or the PC sleeps** (on by default) |
| MAUI on Android / iOS | The app goes to the background or the screen turns off | Settings → Lock & Clipboard → **Lock when the app goes to the background or the screen turns off** (on by default) |

The `LockOnWindowsLock` policy below forces this on in all of them. Locking removes the vault key from memory
straight away, closes any open item or password dialog, clears what was on screen, wipes copied values, and
shows the sign-in page ("locked because this device was locked"). The browser extension then reports the vault
as locked until you unlock the app.

## How often the authenticator code is asked for

With two-step sign-in on, the Windows app and the phone/desktop app can remember an accepted authenticator code
so unlocking doesn't ask for it every time: Settings → Security (Windows) or Lock & Clipboard (app) →
**Ask for the authenticator code**: *Every time I unlock* (default), *Once every 30 minutes*, *Once an hour*, or
*Once until I sign out of Windows* (*until I close the app* on phones).

- Inside that window, unlocking still needs the master password, Windows Hello or biometrics; only the code step is
  skipped. Outside it, the code is asked for again, and in the code-only quick unlock the code is the factor.
- The time counts from when the code was entered. Shortening the setting, or choosing *Every time*, applies at once.
- Windows keeps the "code accepted at" time in a volatile registry key (`HKCU\Software\VaultGuard\TwoFactorTrust`,
  encrypted with DPAPI) that Windows deletes when you sign out or restart. The phone app keeps it in memory only.
- The web app always asks: a server can't tell one browser from another.

## Organization policy (Group Policy / Intune)

These values live under `SOFTWARE\Policies\VaultGuard` in `HKEY_LOCAL_MACHINE` (whole PC) or
`HKEY_CURRENT_USER` (one user). Machine policy wins.

| Value (DWORD) | Effect |
|---|---|
| `AutoLockMaxMinutes` | Longest time Vault Guard may stay unlocked while idle (1–1440). Users can pick shorter times, or "Same as Windows" if Windows locks sooner, but not longer ones or "Never". |
| `ClipboardClearMaxSeconds` | Longest time a copied value may stay on the clipboard (5–3600). "Never" is no longer offered. |
| `LockOnWindowsLock` | `1` = always lock when Windows locks or sleeps; the setting is greyed out. |
| `TwoFactorRememberMaxMinutes` | Longest time an accepted authenticator code is remembered (0–1440). `0` = ask at every unlock. "Once until I sign out" is then not offered. |

Settings shows "Your organization requires…" when a limit applies. The apps re-read the policy at every check,
so changes take effect without restarting the app. The web app applies the policy of the server it runs on.

### Deploying

- **Group Policy:** copy [`deploy/policies/VaultGuard.admx`](../deploy/policies/VaultGuard.admx) to
  `%SystemRoot%\PolicyDefinitions` (or your domain's Central Store), and
  [`en-US/VaultGuard.adml`](../deploy/policies/en-US/VaultGuard.adml) to the `en-US` folder there. The settings
  then appear under **Administrative Templates → Vault Guard**, for both Computer and User Configuration.
- **Intune:** import the ADMX as an imported administrative template (Devices → Configuration → Import ADMX),
  then create a profile from it.
- **One PC, for testing:** `reg import deploy\policies\VaultGuard-example.reg` (10 minutes, 30 seconds, always
  lock with Windows). To remove it: `reg delete "HKLM\SOFTWARE\Policies\VaultGuard" /f`.
