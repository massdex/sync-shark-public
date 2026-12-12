using System.Text.Json.Serialization;
namespace SyncShark.Cli.Shared.Api;

/// <summary>Names the local source, remote destination and optional required revision.</summary>
public sealed record UploadEntry([property: JsonRequired] string Source, [property: JsonRequired] string To, [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? IfRev=null);
