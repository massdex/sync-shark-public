using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public sealed record MoveMatch(ItemRow From, ItemRow To, Side MovedOn);
