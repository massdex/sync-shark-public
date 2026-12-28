using System.Text.Json.Serialization;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Another device as it describes itself.</summary>
/// <param name="Account">The connected account that holds its activity.</param>
/// <param name="Id">The device's ID, which also names its folder.</param>
/// <param name="Name">The name it goes by.</param>
/// <param name="Pairs">The names of its pairs by ID.</param>
/// <param name="Word">Its own word for itself, such as PC or phone.</param>
/// <param name="Bin">Its own word for its bin.</param>
/// <param name="Problem">Why its activity cannot be shown, or not whole.</param>
public sealed record DeviceInfo(string Account, string Id, string Name, IReadOnlyDictionary<string, string> Pairs, string? Word = null, string? Bin = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TextKey? Problem = null);
