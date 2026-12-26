using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using Stamp = (uint Volume,ulong Id,long Created,long Length,long Written);

namespace SyncShark.Host;

// A single writer extends each log's immutable prefix. Readers never wait for disk I/O under the directory lock.
internal sealed class ActivityIndex(LogFiles files,EngineSettings settings)
{
    private readonly ConcurrentDictionary<string,Prefix> directory=new();
    private readonly Dictionary<string,long> pending=[];
    // Holds at most one entry for each kept log: a path is queued only while it is not in pending.
    private readonly Channel<string> requests=Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader=true });
    private readonly CancellationTokenSource stop=new();
    private Task? worker;
    private readonly int width=settings.LogReadBufferBytes;
    internal readonly int Bound=(PipeFrame.MaximumPayload-RunReader.Envelope(true,true))/settings.StoragePageSize;
    private readonly string culture=CultureInfo.CurrentCulture.Name;
    // Bump this format for changes to stored event parsing, searchable fields, classifications or wire encoding, not app releases.
    private const int Format=1;
    // A dictionary, not its pairs: writing a pair needs the parameter names of its constructor, which the trimmed Android app does not keep.
    private static readonly byte[] Words=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(ClientText.Strings.Where(x=>
        x.Key.StartsWith("Effect",StringComparison.Ordinal) || x.Key.StartsWith("Failed",StringComparison.Ordinal) ||
        x.Key.StartsWith("Wait",StringComparison.Ordinal) || x.Key.StartsWith("Activity",StringComparison.Ordinal) || x.Key==nameof(ClientKey.SyncWaitingTitle)).ToDictionary()));

    internal void Start(string folder,IReadOnlyList<PairDef> pairs) {
        lock(pending) if(!stop.IsCancellationRequested) worker??=Task.Run(()=>Build(folder,pairs,stop.Token));
    }
    internal void Request(string path,long end) {
        lock(pending) {
            if(worker==null || stop.IsCancellationRequested || end<width || !LogFiles.Owned(path)) return;
            if(pending.TryGetValue(path,out var prior)) pending[path]=Math.Max(end,prior);
            else {
                pending.Add(path,end);
                requests.Writer.TryWrite(path);
            }
        }
    }
    internal async Task Stop() {
        lock(pending) {
            stop.Cancel();
            pending.Clear();
            requests.Writer.TryComplete();
        }
        if(worker!=null) await worker;
        directory.Clear();
        while(requests.Reader.TryRead(out _)) { }
    }
    private async Task Build(string folder,IReadOnlyList<PairDef> pairs,CancellationToken ct) {
        try {
            foreach(var pair in pairs) {
                try {
                    foreach(var (_,file) in files.Retained(folder,pair.Id)) {
                        ct.ThrowIfCancellationRequested();
                        Request(file.FullName,file.Length);
                    }
                } catch(Exception e) when(LocalErrors.IsFileFailure(e)) { Report(e); }
            }
            var failed=new HashSet<string>(); // Not written again until the host restarts; readers use the original log.
            await foreach(var path in requests.Reader.ReadAllAsync(ct)) {
                ct.ThrowIfCancellationRequested();
                long end;
                lock(pending) if(!pending.Remove(path,out end)) continue;
                if(failed.Contains(path)) continue;
                try { await Extend(path,end,ct); }
                catch(Exception e) when(Failure(e) || e is FormatException or JsonException) {
                    failed.Add(path);
                    directory.TryRemove(path,out _);
                    Report(e);
                }
            }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
    }
    internal static bool Failure(Exception e) => LocalErrors.IsFileFailure(e) || e is InvalidDataException or OverflowException or ArgumentException;
    internal static void Report(Exception e) => LogFiles.Result(nameof(ActivityIndex),RunLog.FailureTag(e));

    internal sealed class Prefix(Stamp source,Stamp copy) {
        private readonly List<ActivityBlock> blocks=[];
        private Stamp original=source, saved=copy;
        internal long End { get { lock(blocks) return blocks.Count==0 ? 0 : blocks[^1].End; } }
        internal long Next { get { lock(blocks) return blocks.Count==0 ? 0 : blocks[^1].Next; } }
        internal void Publish(ActivityBlock block) { lock(blocks) blocks.Add(block); }
        internal void Update(Stamp log,Stamp index) { lock(blocks) (original,saved)=(log,index); }
        private static bool Same(Stamp a,Stamp b) => a.Volume==b.Volume && a.Id==b.Id && a.Created==b.Created;
        internal bool Current(Stamp log,Stamp index) {
            lock(blocks) return Same(original,log) && (log.Length>original.Length || log.Length==original.Length && log.Written==original.Written)
                && Same(saved,index) && index.Length>=Next && (index.Length!=saved.Length || index.Written==saved.Written);
        }
        internal ActivityBlock Find(long before) {
            lock(blocks) {
                int lo=0,hi=blocks.Count;
                while(lo<hi) {
                    int mid=lo+(hi-lo)/2;
                    if(blocks[mid].End<before)lo=mid+1;
                    else hi=mid;
                }
                return blocks[lo];
            }
        }
    }
    internal Prefix? Pin(string path,Stamp log,FileStream copy) {
        if(culture!=CultureInfo.CurrentCulture.Name || !directory.TryGetValue(path,out var prefix))return null;
        return prefix.Current(log,LogFiles.Stamp(copy,true)) ? prefix : null;
    }
    internal bool Available(string path) => directory.ContainsKey(path);

    // One function: the copy is opened, checked against the log, extended and checked again under one handle; a failure at any step publishes nothing more.
    internal async Task Extend(string path,long end,CancellationToken ct) {
        using var source=LogFiles.ReadLog(path);
        var log=LogFiles.Stamp(source);
        if(end>log.Length || end<width)return;
        var context=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new object[] { Format,Path.GetFileName(path),log.Volume,log.Id,log.Created,
            width,Bound,settings.StoragePageSize,PipeFrame.MaximumPayload,ApiWire.Version,culture,DeviceWords.Device,DeviceWords.Bin,Words,System.Text.Encoding.UTF8.WebName }));
        var copy=LogFiles.ActivityCopy(path,false);
        try {
            var stamp=LogFiles.Stamp(copy,true);
            if(directory.TryGetValue(path,out var prefix) && !prefix.Current(log,stamp)) {
                directory.TryRemove(path,out _);
                copy.Dispose();
                copy=LogFiles.ActivityCopy(path,true);
                stamp=LogFiles.Stamp(copy,true);
                prefix=null;
            }
            if(prefix==null) {
                prefix=new(log,stamp);
                while(copy.Position<copy.Length) {
                    ct.ThrowIfCancellationRequested();
                    try { prefix.Publish(await ActivityBlock.Load(copy,context,prefix.End,width,Bound,log.Length,log.Written,ct)); }
                    catch(FormatException e) {
                        Report(e);
                        prefix=new(log,stamp);
                        break;
                    } // Source changed, not just the unpublished suffix.
                    catch(Exception e) when(e is InvalidDataException or EndOfStreamException or OverflowException) {
                        Report(e);
                        break;
                    }
                }
                if(prefix.End!=0)directory[path]=prefix;
            }
            if(copy.Length!=prefix.Next)copy.SetLength(prefix.Next);
            copy.Position=prefix.Next;
            if(prefix.End/width<end/width) {
                await foreach(var block in ActivityBlock.Append(source,copy,context,prefix.End,width,Bound,log.Length,log.Written,ct)) {
                    prefix.Publish(block);
                    if(block.Offset==0)directory[path]=prefix;
                }
            }
            copy.Dispose();
            using var check=LogFiles.ReadLog(path+ResourceNames.ActivitySuffix);
            var final=LogFiles.Stamp(check,true);
            if(final.Id!=stamp.Id || final.Volume!=stamp.Volume || final.Created!=stamp.Created || final.Length!=prefix.Next)throw new InvalidDataException();
            prefix.Update(log,final);
        } finally { copy.Dispose(); }
    }
}
