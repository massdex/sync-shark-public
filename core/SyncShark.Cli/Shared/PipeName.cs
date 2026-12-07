using System.Security.Principal;
namespace SyncShark.Cli.Shared;

public static class PipeName { public static string Name { get { using var id = WindowsIdentity.GetCurrent(); return $"HostServer.{InstallerNames.HostExecutable}.{id.User!.Value}"; } }
}
