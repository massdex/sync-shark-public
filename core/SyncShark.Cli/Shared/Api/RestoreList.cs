using System.Text.Json.Serialization;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared.Api;

/// <summary>What a settings copy holds: the lines to show before a restore, and the app settings and pairs that the restore then applies.</summary>
public sealed record RestoreList([property: JsonRequired] IReadOnlyList<RestoreRow> Items, [property: JsonRequired] AppSettings App, [property: JsonRequired] IReadOnlyList<PairDef> Pairs);
