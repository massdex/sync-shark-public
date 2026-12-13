namespace SyncShark.Core.Contracts;

/// <summary>One folder state per path key; Since is when it entered Not synced (set only for Both).</summary>
public sealed record Exclusion(string Path, Kept Kept = Kept.Both,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Since = null)
{
    /// <summary>Whether the stored observation shows a copy on the side this rule emptied.</summary>
    public bool Appeared(ItemRow? root) => Kept switch { Kept.Local => root?.Remote != null, Kept.Remote => root?.Local != null, _ => false };
}
