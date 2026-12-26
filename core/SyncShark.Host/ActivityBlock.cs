using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

// Only this summary survives verification. Payloads and descriptors belong to the current request.
internal readonly record struct ActivityBlock(long Offset,long Start,long End,long Min,long Max,int Count,int Bytes,bool Markers)
{
    private static readonly int Row=Unsafe.SizeOf<ActivityDescriptor>();
    // Interval, count, payload length, min/max ticks, marker flag and the source length/write stamp at build.
    private const int Header=3*sizeof(int)+4*sizeof(long)+sizeof(byte);
    internal long Next => Offset+Header+Count*Row+Bytes+SHA256.HashSizeInBytes;
    internal long Origin(int width) => Start/width*width;
    internal ActivityDescriptor Descriptor(ReadOnlyMemory<byte> body,int i) => MemoryMarshal.Read<ActivityDescriptor>(body.Span[(i*Row)..]);
    internal ReadOnlyMemory<byte> Payload(ReadOnlyMemory<byte> body) => body.Slice(Count*Row,Bytes);

    internal ValueTask<ReadOnlyMemory<byte>> Body(ActivityBlockWindow window,FileStream copy,CancellationToken ct) =>
        window.Read(Offset+Header,checked(Count*Row+Bytes),copy,ct);
    private static byte[] Digest(byte[] context,long offset,ReadOnlySpan<byte> data) {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(context);
        hash.AppendData(BitConverter.GetBytes(offset));
        hash.AppendData(data);
        return hash.GetHashAndReset();
    }
    internal static async Task<ActivityBlock> Load(FileStream copy,byte[] context,long start,int width,int bound,long length,long written,CancellationToken ct) {
        long offset=copy.Position;
        var header=new byte[Header];
        await copy.ReadExactlyAsync(header,ct);
        using var reader=new BinaryReader(new MemoryStream(header));
        int interval=reader.ReadInt32(),count=reader.ReadInt32(),bytes=reader.ReadInt32();
        long min=reader.ReadInt64(),max=reader.ReadInt64();
        bool markers=reader.ReadBoolean();
        long observed=reader.ReadInt64(),stamp=reader.ReadInt64();
        // Each record needs the field separators; at most the last record crosses the interval. Three searchable fields per row.
        if(interval!=start/width || count<=0 || count>1+(width-1)/(LogLine.RecordFieldCount-1) || bytes<0 || bytes>(long)count*bound*3 ||
            (interval+1L)*width>observed) throw new InvalidDataException();
        int size=checked(Header+count*Row+bytes);
        if(size+SHA256.HashSizeInBytes>copy.Length-offset) throw new InvalidDataException();
        var data=new byte[checked(size+SHA256.HashSizeInBytes)];
        header.CopyTo(data,0);
        await copy.ReadExactlyAsync(data.AsMemory(Header),ct);
        if(!Digest(context,offset,data.AsSpan(0,size)).AsSpan().SequenceEqual(data.AsSpan(size))) throw new InvalidDataException();
        if(observed>length || observed==length && stamp!=written) throw new FormatException(nameof(ActivityIndex));
        long origin=(long)interval*width,end=start;
        int prior=0;
        foreach(var row in MemoryMarshal.Cast<byte,ActivityDescriptor>(data.AsSpan(Header,count*Row))) {
            ct.ThrowIfCancellationRequested();
            if(origin+row.Start!=end || row.Start>=width || row.End<=row.Start || row.PathStart<prior || row.PathEnd<row.PathStart ||
                row.PathEnd>row.TextEnd || row.TextEnd>row.SubtitleEnd || row.SubtitleEnd>row.TitleEnd || row.TitleEnd>bytes) throw new InvalidDataException();
            end=origin+row.End;
            prior=row.TitleEnd;
        }
        if(end<origin+width || end>observed || prior!=bytes) throw new InvalidDataException();
        return new(offset,start,end,min,max,count,bytes,markers);
    }
    internal static async IAsyncEnumerable<ActivityBlock> Append(FileStream source,FileStream copy,byte[] context,long start,
        int width,int bound,long length,long written,[EnumeratorCancellation]CancellationToken ct) {
        var rows=new List<ActivityDescriptor>();
        using var payload=new MemoryStream();
        long origin=start/width*width,first=start;
        if(origin+width>length) yield break;
        await foreach(var record in LogFiles.Positioned(source,start,length,width,ct,bounded:true)) {
            if(!record.WellFormed || record.Oversized || !RunEvent.TryParseStored(record.Text,out var at,out var item)) yield break;
            try { rows.Add(ActivityDescriptor.Encode(new(at,item,record.Position,false,start),origin,payload,bound)); }
            catch(Exception e) when(e is InvalidDataException or FormatException or System.Text.Json.JsonException or ArgumentException or OverflowException) { yield break; }
            start=record.Position;
            if(start<origin+width)continue;
            var block=new ActivityBlock(copy.Position,first,start,rows.Min(r=>r.Ticks),rows.Max(r=>r.Ticks),rows.Count,
                checked((int)payload.Length),rows.Any(r=>r.IsMarker));
            await block.Write(copy,context,rows,payload,width,length,written,ct);
            yield return block;
            first=start;
            origin=start/width*width;
            if(origin+width>length) yield break;
            rows.Clear();
            payload.SetLength(0);
        }
    }
    private async Task Write(FileStream copy,byte[] context,List<ActivityDescriptor> rows,MemoryStream payload,int width,long length,long written,CancellationToken ct) {
        using var data=new MemoryStream(checked((int)(Next-Offset)));
        using var writer=new BinaryWriter(data);
        writer.Write(checked((int)(Start/width)));
        writer.Write(Count);
        writer.Write(Bytes);
        writer.Write(Min);
        writer.Write(Max);
        writer.Write(Markers);
        writer.Write(length);
        writer.Write(written);
        data.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(rows)));
        data.Write(payload.GetBuffer(),0,Bytes);
        data.Write(Digest(context,Offset,data.GetBuffer().AsSpan(0,(int)data.Length)));
        await copy.WriteAsync(data.GetBuffer().AsMemory(0,(int)data.Length),ct);
    }
}
