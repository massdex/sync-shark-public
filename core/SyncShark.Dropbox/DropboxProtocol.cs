using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>Dropbox provider facts as named constants and the sole provider-wait applicability decoder
/// (section 5.5).</summary>
public static class DropboxProtocol
{
    public const string ProviderId = "dropbox";

    // Routes.
    public const string Copy = "files/copy_v2";
    public const string CopyBatch = "files/copy_batch_v2";
    public const string CopyBatchCheck = "files/copy_batch/check_v2";
    public const string ListLinks = "sharing/list_shared_links";
    public const string CreateLink = "sharing/create_shared_link_with_settings";
    public const string Restore = "files/restore";
    public const string DownloadZip = "files/download_zip";
    public const string GetPreview = "files/get_preview";
    public const string TemporaryLink = "files/get_temporary_link";
    public const string Search = "files/search_v2", SearchContinue = "files/search/continue_v2", Thumbnails="files/get_thumbnail_batch";
    public const string ListFolder = "files/list_folder";
    public const string ListFolderContinue = "files/list_folder/continue";
    public const string ListFolderGetLatestCursor = "files/list_folder/get_latest_cursor";
    public const string GetMetadata = "files/get_metadata";
    public const string Download = "files/download";
    public const string Upload = "files/upload";
    public const string UploadSessionStart = "files/upload_session/start";
    public const string UploadSessionAppend = "files/upload_session/append_v2";
    public const string UploadSessionFinish = "files/upload_session/finish";
    public const string CreateFolder = "files/create_folder_v2";
    public const string CreateFolderBatch = "files/create_folder_batch";
    public const string CreateFolderBatchCheck = "files/create_folder_batch/check";
    public const string Delete = "files/delete_v2";
    public const string DeleteBatch = "files/delete_batch";
    public const string DeleteBatchCheck = "files/delete_batch/check";
    public const string Move = "files/move_v2";
    public const string MoveBatch = "files/move_batch_v2";
    public const string MoveBatchCheck = "files/move_batch/check_v2";
    public const string ListFolderLongpoll = "files/list_folder/longpoll";
    public const string ListRevisions = "files/list_revisions";
    public const string GetSpaceUsage = "users/get_space_usage";
    public const string GetCurrentAccount = "users/get_current_account";
    public const string UploadSessionFinishBatch = "files/upload_session/finish_batch_v2";
    internal const string AuthorizationPath = "oauth2/authorize";
    internal const string TokenPath = "oauth2/token";
    internal const string AuthorizationHost = "www.dropbox.com";
    internal const string TokenHost = "api.dropboxapi.com";


    // Documented limits.
    public const int ListPageMaximum = 2000;
    public const int DeletionHistoryHeadLimit = 1;

    // Error summary prefixes.
    /// <summary>Separates the tags inside a 409 error_summary.</summary>
    public const char ErrorSummarySeparator = '/';
    public const string PathNotFound = "path/not_found";
    public const string PathConflict = "path/conflict";
    public const string PathConflictFile = "path/conflict/file";
    public const string PathConflictFolder = "path/conflict/folder";
    public const string PathLookupNotFound = "path_lookup/not_found";
    public const string FromLookupNotFound = "from_lookup/not_found";
    public const string ToConflictFile = "to/conflict/file";
    public const string ToConflictFolder = "to/conflict/folder";
    public const string ToConflictFileAncestor = "to/conflict/file_ancestor";
    public const string PathLookup = "path_lookup";
    public const string PathWrite = "path_write";
    public const string TooManyWriteOperations = "too_many_write_operations";
    public const string TooManyRequests = "too_many_requests";
    public const string TooManyFiles = "too_many_files";
    // RelocationBatchErrorEntry and RelocationError, files.stone in the Dropbox API specification.
    public const string RelocationError = "relocation_error";
    public const string FromLookup = "from_lookup";
    public const string FromWrite = "from_write";
    public const string To = "to";
    public const string TeamFolder = "team_folder";
    public const string OperationSuppressed = "operation_suppressed";
    public const string CantCopySharedFolder = "cant_copy_shared_folder";
    public const string CantNestSharedFolder = "cant_nest_shared_folder";
    public const string CantMoveFolderIntoItself = "cant_move_folder_into_itself";
    public const string DuplicatedOrNestedPaths = "duplicated_or_nested_paths";
    public const string CantTransferOwnership = "cant_transfer_ownership";
    public const string InsufficientQuota = "insufficient_quota";
    public const string CantMoveSharedFolder = "cant_move_shared_folder";
    // async.PollError on files/delete_batch/check: an invalid job ID blocks visibly until a later check.
    public const string InvalidAsyncJobId = "invalid_async_job_id";

    // Other documented UploadError / UploadSessionFinishError member tags.
    public const string PayloadTooLarge = "payload_too_large";
    public const string ContentHashMismatch = "content_hash_mismatch";
    public const string LookupFailed = "lookup_failed";
    internal const string UploadSessionId = "upload_session_id";
    internal const string IncorrectOffset = "incorrect_offset";
    internal const string CorrectOffset = "correct_offset";
    internal const string SessionClosed = "closed";
    internal const string SessionNotClosed = "not_closed";
    internal const string SessionTooLarge = "too_large";

    // Write-error summary locations by route: upload, upload_session/finish and create_folder_v2 report under
    // path/, delete_v2 under path_write/, move_v2 under to/ (destination) and from_write/ (source).
    public const string UploadWritePrefix = "path/";
    public const string DeleteWritePrefix = "path_write/";
    public const string MoveToWritePrefix = "to/";
    public const string MoveFromWritePrefix = "from_write/";
    // Documented write-error reasons reported under those locations.
    public const string MalformedPath = "malformed_path";
    public const string DisallowedName = "disallowed_name";
    public const string NoWritePermission = "no_write_permission";
    public const string InsufficientSpace = "insufficient_space";
    public const string Conflict = "conflict";
    public const string FileAncestor = "file_ancestor";

    // Headers and values.
    public const string PathRootHeader = "Dropbox-API-Path-Root";
    internal const string UploadStyle="upload";
    internal const string DownloadStyle = "download";
    internal const string ResultHeader = "Dropbox-API-Result";
    public const string ArgHeader = "Dropbox-API-Arg";
    public const string RetryAfterHeader = "Retry-After";
    public const string BearerScheme = "Bearer";
    public const string RevisionPrefix = "rev:";
    public const string ClientModifiedFormat = "yyyy-MM-ddTHH:mm:ssZ";

    // JSON field names and tags.
    public const string ErrorSummary = "error_summary";
    public const string Error = "error";
    public const string Reason = "reason";
    public const string Tag = ".tag";
    public const string TagFile = "file";
    public const string TagFolder = "folder";
    public const string TagDeleted = "deleted";
    // https://docs.dropboxapi.com/dropbox-api/docs/detecting-changes: expired cursors return HTTP 409 reset.
    public const string TagReset = "reset";
    public const string TagSuccess = "success";
    public const string TagFailure = "failure";
    public const string TagComplete = "complete";
    public const string TagFailed = "failed";
    public const string TagInProgress = "in_progress";
    public const string TagOther = "other";
    public const string Entries = "entries";
    public const string Cursor = "cursor";
    public const string HasMore = "has_more";
    public const string Metadata = "metadata";
    public const string Id = "id";
    public const string Rev = "rev";
    public const string Size = "size";
    public const string ClientModified = "client_modified";
    public const string ContentHash = "content_hash";
    public const string PathDisplay = "path_display";
    public const string IsDownloadable = "is_downloadable";
    public const string SharingInfo = "sharing_info";
    public const string SharedFolderId = "shared_folder_id";
    public const string SessionId = "session_id";
    public const string AsyncJobId = "async_job_id";
    public const string Path = "path";
    public const string IncludeDeleted = "include_deleted";
    public const string Changes = "changes";
    public const string Backoff = "backoff";
    public const string IsDeleted = "is_deleted";
    public const string ServerDeleted = "server_deleted";
    public const string AccountId = "account_id";
    public const string RootInfo = "root_info";
    public const string RootNamespaceId = "root_namespace_id";
    public const string HomeNamespaceId = "home_namespace_id";
    public const string RetryAfter = "retry_after";

    // Tags and fields written in arguments and headers.
    public const string Root = "root";
    public const string OctetStream = "application/octet-stream";

    /// <summary>Parse one bounded reply body. A listing page is decoded by the attempt-local page decoder, never here.</summary>
    public static JsonDocument Parse(Stream response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return JsonDocument.Parse(response);
    }

    /// <summary>A JSON string's value, or null when it is not a string or cannot be unescaped (such as a lone surrogate
    /// escape): invalid Unicode is neither usable text nor evidence.</summary>
    internal static string? StringValue(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) return null;
        try { return value.GetString(); }
        catch (InvalidOperationException) { return null; } // JsonElement.GetString on a string it cannot unescape
    }

    /// <summary>The provider wait encoded by a reply, or null when it supplied none: the larger of a
    /// nonnegative Retry-After header and a nonnegative envelope.error.retry_after applies.
    /// A missing or malformed value selects no wait, not a default.</summary>
    public static TimeSpan? ProviderWait(TimeSpan? retryAfter, JsonElement envelope)
    {
        var header = retryAfter is { } supplied && supplied >= TimeSpan.Zero ? supplied : (TimeSpan?)null;
        if (envelope.ValueKind != JsonValueKind.Object || !envelope.TryGetProperty(Error, out var error) ||
            error.ValueKind != JsonValueKind.Object ||
            !error.TryGetProperty(RetryAfter, out var value) ||
            value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt64(out var seconds) ||
            seconds < 0 ||
            seconds > TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond)
            return header;
        var body = TimeSpan.FromSeconds(seconds);
        return header is { } first && first > body ? first : body;
    }

    /// <summary>A source-local provider-wait floor: the longpoll source it was given for, so unrelated work proceeds
    /// There is no account-wide floor; a stated wait binds only the call or source.</summary>
    internal readonly record struct ProviderConstraint(
        (string AccountId, string? RouteName, string? SourceIdentity) Scope,
        long StartedTimestamp, TimeSpan Duration);

    /// <summary>The longpoll cursor floor for an accepted result.backoff (applicability table row C).</summary>
    internal static ProviderConstraint? LongpollConstraintFor(
        string accountId, string sourceIdentity, TimeSpan? backoff, long startedTimestamp) =>
        backoff is { } supplied
            ? new((accountId, ListFolderLongpoll, sourceIdentity), startedTimestamp, supplied) : null;
}
