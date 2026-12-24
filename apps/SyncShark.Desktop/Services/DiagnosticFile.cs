using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>The app's own file for the details of failed live reads and of notice actions, within the size and free-space limits of the settings.</summary>
internal static class DiagnosticFile
{
    private static string? local;

    /// <summary>Adds one text to the file in the app's local data folder.</summary>
    internal static Task Write(string text,EngineSettings settings,CancellationToken ct)
    {
        local ??= Path.Combine(System.Windows.Forms.Application.LocalUserAppDataPath,
            ResourceNames.LogFileName(Path.GetFileNameWithoutExtension(System.Windows.Forms.Application.ExecutablePath)));
        return Append(local,text,settings,ct);
    }

    internal static async Task Append(string path,string text,EngineSettings settings,CancellationToken ct)
    {
        var bytes=System.Text.Encoding.UTF8.GetBytes(text+Environment.NewLine);
        await using var file=new FileStream(path,new FileStreamOptions {Mode=FileMode.Append,Access=FileAccess.Write,Share=FileShare.Read,Options=FileOptions.Asynchronous});
        if(file.Length+bytes.Length<=settings.DiagnosticLogMaxBytes && new DriveInfo(path).AvailableFreeSpace-bytes.Length>=settings.DiagnosticDiskReserveBytes)
            await file.WriteAsync(bytes,ct);
    }
}
