using SyncShark.Core.Act;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Store;

// The store records local names by the device's own rules; every rule refuses an unsafe relative path.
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
                await Local(portable, p, "CON.txt");
                Check.Require(portable.Pairs.Find(p, PathNames.Key("CON.txt"))?.Path == "CON.txt", "A device whose rules allow CON.txt could not record it");
                foreach (var path in new[] { "..", "a/../b", ".", "a\\b", "a//b", "a\u0001b" }) await Refused(portable, p, path);
            }
            await using (var windows = await Db.OpenAsync(Path.Combine(temp.FullName, "windows.db"), new LocalWrites(), default))
            {
                var p = await Pair(windows, temp.FullName);
                foreach (var path in new[] { "CON.txt", "trailing.", "..", "a\u0001b" }) await Refused(windows, p, path);
                await Local(windows, p, "a\\b");
                Check.Require(windows.Pairs.Find(p, PathNames.Key("a/b"))?.Path == "a/b", "The Windows rule no longer joins a backslash path");
            }
        }
        finally { temp.Delete(true); }
        var device = new SyncShark.Host.Host(_ => throw new NotSupportedException(), new PortableNames(), (_, _) => throw new NotSupportedException());
        var windowsHost = new SyncShark.Host.Host(_ => throw new NotSupportedException());
        Check.Require(device.AcceptsLocalName("CON") && !device.AcceptsLocalName("..") && !device.AcceptsLocalName("a\\b"), "The folder picker did not use the device's name rule");
        Check.Require(!windowsHost.AcceptsLocalName("CON") && windowsHost.AcceptsLocalName("Parent/Nested"), "The Windows folder picker rule changed");
    }

    private static async Task<string> Pair(Db db, string root)
    {
        var pair = new PairDef("pair", "Pair", true, root, "", "dropbox", "account", new([], []), null, null);
        await db.Pairs.AddAsync(pair, default);
        return pair.Id;
    }

    private static Task Local(Db db, string p, string path) => db.Observed.ApplyLocalAsync(p, [new(path, new LocalFacts(false, 1, 1, 1))], null, default);

    private static async Task Refused(Db db, string p, string path)
    {
        try { await Local(db, p, path); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("The store recorded the refused local name " + path);
    }
}
