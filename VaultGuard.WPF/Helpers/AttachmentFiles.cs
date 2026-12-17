using System.Diagnostics;
using System.IO;
using VaultGuard.Services.Interfaces;

namespace VaultGuard.WPF.Helpers;

/// <summary>
/// Opening an attachment needs a real file for the program that shows it. Those decrypted copies go in one
/// temporary folder that is emptied when the vault locks, when the app exits and when it next starts.
/// </summary>
public static class AttachmentFiles
{
    private static string OpenFolder => Path.Combine(Path.GetTempPath(), "VaultGuard-open-attachments");

    /// <summary>Decrypts the file to the temporary folder and opens it with its usual program.</summary>
    public static async Task OpenAsync(IAttachmentService service, AttachmentInfo info)
    {
        var (opened, content) = await service.OpenAsync(info.Id);
        var dir = Directory.CreateDirectory(Path.Combine(OpenFolder, Guid.NewGuid().ToString("N"))).FullName;
        var path = Path.Combine(dir, opened.FileName);
        await File.WriteAllBytesAsync(path, content);
        Array.Clear(content);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    /// <summary>Decrypts the file to a place the user chose.</summary>
    public static async Task SaveAsAsync(IAttachmentService service, AttachmentInfo info, string path)
    {
        var (_, content) = await service.OpenAsync(info.Id);
        await File.WriteAllBytesAsync(path, content);
        Array.Clear(content);
    }

    /// <summary>Deletes the decrypted copies. Files a program still has open are left until next time.</summary>
    public static void CleanUp()
    {
        try
        {
            if (!Directory.Exists(OpenFolder)) return;
            foreach (var dir in Directory.GetDirectories(OpenFolder))
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        catch (Exception ex) { VaultGuard.Services.Logging.AppLogger.Warning("Couldn't clean up opened attachments", ex); }
    }
}
