using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Store;

// The store records every name a device reports: by the device's own rules, and one they refuse in the spelling of a listed path. An unsafe relative path stays refused.
internal static class LocalNameRuleChecks
{
    public static async Task Run()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            await using (var portable = await Db.OpenAsync(Path.Combine(temp.FullName, "portable.db"), new PortableNames(), default))
            {
                var p = await Pair(portable, temp.FullName);
                foreach (var path in new[] { "CON.txt", "a\u0001b" })
                {
                    await Local(portable, p, path);
                    Check.Require(portable.Pairs.Find(p, PathNames.Key(path))?.Path == path, "A device whose rules allow " + path + " could not record it exactly");
                }
                foreach (var path in new[] { "..", "a/../b", ".", "a//b" }) await Refused(portable, p, path);
                foreach (var path in new[] { "a\\b", "a\0b" }) await Respelled(portable, p, path);
            }
            await using (var windows = await Db.OpenAsync(Path.Combine(temp.FullName, "windows.db"), Convergence.PcUser.Device(), default))
            {
                var p = await Pair(windows, temp.FullName);
                await Refused(windows, p, "..");
                foreach (var path in new[] { "CON.txt", "trailing.", "a\u0001b", " ", "  ", " /a", "a\0b" }) await Respelled(windows, p, path);
                await Local(windows, p, "\u0085");
                Check.Require(windows.Pairs.Find(p, PathNames.Key("\u0085"))?.Path == "\u0085", "Windows can use a name that is one invisible blank, but its record was refused");
                await Local(windows, p, "a\\b");
                Check.Require(windows.Pairs.Find(p, PathNames.Key("a/b"))?.Path == "a/b", "The Windows rule no longer joins a backslash path");
            }
            // A host that reopens its existing store at startup records names by its own device's rules.
            var data = Path.Combine(temp.FullName, "data");
            Directory.CreateDirectory(Path.GetDirectoryName(ResourceNames.DatabasePath(data))!);
            string reopened;
            await using (var created = await Db.OpenAsync(ResourceNames.DatabasePath(data), new PortableNames(), default)) reopened = await Pair(created, temp.FullName);
            var host = new global::SyncShark.Host.Host(_ => throw new NotSupportedException(), new PortableNames(), (_, _) => throw new NotSupportedException()) { PublishTopology = _ => { } };
            await host.AttachAsync(data, () => { }, default);
            Check.Require(host.Refusal == null && host.Store != null, "The host did not reopen its existing store");
            await using (var store = host.Store!)
            {
                await Local(store, reopened, "CON.txt");
                Check.Require(store.Pairs.Find(reopened, PathNames.Key("CON.txt"))?.Path == "CON.txt", "A reopened store lost the device's rule for CON.txt");
            }
        }
        finally { temp.Delete(true); }
    }

    private static async Task<string> Pair(Db db, string root)
    {
        var pair = new PairDef("pair", "Pair", root, "", "dropbox", "account", new([], []), null, null);
        await db.Pairs.AddAsync(pair, default);
        return pair.Id;
    }

    private static Task Local(Db db, string p, string path) => db.Observed.ApplyLocalAsync(p, [new(path, new LocalFacts(false, 1, 1, 1))], null, default);

    // A name that a stored path may hold keeps its own spelling.
    private static async Task Respelled(Db db, string p, string path)
    {
        var stored = path switch { "a\\b" => "?:a%92b", "a\0b" => "?:a%00b", _ => path };
        await Local(db, p, path);
        Check.Require(db.Pairs.Find(p, PathNames.Key(stored)) is { Local: not null } row && row.Path == stored, "The store did not record the local name " + path);
    }

    private static async Task Refused(Db db, string p, string path)
    {
        try { await Local(db, p, path); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("The store recorded the refused local name " + path);
    }
}
