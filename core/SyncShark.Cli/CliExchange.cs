using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using static SyncShark.Cli.Shared.CommandKeys;
using static SyncShark.Cli.Shared.CliSyntax;

namespace SyncShark.Cli;

/// <summary>One parsed CLI invocation on an authenticated pipe, pinned to its discovered host.</summary>
internal sealed partial class CliExchange(Stream pipe, CliInvocation cmd, TextWriter output, TextWriter error, CancellationToken ct)
{
    private string? instance;
    private ItemInfo? notice;
    private NoticeActionResult? confirmed;
    private string Key => cmd.CommandKey;
    private string Id => cmd.Value(OptionKeys.Pair)!;
    private string Rel => cmd.Value(OptionKeys.Rel)!;
    private const string Names = nameof(TextKey.FailNameForbidden);
    private static T Value<T>(ApiResult r) => r.Value is JsonElement value && value.Deserialize<T>(ApiExchange.Reply) is {} item ? item : throw new JsonException();
    private sealed class Unsuccessful(ApiResult result) : Exception { public ApiResult Result => result; }
    private async Task<ApiResult> Call(string key, object input, Func<RunEvent?,Task>? progress = null) {
        var r = await ApiExchange.Send(pipe, Method(key), input, instance, ct, progress == null ? null : frame => progress(frame.Deserialize<RunEvent?>(ApiExchange.Reply)));
        if (!r.IsOk() && !(key == PairsRemove && r.Status == ApiResult.Choice) && !(key == Repair && r.Status == ApiResult.Failed && r.Value is JsonElement)) throw new Unsuccessful(r);
        return r;
    }
    private async Task<HostInfo> Discover() {
        while (true) {
            var host = Value<HostInfo>(await Call(Status,new Empty()));
            if (host.Version != ApiWire.Version || string.IsNullOrEmpty(host.Instance)) throw new InvalidDataException(nameof(host.Version));
            instance = host.Instance;
            if (host.State != HostInfo.Starting || Key == HostStop) return host;
            await Call(HostWatch,new Watch(host.Generation));
        }
    }
    internal async Task<(int? ExitCode,bool ReceivedExit)> Run() {
        try {
            var host = await Discover();
            if (Key != HostStop && host.State != HostInfo.Ready) {
                if (!cmd.IsPreview && !IsRead(Key)) LogFiles.Result(Key,ApiResult.NotReady);
                await (Key == Status ? output : error).WriteLineAsync(host.Reason ?? host.State);
                return (Key == Status && host.Reason != null ? SuccessExitCode : TransientExitCode,true);
            }
            if (Key == HostStart) { LogFiles.Result(Key,ApiResult.Ok); return (SuccessExitCode,true); }
            if (IsRead(Key)) { await Read(); return (SuccessExitCode,true); }
            if (Key is NoticesRename or NoticesExclude or RestoreNotice && (notice = await FindNotice()) == null) { LogFiles.Result(Key,ApiResult.Absent); return (UsageExitCode,true); }
            if (Key is NoticesRename or NoticesRenameAll or NoticesExclude or NoticesKeepDropboxAll) {
                if (!cmd.IsPreview) LogFiles.Start(Key);
                try { return (Key is NoticesRename or NoticesRenameAll ? await Rename() : await Exclude(),true); }
                finally {
                    if (!cmd.IsPreview) {
                        var done = confirmed?.Counts.GetValueOrDefault(NoticeActionResult.Done) ?? 0;
                        LogFiles.Summary(Key,done,(confirmed?.Counts.Values.Sum() ?? 0)-done,confirmed == null ? LogFiles.Stopped : confirmed.FirstNotDone);
                    }
                }
            }
            if (Key is RetryAll or IgnoreAll or RestoreAll) return (await Group(),true);
            var input=Input();
            if (input is IFileSelection selection) {
                await SendSelection(selection);
                return (SuccessExitCode,true);
            }
            var r = await Call(Key,input,Key == Repair ? Progress : null);
            await RenderResult(r);
            return (r.Status == ApiResult.Failed ? TransientExitCode : SuccessExitCode,true);
        } catch (Unsuccessful failure) {
            return await WriteFailure(failure.Result);
        } catch (InvalidDataException e) { if (!cmd.IsPreview && !IsRead(Key)) LogFiles.Result(Key,ApiResult.Invalid); await error.WriteLineAsync(e.Message); return (UsageExitCode,true); }
    }

    private async Task<(int? ExitCode,bool ReceivedExit)> WriteFailure(ApiResult r) {
        if (Key == DropboxApi) {
            if (r.Value is JsonElement evidence) await error.WriteLineAsync(evidence.GetRawText());
            if (r.Status is ApiResult.Unknown or ApiResult.Unrepresentable) await error.WriteLineAsync(Text.Get(TextKey.DropboxVerify));
            else if (r.Value == null || r.Refusal != null) await error.WriteLineAsync(r.ShownReason() ?? r.Status);
            return (r.Status is ApiResult.Invalid or ApiResult.Absent or ApiResult.Refused ? UsageExitCode : TransientExitCode, r.Status != ApiResult.Unknown);
        }
        var reason = r.ShownReason() ?? (r.Status,Key) switch {
            (ApiResult.Stale,CommandKeys.DeleteNotice) => Text.Get(TextKey.NoticeDeleteRefused,(TextArg.Path,PathNames.NormalizeCommandPath(Rel))),
            (ApiResult.Absent,Retry or Ignore or MuteNotice or RestoreNotice) => Text.Get(TextKey.ItemNotFound,(TextArg.Path,PathNames.NormalizeCommandPath(Rel,allowDriveName:Key is MuteNotice or RestoreNotice))),
            (ApiResult.Absent,_) when Id != null => Text.Get(TextKey.PairUnknown,(TextArg.Pair,Id)), _ => r.Status };
        if (!(Key == Repair && r.Reason == RepairPair.MemberEnded)) await error.WriteLineAsync(reason);
        return (r.Status is ApiResult.Invalid or ApiResult.Conflict or ApiResult.Refused or ApiResult.Absent || r.Status == ApiResult.Stale && Key == CommandKeys.DeleteNotice ? UsageExitCode : TransientExitCode,r.Status != ApiResult.Unknown);
    }

    private async Task SendSelection(IFileSelection selection)
    {
        LogFiles.Start(Key);
        int done = 0, failed = 0, unknown = 0, cancelled = 0;
        var result = await ApiExchange.Send(pipe, Method(Key), (object)selection, instance, ct, page => {
            switch (page.GetProperty(ApiWire.Json.PropertyNamingPolicy!.ConvertName(nameof(ItemOutcome.Status))).GetString()) {
                case ApiResult.Ok: done++; break;
                case ApiResult.Cancelled: cancelled++; break;
                case ApiResult.Failed: failed++; break;
                default: unknown++; break;
            }
            return output.WriteLineAsync(page.GetRawText());
        });
        LogFiles.Summary(Key, done, failed, result.IsOk() ? null : result.Status, unknown, cancelled);
        if (!result.IsOk()) throw new Unsuccessful(result);
    }

    private object Input() {
        string V(string option) => cmd.Value(option)!;
        return Key switch {
            DropboxApi => new DropboxCall(V(OptionKeys.Account),V(OptionKeys.Route),cmd.IsPreview,cmd.Value(OptionKeys.Body),cmd.Value(OptionKeys.In),cmd.Value(OptionKeys.Out)),
            BinEmpty => new EmptyBin(Preview: !cmd.Flag(OptionKeys.Confirm)),
            HostStop or AccountsConnect => new Empty(), AccountsDisconnect => new AccountId(V(OptionKeys.Account)),
            PairsAdd => new AddPair(V(OptionKeys.Name),V(OptionKeys.Local),V(OptionKeys.Path),V(OptionKeys.Account),cmd.Value(OptionKeys.FirstSync),cmd.Value(OptionKeys.OneSide)),
            PairsRemove => new RemovePair(Id,cmd.Value(OptionKeys.Choice)), PairsRoot => new AcceptRoots(Id,V(OptionKeys.Choice),cmd.Value(OptionKeys.Differs),cmd.Value(OptionKeys.OneSide)),
            DrivesDisable=>new DriveSet(V(OptionKeys.Account)),
            DrivesEnable=>new DriveSet(V(OptionKeys.Account),new DrivePreference(V(OptionKeys.Letter)[0],V(OptionKeys.Title))),
            FilesDelete => new ItemDelete(V(OptionKeys.Account),[new(V(OptionKeys.Path),V(OptionKeys.ItemId),cmd.Value(OptionKeys.Version))]),
            FilesMove => new ItemMove(V(OptionKeys.Account),[new(new(V(OptionKeys.Path),V(OptionKeys.ItemId)),new(V(OptionKeys.ParentPath),V(OptionKeys.ParentId)),V(OptionKeys.Name))],cmd.Flag(OptionKeys.CopyFile)),
            FilesLink => new ItemLink(V(OptionKeys.Account),[V(OptionKeys.Path)]),
            FilesDownload => new ItemDownload(V(OptionKeys.Account),[new(V(OptionKeys.Path),cmd.Value(OptionKeys.Version))],V(OptionKeys.Local)),
            FilesUpload => new ItemUpload(V(OptionKeys.Account),[new(V(OptionKeys.Local),V(OptionKeys.Path),cmd.Value(OptionKeys.Version))]),
            FilesRestore => new ItemRestore(V(OptionKeys.Account),[new(V(OptionKeys.Path),cmd.Value(OptionKeys.Version))]),
            FoldersCreate => new CreateFolder(V(OptionKeys.Account),V(OptionKeys.Path),V(OptionKeys.Name)),
            FoldersCreateLocal => new CreateLocalFolder(V(OptionKeys.Local),V(OptionKeys.Name)),
            PairsRename => new PairUpdate(Id,Name:V(OptionKeys.Name)),
            PairsExplorerIcon => new PairUpdate(Id,DropboxIcon:V(OptionKeys.Choice)==OptionKeys.DropboxValue),
            PairsNewFiles => new PairUpdate(Id,NewFilesOnlineOnly:V(OptionKeys.Choice)==OptionKeys.OnlineOnlyValue),
            SettingsTheme => new HostSettings(Theme: OptionKeys.Appearance<ThemeMode>(V(OptionKeys.Choice))),
            SettingsStatusIcons => new HostSettings(StatusIcons: OptionKeys.Appearance<StatusIconStyle>(V(OptionKeys.Choice))),
            SettingsBinDays => new HostSettings(RecycleBinTrimDays: int.Parse(V(OptionKeys.Days), System.Globalization.CultureInfo.InvariantCulture)),
            PairsFixNames => new PairUpdate(Id,FixWindowsNames:V(OptionKeys.Choice)), SettingsFixNames => new HostSettings(FixWindowsNames:V(OptionKeys.Choice)==PairUpdate.On),
            PairsAccount => new AcceptRoots(Id,OptionKeys.FirstSyncValue,cmd.Value(OptionKeys.Differs),cmd.Value(OptionKeys.OneSide),V(OptionKeys.Account),V(OptionKeys.Path),cmd.Value(OptionKeys.Local)),
            IgnoresSet => new PairUpdate(Id,Ignores:IgnoreRule.ParseForEdit(V(OptionKeys.Rules)).ToArray()),
            PairsExclude => new SetExclusion(Id,[new(Rel,cmd.Value(OptionKeys.Keep) ?? FolderStateChange.NotSynced)]),
            PairsInclude => new SetExclusion(Id,[new(Rel,FolderStateChange.Synced,cmd.Value(OptionKeys.Differs),cmd.Value(OptionKeys.OneSide))]),
            MakeOnlineOnly or KeepOnThisPc => new Pin(Id,Rel,Key==KeepOnThisPc), Pause or Resume => new SetPaused(Key==Pause,cmd.Value(OptionKeys.Pair),PauseChoice.ResumeAt(cmd.Value(OptionKeys.For))),
            CancelRepair => new PairId(Id),
            Retry => new ItemPath(Id,Rel), Ignore or MuteNotice => new SetIgnored(Id,Rel,Key==Ignore,Mute:Key==MuteNotice),
            RestoreNotice => new SetIgnored(Id,notice!.Path!,false,notice.Code),
            CommandKeys.DeleteNotice => new DeleteRefusedVersion(Id,Rel,V(OptionKeys.Version)), Repair => new RepairPair(Id,cmd.Flag(OptionKeys.ShowFiles)),
            _ => throw new InvalidDataException(Key)
        };
    }
    // A notice named by its path: its stored path and reason come from its listing, so the host acts on it only while it still holds that notice.
    private async Task<ItemInfo?> FindNotice() {
        string relative;
        try { relative = PathNames.NormalizeCommandPath(Rel, allowDriveName: true); }
        catch (ArgumentException e) { await error.WriteLineAsync(e.Message); return null; }
        var key = PathNames.Key(relative);
        await foreach (var item in Pages<ItemInfo>(Notices,a => new ItemList(Id,Key == RestoreNotice ? ItemList.Ignored : ItemList.Notices,a,Search:relative)))
            if (item.Path is {} path && PathNames.Key(path) == key) return item;
        await error.WriteLineAsync(Text.Get(TextKey.ItemNotFound,(TextArg.Path,Rel)));
        return null;
    }
    // One notice (with --name when given), or a group: the names notices, or those of --character, matching --search; --swap gives the
    // replacement, of --character only when one is given, for one notice as for a group. The whole set is previewed and shown; one notice,
    // or a group with --confirm, is then renamed as previewed in one confirm.
    private async Task<int> Rename() {
        var character = cmd.Value(OptionKeys.Character); var swap = cmd.Value(OptionKeys.Swap); var part = swap == null ? null : character;
        var asked = notice is {} one ? new ItemRename(Id,[new(one.Path!,one.Code!,NewName:cmd.Value(OptionKeys.Name))],true,Part:part,Replacement:swap)
            : new ItemRename(Id,[],true,character == null ? ItemList.ByReason : ItemList.ByCharacter,character ?? Names,part,swap,cmd.Value(OptionKeys.Search));
        var preview = Value<Page<RenameLine>>(await Call(Key,asked));
        if (preview.Next != null) { await error.WriteLineAsync(Text.Get(TextKey.NoticeGroupTooMany)); return UsageExitCode; }
        var lines = preview.Items.Where(l => l.Target != null).ToArray(); // A line with no target is a notice that has cleared.
        foreach (var l in lines) await output.WriteLineAsync(l.Outcome is {} word ? Text.Get(TextKey.NoticeNotRenamed,(TextArg.Path,l.Target!),(TextArg.Reason,CommandText.Outcome(word)))
            : Text.Get(TextKey.NoticeRenameLine,(TextArg.Path,l.Target!),(TextArg.Value,l.NewName!)));
        var admitted = lines.Where(l => l.Outcome == null).ToArray();
        if (admitted.Length == 0) { if (lines.Length == 0) await error.WriteLineAsync(Text.Get(TextKey.NoticeRenameNone)); return TransientExitCode; }
        if (notice == null && !cmd.Flag(OptionKeys.Confirm)) {
            await output.WriteLineAsync(Text.Get(TextKey.NoticeRenameConfirm,(TextArg.Count,admitted.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))));
            return SuccessExitCode;
        }
        var done = confirmed = Value<NoticeActionResult>(await Call(Key,new ItemRename(Id,admitted)));
        await output.WriteLineAsync(Text.Get(TextKey.NoticeRenamedCount,(TextArg.Count,done.Counts.GetValueOrDefault(NoticeActionResult.Done).ToString(System.Globalization.CultureInfo.InvariantCulture))));
        if (done.FirstNotDone is not {} first) return SuccessExitCode;
        await error.WriteLineAsync(Text.Get(TextKey.NoticeRenameNotDone,(TextArg.Reason,CommandText.Outcome(first))));
        return TransientExitCode;
    }
    // The Save as the clients send it: a Preview of the notice's stored path and reason, or of a group (the names notices, or those of
    // --character, matching --search, kept only in Dropbox), then a Confirm with the outcomes the preview showed; the host plans each row
    // only while its item still holds that notice. One notice is saved at once; a group is listed, and saved only with --confirm.
    private async Task<int> Exclude() {
        var group = notice == null; var character = cmd.Value(OptionKeys.Character); var reason = notice?.Code ?? Names;
        var state = group ? FolderStateChange.DropboxOnly : cmd.Value(OptionKeys.Keep) ?? FolderStateChange.NotSynced;
        var preview = Value<Page<FolderStateOutcome>>(await Call(Key,group
            ? new SetExclusion(Id,[],true,character == null ? ItemList.ByReason : ItemList.ByCharacter,character ?? Names,state,cmd.Value(OptionKeys.Search))
            : new SetExclusion(Id,[new(notice!.Path!,state,Notice:reason)],true)));
        if (preview.Next != null) { await error.WriteLineAsync(Text.Get(TextKey.NoticeGroupTooMany)); return UsageExitCode; }
        string Count(long n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (group) {
            foreach (var o in preview.Items) await output.WriteLineAsync(CommandText.Refusal(o.Outcome) is {} why ? Text.Get(TextKey.NoticeNotDone,(TextArg.Path,o.Path),(TextArg.Reason,why)) : o.Path);
            if (preview.Items.Count == 0) { await error.WriteLineAsync(Text.Get(TextKey.NoticeGroupNone)); return TransientExitCode; }
            if (!cmd.Flag(OptionKeys.Confirm)) { await output.WriteLineAsync(Text.Get(TextKey.NoticeKeepDropboxAllConfirm,(TextArg.Count,Count(preview.Items.Count)))); return SuccessExitCode; }
        }
        var done = confirmed = Value<NoticeActionResult>(await Call(Key,new SetExclusion(Id,[.. preview.Items.Select(o => new FolderStateChange(o.Path,state,Notice:reason,Outcome:o.Outcome))])));
        var finished = done.Counts.GetValueOrDefault(NoticeActionResult.Done);
        if (group) await output.WriteLineAsync(Text.Get(TextKey.NoticeGroupDone,(TextArg.Count,Count(finished))));
        if (done.FirstNotDone is not {} word) return SuccessExitCode;
        await error.WriteLineAsync(group ? Text.Get(TextKey.NoticeGroupNotDone,(TextArg.Count,Count(done.Counts.Values.Sum() - finished)),(TextArg.Reason,CommandText.Outcome(word)))
            : Text.Get(TextKey.NoticeNotDone,(TextArg.Path,notice!.Path!),(TextArg.Reason,CommandText.Outcome(word))));
        return TransientExitCode;
    }
    // Retry, hide or show again every listed notice that offers the action and matches --search, one call per notice as the clients do over
    // a filtered set; its listed path and reason go with the call, so a notice that changed meanwhile is left alone. Without --confirm, only lists them.
    private async Task<int> Group() {
        bool hidden = Key == RestoreAll, confirm = cmd.Flag(OptionKeys.Confirm);
        var (word,preview) = Key == RetryAll ? (NoticeOffer.Retry,TextKey.NoticeRetryAllConfirm) : hidden ? (NoticeOffer.Restore,TextKey.NoticeRestoreAllConfirm) : (NoticeOffer.Ignore,TextKey.NoticeIgnoreAllConfirm);
        int count = 0, failed = 0, completed = 0; string? first = null, stop = null;
        if (confirm) LogFiles.Start(Key);
        try {
            await foreach (var item in Pages<ItemInfo>(Notices,a => new ItemList(Id,hidden ? ItemList.Ignored : ItemList.Notices,a,Search:cmd.Value(OptionKeys.Search)))) {
                if (!NoticeOffer.Row(item,hidden,word)) continue;
                count++;
                if (!confirm) { await output.WriteLineAsync(item.Path); continue; }
                try { await Call(Key,Key == RetryAll ? new ItemPath(Id,item.Path!,item.Code) : new SetIgnored(Id,item.Path!,!hidden,item.Code)); completed++; }
                catch (Unsuccessful e) { failed++; stop ??= e.Result.Status; first ??= e.Result.ShownReason() ?? Text.Get(TextKey.ItemNotFound,(TextArg.Path,item.Path!)); }
            }
        } catch { stop=ApiResult.Unknown; throw; }
        finally { if (confirm) LogFiles.Summary(Key,completed,failed,stop,count-completed-failed); }
        string Count(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (count == 0) { await error.WriteLineAsync(Text.Get(TextKey.NoticeGroupNone)); return TransientExitCode; }
        if (!confirm) {
            await output.WriteLineAsync(Text.Get(preview,(TextArg.Count,Count(count))));
            return SuccessExitCode;
        }
        await output.WriteLineAsync(Text.Get(TextKey.NoticeGroupDone,(TextArg.Count,Count(count - failed))));
        if (first == null) return SuccessExitCode;
        await error.WriteLineAsync(Text.Get(TextKey.NoticeGroupNotDone,(TextArg.Count,Count(failed)),(TextArg.Reason,first)));
        return TransientExitCode;
    }
    private async Task RenderResult(ApiResult r) {
        switch (Key) {
            case DropboxApi: await output.WriteLineAsync(JsonSerializer.Serialize(r.Value,ApiWire.Json)); break;
            case BinEmpty when !cmd.Flag(OptionKeys.Confirm): await output.WriteLineAsync(CliSyntax.Effect(Key)); break;
            case FoldersCreate: await output.WriteLineAsync(Value<string>(r)); break;
            case FoldersCreateLocal:
                var path = Path.Combine(cmd.Value(OptionKeys.Local)!, cmd.Value(OptionKeys.Name)!);
                await output.WriteLineAsync(path);
                break;
            case AccountsConnect: await output.WriteLineAsync(Value<AccountId>(r).Id); break;
            case PairsAdd: await output.WriteLineAsync(CommandText.Pair(Value<PairDef>(r))); break;
            case PairsRemove: await output.WriteLineAsync(r.ShownReason() ?? CommandText.Removed(Value<Removal>(r).Effect,Id)); break;
            case MakeOnlineOnly: case KeepOnThisPc: await output.WriteLineAsync(Text.Get(TextKey.OnlineOnlyMarked)); break;
            case Repair: await Progress(Value<RunEvent>(r)); break;
        }
    }
    private Task Progress(RunEvent? item) => output.WriteLineAsync((item is {} e ? LogText.Format(e) :
        Text.Get(TextKey.StatusStillWorking,(TextArg.Name,Text.Get(TextKey.StageRepair)))).AsMemory(),ct);
}
