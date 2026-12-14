namespace SyncShark.Cli.Shared;

/// <summary>Defines the executable and package member names used by the launcher and setup.</summary>
public static partial class InstallerNames
{
    public const string HostAssembly = "Sync Shark";
    /// <summary>Host executable filename.</summary>
    public const string HostExecutable = HostAssembly + ".exe";
    public const string DriveFolder = "DriveMount", DriveExecutable = "SyncShark.DriveMount.exe";
    public const string DriveMember = DriveFolder + "/" + DriveExecutable;
    public const string DriveSource = "source.zip";
    public const string DriveProbe = "probe", DriveInstall = "install", MountVerb = "mount";
    public const string CliExecutable = "syncshark.exe";
    public const string DesktopExecutable = HostAssembly + " Desktop.exe";
}
