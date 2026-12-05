namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire result for ApiResult.</summary>
public sealed record ApiResult(string Status, object? Value = null, string? Reason = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string,string>? AccountNames = null) {
    public const string Ok = "ok", Partial = "partial", Choice = "choice", Failed = "failed", Refused = "refused";
    public const string Stale = "stale", Absent = "absent", Invalid = "invalid", Unknown = "unknown", Unsupported = "unsupported";
    public const string NotReady = "notReady", NotBound = "notBound", Missing = "missing", Unreadable = "unreadable", Malformed = "malformed", Unrepresentable = "unrepresentable";
    public const string NotRunning = "notRunning", NotTrusted = "notTrusted", Unavailable = "unavailable";
    public bool IsOk() => Status == Ok;
}
