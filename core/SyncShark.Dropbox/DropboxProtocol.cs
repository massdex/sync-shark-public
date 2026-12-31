using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>Dropbox provider facts as named constants, and the one decoder of the wait a reply asks
/// for.</summary>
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
    public const string Search = "files/search_v2", SearchContinue = "files/search/continue_v2",
        Thumbnails = "files/get_thumbnail_batch";
    public const string ListFolder = "files/list_folder";
    public const string ListFolderContinue = "files/list_folder/continue";
    public const string GetMetadata = "files/get_metadata";
    public const string Download = "files/download";
    public const string Upload = "files/upload";
    public const string UploadSessionStart = "files/upload_session/start";
    public const string UploadSessionAppend = "files/upload_session/append_v2";
    public const string UploadSessionFinish = "files/upload_session/finish";
    internal const string UploadSessionStartBatch = "files/upload_session/start_batch";
    internal const string UploadSessionAppendBatch = "files/upload_session/append_batch";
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

    // Error tags.
    /// <summary>Separates the tags inside a 409 error_summary.</summary>
    public const char ErrorSummarySeparator = '/';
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
    public const string InsufficientQuota = "insufficient_quota";

    public const string LookupFailed = "lookup_failed";
    // files.stone UploadSessionAppendError: the offset up to which Dropbox has the data, and a
    // session that its last part has closed.
    internal const string IncorrectOffset = "incorrect_offset";
    internal const string CorrectOffset = "correct_offset";
    internal const string SessionClosed = "closed";

    // Documented write-error reasons.
    public const string MalformedPath = "malformed_path";
    public const string DisallowedName = "disallowed_name";
    public const string NoWritePermission = "no_write_permission";
    public const string InsufficientSpace = "insufficient_space";
    public const string Conflict = "conflict";
    public const string FileAncestor = "file_ancestor";

    // Headers and values.
    public const string PathRootHeader = "Dropbox-API-Path-Root";
    internal const string UploadStyle = "upload";
    internal const string DownloadStyle = "download";
    internal const string ResultHeader = "Dropbox-API-Result";
    public const string ArgHeader = "Dropbox-API-Arg";
    public const string BearerScheme = "Bearer";
    // files.stone ReadPath and WritePathOrId: a path may start with a file ID, a revision
    // (RemoteFacts.RevisionPrefix) or a namespace ID.
    internal const string IdPrefix = "id:";
    internal const string NamespacePrefix = "ns:";
    public const string ClientModifiedFormat = "yyyy-MM-ddTHH:mm:ssZ";

    // JSON field names and tags.
    public const string ErrorSummary = "error_summary";
    public const string Error = "error";
    public const string Reason = "reason";
    public const string Tag = ".tag";
    public const string TagFile = "file";
    public const string TagFolder = "folder";
    public const string TagDeleted = "deleted";
    // https://docs.dropboxapi.com/dropbox-api/docs/detecting-changes: expired cursors return HTTP
    // 409 reset.
    public const string TagReset = "reset";
    // https://docs.dropboxapi.com/dropbox-api/docs/technical-reference/path-root-header-modes: HTTP
    // 422 when the root namespace of the account has changed.
    internal const string InvalidRoot = "invalid_root";
    public const string TagSuccess = "success";
    public const string TagFailure = "failure";
    public const string TagComplete = "complete";
    public const string TagFailed = "failed";
    public const string TagInProgress = "in_progress";
    public const string Entries = "entries";
    internal const string Paths = "paths";
    internal const string NumSessions = "num_sessions";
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
    public const string SessionId = "session_id";
    internal const string SessionIds = "session_ids";
    public const string AsyncJobId = "async_job_id";
    public const string Path = "path";
    public const string IncludeDeleted = "include_deleted";
    public const string Changes = "changes";
    public const string Backoff = "backoff";
    public const string IsDeleted = "is_deleted";
    public const string ServerDeleted = "server_deleted";
    internal const string ServerModified = "server_modified";
    public const string AccountId = "account_id";
    internal const string AccountType = "account_type";
    internal const string AccountName = "name";
    internal const string AccountDisplayName = "display_name";
    // users.stone SpaceUsage and its allocation.
    internal const string Used = "used";
    internal const string Allocation = "allocation";
    internal const string Allocated = "allocated";
    // files.stone SearchV2Arg, SearchV2Result and GetThumbnailBatchResultData.
    internal const string SearchFileStatus = "file_status";
    internal const string SearchActiveFiles = "active";
    internal const string SearchNamesOnly = "filename_only";
    internal const string SearchMaximumResults = "max_results";
    internal const string SearchMatches = "matches";
    internal const string ThumbnailFormat = "jpeg";
    internal const string ThumbnailFit = "bestfit";
    internal const string ThumbnailData = "thumbnail";
    // files.stone GetTemporaryLinkResult and shared_links.stone ListSharedLinksResult,
    // SharedLinkMetadata.
    internal const string Link = "link";
    internal const string Links = "links";
    internal const string LinkUrl = "url";
    // The OAuth token reply.
    internal const string AccessToken = "access_token";
    internal const string RefreshToken = "refresh_token";
    internal const string ExpiresIn = "expires_in";
    internal const string Scope = "scope";
    internal const string InvalidGrant = "invalid_grant";
    public const string RootInfo = "root_info";
    public const string RootNamespaceId = "root_namespace_id";
    public const string HomeNamespaceId = "home_namespace_id";
    public const string RetryAfter = "retry_after";

    // Tags and fields written in arguments and headers.
    public const string Root = "root";
    public const string OctetStream = "application/octet-stream";

    /// <summary>A JSON string's value, or null when it is not a string or cannot be unescaped (such
    /// as a lone surrogate escape): invalid Unicode is neither usable text nor evidence.</summary>
    internal static string? StringValue(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
            return null;
        try
        {
            return value.GetString();
        }
        // JsonElement.GetString on a string it cannot unescape
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>The provider wait encoded by a reply, or null when it supplied none: the larger of
    /// a nonnegative Retry-After header and a nonnegative envelope.error.retry_after applies. A
    /// missing or malformed value selects no wait, not a default.</summary>
    public static TimeSpan? ProviderWait(TimeSpan? retryAfter, JsonElement envelope)
    {
        var header = retryAfter is { } supplied && supplied >= TimeSpan.Zero ? supplied : (
            TimeSpan?)null;
        if (envelope.ValueKind != JsonValueKind.Object
            || !envelope.TryGetProperty(Error, out var error) ||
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
}
