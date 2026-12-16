using Microsoft.EntityFrameworkCore;
using VaultGuard.Models;

namespace VaultGuard.Services.Utilities;

/// <summary>
/// The desktop app keeps one database context for the whole session, so loading items again hands back the same
/// objects. Lists only redraw a row when they get a different object, so after an item is edited its row (title,
/// username, icon, tags) stayed as it was. <see cref="Forget"/> drops just that item (and the rows that belong to it)
/// from the context, so the next load builds a fresh object for it while every other item stays as it is.
/// </summary>
public static class TrackedItems
{
    public static void Forget(DbContext db, int passwordItemId)
    {
        foreach (var entry in db.ChangeTracker.Entries().ToList())
        {
            // Never throw away changes that haven't been saved yet.
            if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted) continue;

            var belongs = entry.Entity switch
            {
                PasswordItem p => p.Id == passwordItemId,
                LoginItem l => l.PasswordItemId == passwordItemId,
                CreditCardItem c => c.PasswordItemId == passwordItemId,
                SecureNoteItem s => s.PasswordItemId == passwordItemId,
                WiFiItem w => w.PasswordItemId == passwordItemId,
                PasskeyItem k => k.PasswordItemId == passwordItemId,
                CustomField f => f.PasswordItemId == passwordItemId,
                // The item <-> tag link rows (PasswordItemTags); the tags themselves are shared, so they stay.
                IDictionary<string, object> link => link.Values.OfType<int>().Any()
                    && entry.Metadata.ClrType == typeof(Dictionary<string, object>)
                    && entry.Metadata.GetForeignKeys().Any(fk => fk.PrincipalEntityType.ClrType == typeof(PasswordItem)
                        && fk.Properties.All(p => link.TryGetValue(p.Name, out var v) && v is int i && i == passwordItemId)),
                _ => false
            };
            if (belongs) entry.State = EntityState.Detached;
        }
    }
}
