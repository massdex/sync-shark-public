namespace SyncShark.Cli.Shared;

public static partial class InstallerNames
{
    public const string HostAssembly = "Sync Shark";
    /// <summary>Host executable filename.</summary>
    public const string HostExecutable = HostAssembly + ".exe";
    public const string DriveFolder = "DriveHelper", DriveExecutable = "SyncShark.DriveHelper.exe";
    public const string DriveMember = DriveFolder + "/" + DriveExecutable;
    public const string DriveSource = "source.zip";
    public const string DriveProbe = "--probe", DriveInstall = "install", DriveMount = "mount";
    public const string CliExecutable = "syncshark.exe";
    public const string DesktopExecutable = HostAssembly + " Desktop.exe";
}
