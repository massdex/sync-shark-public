namespace SyncShark.Cli.Shared;

public static partial class InstallerNames {
    /// <summary>Launch argument asking the host to report readiness to its starter.</summary>
    public const string HostReadyArgument = ResourceNames.HostReadyArgument;
    public const string SetupLockFile = ResourceNames.SetupLockFile;
    public static readonly string ProductFolder = ResourceNames.ProductFolder;
    /// <summary>Exact version-relative files shared by packaging, setup and uninstall.</summary>
    public static IReadOnlyList<string> InstalledFiles { get; } = Array.AsReadOnly(new string[]
    {
        HostExecutable,
        CliExecutable,
        "tools/SyncShark.Uninstall.ps1",
        "tools/SyncShark.Registration.psm1",
        "tools/SetupFileSystem.cs",
        "tools/SetupMessages.cs",
        "tools/setup-strings.xml",
        DesktopExecutable,
        DriveMember, DriveFolder+"/LICENSE", DriveFolder+"/NOTICE", DriveFolder+"/"+DriveSource,
        "SyncShark.msix",
    });
}
