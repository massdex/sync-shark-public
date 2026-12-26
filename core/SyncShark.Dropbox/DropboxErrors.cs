using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>Classifies wire evidence without treating arbitrary detail text as an error
/// tag.</summary>
public static class DropboxErrors
{
    private const string NotFound = "not_found";
    private const string IncorrectRev = "incorrect_rev";

    internal static JsonElement Field(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) ? field
        : default;
    internal static string? Union(JsonElement node) => StringValue(Field(node, Tag));
    internal static bool MissingRead(string route, HttpStatusCode status, JsonElement body)
    {
        if (status != HttpStatusCode.Conflict
            || route is not (GetMetadata or ListRevisions or ListFolder or ListFolderContinue))
            return false;
        var error = Field(body, Error);
        return Union(error) == DropboxProtocol.Path
            && Union(Field(error, DropboxProtocol.Path)) == NotFound;
    }
    internal static bool NamespaceBusy(JsonElement envelope)
    {
        var error = Field(envelope, Error);
        string? reason = Union(Field(error, Reason)), tag = Union(error);
        // The summary speaks for an error without a tag, also one that was cut before its tag.
        return reason == TooManyWriteOperations || tag == TooManyWriteOperations
            || ((reason ?? tag) == null && StringValue(Field(envelope, ErrorSummary))?.Split(
                ErrorSummarySeparator)[0] == TooManyWriteOperations);
    }
    internal static WriteResult Failure(Outcome outcome, TextKey key, TimeSpan? wait = null) =>
        new(outcome, null, key.ToString(), wait);
    internal static WriteResult Unknown => Failure(Outcome.Lost, TextKey.FailDropboxOutcomeUnknown);
    /// <summary>The account's root namespace is no longer the one this connection is bound to; its
    /// pairs stop until the user connects the account again.</summary>
    internal static RemoteReadStoppedException AccountMoved =>
        new(TextKey.AccountMoved, Text.Get(TextKey.AccountMoved));
    /// <summary>What Dropbox answered, for the log: the status and the tags, never its text, which
    /// can hold a path.</summary>
    internal static string Answer(HttpStatusCode status, JsonElement body) =>
        string.Join(ErrorSummarySeparator, new[] {
            ((int)status).ToString(CultureInfo.InvariantCulture), Union(body),
            Union(Field(body, TagFailed)), Union(Field(body, Error)), Union(Field(Field(body, Error),
            Reason)) }.Where(part => part != null));
    /// <summary>The answer a refused read carries, or the kind of failure when there was
    /// none.</summary>
    internal static string Answer(Exception error) =>
        (error as DropboxRefusedException)?.Answer ?? error.GetType().Name;
    /// <summary>Whether a read got no usable answer because the connection or the reply broke off, so
    /// asking again may succeed. A failure on this device is not one.</summary>
    internal static bool Unanswered(Exception error) => error is HttpRequestException refused
        ? refused.StatusCode is not { } status
            || Classify(status, default, false).Outcome == Outcome.Transient
        : error is HttpIOException or JsonException or EndOfStreamException
            || error.GetBaseException() is SocketException or TimeoutException;
    /// <summary>What a refused request means: retry, changed, permanent, or for a write an unknown
    /// effect.</summary>
    public static WriteResult Classify(HttpStatusCode status, JsonElement body, bool write,
        TimeSpan? wait = null)
    {
        if (status == HttpStatusCode.TooManyRequests)
            return Failure(Outcome.Transient, NamespaceBusy(body) ? TextKey.WaitTooManyWrites
                : TextKey.WaitTooManyRequests, wait);
        if (status == HttpStatusCode.Conflict)
            return Member(Field(body, Error));
        if ((int)status >= 500 || status == HttpStatusCode.RequestTimeout)
            return write ? Unknown : Failure(Outcome.Transient, TextKey.DropboxRefused, wait);
        return Failure(Outcome.Permanent, TextKey.DropboxRefused);
    }
    /// <summary>What one Dropbox error means, following its tags to the innermost reason.</summary>
    // One table: one row for each error tag, so its length is the number of tags.
    public static WriteResult Member(JsonElement error)
    {
        while (Union(error) is { } tag)
        {
            switch (tag)
            {
                case DropboxProtocol.Path:
                    // files/upload writes the reason beside this tag, every other route nests it
                    // below the tag.
                    error = Field(error, tag) is { ValueKind: not JsonValueKind.Undefined } nested
                        ? nested : Field(error, Reason);
                    continue;
                case PathLookup:
                case PathWrite:
                case FromLookup:
                case FromWrite:
                case To:
                case LookupFailed:
                case RelocationError:
                    error = Field(error, tag);
                    continue;
                case Conflict:
                    return Union(Field(error, Conflict)) switch
                    {
                        TagFile or TagFolder => Failure(Outcome.Changed, TextKey.ClashNameTaken),
                        FileAncestor => Failure(Outcome.Permanent, TextKey.ClashNameTaken),
                        _ => Unknown
                    };
                case NotFound:
                case IncorrectRev:
                    return Failure(Outcome.Changed, TextKey.FailChanged);
                case TooManyWriteOperations:
                    return Failure(Outcome.Transient, TextKey.WaitTooManyWrites);
                case TooManyFiles:
                    return Failure(Outcome.Permanent, TextKey.FailDropboxTooManyFiles);
                case NoWritePermission:
                    return Failure(Outcome.Permanent, TextKey.FailDropboxNoPermission);
                case InsufficientSpace:
                case InsufficientQuota:
                    return Failure(Outcome.Permanent, TextKey.FailDropboxNoSpace);
                case MalformedPath:
                case DisallowedName:
                    return Failure(Outcome.Permanent, TextKey.FailDropboxNameRejected);
                default:
                    return Failure(Outcome.Permanent, TextKey.DropboxRefused);
            }
        }
        return Unknown;
    }
}
