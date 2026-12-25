using SyncShark.Dropbox;
namespace SyncShark.Core.Tests.Dropbox;
internal static class DropboxPathsChecks
{
    public static Task Run()
    {
        Check.Require(DropboxPaths.Remote("/A/", "B/File") == "/A/B/File" && DropboxPaths.Relative("/A/", "/a/B/File") == "B/File", "root mapping");
        foreach (var outside in new[]{"/AB/File", "/A/../File"})
        { try { DropboxPaths.Relative("/A", outside); throw new Exception("accepted escape"); } catch (InvalidDataException) { } }
        foreach (var path in new[]{"", "/lead", "a//b", "a/./b", "a/../b", "a\\b", "a\0b"}) {
            try { DropboxPaths.ContainedRelative(path); throw new Exception("accepted invalid provider path"); } catch (InvalidDataException) { }
            try { PathNames.NormalizeInventoryPath(path); throw new Exception("accepted invalid inventory path"); } catch (ArgumentException) { }
        }
        // A character this device may refuse is still a name inside the pair.
        foreach (var path in new[]{"a\tb", "a\nb", "a\u0001b", "a\u007fb", "a\u0085b"})
            Check.Require(DropboxPaths.ContainedRelative(path) == path && DropboxPaths.Relative("/A", "/A/" + path) == path, "A listed name with a control character was refused or changed");
        return Task.CompletedTask;
    }
}
