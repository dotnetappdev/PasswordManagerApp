using VaultGuard.Components.Shared.Services;

namespace VaultGuard.App.Services;

/// <summary>
/// Opens a decrypted attachment with the device's own viewer: the file is written to a folder in the app's
/// private cache (cleared on the next open and when the app starts) and handed to the system "open with" sheet.
/// </summary>
public sealed class MauiAttachmentOpener : IAttachmentOpener
{
    private static string Folder => Path.Combine(FileSystem.CacheDirectory, "open-attachments");

    public async Task OpenAsync(string fileName, string contentType, byte[] content)
    {
        CleanUp();
        var dir = Path.Combine(Folder, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, string.IsNullOrWhiteSpace(fileName) ? "file" : fileName);
        await File.WriteAllBytesAsync(path, content);
        await MainThread.InvokeOnMainThreadAsync(() =>
            Launcher.Default.OpenAsync(new OpenFileRequest(fileName, new ReadOnlyFile(path, contentType))));
    }

    /// <summary>Hands the file to the system share sheet ("Save to Files", Drive, OneDrive, email...).</summary>
    public async Task SaveAsync(string fileName, string contentType, byte[] content)
    {
        CleanUp();
        var dir = Path.Combine(Folder, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, string.IsNullOrWhiteSpace(fileName) ? "file" : fileName);
        await File.WriteAllBytesAsync(path, content);
        await MainThread.InvokeOnMainThreadAsync(() =>
            Share.Default.RequestAsync(new ShareFileRequest { Title = fileName, File = new ShareFile(path, contentType) }));
    }

    /// <summary>Removes files left from earlier opens.</summary>
    public static void CleanUp()
    {
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true); }
        catch (IOException) { /* a viewer still has one open; next time */ }
        catch (Exception) { /* cache not reachable yet; next time */ }
    }
}
