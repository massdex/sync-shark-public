namespace SyncShark.Core.Contracts;

/// <summary>One Dropbox rename that fixes a name Windows cannot use: the notice it was asked for (its stored path and reason), the target
/// (that notice's first refused segment), the target's recorded Dropbox id and the new name of that segment.</summary>
public sealed record Rename(string NoticePath, string Notice, string Target, string? Id, string NewName);
