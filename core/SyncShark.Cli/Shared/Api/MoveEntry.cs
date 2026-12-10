using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

public sealed record MoveEntry([property: JsonRequired] LiveItem From, [property: JsonRequired] LiveItem ToParent, [property: JsonRequired] string Name);
