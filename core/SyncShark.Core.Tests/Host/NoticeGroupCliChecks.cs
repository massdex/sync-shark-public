extern alias cli;
using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Host;

/// <summary>retry-all, ignore-all and notices restore-all: a preview by default, and with --confirm one call per listed notice that offers the action.</summary>
internal static class NoticeGroupCliChecks
{
    private const string Names = nameof(TextKey.FailNameForbidden), InUse = nameof(TextKey.FailLocalInUse);

    public static async Task Run()
    {
        HostChecks.Probe? probe = null;
        await using var f = new HostContractChecks.Fixture(cloud => probe = new(cloud));
        await f.Start();
        var a = await f.AddPaused("A");
        var db = f.Host.Store!;
        await NoticeRenameChecks.Seed(db, a, [("u1", InUse, false), ("u2", InUse, false), ("v", InUse, false), ("u:", Names, false)]);
        string[] Due() => [.. DueBatch.Read(db, a.Id, long.MaxValue - 1, 10, default).Batch.Rows.Select(r => r.Path).Order(StringComparer.Ordinal)];
        string[] Lines(string text) => text.TrimEnd().Split(Environment.NewLine);
        Check.Require(Due().Length == 0, "Setup: a seeded notice was due");

        // The line below a notice names retry only where the notice offers it.
        var listed = Lines(await f.Call(0, "notices", "--pair", a.Id));
        string Below(string name) => listed[Array.FindIndex(listed, line => line.StartsWith(name + ": ", StringComparison.Ordinal)) + 1];
        Check.Require(Below("u1") == Text.Get(TextKey.NoticeItemActions, (TextArg.Value, "retry, ignore")) &&
            Below("u:") == Text.Get(TextKey.NoticeItemActions, (TextArg.Value, "ignore")), "A notice named an action it does not offer: " + string.Join(" | ", listed));

        using var clientLog = cli::SyncShark.Cli.Shared.LogFiles.OpenApp(f.Folder.FullName);
        // retry-all lists the notices that offer Retry (not the names notice) and retries nothing; with --confirm it retries those matching the search.
        Check.Require(Lines(await f.Call(0, "retry-all", "--pair", a.Id, "--search", "u")).SequenceEqual(["u1", "u2", Text.Get(TextKey.NoticeRetryAllConfirm, (TextArg.Count, "2"))]) && Due().Length == 0,
            "retry-all did not preview only the notices that offer Retry");
        Check.Require(Lines(await probe!.BeforeFirstTurn(f, a.Id, () => f.Call(0, "retry-all", "--pair", a.Id, "--search", "u", "--confirm"))).SequenceEqual([Text.Get(TextKey.NoticeGroupDone, (TextArg.Count, "2"))]) &&
            Due().SequenceEqual(["u1", "u2"]), "retry-all --confirm did not retry exactly the matching notices: " + string.Join(",", Due()));

        var group = RunLogChecks.ProcessLines(f.Folder.FullName);
        Check.Require(group.Length == 2 && group[0].EndsWith("\tInProgress",StringComparison.Ordinal) && group[1].Contains("done=2; failed=0") && group[1].EndsWith("\tEnded",StringComparison.Ordinal),
            "Preview or client echo added a second set, or the summary lost its confirmed row totals");
        // ignore-all hides only with --confirm; notices restore-all shows them again only with --confirm.
        await f.Call(0, "ignore-all", "--pair", a.Id, "--search", "u");
        Check.Require(db.Pairs.VisibleNotice(a.Id, "u1") != null, "ignore-all without --confirm hid a notice");
        await f.Call(0, "ignore-all", "--pair", a.Id, "--search", "u", "--confirm");
        Check.Require(new[] { "u1", "u2", "u:" }.All(p => db.Pairs.VisibleNotice(a.Id, p) == null) && db.Pairs.VisibleNotice(a.Id, "v") != null,
            "ignore-all --confirm did not hide exactly the matching notices");
        Check.Require(Lines(await f.Call(0, "notices", "restore-all", "--pair", a.Id)).Last() == Text.Get(TextKey.NoticeRestoreAllConfirm, (TextArg.Count, "3")) &&
            db.Pairs.VisibleNotice(a.Id, "u1") == null, "notices restore-all did not preview the hidden notices");
        await f.Call(0, "notices", "restore-all", "--pair", a.Id, "--confirm");
        Check.Require(new[] { "u1", "u2", "u:", "v" }.All(p => db.Pairs.VisibleNotice(a.Id, p) != null), "notices restore-all --confirm did not show every hidden notice again");
        Check.Require((await f.Call(1, "notices", "restore-all", "--pair", a.Id)).TrimEnd() == Text.Get(TextKey.NoticeGroupNone), "An empty set was not reported");
        await f.Call(2,"notices","mute","--pair",a.Id,"--rel","missing");
        await f.Call(2,"notices","mute","--pair",a.Id,"--rel","../outside");
        var row = db.Pairs.Find(a.Id,PathNames.Key("u:"))!;
        await db.Base.RecordAsync(a.Id,[new(row,RecordKind.Synced,row.Local,row.Remote,null,null,0)],default);
        await f.Call(0,"notices","mute","--pair",a.Id,"--rel","U:");
        Check.Require((await f.Call(0,"notices","ignored","--pair",a.Id)).Contains("u:: Always ignored"),"Mute after recovery lost its marker");
        await f.Call(0,"notices","restore","--pair",a.Id,"--rel","u:");
        Check.Require((await f.Call(0,"notices","ignored","--pair",a.Id)).Length==0 && db.Pairs.Find(a.Id,row.Key)!.LastError==null,"Restore replayed a cleared issue");
        await f.Call(0,"notices","mute","--pair",a.Id,"--rel","u1");
        await f.Call(0,"ignore","--pair",a.Id,"--rel","u2");
        await f.Call(0,"notices","mute","--pair",a.Id,"--rel","v");
        await f.Call(0,"notices","restore-all","--pair",a.Id,"--search","u","--confirm");
        Check.Require((await db.Pairs.NoticeCountsAsync(a.Id,true,default))!.Single().Value==1 &&
            (await f.Call(0,"notices","ignored","--pair",a.Id)).Contains("v: Always ignored"),"Mixed Restore all crossed its search or left a matching entry");
        await OddNames(f);
    }

    // A name with a line break and an escape character takes one line of a list and sends nothing to the display.
    private static async Task OddNames(HostContractChecks.Fixture f)
    {
        const string name = "a\nb\u001b[2J", shown = @"a\nb\u001b[2J";
        var pair = await f.AddPaused("Odd");
        await NoticeRenameChecks.Seed(f.Host.Store!, pair, [(name, InUse, false)]);
        var notices = (await f.Call(0, "notices", "--pair", pair.Id)).TrimEnd().Split(Environment.NewLine);
        Check.Require(notices.Length == 2 && notices[0].StartsWith(shown + ": ", StringComparison.Ordinal) && notices[1] == Text.Get(TextKey.NoticeItemActions, (TextArg.Value, "retry, ignore")) && !notices[0].Any(char.IsControl),
            "A notice of an odd name broke the list: " + string.Join(" | ", notices));
        await f.Call(0, "notices", "exclude", "--pair", pair.Id, "--rel", name);
        var rules = await f.Call(0, "pairs", "exclusions", "--pair", pair.Id);
        Check.Require(rules.EndsWith(shown + Environment.NewLine, StringComparison.Ordinal) && rules.TrimEnd().All(c => !char.IsControl(c)), "An odd name broke the list of exclusions: " + rules);
    }
}
