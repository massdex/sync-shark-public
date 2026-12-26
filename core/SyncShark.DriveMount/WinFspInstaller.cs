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
    private static void GrantInstallerRead(DirectoryInfo run) {
        var acl=run.GetAccessControl();
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),FileSystemRights.Read,
            InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        run.SetAccessControl(acl);
    }
    private static ProcessStartInfo InstallerCommand(string path) {
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe")){UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory};
        start.ArgumentList.Add("/i");
        start.ArgumentList.Add(path);
        start.ArgumentList.Add("/qn");
        start.ArgumentList.Add("/norestart");
        return start;
    }
    internal static async Task<bool> Install(CancellationToken ct) {
        using var http=new HttpClient();
        return await Install(DriveImages.NewRun,http,RunInstaller,ct);
    }
    private static async Task<int?> RunInstaller(ProcessStartInfo command) {
        using var process=Process.Start(command);
        if(process==null) return null;
        await process.WaitForExitAsync(); // Retain the verified file and every parent until MSI exits.
        return process.ExitCode;
    }
    // One function: the folder and the file stay held from the download until the installer ends, and one cleanup removes what this run made.
    internal static async Task<bool> Install(Func<string> createRun,HttpClient http,
        Func<ProcessStartInfo,Task<int?>> runInstaller,CancellationToken ct) {
        string? directory=null, path=null;
        bool created=false, installed=false;
        try {
            using var resource=typeof(WinFspInstaller).Assembly.GetManifestResourceStream(typeof(WinFspInstaller),"winfsp-release.json") ?? throw new InvalidDataException();
            using var release=JsonDocument.Parse(resource);
            var pin=release.RootElement;
            var bytes=pin.GetProperty("bytes").GetInt64();
            var digest=Convert.FromHexString(pin.GetProperty("sha256").GetString()!);
            var publisher=pin.GetProperty("publisher").GetString() ?? throw new InvalidDataException();
            var uri=new Uri(pin.GetProperty("download").GetString()!,UriKind.Absolute);
            directory=createRun();
            path=Path.Combine(directory,Path.GetFileName(uri.LocalPath));
            using var parent=new DirectoryChain(directory);
            GrantInstallerRead(new DirectoryInfo(directory));
            using var response=await http.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,ct);
            response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentLength!=bytes) return Refuse(Text.Get(TextKey.WinFspSize));
            using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                created=true;
                await response.Content.CopyToAsync(output,ct);
            }
            using var held=SelectedFiles.OpenFile(path);
            if(held.Length!=bytes || !CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(held,ct),digest) || !PeerIdentity.SignedPackage(path,publisher))
                return Refuse(Text.Get(TextKey.WinFspSignature));
            ct.ThrowIfCancellationRequested();
            var exit=await runInstaller(InstallerCommand(path));
            if(exit==null) return Refuse(Text.Get(TextKey.WinFspStart));
            if(exit is RebootInitiated or RebootRequired) return Refuse(Text.Get(TextKey.WinFspRestart));
            if(exit!=0) return Refuse(Text.Get(TextKey.WinFspExit,(TextArg.Value,exit.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))));
            installed=true;
        } catch(Exception e) when(e is not OutOfMemoryException) { Report(e,TextKey.DriveRuntimeRequired); }
        finally {
            try {
                if(created) File.Delete(path!);
                if(directory!=null) Directory.Delete(directory);
            }
            catch(Exception e) when(e is not OutOfMemoryException) {
                Report(e,TextKey.WinFspCleanup);
                installed=false;
            }
        }
        return installed;
    }
    private static bool Refuse(string reason) {
        Console.Error.WriteLine(reason);
        return false;
    }
    private static void Report(Exception e,TextKey label) {
        var name=Text.Get(label).TrimEnd('.');
        var reason=e switch {
            System.ComponentModel.Win32Exception native=>Text.Get(TextKey.FailureNativeCode,(TextArg.Name,name),(TextArg.Count,native.NativeErrorCode.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            HttpRequestException http=>Text.Get(TextKey.FailureHttp,(TextArg.Name,name),(TextArg.Reason,http.HttpRequestError.ToString()),
                (TextArg.Status,((int?)http.StatusCode)?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty)).TrimEnd(),
            _=>Text.Get(TextKey.FailureCode,(TextArg.Name,name),(TextArg.Count,$"0x{e.HResult:X8}"))
        };
        Console.Error.WriteLine(reason);
    }
}
