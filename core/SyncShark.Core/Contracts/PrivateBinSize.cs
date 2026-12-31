using System.Text.Json.Serialization;

namespace SyncShark.Core.Contracts;

/// <summary>One recovery bin of this device: its folder, which names it in a request, its size, or null before a count of it has ended, and its folder as the user finds it when that is another.</summary>
public sealed record PrivateBinSize(string Folder, long? Bytes, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Shown = null);
