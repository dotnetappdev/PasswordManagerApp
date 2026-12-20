using VaultGuard.Imports.Interfaces;

namespace VaultGuard.Imports.Interfaces;

public interface IImportService
{
    void RegisterProvider(IPasswordImportProvider provider);
    IEnumerable<IPasswordImportProvider> GetAvailableProviders();
    Task<IEnumerable<IPasswordImportProvider>> GetAvailableProvidersAsync();
    Task<ImportResult> ImportPasswordsAsync(string providerName, Stream fileStream, string fileName, string? userId = null, IProgress<int>? progress = null, string? sessionId = null);

    /// <summary>Imports a password-protected Vault Guard backup (.vgbackup). A wrong password gives Success = false.</summary>
    Task<ImportResult> ImportEncryptedBackupAsync(Stream fileStream, string password, string? userId = null, IProgress<int>? progress = null, string? sessionId = null);
}
