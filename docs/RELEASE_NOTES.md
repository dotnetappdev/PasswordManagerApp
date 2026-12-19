# Release notes

## Windows desktop app: what's new since release 1.0.21

Vault Guard is free, with every feature included.

**Browser extension**
- Passkeys: sign in and register passkeys on websites through the encrypted link to the desktop app.
- Email aliases: "Use a new email alias" on sign-up forms (SimpleLogin or addy.io).

**Vault**
- Secure sharing: send an item as an expiring, encrypted link (Share button on an item).
- Emergency access: let a trusted contact ask for read-only access after a waiting period you choose.
- "@" New alias button next to Username when adding or editing a login.

**Security**
- Security Center checks breached, weak and reused passwords properly (items are decrypted first), and shows where
  two-factor sign-in or passkeys are available, with a link to change the password.
- Travel mode: hide vaults that aren't marked safe for travel; turning it off needs your master password.
- SSH agent: ssh and git can use the SSH keys in your vault, with Allow / Deny before each use
  (Settings → SSH Agent).

**Also in the Vault Guard app (MAUI)**
- Security Center, Windows Hello, SSH agent and emergency access on Windows; Face ID / Touch ID and fingerprint unlock
  on phones.

Details: `docs/SECURE_SHARING.md`, `docs/EMERGENCY_ACCESS.md`, `docs/SSH_AGENT.md`.
