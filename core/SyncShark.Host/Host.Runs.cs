using System.Runtime.CompilerServices;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

public sealed partial class Host
{
    private readonly object changes = new();
    private long generation;
    private TaskCompletionSource? wake;
    internal long Generation { get { lock(changes) return generation; } }
    internal void Changed(bool state = true) {
        lock(changes) { if (state) generation++; wake?.TrySetResult(); wake = null; }
    }
    private void ActionStage(string id, TextKey key, string? priorRun = null)
    {
        var line = LogLine.Of(nameof(RunEventKind.Stage), key.ToString(), "", "", LogLine.EndedOutcome);
        if (members.TryGetValue(id, out var member)) { member.Log.Line(line); return; }
        var run = priorRun ?? ResourceNames.NewId();
        using var log = new RunLog(files, files.Resolve(logs, id, run)!, Settings.LogBufferCharacters, run, Changed);
        log.Line(line);
    }
    internal RunLog? CurrentLog(string id) => members.TryGetValue(id,out var m) && !m.Running.IsCompleted ? m.Log : null;
    internal async Task<Wake> Watch(Watch input,CancellationToken ct) {
        if (input.Generation < 0 || (input.Pair == null) != (input.Log == null) || input.Pair == null && input.Position != null || input.Position < 0) throw new ArgumentException(nameof(input));
        while (true) {
            Task wait; long now;
            lock(changes) { now = generation; wait = (wake ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task; }
            var log = input.Pair == null ? null : CurrentLog(input.Pair);
            var tail = log?.Id == input.Log ? log?.Snapshot : null;
            // The client keeps its consumed read cursor separately while the writer is unavailable.
            long? position = tail?.Available == true ? tail.Value.Position : null;
            if (now != input.Generation || position != input.Position) return new(now,position,position.HasValue);
            await wait.WaitAsync(ct);
        }
    }
    internal async IAsyncEnumerable<(string,RunInfo)> Runs(RunList input,[EnumeratorCancellation]CancellationToken ct) {
        await Task.CompletedTask;
        foreach (var (id,file) in files.Retained(logs,input.Pair).OrderByDescending(x => x.File.CreationTimeUtc).ThenBy(x => x.Id,StringComparer.Ordinal)) {
            ct.ThrowIfCancellationRequested(); var at = file.CreationTimeUtc;
            var key = (DateTime.MaxValue.Ticks-at.Ticks).ToString("D19",System.Globalization.CultureInfo.InvariantCulture)+":"+id;
            if (string.CompareOrdinal(key,input.After)>0) yield return (key,new(id,at,CurrentLog(input.Pair)?.Id == id));
        }
    }
    internal async Task<ApiResult> Lines(RunLines input,CancellationToken ct) {
        if (!Guid.TryParseExact(input.Log,ResourceNames.IdFormat,out _) || input.After < 0 || input.End < input.After) return new(ApiResult.Invalid);
        var path = files.Resolve(logs,input.Pair,input.Log); if (path == null) return new(ApiResult.Invalid);
        try {
            var log = CurrentLog(input.Pair); var end = log?.Id == input.Log ? log.Snapshot.Position : new FileInfo(path).Length;
            if (log?.Id == input.Log && !log.Snapshot.Available) return new(ApiResult.Unreadable);
            if (input.End.HasValue) end = Math.Min(end,input.End.Value);
            if (input.After>end) return new(ApiResult.Invalid);
            var items = new List<LogLineInfo>(); var position = input.After;
            var bytes = ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Ok,new LinePage([],long.MaxValue,long.MaxValue))).Length;
            await foreach (var (text,valid,next) in files.Positioned(path,input.After,end,Settings.LogReadBufferBytes,ct)) {
                if (!valid || text != null) {
                    if (!valid || !RunEvent.TryParseStored(text,out var at,out var evt)) return new(ApiResult.Malformed,new LinePage(items,position,null));
                    if (input.ShowFiles || evt.Kind != RunEventKind.Effect) {
                        var row = new LogLineInfo(at,evt); bytes += JsonSerializer.SerializeToUtf8Bytes(row,ApiWire.Json).Length+1;
                        if (bytes>PipeFrame.MaximumPayload) return position == input.After ? new(ApiResult.Unrepresentable) : new(ApiResult.Ok,new LinePage(items,position,position));
                        items.Add(row);
                    }
                }
                position = next;
                if (position-input.After>=Settings.LogReadBufferBytes) break;
            }
            return new(ApiResult.Ok,new LinePage(items,position,position<end && position>input.After ? position : null));
        } catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return new(ApiResult.Missing); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(ApiResult.Unreadable); }
    }
}
