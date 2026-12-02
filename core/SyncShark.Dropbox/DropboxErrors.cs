using System.Net;
using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>Classifies wire evidence without treating arbitrary detail text as an error tag.</summary>
public static class DropboxErrors
{
    private const string NotFound = "not_found";
    private const string IncorrectRev = "incorrect_rev";

    internal static JsonElement Field(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) ? field : default;
    internal static string? Union(JsonElement node) => StringValue(Field(node, Tag));
    internal static bool MissingRead(string route, HttpStatusCode status, JsonElement body)
    {
        if (status != HttpStatusCode.Conflict || route is not (GetMetadata or ListRevisions or ListFolder or ListFolderContinue)) return false;
        var error = Field(body, Error);
        return Union(error) == DropboxProtocol.Path && Union(Field(error, DropboxProtocol.Path)) == NotFound;
    }
    internal static bool NamespaceBusy(JsonElement envelope)
    {
        var error = Field(envelope, Error);
        return Union(Field(error, Reason)) == TooManyWriteOperations || Union(error) == TooManyWriteOperations ||
            (error.ValueKind == JsonValueKind.Undefined && StringValue(Field(envelope, ErrorSummary))?.Split('/')[0] == TooManyWriteOperations);
    }
    internal static WriteResult Failure(Outcome outcome, TextKey key, TimeSpan? wait = null) => new(outcome, null, key.ToString(), wait);
    internal static WriteResult Unknown => Failure(Outcome.Lost, TextKey.FailDropboxOutcomeUnknown);
    public static WriteResult Classify(HttpStatusCode status, JsonElement body, bool write, TimeSpan? wait = null)
    {
        if (status == HttpStatusCode.TooManyRequests) return Failure(Outcome.Transient, NamespaceBusy(body) ? TextKey.WaitTooManyWrites : TextKey.WaitTooManyRequests, wait);
        if (status == HttpStatusCode.Conflict) return Member(Field(body, Error));
        if ((int)status >= 500 || status == HttpStatusCode.RequestTimeout)
            return write ? Unknown : Failure(Outcome.Transient, TextKey.DropboxRefused, wait);
        return Failure(Outcome.Permanent, TextKey.DropboxRefused);
    }
    public static WriteResult Member(JsonElement error)
    {
        while (Union(error) is { } tag)
        {
            switch (tag)
            {
                case DropboxProtocol.Path: case PathLookup: case PathWrite: case FromLookup: case FromWrite: case To: case LookupFailed: case RelocationError:
                    error = Field(error, tag); continue;
                case Conflict:
                    return Union(Field(error, Conflict)) switch {
                        TagFile or TagFolder => Failure(Outcome.Changed, TextKey.FailChanged),
                        FileAncestor => Failure(Outcome.Permanent, TextKey.ClashNameTaken), _ => Unknown };
                case NotFound: case IncorrectRev: return Failure(Outcome.Changed, TextKey.FailChanged);
                case TooManyWriteOperations: return Failure(Outcome.Transient, TextKey.WaitTooManyWrites);
                case TooManyFiles: return Failure(Outcome.Permanent, TextKey.FailDropboxTooManyFiles);
                case NoWritePermission: return Failure(Outcome.Permanent, TextKey.FailDropboxNoPermission);
                case InsufficientSpace: case InsufficientQuota: return Failure(Outcome.Permanent, TextKey.FailDropboxNoSpace);
                case MalformedPath: case DisallowedName: return Failure(Outcome.Permanent, TextKey.FailDropboxNameRejected);
                default: return Failure(Outcome.Permanent, TextKey.DropboxRefused);
            }
        }
        return Unknown;
    }
}
