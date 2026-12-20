using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using VaultGuard.Crypto.Extensions;
using VaultGuard.Crypto.Interfaces;
using VaultGuard.DAL;
using VaultGuard.Imports.Services;
using VaultGuard.Models;
using VaultGuard.Services;
using VaultGuard.Services.Backup;
using VaultGuard.Services.Interfaces;
using VaultGuard.Services.Security;
using VaultGuard.Services.Services;

namespace VaultGuard.BackEnd.Tests.Services;

/// <summary>
/// The password-protected .vgbackup file: every kind of item survives a round trip, nothing is readable without
/// the password, a changed file is refused, and a backup made by one account imports into another account's vault
/// (encrypted there with that account's key).
/// </summary>
[TestFixture]
public class EncryptedVaultBackupTests
{
    private const string BackupPassword = "correct horse battery";

    private static List<PasswordItem> SampleItems()
    {
        var login = new PasswordItem
        {
            Title = "Bank", Type = ItemType.Login, Description = "Main account", IsFavorite = true,
            Collection = new Collection { Name = "Finance" }, Category = new Category { Name = "Banking" },
            LoginItem = new LoginItem { WebsiteUrl = "https://bank.example", Website = "https://bank.example", Username = "alice",
                Password = "S3cret-Bank-Pw!", TotpSecret = "JBSWY3DPEHPK3PXP", Notes = "PIN hint: dog", PhoneNumber = "+44 20 7946 0000" },
            Tags = { new Tag { Name = "money" }, new Tag { Name = "important" } },
            CustomFields =
            {
                new CustomField { Name = "Memorable word", Value = "Paddington", Type = CustomFieldType.Password, DisplayOrder = 1 },
                new CustomField { Name = "Branch", Value = "Leeds", Type = CustomFieldType.Text, DisplayOrder = 0 },
            }
        };
        var card = new PasswordItem
        {
            Title = "Visa", Type = ItemType.CreditCard,
            CreditCardItem = new CreditCardItem { CardholderName = "Alice Smith", CardNumber = "4111111111111111", ExpiryDate = "08/29", CVV = "123", PIN = "4321", CardType = CardType.Visa }
        };
        var note = new PasswordItem
        {
            Title = "Recovery codes", Type = ItemType.SecureNote,
            SecureNoteItem = new SecureNoteItem { Content = "abcd-efgh\nijkl-mnop", IsMarkdown = true }
        };
        var wifi = new PasswordItem
        {
            Title = "Home Wi-Fi", Type = ItemType.WiFi,
            WiFiItem = new WiFiItem { NetworkName = "HomeNet", Password = "wifi-pass-99", SecurityType = SecurityType.WPA2 }
        };
        var deleted = new PasswordItem { Title = "Binned", Type = ItemType.Login, IsDeleted = true, LoginItem = new LoginItem { Password = "gone" } };
        return new List<PasswordItem> { login, card, note, wifi, deleted };
    }

    private static readonly DateTime Now = new(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);

    [Test]
    public void RoundTrip_KeepsEveryValue_AndSkipsDeletedItems()
    {
        var file = EncryptedVaultBackup.Create(SampleItems(), BackupPassword, Now);
        var back = EncryptedVaultBackup.Open(file, BackupPassword);

        Assert.That(back.CreatedUtc, Is.EqualTo(Now));
        Assert.That(back.Items.Select(i => i.Item.Title), Is.EquivalentTo(new[] { "Bank", "Visa", "Recovery codes", "Home Wi-Fi" }));

        var bank = back.Items.Single(i => i.Item.Title == "Bank");
        Assert.Multiple(() =>
        {
            Assert.That(bank.Collection, Is.EqualTo("Finance"));
            Assert.That(bank.Category, Is.EqualTo("Banking"));
            Assert.That(bank.Tags, Is.EquivalentTo(new[] { "money", "important" }));
            Assert.That(bank.Item.Description, Is.EqualTo("Main account"));
            Assert.That(bank.Item.IsFavorite, Is.True);
            Assert.That(bank.Item.LoginItem!.Username, Is.EqualTo("alice"));
            Assert.That(bank.Item.LoginItem.Password, Is.EqualTo("S3cret-Bank-Pw!"));
            Assert.That(bank.Item.LoginItem.TotpSecret, Is.EqualTo("JBSWY3DPEHPK3PXP"));
            Assert.That(bank.Item.LoginItem.Notes, Is.EqualTo("PIN hint: dog"));
            Assert.That(bank.Item.LoginItem.PhoneNumber, Is.EqualTo("+44 20 7946 0000"));
            Assert.That(bank.Item.WebsiteUrl, Is.EqualTo("https://bank.example"));
            Assert.That(bank.Item.CustomFields.Select(f => (f.Name, f.Value, f.Type)),
                Is.EqualTo(new[] { ("Branch", "Leeds", CustomFieldType.Text), ("Memorable word", "Paddington", CustomFieldType.Password) }));
            Assert.That(bank.Item.Id, Is.EqualTo(0), "database ids are never carried over");

            var visa = back.Items.Single(i => i.Item.Title == "Visa").Item.CreditCardItem!;
            Assert.That((visa.CardNumber, visa.CVV, visa.PIN, visa.ExpiryDate, visa.CardType), Is.EqualTo(("4111111111111111", "123", "4321", "08/29", CardType.Visa)));
            Assert.That(back.Items.Single(i => i.Item.Title == "Recovery codes").Item.SecureNoteItem!.Content, Is.EqualTo("abcd-efgh\nijkl-mnop"));
            var wifi = back.Items.Single(i => i.Item.Title == "Home Wi-Fi").Item.WiFiItem!;
            Assert.That((wifi.NetworkName, wifi.Password, wifi.SecurityType), Is.EqualTo(("HomeNet", "wifi-pass-99", SecurityType.WPA2)));
        });
    }

    [Test]
    public void File_HasNoReadableSecrets()
    {
        var text = Encoding.UTF8.GetString(EncryptedVaultBackup.Create(SampleItems(), BackupPassword, Now));
        foreach (var secret in new[] { "S3cret-Bank-Pw!", "JBSWY3DPEHPK3PXP", "Paddington", "4111111111111111", "wifi-pass-99", "alice", "Bank" })
            Assert.That(text, Does.Not.Contain(secret));
        Assert.That(EncryptedVaultBackup.LooksLikeBackup(Encoding.UTF8.GetBytes(text)), Is.True);
        Assert.That(EncryptedVaultBackup.LooksLikeBackup(Encoding.UTF8.GetBytes("title,password\nx,y")), Is.False);
    }

    [Test]
    public void WrongPassword_IsRefused()
    {
        var file = EncryptedVaultBackup.Create(SampleItems(), BackupPassword, Now);
        Assert.Throws<EncryptedVaultBackup.WrongPasswordException>(() => EncryptedVaultBackup.Open(file, "correct horse battery!"));
    }

    [Test]
    public void ChangedHeader_IsRefused()
    {
        var file = EncryptedVaultBackup.Create(SampleItems(), BackupPassword, Now);
        // Someone lowers the Argon2 passes (to make guessing cheaper) or edits the item count: the file no longer opens.
        foreach (var (field, value) in new (string, int)[] { ("iterations", 2), ("items", 99) })
        {
            var json = JsonNode.Parse(file)!.AsObject();
            json[field] = value;
            Assert.Throws<EncryptedVaultBackup.WrongPasswordException>(() => EncryptedVaultBackup.Open(Encoding.UTF8.GetBytes(json.ToJsonString()), BackupPassword), field);
        }
        var weak = JsonNode.Parse(file)!.AsObject();
        weak["memoryKib"] = 64;
        Assert.Throws<EncryptedVaultBackup.InvalidBackupException>(() => EncryptedVaultBackup.Open(Encoding.UTF8.GetBytes(weak.ToJsonString()), BackupPassword));
    }

    [Test]
    public void ShortPassword_IsRejected()
    {
        Assert.That(EncryptedVaultBackup.CheckPassword("short"), Is.Not.Null);
        Assert.That(EncryptedVaultBackup.CheckPassword(BackupPassword, "different"), Is.Not.Null);
        Assert.That(EncryptedVaultBackup.CheckPassword(BackupPassword, BackupPassword), Is.Null);
        Assert.Throws<ArgumentException>(() => EncryptedVaultBackup.Create(SampleItems(), "short", Now));
    }

    // ---------- end to end: one account's vault → backup file → another account's vault ----------

    private sealed class Vault : IDisposable
    {
        public readonly string File = Path.Combine(Path.GetTempPath(), $"vgbackup-{Guid.NewGuid():N}.db");
        public readonly DbContextOptions<VaultGuardDbContext> Options;
        public readonly VaultSessionService Sessions;
        public readonly string Sid;
        public readonly string UserId;

        public Vault(string userId, string master)
        {
            UserId = userId;
            Options = new DbContextOptionsBuilder<VaultGuardDbContext>().UseSqlite($"Data Source={File};Pooling=False").Options;
            using (var db = new VaultGuardDbContext(Options))
            {
                db.Database.EnsureCreated();
                db.Users.Add(new ApplicationUser { Id = userId, UserName = userId, Email = $"{userId}@example.com" });
                db.SaveChanges();
            }
            var crypto = new ServiceCollection().AddLogging().AddCryptographyServices().BuildServiceProvider().GetRequiredService<IPasswordCryptoService>();
            Sessions = new VaultSessionService(crypto, NullLogger<VaultSessionService>.Instance);
            Sid = Sessions.InitializeSession(userId, crypto.DeriveMasterKey(master, crypto.GenerateUserSalt()));
        }

        public ImportService Importer(VaultGuardDbContext db) => new(new PasswordItemService(db), new CollectionService(db),
            new CategoryService(db, Mock.Of<IAuthService>()), new TagService(db), new PluginDiscoveryService(), Sessions);

        public async Task<List<PasswordItem>> ReadOpenedAsync()
        {
            using var db = new VaultGuardDbContext(Options);
            var service = new PasswordItemService(db);
            var cipher = VaultCipher.ForSession(Sessions, Sid)!;
            var items = new List<PasswordItem>();
            foreach (var summary in await service.GetAllAsync())
            {
                var item = (await service.GetByIdAsync(summary.Id))!;
                cipher.Open(item);
                items.Add(item);
            }
            return items;
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try { System.IO.File.Delete(File); } catch { /* temp file */ }
        }
    }

    [Test]
    public async Task Backup_FromOneAccount_ImportsIntoAnother()
    {
        using var source = new Vault("alice", "Alice-Master-1!");
        using var target = new Vault("bob", "Bob-Master-2!");

        // Put the sample items into Alice's vault through the real import pipeline (so they're sealed with her key).
        var seed = ImportService.FromBackup(EncryptedVaultBackup.Open(EncryptedVaultBackup.Create(SampleItems(), BackupPassword, Now), BackupPassword));
        using (var db = new VaultGuardDbContext(source.Options))
        {
            var r = await source.Importer(db).ImportEncryptedBackupAsync(new MemoryStream(EncryptedVaultBackup.Create(SampleItems(), BackupPassword, Now)), BackupPassword, source.UserId, null, source.Sid);
            Assert.That(r.Success, Is.True, r.ErrorMessage);
            Assert.That(r.SuccessfulImports, Is.EqualTo(seed.ImportedItems.Count), string.Join("; ", r.Warnings));
        }

        // Alice makes a backup from her opened items.
        var aliceItems = await source.ReadOpenedAsync();
        Dictionary<int, string> collections, categories;
        using (var db = new VaultGuardDbContext(source.Options))
        {
            collections = db.Collections.ToDictionary(c => c.Id, c => c.Name);
            categories = db.Categories.ToDictionary(c => c.Id, c => c.Name);
        }
        var file = EncryptedVaultBackup.Create(aliceItems, "family backup pw", Now, collections, categories);

        // Bob imports it: a wrong password saves nothing, the right one saves everything under his key.
        using (var db = new VaultGuardDbContext(target.Options))
        {
            var wrong = await target.Importer(db).ImportEncryptedBackupAsync(new MemoryStream(file), "nope nope nope", target.UserId, null, target.Sid);
            Assert.That(wrong.Success, Is.False);
            Assert.That(wrong.ErrorMessage, Does.Contain("password"));
            Assert.That(db.PasswordItems.Count(), Is.EqualTo(0));
        }
        using (var db = new VaultGuardDbContext(target.Options))
        {
            var r = await target.Importer(db).ImportEncryptedBackupAsync(new MemoryStream(file), "family backup pw", target.UserId, null, target.Sid);
            Assert.That(r.Success, Is.True, r.ErrorMessage);
            Assert.That(r.SuccessfulImports, Is.EqualTo(4), string.Join("; ", r.Warnings));
        }

        var bobItems = await target.ReadOpenedAsync();
        var bank = bobItems.Single(i => i.Title == "Bank");
        Assert.Multiple(() =>
        {
            Assert.That(bank.UserId, Is.EqualTo("bob"));
            Assert.That(bank.LoginItem!.Password, Is.EqualTo("S3cret-Bank-Pw!"));
            Assert.That(bank.LoginItem.TotpSecret, Is.EqualTo("JBSWY3DPEHPK3PXP"));
            Assert.That(bank.CustomFields.Single(f => f.Name == "Memorable word").Value, Is.EqualTo("Paddington"));
            Assert.That(bobItems.Single(i => i.Title == "Visa").CreditCardItem!.CVV, Is.EqualTo("123"));
            Assert.That(bobItems.Single(i => i.Title == "Home Wi-Fi").WiFiItem!.Password, Is.EqualTo("wifi-pass-99"));
        });
        using (var db = new VaultGuardDbContext(target.Options))
        {
            Assert.That(db.Collections.Select(c => c.Name), Does.Contain("Finance"));
            Assert.That(db.Categories.Select(c => c.Name), Does.Contain("Banking"));
        }

        // Nothing readable in Bob's database file.
        SqliteConnection.ClearAllPools();
        var raw = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(target.File));
        foreach (var secret in new[] { "S3cret-Bank-Pw!", "JBSWY3DPEHPK3PXP", "Paddington", "4111111111111111", "wifi-pass-99" })
            Assert.That(raw, Does.Not.Contain(secret), secret);
    }
}
