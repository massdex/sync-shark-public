using SyncShark.Dropbox;
namespace SyncShark.Core.Tests.Dropbox;
internal static class DropboxPathsChecks
{
    public static Task Run()
    {
        Check.Require(DropboxPaths.Remote("/A/", "B/File") == "/A/B/File" && DropboxPaths.Relative("/A/", "/a/B/File") == "B/File", "root mapping");
        foreach (var outside in new[]{"/AB/File", "/A/../File"})
        { try { DropboxPaths.Relative("/A", outside); throw new Exception("accepted escape"); } catch (InvalidDataException) { } }
        return Task.CompletedTask;
    }
}
