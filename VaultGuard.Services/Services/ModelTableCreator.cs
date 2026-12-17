using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace VaultGuard.Services.Services;

/// <summary>
/// Adds a table that's new in the model to an existing database, on any provider (SQLite, SQL Server, MySQL,
/// PostgreSQL). EnsureCreated does nothing once a database exists, and only SQL Server has migrations, so a
/// table added after a vault was created would otherwise never appear. The CREATE TABLE / CREATE INDEX
/// statements are taken from EF's own create script for the current provider, so the types and constraints are
/// exactly what a fresh database gets.
/// </summary>
public static class ModelTableCreator
{
    /// <summary>Creates <paramref name="table"/> (and its indexes) when it's missing. Returns true if it was created.</summary>
    public static async Task<bool> EnsureTableAsync(DbContext db, string table, CancellationToken ct = default)
    {
        if (await TableExistsAsync(db, table, ct)) return false;
        var statements = CreateStatementsFor(db.Database.GenerateCreateScript(), Delimited(db, table));
        if (statements.Count == 0) throw new InvalidOperationException($"The model has no table named {table}.");
        foreach (var sql in statements)
            await db.Database.ExecuteSqlRawAsync(sql, ct);
        return true;
    }

    public static async Task<bool> TableExistsAsync(DbContext db, string table, CancellationToken ct = default)
    {
        var conn = db.Database.GetDbConnection();
        var opened = conn.State != System.Data.ConnectionState.Open;
        if (opened) await conn.OpenAsync(ct);
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            cmd.CommandText = $"SELECT COUNT(*) FROM {Delimited(db, table)} WHERE 1 = 0";
            await cmd.ExecuteScalarAsync(ct);
            return true;
        }
        catch (System.Data.Common.DbException) { return false; }
        finally { if (opened) await conn.CloseAsync(); }
    }

    private static string Delimited(DbContext db, string table) =>
        db.GetService<ISqlGenerationHelper>().DelimitIdentifier(table);

    /// <summary>The CREATE TABLE and CREATE [UNIQUE] INDEX statements for one table in a provider's create script.</summary>
    public static List<string> CreateStatementsFor(string script, string delimitedTable)
    {
        // SQL Server separates batches with GO lines; the other providers end statements with ';'.
        var parts = Regex.Split(script, @"^\s*GO\s*$|;\s*$", RegexOptions.Multiline);
        var table = Regex.Escape(delimitedTable);
        var create = new Regex($@"^CREATE\s+TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?(?:\S+\.)?{table}\s*\(", RegexOptions.IgnoreCase);
        var index = new Regex($@"^CREATE\s+(?:UNIQUE\s+)?INDEX\s+\S+\s+ON\s+(?:\S+\.)?{table}\s*\(", RegexOptions.IgnoreCase);
        return parts.Select(p => p.Trim())
            .Where(p => create.IsMatch(p) || index.IsMatch(p))
            .ToList();
    }
}
