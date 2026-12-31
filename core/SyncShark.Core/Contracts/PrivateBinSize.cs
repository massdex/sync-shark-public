namespace SyncShark.Core.Contracts;

/// <summary>One recovery bin of this device: its folder as the user finds it, and its size, or null before a count of it has ended.</summary>
public sealed record PrivateBinSize(string Folder, long? Bytes);
