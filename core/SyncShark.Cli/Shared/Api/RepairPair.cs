namespace SyncShark.Cli.Shared.Api;

public sealed record RepairPair([property: System.Text.Json.Serialization.JsonRequired] string Id, bool ShowFiles = false) { public const string MemberEnded = "memberEnded"; }
