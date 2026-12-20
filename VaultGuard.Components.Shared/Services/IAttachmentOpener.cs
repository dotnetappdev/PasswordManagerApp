namespace VaultGuard.Components.Shared.Services;

/// <summary>
/// Hands a decrypted attachment to the device (the MAUI app writes it to its cache and opens it with the
/// system viewer / share sheet). Hosts without one (the web app) download it through the browser instead.
/// </summary>
public interface IAttachmentOpener
{
    Task OpenAsync(string fileName, string contentType, byte[] content);

    /// <summary>Lets the user keep a file (e.g. an encrypted backup) somewhere of their choosing. Defaults to opening it.</summary>
    Task SaveAsync(string fileName, string contentType, byte[] content) => OpenAsync(fileName, contentType, content);
}
