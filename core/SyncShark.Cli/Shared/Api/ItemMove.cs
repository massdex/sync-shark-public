using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

public sealed record ItemMove([property: JsonRequired] string Account, [property: JsonRequired] MoveEntry[] Moves, [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] bool? Copy=null) : IFileSelection
{
    int IFileSelection.Count => Moves.Length;
    IFileSelection IFileSelection.Slice(int start,int count) => this with { Moves=Moves[start..(start+count)] };
    string IFileSelection.PathAt(int index) => Moves[index].From.Path;
}
