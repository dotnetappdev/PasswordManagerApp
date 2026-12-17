# File attachments

Keep files with a vault item: recovery codes, a scan of a passport or insurance card, a licence key, a `.pem`, a
PDF contract. Each file can be up to 25 MB.

## Using it

- **Windows app (WPF):** open the item → **Attachments** → **Add file**, or drag files from Explorer onto the
  section. Click a file (or **Open**) to open it in its usual app, **Save a copy** to export it, the bin to delete it.
- **Web:** open the item → **Attach file**. The download button saves the file through the browser.
- **Phone / MAUI desktop app:** open the item → **Attach file**. The open button hands the file to the device's own
  viewer ("open with" / share sheet).

## How it's protected

- **Every file has its own random 256-bit key.** The file is encrypted with AES-256-GCM
  (stored as `nonce | tag | ciphertext`), and that key is itself encrypted with your vault key. The file's name and
  type are encrypted too, so the database shows only the size and date.
- **Tampering is detected.** A changed byte in the database makes the file refuse to open.
- **Only the item's owner** can list, open, add or delete its files. A locked vault can't open or add files.
- **Lists never load file contents.** Files are read only when you open, save or download one.
- **Deleting the item** (permanently, from Recently Deleted) deletes its files. Moving an item to Recently Deleted
  keeps them, so restoring it brings them back.
- **Opening a file** puts a decrypted copy on disk so another app can show it: the Windows app uses a folder in
  `%TEMP%`, the phone app its private cache. Those copies are deleted the next time you open a file, when you sign
  out (Windows) and when the app starts or exits. **Save a copy** / download writes an unencrypted file where you
  choose; you're responsible for that copy.

## Limits

- Files live in the database of the app you add them in. They aren't sent through the sync API yet, so the separate
  native Android / iOS apps don't show them.
- Emergency-access contacts can't open attachments.

## Database

The `ItemAttachments` table is created automatically on startup for every database (SQLite, SQL Server, PostgreSQL),
from the EF model, if it isn't there yet. SQL Server also has the `AddItemAttachments` migration.

Code: `VaultGuard.Services/Services/AttachmentService.cs`, `VaultGuard.Services/Services/ModelTableCreator.cs`,
`VaultGuard.Components.Shared/Components/ItemAttachments.razor`, `VaultGuard.WPF/Helpers/AttachmentFiles.cs`.
Tests: `VaultGuard.BackEnd.Tests/Services/AttachmentServiceTests.cs`.
