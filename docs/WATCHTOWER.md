# Watchtower

Security Center scores the vault and lists weak, reused, old and breached passwords, sites without https, missing
2FA, passkey suggestions and duplicate logins (Windows app: **Security**; web / phone app: **Security Center**).

## Watchtower alerts

Once a week Vault Guard re-checks the vault on its own and tells you only about problems that are **new since the
last check**:

- a password found in a data breach (Have I Been Pwned),
- a new weak or reused password,
- a site saved with `http://`,
- a card or document that has expired or expires within 30 days.

Old passwords and missing 2FA aren't alerted (they'd repeat every week); they stay in Security Center.

| App | When it checks | How it tells you |
|-----|----------------|------------------|
| Windows | Shortly after unlocking, and every 6 hours while the vault stays open, if a week has passed | A notice in the app, and a Windows notification when the window is hidden |
| Web and phone / desktop app | When you open the dashboard, if a week has passed | A notice with **Review** (opens Security Center) |

Settings, the last result and **Check now** are in the **Watchtower alerts** panel in Security Center. You can turn
the weekly check off, or keep it but leave out the breach lookup.

### Privacy

- The breach lookup uses k-anonymity: each password is hashed (SHA-1) on your device and only the first 5 characters
  of the hash are sent; the match is made locally. Nothing else leaves the device.
- What Watchtower remembers between checks is a small file per user with item numbers and issue types only (no
  titles, passwords or hashes): `%LocalAppData%\VaultGuard\watchtower\` (the app's data folder on phones).
- If the breach service can't be reached, Watchtower says so and tries again next time; breaches it already told you
  about aren't reported again.

Code: `VaultGuard.Services/Services/WatchtowerAlerts.cs`, `VaultGuard.WPF/Services/WpfWatchtower.cs`,
`VaultGuard.Components.Shared/Components/WatchtowerAlertsPanel.razor`. Tests: `WatchtowerAlertsTests`.
