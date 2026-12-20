namespace VaultGuard.Models;

/// <summary>
/// An earlier version of a vault item, saved each time the item is changed so it can be looked at or restored.
/// <see cref="Snapshot"/> is the whole item as it was (title, fields, secrets, notes, custom fields), as JSON
/// encrypted with the owner's vault key: nothing about the old version is readable in the database.
/// Kept out of <see cref="PasswordItem"/>'s navigation properties on purpose: item lists never load history.
/// </summary>
public class ItemVersion
{
    public int Id { get; set; }

    public int PasswordItemId { get; set; }

    public string UserId { get; set; } = string.Empty;

    /// <summary>When this version was replaced (the time of the change that made it history).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>The item as it was, encrypted with the owner's vault key.</summary>
    public string Snapshot { get; set; } = string.Empty;
}
