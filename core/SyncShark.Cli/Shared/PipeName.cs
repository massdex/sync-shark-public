using System.Security.Principal;
namespace SyncShark.Cli.Shared;

/// <summary>Identifies the host pipe for the current Windows user.</summary>
public static class PipeName {
    /// <summary>Pipe name scoped to the current user SID.</summary>
    public static string Name { get { using var id = WindowsIdentity.GetCurrent(); return $"HostServer.{InstallerNames.HostExecutable}.{id.User!.Value}"; } }
}
