using VaultGuard.Models;
using VaultGuard.Services.Interfaces;

namespace VaultGuard.Services.Utilities;

/// <summary>
/// Turns a category picked from a fixed list (the WPF item dialog's six types, whose Ids are just 1-6) into the Id
/// of the real row with that name in this database, creating it when missing. Saving the list's Id as-is failed
/// with "FOREIGN KEY constraint failed" wherever no category had that Id (and filed items under the wrong one where
/// a different category did).
/// </summary>
public static class CategoryResolver
{
    /// <summary>"Credit Cards", "credit card" and "Credit-Cards" all compare equal.</summary>
    public static string Key(string? name) =>
        new string((name ?? string.Empty).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant().TrimEnd('s');

    public static async Task<int> ResolveIdAsync(ICategoryInterface categories, string name, string? userId,
        string? icon = null, string? color = null, int? preferredId = null)
    {
        var key = Key(name);
        var match = (await categories.GetAllAsync())
            .Where(c => Key(c.Name) == key)
            .OrderByDescending(c => userId != null && c.UserId == userId)
            .ThenByDescending(c => c.Id == preferredId)
            .ThenBy(c => c.Id)
            .FirstOrDefault();
        if (match != null) return match.Id;

        var now = DateTime.UtcNow;
        var created = await categories.CreateAsync(new Category
        {
            Name = name, Icon = icon, Color = color, UserId = userId,
            CreatedAt = now, UpdatedAt = now, LastModified = now
        });
        return created.Id;
    }
}
