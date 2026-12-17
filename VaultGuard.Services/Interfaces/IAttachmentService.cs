namespace VaultGuard.Services.Interfaces;

/// <summary>What the app shows for an attachment (decrypted name and type; never the file data).</summary>
public sealed record AttachmentInfo(int Id, int ItemId, string FileName, string ContentType, long Size, DateTime CreatedAt)
{
    /// <summary>"12 KB", "3.4 MB"…</summary>
    public string SizeText => Size switch
    {
        < 1024 => $"{Size} bytes",
        < 1024 * 1024 => $"{Size / 1024.0:0.#} KB",
        _ => $"{Size / (1024.0 * 1024):0.#} MB"
    };
}

/// <summary>Files attached to vault items, encrypted with the owner's vault key. The vault must be unlocked.</summary>
public interface IAttachmentService
{
    /// <summary>Largest file that can be attached.</summary>
    const long MaxFileBytes = 25L * 1024 * 1024;

    Task<IReadOnlyList<AttachmentInfo>> ListAsync(int itemId);

    /// <summary>Encrypts and stores a file on an item the signed-in user owns.</summary>
    Task<AttachmentInfo> AddAsync(int itemId, string fileName, string? contentType, byte[] content);

    /// <summary>Decrypts an attachment.</summary>
    Task<(AttachmentInfo Info, byte[] Content)> OpenAsync(int attachmentId);

    Task DeleteAsync(int attachmentId);
}
