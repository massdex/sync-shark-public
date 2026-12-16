using System.Text.Json.Nodes;
using SyncShark.Core.Contracts;

namespace SyncShark.Core.Tests.Exporter;

/// <summary>Input→output vectors for the frozen path identity, the ignore rules and the pair scope.</summary>
internal static class PathVectors
{
    private static readonly string[] Paths =
    [
        "", "item", "Dir/File", "old/sub/c", "a", "A", "café", "cafe\u0301", "CAFÉ", "Straße", "STRASSE",
        "Ä", "ä", "Æ", "æ", "😀", "~$draft", "report.tmp", "CON.txt", "bad:name", "trail.", "trail ", ".",
        "..", "a/b", "a//b", "a\\b", "a/../b", "/abs", "\\abs", "NUL", "com1.txt", "LPT9", "Child/item",
    ];

    private static readonly (string Left, string Right)[] SamePairs =
    [
        ("café", "cafe\u0301"), ("\u212a", "K"), ("i\u0307", "İ"), ("cafe\u0301", "CAFÉ"), ("Dir/File", "dir/file"), ("A", "A"), ("a", "b"), ("Straße", "STRASSE"),
        ("Ä", "ä"), ("Æ", "æ"), ("item", "item "),
    ];

    public static JsonArray Names()
    {
        var vectors = new JsonArray();
        foreach (var path in Paths)
        {
            Add(vectors, "Key", new JsonObject { ["path"] = Json.Text(path) }, () => Json.Text(PathNames.Key(path)));
            Add(vectors, "Name", new JsonObject { ["path"] = Json.Text(path) }, () => Json.Text(PathNames.Name(path)));
            Add(vectors, "Folder", new JsonObject { ["path"] = Json.Text(path) }, () => Json.Text(PathNames.Folder(path)));
            Add(vectors, "Parent", new JsonObject { ["path"] = Json.Text(path) }, () => Json.Text(PathNames.Parent(path)));
            Add(vectors, "Depth", new JsonObject { ["path"] = Json.Text(path) }, () => Json.Ticks(PathNames.Depth(path)));
            Add(vectors, "Ancestors", new JsonObject { ["path"] = Json.Text(path) }, () => Json.Strings(PathNames.Ancestors(path)));
            Add(vectors, "IsSingleSegment", new JsonObject { ["name"] = Json.Text(path) }, () => JsonValue.Create(PathNames.IsSingleSegment(path)));
            Add(vectors, "TrimDropboxRoot", new JsonObject { ["root"] = Json.Text(path) }, () => Json.Text(PathNames.TrimDropboxRoot(path)));
            Add(vectors, "IsWindowsTransferPath", new JsonObject { ["path"] = Json.Text(path) }, () => JsonValue.Create(PathNames.IsWindowsTransferPath(path)));
            Add(vectors, "WindowsTarget", new JsonObject { ["path"] = Json.Text(path) }, () => Target(PathNames.WindowsTarget(path)));
            Add(vectors, "RefusedCharacter", new JsonObject { ["text"] = Json.Text(path) }, () => Json.Text(PathNames.RefusedCharacter(path)?.ToString()));
            Add(vectors, "NormalizeInventoryPath", new JsonObject { ["value"] = Json.Text(path) }, () => Json.Text(PathNames.NormalizeInventoryPath(path)));
            Add(vectors, "NormalizeRelative", new JsonObject { ["value"] = Json.Text(path) }, () => Json.Text(PathNames.NormalizeRelative(path)));
            Add(vectors, "CaseHopOf", new JsonObject { ["name"] = Json.Text(path), ["suffix"] = Json.Text(".hop") }, () => Json.Text(PathNames.CaseHopOf(path, ".hop")));
        }
        foreach (var (left, right) in SamePairs)
        {
            Add(vectors, "Same", new JsonObject { ["left"] = Json.Text(left), ["right"] = Json.Text(right) }, () => JsonValue.Create(PathNames.Same(left, right)));
            Add(vectors, "CaseOnly", new JsonObject { ["left"] = Json.Text(left), ["right"] = Json.Text(right) }, () => JsonValue.Create(PathNames.CaseOnly(left, right)));
            Add(vectors, "SameName", new JsonObject { ["left"] = Json.Text(left), ["right"] = Json.Text(right) }, () => JsonValue.Create(PathNames.SameName(left, right)));
        }
        foreach (var (parent, name) in new[] { ("", "item"), ("old", "item"), ("old/sub", "c"), ("a", "") })
            Add(vectors, "Child", new JsonObject { ["parent"] = Json.Text(parent), ["name"] = Json.Text(name) }, () => Json.Text(PathNames.Child(parent, name)));
        foreach (var (key, prefix) in new[] { ("Dir/File", "Dir"), ("Dir/File", "dir"), ("Child", ""), ("", ""), ("a/b/c", "a"), ("ab", "a") })
        {
            Add(vectors, "IsUnderKey", new JsonObject { ["key"] = Json.Text(key), ["prefix"] = Json.Text(prefix) }, () => JsonValue.Create(PathNames.IsUnderKey(key, prefix)));
            Add(vectors, "IsSelfOrUnderKey", new JsonObject { ["key"] = Json.Text(key), ["prefix"] = Json.Text(prefix) }, () => JsonValue.Create(PathNames.IsSelfOrUnderKey(key, prefix)));
        }
        foreach (var key in new[] { "a", "Dir/File", "" })
            Add(vectors, "DescendantBounds", new JsonObject { ["key"] = Json.Text(key) }, () =>
            {
                var (low, high) = PathNames.DescendantBounds(key);
                return new JsonObject { ["low"] = Json.Text(low), ["high"] = Json.Text(high) };
            });
        foreach (var (root, relative) in new[] { ("/Pair", ""), ("/Pair", "a/b"), ("/Pair/", "a"), ("", "a") })
        {
            Add(vectors, "RootedDropboxPath", new JsonObject { ["root"] = Json.Text(root), ["relative"] = Json.Text(relative) }, () => Json.Text(PathNames.RootedDropboxPath(root, relative)));
            Add(vectors, "RelativeUnderDropboxRoot", new JsonObject { ["root"] = Json.Text(root), ["path"] = Json.Text(PathNames.RootedDropboxPath(root, relative)) }, () => Json.Text(PathNames.RelativeUnderDropboxRoot(root, PathNames.RootedDropboxPath(root, relative))));
        }
        foreach (var (name, replacement, part, partReplacement) in new[]
        {
            ("CON.txt", "_", null, null), ("bad:name", "_", ":", "%"), ("trail.", "_", null, null), ("trail ", "_", null, null),
            ("normal.txt", "_", null, null), ("com1.txt", "_", null, null),
        })
            Add(vectors, "WindowsName", new JsonObject { ["name"] = Json.Text(name), ["replacement"] = Json.Text(replacement), ["part"] = Json.Text(part), ["part_replacement"] = Json.Text(partReplacement) }, () => Json.Text(PathNames.WindowsName(name, replacement, part, partReplacement)));
        foreach (var name in new[] { "normal.txt", "CON.txt", "bad:name", "trail.", "trail ", ".", "", "a/b" })
            Add(vectors, "IsWindowsName", new JsonObject { ["name"] = Json.Text(name) }, () => JsonValue.Create(PathNames.IsWindowsName(name)));
        foreach (var (root, candidate) in new[] { ("C:\\Pair", "C:\\Pair\\sub\\x"), ("C:\\Pair", "C:\\Other"), ("C:\\", "C:\\Pair\\x"), ("C:\\Pair", "c:\\pair\\x") })
        {
            Add(vectors, "NormalizeLocalPath", new JsonObject { ["path"] = Json.Text(candidate) }, () => Json.Text(PathNames.NormalizeLocalPath(candidate)));
            Add(vectors, "RelativeUnderLocalRoot", new JsonObject { ["root"] = Json.Text(root), ["candidate"] = Json.Text(candidate) }, () => Json.Text(PathNames.RelativeUnderLocalRoot(root, candidate)));
        }
        return vectors;
    }

    public static JsonArray Ignores()
    {
        var vectors = new JsonArray();
        foreach (var spec in new[] { "FileName:item", "file-extension:.tmp", "FolderName:cache", "FileNamePrefix:~$", "FileName:.ds_store;FolderName:cache", "Bogus:x", "FileName", ":" })
        {
            Add(vectors, "Parse", new JsonObject { ["spec"] = Json.Text(spec) }, () => RuleList(IgnoreRule.Parse(spec)));
            Add(vectors, "Normalize", new JsonObject { ["spec"] = Json.Text(spec) }, () => RuleList(IgnoreRule.Normalize(IgnoreRule.Parse(spec))));
        }
        Add(vectors, "ParseForEdit", new JsonObject { ["spec"] = Json.Text("none") }, () => RuleList(IgnoreRule.ParseForEdit("none")));
        foreach (var spec in new[] { "FileExtension:*.TMP", "FileName:ΟΣ", "FileName:Οσ", "FileName:J\u030C" })
            Add(vectors, "Normalize", new JsonObject { ["spec"] = Json.Text(spec) }, () => RuleList(IgnoreRule.Normalize(IgnoreRule.Parse(spec))));
        foreach (var spec in new[] { "FileName:item", "FileNamePrefix:~$", "FileExtension:.tmp", "FileName:note", "FolderName:cache" })
            Add(vectors, "Format", new JsonObject { ["spec"] = Json.Text(spec) }, () => Json.Text(IgnoreRule.Format(IgnoreRule.Normalize(IgnoreRule.Parse(spec))[0])));
        foreach (var (path, isDirectory, kind, value) in new[]
        {
            ("item", false, IgnoreRule.KindName.FileName, "item"), ("docs/item", false, IgnoreRule.KindName.FileName, "item"),
            ("a/item/b", false, IgnoreRule.KindName.FileName, "item"), ("cache/item", false, IgnoreRule.KindName.FolderName, "cache"),
            ("cache", true, IgnoreRule.KindName.FolderName, "cache"), ("~$draft.docx", false, IgnoreRule.KindName.FileNamePrefix, "~$"),
            ("report.tmp", false, IgnoreRule.KindName.FileExtension, ".tmp"), ("ignored/\uD800", false, IgnoreRule.KindName.FolderName, "ignored"),
            ("cafe\u0301", false, IgnoreRule.KindName.FileName, "café"), ("", false, IgnoreRule.KindName.FileName, "item"),
        })
            Add(vectors, "IsIgnored", new JsonObject { ["path"] = Json.Text(path), ["is_directory"] = JsonValue.Create(isDirectory), ["kind"] = Json.Text(kind.ToString()), ["value"] = Json.Text(value) },
                () => JsonValue.Create(IgnoreRule.IsIgnored(path, isDirectory, IgnoreRule.Normalize([new(kind, value)]))));
        return vectors;
    }

    public static JsonArray Scopes()
    {
        var vectors = new JsonArray();
        var keys = new[] { "omit", "OMIT/child", "omitted", "docs/~$draft.docx", "custom.tmp", "$Recycle.Bin", "Recycle Bin", "keep", "keep/child", "old/sub", "old/sub/child", "first", "first/deep", "first/deep/x", "other" }
            .Select(input => (input, PathNames.Key(input))).ToArray();
        foreach (var scenario in new (string Name, string Root, DriveType Drive, PairRules Rules)[] {
                     ("fixed-with-exclusion", "C:\\Pair", DriveType.Fixed, new PairRules([new("omit")], IgnoreRule.Parse("FileName:custom.tmp"))),
                     ("removable-volume-root", "F:\\", DriveType.Removable, new PairRules([], [])),
                     ("fixed-volume-root", "C:\\", DriveType.Fixed, new PairRules([], [])),
                     ("ranges", "C:\\Pair", DriveType.Fixed, new PairRules([new("keep", Kept.Both), new("old/sub", Kept.Remote)], IgnoreRule.Parse("FileName:.ds_store"),
                         FirstSyncs: [new("first", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), new("first/deep", FirstRunPolicy.LocalWins, OneSidePolicy.CopyOnly)])) })
        {
            var pair = new PairDef("pair", "Pair", scenario.Root, "/Pair", "dropbox", "account", scenario.Rules, null, null);
            var scope = new PathScope(pair, scenario.Drive);
            var queries = new JsonArray();
            foreach (var (input, key) in keys)
            {
                Add(queries, "CoversKey Local", new JsonObject { ["key"] = Json.Text(input) }, () => JsonValue.Create(scope.CoversKey(Side.Local, key)));
                Add(queries, "CoversKey Remote", new JsonObject { ["key"] = Json.Text(input) }, () => JsonValue.Create(scope.CoversKey(Side.Remote, key)));
                Add(queries, "HasRuleAtOrUnder Local", new JsonObject { ["key"] = Json.Text(input) }, () => JsonValue.Create(scope.HasRuleAtOrUnder(Side.Local, key)));
                Add(queries, "HasRuleAtOrUnder Remote", new JsonObject { ["key"] = Json.Text(input) }, () => JsonValue.Create(scope.HasRuleAtOrUnder(Side.Remote, key)));
                Add(queries, "IsRuleRoot", new JsonObject { ["key"] = Json.Text(input) }, () => JsonValue.Create(scope.IsRuleRoot(key)));
                Add(queries, "Range", new JsonObject { ["key"] = Json.Text(input) }, () => ContractJson.Range(scope.Range(key)));
            }
            foreach (var (local, remote, folder) in new (string?, string?, bool?)[] {
                         ("omit/child", null, false), (null, "omit/child", false), ("omitted", null, true), ("docs/~$draft.docx", null, false),
                         ("custom.tmp", null, false), ("$Recycle.Bin/x", null, false), ("keep/child", "keep/child", false), ("other", null, true) })
            {
                Add(queries, "Excludes", new JsonObject { ["local"] = Json.Text(local), ["remote"] = Json.Text(remote), ["is_folder"] = folder is null ? null : JsonValue.Create(folder.Value) }, () => JsonValue.Create(scope.Excludes(local, remote, folder)));
                Add(queries, "Hides", new JsonObject { ["local"] = Json.Text(local), ["remote"] = Json.Text(remote), ["is_folder"] = folder is null ? null : JsonValue.Create(folder.Value) }, () => JsonValue.Create(scope.Hides(local, remote, folder)));
            }
            vectors.Add(new JsonObject
            {
                ["setup"] = new JsonObject
                {
                    ["name"] = Json.Text(scenario.Name),
                    ["pair"] = new JsonObject
                    {
                        ["id"] = Json.Text(pair.Id), ["name"] = Json.Text(pair.Name), ["local_root"] = Json.Text(pair.LocalRoot),
                        ["remote_root"] = Json.Text(pair.RemoteRoot), ["provider"] = Json.Text(pair.Provider), ["connection_id"] = Json.Text(pair.ConnectionId),
                        ["rules"] = ContractJson.Rules(scenario.Rules),
                    },
                    ["drive"] = Json.Text(scenario.Drive.ToString()),
                },
                ["queries"] = queries,
            });
        }
        return vectors;
    }

    private static JsonArray RuleList(IEnumerable<IgnoreRule> rules) => Json.Strings(rules.Select(r => $"{r.Kind}:{r.Value}"));

    private static JsonNode? Target((string Target, string Part)? target) => target is { } value ? new JsonObject { ["target"] = Json.Text(value.Target), ["part"] = Json.Text(value.Part) } : null;

    private static void Add(JsonArray vectors, string call, JsonObject args, Func<JsonNode?> run)
    {
        var vector = new JsonObject { ["call"] = Json.Text(call), ["args"] = args };
        try { vector["result"] = run(); }
        catch (Exception error) { vector["throws"] = Json.Text(error.GetType().Name); }
        vectors.Add(vector);
    }
}
