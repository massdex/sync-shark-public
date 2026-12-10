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
    private string Key => cmd.CommandKey;
    private string Id => cmd.Value(OptionKeys.Pair)!;
    private string Rel => cmd.Value(OptionKeys.Rel)!;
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
                await (Key == Status ? output : error).WriteLineAsync(host.Reason ?? host.State);
                return (Key == Status && host.Reason != null ? SuccessExitCode : TransientExitCode,true);
            }
            if (Key == HostStart) return (SuccessExitCode,true);
            if (IsRead(Key)) { await Read(); return (SuccessExitCode,true); }
            var r = await Call(Key,Input(),Key == Repair ? Progress : null);
            await RenderResult(r);
            return (r.Status == ApiResult.Failed ? TransientExitCode : SuccessExitCode,true);
        } catch (Unsuccessful failure) {
            var r = failure.Result;
            var reason = r.ShownReason() ?? (r.Status,Key) switch {
                (ApiResult.Stale,CommandKeys.DeleteNotice) => Text.Get(TextKey.NoticeDeleteRefused,(TextArg.Path,PathNames.NormalizeCommandPath(Rel))),
                (ApiResult.Absent,Retry or Ignore or RestoreNotice) => Text.Get(TextKey.ItemNotFound,(TextArg.Path,PathNames.NormalizeCommandPath(Rel))),
                (ApiResult.Absent,_) when Id != null => Text.Get(TextKey.PairUnknown,(TextArg.Pair,Id)), _ => r.Status };
            if (!(Key == Repair && r.Reason == RepairPair.MemberEnded)) await error.WriteLineAsync(reason);
            return (r.Status is ApiResult.Invalid or ApiResult.Conflict or ApiResult.Refused or ApiResult.Absent || r.Status == ApiResult.Stale && Key == CommandKeys.DeleteNotice ? UsageExitCode : TransientExitCode,r.Status != ApiResult.Unknown);
        } catch (InvalidDataException e) { await error.WriteLineAsync(e.Message); return (UsageExitCode,true); }
    }

    private object Input() {
        string V(string option) => cmd.Value(option)!;
        return Key switch {
            HostStop or AccountsConnect => new Empty(), AccountsDisconnect => new AccountId(V(OptionKeys.Account)),
            PairsAdd => new AddPair(V(OptionKeys.Name),V(OptionKeys.Local),V(OptionKeys.Path),V(OptionKeys.Account),cmd.Value(OptionKeys.FirstSync),cmd.Value(OptionKeys.OneSide)),
            PairsRemove => new RemovePair(Id,cmd.Value(OptionKeys.Choice)), PairsRoot => new AcceptRoots(Id,V(OptionKeys.Choice),cmd.Value(OptionKeys.Differs),cmd.Value(OptionKeys.OneSide)),
            FoldersCreate => new CreateFolder(V(OptionKeys.Account),V(OptionKeys.Path),V(OptionKeys.Name)),
            PairsRename => new PairUpdate(Id,Name:V(OptionKeys.Name)),
            PairsExplorerIcon => new PairUpdate(Id,DropboxIcon:V(OptionKeys.Choice)==OptionKeys.DropboxValue),
            PairsNewFiles => new PairUpdate(Id,NewFilesOnlineOnly:V(OptionKeys.Choice)==OptionKeys.OnlineOnlyValue),
            PairsAccount => new AcceptRoots(Id,OptionKeys.FirstSyncValue,cmd.Value(OptionKeys.Differs),cmd.Value(OptionKeys.OneSide),V(OptionKeys.Account),V(OptionKeys.Path)),
            IgnoresSet => new PairUpdate(Id,Ignores:IgnoreRule.ParseForEdit(V(OptionKeys.Rules)).ToArray()),
            PairsExclude => new SetExclusion(Id,[new(Rel,cmd.Value(OptionKeys.Keep) ?? FolderStateChange.NotSynced)]),
            PairsInclude => new SetExclusion(Id,[new(Rel,FolderStateChange.Synced,cmd.Value(OptionKeys.Differs),cmd.Value(OptionKeys.OneSide))]),
            MakeOnlineOnly or KeepOnThisPc => new Pin(Id,Rel,Key==KeepOnThisPc), Pause or Resume => new SetPaused(Key==Pause,cmd.Value(OptionKeys.Pair)),
            Retry => new ItemPath(Id,Rel), Ignore or RestoreNotice => new SetIgnored(Id,Rel,Key==Ignore),
            CommandKeys.DeleteNotice => new DeleteRefusedVersion(Id,Rel,V(OptionKeys.Version)), Repair => new RepairPair(Id,cmd.Flag(OptionKeys.ShowFiles)),
            _ => throw new InvalidDataException(Key)
        };
    }
    private async Task RenderResult(ApiResult r) {
        switch (Key) {
            case FoldersCreate: await output.WriteLineAsync(Value<string>(r)); break;
            case AccountsConnect: await output.WriteLineAsync(Value<AccountId>(r).Id); break;
            case PairsAdd: await output.WriteLineAsync(CommandText.Pair(Value<PairDef>(r))); break;
            case PairsRemove: await output.WriteLineAsync(CommandText.Removed(Value<Removal>(r).Effect,Id)); break;
            case MakeOnlineOnly: case KeepOnThisPc: await output.WriteLineAsync(Text.Get(TextKey.OnlineOnlyMarked)); break;
            case Repair: await Progress(Value<RunEvent>(r)); break;
        }
    }
    private Task Progress(RunEvent? item) => output.WriteLineAsync((item is {} e ? LogText.Format(e) :
        Text.Get(TextKey.StatusStillWorking,(TextArg.Name,Text.Get(TextKey.StageRepair)))).AsMemory(),ct);
}
