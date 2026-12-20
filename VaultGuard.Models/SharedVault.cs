using System.ComponentModel.DataAnnotations;

namespace VaultGuard.Models;

/// <summary>
/// A vault its owner shares with other accounts on the same Vault Guard install (family / team sharing).
/// The shared copy of each item is encrypted with this share's own random key (never the owner's vault key), so
/// members can only ever read this vault. The owner keeps the share key encrypted with their own vault key.
/// </summary>
public class SharedVault
{
    public int Id { get; set; }

    /// <summary>The owner's vault that is shared (items in its collections are shared).</summary>
    public int VaultId { get; set; }

    [Required, MaxLength(450)]
    public string OwnerId { get; set; } = string.Empty;

    [MaxLength(256)]
    public string OwnerEmail { get; set; } = string.Empty;

    [MaxLength(100)]
    public string VaultName { get; set; } = string.Empty;

    /// <summary>The share key, encrypted with the owner's vault key ("cipher|nonce|tag").</summary>
    [Required]
    public string OwnerKey { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<SharedVaultMember> Members { get; set; } = new();
    public List<SharedVaultItem> Items { get; set; } = new();
}

/// <summary>Someone a vault is shared with, and what they may do.</summary>
public class SharedVaultMember
{
    public int Id { get; set; }
    public int SharedVaultId { get; set; }

    [Required, MaxLength(450)]
    public string UserId { get; set; } = string.Empty;

    [MaxLength(256)]
    public string Email { get; set; } = string.Empty;

    /// <summary>True: can add, change and delete items. False: read-only.</summary>
    public bool CanEdit { get; set; }

    /// <summary>The share key encrypted with the member's public key (RSA-OAEP-SHA256). Null until they've signed in once.</summary>
    public string? WrappedKey { get; set; }

    /// <summary>Which of the member's key pairs it was wrapped for.</summary>
    [MaxLength(64)]
    public string? KeyId { get; set; }

    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// One item of a shared vault, as members see it: the item's values encrypted with the share key. A member's change
/// is stored here too (<see cref="Pending"/>) until the owner's app applies it to the real item.
/// </summary>
public class SharedVaultItem
{
    public int Id { get; set; }
    public int SharedVaultId { get; set; }

    /// <summary>The owner's item. 0 for an item a member added that the owner's app hasn't created yet.</summary>
    public int SourceItemId { get; set; }

    /// <summary>The item snapshot (JSON), encrypted with the share key ("cipher|nonce|tag").</summary>
    [Required]
    public string Payload { get; set; } = string.Empty;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>A member changed (or added) this item; the owner's app applies it next time it's unlocked.</summary>
    public bool Pending { get; set; }

    /// <summary>A member deleted this item; the owner's app moves it to Recently Deleted.</summary>
    public bool PendingDelete { get; set; }

    [MaxLength(256)]
    public string? ChangedBy { get; set; }
}
