using System.Diagnostics;
using System.Text.Json;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using SyncShark.Core.Act;
using SyncShark.Cli.Shared;
namespace SyncShark.DriveMount;

internal static class WinFspInstaller
{
    private const int RebootInitiated=1641, RebootRequired=3010; // Windows Installer return codes.
    // Windows Installer opens the MSI as LocalSystem, not as the user who downloaded it.
    internal static void GrantInstallerRead(DirectoryInfo run) {
        var acl=run.GetAccessControl();
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),FileSystemRights.Read,
            InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        run.SetAccessControl(acl);
    }
    internal static ProcessStartInfo InstallerCommand(string path) {
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe")){UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory};
        start.ArgumentList.Add("/i");start.ArgumentList.Add(path);start.ArgumentList.Add("/qn");start.ArgumentList.Add("/norestart");
        return start;
    }
    internal static async Task Install(CancellationToken ct) {
        using var resource=typeof(WinFspInstaller).Assembly.GetManifestResourceStream(typeof(WinFspInstaller),"winfsp-release.json") ?? throw new InvalidDataException(nameof(WinFspInstaller));
        using var release=JsonDocument.Parse(resource);
        var pin=release.RootElement;
        var bytes=pin.GetProperty("bytes").GetInt64();
        var digest=Convert.FromHexString(pin.GetProperty("sha256").GetString()!);
        var publisher=pin.GetProperty("publisher").GetString() ?? throw new InvalidDataException(nameof(WinFspInstaller));
        var uri=new Uri(pin.GetProperty("download").GetString()!,UriKind.Absolute);
        var directory=DriveImages.NewRun(); var path=Path.Combine(directory,Path.GetFileName(uri.LocalPath)); bool created=false;
        try {
            using var parent=new SelectedFiles.DirectoryChain(directory);
            GrantInstallerRead(new DirectoryInfo(directory));
            using var http=new HttpClient();
            using var response=await http.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,ct);
            response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentLength!=bytes) throw new InvalidDataException(Text.Get(TextKey.WinFspSize));
            using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { created=true; await response.Content.CopyToAsync(output,ct); }
            using var held=SelectedFiles.OpenFile(path);
            if(held.Length!=bytes || !CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(held,ct),digest) || !PeerIdentity.SignedPackage(path,publisher))
                throw new InvalidDataException(Text.Get(TextKey.WinFspSignature));
            ct.ThrowIfCancellationRequested();
            using var process=Process.Start(InstallerCommand(path)) ?? throw new IOException(Text.Get(TextKey.WinFspStart));
            await process.WaitForExitAsync(); // Retain the verified file and every parent until MSI exits.
            if(process.ExitCode is RebootInitiated or RebootRequired) throw new IOException(Text.Get(TextKey.WinFspRestart));
            if(process.ExitCode!=0) throw new IOException(Text.Get(TextKey.WinFspExit,(TextArg.Value,process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        } finally { if(created) File.Delete(path); Directory.Delete(directory); }
    }
}
