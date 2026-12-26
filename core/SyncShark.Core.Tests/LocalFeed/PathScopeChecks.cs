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
        foreach (var (left, right) in new[] { ("cafe\u0301", "café"), ("\u212a", "K"),
            ("e\u0301\ud800e\u0301\udc00", "é\ud800é\udc00"), ("e\u0301\ufffee\u0301", "é\ufffeé") })
            Check.Require(PathNames.Composed(left) == right && PathNames.Same(left, right) &&
                !PathNames.CaseOnly(left, right) && PathNames.Key(left) == PathNames.Key(right) &&
                PathNames.Comparer.GetHashCode(left) == PathNames.Comparer.GetHashCode(right), "Equivalent paths disagreed");
        Check.Require(PathNames.RelativeUnderDropboxRoot("/cafe\u0301", "/CAFÉ/e\u0301") == "é" &&
            PathNames.RelativeUnderDropboxRoot("/Café", "/cafe\u0301s/file") == null && PathNames.RelativeUnderDropboxRoot("", "/e\u0301") == "é",
            "Dropbox suffix used a different representation from its boundary");
        Check.Require(PathNames.CaseOnly("cafe\u0301", "CAFÉ") && !PathNames.Same("i\u0307", "İ") && !PathNames.Same("①", "1"), "Case or compatibility mapping changed");
        Check.Require(IgnoreRule.IsIgnored("ignored/\uD800", false, [new(IgnoreRule.KindName.FolderName, "ignored")]),
            "A malformed leaf must not escape its ignored parent folder");
        Check.Require(IgnoreRule.IsIgnored("cache/a\tb", false, [new(IgnoreRule.KindName.FolderName, "cache")]),
            "A control character in a name must not escape its ignored parent folder");
        foreach (var depth in new[] { 2, 4 })
        {
            var path = string.Join('/', Enumerable.Repeat("é", depth));
            var probes = new List<string>();
            var selected = PathNames.Resolve("root", path, full => {
                probes.Add(full);
                return Path.GetFileName(full) == "é" ? null : new(true, 7, 0, 0);
            }, _ => { });
            Check.Require(selected?.Path == path.Normalize(System.Text.NormalizationForm.FormD) && probes.Count == depth * 2 &&
                probes.Distinct().Count() == probes.Count, "Resolver repeated a probe or skipped an alternate");
            probes.Clear();
            Check.Require(PathNames.Resolve("root", path, full => { probes.Add(full); return new(true, 7, 0, 0); }, _ => { }) != null &&
                probes.Count == depth && probes[^1].EndsWith("e\u0301", StringComparison.Ordinal), "Resolver backtracked or repeated the known full miss");
        }
        var touched = 0;
        try
        {
            PathNames.Resolve("root", "é/leaf", _ => { touched++; throw new UnauthorizedAccessException(); }, _ => { });
            throw new InvalidDataException("A denied component became absent");
        }
        catch (UnauthorizedAccessException) { Check.Require(touched == 1, "Retried a denied open"); }
        Check.Require(PathNames.Resolve("root", "é/leaf", _ => LocalFacts.Unread(true), _ => { }) == null,
            "An unread parent certified absence");
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var pair=LocalWalkChecks.Pair(dir.FullName) with {Rules=new([new("omit")],IgnoreRule.Parse("FileName:custom.tmp"))}; var scope=new PathScope(pair,DriveType.Fixed);
            var narrow = new PathScope(pair with { Rules = new([new("cafe\u0301"), new("i\u0307")], [],
                FirstSyncs: [new("i\u0307", FirstRunPolicy.LocalWins, OneSidePolicy.CopyOnly)]) }, DriveType.Fixed);
            Check.Require(narrow.Hides("CAFÉ/child", null, false) && narrow.Hides("i\u0307/child", null, false) && !narrow.Hides("İ/child", null, false) &&
                narrow.Range("I\u0307/CHILD") != null && narrow.Range("İ/CHILD") == null, "An opaque folded key was recomposed");
            foreach (var type in new[] { DriveType.Fixed, DriveType.Removable }) {
                var mapped = pair with { LocalRoot = dir.Root.FullName, LocalDriveType = type };
                var saved = new PathScope(mapped);
                Check.Require(saved.InLocalBin(PathNames.Key(ResourceNames.VolumeBinPrefix + "user" + "/item")), "Private volume bin entered sync");
                foreach (var bin in new[] { Path.Combine(dir.Root.FullName, ResourceNames.VolumeBinPrefix + "user"),
                    ResourceNames.RecoveryRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)) })
                {
                    var inside = new PathScope(mapped with { LocalRoot = Path.Combine(bin, "inside") });
                    Check.Require(inside.InLocalBin("CHILD"), "Pair inside a private bin admitted its contents");
                }
                Check.Require(saved.InLocalBin(PathNames.Key(ResourceNames.RootBinFolder)) == (type == DriveType.Removable) &&
                    saved.InLocalBin(PathNames.Key(ResourceNames.WindowsBinFolder)) == (type == DriveType.Fixed), "The pairing must protect only its own bin");
            }
            Check.Require(scope.Excludes("OMIT/child",null,false) && scope.Excludes(null,"omit/child",false) && !scope.Excludes("omitted",null,true),"Exclusion must protect both sides and stop at the path-component boundary");
            string? InPair(string path) => scope.InPair("/Parent", new(path, null))?.Path;
            Check.Require(InPair("/parent/docs/file") == "docs/file" && InPair("/parent/omit") == "omit" && InPair("/parent/omit/child") == null &&
                InPair("/Parents/file") == null && InPair("/Parent") == null && InPair("/Parent/" + Path.GetFileName(StageNames.For(pair))) == null,
                "The pair's Dropbox entries must be those below its root, without download stages and what a rule hides");
            Check.Require(scope.Excludes("custom.tmp",null,false) && scope.Excludes(null,"custom.tmp",false) && !scope.Excludes("docs/~$draft.docx",null,false) && !scope.Excludes(null,"docs/~$draft.docx",false),
                "Only the rules in the pair's own list may leave a file out, on both sides");
        }
        finally { dir.Delete(); }
        return Task.CompletedTask;
    }
}
