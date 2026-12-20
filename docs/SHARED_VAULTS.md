# Shared vaults

Share one of your vaults with family or a team. The people you share with see the items in that vault. With
**View and edit** they can also add, change and delete them. Nothing else in your account is shared.

Sharing works between accounts on the same Vault Guard install:

- **Web:** accounts on the same server.
- **Windows and phone app:** accounts in the same app, on the same device or the same shared database.

## Sharing a vault

1. Open **Shared Vaults** in the menu.
2. Choose the vault, enter the other person's email, and choose **View only** or **View and edit**.
3. Select **Share**.

The other person needs an account, and needs to have signed in to Vault Guard once (that's when their encryption
keys are made). If they haven't yet, they're listed as *Waiting for them to sign in once*. The vault is shared with
them the next time you open Vault Guard after they have.

Under **Vaults you share** you can change what each person may do, stop sharing with one person, or stop sharing
the vault altogether. Your items are never changed by any of these.

## Opening a vault shared with you

**Shared Vaults** → **Shared with you** → **Open**. You can copy usernames and passwords, and show passwords. With
edit access you can also:

- **Edit** an item: title, username, password, website and notes (or the text of a secure note).
- **Add item:** a new login in the shared vault.
- **Delete** an item: it is removed for everyone and goes to the owner's **Recently Deleted**, so they can bring
  it back.

Everyone you share with sees your change straight away. The owner's own item is updated the next time the
owner opens Vault Guard (unlocks, opens their items, or opens Shared Vaults). Until then the item shows
**Changed**. Every change is saved through the owner's normal save, so the owner's [item history](ITEM_HISTORY.md)
keeps what it replaced, and the owner can restore it.

**Leave** removes a vault someone shared with you from your list.

## Security

- Each shared vault has its own random 256-bit key. The shared copies of its items are encrypted with that key
  (AES-256-GCM). The server and database only ever hold ciphertext.
- The owner keeps the key encrypted with their own vault key. Each person it's shared with gets it encrypted with
  their public key (RSA-OAEP-SHA256). These are the same key pairs as [emergency access](EMERGENCY_ACCESS.md); the
  private key is encrypted with that person's vault key.
- The owner's vault key is never shared, so the people you share with can read **this vault and nothing else**.
- When you stop sharing with someone, the vault gets a **new key** that only the remaining people receive, and every
  shared item is re-encrypted with it. The person removed can't read anything shared from then on. (Anything they
  already saw or copied, they keep. Change those passwords if that matters.)
- View-only access is enforced by the app: a view-only member can't save changes.

## Limits

- Shared items appear on the **Shared Vaults** page. They aren't mixed into your own item list, Watchtower or
  browser auto-fill.
- Editing a shared item covers the common fields above. Card, Wi-Fi and passkey details can be viewed and copied,
  but only the owner can change them.
- The owner's app has to be opened for changes to reach the owner's items, and for new people to receive the key.

## For developers

- Tables: `SharedVaults` (owner, vault, the key encrypted for the owner), `SharedVaultMembers` (member, can edit,
  the key wrapped for them) and `SharedVaultItems` (`SourceItemId`, an encrypted snapshot as `Payload`, and
  `Pending` / `PendingDelete` for members' changes). They are created at startup (`SqliteSchemaGuard.AddedTables`);
  on SQL Server, the `AddSharedVaults` migration adds them.
- `SharedVaultSync` (VaultGuard.Services/Services/SharedVaults.cs) runs inside `PasswordItemService`. Every
  create, update, delete or restore refreshes that item's shared copy. `GetAllAsync` applies members' pending
  changes. `SharedVaultService` is the API the pages use.
- The snapshot format is the encrypted-backup item format (`EncryptedVaultBackup.Snapshot` / `FromSnapshot` /
  `ApplySnapshot`).
- UI: `SharedVaultsView.razor` (web at `/shared-vaults`, and the phone app) and `Views/SharedVaultsPage.cs` (Windows).
  `EmergencyAccessKeeper` (web/phone) and `WpfEmergency.AfterUnlockAsync` (Windows) run the owner's upkeep after unlock.
- Tests: `VaultGuard.BackEnd.Tests/Services/SharedVaultTests.cs`.
