# Encrypted backup (.vgbackup)

An encrypted backup is one file with every item in your vault, locked with a password you choose. Any Vault
Guard app (Windows, web, phone) can restore it, on any device and into any account. Use it to move to a new
computer, keep an offline copy, or move to another account or server.

| | Encrypted backup | CSV export | Database backup |
|---|---|---|---|
| Readable without a password | No | **Yes** (plain text) | No |
| Restores into another account / server | Yes | Yes | No (needs the same vault key) |
| Works in every app | Yes | Yes | Windows app |

## Saving a backup

- **Windows:** Import / Export → **Back up your vault** → **Save encrypted backup…**. Choose a password, type it
  twice, then choose where to save the file.
- **Web and phone app:** Import / Export → **Encrypted backup** → **Save a backup**. The web app downloads the
  file. The phone app opens the share sheet, so you can save it to Files, Drive, OneDrive and so on.

The backup password must be at least 8 characters. It doesn't have to be your master password. It **can't be
recovered**: without it, nobody can open the backup, including you.

## Restoring a backup

- **Windows:** Import / Export → choose **Vault Guard backup (.vgbackup)** (it is picked for you when you
  browse to a `.vgbackup` file), enter the backup password, then **Start Import**.
- **Web and phone app:** Import / Export → **Encrypted backup** → **Restore a backup** → choose the file, enter
  the password, then **Restore**.

The items are **added** to the vault you're signed in to and encrypted with that vault's key. Nothing already in
the vault is changed or removed. Collections, categories and tags are matched by name and created if they're
missing. A wrong password, or a file that has been changed, restores nothing.

## What's included

Every item that isn't in Recently Deleted: logins (including authenticator secrets), cards, secure notes, Wi-Fi,
identities and other types, with their notes, custom fields, favourites, collection, category and tags.

Not included:
- **File attachments.** Download any you need separately.
- **Passkeys.** These are tied to your account.
- **Password history.** It is encrypted with this account's own key.

## How it's protected

- The key is derived from the backup password with **Argon2id** (64 MiB, 3 passes, 4 lanes). These are the same
  settings Vault Guard uses for master passwords.
- The items are compressed, then encrypted with **AES-256-GCM** using a random 16-byte salt and a 12-byte nonce.
- The file header (format, Argon2 settings, salt, nonce, date, item count) is authenticated as associated data. If
  anyone edits it, for example to weaken the Argon2 settings so guessing is cheaper, the file no longer opens.
  Settings outside safe limits are refused before any work is done.
- The file is JSON. Only the header can be read without the password: it shows the date and the number of items,
  but no titles, usernames, sites or passwords.

Code: `VaultGuard.Services/Services/EncryptedVaultBackup.cs`, `ImportService.ImportEncryptedBackupAsync`.
Tests: `VaultGuard.BackEnd.Tests/Services/EncryptedVaultBackupTests.cs`.
