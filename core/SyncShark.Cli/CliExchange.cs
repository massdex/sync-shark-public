using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using static SyncShark.Cli.Shared.CommandKeys;
using static SyncShark.Cli.Shared.CliSyntax;

namespace SyncShark.Cli;

/// <summary>Runs one parsed command on an authenticated pipe: finds the host, sends the command and shows how it ended.</summary>
internal sealed class CliExchange(Stream pipe, CliInvocation cmd, TextWriter output, TextWriter error, CancellationToken ct)
{
    private readonly CliCalls calls = new(pipe, ct);
    private string Key => cmd.CommandKey;
    private bool Acts => !cmd.IsPreview && !IsRead(Key);

    internal async Task<(int? ExitCode, bool ReceivedExit)> Run()
    {
        try
        {
            var host = await Discover();
            if (Key != HostStop && host.State != HostInfo.Ready) return (await NotReady(host), true);
            if (Key == SettingsIgnores && cmd.IsPreview)
            {
                if (host.Settings == null) throw new CallFailed(new(ApiResult.Unavailable, Refusal: TextKey.StatusUnavailable));
                foreach (var rule in host.Settings.Ignores) await output.WriteLineAsync(LogLine.EscapeDisplay(IgnoreRule.Format(rule)));
                return (SuccessExitCode, true);
            }
            return (await RunReady(), true);
        }
        catch (CallFailed failure) { return await WriteFailure(failure.Result); }
        catch (InvalidDataException e)
        {
            if (Acts) LogFiles.Result(Key, ApiResult.Invalid);
            await error.WriteLineAsync(LogLine.EscapeDisplay(e.Message));
            return (UsageExitCode, true);
        }
    }

    private async Task<HostInfo> Discover()
    {
        while (true)
        {
            var host = CliCalls.Value<HostInfo>(await calls.Call(Status, new Empty()));
            if (host.Version != ApiWire.Version || string.IsNullOrEmpty(host.Instance))
            {
                if (Acts) LogFiles.Result(Key, ApiResult.Unavailable);
                throw new CallFailed(new(ApiResult.Unavailable, Refusal: TextKey.StatusUnavailable));
            }
            calls.Instance = host.Instance;
            if (host.State != HostInfo.Starting || host.Reason != null || Key == HostStop) return host;
            await calls.Call(HostWatch, new Watch(host.Generation));
        }
    }

    private async Task<int> NotReady(HostInfo host)
    {
        if (Acts) LogFiles.Result(Key, ApiResult.NotReady);
        await (Key == Status ? output : error).WriteLineAsync(host.Reason ?? host.State);
        return Key == Status && host.Reason != null ? SuccessExitCode : TransientExitCode;
    }

    // One function: the one place that picks how a ready command runs. A command that is previewed first acts on that answer, and each way ends in one exit code.
    private async Task<int> RunReady()
    {
        if (Key == HostStart)
        {
            LogFiles.Result(Key, ApiResult.Ok);
            return SuccessExitCode;
        }
        if (Key == Activity)
        {
            await ActivityCommand.RunAsync(calls, cmd, output, ct);
            return SuccessExitCode;
        }
        if (IsRead(Key))
        {
            await new CliLists(calls, cmd, output, ct).Write();
            return SuccessExitCode;
        }
        var notices = new NoticeCommands(calls, cmd, output, error);
        ItemInfo? notice = null;
        if (Key is NoticesRename or NoticesExclude or RestoreNotice && (notice = await notices.Find()) == null)
        {
            LogFiles.Result(Key, ApiResult.Absent);
            return UsageExitCode;
        }
        switch (Key)
        {
            case NoticesRename or NoticesRenameAll: return await notices.Rename(notice);
            case NoticesExclude or NoticesKeepDropboxAll: return await notices.Exclude(notice);
            case RetryAll or IgnoreAll or RestoreAll: return await notices.EachListed();
        }
        var request = CliRequest.Of(cmd, notice);
        if (request is IFileSelection selection)
        {
            await SendSelection(selection);
            return SuccessExitCode;
        }
        if (Key == PairsExclude) // Told before anything changes, as the clients do.
            foreach (var row in (await Preview<FolderStates>(((SetExclusion)request) with { Preview = true })).Rows)
            {
                if (row.Waiting() is { } waiting) await output.WriteLineAsync(LogLine.EscapeDisplay(waiting));
                if (!row.SyncsFirst()) continue;
                await output.WriteLineAsync(Text.Get(TextKey.FolderSyncsFirst));
                await output.WriteLineAsync(Text.Get(TextKey.FolderLeaveUnchanged));
            }
        if (request is BackupRestore copy) // The host reads the file for the list only, and applies the list.
            request = new BackupRestore(Listed: await Preview<RestoreList>(copy), Pair: cmd.Value(OptionKeys.Pair), Local: cmd.Value(OptionKeys.Local));
        var result = await calls.Call(Key, request, Key == Repair ? Progress : null);
        await RenderResult(result);
        return result.Status is ApiResult.Failed or ApiResult.Partial ? TransientExitCode : SuccessExitCode;
    }

    // The host logs no preview, so one that ends the command here is logged as its result. A lost answer is logged where the exit is decided.
    private async Task<T> Preview<T>(object request)
    {
        try { return CliCalls.Value<T>(await calls.Call(Key, request)); }
        catch (CallFailed failure) when (failure.Result.Status != ApiResult.Unknown)
        {
            LogFiles.Result(Key, failure.Result.Status);
            throw;
        }
    }

    private async Task SendSelection(IFileSelection selection)
    {
        LogFiles.Start(Key);
        int done = 0, failed = 0, unknown = 0, cancelled = 0;
        string? first = null;
        var result = await calls.Stream(Key, selection, page => {
            var item = page.Deserialize<ItemOutcome>(ApiExchange.Reply) ?? throw new JsonException();
            if (!item.IsOk()) first ??= item.Reason ?? Text.Get(item.Status == ApiResult.Cancelled ? TextKey.HumanStopped : TextKey.RequestFailed);
            switch (item.Status)
            {
                case ApiResult.Ok: done++; break;
                case ApiResult.Cancelled: cancelled++; break;
                case ApiResult.Failed: failed++; break;
                default: unknown++; break;
            }
            return output.WriteLineAsync(page.GetRawText());
        });
        LogFiles.Summary(Key, done, failed, result.IsOk() ? null : result.Status, unknown, cancelled);
        if (result.Status == ApiResult.Partial && first != null)
            result = result with { Reason = Text.Get(TextKey.NoticeGroupNotDone,
                (TextArg.Count, CommandText.Count(failed + unknown + cancelled)), (TextArg.Reason, first)) };
        if (!result.IsOk()) throw new CallFailed(result);
    }

    private async Task<(int? ExitCode, bool ReceivedExit)> WriteFailure(ApiResult result)
    {
        var received = result.Status != ApiResult.Unknown;
        if (Key == DropboxApi)
        {
            await WriteDropboxFailure(result);
            return (result.Status is ApiResult.Invalid or ApiResult.Absent or ApiResult.Refused ? UsageExitCode : TransientExitCode, received);
        }
        if (result is { Status: ApiResult.Choice, Reason: { } question })
        {
            foreach (var line in question.Split(Environment.NewLine)) await error.WriteLineAsync(LogLine.EscapeDisplay(line));
            await error.WriteLineAsync(Text.Get(TextKey.OnlineOnlyDownloadOption));
            return (UsageExitCode, received);
        }
        // An ended Repair member has already shown its own last line.
        if (!(Key == Repair && result.Reason == RepairPair.MemberEnded)) await error.WriteLineAsync(Refusal(result));
        var usage = result.Status is ApiResult.Invalid or ApiResult.Conflict or ApiResult.Refused or ApiResult.Absent
            || result.Status == ApiResult.Stale && Key == DeleteNotice;
        return (usage ? UsageExitCode : TransientExitCode, received);
    }

    private async Task WriteDropboxFailure(ApiResult result)
    {
        if (result.Value is JsonElement evidence) await error.WriteLineAsync(evidence.GetRawText());
        if (result.Status is ApiResult.Unknown or ApiResult.Unrepresentable) await error.WriteLineAsync(Text.Get(TextKey.DropboxVerify));
        else if (result.Value == null || result.Refusal != null) await error.WriteLineAsync(Refusal(result));
    }

    // A name in a refusal may hold a line break or a character that controls the display.
    private string Refusal(ApiResult result) => LogLine.EscapeDisplay(result.ShownReason() ?? Reason(result.Status));

    private string Reason(string status)
    {
        string Rel(bool allowDriveName = false) => PathNames.NormalizeCommandPath(cmd.Value(OptionKeys.Rel)!, allowDriveName);
        return (status, Key) switch
        {
            (ApiResult.Unknown, _) => Text.Get(TextKey.CliOutcomeUnknown),
            (ApiResult.NotReady, _) => Text.Get(TextKey.RequestFailed),
            (ApiResult.Stale, DeleteNotice) => Text.Get(TextKey.NoticeDeleteRefused, (TextArg.Path, Rel())),
            (ApiResult.Absent, Retry or UseThisVersion or ChooseDevice or ChooseDropbox or Ignore or MuteNotice or RestoreNotice) =>
                Text.Get(TextKey.ItemNotFound, (TextArg.Path, Rel(allowDriveName: Key is MuteNotice or RestoreNotice))),
            (ApiResult.Absent, _) when cmd.Value(OptionKeys.Pair) is { } id => Text.Get(TextKey.PairUnknown, (TextArg.Pair, id)),
            _ => status
        };
    }

    private async Task RenderResult(ApiResult result)
    {
        var line = Key switch
        {
            DropboxApi => JsonSerializer.Serialize(result.Value, ApiWire.Json),
            BinEmpty when !cmd.Flag(OptionKeys.Confirm) => Effect(Key),
            FoldersCreate or SettingsSave => LogLine.EscapeDisplay(CliCalls.Value<string>(result)),
            FoldersCreateLocal => LogLine.EscapeDisplay(Path.Combine(cmd.Value(OptionKeys.Local)!, cmd.Value(OptionKeys.Name)!)),
            AccountsConnect => CliCalls.Value<AccountId>(result).Id,
            PairsAdd => LogLine.EscapeDisplay(CommandText.Pair(CliCalls.Value<PairDef>(result))),
            PairsRemove => result.ShownReason() ?? CommandText.Removed(CliCalls.Value<Removal>(result).Effect, cmd.Value(OptionKeys.Pair)!),
            MakeOnlineOnly or KeepOnThisPc => Text.Get(TextKey.OnlineOnlyMarked),
            _ => null
        };
        if (line != null) await output.WriteLineAsync(line);
        if (Key == Repair) await Progress(CliCalls.Value<RunEvent>(result));
        if (Key == SettingsRestore)
            foreach (var row in CliCalls.Value<Page<RestoreRow>>(result).Items)
                await output.WriteLineAsync(LogLine.EscapeDisplay(string.Join(' ', new[] { row.Pair, row.Text }.OfType<string>())));
    }

    private Task Progress(RunEvent? item) => output.WriteLineAsync((item is { } known
        ? LogText.Format(known)
        : Text.Get(TextKey.StatusStillWorking, (TextArg.Name, Text.Get(TextKey.StageRepair)))).AsMemory(), ct);
}
