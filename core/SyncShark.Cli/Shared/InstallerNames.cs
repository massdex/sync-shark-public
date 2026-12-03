namespace SyncShark.Cli.Shared;

public static class InstallerNames {
    public const string HostAssembly = "Sync Shark";
    /// <summary>Host executable filename.</summary>
    public const string HostExecutable = HostAssembly + ".exe";
    /// <summary>Launch argument asking the host to report readiness to its starter.</summary>
    public const string HostReadyArgument = ResourceNames.HostReadyArgument;
    public const string CliExecutable = "syncshark.exe";
    public const string DesktopExecutable = HostAssembly + " Desktop.exe";
    public static readonly string ProductFolder = ResourceNames.ProductFolder;
    /// <summary>Exact version-relative files shared by packaging, setup and uninstall.</summary>
    public static IReadOnlyList<string> InstalledFiles { get; } = Array.AsReadOnly(new string[]
    {
        HostExecutable,
        HostAssembly + ".dll",
        HostAssembly + ".deps.json",
        HostAssembly + ".runtimeconfig.json",
        CliExecutable,
        "syncshark.dll",
        "syncshark.deps.json",
        "syncshark.runtimeconfig.json",
        "SyncShark.Core.dll",
        "SyncShark.Dropbox.dll",
        "Microsoft.Data.Sqlite.dll",
        "SQLitePCLRaw.batteries_v2.dll",
        "SQLitePCLRaw.core.dll",
        "SQLitePCLRaw.provider.e_sqlite3.dll",
        "e_sqlite3.dll",
        "tools/SyncShark.Uninstall.ps1",
        "tools/SyncShark.Registration.psm1",
        "tools/SetupFileSystem.cs",
        "tools/SetupMessages.cs",
        "tools/setup-strings.xml",
        DesktopExecutable,
    });
}
