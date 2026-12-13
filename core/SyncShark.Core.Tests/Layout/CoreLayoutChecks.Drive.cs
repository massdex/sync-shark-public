using Microsoft.CodeAnalysis;
namespace SyncShark.Core.Tests.Layout;

internal static partial class CoreLayoutChecks
{
    // The separate mount owns writable file images and installer staging, not general host or store writes.
    private static bool DriveWrite(string module,string file,IMethodSymbol method) => (module,file,method.ContainingType.Name,method.Name) switch {
        ("DriveMount","DriveNode.cs" or "AccountVolume.Data.cs","File","Delete") => true,
        ("DriveMount","DriveNode.cs" or "AccountVolume.Data.cs","File","Open") =>
            method.Parameters.Select(p => p.Type.ToDisplayString()).SequenceEqual(
                new[] { "string", "System.IO.FileMode", "System.IO.FileAccess", "System.IO.FileShare" }),
        ("DriveMount","AccountVolume.Data.cs","File","SetLastWriteTimeUtc") => true,
        ("DriveMount","WinFspInstaller.cs","FileStream",".ctor") or ("DriveMount","WinFspInstaller.cs","File","Delete") => true,
        ("DriveMount","WinFspInstaller.cs" or "DriveNode.cs","Directory","Delete") or
        ("Host","Host.Drives.cs","Directory","Delete") => method.Parameters.Length==1, // Never recursive cleanup.
        _ => false
    };

    private static bool DriveEdge(string from,string to,string type,string name,bool member,string file) {
        if (from=="DriveMount" && to=="Shared") return true; // Same typed pipe client boundary as the CLI.
        if (to=="Act" && (from,file) is ("Shared","DriveProgram.cs") or ("Host","HostApi.DrivePeer.cs") or
            ("DriveMount","DriveOperations.cs" or "WinFspInstaller.cs")) {
            if (type=="SelectedFiles") return !member || name=="OpenFile";
            if (type=="DirectoryChain") return !member || name==".ctor";
        }
        if (to=="Act" && type=="DriveImages") return (from,file) switch {
            ("DriveMount","DriveClient.cs") => !member || name is "NewBody" or "KeepFailedSave",
            ("DriveMount","WinFspInstaller.cs") or ("Host","Host.Drives.cs") => !member || name=="NewRun",
            ("Host","HostApi.DrivePeer.cs") => !member || name=="Body",
            ("Host","Host.DriveNotices.cs") => !member || name is "Root" or "ReadFailedSaves",
            _ => false };
        if (from!="Act" || to!="LocalFeed") return false;
        return (file,type) switch {
            ("DriveImages.Validation.cs","DriveIdentity") => !member || name=="Open",
            ("DriveImages.Validation.cs","IdentityPaths") => !member || name=="FinalPath",
            ("SelectedFiles.DirectoryChain.cs","DriveIdentity") => !member || name=="Basic",
            ("SelectedFiles.DirectoryChain.cs","ByHandleFileInformation") => !member || name is "FileAttributes" or "NumberOfLinks",
            _ => false
        };
    }
}
