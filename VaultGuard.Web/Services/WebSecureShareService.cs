using Microsoft.AspNetCore.Components;
using VaultGuard.Components.Shared.Services;
using VaultGuard.Services.Interfaces;
using VaultGuard.Services.Sharing;

namespace VaultGuard.Web.Services;

/// <summary>The Web app keeps shares itself and serves the viewer at /s/{id} (SecureShareEndpoints).</summary>
public sealed class WebSecureShareService : ISecureShareService
{
    private readonly FileShareStore _store;
    private readonly NavigationManager _nav;
    private readonly IAuthService _auth;

    public WebSecureShareService(FileShareStore store, NavigationManager nav, IAuthService auth)
    {
        _store = store;
        _nav = nav;
        _auth = auth;
    }

    public Task<SecureShareClient.Result> CreateAsync(ShareContent content, ShareOptions options)
        => StoreAsync(() => SecureShareCrypto.Encrypt(content, options.Passphrase), options);

    public Task<SecureShareClient.Result> CreateFileAsync(ShareFile file, byte[] data, ShareOptions options)
        => data.LongLength > SecureShareCrypto.MaxFileBytes
            ? Task.FromResult(new SecureShareClient.Result(false, null, null, $"Files can be up to {SecureShareCrypto.MaxFileBytes / (1024 * 1024)} MB."))
            : StoreAsync(() => SecureShareCrypto.EncryptFile(file, data, options.Passphrase), options);

    private async Task<SecureShareClient.Result> StoreAsync(Func<(ShareEnvelope, string)> encrypt, ShareOptions options)
    {
        var userId = _auth.CurrentUser?.Id;
        if (string.IsNullOrEmpty(userId)) return new SecureShareClient.Result(false, null, null, "Sign in to share.");
        // Encrypted here, before it's stored: the store only ever holds ciphertext, and the key goes in the link only.
        var (env, linkKey) = await Task.Run(encrypt);
        var (id, expires, error) = await Task.Run(() => _store.Create(env, options.ExpiresIn, options.MaxViews, userId));
        return id == null
            ? new SecureShareClient.Result(false, null, null, error)
            : new SecureShareClient.Result(true, $"{_nav.BaseUri.TrimEnd('/')}/s/{id}#{linkKey}", expires, null);
    }
}
