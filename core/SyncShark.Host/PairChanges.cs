using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Loop;

namespace SyncShark.Host;

/// <summary>Changes one pair: its settings, folder choices, folders and account, a refused or kept version, or its removal.</summary>
internal sealed class PairChanges(Host host, NoticeLists notices)
{
    internal async Task<ApiResult> Update(PairUpdate p,CancellationToken ct) {
        if (!p.ValidChange()) return new(ApiResult.Invalid);
        return await host.Mutate(() => Apply(p,ct),ct);
    }
    private async Task<ApiResult> Apply(PairUpdate p,CancellationToken ct) {
        var pair = await host.Pair(p.Id,ct);
        if (p.FixWindowsNames is {} fix) {
            bool? choice = fix switch { PairUpdate.AsApp => null, PairUpdate.On => true, PairUpdate.Off => false, _ => throw new ArgumentException(nameof(p.FixWindowsNames)) };
            PairRules? before = null, after = null;
            await host.Store!.Pairs.SetRulesAsync(p.Id,r => {
                before = r;
                return after = r with { FixWindowsNames = choice };
            },ct);
            var app = host.FixWindowsNames;
            if (before?.FixesNames(app) == false && after!.FixesNames(app)) host.Loop(pair.Id)?.Wake();
        }
        else if (p.Name != null || p.DropboxIcon.HasValue) {
            if (p.Name is {} name) {
                if (string.IsNullOrWhiteSpace(name)) return new(ApiResult.Invalid,Refusal:TextKey.PairNameRequired);
                await host.Store!.Pairs.SetNameAsync(p.Id,name,ct);
            } else await host.Store!.Pairs.SetDropboxIconAsync(p.Id,p.DropboxIcon!.Value,ct);
            var saved = await host.Pair(p.Id,ct);
            host.Bindings.RefreshIcon(saved);
            return new(ApiResult.Ok,saved);
        } else if (p.NewFilesOnlineOnly is {} online) {
            await host.Rules(pair,r => r with { NewFilesOnlineOnly = online },ct);
        } else {
            if (IgnoreRule.PrepareEdit(pair.Rules.Ignores,p.OriginalIgnores,p.Ignores ?? [p.IgnoreRuleDelta!.Rule],out var edit,p.IgnoreRuleDelta?.Added) is {} error)
                return new(ApiResult.Refused,Refusal:error);
            await host.Rules(pair,r => r with { Ignores = edit(r.Ignores) },ct);
        }
        return new(ApiResult.Ok,await host.Pair(p.Id,ct));
    }
    internal async Task<ApiResult> Exclude(SetExclusion p,CancellationToken ct) {
        PairDef pair = null!;
        IReadOnlyList<FolderStateChange> rows = [];
        string? next = null;
        var asked = await host.Mutate(async () => {
            pair = await host.Pair(p.Id,ct);
            if(p.ExpectedRoots!=null && pair.Roots!=p.ExpectedRoots) return new(ApiResult.Refused,Refusal:TextKey.PairChangedDuringRequest);
            rows = p.Rows ?? throw new ArgumentException(nameof(p.Rows));
            if (await notices.GroupPage(pair,p.Preview && rows.Count == 0,p.GroupBy,p.Group,p.Search,ct) is {} listed) {
                if (listed.Value is not Page<ItemInfo> page) return listed;
                rows = [.. page.Items.Select(i => new FolderStateChange(i.Path!,p.State,Notice:i.Code))];
                next = page.Next;
            }
            return new(ApiResult.Ok);
        },ct);
        if (!asked.IsOk()) return asked;
        var save = new FolderStatesSave(host);
        var prepared = await save.Prepare(pair,rows,p.Preview,p.Siblings,ct);
        IReadOnlyList<FolderStateOutcome>? committed = null;
        var result = await host.Mutate(async () => {
            var current = await host.Pair(p.Id,ct);
            if (!current.SameEndpoints(pair) || current.Roots != pair.Roots || !current.Rules.Exclusions.SequenceEqual(pair.Rules.Exclusions))
                return new(ApiResult.Refused,Refusal:TextKey.PairChangedDuringRequest);
            var saved = await save.Save(current,prepared.Rows,prepared.Children,p.Preview,ct);
            if (!p.Preview) committed = saved.Rows;
            if (p.Group == null && rows.All(r => r.Notice == null)) return new(ApiResult.Ok,saved);
            // A notice Save replies without the rules: Preview with its outcome rows, Confirm with a count per outcome word.
            return new(ApiResult.Ok,p.Preview ? new Page<FolderStateOutcome>(saved.Rows,next) : NoticeActionResult.Of(saved.Rows.Select(FolderStatesSave.Word)));
        },ct);
        if (committed != null) foreach (var row in committed)
            LogFiles.Result(row.State, result.Value is NoticeActionResult ? FolderStatesSave.Word(row) : row.Outcome, row.Path, p.Id);
        return result;
    }
    internal async Task<ApiResult> Remove(RemovePair p,CancellationToken ct) {
        if (p.Choice == OptionKeys.DownloadValue) await host.Download(await host.Pair(p.Id,ct),true,true,agreed:true,ct);
        return await host.Mutate(async () => {
            var pair = await host.Pair(p.Id,ct);
            var result = await host.Remove(p.Id,p.Choice,ct);
            return new(result.Choices == null ? ApiResult.Ok : ApiResult.Choice,result,CommandText.Removed(result.Effect,pair.Name));
        },ct);
    }
    internal async Task<ApiResult> Roots(AcceptRoots p,CancellationToken ct) {
        // A pair moves to another account only with its Dropbox folder there, and only by starting afresh.
        if (!p.ValidChoice()) return new(ApiResult.Invalid);
        var (differs,oneSide) = FolderStatePlan.Choices(p.Differs,p.OneSide,host.Settings);
        await host.Pair(p.Id,ct);
        return await PairEndpoints.AcceptRoots(host,p,p.Choice == OptionKeys.KeepValue ? null : new FirstSyncRange("",differs,oneSide),ct);
    }
    internal Task<ApiResult> ChooseVersion(ItemPath p,Side side,CancellationToken ct) => host.Mutate(async () => {
        await host.Pair(p.Pair,ct);
        if (!await host.Store!.Pairs.ChooseVersionAsync(p.Pair,HostApi.NoticePath(p.Path,p.Notice),side,p.Notice,ct)) return new(ApiResult.Absent);
        host.Loop(p.Pair)?.Signal();
        return new(ApiResult.Ok);
    },ct);
    internal Task<ApiResult> UseThisVersion(ItemPath p,CancellationToken ct) => host.Mutate(async () => {
        var pair = await host.Pair(p.Pair,ct);
        var path = HostApi.NoticePath(p.Path,p.Notice);
        // A named notice is the one meant, also when the item was always ignored meanwhile; its file still has to be the synced one.
        var noted = p.Notice == null ? host.Store!.Pairs.VisibleNotice(p.Pair,path) : host.Store!.Pairs.Lookup(p.Pair,(_,unignored,_) => unignored(path));
        if (noted is not {} row || p.Notice != null && SavedNotice.Read(row.LastError).Reason != p.Notice || SavedNotice.KeptEntry(row.LastError) is not {} entry) return new(ApiResult.Absent);
        if (new PathScope(pair).Range(row.Key) is { OneSide: OneSidePolicy.MatchExactly, Differs: FirstRunPolicy.LocalWins })
            return new(ApiResult.Refused,Refusal:TextKey.KeptVersionFirstSyncPending);
        try { return await PairLoop.UseKeptAsync(pair,row,entry,host.LocalFiles,host.Store,ct) ? new(ApiResult.Ok) : new(ApiResult.Refused,Refusal:TextKey.KeptVersionGone); }
        catch (ChangedUnderneathException) { return new(ApiResult.Refused,Refusal:TextKey.KeptVersionFileChanged); }
    },ct);
    internal async Task<ApiResult> Delete(DeleteRefusedVersion p,CancellationToken ct) {
        var pair = await host.Pair(p.Pair,ct);
        var path = PathNames.NormalizeCommandPath(p.Path);
        if (host.Store!.Pairs.VisibleNotice(p.Pair,path) is not {} row) return new(ApiResult.Stale);
        try {
            await Commands.DeleteNotice(host,pair,row,p.Version,ct);
            return new(ApiResult.Ok);
        }
        catch (InvalidDataException e) { LogFiles.Result(nameof(Commands.DeleteNotice),ApiResult.Stale,path,p.Pair); return new(ApiResult.Stale,Reason:e.Message); }
    }
}
