# Item history

Every time you change an item, Vault Guard keeps the version that was there before. If you change a password by
mistake, overwrite a note, or delete a custom field, you can put the item back the way it was.

## Seeing earlier versions

Open an item. Below **Attachments** there is a **History** section:

- **Windows:** **History (n)** → **Show**.
- **Web and phone app:** select **History (n)** to open the list.

Each entry shows when that version was saved, its title, and what changed after it (for example *Title,
Password*). The newest is at the top.

## Restoring a version

Select **Restore** on the version you want, then confirm. The item goes back to how it was then: title, website,
username, password, notes, authenticator key, card or Wi-Fi details, and custom fields.

Restoring is a change too, so the version it replaces goes into History. If you restore the wrong one, restore
the entry at the top to undo it.

Not restored: the item's collection, category, tags, favourite and archive state, and attachments. Those stay as
they are now.

## What is kept

- A version is kept only when something actually changes. Opening, copying, auto-filling, favouriting or
  archiving an item does not add one.
- Up to **30 versions** per item. When there are more, the oldest is removed.
- Versions are removed when the item is deleted for good (emptying Recently Deleted).
- The **password history** list on logins is separate and still kept. It holds earlier passwords only.

## Security

- Each version is one encrypted record, sealed with your **vault key** like the item itself. Secrets such as
  passwords and card numbers are never stored in plain text.
- The vault must be unlocked to keep or read versions. A change saved while the vault is locked is still saved,
  but no version is kept for it.
- Only the item's owner can see or restore its versions.

## For developers

- Table `ItemVersions` (`Id`, `PasswordItemId`, `UserId`, `CreatedAt`, `Snapshot`). It cascades with the item. On
  SQLite / MySQL / PostgreSQL it is created at startup (`SqliteSchemaGuard.AddedTables`). On SQL Server, the
  `AddItemVersions` migration adds it.
- `PasswordItemService.UpdateAsync` calls `ItemHistory.RecordAsync` before sealing secrets. It is best effort and
  never blocks a save.
- The snapshot uses the encrypted-backup item format (`EncryptedVaultBackup.Snapshot` / `ApplySnapshot`).
- UI: `ItemHistoryPanel.razor` (shared by MAUI and web) and the History section of `PasswordItemsPage` (Windows).
- Tests: `VaultGuard.BackEnd.Tests/Services/ItemHistoryTests.cs`.
