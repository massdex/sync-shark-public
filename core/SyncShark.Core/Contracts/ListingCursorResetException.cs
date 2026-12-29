namespace SyncShark.Core.Contracts;

/// <summary>The provider invalidated this inventory cursor; only fresh acquisition can replace it.</summary>
public sealed class ListingCursorResetException(Exception? inner, string? message = null) : Exception(message, inner);
