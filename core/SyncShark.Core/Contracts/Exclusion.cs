namespace SyncShark.Core.Contracts;

/// <summary>One folder state per path key; Since is when it entered Not synced or, if later, came to this path: a deletion of the path before that is not about it (set only for Both).</summary>
public sealed record Exclusion(string Path, Kept Kept = Kept.Both,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Since = null)
{
    /// <summary>Whether the stored observation shows a copy on the side this rule emptied.</summary>
    public bool Appeared(ItemRow? root) => AppearanceReason(root) != null;

    /// <summary>The notice for a copy observed on the side this rule emptied, if any.</summary>
    public string? AppearanceReason(ItemRow? root) => Kept switch {
        Kept.Local when root?.Remote != null => nameof(TextKey.InfoAppearedInDropbox),
        Kept.Remote when root?.Local != null => nameof(TextKey.InfoAppearedOnPc),
        _ => null };
}
