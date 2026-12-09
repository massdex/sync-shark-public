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
        WritePairLine(id, LogLine.Of(nameof(RunEventKind.Stage), key.ToString(), "", "", LogLine.EndedOutcome), priorRun);
    }
    internal void WritePairLine(string id, string line, string? priorRun = null)
    {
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
        IEnumerable<RunInfo> Window(){
            RunInfo? previous=null;
            foreach(var (id,file) in files.Retained(logs,input.Pair)) {
                ct.ThrowIfCancellationRequested();var current=CurrentLog(input.Pair);bool active=current?.Id==id;
                // RunLog timestamps before appending; only a closed writer has a final last-write time.
                if(!active && input.Since.HasValue && file.LastWriteTimeUtc < input.Since && file.LastWriteTimeUtc > DateTime.FromFileTimeUtc(0)) {
                    if(file.Length!=0 && (previous==null || file.LastWriteTimeUtc>previous.PreviousUtc))
                        previous=new(id,file.CreationTimeUtc,false,PreviousUtc:file.LastWriteTimeUtc);
                    continue;
                }
                yield return new(id,file.CreationTimeUtc,active);
            }
            if(previous!=null)yield return previous;
        }
        foreach(var row in Window().OrderByDescending(r=>r.CreationUtc).ThenBy(r=>r.Log,StringComparer.Ordinal)) {
            var key=(DateTime.MaxValue.Ticks-row.CreationUtc.Ticks).ToString("D19",System.Globalization.CultureInfo.InvariantCulture)+":"+row.Log;
            if(string.CompareOrdinal(key,input.After)>0) yield return (key,row);
        }
    }
    internal async Task<ApiResult> Lines(RunLines input,CancellationToken ct) {
        if (!Guid.TryParseExact(input.Log,ResourceNames.IdFormat,out _) || input.After < 0 || input.End < input.After || input.Until < input.Since) return new(ApiResult.Invalid);
        var path = files.Resolve(logs,input.Pair,input.Log); if (path == null) return new(ApiResult.Invalid);
        try {
            var log = CurrentLog(input.Pair); var end = log?.Id == input.Log ? log.Snapshot.Position : new FileInfo(path).Length;
            if (log?.Id == input.Log && !log.Snapshot.Available) return new(ApiResult.Unreadable);
            if (input.End.HasValue) end = Math.Min(end,input.End.Value);
            if (input.After>end) return new(ApiResult.Invalid);
            var items = new List<LogLineInfo>(); var position = input.After;
            DateTimeOffset? previous = null;
            var bytes = ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Ok,new LinePage([],long.MaxValue,long.MaxValue,input.Since.HasValue ? DateTimeOffset.MaxValue : null,long.MaxValue))).Length;
            await foreach (var (text,valid,next) in files.Positioned(path,input.After,end,Settings.LogReadBufferBytes,ct)) {
                if (!valid || text != null) {
                    if (!valid || !RunEvent.TryParseStored(text,out var at,out var evt)) return new(ApiResult.Malformed,new LinePage(items,position,null,previous));
                    if (at < input.Since) { if (previous == null || at > previous) previous = at; }
                    var run = input.RunWindow ? RunHistory.Read(evt) : null;
                    if ((run?.InWindow(at,input.Since,input.Until,run.Outcome==RunHistory.Running && log?.Id==input.Log && log.IsOpen(run)) ?? !(at < input.Since || at >= input.Until)) && (input.ShowFiles || evt.Kind != RunEventKind.Effect) && (input.Scope?.Matches(evt.Path) ?? true)) {
                        var row = new LogLineInfo(at,evt); bytes += JsonSerializer.SerializeToUtf8Bytes(row,ApiWire.Json).Length+1;
                        if (bytes>PipeFrame.MaximumPayload) return position == input.After ? new(ApiResult.Unrepresentable) : new(ApiResult.Ok,new LinePage(items,position,position,previous,end));
                        items.Add(row);
                    }
                }
                position = next;
            }
            return new(ApiResult.Ok,new LinePage(items,position,position<end && position>input.After ? position : null,previous));
        } catch (Exception e) when (e is JsonException or FormatException) { return new(ApiResult.Malformed); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return new(ApiResult.Missing); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(ApiResult.Unreadable); }
    }
}
