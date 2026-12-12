using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

/// <summary>Names the observed source, destination parent and new leaf name for a relocation.</summary>
public sealed record MoveEntry([property: JsonRequired] LiveItem From, [property: JsonRequired] LiveItem ToParent, [property: JsonRequired] string Name);
