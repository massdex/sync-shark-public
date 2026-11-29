namespace SyncShark.Cli.Shared;

public static class InstallerNames {
    public const string HostAssembly = "Sync Shark";
    /// <summary>Host executable filename.</summary>
    public const string HostExecutable = HostAssembly + ".exe";
    /// <summary>Launch argument asking the host to report readiness to its starter.</summary>
    public const string HostReadyArgument = "--notify-ready";
    public const string CliExecutable = "syncshark.exe";
    public static readonly string ProductFolder = ResourceNames.ProductFolder;
    public static IReadOnlyList<string> InstalledFiles => throw new NotImplementedException();
}
