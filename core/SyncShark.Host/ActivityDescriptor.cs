using System.Runtime.InteropServices;
using System.Text;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Host;

// Windows little-endian, packed: relative source bounds, UTC, classifications and UTF-8 field boundaries.
[StructLayout(LayoutKind.Sequential,Pack=1)]
internal readonly record struct ActivityDescriptor(int Start,int End,long Ticks,byte Flags,sbyte Operation,sbyte Group,sbyte Category,
    int TextEnd,int SubtitleEnd,int TitleEnd,int PathStart,int PathEnd)
{
    private const byte Marker=0x80, StatusFailure=0x40;
    private static readonly UTF8Encoding Utf8=new(false,true);
    internal bool IsMarker => (Flags & Marker)!=0;
    internal RunEventKind Kind => (RunEventKind)(Flags & ~(Marker|StatusFailure));
    internal static ActivityDescriptor Encode(LogLineInfo row,long origin,MemoryStream payload,int bound) {
        var item=row.Event;
        var marker=RunHistory.Read(item);
        // Open=false is omitted by the wire contract; the true form is always larger for a Start.
        if (RunReader.Size(row with { Open=marker?.Outcome==RunHistory.Running })>bound) throw new InvalidDataException();
        var line=new RunLine(row.RecordEnd!.Value,null,null,row.At,item) { RecordStart = row.RecordStart, RecordEnd = row.RecordEnd };
        bool hidden=item.Kind==RunEventKind.Stage;
        int pathStart=0;
        var text=hidden ? item.Path : line.SearchText(out pathStart);
        int path=checked((int)payload.Length+Utf8.GetByteCount(text.AsSpan(0,pathStart)));
        int Append(string value) {
            payload.Write(Utf8.GetBytes(value));
            return checked((int)payload.Length);
        }
        var operation=ActivityMatch.Operation(item);
        var op=Array.FindIndex(ActivityMatch.Operations,x=>x.Key==operation);
        return new(checked((int)(row.RecordStart!.Value-origin)),checked((int)(row.RecordEnd.Value-origin)),row.At.UtcTicks,
            (byte)((int)item.Kind | (marker!=null ? Marker : 0) | (RunEventText.IsExplorerStatusFailure(item) ? StatusFailure : 0)),
            checked((sbyte)op),checked((sbyte)(ActivityMatch.Group(item) ?? (FileGroup)(-1))),checked((sbyte)RunHistory.Category(item)),
            Append(text),Append(hidden ? "" : RunLineText.Subtitle(line,null,DeviceWords.Device,DeviceWords.Bin)),
            Append(hidden || line.IsPerFile ? "" : RunLineText.Title(line,null)),path,checked(path+Utf8.GetByteCount(item.Path)));
    }
    internal bool Scoped(HistoryPath? scope,ReadOnlyMemory<byte> payload) => scope==null || scope.Matches(Utf8.GetString(payload.Span[PathStart..PathEnd]));
    internal bool Candidate(ActivityQuery query,bool pairMatches,Func<string,bool> label,Func<string,bool> field,ReadOnlyMemory<byte> payload,int start) {
        if (!ActivityMatch.Shown(query.Show,Kind,false,(Flags & StatusFailure)!=0) || query.Category is {} category && category!=Category ||
            query.Operations.Count!=0 && (Operation<0 || !query.Operations.Contains(ActivityMatch.Operations[Operation].Key)) ||
            query.Types.Count!=0 && (Group<0 || !query.Types.Contains((FileGroup)Group))) return false;
        bool Has(int from,int to) => from<to && field(Utf8.GetString(payload.Span[from..to]));
        return pairMatches || label(Kind.ToString()) || Has(start,TextEnd) || Has(TextEnd,SubtitleEnd) || Has(SubtitleEnd,TitleEnd);
    }
}
