using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Writes the details of failed live reads and of notice actions to a log of their own, within the size and free-space limits of the settings.</summary>
internal static class DiagnosticFile
{
    internal static async Task Append(string path,string text,EngineSettings settings,CancellationToken ct)
    {
        var bytes=System.Text.Encoding.UTF8.GetBytes(text+Environment.NewLine);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var file=new FileStream(path,new FileStreamOptions {Mode=FileMode.Append,Access=FileAccess.Write,Share=FileShare.Read,Options=FileOptions.Asynchronous});
        if(file.Length+bytes.Length<=settings.DiagnosticLogMaxBytes && new DriveInfo(path).AvailableFreeSpace-bytes.Length>=settings.DiagnosticDiskReserveBytes)
            await file.WriteAsync(bytes,ct);
    }
}
