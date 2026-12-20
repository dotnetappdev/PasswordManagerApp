using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using VaultGuard.DAL;
using VaultGuard.Models;
using VaultGuard.Services.Backup;
using VaultGuard.Services.Emergency;
using VaultGuard.Services.Security;
using VaultGuard.Services.Services;

namespace VaultGuard.Services.Sharing;

/// <summary>
/// The owner's side of shared vaults that runs inside every save (<see cref="PasswordItemService"/>): keeps the shared
/// copies of the owner's items current, and applies changes members made. Needs only the owner's unlocked vault.
///
/// Encryption: each share has its own random 256-bit key. Shared copies are AES-256-GCM with that key. The owner
/// keeps the key encrypted with their vault key; each member gets it encrypted with their public key (RSA-OAEP).
/// The owner's vault key is never shared, so members can read this vault and nothing else.
/// </summary>
public static class SharedVaultSync
{
    private static readonly byte[] Aad = "vg-shared-vault-v1"u8.ToArray();
    private const string Prefix = "sv1:";

    public static string Seal(byte[] key, string plaintext)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var pt = Encoding.UTF8.GetBytes(plaintext);
        var ct = new byte[pt.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, pt, ct, tag, Aad);
        return Prefix + Convert.ToBase64String(nonce) + ":" + Convert.ToBase64String(tag) + ":" + Convert.ToBase64String(ct);
    }

    public static string Open(byte[] key, string payload)
    {
        if (!payload.StartsWith(Prefix, StringComparison.Ordinal)) throw new CryptographicException("Not a shared item.");
        var parts = payload[Prefix.Length..].Split(':');
        if (parts.Length != 3) throw new CryptographicException("Not a shared item.");
        var nonce = Convert.FromBase64String(parts[0]);
        var tag = Convert.FromBase64String(parts[1]);
        var ct = Convert.FromBase64String(parts[2]);
        var pt = new byte[ct.Length];
        using (var aes = new AesGcm(key, 16)) aes.Decrypt(nonce, ct, tag, pt, Aad);
        return Encoding.UTF8.GetString(pt);
    }

    /// <summary>The share key, opened with the owner's vault.</summary>
    internal static byte[] OwnerShareKey(SharedVault share, VaultCipher owner) => Convert.FromBase64String(owner.Decrypt(share.OwnerKey));

    internal static IQueryable<PasswordItem> WithParts(IQueryable<PasswordItem> q) =>
        q.Include(p => p.LoginItem).Include(p => p.CreditCardItem).Include(p => p.SecureNoteItem)
         .Include(p => p.WiFiItem).Include(p => p.PasskeyItem).Include(p => p.CustomFields);

    /// <summary>What members see of an item: its values, without the owner's collection/category names and tags.</summary>
    internal static string SnapshotFor(PasswordItem openedItem)
    {
        var json = EncryptedVaultBackup.Snapshot(openedItem);
        json.Remove("collection"); json.Remove("category"); json.Remove("tags");
        if (json["customFields"] is System.Text.Json.Nodes.JsonArray fields)
            foreach (var f in fields.ToList())
                if (f?["name"]?.GetValue<string>() is { } n && n.StartsWith("vaultguard.", StringComparison.OrdinalIgnoreCase))
                    fields.Remove(f);
        return json.ToJsonString();
    }

    /// <summary>
    /// After the owner saved, deleted or moved an item: update (or remove) its shared copy. Best effort; the caller
    /// catches. A copy a member changed that the owner's app hasn't applied yet is left alone (it's applied next).
    /// </summary>
    public static async Task ItemChangedAsync(VaultGuardDbContext db, int itemId, string ownerId, VaultCipher owner)
    {
        if (!await db.SharedVaults.AnyAsync(s => s.OwnerId == ownerId)) return; // nothing shared: the usual case

        var item = await WithParts(db.PasswordItems.AsNoTracking()).FirstOrDefaultAsync(p => p.Id == itemId && p.UserId == ownerId);
        SharedVault? share = null;
        if (item is { IsDeleted: false, CollectionId: not null })
        {
            var vaultId = await db.Collections.AsNoTracking().Where(c => c.Id == item.CollectionId).Select(c => c.VaultId).FirstOrDefaultAsync();
            if (vaultId != null) share = await db.SharedVaults.FirstOrDefaultAsync(s => s.OwnerId == ownerId && s.VaultId == vaultId);
        }

        // Item ids are unique, so these are this owner's rows (members only ever add rows with SourceItemId 0).
        var rows = await db.SharedVaultItems.Where(r => r.SourceItemId == itemId).ToListAsync();
        // Rows of this item in a share it's no longer in (moved to another vault, deleted).
        db.SharedVaultItems.RemoveRange(rows.Where(r => r.SharedVaultId != share?.Id));
        if (share != null && item != null)
        {
            var row = rows.FirstOrDefault(r => r.SharedVaultId == share.Id);
            if (row is not { Pending: true })
            {
                owner.Open(item);
                var key = OwnerShareKey(share, owner);
                try { Upsert(db, share.Id, row, item, key); }
                finally { CryptographicOperations.ZeroMemory(key); }
            }
        }
        await db.SaveChangesAsync();
    }

    private static void Upsert(VaultGuardDbContext db, int shareId, SharedVaultItem? row, PasswordItem openedItem, byte[] key)
    {
        var json = SnapshotFor(openedItem);
        if (row != null)
        {
            try { if (Open(key, row.Payload) == json) return; } // unchanged
            catch (CryptographicException) { /* written under an earlier key: rewrite */ }
            catch (FormatException) { }
            row.Payload = Seal(key, json);
            row.UpdatedAt = DateTime.UtcNow;
            row.ChangedBy = null;
            return;
        }
        db.SharedVaultItems.Add(new SharedVaultItem
        {
            SharedVaultId = shareId, SourceItemId = openedItem.Id, Payload = Seal(key, json), UpdatedAt = DateTime.UtcNow
        });
    }

    /// <summary>Re-publishes every item of the shared vault (after sharing it, or changing its key) and drops copies of items no longer in it.</summary>
    public static async Task PublishAllAsync(VaultGuardDbContext db, SharedVault share, VaultCipher owner)
    {
        var collectionIds = await db.Collections.AsNoTracking().Where(c => c.VaultId == share.VaultId && c.UserId == share.OwnerId)
            .Select(c => c.Id).ToListAsync();
        var items = await WithParts(db.PasswordItems.AsNoTracking())
            .Where(p => p.UserId == share.OwnerId && !p.IsDeleted && p.CollectionId != null && collectionIds.Contains(p.CollectionId.Value))
            .ToListAsync();
        var rows = await db.SharedVaultItems.Where(r => r.SharedVaultId == share.Id).ToListAsync();
        var ids = items.Select(i => i.Id).ToHashSet();
        db.SharedVaultItems.RemoveRange(rows.Where(r => !r.Pending && !ids.Contains(r.SourceItemId)));

        var key = OwnerShareKey(share, owner);
        try
        {
            foreach (var item in items)
            {
                var row = rows.FirstOrDefault(r => r.SourceItemId == item.Id);
                if (row is { Pending: true }) continue;
                owner.Open(item);
                Upsert(db, share.Id, row, item, key);
            }
        }
        finally { CryptographicOperations.ZeroMemory(key); }
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Applies changes members made to the owner's shared vaults: edits go through the normal save (so the owner's
    /// item history keeps what they replaced), added items are created in the vault, deleted ones go to Recently
    /// Deleted. Returns how many were applied.
    /// </summary>
    public static async Task<int> ApplyPendingAsync(VaultGuardDbContext db, string ownerId, VaultCipher owner, PasswordItemService items)
    {
        var shares = await db.SharedVaults.Where(s => s.OwnerId == ownerId).ToListAsync();
        if (shares.Count == 0) return 0;
        var shareIds = shares.Select(s => s.Id).ToList();
        var pending = await db.SharedVaultItems.Where(r => r.Pending && shareIds.Contains(r.SharedVaultId)).ToListAsync();
        var applied = 0;
        foreach (var row in pending)
        {
            var share = shares.First(s => s.Id == row.SharedVaultId);
            try
            {
                if (row.PendingDelete)
                {
                    db.SharedVaultItems.Remove(row);
                    await db.SaveChangesAsync();
                    if (row.SourceItemId > 0) await items.DeleteAsync(row.SourceItemId);
                    applied++;
                    continue;
                }

                var key = OwnerShareKey(share, owner);
                string json;
                try { json = Open(key, row.Payload); }
                finally { CryptographicOperations.ZeroMemory(key); }

                // The save below re-publishes the item's shared copy (PasswordItemService calls ItemChangedAsync).
                if (row.SourceItemId == 0)
                {
                    var item = EncryptedVaultBackup.FromSnapshot(json);
                    item.Id = 0;
                    item.UserId = ownerId;
                    item.CollectionId = await DefaultCollectionAsync(db, share);
                    if (item.LoginItem != null) item.LoginItem.UserId = ownerId;
                    db.SharedVaultItems.Remove(row); // replaced by the copy of the new item
                    await items.CreateAsync(item);
                }
                else
                {
                    row.Pending = false;
                    var item = await items.GetByIdAsync(row.SourceItemId);
                    if (item == null) { db.SharedVaultItems.Remove(row); await db.SaveChangesAsync(); continue; }
                    owner.Open(item);
                    EncryptedVaultBackup.ApplySnapshot(json, item, ItemHistory.NotAnEdit, ItemHistory.IsInternal);
                    await items.UpdateAsync(item);
                }
                applied++;
            }
            catch (Exception ex)
            {
                VaultGuard.Services.Logging.AppLogger.Warning("A shared vault change couldn't be applied", ex);
            }
        }
        return applied;
    }

    private static async Task<int?> DefaultCollectionAsync(VaultGuardDbContext db, SharedVault share)
    {
        var collections = db.Collections.Where(c => c.VaultId == share.VaultId && c.UserId == share.OwnerId);
        return await collections.Where(c => c.IsDefault).Select(c => (int?)c.Id).FirstOrDefaultAsync()
               ?? await collections.Select(c => (int?)c.Id).FirstOrDefaultAsync();
    }
}

public sealed record ShareMemberInfo(int Id, string Email, bool CanEdit, bool Ready);
public sealed record OwnedShareInfo(int ShareId, int VaultId, string VaultName, IReadOnlyList<ShareMemberInfo> Members, int ItemCount);
public sealed record SharedWithMeInfo(int ShareId, string VaultName, string OwnerEmail, bool CanEdit, bool Ready, int ItemCount);
/// <summary>An item of a vault shared with me. <see cref="Item"/> holds its values (decrypted); RowId identifies it for edits.</summary>
public sealed record SharedItem(int RowId, PasswordItem Item, bool Pending, string? ChangedBy, DateTime UpdatedAt);

/// <summary>
/// Family / shared vaults: share one of your vaults with other accounts on this install, read-only or with full
/// access, and open vaults others shared with you. Every method works for the signed-in, unlocked user.
/// </summary>
public sealed class SharedVaultService
{
    private readonly VaultGuardDbContext _db;
    private readonly EmergencyAccessService _keys;
    private readonly ICurrentVaultUser? _user;

    public SharedVaultService(VaultGuardDbContext db, EmergencyAccessService keys, ICurrentVaultUser? user = null)
    {
        _db = db;
        _keys = keys;
        _user = user;
    }

    private const string Locked = "Unlock your vault first.";

    private async Task<(string UserId, VaultCipher Cipher)?> MeAsync()
    {
        if (_user == null || await _user.GetUserIdAsync() is not { } id) return null;
        return await _user.GetSessionCipherAsync() is { } cipher ? (id, cipher) : null;
    }

    // ------------------------------------------------------------------ owner

    /// <summary>The signed-in user's vaults (to choose one to share).</summary>
    public async Task<IReadOnlyList<Vault>> MyVaultsAsync()
    {
        if (_user == null || await _user.GetUserIdAsync() is not { } id) return Array.Empty<Vault>();
        return await _db.Vaults.AsNoTracking().Where(v => v.UserId == id).OrderBy(v => v.Name).ToListAsync();
    }

    public async Task<IReadOnlyList<OwnedShareInfo>> MySharesAsync()
    {
        if (_user == null || await _user.GetUserIdAsync() is not { } id) return Array.Empty<OwnedShareInfo>();
        var shares = await _db.SharedVaults.AsNoTracking().Include(s => s.Members).Where(s => s.OwnerId == id).ToListAsync();
        var list = new List<OwnedShareInfo>();
        foreach (var s in shares.OrderBy(s => s.VaultName))
        {
            var count = await _db.SharedVaultItems.CountAsync(r => r.SharedVaultId == s.Id && !r.PendingDelete);
            list.Add(new OwnedShareInfo(s.Id, s.VaultId, s.VaultName,
                s.Members.OrderBy(m => m.Email).Select(m => new ShareMemberInfo(m.Id, m.Email, m.CanEdit, m.WrappedKey != null)).ToList(), count));
        }
        return list;
    }

    /// <summary>Shares the vault with the account that has <paramref name="email"/> (or changes what they may do). Returns an error, or null.</summary>
    public async Task<string?> ShareAsync(int vaultId, string email, bool canEdit)
    {
        if (await MeAsync() is not { } me) return Locked;
        using var cipher = me.Cipher;
        email = (email ?? "").Trim();
        var vault = await _db.Vaults.AsNoTracking().FirstOrDefaultAsync(v => v.Id == vaultId && v.UserId == me.UserId);
        if (vault == null) return "Choose one of your vaults.";
        if (email.Length == 0) return "Enter the email of the person to share with.";
        var owner = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == me.UserId);
        if (string.Equals(email, owner?.Email, StringComparison.OrdinalIgnoreCase)) return "Choose someone other than yourself.";
        var member = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email == email);
        if (member == null) return "There's no Vault Guard account with that email here. Ask them to create one first.";

        var share = await _db.SharedVaults.Include(s => s.Members).FirstOrDefaultAsync(s => s.OwnerId == me.UserId && s.VaultId == vaultId);
        if (share == null)
        {
            var key = RandomNumberGenerator.GetBytes(32);
            try
            {
                share = new SharedVault
                {
                    VaultId = vaultId, OwnerId = me.UserId, OwnerEmail = owner?.Email ?? "", VaultName = vault.Name,
                    OwnerKey = cipher.Encrypt(Convert.ToBase64String(key)), CreatedAt = DateTime.UtcNow
                };
            }
            finally { CryptographicOperations.ZeroMemory(key); }
            _db.SharedVaults.Add(share);
        }
        share.VaultName = vault.Name;

        var entry = share.Members.FirstOrDefault(m => m.UserId == member.Id);
        if (entry == null)
            share.Members.Add(entry = new SharedVaultMember { UserId = member.Id, Email = member.Email ?? email, AddedAt = DateTime.UtcNow });
        entry.CanEdit = canEdit;
        await _db.SaveChangesAsync();

        WrapForMembers(share, cipher);
        await _db.SaveChangesAsync();
        await SharedVaultSync.PublishAllAsync(_db, share, cipher);
        return null;
    }

    /// <summary>Gives each member the share key (encrypted for them) once they have a key pair, or again after theirs changed.</summary>
    private void WrapForMembers(SharedVault share, VaultCipher owner)
    {
        byte[]? key = null;
        try
        {
            foreach (var m in share.Members)
            {
                if (_keys.PublicKeyOf(m.UserId) is not { } pub) { m.WrappedKey = null; m.KeyId = null; continue; }
                if (m.WrappedKey != null && m.KeyId == pub.KeyId) continue;
                key ??= SharedVaultSync.OwnerShareKey(share, owner);
                m.WrappedKey = EmergencyAccessService.Wrap(pub.PublicKey, key);
                m.KeyId = pub.KeyId;
            }
        }
        finally { if (key != null) CryptographicOperations.ZeroMemory(key); }
    }

    public async Task<string?> SetCanEditAsync(int memberId, bool canEdit)
    {
        if (_user == null || await _user.GetUserIdAsync() is not { } id) return Locked;
        var m = await _db.SharedVaultMembers.FirstOrDefaultAsync(m => m.Id == memberId && _db.SharedVaults.Any(s => s.Id == m.SharedVaultId && s.OwnerId == id));
        if (m == null) return "Not found.";
        m.CanEdit = canEdit;
        await _db.SaveChangesAsync();
        return null;
    }

    /// <summary>
    /// Stops sharing with one person. The share gets a new key (given only to the others), so they can't read
    /// anything shared from now on. Removing the last person stops sharing the vault.
    /// </summary>
    public async Task<string?> RemoveMemberAsync(int memberId)
    {
        if (await MeAsync() is not { } me) return Locked;
        using var cipher = me.Cipher;
        var share = await _db.SharedVaults.Include(s => s.Members)
            .FirstOrDefaultAsync(s => s.OwnerId == me.UserId && s.Members.Any(m => m.Id == memberId));
        if (share == null) return "Not found.";
        await SharedVaultSync.ApplyPendingAsync(_db, me.UserId, cipher, Items()); // their last changes, under the old key

        share.Members.Remove(share.Members.First(m => m.Id == memberId));
        if (share.Members.Count == 0)
        {
            _db.SharedVaults.Remove(share);
            await _db.SaveChangesAsync();
            return null;
        }
        var key = RandomNumberGenerator.GetBytes(32);
        try { share.OwnerKey = cipher.Encrypt(Convert.ToBase64String(key)); }
        finally { CryptographicOperations.ZeroMemory(key); }
        foreach (var m in share.Members) { m.WrappedKey = null; m.KeyId = null; }
        WrapForMembers(share, cipher);
        await _db.SaveChangesAsync();
        await SharedVaultSync.PublishAllAsync(_db, share, cipher);
        return null;
    }

    public async Task<string?> StopSharingAsync(int shareId)
    {
        if (await MeAsync() is not { } me) return Locked;
        using var cipher = me.Cipher;
        var share = await _db.SharedVaults.FirstOrDefaultAsync(s => s.Id == shareId && s.OwnerId == me.UserId);
        if (share == null) return "Not found.";
        await SharedVaultSync.ApplyPendingAsync(_db, me.UserId, cipher, Items());
        _db.SharedVaults.Remove(share);
        await _db.SaveChangesAsync();
        return null;
    }

    /// <summary>
    /// The owner's upkeep, run after unlocking and when the sharing page opens: gives the share key to members who
    /// have signed in since, applies members' changes, refreshes every shared copy, and drops shares of deleted vaults.
    /// Returns how many member changes were applied.
    /// </summary>
    public async Task<int> SyncAsync()
    {
        if (await MeAsync() is not { } me) return 0;
        using var cipher = me.Cipher;
        var shares = await _db.SharedVaults.Include(s => s.Members).Where(s => s.OwnerId == me.UserId).ToListAsync();
        if (shares.Count == 0) return 0;
        var applied = await SharedVaultSync.ApplyPendingAsync(_db, me.UserId, cipher, Items());
        foreach (var share in shares)
        {
            if (!await _db.Vaults.AnyAsync(v => v.Id == share.VaultId && v.UserId == me.UserId))
            {
                _db.SharedVaults.Remove(share);
                continue;
            }
            WrapForMembers(share, cipher);
            await _db.SaveChangesAsync();
            await SharedVaultSync.PublishAllAsync(_db, share, cipher);
        }
        await _db.SaveChangesAsync();
        return applied;
    }

    private PasswordItemService Items() => new(_db, _user);

    // ------------------------------------------------------------------ member

    public async Task<IReadOnlyList<SharedWithMeInfo>> SharedWithMeAsync()
    {
        if (_user == null || await _user.GetUserIdAsync() is not { } id) return Array.Empty<SharedWithMeInfo>();
        var rows = await _db.SharedVaultMembers.AsNoTracking().Where(m => m.UserId == id)
            .Join(_db.SharedVaults.AsNoTracking(), m => m.SharedVaultId, s => s.Id, (m, s) => new { m, s }).ToListAsync();
        var list = new List<SharedWithMeInfo>();
        foreach (var r in rows.OrderBy(r => r.s.VaultName))
        {
            var count = await _db.SharedVaultItems.CountAsync(i => i.SharedVaultId == r.s.Id && !i.PendingDelete);
            list.Add(new SharedWithMeInfo(r.s.Id, r.s.VaultName, r.s.OwnerEmail, r.m.CanEdit, r.m.WrappedKey != null, count));
        }
        return list;
    }

    private async Task<(SharedVault Share, SharedVaultMember Me, byte[] Key)?> OpenKeyAsync(int shareId, Action<string> error)
    {
        if (await MeAsync() is not { } me) { error(Locked); return null; }
        using var cipher = me.Cipher;
        var share = await _db.SharedVaults.Include(s => s.Members).FirstOrDefaultAsync(s => s.Id == shareId);
        var member = share?.Members.FirstOrDefault(m => m.UserId == me.UserId);
        if (share == null || member == null) { error("This vault isn't shared with you."); return null; }
        if (member.WrappedKey == null) { error($"{share.OwnerEmail} needs to open Vault Guard once more to finish sharing this vault with you."); return null; }
        var key = _keys.Unwrap(me.UserId, cipher, member.WrappedKey, member.KeyId);
        if (key == null) { error($"Your keys changed since {share.OwnerEmail} last opened Vault Guard; it will work after they next do."); return null; }
        return (share, member, key);
    }

    /// <summary>The items of a vault shared with me, decrypted.</summary>
    public async Task<(IReadOnlyList<SharedItem> Items, string? Error)> OpenAsync(int shareId)
    {
        string? error = null;
        if (await OpenKeyAsync(shareId, e => error = e) is not { } open) return (Array.Empty<SharedItem>(), error);
        try
        {
            var rows = await _db.SharedVaultItems.AsNoTracking().Where(r => r.SharedVaultId == shareId && !r.PendingDelete).ToListAsync();
            var items = new List<SharedItem>();
            foreach (var r in rows)
            {
                try
                {
                    var item = EncryptedVaultBackup.FromSnapshot(SharedVaultSync.Open(open.Key, r.Payload));
                    items.Add(new SharedItem(r.Id, item, r.Pending, r.ChangedBy, r.UpdatedAt));
                }
                catch (Exception ex) when (ex is CryptographicException or FormatException or System.Text.Json.JsonException)
                {
                    VaultGuard.Services.Logging.AppLogger.Warning("A shared item couldn't be read", ex);
                }
            }
            return (items.OrderBy(i => i.Item.Title, StringComparer.CurrentCultureIgnoreCase).ToList(), null);
        }
        finally { CryptographicOperations.ZeroMemory(open.Key); }
    }

    /// <summary>
    /// Saves a change to (rowId > 0) or a new item in (rowId 0) a vault shared with me with full access. Members see
    /// it straight away; the owner's own item changes the next time their app is unlocked.
    /// </summary>
    public async Task<string?> SaveAsync(int shareId, int rowId, PasswordItem item)
    {
        string? error = null;
        if (await OpenKeyAsync(shareId, e => error = e) is not { } open) return error;
        try
        {
            if (!open.Me.CanEdit) return "You can view this vault but not change it.";
            if (string.IsNullOrWhiteSpace(item.Title)) return "Give the item a title.";
            var payload = SharedVaultSync.Seal(open.Key, SharedVaultSync.SnapshotFor(item));
            SharedVaultItem? row;
            if (rowId == 0)
            {
                row = new SharedVaultItem { SharedVaultId = shareId, SourceItemId = 0 };
                _db.SharedVaultItems.Add(row);
            }
            else
            {
                row = await _db.SharedVaultItems.FirstOrDefaultAsync(r => r.Id == rowId && r.SharedVaultId == shareId && !r.PendingDelete);
                if (row == null) return "That item is no longer in the vault.";
            }
            row.Payload = payload;
            row.Pending = true;
            row.ChangedBy = open.Me.Email;
            row.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            return null;
        }
        finally { CryptographicOperations.ZeroMemory(open.Key); }
    }

    /// <summary>Deletes an item from a vault shared with me (full access). The owner's copy goes to their Recently Deleted.</summary>
    public async Task<string?> DeleteAsync(int shareId, int rowId)
    {
        string? error = null;
        if (await OpenKeyAsync(shareId, e => error = e) is not { } open) return error;
        CryptographicOperations.ZeroMemory(open.Key);
        if (!open.Me.CanEdit) return "You can view this vault but not change it.";
        var row = await _db.SharedVaultItems.FirstOrDefaultAsync(r => r.Id == rowId && r.SharedVaultId == shareId);
        if (row == null) return null;
        if (row.SourceItemId == 0) _db.SharedVaultItems.Remove(row); // added by a member and never applied
        else { row.Pending = true; row.PendingDelete = true; row.ChangedBy = open.Me.Email; row.UpdatedAt = DateTime.UtcNow; }
        await _db.SaveChangesAsync();
        return null;
    }

    /// <summary>Leaves a vault someone shared with me.</summary>
    public async Task<string?> LeaveAsync(int shareId)
    {
        if (_user == null || await _user.GetUserIdAsync() is not { } id) return Locked;
        var m = await _db.SharedVaultMembers.FirstOrDefaultAsync(m => m.SharedVaultId == shareId && m.UserId == id);
        if (m == null) return null;
        _db.SharedVaultMembers.Remove(m);
        await _db.SaveChangesAsync();
        return null;
    }
}
