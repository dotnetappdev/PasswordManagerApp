using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VaultGuard.DAL;
using VaultGuard.Models;
using VaultGuard.Services.Security;
using VaultGuard.Services.Utilities;
using VaultGuard.Services.Backup;

namespace VaultGuard.Services.Services;

/// <summary>One earlier version of an item, as shown in its history.</summary>
/// <param name="Changes">What this version had that the next one changed, e.g. "Password", "Notes".</param>
public sealed record ItemVersionInfo(int Id, DateTime CreatedAt, string Title, IReadOnlyList<string> Changes);

public interface IItemHistoryService
{
    /// <summary>The item's earlier versions, newest first. Empty when the item isn't the user's or the vault is locked.</summary>
    Task<IReadOnlyList<ItemVersionInfo>> ListAsync(int itemId);

    /// <summary>Puts an earlier version back. The version it replaces is kept in the history, so this can be undone.</summary>
    Task<bool> RestoreAsync(int itemId, int versionId);
}

/// <summary>
/// Item history: whenever an item is changed, the version being replaced is kept (whole item, encrypted with the
/// vault key, newest <see cref="MaxVersions"/> per item). Recorded by <see cref="PasswordItemService.UpdateAsync"/>.
/// </summary>
public static class ItemHistory
{
    public const int MaxVersions = 30;

    /// <summary>Values that change without the user editing the item: not a new version, and kept as they are on restore.</summary>
    public static readonly HashSet<string> NotAnEdit = new(StringComparer.Ordinal)
    {
        "CreatedAt", "LastModified", "UpdatedAt", "LastUsed", "LastUsedAt", "LastAccessedAt", "LastAutoFill", "UsageCount",
        "IsFavorite", "IsArchived", "IsDeleted", "PasswordLastChanged", "Version", "LastEditedBy"
    };

    /// <summary>App-internal custom fields (password history, flags): never part of a version.</summary>
    public static bool IsInternal(CustomField f) =>
        f.Name.StartsWith("vaultguard.", StringComparison.OrdinalIgnoreCase)
        || string.Equals(f.Name, PasswordHistoryHelper.HistoryFieldName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Called before an update is saved: if <paramref name="incoming"/> differs from what's stored, adds the stored
    /// version to the history (saved with the update). Best effort: never stops the save.
    /// </summary>
    public static async Task RecordAsync(VaultGuardDbContext db, PasswordItem incoming, VaultCipher cipher)
    {
        var previous = await db.PasswordItems.AsNoTracking()
            .Include(p => p.LoginItem).Include(p => p.CreditCardItem).Include(p => p.SecureNoteItem)
            .Include(p => p.WiFiItem).Include(p => p.PasskeyItem).Include(p => p.CustomFields)
            .FirstOrDefaultAsync(p => p.Id == incoming.Id);
        if (previous == null) return;
        cipher.Open(previous);

        var before = Snapshot(previous);
        if (Differences(before, Snapshot(incoming)).Count == 0) return;

        // Keep the newest MaxVersions (the one added below counts). Queried first: if the table is missing (an old
        // database the startup fix couldn't change), this throws before anything is added, so the save still works.
        var old = await db.ItemVersions.Where(v => v.PasswordItemId == incoming.Id)
            .OrderByDescending(v => v.CreatedAt).ThenByDescending(v => v.Id)
            .Skip(MaxVersions - 1).ToListAsync();
        db.ItemVersions.RemoveRange(old);
        db.ItemVersions.Add(new ItemVersion
        {
            PasswordItemId = incoming.Id,
            UserId = previous.UserId ?? incoming.UserId ?? string.Empty,
            CreatedAt = DateTime.UtcNow,
            Snapshot = cipher.Encrypt(before.ToJsonString())
        });
    }

    private static JsonObject Snapshot(PasswordItem item)
    {
        var json = EncryptedVaultBackup.Snapshot(item);
        json.Remove("collection"); json.Remove("category"); json.Remove("tags"); // not versioned
        if (json["customFields"] is JsonArray fields)
            foreach (var f in fields.ToList())
                if (f?["name"]?.GetValue<string>() is { } n && (n.StartsWith("vaultguard.", StringComparison.OrdinalIgnoreCase)))
                    fields.Remove(f);
        return json;
    }

    private static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
    {
        ["Title"] = "Title", ["Description"] = "Description", ["Website"] = "Website", ["WebsiteUrl"] = "Website",
        ["Username"] = "Username", ["Password"] = "Password", ["TotpSecret"] = "Authenticator", ["Notes"] = "Notes",
        ["Email"] = "Email", ["PhoneNumber"] = "Phone number", ["CardNumber"] = "Card number", ["CVV"] = "Security code",
        ["PIN"] = "PIN", ["ExpiryDate"] = "Expiry date", ["CardholderName"] = "Name on card", ["Content"] = "Note",
        ["NetworkName"] = "Network name", ["customFields"] = "Custom fields"
    };

    private static string Label(string key) =>
        Labels.TryGetValue(key, out var l) ? l
        : System.Text.RegularExpressions.Regex.Replace(key, "(?<=[a-z])(?=[A-Z])", " ");

    /// <summary>
    /// What changed between two snapshots, as labels. A secret the newer one doesn't have (an item saved without
    /// being opened) counts as unchanged: saving can't clear a secret.
    /// </summary>
    public static List<string> Differences(JsonObject older, JsonObject newer)
    {
        var changes = new List<string>();
        void Compare(JsonObject? a, JsonObject? b, Type type)
        {
            a ??= new JsonObject(); b ??= new JsonObject();
            foreach (var key in a.Select(k => k.Key).Union(b.Select(k => k.Key)).Distinct())
            {
                if (NotAnEdit.Contains(key)) continue;
                var prop = type.GetProperty(key);
                if (!b.ContainsKey(key) && prop != null && EncryptedVaultBackup.IsSecret(prop)) continue;
                if (!JsonNode.DeepEquals(a[key], b[key]))
                {
                    var label = Label(key);
                    if (!changes.Contains(label)) changes.Add(label);
                }
            }
        }
        Compare(older["item"] as JsonObject, newer["item"] as JsonObject, typeof(PasswordItem));
        foreach (var (name, type) in EncryptedVaultBackup.SnapshotParts)
            if (older[name] != null || newer[name] != null)
                Compare(older[name] as JsonObject, newer[name] as JsonObject, type);

        // Custom fields: a secret field the newer item couldn't read has no value; compare it by name only.
        var oldFields = (older["customFields"] as JsonArray ?? new JsonArray()).Select(Field).ToList();
        var newFields = (newer["customFields"] as JsonArray ?? new JsonArray()).Select(Field).ToList();
        var same = oldFields.Count == newFields.Count && oldFields.Zip(newFields).All(p =>
            p.First.Name == p.Second.Name && p.First.Type == p.Second.Type && (p.Second.Unread || p.First.Unread || p.First.Value == p.Second.Value));
        if (!same) changes.Add(Label("customFields"));
        return changes;

        static (string Name, string Value, string Type, bool Unread) Field(JsonNode? f) => (
            f?["name"]?.GetValue<string>() ?? "", f?["value"]?.GetValue<string>() ?? "", f?["type"]?.GetValue<string>() ?? "",
            f?["unread"]?.GetValue<bool>() == true);
    }

    /// <summary>The snapshot of an opened item, as stored in the history (for comparisons).</summary>
    public static JsonObject SnapshotOf(PasswordItem openedItem) => Snapshot(openedItem);
}

/// <summary>Lists and restores an item's earlier versions for the signed-in user (owner only, vault unlocked).</summary>
public sealed class ItemHistoryService : IItemHistoryService
{
    private readonly VaultGuardDbContext _db;
    private readonly ICurrentVaultUser? _user;

    public ItemHistoryService(VaultGuardDbContext db, ICurrentVaultUser? user = null)
    {
        _db = db;
        _user = user;
    }

    private PasswordItemService Items => new(_db, _user);

    /// <summary>
    /// The owner check, without leaving anything tracked: the context is shared with the page, and an extra tracked
    /// copy of the item makes its next save fail ("another instance with the same key is already being tracked").
    /// </summary>
    private async Task<PasswordItem?> FindOwnedUntrackedAsync(int itemId)
    {
        var before = _db.ChangeTracker.Entries().Select(e => e.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        try { return await Items.GetByIdAsync(itemId); }
        finally
        {
            foreach (var e in _db.ChangeTracker.Entries().Where(e => !before.Contains(e.Entity)).ToList())
                e.State = EntityState.Detached;
        }
    }

    public async Task<IReadOnlyList<ItemVersionInfo>> ListAsync(int itemId)
    {
        var item = await FindOwnedUntrackedAsync(itemId);
        if (item == null || _user == null) return Array.Empty<ItemVersionInfo>();
        using var cipher = await _user.GetSessionCipherAsync();
        if (cipher == null) return Array.Empty<ItemVersionInfo>();

        var versions = await _db.ItemVersions.AsNoTracking().Where(v => v.PasswordItemId == itemId)
            .OrderByDescending(v => v.CreatedAt).ThenByDescending(v => v.Id).ToListAsync();
        var current = await _db.PasswordItems.AsNoTracking()
            .Include(p => p.LoginItem).Include(p => p.CreditCardItem).Include(p => p.SecureNoteItem)
            .Include(p => p.WiFiItem).Include(p => p.PasskeyItem).Include(p => p.CustomFields)
            .FirstAsync(p => p.Id == itemId);
        cipher.Open(current);

        var newer = ItemHistory.SnapshotOf(current);
        var list = new List<ItemVersionInfo>();
        foreach (var v in versions)
        {
            JsonObject snapshot;
            try { snapshot = JsonNode.Parse(cipher.Decrypt(v.Snapshot))!.AsObject(); }
            catch (Exception ex)
            {
                VaultGuard.Services.Logging.AppLogger.Warning("An item version couldn't be read", ex);
                continue;
            }
            var title = snapshot["item"]?["Title"]?.GetValue<string>() ?? item.Title;
            list.Add(new ItemVersionInfo(v.Id, v.CreatedAt, title, ItemHistory.Differences(snapshot, newer)));
            newer = snapshot;
        }
        return list;
    }

    public async Task<bool> RestoreAsync(int itemId, int versionId)
    {
        var items = Items;
        var item = await items.GetByIdAsync(itemId);
        if (item == null || _user == null) return false;
        var version = await _db.ItemVersions.AsNoTracking().FirstOrDefaultAsync(v => v.Id == versionId && v.PasswordItemId == itemId);
        if (version == null) return false;
        using var cipher = await _user.GetSessionCipherAsync()
            ?? throw new VaultKeyRequiredException("The vault is locked. Unlock it to restore an earlier version.");

        cipher.Open(item);
        EncryptedVaultBackup.ApplySnapshot(cipher.Decrypt(version.Snapshot), item, ItemHistory.NotAnEdit, ItemHistory.IsInternal);
        await items.UpdateAsync(item); // keeps the version being replaced
        return true;
    }
}
