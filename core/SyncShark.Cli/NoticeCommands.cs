using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using static SyncShark.Cli.Shared.CommandKeys;
using static SyncShark.Cli.Shared.CliSyntax;

namespace SyncShark.Cli;

/// <summary>The commands that act on listed notices: one named by its path, or a group. Each shows what it will do and returns its exit code.</summary>
internal sealed class NoticeCommands(CliCalls calls, CliInvocation cmd, TextWriter output, TextWriter error)
{
    private const string Names = nameof(TextKey.FailNameForbidden);
    private string Key => cmd.CommandKey;
    private string Id => cmd.Value(OptionKeys.Pair)!;

    // A notice named by its path: its stored path and reason come from its listing, so the host acts on it only while it still holds that notice.
    internal async Task<ItemInfo?> Find()
    {
        var rel = cmd.Value(OptionKeys.Rel)!;
        string relative;
        try { relative = PathNames.NormalizeCommandPath(rel, allowDriveName: true); }
        catch (ArgumentException e)
        {
            await Fail(e.Message);
            return null;
        }
        var key = PathNames.Key(relative);
        var view = Key == RestoreNotice ? ItemList.Ignored : ItemList.Notices;
        await foreach (var item in calls.Pages<ItemInfo>(Notices, after => new ItemList(Id, view, after, Search: relative)))
            if (item.Path is { } path && PathNames.Key(path) == key) return item;
        await Fail(Text.Get(TextKey.ItemNotFound, (TextArg.Path, rel)));
        return null;
    }

    // One notice (with --name when given), or a group: the names notices, or those of --character, matching --search; --swap gives the
    // replacement, of --character only when one is given, for one notice as for a group. The whole set is previewed and shown; one notice,
    // or a group with --confirm, is then renamed as previewed in one confirm.
    internal Task<int> Rename(ItemInfo? notice) => Logged(async confirmed => {
        var character = cmd.Value(OptionKeys.Character);
        var swap = cmd.Value(OptionKeys.Swap);
        var part = swap == null ? null : character;
        var asked = notice is { } one
            ? new ItemRename(Id, [new(one.Path!, one.Code!, NewName: cmd.Value(OptionKeys.Name))], true, Part: part, Replacement: swap)
            : new ItemRename(Id, [], true, GroupBy(character), character ?? Names, part, swap, cmd.Value(OptionKeys.Search));
        var preview = CliCalls.Value<Page<RenameLine>>(await calls.Call(Key, asked));
        if (preview.Next != null) return await Refuse(TextKey.NoticeGroupTooMany, UsageExitCode);
        var lines = preview.Items.Where(l => l.Target != null).ToArray(); // A line with no target is a notice that has cleared.
        foreach (var l in lines)
            await output.WriteLineAsync(LogLine.EscapeDisplay(l.Outcome is { } word
                ? Text.Get(TextKey.NoticeNotRenamed, (TextArg.Path, l.Target!), (TextArg.Reason, CommandText.Outcome(word)))
                : Text.Get(TextKey.NoticeRenameLine, (TextArg.Path, l.Target!), (TextArg.Value, l.NewName!))));
        if (lines.Length == 0) return await Refuse(TextKey.NoticeRenameNone, TransientExitCode);
        var admitted = lines.Where(l => l.Outcome == null).ToArray();
        if (admitted.Length == 0) return TransientExitCode;
        if (notice == null && !cmd.Flag(OptionKeys.Confirm)) return await Show(TextKey.NoticeRenameConfirm, admitted.Length);
        var done = CliCalls.Value<NoticeActionResult>(await calls.Call(Key, new ItemRename(Id, admitted)));
        confirmed(done);
        await Show(TextKey.NoticeRenamedCount, done.Counts.GetValueOrDefault(NoticeActionResult.Done));
        if (done.FirstNotDone is not { } first) return SuccessExitCode;
        await error.WriteLineAsync(Text.Get(TextKey.NoticeRenameNotDone, (TextArg.Reason, CommandText.Outcome(first))));
        return TransientExitCode;
    });

    // The Save as the clients send it: a Preview of the notice's stored path and reason, or of a group (the names notices, or those of
    // --character, matching --search, kept only in Dropbox), then a Confirm with the outcomes the preview showed; the host plans each row
    // only while its item still holds that notice. One notice is saved at once; a group is listed, and saved only with --confirm.
    internal Task<int> Exclude(ItemInfo? notice) => Logged(async confirmed => {
        var character = cmd.Value(OptionKeys.Character);
        var reason = notice?.Code ?? Names;
        var state = notice == null ? FolderStateChange.DropboxOnly : cmd.Value(OptionKeys.Keep) ?? FolderStateChange.NotSynced;
        var asked = notice is { } one
            ? new SetExclusion(Id, [new(one.Path!, state, Notice: reason)], true)
            : new SetExclusion(Id, [], true, GroupBy(character), character ?? Names, state, cmd.Value(OptionKeys.Search));
        var preview = CliCalls.Value<Page<FolderStateOutcome>>(await calls.Call(Key, asked));
        if (preview.Next != null) return await Refuse(TextKey.NoticeGroupTooMany, UsageExitCode);
        if (notice == null)
        {
            foreach (var o in preview.Items)
                await output.WriteLineAsync(LogLine.EscapeDisplay(CommandText.Refusal(o.Outcome) is { } why
                    ? Text.Get(TextKey.NoticeNotDone, (TextArg.Path, o.Path), (TextArg.Reason, why))
                    : o.Path));
            if (preview.Items.Count == 0) return await Refuse(TextKey.NoticeGroupNone, TransientExitCode);
            if (!cmd.Flag(OptionKeys.Confirm)) return await Show(TextKey.NoticeKeepDropboxAllConfirm, preview.Items.Count);
        }
        FolderStateChange[] rows = [.. preview.Items.Select(o => new FolderStateChange(o.Path, state, Notice: reason, Outcome: o.Outcome))];
        var done = CliCalls.Value<NoticeActionResult>(await calls.Call(Key, new SetExclusion(Id, rows)));
        confirmed(done);
        var finished = done.Counts.GetValueOrDefault(NoticeActionResult.Done);
        if (notice == null) await Show(TextKey.NoticeGroupDone, finished);
        if (done.FirstNotDone is not { } word) return SuccessExitCode;
        var because = (TextArg.Reason, CommandText.Outcome(word));
        await Fail(notice == null
            ? Text.Get(TextKey.NoticeGroupNotDone, (TextArg.Count, CommandText.Count(done.Counts.Values.Sum() - finished)), because)
            : Text.Get(TextKey.NoticeNotDone, (TextArg.Path, notice.Path!), because));
        return TransientExitCode;
    });

    // Retry, hide or show again every listed notice that offers the action and matches --search. Without --confirm, only lists them.
    internal async Task<int> EachListed()
    {
        var (action, confirm) = Key switch
        {
            RetryAll => (NoticeOffer.Retry, TextKey.NoticeRetryAllConfirm),
            RestoreAll => (NoticeOffer.Restore, TextKey.NoticeRestoreAllConfirm),
            _ => (NoticeOffer.Ignore, TextKey.NoticeIgnoreAllConfirm)
        };
        if (cmd.Flag(OptionKeys.Confirm)) return await ActOnEach(action);
        // The host refuses a confirmed Retry itself; the preview says so instead of listing what would be refused.
        if (Key == RetryAll && CliCalls.Value<PairInfo>(await calls.Call(PairsExclusions, new PairId(Id, DefinitionOnly: true))).RetryRefusal() is { } why)
        {
            await Fail(why);
            return UsageExitCode;
        }
        int count = 0;
        await foreach (var item in Offering(action))
        {
            count++;
            await output.WriteLineAsync(LogLine.EscapeDisplay(item.Path!));
        }
        return count == 0 ? await Refuse(TextKey.NoticeGroupNone, TransientExitCode) : await Show(confirm, count);
    }

    // One call per notice, as the clients do over a filtered set; its listed path and reason go with the call, so a notice that changed
    // meanwhile is left alone.
    private async Task<int> ActOnEach(string action)
    {
        int count = 0, failed = 0, completed = 0;
        string? first = null, stop = null;
        LogFiles.Start(Key);
        try
        {
            await foreach (var item in Offering(action))
            {
                count++;
                try
                {
                    await calls.Call(Key, Key == RetryAll ? new ItemPath(Id, item.Path!, item.Code) : new SetIgnored(Id, item.Path!, Key != RestoreAll, item.Code));
                    completed++;
                }
                catch (CallFailed e)
                {
                    failed++;
                    stop ??= e.Result.Status;
                    first ??= e.Result.ShownReason() ?? Text.Get(TextKey.ItemNotFound, (TextArg.Path, item.Path!));
                }
            }
        }
        catch
        {
            stop = ApiResult.Unknown;
            throw;
        }
        finally { LogFiles.Summary(Key, completed, failed, stop, count - completed - failed); }
        if (count == 0) return await Refuse(TextKey.NoticeGroupNone, TransientExitCode);
        await Show(TextKey.NoticeGroupDone, count - failed);
        if (first == null) return SuccessExitCode;
        await Fail(Text.Get(TextKey.NoticeGroupNotDone, (TextArg.Count, CommandText.Count(failed)), (TextArg.Reason, first)));
        return TransientExitCode;
    }

    private async IAsyncEnumerable<ItemInfo> Offering(string action)
    {
        bool hidden = Key == RestoreAll;
        var view = hidden ? ItemList.Ignored : ItemList.Notices;
        await foreach (var item in calls.Pages<ItemInfo>(Notices, after => new ItemList(Id, view, after, Search: cmd.Value(OptionKeys.Search))))
            if (NoticeOffer.Row(item, hidden, action)) yield return item;
    }

    // The start and the totals of a confirmed action go to the process log, also when it stops part way.
    private async Task<int> Logged(Func<Action<NoticeActionResult>, Task<int>> act)
    {
        if (cmd.IsPreview) return await act(_ => { });
        NoticeActionResult? confirmed = null;
        LogFiles.Start(Key);
        try { return await act(result => confirmed = result); }
        finally
        {
            var done = confirmed?.Counts.GetValueOrDefault(NoticeActionResult.Done) ?? 0;
            var all = confirmed?.Counts.Values.Sum() ?? 0;
            LogFiles.Summary(Key, done, all - done, confirmed == null ? LogFiles.Stopped : confirmed.FirstNotDone);
        }
    }

    private static string GroupBy(string? character) => character == null ? ItemList.ByReason : ItemList.ByCharacter;

    private async Task<int> Show(TextKey text, long count)
    {
        await output.WriteLineAsync(Text.Get(text, (TextArg.Count, CommandText.Count(count))));
        return SuccessExitCode;
    }

    // A name in a refusal may hold a line break or a character that controls the display.
    private Task Fail(string line) => error.WriteLineAsync(LogLine.EscapeDisplay(line));

    private async Task<int> Refuse(TextKey reason, int exitCode)
    {
        await error.WriteLineAsync(Text.Get(reason));
        return exitCode;
    }
}
