using SyncShark.Cli.Shared.Api;
using SyncShark.Host;
using SyncShark.Host.Presentation;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Tests.Host;

internal static class NoticeActionsChecks
{
    private static async Task ForbiddenName(HostContractChecks.Fixture f, PairDef pair, Db db, string leaf)
    {
        var id = pair.Id;
        await db.Observed.ApplyRemoteAsync(id, [new(leaf, new(false, "remote", "r1", "hash", 1, 1))], null, default);
        var row = DueBatch.Read(db, id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, default).Batch.Rows.Single();
        await db.Base.RecordAsync(id, [new(row, RecordKind.Failed, null, row.Remote, null, nameof(TextKey.FailNameForbidden), long.MaxValue)], default);
        await f.Call(0, "ignore", "--pair", id, "--rel", leaf);
        Check.Require((await f.Call(0, "notices", "ignored", "--pair", id)).Contains(leaf), "Forbidden provider name could not be ignored");
        await f.Call(0, "notices", "restore", "--pair", id, "--rel", leaf);
        await f.Call(2, "notices", "exclude", "--pair", id, "--rel", "../CON");
        await f.Call(2, "ignore", "--pair", id, "--rel", "//../CON/");
        await f.Call(2, "pairs", "exclude", "--pair", id, "--rel", @"C:\Docs");
        await f.Call(2, "pairs", "exclude", "--pair", id, "--rel", @"\\server\share\Docs");
        await f.Call(0, "notices", "exclude", "--pair", id, "--rel", "/" + leaf + @"\");
        Check.Require(!(await f.Call(0, "notices", "--pair", id)).Contains(leaf), "Exclude kept the rule root's old notice");
        await f.Call(0, "pairs", "include", "--pair", id, "--rel", "/" + leaf + @"\");
        await db.Pairs.MarkScannedAsync(id, db.Pairs.Find(id)!.Rules.FirstSyncs.Single(r => r.Path == leaf), default);
        // The next decision writes the notice again.
        Check.Require(DueBatch.Read(db, id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, default).Batch.Rows.Any(r => r.Path == leaf), "Including the provider name did not make it due again");
        await f.Call(0, "pairs", "exclude", "--pair", id, "--rel", leaf);
    }

    public static Task Run() => Check.All([
        new(nameof(RootChoices), RootChoices),
        new(nameof(CharacterBatch), CharacterBatch),
        new(nameof(ForbiddenNames), ForbiddenNames),
        new(nameof(AndroidNames), AndroidNames),
        new(nameof(RenameExplanation), RenameExplanation),
        // MAX_PATH counts the full Windows path, not just the pair-relative name.
        .. new[] { false, true }.SelectMany(longPath => new Check[] {
            new($"{nameof(HideAndMute)} {longPath}", () => HideAndMute(longPath)),
            new($"{nameof(ExcludeAndInclude)} {longPath}", () => ExcludeAndInclude(longPath)),
            new($"{nameof(UnboundRefusal)} {longPath}", () => UnboundRefusal(longPath)),
            new($"{nameof(StaleConfirmation)} {longPath}", () => StaleConfirmation(longPath)),
            new($"{nameof(DeletedFileSettles)} {longPath}", () => DeletedFileSettles(longPath)),
            new($"{nameof(KeptVersion)} {longPath}", () => KeptVersion(longPath)) }),
        .. from side in Enum.GetValues<Side>() from scan in new[] { false, true }
           select new Check($"{nameof(AnotherReasonIsShown)}, {side}, {(scan ? "scan" : "page")}", () => AnotherReasonIsShown(side, scan)),
        new(nameof(MergeReadsItsRange), MergeReadsItsRange),
        ..from scan in new[] { false, true } select new Check($"{nameof(ReasonChangesOnThePc)} in a {(scan ? "scan" : "page")}", () => ReasonChangesOnThePc(scan)),
        new(nameof(KeptVersionsAreOneReason), KeptVersionsAreOneReason),
        new(nameof(SavedByAnOlderVersion), SavedByAnOlderVersion),
        new(nameof(BatchRetryWakes), BatchRetryWakes),
        new(nameof(DriveNotices), DriveNotices),
        new(nameof(DriveNames), DriveNames)]);

    private const string SharedName = "Another item in Google Drive has the same name. They wait until one is renamed.";

    // What waits for Drive or for a rename there offers no Retry, on its row, in its group and to a call for every notice.
    private static async Task DriveNotices()
    {
        HostChecks.Probe? probe = null;
        await using var f = new HostContractChecks.Fixture(cloud => probe = new(cloud)); await f.Start();
        var id = (await f.AddPaused("Drive")).Id; var db = f.Host.Store!; var api = new HostApi(f.Host, f.Commands);
        const string unsupported = nameof(TextKey.FailDriveUnsupported), refused = nameof(TextKey.FailDriveReadOnly), names = nameof(TextKey.FailNameForbidden);
        await NoticeRenameChecks.Seed(db, (await f.Host.Pair(id, default)), [("doc", unsupported, false), ("new", refused, false), ("twin", names + "\ttwin", false), ("a?b", names, false)]);
        async Task<ItemInfo[]> List(ItemList input) => [.. ApiExchange.Required<Page<ItemInfo>>(await api.Call("item.list", input)).Items];
        var all = new ItemList(id, ItemList.Notices);
        var rows = (await List(all)).ToDictionary(r => r.Path!);
        foreach (var path in new[] { "doc", "new", "twin" })
            Check.Require(rows[path].Actions!.SequenceEqual([NoticeOffer.Ignore, NoticeOffer.Mute]), $"{path} offers {string.Join(", ", rows[path].Actions!)}");
        Check.Require(rows["twin"].Text == SharedName && rows["a?b"].Text == Text.Get(TextKey.FailNameForbidden) && rows["a?b"].Actions!.Contains(NoticeOffer.Rename), "Wrong words or actions for a name: " + rows["twin"].Text);
        foreach (var reason in new[] { unsupported, refused })
        {
            var group = all with { GroupBy = ItemList.ByReason, Group = reason };
            Check.Require((await List(group with { Group = null })).Single(g => g.Code == reason).Actions!.SequenceEqual([NoticeOffer.Ignore]) &&
                (await api.Call("item.retry", group)).Status == ApiResult.Invalid, "A group that waits for Drive takes a Retry: " + reason);
            Check.Require(RunEventText.ShortReason(reason, DeviceWords.Device) is { Length: > 0 } label && !label.Contains("Dropbox"), "No short label of its own: " + reason);
        }
        var byPart = all with { GroupBy = ItemList.ByCharacter };
        var groups = await List(byPart);
        Check.Require(groups.Select(g => (g.Code, g.Count)).Order().SequenceEqual(new (string?, long?)[] { ("?", 1), (unsupported, 1), (refused, 1), (names, 1) }.Order()) &&
            groups.Single(g => g.Code == names) is { Text: SharedName, Actions: ["ignore"] }, "By Character dropped a notice: " + string.Join(", ", groups.Select(g => $"{g.Code}={g.Count}")));
        Check.Require((await List(byPart with { Group = names })) is [{ Path: "twin" }] && (await List(byPart with { Group = "?" })) is [{ Path: "a?b" }], "A group By Character lists other rows than it counts");
        var twins = byPart with { Group = names };
        Check.Require((await api.Call("item.retry", twins)).Status == ApiResult.Invalid, "The group of one name takes a Retry");
        async Task Act(ItemList input, params string[] visible)
        {
            var done = ApiExchange.Required<NoticeActionResult>(await api.Call("item.setIgnored", input));
            Check.Require(done.Counts[NoticeActionResult.Done] == 1 && (await List(all)).Select(r => r.Path!).Order(StringComparer.Ordinal).SequenceEqual(visible), "The group of one name acted on other rows than it lists");
        }
        await Act(twins, "a?b", "doc", "new");
        var hidden = twins with { View = ItemList.Ignored };
        Check.Require((await List(hidden with { Group = null })).Single() is { Code: names, Count: 1, Actions: ["restore"] }, "The hidden group of one name offers no Restore");
        await Act(hidden, "a?b", "doc", "new", "twin");
        await probe!.BeforeFirstTurn(f, id, async () => { await f.Call(1, "retry-all", "--pair", id, "--confirm"); return true; }, started: true);
    }

    private static Task DriveNames()
    {
        var drive = Dropbox.DriveProviderChecks.Pair(); const string names = nameof(TextKey.FailNameForbidden);
        var spelled = RelativePaths.StoredPart("a/b", "id");
        var expected = "a/b: " + Text.Get(TextKey.FailNameForbidden);
        foreach (var (path, argument) in new[] { ("F/" + spelled, (string?)null), ("F/old", "F/" + spelled) })
            Check.Require(Render.Reason(drive, names, path, argument) == expected, "A Drive name is shown as " + Render.Reason(drive, names, path, argument));
        var pair = drive with { Provider = "Dropbox", ConnectionId = "" };
        Check.Require(Render.Reason(pair, names, "F/" + spelled) == Text.Get(TextKey.FailNameForbidden) &&
            Render.Reason(pair, names, "old", "a:") == Text.Get(TextKey.FailNameForbiddenRenamed, (TextArg.Path, "a:")), "A Dropbox name notice changed its words");
        return Task.CompletedTask;
    }

    // Ignore hides one reason and ends when the PC refuses the file for another one; a mute hides them all, and a skipped file keeps its detail.
    private static async Task ReasonChangesOnThePc(bool scan)
    {
        const string inUse = nameof(TextKey.FailLocalInUse), refused = nameof(TextKey.FailLocalUnreadable);
        string[] paths = ["Link", "Muted", "Plan", "Same"];
        using var pc = new Convergence.PcUser();
        var (pair, _) = await Loop.RepairChecks.Bound(pc);
        await using var db = await Loop.RepairChecks.Stored(pc, pair);
        ItemRow Row(string path) => db.Pairs.Find(pair.Id, PathNames.Key(path))!;
        async Task<string[]> Visible(Func<string, LocalFacts> facts)
        {
            LocalSeen[] seen = [.. paths.Select(path => new LocalSeen(path, facts(path)))];
            if (scan)
            {
                await using var repair = await db.Observed.OpenRepairAsync(pair.Id, false, null, default);
                await repair.AddLocalAsync(seen, default);
                await repair.MergeAsync(true, false, default);
            }
            else await db.Observed.ApplyLocalAsync(pair.Id, seen, null, default);
            // As a turn decides: a readable file is in use, and an unread one keeps the detail of a skip or cannot be read.
            await db.Base.RecordAsync(pair.Id, [.. paths.Select(Row).Select(row => new Recorded(row, RecordKind.Failed, row.Local, null, null,
                row.Local!.Size >= 0 ? inUse : LocalFacts.IsSkipped(row.LastError) ? row.LastError : refused, long.MaxValue))], default);
            return await db.Notices.NoticesAsync(pair.Id, default).Select(n => n.Path!).ToArrayAsync();
        }
        long Id(string path) => Array.IndexOf(paths, path) + 1;
        LocalFacts Unread(string path) => LocalFacts.Unread(false, listedId: Id(path));
        LocalFacts First(string path) => path switch {
            "Link" => LocalFacts.Unread(false, TextKey.SkipLink, Id(path)), "Same" => Unread(path), _ => new(false, Id(path), 1, 1) };
        Check.Require((await Visible(First)).SequenceEqual(paths) && Row("Plan").LastError == inUse, "Setup: the notices are missing");
        var detail = SavedNotice.Of(nameof(TextKey.FailSkipped), Text.Get(TextKey.SkipLink, (TextArg.Path, "Link")));
        Check.Require(Row("Link").LastError == detail, "A skipped file lost its detail: " + Row("Link").LastError);
        foreach (var path in paths) Check.Require(await db.Pairs.IgnoreAsync(pair.Id, path, default, mute: path == "Muted"), "Setup: nothing was hidden");
        Check.Require((await Visible(First)).Length == 0 && Row("Link").LastError == detail, "The same reason showed an ignored notice again");
        Check.Require((await Visible(Unread)).SequenceEqual(["Link", "Plan"]) && Row("Plan").LastError == refused && Row("Link").LastError == refused,
            "A new reason on the PC stayed ignored, or the same reason or a mute ended");
    }

    // Ignored while a program has the files open; then the PC finds links in their place, or Dropbox gives no details of them.
    private static async Task AnotherReasonIsShown(Side side, bool scan)
    {
        const string plan = "Café", muted = "Muted", same = "Same", left = "Left", inUse = nameof(TextKey.FailLocalInUse);
        await using var f = await Loop.SyncedPair.Synced(plan, muted, same, left);
        var local = side == Side.Local;
        string Reason(string path, TextKey why = TextKey.SkipLink) => local ? SavedNotice.Of(nameof(TextKey.FailSkipped), Text.Get(why, (TextArg.Path, path))) : nameof(TextKey.FailRemoteUnreadable);
        bool Shown(string path) => f.db.Pairs.VisibleNotice(f.pair.Id, path) != null;
        Task Ignore(string path) => f.db.Pairs.IgnoreAsync(f.pair.Id, path, default);
        async Task Observe(LocalSeen[] seen, bool merged = true)
        {
            if (!scan) { await f.Observe(seen); return; }
            await using var repair = await f.db.Observed.OpenRepairAsync(f.pair.Id, false, null, default);
            await repair.AddLocalAsync([.. seen, .. new[] { plan, muted, same, left }.Except(seen.Select(s => s.Path), StringComparer.OrdinalIgnoreCase).Select(f.Seen)], default);
            if (merged) await repair.MergeAsync(true, false, default);
        }
        async Task ObserveDropbox()
        {
            if (!scan) { await f.ObserveDropbox(); return; }
            await using var repair = await f.db.Observed.OpenRepairAsync(f.pair.Id, false, null, default);
            await repair.AddRemoteAsync([.. await Task.WhenAll(new[] { plan, muted, same, left }.Select(async path => new RemoteSeen(path, await f.InDropbox(path))))], default);
            await repair.MergeAsync(false, true, default);
        }

        // The last item has the second reason from the start; it is ignored for that one. In the case of Dropbox it cannot be read on the PC.
        LocalSeen first = local ? Link(same, 901) : new(same, LocalFacts.Unread(false, listedId: 901));
        foreach (var path in new[] { plan, muted, left }) File.WriteAllBytes(f.At(path), [1, 2]);
        FileStream[] open = [.. new[] { plan, muted, left }.Select(path => new FileStream(f.At(path), FileMode.Open, FileAccess.ReadWrite, FileShare.None))];
        try
        {
            await f.Observe(f.Seen(plan), f.Seen(muted), f.Seen(left), first); await f.Turns();
            Check.Require(new[] { plan, muted, left }.All(path => f.Row(path)!.LastError == inUse && Shown(path)) && Shown(same), "Setup: a notice is missing");
            var before = f.Row(same)!.LastError;
            foreach (var path in new[] { plan, same, left }) await Ignore(path);
            await f.db.Pairs.IgnoreAsync(f.pair.Id, muted, default, mute: true);

            await Observe([f.Seen(plan), first]); await f.Turns();
            Check.Require(!Shown(plan) && !Shown(same), "The same reason showed an ignored notice again");
            if (local)
            {
                await f.Exclude(left);
                if (scan)
                {
                    await Observe([Link(plan, 902)], merged: false); await f.Turns();
                    Check.Require(!Shown(plan), "A scan that was broken off ended Ignore");
                }
                await Observe([Link(plan, 902), Link(muted, 903), first, Link(left, 904)]);
            }
            else
            {
                foreach (var path in new[] { plan, muted, same }) f.cloud.SeedUnreadable("/Parent/" + path);
                await ObserveDropbox();
            }
            await f.Turns();
            Check.Require(Shown(plan) && f.Row(plan)!.LastError == Reason(plan), $"Another reason stayed ignored: {f.Row(plan)!.LastError}");
            Check.Require(!Shown(muted) && f.Row(muted)!.LastError == Reason(muted), "A muted item showed its next reason");
            Check.Require(!Shown(same) && f.Row(same)!.LastError == before, "The notice of an item that kept its reason was shown again");
            Check.Require(!Shown(left), "What is seen of a left-out item ended Ignore");

            await Ignore(plan);
            Check.Require(!Shown(plan), "The notice that was shown again cannot be ignored");
            if (local) await Observe([Link(plan, 905), first, Link(muted, 903), Link(left, 904)]);
            else { f.cloud.User.Edit("/Parent/" + plan, [3]); f.cloud.SeedUnreadable("/Parent/" + plan); await ObserveDropbox(); }
            await f.Turns();
            Check.Require(!Shown(plan) && f.Row(plan)!.LastError == Reason(plan), "The second reason, seen again, did not stay ignored");
            if (!local) return;
            await Observe([Link("CAFÉ", 905), first, Link(muted, 903), Link(left, 904)]); await f.Turns();
            Check.Require(!Shown(plan) && f.Row(plan)!.LastError == Reason("CAFÉ"), "Other capitals of the name were taken for another reason");
            await Observe([Special("CAFÉ", 905), first, Link(muted, 903), Link(left, 904)]); await f.Turns();
            Check.Require(Shown(plan) && f.Row(plan)!.LastError == Reason("CAFÉ", TextKey.SkipSpecial), "Another kind of skipped item at the same name stayed ignored");
            // The link goes and comes back before a turn: its notice is gone, the mark is not.
            await Observe([f.Seen(same), Special("CAFÉ", 905), Link(muted, 903), Link(left, 904)]);
            Check.Require(f.Row(same)!.LastError == null, "Setup: the notice of a readable item is still there");
            await Observe([first, Special("CAFÉ", 905), Link(muted, 903), Link(left, 904)]); await f.Turns();
            Check.Require(Shown(same), "A mark without a notice hid the next one");
        }
        finally { foreach (var file in open) file.Dispose(); }
    }

    // A link or special item has a number of its own, so the file that the check left there is not taken for it.
    private static LocalSeen Link(string path, long number) => new(path, LocalFacts.Unread(false, TextKey.SkipLink, number));
    private static LocalSeen Special(string path, long number) => new(path, LocalFacts.Unread(false, TextKey.SkipSpecial, number));

    // One range is merged, a scanned folder or the name of an item that is not left out any more, beside 1,000 and 2,000 other staged rows.
    private static async Task MergeReadsItsRange()
    {
        const string folder = "Folder", inside = folder + "/File", beside = "Beside";
        var steps = new List<int>();
        foreach (var others in new[] { 1000, 2000 })
        {
            await using var f = await Loop.SyncedPair.Synced(inside, beside);
            await f.Observe(Link(inside, 901), Link(beside, 902));
            foreach (var path in new[] { inside, beside }) await f.db.Pairs.IgnoreAsync(f.pair.Id, path, default);
            var c = f.db.Connect();
            await using var repair = ((ObservedStore)f.db.Observed).OpenRepair(c, f.pair.Id, false, PathNames.Key(folder));
            await repair.AddLocalAsync([f.Seen(folder), Special(inside, 901), Special(beside, 902), .. Enumerable.Range(0, others).Select(i => Special("Other" + i, 1000 + i))], default);
            await repair.AddRemoteAsync([.. await Task.WhenAll(new[] { folder, inside, beside }.Select(async path => new RemoteSeen(path, await f.InDropbox(path)))),
                .. Enumerable.Range(0, others).Select(i => new RemoteSeen("Other" + i, new(false, "id " + i, null, null, -1, 0)))], default);
            var count = 0;
            SQLitePCL.raw.sqlite3_progress_handler(c.Connection.Handle!, 1, _ => { count++; return 0; }, null);
            try { await repair.MergeAsync(true, true, default); }
            finally { SQLitePCL.raw.sqlite3_progress_handler(c.Connection.Handle!, 0, null, null); }
            Check.Require(f.db.Pairs.VisibleNotice(f.pair.Id, inside) != null && f.db.Pairs.VisibleNotice(f.pair.Id, beside) == null, "The merge of a range did not end Ignore just there");
            steps.Add(count);
        }
        Console.WriteLine($"Merge of a range, SQLite steps beside 1,000 and 2,000 other staged rows: {string.Join(" ", steps)}");
        Check.Require(steps[0] > 0 && steps[0] == steps[1], $"The merge of a range grew with the rows outside it: {string.Join(" -> ", steps)}");
    }

    // Android counts the bytes of a name, not its characters, and allows what only Windows refuses.
    private static Task AndroidNames()
    {
        foreach (var (part, refused) in new[] {
            (new string('a', 255), false), (new string('a', 256), true), (new string('é', 127) + "x", false), (new string('é', 128), true),
            (RelativePaths.StoredPath(@"a\b"), true), (RelativePaths.StoredPath("a\0b"), true), ("?:a", false), (@"a\b", false), ("a:b?.", false), ("CON", false),
            ("a\0b", true), ("", true), (".", true), ("..", true), ("...", false) })
            Check.Require(RelativePaths.AndroidRefuses(part) == refused, $"Android {(refused ? "took" : "refused")} the name {LogLine.EscapeField(part)}");
        return Task.CompletedTask;
    }

    private static Task RenameExplanation()
    {
        var shown = RenameCheck.Explanation([new RenameLine("a:/b", nameof(TextKey.FailNameForbidden), "a:")], DeviceWords.Device);
        Check.Require(shown == "Windows cannot use the name a:. Sync Shark renames it in Dropbox, then copies it to this PC. Other devices see the new name.", "Rename explains itself as: " + shown);
        return Task.CompletedTask;
    }

    private static Task RootChoices()
    {
        foreach (var code in new[] { nameof(TextKey.RootLocalIdentityChanged), nameof(TextKey.FailRootChanged), nameof(TextKey.LocalRootMissing) })
        {
            var notice = new ItemInfo(null, code);
            Check.Require(NoticeFilter.OffersRootChoices(notice, false) == (code != nameof(TextKey.LocalRootMissing)) &&
                !NoticeFilter.OffersRootChoices(notice, true) && !NoticeFilter.OffersRootChoices(notice with { Path = "item" }, false) &&
                !NoticeFilter.OffersRootChoices(notice with { Count = 1 }, false), "Wrong Keep/Reset scope for " + code);
        }
        return Task.CompletedTask;
    }

    private static async Task CharacterBatch()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var pair = await f.AddPaused("Names"); var db = f.Host.Store!; var api = new HostApi(f.Host, f.Commands);
        const string names = nameof(TextKey.FailNameForbidden);
        await NoticeRenameChecks.Seed(db, pair, [("plain", names + "\ta?", false), ("fallback?", names, false),
            ("other?", names + "\ta:", false), ("detail", names + "\ta?\tb", false), ("reason?", names, false)]);
        var query = new ItemList(pair.Id, ItemList.Notices, GroupBy: ItemList.ByCharacter, Group: "?");
        var frame = ApiWire.CallFrame("item.setIgnored", query, api.instance);
        using var app = SyncShark.Cli.Shared.LogFiles.OpenApp(f.Folder.FullName);
        string[] Answers() => RunLogChecks.ProcessLines(f.Folder.FullName);
        // The first row in key order changes two later targets after selection, regardless of when the page read starts.
        using var connection = db.Connect(); using var trigger = connection.Connection.CreateCommand();
        trigger.CommandText = "CREATE TRIGGER retarget AFTER UPDATE OF ignored ON item WHEN OLD.path='detail' AND NEW.ignored BEGIN " +
            $"UPDATE item SET last_error='{names}\ta:' WHERE path='plain'; " +
            $"UPDATE item SET last_error='{nameof(TextKey.FailLocalInUse)}' WHERE path='reason?'; END";
        trigger.ExecuteNonQuery();
        var pending = await db.Write<Task<ApiResult>>(async _ => {
            var action = api.Call(frame, default);
            Check.Require(!action.IsCompleted && (await api.Call(ApiWire.CallFrame("host.get", new Empty(), null), default)).IsOk(),
                "An uncommitted page returned early or blocked status");
            return action;
        }, default);
        var result = (NoticeActionResult)(await HostWaits.Comes("the character action answered its client", pending)).Value!;
        bool Visible(string path) => db.Pairs.VisibleNotice(pair.Id, path) != null;
        Check.Require(result.Counts[NoticeActionResult.Changed] == 2 && result.Counts[NoticeActionResult.Done] == 2 && result.FirstNotDone == NoticeActionResult.Changed &&
            Visible("plain") && Visible("other?") && Visible("reason?") && !Visible("fallback?") && !Visible("detail"), "Character action lost the listed target, reason or null fallback");
        var answers = Answers();
        Check.Require(answers.Length==4 && answers.Select(line=>line.Split('\t')).Select(v=>(v[3],v[5])).SequenceEqual(
            [("detail","done"),("fallback?","done"),("plain","changed"),("reason?","changed")]),"Page outcomes were inferred from totals or logged as a second command");
        var restored = ApiExchange.Required<NoticeActionResult>(await api.Call("item.setIgnored", query with { View = ItemList.Ignored }));
        Check.Require(restored.Counts[NoticeActionResult.Done] == 2 && Visible("fallback?") && Visible("detail"), "Character Restore lost the original note");
        var listed = new List<Notice>();
        await foreach (var row in db.Notices.NoticesAsync(pair.Id, default, reason: names)) listed.Add(row);
        var fallback = listed.Single(n => n.Path == "fallback?");
        Check.Require(await db.Pairs.ApplyNoticesAsync(pair.Id, [fallback with { Path = "FALLBACK?" }, fallback with { Argument = "" }], true, true, default) is [(false, null), (false, null)],
            "Character action accepted a different spelling or confused a missing argument with an empty one");
        await db.Pairs.IgnoreAsync(pair.Id, fallback.Path!, default);
        Check.Require(await db.Pairs.ApplyNoticesAsync(pair.Id, [fallback], null, false, default) is [(false, null)], "Retry crossed a visibility change");
        trigger.CommandText = "DROP TRIGGER retarget; CREATE TRIGGER refuse BEFORE UPDATE OF ignored ON item WHEN OLD.path='plain' BEGIN SELECT RAISE(ABORT,'refused'); END";
        trigger.ExecuteNonQuery();
        var before = f.Host.Changes.Generation;
        var failed = await api.Call("item.setIgnored", query with { GroupBy = ItemList.ByReason, Group = names });
        var rollback = Answers().Skip(6).ToArray();
        Check.Require(rollback.All(line=>!line.EndsWith("\tdone",StringComparison.Ordinal)) && rollback.Last().EndsWith("\tfailed",StringComparison.Ordinal),"Rolled-back rows logged as done or missing refusal");
        Check.Require(rollback.Length > 1 && rollback.SkipLast(1).All(line => line.EndsWith("\t" + LogLine.Stopped,StringComparison.Ordinal)), "Rolled-back rows must be stopped, not unknown");
        Check.Require(failed.Status == ApiResult.Failed && f.Host.Changes.Generation == before && Visible("detail") && Visible("plain"), "Failed page published or did not roll back");
    }

    // A paused pair with one file on the PC whose row holds an in-use notice.
    private sealed class OneNotice(HostContractChecks.Fixture host, HostChecks.Probe probe, PairDef pair, string leaf) : IAsyncDisposable
    {
        internal HostChecks.Probe Probe => probe;
        internal string Path { get; } = System.IO.Path.Combine(pair.LocalRoot, leaf);
        internal ItemRow Item { get; private set; } = null!;
        internal HostApi Api { get; } = new(host.Host, host.Commands);
        private Db Db => host.Host.Store!;

        internal static async Task<OneNotice> Open(bool longPath)
        {
            HostChecks.Probe? probe = null;
            var f = new HostContractChecks.Fixture(cloud => probe = new(cloud));
            await f.Start();
            var pair = await f.AddPaused("A");
            var leaf = "file";
            while (longPath && System.IO.Path.Combine(pair.LocalRoot, leaf).Length <= 260) leaf = "nested-folder/" + leaf;
            var n = new OneNotice(f, probe!, pair, leaf);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(n.Path)!);
            await File.WriteAllTextAsync(n.Path, "original");
            await n.Observe();
            await n.Fail(nameof(TextKey.FailLocalInUse));
            return n;
        }

        internal void Deconstruct(out HostContractChecks.Fixture f, out Db db, out PairDef definition, out string relative, out string full) =>
            (f, db, definition, relative, full) = (host, Db, pair, leaf, Path);

        internal async Task Observe()
        {
            await Db.Observed.ApplyLocalAsync(pair.Id, [new(leaf, LocalStat.Read(Path))], null, default);
            Item = Db.Pairs.Find(pair.Id, PathNames.Key(leaf)) ?? throw new InvalidDataException("Missing fixture file row");
        }

        internal Task Fail(string cause, long? deadline = null) => Db.Base.RecordAsync(pair.Id,
            [new(Item, RecordKind.Failed, Item.Local, Item.Remote, null, cause, deadline ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())], default);
        internal Task<string> Act(int expected, string verb, params string[] options) =>
            host.Call(expected, ["notices", verb, "--pair", pair.Id, "--rel", leaf, .. options]);
        internal Task<string> Notices() => host.Call(0, "notices", "--pair", pair.Id);
        // The list asks for a Retry while the pair runs and for nothing while it is paused; it never offers to delete.
        internal async Task RequireRetryOnly(string complaint)
        {
            string paused = await Notices(), running = await probe.BeforeFirstTurn(host, pair.Id, Notices, started: true);
            Check.Require(running.Contains("Retry the item") && !paused.Contains("Retry the item") && !(paused + running).Contains("notices delete"), $"{complaint}: {paused} | {running}");
        }
        internal bool Due() => DueBatch.Read(Db, pair.Id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, default).Batch.Rows.Any(r => r.Path == leaf);

        // Records a bin refusal bound to the file's present bytes and returns the version its notice offers for deletion.
        internal async Task<string> Refusal()
        {
            using var hash = new SyncShark.Dropbox.ContentHash();
            hash.Append(await File.ReadAllBytesAsync(Path));
            await Fail(RecycleRefusal.Note(pair, Item, hash.Finish()));
            var notice = await Notices();
            Check.Require(notice.Contains("Kept") && notice.Contains("Permanently delete"), "Bound refusal omitted the action or kept-file outcome");
            return notice.TrimEnd().Split("--version ").Last();
        }

        public ValueTask DisposeAsync() => host.DisposeAsync();
    }

    private static async Task HideAndMute(bool longPath)
    {
        await using var n = await OneNotice.Open(longPath); var (f, db, pair, leaf, _) = n;
        var (id, api) = (pair.Id, n.Api);
        Check.Require((await f.Call(2, "ignore", "--pair", id)).Contains("ignore requires --rel"), "Pathless notice action did not explain the refusal");
        async Task<long?> NoticeCount() => ApiExchange.Required<PairInfo>(await api.Call("pair.get", new PairId(id))).Notices;
        await db.Pairs.SetPairErrorAsync(id, nameof(TextKey.FailRootUnbound), default);
        Check.Require(await NoticeCount() == 2, "Pair status must count both the item and the pair-level notice");
        await n.Act(2, "delete", "--version", "unbound");
        await f.Call(0, "ignore", "--pair", id, "--rel", "/" + leaf.Replace("/", "//") + @"\");
        Check.Require(await NoticeCount() == 1, "Hiding an item must not hide the pair-level notice");
        await db.Pairs.SetPairErrorAsync(id, null, default);
        Check.Require((await n.Notices()).Length == 0 && n.Due() &&
            (await f.Call(0, "notices", "ignored", "--pair", id)).Contains("notices restore"), "Hide stopped retry or lost the restorable notice");
        await n.Act(0, "restore");
        Check.Require((await n.Notices()).Contains("notices exclude"), "Restore did not show the notice");
        const string message = "interrupted τ\tpart\nnext";
        await n.Fail(nameof(TextKey.DownloadIncomplete) + "\t" + message);
        var download = ApiExchange.Required<Page<ItemInfo>>(await api.Call("item.list",new ItemList(id,ItemList.Notices))).Items.Single();
        Check.Require(download.Detail==message && download.Text==Render.Reason(pair,nameof(TextKey.DownloadIncomplete),leaf) &&
            !(await n.Notices()).Contains(message), "Download detail escaped into the list or CLI");
        var owed = db.Pairs.RepairOwed(id);
        await n.Act(0,"mute");
        await n.Fail(nameof(TextKey.FailLocalInUse));
        Check.Require(await NoticeCount()==0 && n.Due() && db.Pairs.RepairOwed(id)==owed && db.Pairs.Find(id)!.Rules.Exclusions.Count==0 &&
            db.Pairs.VisibleNotice(id,leaf)==null && db.Pairs.Find(id,PathNames.Key(leaf))?.LastError==nameof(TextKey.FailLocalInUse),"Mute affected sync or a new issue escaped it");
        await n.Act(0,"restore");
        Check.Require(await NoticeCount()==1,"Restore did not reveal the current issue");
        await n.Act(0,"mute");
        await db.Base.RecordAsync(id,[new(n.Item,RecordKind.Synced,n.Item.Local,null,null,null,0)],default);
        Check.Require(await NoticeCount()==0 && (await f.Call(0,"notices","ignored","--pair",id)).Contains("Always ignored"),"Success removed the preference");
        await n.Fail(nameof(TextKey.FailLocalInUse));
        Check.Require(await NoticeCount()==0,"New issue after recovery escaped mute");
        await n.Act(0,"restore");
    }

    // Exclude clears the rule root's old notice; the row is not eligible until the folder's own first sync has scanned it again.
    private static async Task ExcludeAndInclude(bool longPath)
    {
        await using var n = await OneNotice.Open(longPath); var (f, db, pair, leaf, _) = n;
        var id = pair.Id;
        await n.Act(0, "exclude");
        // Exclude clears the rule root's old notice; the row is never eligible.
        Check.Require(!n.Due() && !(await n.Notices()).Contains(leaf), "Excluded root kept its old notice or stayed eligible");
        await f.Call(0, "pairs", "include", "--pair", id, "--rel", leaf);
        // The folder's own first sync holds the row until that range has been scanned, then the row is due again.
        Check.Require(!n.Due(), "A row ran before its range was scanned");
        await db.Pairs.MarkScannedAsync(id, db.Pairs.Find(id)!.Rules.FirstSyncs.Single(r => r.Path == leaf), default);
        Check.Require(n.Due(), "Include did not restore eligibility");
    }

    private static async Task UnboundRefusal(bool longPath)
    {
        await using var n = await OneNotice.Open(longPath); var (f, db, pair, leaf, _) = n;
        var id = pair.Id;
        await n.Fail(nameof(TextKey.RecycleUnavailable));
        await n.RequireRetryOnly("Unbound refusal offered permanent deletion");
        await n.Act(2, "delete", "--version", "unbound");
        var oldToken = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("old metadata"u8));
        await n.Fail(nameof(TextKey.RecycleUnavailable) + "\t" + oldToken, long.MaxValue);
        Check.Require(!(await n.Notices()).Contains("notices delete"), "Metadata-only confirmation must require Retry");
        await n.Act(2, "delete", "--version", oldToken);
        await n.Probe.BeforeFirstTurn(f, id, () => f.Call(0, "retry", "--pair", id, "--rel", leaf));
        Check.Require(DueBatch.Read(db, id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, default).Batch.Rows.Single().Path == leaf, "Retry did not make the legacy refusal due");
    }

    // A confirmation deletes only the bytes, pair and refusal it was shown for.
    private static async Task StaleConfirmation(bool longPath)
    {
        await using var n = await OneNotice.Open(longPath); var (_, db, pair, leaf, path) = n;
        var id = pair.Id;
        var version = await n.Refusal();
        // Change the pair after verifying the bytes but before the transaction acts.
        using (var hash = new SyncShark.Dropbox.ContentHash()) {
            var refused = false;
            try {
                await RecycleRefusal.Delete(pair, n.Item, version, hash, async discard => {
                    await db.Pairs.SetPairErrorAsync(id, nameof(TextKey.FailRootUnbound), default);
                    await db.Pairs.WithVisibleNoticeAsync(id, leaf, discard, default);
                }, default);
            } catch (InvalidDataException e) when (e.Message == Text.Get(TextKey.NoticeDeleteRefused, (TextArg.Path, leaf))) { refused = true; }
            Check.Require(refused && File.Exists(path), "Confirmation ignored a pair change during verification");
            await db.Pairs.SetPairErrorAsync(id, null, default);
        }
        var mtime = File.GetLastWriteTimeUtc(path);
        await File.WriteAllTextAsync(path, "modified");
        File.SetLastWriteTimeUtc(path, mtime);
        Check.Require(n.Item.Local == LocalStat.Read(path), "Fixture must preserve observed metadata");
        await n.Act(2, "delete", "--version", version);
        Check.Require(await File.ReadAllTextAsync(path) == "modified", "An old confirmation discarded changed bytes");
        await File.WriteAllTextAsync(path, "replacement bytes");
        await n.Act(2, "delete", "--version", version); // Disk moved ahead of observation.
        await n.Observe();
        await n.Act(2, "delete", "--version", version); // Now both the store and disk describe the replacement.
        await n.RequireRetryOnly("Stale refusal still offered permanent deletion");
        var next = await n.Refusal();
        await n.Act(2, "delete", "--version", version); // The previous notice cannot confirm a new refusal.
        Check.Require(await File.ReadAllTextAsync(path) == "replacement bytes", "A stale notice removed the replacement");
        await n.Act(0, "mute");
        await n.Act(2, "delete", "--version", next); // A screen from before the item was always ignored.
        Check.Require(File.Exists(path), "An always-ignored item was deleted from an old screen");
        await n.Act(0, "restore");
        if (longPath) File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
        await n.Act(0, "delete", "--version", next);
        Check.Require(!File.Exists(path), "Verified refusal did not remove the PC copy");
    }

    // The pair is paused throughout: like the other notice actions, this one works on it.
    private static async Task KeptVersion(bool longPath)
    {
        await using var n = await OneNotice.Open(longPath); var (f, db, pair, leaf, path) = n;
        const string won = nameof(TextKey.InfoNewestRemoteWon);
        async Task<string> Conflict(string kept, bool named = true, string reason = won)
        {
            await File.WriteAllTextAsync(path, kept); await n.Observe();
            var entry = (await f.Host.LocalFiles.Recycle(pair, leaf, n.Item.Local!, default))!.Value.Entry;
            await File.WriteAllTextAsync(path, "Dropbox " + pair.Id); await n.Observe();
            await db.Observed.ApplyRemoteAsync(pair.Id, [new(leaf, new(false, "remote", "r1", "hash", 1, 1))], null, default);
            var row = db.Pairs.Find(pair.Id, PathNames.Key(leaf))!;
            await db.Base.RecordAsync(pair.Id, [new(row, RecordKind.Synced, row.Local, row.Remote, null, SavedNotice.Of(reason, named ? entry : null), 0)], default);
            return entry;
        }
        async Task<ItemInfo> Listed(string view = ItemList.Notices) => ApiExchange.Required<Page<ItemInfo>>(await n.Api.Call("item.list", new ItemList(pair.Id, view))).Items.Single();

        await Conflict("old", named: false);
        Check.Require(!(await Listed()).Actions!.Contains(NoticeOffer.UseThisVersion), "A notice from before entries were named offers its version");
        await n.Act(2, "use-this-version");
        Check.Require(await File.ReadAllTextAsync(path) == "Dropbox " + pair.Id, "A notice without an entry changed its file");

        var entry = await Conflict("mine");
        var shown = await Listed();
        Check.Require(shown.Actions!.SequenceEqual([NoticeOffer.UseThisVersion, NoticeOffer.Ignore, NoticeOffer.Mute]) && shown.Text == Render.Reason(pair, won, leaf) &&
            !System.Text.Json.JsonSerializer.Serialize(shown).Contains(entry, StringComparison.Ordinal) && !(await n.Notices()).Contains(entry, StringComparison.Ordinal),
            "The kept version is not offered, or its entry is shown");
        await f.Call(0, "ignore", "--pair", pair.Id, "--rel", leaf);
        Check.Require(!(await Listed(ItemList.Ignored)).Actions!.Contains(NoticeOffer.UseThisVersion), "A hidden notice offers its version");
        await n.Act(2, "use-this-version");
        await n.Act(0, "restore");
        await n.Act(0, "use-this-version");
        Check.Require(await File.ReadAllTextAsync(path) == "mine" && (await n.Notices()).Length == 0 && db.Pairs.RepairOwed(pair.Id) == null, "The version did not come back, its notice stayed, or a Repair is owed");

        // A window from before: another conflict took the place of the one it shows, or the item was always ignored since.
        Task<ApiResult> Shown() => n.Api.Call("item.useThisVersion", new ItemPath(pair.Id, leaf, won));
        await Conflict("mine", reason: nameof(TextKey.InfoTieRemoteWon));
        Check.Require(await Shown() is { Status: ApiResult.Absent } && await File.ReadAllTextAsync(path) == "Dropbox " + pair.Id, "The button of one conflict swapped another one");
        await Conflict("mine");
        await n.Act(0, "mute");
        Check.Require(await Shown() is { Status: ApiResult.Ok } && await File.ReadAllTextAsync(path) == "mine", "The version of an item that is always ignored now did not come back");
        await n.Act(0, "restore");

        await Conflict("mine");
        await File.WriteAllTextAsync(path, "edited since");
        await n.Act(2, "use-this-version");
        Check.Require(await File.ReadAllTextAsync(path) == "edited since" && (await n.Notices()).Length != 0, "A changed file was replaced or lost its notice");

        Directory.Delete(Path.Combine(Convergence.PcUser.Bin, await Conflict("mine")), true);
        var reply = await n.Api.Call("item.useThisVersion", new ItemPath(pair.Id, leaf, won));
        Check.Require(reply is { Status: ApiResult.Refused, Refusal: TextKey.KeptVersionGone } && await File.ReadAllTextAsync(path) == "Dropbox " + pair.Id && (await n.Notices()).Length != 0,
            "A missing entry did not refuse, or changed something");
    }

    // Two notices that differ only in their entry are one reason, and the group offers no version of its own.
    private static async Task KeptVersionsAreOneReason()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var pair = await f.AddPaused("Kept"); const string won = nameof(TextKey.InfoNewestRemoteWon);
        await NoticeRenameChecks.Seed(f.Host.Store!, pair, [("a", won + "\tone", false), ("b", won + "\ttwo", false)]);
        var api = new HostApi(f.Host, f.Commands);
        var group = ApiExchange.Required<Page<ItemInfo>>(await api.Call("item.list", new ItemList(pair.Id, ItemList.Notices, GroupBy: ItemList.ByReason))).Items.Single();
        Check.Require(group is { Code: won, Count: 2 } && group.Actions!.SequenceEqual([NoticeOffer.Ignore]), "The entries split one reason, or its group offers a version");
        var hidden = ApiExchange.Required<NoticeActionResult>(await api.Call("item.setIgnored", new ItemList(pair.Id, ItemList.Notices, GroupBy: ItemList.ByReason, Group: won)));
        Check.Require(hidden.Counts[NoticeActionResult.Done] == 2, "Ignoring the reason left a notice with another entry");
    }

    // Notices as an older version saved them on a synced row; nothing writes the first any more.
    private static async Task SavedByAnOlderVersion()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var id = (await f.AddPaused("Saved")).Id; var db = f.Host.Store!; var device = ClientText.Get(ClientKey.LocalDeviceNoun);
        foreach (var (saved, sentence, brief) in new[] {
            ("InfoTiePcWon", "The timestamps could not establish a newer version. The {0} version was used.", "{0} version kept"),
            (nameof(TextKey.InfoHistoryUnread), "Dropbox history could not be checked. This item was treated as new and synced normally.", "Treated as new") })
        {
            await db.Observed.ApplyLocalAsync(id, [new(saved, new(false, 1, 1, 1))], null, default);
            await db.Observed.ApplyRemoteAsync(id, [new(saved, new(false, "id:" + saved, "r1", "hash", 1, 1))], null, default);
            var row = db.Pairs.Find(id, PathNames.Key(saved))!;
            await db.Base.RecordAsync(id, [new(row, RecordKind.Synced, row.Local, row.Remote, null, saved, 0)], default);
            var shown = ApiExchange.Required<Page<ItemInfo>>(await new HostApi(f.Host, f.Commands).Call("item.list", new ItemList(id, ItemList.Notices))).Items.Single(n => n.Path == saved);
            Check.Require(shown.Text == string.Format(sentence, device) && RunEventText.ShortReason(saved, device) == string.Format(brief, device),
                "A saved notice lost its words: " + shown.Text);
            Check.Require(NoticeKeys.Informs(saved) && !NoticeKeys.NotSynced(saved), "A saved notice no longer only informs: " + saved);
            Check.Require(shown.Actions!.SequenceEqual([NoticeOffer.Ignore, NoticeOffer.Mute]), "A saved notice offers " + string.Join(", ", shown.Actions!));
        }
    }

    private static async Task DeletedFileSettles(bool longPath)
    {
        await using var n = await OneNotice.Open(longPath); var (f, _, pair, _, _) = n;
        await n.Act(0, "delete", "--version", await n.Refusal());
        await Resumed(f, pair.Id);
        var remaining = await n.Notices();
        Check.Require(remaining.Length == 0 && !n.Due(), "Normal loop did not settle the deleted file: " + remaining);
    }

    // Only the batch can wake the idle pair: its observations came from neither feed.
    private static async Task BatchRetryWakes()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var id = (await f.AddPaused("A")).Id; var db = f.Host.Store!;
        await Resumed(f, id);
        var repair = f.Host.Progress(id)!.LastRepairEnd;
        // Synced once, so that they keep their notices without a file on the disk.
        await db.Observed.ApplyLocalAsync(id, [new("a", new(false, 1, 1, 1)), new("b", new(false, 2, 1, 1))], null, default);
        await db.Base.RecordAsync(id, [.. new[] { "a", "b" }.Select(name => db.Pairs.Find(id, PathNames.Key(name))!).Select(row => new Recorded(row, RecordKind.Synced, row.Local, null, null, null, 0))], default);
        await db.Observed.ApplyLocalAsync(id, [new("a", LocalFacts.Unread(false)), new("b", LocalFacts.Unread(false))], null, default);
        var retry = new ItemList(id, ItemList.Notices, GroupBy: ItemList.ByReason, Group: nameof(TextKey.FailLocalUnreadable));
        var queued = ApiExchange.Required<NoticeActionResult>(await new HostApi(f.Host, f.Commands).Call("item.retry", retry));
        Check.Require(queued.Counts[NoticeActionResult.Done] == 2, "Retry did not queue both unread rows");
        await HostWaits.Until(f.Host, "both unread rows were tried", () => f.Host.Progress(id)?.Phase == PairPhase.Idle && db.Pairs.VisibleNotice(id, "a")?.Tries > 0 && db.Pairs.VisibleNotice(id, "b")?.Tries > 0);
        Check.Require(f.Host.Progress(id)!.LastRepairEnd == repair, "Batch Retry started a Repair");
    }

    // Resumes the pair, repairs it and waits until it is idle.
    private static async Task Resumed(HostContractChecks.Fixture f, string id)
    {
        await f.Call(0, "resume"); await f.Call(0, "repair", "--pair", id);
        await HostWaits.Idle(f.Host, id);
    }

    private static async Task ForbiddenNames()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var pair = await f.AddPaused("A");
        foreach (var name in new[] { "CON", "a:b" }) await ForbiddenName(f, pair, f.Host.Store!, name);
    }
}
