namespace SyncShark.Cli.Shared.Api;

/// <summary>One listing row or summary. Detail is for an opened notice only; IsFolder selects the item action label.</summary>
/// <param name="Path">Pair-relative path, absent for a pair notice or group summary.</param>
/// <param name="Code">Notice reason or group key, independent of the displayed wording.</param>
/// <param name="Text">Rendered reason for the list row.</param>
/// <param name="Attempts">Number of attempts reported for the issue.</param>
/// <param name="NextRetryMs">Next retry as Unix milliseconds, if scheduled.</param>
/// <param name="Actions">Operations the host offers for this row.</param>
/// <param name="Version">Version bound to an offered permanent deletion.</param>
/// <param name="Residency">Online-only listing state.</param>
/// <param name="Side">Side keeping an excluded entry.</param>
/// <param name="LastObserved">Whether residency comes from a stale observation.</param>
/// <param name="Count">Number of notices in a group summary.</param>
/// <param name="Detail">Additional error text shown only when the notice is opened.</param>
/// <param name="IsFolder">Selects the folder wording for the item action.</param>
public sealed record ItemInfo(string? Path, string? Code = null, string? Text = null, int? Attempts = null, long? NextRetryMs = null, string[]? Actions = null, string? Version = null, string? Residency = null, string? Side = null, bool? LastObserved = null, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? Count = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] string? Detail = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool IsFolder = false)
{
    /// <summary>The host reports an unexpected copy by code, not by its localized message or a retry action.</summary>
    public bool Appeared() => Code is nameof(global::SyncShark.Core.Contracts.TextKey.InfoAppearedOnPc) or nameof(global::SyncShark.Core.Contracts.TextKey.InfoAppearedInDropbox);
}
