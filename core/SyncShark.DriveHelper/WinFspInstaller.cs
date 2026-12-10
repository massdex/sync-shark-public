using System.Diagnostics;
using System.Security.Cryptography;
using SyncShark.Core.Act;
using SyncShark.Cli.Shared;
namespace SyncShark.DriveHelper;

internal static class WinFspInstaller
{
    // Official v2.2 release asset: https://github.com/winfsp/winfsp/releases/tag/v2.2
    private const string Package="winfsp-2.2.26323.msi", Publisher="NAVIMATICS LLC";
    private const string Digest="36ce01f9eedbbe6842b7fb4bedc79d7d4f71983e8aceb6877b46a07b331c7e19";
    private const long Bytes=2220032;
    private const int RebootInitiated=1641, RebootRequired=3010; // Windows Installer return codes.
    internal static async Task Install(CancellationToken ct) {
        var directory=DriveImages.NewRun(); var path=Path.Combine(directory,Package); bool created=false;
        try {
            using var parent=new StagePin(directory);
            using var http=new HttpClient();
            using var response=await http.GetAsync(DownloadUri,HttpCompletionOption.ResponseHeadersRead,ct);
            response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentLength!=Bytes) throw new InvalidDataException(Text.Get(TextKey.WinFspSize));
            using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { created=true; await response.Content.CopyToAsync(output,ct); }
            using var held=StagePin.OpenFile(path);
            if(held.Length!=Bytes || !CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(held,ct),Convert.FromHexString(Digest)) || !PeerIdentity.SignedProduct(path,Publisher))
                throw new InvalidDataException(Text.Get(TextKey.WinFspSignature));
            ct.ThrowIfCancellationRequested();
            var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe")){UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory};
            start.ArgumentList.Add("/i");start.ArgumentList.Add(path);start.ArgumentList.Add("/norestart");
            using var process=Process.Start(start) ?? throw new IOException(Text.Get(TextKey.WinFspStart));
            await process.WaitForExitAsync(); // Retain the verified file and every parent until MSI exits.
            if(process.ExitCode is RebootInitiated or RebootRequired) throw new IOException(Text.Get(TextKey.WinFspRestart));
            if(process.ExitCode!=0) throw new IOException(Text.Get(TextKey.WinFspExit,(TextArg.Value,process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        } finally { if(created) File.Delete(path); Directory.Delete(directory); }
    }
    private const string DownloadUri="https://github.com/winfsp/winfsp/releases/download/v2.2/"+Package;
}
