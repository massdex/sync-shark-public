using System.Text.Json.Serialization;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire result for ApiResult. Reason is diagnostic and may hold framework text; Refusal is the display-safe text key the host sets for its own refusals.</summary>
public sealed record ApiResult(string Status, object? Value = null, string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TextKey? Refusal = null) {
    public const string Ok = "ok", Partial = "partial", Choice = "choice", Failed = "failed", Refused = "refused";
    public const string Stale = "stale", Absent = "absent", Invalid = "invalid", Unknown = "unknown", Unsupported = "unsupported";
    public const string NotReady = "notReady", NotBound = "notBound", Missing = "missing", Unreadable = "unreadable", Malformed = "malformed", Unrepresentable = "unrepresentable";
    public const string Conflict = "conflict", Cancelled = "cancelled";
    public const string NotRunning = "notRunning", NotTrusted = "notTrusted", Unavailable = "unavailable";
    /// <summary>A successful result for callers that supply the value separately.</summary>
    public static readonly ApiResult Success = new(Ok);
    /// <summary>Fault statuses as fields: a caller outside this namespace reads the words here instead of compiling in a copy.</summary>
    public static class Faults {
        public static readonly string Missing = ApiResult.Missing, Invalid = ApiResult.Invalid, Unreadable = ApiResult.Unreadable,
            Malformed = ApiResult.Malformed, Unavailable = ApiResult.Unavailable;
        /// <summary>The selected source changed during the read.</summary>
        public static readonly string Stale = ApiResult.Stale;
        /// <summary>Some sources returned usable results.</summary>
        public static readonly string Partial = ApiResult.Partial;
        /// <summary>The selected target does not exist.</summary>
        public static readonly string Absent = ApiResult.Absent;
        /// <summary>A complete row or its bookmark cannot fit the transport.</summary>
        public static readonly string Unrepresentable = ApiResult.Unrepresentable;
    }
    /// <summary>Whether the host returned a successful result.</summary>
    public bool IsOk() => Status == Ok;
    /// <summary>Whether the reply says that nothing was done: the call was refused before it was sent or before its work began.</summary>
    public bool NothingDone() => Status is Invalid or Absent or NotReady or Unsupported or NotRunning or NotTrusted or Unavailable or Stale;
    /// <summary>Whether a log was read up to a line that cannot be shown; reading it again gives the same answer.</summary>
    public bool LogDamaged() => Status is Malformed or Unrepresentable;
    /// <summary>The refusal's text when the host set one, else the diagnostic reason.</summary>
    public string? ShownReason() => Refusal is {} key ? Text.Get(key) : Reason;
}
