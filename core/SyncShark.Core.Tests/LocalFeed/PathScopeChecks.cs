namespace SyncShark.Core.Tests.LocalFeed;
internal static class PathScopeChecks
{
    internal static void CanonicallyEquivalentIgnores()
    {
        foreach (var (ruleName, pathName) in new[] { ("caf\u00e9", "cafe\u0301"), ("cafe\u0301", "caf\u00e9") })
        {
            foreach (var (kind, path) in new[] {
                (IgnoreRule.KindName.FolderName, $"{pathName}/child"), (IgnoreRule.KindName.FileName, $"docs/{pathName}"),
                (IgnoreRule.KindName.FileNamePrefix, $"docs/{pathName}-draft"), (IgnoreRule.KindName.FileExtension, $"docs/file.{pathName}") })
                Check.Require(IgnoreRule.IsIgnored(path, false, IgnoreRule.Normalize([new(kind, ruleName)])),
                    $"{kind} must ignore canonically equivalent names");
        }
    }

    public static Task Run()
    {
        CanonicallyEquivalentIgnores();
        Check.Require(IgnoreRule.IsIgnored("ignored/\uD800", false, [new(IgnoreRule.KindName.FolderName, "ignored")]),
            "A malformed leaf must not escape its ignored parent folder");
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var pair=LocalWalkChecks.Pair(dir.FullName) with {Rules=new([new("omit")],IgnoreRule.Parse("FileName:custom.tmp"))}; var scope=new PathScope(pair,DriveType.Fixed);
            foreach (var type in new[] { DriveType.Fixed, DriveType.Removable }) {
                var mapped = pair with { LocalRoot = dir.Root.FullName, LocalDriveType = type };
                var saved = new PathScope(mapped);
                Check.Require(saved.InLocalBin(PathNames.Key(ResourceNames.RootBinFolder)) == (type == DriveType.Removable) &&
                    saved.InLocalBin(PathNames.Key(ResourceNames.WindowsBinFolder)) == (type == DriveType.Fixed), "The pairing must protect only its own bin");
            }
            Check.Require(scope.Excludes("OMIT/child",null,false) && scope.Excludes(null,"omit/child",false) && !scope.Excludes("omitted",null,true),"Exclusion must protect both sides and stop at the path-component boundary");
            Check.Require(scope.Excludes("docs/~$draft.docx",null,false) && scope.Excludes(null,"docs/~$draft.docx",false) && scope.Excludes(null,"custom.tmp",false) && !scope.Excludes("docs/draft.docx",null,false),"Engine default ignores must apply beside pair rules");
        }
        finally { dir.Delete(); }
        return Task.CompletedTask;
    }
}
