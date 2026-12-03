namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for SetExclusion.</summary>
public sealed record SetExclusion([property: System.Text.Json.Serialization.JsonRequired] string Id, [property: System.Text.Json.Serialization.JsonRequired] string Side, [property: System.Text.Json.Serialization.JsonRequired] string Path, [property: System.Text.Json.Serialization.JsonRequired] bool Excluded)
{
    public const string Remote = "remote";
}
