namespace VaultGuard.Models;

/// <summary>
/// A file attached to a vault item. Everything about the file except its size is encrypted:
/// <list type="bullet">
/// <item><see cref="Data"/> is the file encrypted with AES-256-GCM under a random key made for this file
/// (12-byte nonce, then 16-byte tag, then ciphertext).</item>
/// <item><see cref="WrappedKey"/> is that file key, encrypted with the owner's vault key.</item>
/// <item><see cref="EncryptedName"/> is the file name and type, encrypted with the owner's vault key.</item>
/// </list>
/// Kept out of <see cref="PasswordItem"/>'s navigation properties on purpose: item lists never load file data.
/// </summary>
public class ItemAttachment
{
    public int Id { get; set; }

    public int PasswordItemId { get; set; }

    public string UserId { get; set; } = string.Empty;

    public string EncryptedName { get; set; } = string.Empty;

    public string WrappedKey { get; set; } = string.Empty;

    /// <summary>Size of the original file in bytes.</summary>
    public long Size { get; set; }

    public byte[] Data { get; set; } = Array.Empty<byte>();

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
