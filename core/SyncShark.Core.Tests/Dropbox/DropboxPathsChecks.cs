using System.Text.Json;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
namespace SyncShark.Core.Tests.Dropbox;

internal static class DropboxPathsChecks
{
    // What a listing of /A makes of one entry at this path.
    private static async Task<string> Listed(string path)
    {
        using var http = new HttpClient(new ReplyWire((_, _) => Json(JsonSerializer.Serialize(new
        {
            entries = new[] { new Dictionary<string, string> { [".tag"] = "folder", ["id"] = "id:f",
                ["path_display"] = path } },
            cursor = "end",
            has_more = false
        }))));
        var pages = await Provider(http).ChildrenAsync("/A/", default, retry: false).ToArrayAsync();
        return pages.Single().Entries.Single().Path;
    }

    private static void RefusedNames()
    {
        var keys = new HashSet<string>(PathNames.Comparer);
        var failures = new List<string>();
        foreach (var (name, escaped) in new[] { ("/", "%47"), ("\\", "%92"), (".", "."), ("..", ".."), ("\0", "%00"),
            ("%47", "%3747"), ("?:a%0041", "?:a%370041"), ("a", "a"), ("e\u0301\0%00", "é%00%3700") })
        {
            foreach (var (id, hex) in new[] { ("A", "41"), ("a", "61"), ("é", "c3a9") })
            {
                var part = RelativePaths.RefusedSpelling(name, id);
                if (part != "?:" + escaped + "%00" + hex || !keys.Add(part) || !RelativePaths.IsRespelled(part) ||
                    PathNames.NormalizeInventoryPath(part) != part || RelativePaths.RealName(part) != PathNames.Composed(name) ||
                    RelativePaths.StoredPart(name, id) != (name is "a" or "%47" ? name : part))
                    failures.Add($"{escaped} with id {id} was stored as {part}");
            }
        }
        Check.Require(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    public static async Task Run()
    {
        RefusedNames();
        Check.Require(await Listed("/a/B/File") == "/a/B/File", "root mapping");
        try
        {
            await Listed("/AB/File");
            throw new Exception("accepted escape");
        }
        catch (InvalidDataException) { }
        foreach (var path in new[] { "", "/lead", "a//b", "a/./b", "a/../b", "a\\b", "a\0b" })
        {
            try
            {
                PathNames.NormalizeInventoryPath(path);
                throw new Exception("accepted invalid inventory path");
            }
            catch (ArgumentException) { }
        }
        // A character this device may refuse is still a name inside the pair.
        foreach (var path in new[] { "a\tb", "a\nb", "a\u0001b", "a\u007fb", "a\u0085b" })
            Check.Require(await Listed("/A/" + path) == "/A/" + path,
                "A listed name with a control character was refused or changed");
        // A listed part that can be no stored name is respelled; every other name is kept, also one
        // that starts like a respelled one.
        foreach (var (listed, spelled) in new[] { ("/a//b", "/a/?:/b"), ("/a/", "/a/?:"),
            ("/", "/?:"), ("/a/./b", "/a/?:./b"), ("/../b", "/?:../b"), ("/a\\B%", "/?:a%92B%"),
            ("/a%92B%25", "/a%92B%25"), ("/?:a%5CB", "/?:a%5CB"),
            ("/a\\\u0301x", "/?:a%92\u0301x"), ("/a\\", "/?:a%92"), ("/a\0b", "/?:a%00b"),
            ("/a\0\u0301x", "/?:a%00\u0301x"), ("/?:A.pdf", "/?:A.pdf"),
            ("/?:?:A.pdf", "/?:?:A.pdf"), ("/A/b?:", "/A/b?:"), ("/a:b", "/a:b") })
        {
            var kept = "/" + RelativePaths.StoredPath(listed[1..]);
            var stored = PathNames.RelativeUnderDropboxRoot("/A", "/A" + kept)!;
            Check.Require(kept == spelled && new[] { kept[1..], stored, PathNames.Key(stored) }
                .All(path => RelativePaths.IsRespelled(path) == (kept != listed)),
                $"{listed} was kept as {kept} and stored as {stored}");
            Check.Require(PathNames.NormalizeInventoryPath(spelled[1..]) == spelled[1..]
                && (spelled == listed || WindowsNames.WindowsTarget(spelled[1..]) != null),
                "A kept path cannot be stored, or Windows would use it");
        }
    }
}
