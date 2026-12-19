using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VaultGuard.DAL;
using VaultGuard.Models;
using VaultGuard.Services.Interfaces;
using VaultGuard.Services.Security;

namespace VaultGuard.Services.Services;

/// <summary>
/// Stores attachments encrypted: each file gets its own random AES-256-GCM key; that key and the file's name/type
/// are encrypted with the owner's vault key (the same key that protects their passwords). Only the owner of an
/// item can add, read or remove its files, and only while their vault is unlocked.
/// </summary>
public sealed class AttachmentService : IAttachmentService
{
    private const int NonceSize = 12, TagSize = 16, KeySize = 32;

    private readonly VaultGuardDbContext _db;
    private readonly ICurrentVaultUser _currentUser;

    public AttachmentService(VaultGuardDbContext db, ICurrentVaultUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<IReadOnlyList<AttachmentInfo>> ListAsync(int itemId)
    {
        var userId = await UserIdAsync();
        using var cipher = await CipherAsync();
        // Never load the file data for a list.
        var rows = await _db.ItemAttachments.AsNoTracking()
            .Where(a => a.PasswordItemId == itemId && a.UserId == userId)
            .OrderBy(a => a.CreatedAt)
            .Select(a => new { a.Id, a.PasswordItemId, a.EncryptedName, a.Size, a.CreatedAt })
            .ToListAsync();
        return rows.Select(r =>
        {
            var (name, type) = ReadName(cipher, r.EncryptedName);
            return new AttachmentInfo(r.Id, r.PasswordItemId, name, type, r.Size, r.CreatedAt);
        }).ToList();
    }

    public async Task<AttachmentInfo> AddAsync(int itemId, string fileName, string? contentType, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.LongLength > IAttachmentService.MaxFileBytes)
            throw new InvalidOperationException($"That file is too big. Files can be up to {IAttachmentService.MaxFileBytes / (1024 * 1024)} MB.");
        var userId = await UserIdAsync();
        var owner = await _db.PasswordItems.AsNoTracking().Where(p => p.Id == itemId).Select(p => p.UserId).FirstOrDefaultAsync();
        if (owner == null) throw new InvalidOperationException("That item no longer exists.");
        if (owner != userId) throw new UnauthorizedAccessException("You can only attach files to your own items.");

        using var cipher = await CipherAsync();
        var name = CleanName(fileName);
        var type = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType.Trim();

        var key = RandomNumberGenerator.GetBytes(KeySize);
        try
        {
            var row = new ItemAttachment
            {
                PasswordItemId = itemId,
                UserId = userId,
                EncryptedName = cipher.Encrypt(JsonSerializer.Serialize(new NameRecord(name, type))),
                WrappedKey = cipher.Encrypt(Convert.ToBase64String(key)),
                Size = content.LongLength,
                Data = Seal(key, content),
                CreatedAt = DateTime.UtcNow
            };
            _db.ItemAttachments.Add(row);
            await _db.SaveChangesAsync();
            _db.Entry(row).State = EntityState.Detached; // don't keep the file in the shared context
            return new AttachmentInfo(row.Id, itemId, name, type, row.Size, row.CreatedAt);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public async Task<(AttachmentInfo Info, byte[] Content)> OpenAsync(int attachmentId)
    {
        var userId = await UserIdAsync();
        var row = await _db.ItemAttachments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == attachmentId && a.UserId == userId)
                  ?? throw new InvalidOperationException("That file no longer exists.");
        using var cipher = await CipherAsync();
        var (name, type) = ReadName(cipher, row.EncryptedName);
        var key = Convert.FromBase64String(cipher.Decrypt(row.WrappedKey));
        try
        {
            return (new AttachmentInfo(row.Id, row.PasswordItemId, name, type, row.Size, row.CreatedAt), Open(key, row.Data));
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public async Task DeleteAsync(int attachmentId)
    {
        var userId = await UserIdAsync();
        await _db.ItemAttachments.Where(a => a.Id == attachmentId && a.UserId == userId).ExecuteDeleteAsync();
    }

    // ── encryption ────────────────────────────────────────────────────────────

    /// <summary>nonce | tag | ciphertext.</summary>
    internal static byte[] Seal(byte[] key, byte[] plain)
    {
        var output = new byte[NonceSize + TagSize + plain.Length];
        var nonce = output.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plain, output.AsSpan(NonceSize + TagSize), output.AsSpan(NonceSize, TagSize));
        return output;
    }

    internal static byte[] Open(byte[] key, byte[] sealedData)
    {
        if (sealedData.Length < NonceSize + TagSize) throw new CryptographicException("The file is damaged.");
        var plain = new byte[sealedData.Length - NonceSize - TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(sealedData.AsSpan(0, NonceSize), sealedData.AsSpan(NonceSize + TagSize), sealedData.AsSpan(NonceSize, TagSize), plain);
        return plain;
    }

    private sealed record NameRecord(string N, string T);

    private static (string Name, string Type) ReadName(VaultCipher cipher, string encrypted)
    {
        try
        {
            var r = JsonSerializer.Deserialize<NameRecord>(cipher.Decrypt(encrypted));
            return (r?.N ?? "file", r?.T ?? "application/octet-stream");
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException)
        {
            return ("(can't be read)", "application/octet-stream");
        }
    }

    /// <summary>Just the file name (no folders), without characters Windows can't save.</summary>
    public static string CleanName(string? fileName)
    {
        var name = Path.GetFileName((fileName ?? "").Replace('\\', '/').Split('/').Last()).Trim();
        foreach (var c in Path.GetInvalidFileNameChars().Concat(new[] { '<', '>', ':', '"', '|', '?', '*' }))
            name = name.Replace(c, '_');
        name = name.Trim('.', ' ');
        if (name.Length > 200) name = name[..150] + name[^50..];
        return name.Length == 0 ? "file" : name;
    }

    private async Task<string> UserIdAsync() =>
        await _currentUser.GetUserIdAsync() ?? throw new UnauthorizedAccessException("Sign in to use attachments.");

    private async Task<VaultCipher> CipherAsync() =>
        await _currentUser.GetSessionCipherAsync()
        ?? throw new VaultKeyRequiredException("Unlock your vault to use attachments.");
}
