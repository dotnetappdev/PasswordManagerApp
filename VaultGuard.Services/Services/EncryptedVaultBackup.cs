using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Konscious.Security.Cryptography;
using VaultGuard.Models;

namespace VaultGuard.Services.Backup;

/// <summary>
/// A portable, password-protected copy of a vault: a ".vgbackup" file that any Vault Guard app (Windows, web,
/// phone), on any account, can import. Unlike the database backup, it doesn't depend on this account's vault key,
/// so it still opens after a reinstall, a new account or a move to another server. Unlike CSV, nothing in it is
/// readable without the backup password.
///
/// File: UTF-8 JSON <c>{ format, version, kdf, memoryKib, iterations, parallelism, salt, nonce, createdUtc, items, data }</c>.
/// The key is Argon2id(password, salt) (the same settings the app uses for master passwords); <c>data</c> is
/// AES-256-GCM over the gzipped item list, with every header field bound in as associated data, so a changed
/// header (e.g. weaker Argon2 settings) fails to open instead of being trusted.
/// </summary>
public static class EncryptedVaultBackup
{
    public const string FileExtension = ".vgbackup";
    public const string Format = "vaultguard-backup";
    public const int Version = 1;
    public const int MinPasswordLength = 8;

    // Argon2id, as for master passwords (64 MiB, 3 passes, 4 lanes). Limits on open stop a crafted file asking for
    // gigabytes of memory.
    private const int MemoryKib = 65536, Iterations = 3, Parallelism = 4;
    private const int MaxMemoryKib = 1 << 20, MaxIterations = 20, MaxParallelism = 16;
    private const int MaxFileBytes = 256 * 1024 * 1024;

    /// <summary>A backup that opened: the items (new, unsaved, plaintext) and where they were filed.</summary>
    public sealed record Contents(List<BackupItem> Items, DateTime CreatedUtc);

    /// <summary>One item: the vault item itself plus the names of its collection, category and tags.</summary>
    public sealed record BackupItem(PasswordItem Item, string? Collection, string? Category, List<string> Tags);

    public sealed class WrongPasswordException : Exception
    {
        public WrongPasswordException() : base("That backup password isn't right, or the file has been changed.") { }
    }

    public sealed class InvalidBackupException(string message) : Exception(message);

    /// <summary>The password rule shown to the user, or null when it's fine.</summary>
    public static string? CheckPassword(string? password, string? confirm = null)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
            return $"Use a backup password of at least {MinPasswordLength} characters.";
        if (confirm != null && confirm != password) return "The two passwords don't match.";
        return null;
    }

    /// <summary>
    /// Writes a backup of <paramref name="items"/>. They must already be decrypted (opened with the vault key);
    /// collection/category names come from <paramref name="collectionNames"/>/<paramref name="categoryNames"/>
    /// when the navigation properties aren't loaded.
    /// </summary>
    public static byte[] Create(IEnumerable<PasswordItem> items, string password, DateTime nowUtc,
        IReadOnlyDictionary<int, string>? collectionNames = null, IReadOnlyDictionary<int, string>? categoryNames = null)
    {
        if (CheckPassword(password) is { } problem) throw new ArgumentException(problem, nameof(password));

        var list = new JsonArray();
        foreach (var item in items)
        {
            if (item.IsDeleted) continue;
            list.Add(ItemToJson(item,
                item.Collection?.Name ?? (item.CollectionId is int co && collectionNames?.TryGetValue(co, out var cn) == true ? cn : null),
                item.Category?.Name ?? (item.CategoryId is int ca && categoryNames?.TryGetValue(ca, out var gn) == true ? gn : null)));
        }
        var payload = new JsonObject { ["items"] = list };
        var plain = Gzip(Encoding.UTF8.GetBytes(payload.ToJsonString()));

        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var header = new Header(Format, Version, "argon2id", MemoryKib, Iterations, Parallelism,
            Convert.ToBase64String(salt), Convert.ToBase64String(nonce), nowUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), list.Count);

        var key = DeriveKey(password, salt, header);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        try
        {
            using var gcm = new AesGcm(key, 16);
            gcm.Encrypt(nonce, plain, cipher, tag, header.AssociatedData());
        }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }

        var file = new JsonObject
        {
            ["format"] = header.Format, ["version"] = header.Version, ["kdf"] = header.Kdf,
            ["memoryKib"] = header.MemoryKib, ["iterations"] = header.Iterations, ["parallelism"] = header.Parallelism,
            ["salt"] = header.Salt, ["nonce"] = header.Nonce, ["createdUtc"] = header.CreatedUtc, ["items"] = header.Items,
            ["data"] = Convert.ToBase64String(cipher.Concat(tag).ToArray())
        };
        return Encoding.UTF8.GetBytes(file.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>What <see cref="CreateFromVaultAsync"/> wrote.</summary>
    public sealed record Written(byte[] File, int Items, int Unreadable);

    /// <summary>
    /// Backs up every item the user owns. <paramref name="open"/> decrypts one item in place with the vault key (the
    /// host's own way of doing that) and says whether it could; items it can't open are left out and counted.
    /// The items come from <paramref name="items"/>, which should use a context of its own: opened items must never
    /// be saved back.
    /// </summary>
    public static async Task<Written> CreateFromVaultAsync(VaultGuard.Services.Interfaces.IPasswordItemService items,
        Func<PasswordItem, Task<bool>> open, string password, DateTime nowUtc)
    {
        if (CheckPassword(password) is { } problem) throw new ArgumentException(problem, nameof(password));
        var all = (await items.GetAllAsync()).Where(i => !i.IsDeleted).ToList();
        var readable = new List<PasswordItem>();
        foreach (var item in all)
            if (await open(item)) readable.Add(item);
        var file = await Task.Run(() => Create(readable, password, nowUtc)); // Argon2: keep it off the UI thread
        return new Written(file, readable.Count, all.Count - readable.Count);
    }

    /// <summary>A file name like "Vault Guard backup 2026-12-20.vgbackup".</summary>
    public static string SuggestedFileName(DateTime localNow) => $"Vault Guard backup {localNow:yyyy-MM-dd}{FileExtension}";

    /// <summary>True when the bytes look like a Vault Guard backup (without needing the password).</summary>
    public static bool LooksLikeBackup(byte[] file)
    {
        try { return ReadHeader(file, out _) != null; } catch { return false; }
    }

    /// <summary>Opens a backup. Throws <see cref="WrongPasswordException"/> or <see cref="InvalidBackupException"/>.</summary>
    public static Contents Open(byte[] file, string password)
    {
        var header = ReadHeader(file, out var data) ?? throw new InvalidBackupException("This isn't a Vault Guard backup file.");
        if (data.Length < 16) throw new InvalidBackupException("The backup file is damaged.");
        var salt = Convert.FromBase64String(header.Salt);
        var nonce = Convert.FromBase64String(header.Nonce);
        if (salt.Length < 16 || nonce.Length != 12) throw new InvalidBackupException("The backup file is damaged.");

        var key = DeriveKey(password ?? "", salt, header);
        var plain = new byte[data.Length - 16];
        try
        {
            using var gcm = new AesGcm(key, 16);
            gcm.Decrypt(nonce, data.AsSpan(0, data.Length - 16), data.AsSpan(data.Length - 16), plain, header.AssociatedData());
        }
        catch (AuthenticationTagMismatchException) { throw new WrongPasswordException(); }
        finally { CryptographicOperations.ZeroMemory(key); }

        byte[] json;
        try { json = Gunzip(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var items = new List<BackupItem>();
            foreach (var e in doc.RootElement.GetProperty("items").EnumerateArray()) items.Add(ItemFromJson(e));
            return new Contents(items, DateTime.TryParse(header.CreatedUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at : default);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        { throw new InvalidBackupException("The backup opened but its contents couldn't be read."); }
        finally { CryptographicOperations.ZeroMemory(json); }
    }

    // ---------- header & key ----------

    private sealed record Header(string Format, int Version, string Kdf, int MemoryKib, int Iterations, int Parallelism,
        string Salt, string Nonce, string CreatedUtc, int Items)
    {
        public byte[] AssociatedData() => Encoding.UTF8.GetBytes(
            $"{Format}|{Version}|{Kdf}|{MemoryKib}|{Iterations}|{Parallelism}|{Salt}|{Nonce}|{CreatedUtc}|{Items}");
    }

    private static Header? ReadHeader(byte[] file, out byte[] data)
    {
        data = Array.Empty<byte>();
        if (file.Length == 0 || file.Length > MaxFileBytes) return null;
        using var doc = JsonDocument.Parse(file);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("format", out var f) || f.GetString() != Format) return null;
        var version = r.GetProperty("version").GetInt32();
        if (version > Version) throw new InvalidBackupException("This backup was made by a newer Vault Guard. Update Vault Guard to open it.");
        var h = new Header(Format, version, r.GetProperty("kdf").GetString() ?? "",
            r.GetProperty("memoryKib").GetInt32(), r.GetProperty("iterations").GetInt32(), r.GetProperty("parallelism").GetInt32(),
            r.GetProperty("salt").GetString() ?? "", r.GetProperty("nonce").GetString() ?? "",
            r.GetProperty("createdUtc").GetString() ?? "", r.GetProperty("items").GetInt32());
        if (h.Kdf != "argon2id" || h.MemoryKib < 8192 || h.MemoryKib > MaxMemoryKib || h.Iterations < 1 || h.Iterations > MaxIterations
            || h.Parallelism < 1 || h.Parallelism > MaxParallelism)
            throw new InvalidBackupException("The backup file has settings Vault Guard doesn't accept.");
        data = Convert.FromBase64String(r.GetProperty("data").GetString() ?? "");
        return h;
    }

    private static byte[] DeriveKey(string password, byte[] salt, Header h)
    {
        var pw = Encoding.UTF8.GetBytes(password);
        try
        {
            using var argon = new Argon2id(pw) { Salt = salt, MemorySize = h.MemoryKib, Iterations = h.Iterations, DegreeOfParallelism = h.Parallelism };
            return argon.GetBytes(32);
        }
        finally { CryptographicOperations.ZeroMemory(pw); }
    }

    private static byte[] Gzip(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true)) gz.Write(data);
        return ms.ToArray();
    }

    private static byte[] Gunzip(byte[] data)
    {
        using var input = new MemoryStream(data);
        using var gz = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = gz.Read(buffer)) > 0)
        {
            output.Write(buffer, 0, n);
            if (output.Length > MaxFileBytes * 4L) throw new InvalidBackupException("The backup file is too large.");
        }
        return output.ToArray();
    }

    // ---------- items ----------
    // Every plain value of the item and its login / card / note / Wi-Fi / passkey part is copied by reflection, so
    // fields added to the model later are backed up without touching this file. Left out: database keys and owners,
    // the stored (encrypted) forms of secrets, and navigation properties.

    private static readonly HashSet<string> SkipNames = new(StringComparer.Ordinal)
    {
        "Id", "UserId", "PasswordItemId", "CategoryId", "CollectionId", "VaultId", "StoredValue",
        // PasswordItem shortcuts onto LoginItem: the login part carries them.
        "Username", "Password", "WebsiteUrl"
    };

    private static bool Skip(PropertyInfo p, bool top) =>
        p.GetIndexParameters().Length > 0 || !p.CanRead || !p.CanWrite
        || (SkipNames.Contains(p.Name) && (top || p.Name is "Id" or "UserId" or "PasswordItemId" or "StoredValue"))
        || p.Name.StartsWith("Encrypted", StringComparison.Ordinal)
        || p.Name.EndsWith("Nonce", StringComparison.Ordinal) || p.Name.EndsWith("AuthTag", StringComparison.Ordinal)
        || !IsPlain(p.PropertyType);

    private static bool IsPlain(Type t)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        return t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(DateTime) || t == typeof(DateTimeOffset)
            || t == typeof(decimal) || t == typeof(Guid) || t == typeof(TimeSpan);
    }

    private static readonly (string Name, Func<PasswordItem, object?> Get, Action<PasswordItem, object> Set, Type Type)[] Parts =
    {
        ("login", i => i.LoginItem, (i, v) => i.LoginItem = (LoginItem)v, typeof(LoginItem)),
        ("card", i => i.CreditCardItem, (i, v) => i.CreditCardItem = (CreditCardItem)v, typeof(CreditCardItem)),
        ("note", i => i.SecureNoteItem, (i, v) => i.SecureNoteItem = (SecureNoteItem)v, typeof(SecureNoteItem)),
        ("wifi", i => i.WiFiItem, (i, v) => i.WiFiItem = (WiFiItem)v, typeof(WiFiItem)),
        ("passkey", i => i.PasskeyItem, (i, v) => i.PasskeyItem = (PasskeyItem)v, typeof(PasskeyItem)),
    };

    private static JsonObject Values(object o, bool top)
    {
        var obj = new JsonObject();
        foreach (var p in o.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (Skip(p, top)) continue;
            var v = p.GetValue(o);
            if (v == null) continue;
            obj[p.Name] = JsonSerializer.SerializeToNode(v, p.PropertyType);
        }
        return obj;
    }

    private static void Apply(object o, JsonElement values, bool top)
    {
        foreach (var p in o.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (Skip(p, top) || !values.TryGetProperty(p.Name, out var v)) continue;
            try { p.SetValue(o, v.Deserialize(p.PropertyType)); }
            catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException) { /* a value this version can't take */ }
        }
    }

    // ---------- snapshots (item history) ----------

    /// <summary>The item's values as JSON (same shape as one backup item). The item must be opened (decrypted).</summary>
    public static JsonObject Snapshot(PasswordItem item) => ItemToJson(item, item.Collection?.Name, item.Category?.Name, history: true);

    /// <summary>Reads a snapshot back into a new, unsaved item.</summary>
    public static PasswordItem FromSnapshot(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return ItemFromJson(doc.RootElement).Item;
    }

    /// <summary>The section names of a snapshot that hold an item part (login, card, note, wifi, passkey).</summary>
    public static IEnumerable<(string Name, Type Type)> SnapshotParts => Parts.Select(p => (p.Name, p.Type));

    /// <summary>
    /// Puts an earlier version's values back onto <paramref name="target"/> (an opened, tracked item): every value
    /// the version had, cleared where it had none, and its custom fields. Kept as they are now: ids, owner,
    /// collection, category, tags, favourite/archived, dates and usage counts, and app-internal fields.
    /// Secrets the version had no value for are left alone (they can't be cleared by a save anyway).
    /// </summary>
    public static void ApplySnapshot(string json, PasswordItem target, ISet<string> keep, Func<CustomField, bool> isInternal)
    {
        var source = FromSnapshot(json);
        CopyValues(source, target, top: true, keep);
        foreach (var part in Parts)
        {
            var from = part.Get(source);
            if (from == null) continue;
            var to = part.Get(target);
            if (to == null) { to = Activator.CreateInstance(part.Type)!; part.Set(target, to); }
            CopyValues(from, to, top: false, keep);
        }
        foreach (var f in target.CustomFields.Where(f => !isInternal(f)).ToList()) target.CustomFields.Remove(f);
        foreach (var f in source.CustomFields) target.CustomFields.Add(f);
    }

    private static void CopyValues(object from, object to, bool top, ISet<string> keep)
    {
        foreach (var p in from.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (Skip(p, top) || keep.Contains(p.Name)) continue;
            var value = p.GetValue(from);
            if (value == null && IsSecret(p)) continue;
            p.SetValue(to, value);
        }
    }

    /// <summary>A plaintext-only (encrypted in the database) property, e.g. LoginItem.Password.</summary>
    public static bool IsSecret(PropertyInfo p) =>
        p.DeclaringType != typeof(PasswordItem) && p.GetCustomAttribute<System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute>() != null;

    private static JsonObject ItemToJson(PasswordItem item, string? collection, string? category, bool history = false)
    {
        var o = new JsonObject
        {
            ["item"] = Values(item, top: true),
            ["collection"] = collection,
            ["category"] = category,
            ["tags"] = new JsonArray(item.Tags.Select(t => (JsonNode?)JsonValue.Create(t.Name)).ToArray())
        };
        foreach (var part in Parts)
            if (part.Get(item) is { } value) o[part.Name] = Values(value, top: false);
        // Left out: fields still encrypted with this vault's key (not opened, or app data such as the password
        // history, which only this account's key can read).
        // History snapshots list an unopened secret field as "unread" (no value), so an item saved without being
        // opened isn't mistaken for one whose fields were removed.
        static bool Unread(CustomField f) => f.IsEncrypted && string.IsNullOrEmpty(f.Value);
        var fields = item.CustomFields.Where(f => (history || !Unread(f))
            && !string.Equals(f.Name, "vaultguard.password-history", StringComparison.OrdinalIgnoreCase));
        o["customFields"] = new JsonArray(fields.OrderBy(f => f.DisplayOrder).Select(f =>
        {
            var field = new JsonObject
            {
                ["name"] = f.Name, ["value"] = Unread(f) ? null : f.Value, ["type"] = f.Type.ToString(),
                ["isProtected"] = f.IsProtected, ["isRequired"] = f.IsRequired, ["displayOrder"] = f.DisplayOrder
            };
            if (Unread(f)) field["unread"] = true;
            return (JsonNode?)field;
        }).ToArray());
        return o;
    }

    private static BackupItem ItemFromJson(JsonElement e)
    {
        var item = new PasswordItem();
        Apply(item, e.GetProperty("item"), top: true);
        foreach (var part in Parts)
        {
            if (!e.TryGetProperty(part.Name, out var values) || values.ValueKind != JsonValueKind.Object) continue;
            var value = Activator.CreateInstance(part.Type)!;
            Apply(value, values, top: false);
            part.Set(item, value);
        }
        if (e.TryGetProperty("customFields", out var fields) && fields.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in fields.EnumerateArray())
            {
                if (f.TryGetProperty("unread", out var unread) && unread.ValueKind == JsonValueKind.True) continue;
                var field = new CustomField
                {
                    Name = f.GetProperty("name").GetString() ?? "",
                    IsProtected = f.TryGetProperty("isProtected", out var ip) && ip.ValueKind == JsonValueKind.True,
                    IsRequired = f.TryGetProperty("isRequired", out var ir) && ir.ValueKind == JsonValueKind.True,
                    DisplayOrder = f.TryGetProperty("displayOrder", out var d) && d.TryGetInt32(out var di) ? di : 0
                };
                if (f.TryGetProperty("type", out var t) && Enum.TryParse<CustomFieldType>(t.GetString(), out var ft)) field.Type = ft;
                field.Value = f.TryGetProperty("value", out var v) ? v.GetString() ?? "" : "";
                item.CustomFields.Add(field);
            }
        }
        var tags = e.TryGetProperty("tags", out var ts) && ts.ValueKind == JsonValueKind.Array
            ? ts.EnumerateArray().Select(x => x.GetString()).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).ToList()
            : new List<string>();
        static string? Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return new BackupItem(item, Str(e, "collection"), Str(e, "category"), tags);
    }
}
