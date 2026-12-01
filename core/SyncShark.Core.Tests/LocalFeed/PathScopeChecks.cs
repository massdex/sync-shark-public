namespace SyncShark.Core.Tests.LocalFeed;
internal static class PathScopeChecks
{
    public static Task Run()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var pair=LocalWalkChecks.Pair(dir.FullName) with {Rules=new([new(Side.Local,"omit")],IgnoreRule.Parse("FileName:custom.tmp"))}; var scope=new PathScope(pair,DriveType.Fixed);
            Check.Require(scope.Excludes("OMIT/child",null,false) && scope.Excludes(null,"omit/child",false) && !scope.Excludes("omitted",null,true),"Exclusion must protect both sides and stop at the path-component boundary");
            Check.Require(scope.Excludes("docs/~$draft.docx",null,false) && scope.Excludes(null,"docs/~$draft.docx",false) && scope.Excludes(null,"custom.tmp",false) && !scope.Excludes("docs/draft.docx",null,false),"Engine default ignores must apply beside pair rules");
        }
        finally { dir.Delete(); }
        return Task.CompletedTask;
    }
}
