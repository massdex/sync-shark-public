using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Starts a Repair of one pair and follows it; ShowFiles also reports each file.</summary>
public sealed record RepairPair([property: JsonRequired] string Id, bool ShowFiles = false) { public const string MemberEnded = "memberEnded"; }
