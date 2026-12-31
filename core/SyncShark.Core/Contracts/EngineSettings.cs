namespace SyncShark.Core.Contracts;

/// <summary>Every tunable. Values come only from engine-settings.json (embedded); nothing has a default in code.</summary>
/// <param name="CaseRenameSuffix">Marks the name in between while Dropbox changes only a name's capitals.</param>
/// <param name="LogRetentionDays">Days a run log is kept. Source: owner decision, 30 days.</param>
/// <param name="DefaultFirstRunPolicy">How the app default first sync treats files that differ.</param>
/// <param name="InitialLimiterLevel">Dropbox transfers admitted at once before the first result raises the level. Source: 1, the lowest level that admits any.</param>
/// <param name="DefaultIgnoreRules">The global ignore rules a new settings file starts with.</param>
/// <param name="LogBufferCharacters">Characters of routine log lines held before a write. No source is recorded for the value.</param>
/// <param name="StoreBatchRows">Rows per scan save transaction, which is also the scan queue's bounded in-flight
/// window. It is the store's write batch size: a listing-sized queue is committed in chunks, never held whole.
/// No source is recorded for the value.</param>
public sealed record EngineSettings(string CaseRenameSuffix,
    int LogRetentionDays, FirstRunPolicy DefaultFirstRunPolicy,
    int InitialLimiterLevel, string DefaultIgnoreRules, int LogBufferCharacters, int StoreBatchRows)
{
    /// <summary>How the app default first sync treats items on one side only.</summary>
    public OneSidePolicy DefaultOneSidePolicy { get; init; }
    /// <summary>Rows read per page. Source: owner decision, a list holds 100 rows at a time.</summary>
    public int StoragePageSize { get; init; }
    /// <summary>Retry delays when the transport proves that no effect occurred.</summary>
    public BackoffSettings Backoff { get; init; } = null!;
    /// <summary>Retry timing and jitter from the settings resource.</summary>
    public sealed record BackoffSettings(double InitialBackoffSeconds, double BackoffMultiplier,
        double BackoffJitter, double MaximumBackoffSeconds)
    {
        /// <summary>The adopted retry schedule after a failure that supplied no positive provider wait.</summary>
        public TimeSpan RetryDelay(int failures) => RetryDelay(failures, Random.Shared.NextDouble);

        /// <summary>The adopted schedule with an explicit sample in [0,1]; the first delay is exact, later nominal delays
        /// cap before jitter and then take a symmetric offset (96-144 s at the 120 s cap with 0.2 jitter).</summary>
        public TimeSpan RetryDelay(int failures, Func<double> sample)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(failures);
            ArgumentNullException.ThrowIfNull(sample);
            // Retry parameters follow the gRPC Connection Backoff Protocol: https://github.com/grpc/grpc/blob/master/doc/connection-backoff.md
            if (failures <= 0) return TimeSpan.FromSeconds(InitialBackoffSeconds);
            var nominal = Math.Min(InitialBackoffSeconds * Math.Pow(BackoffMultiplier, failures),
                MaximumBackoffSeconds);
            var offset = (2 * sample() - 1) * BackoffJitter * nominal;
            return TimeSpan.FromSeconds(nominal + offset);
        }
    }
    /// <summary>Not a tunable: the clock that receipt remainders and refusal waits read; System in production, a test's fake in checks.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;
    /// <summary>Desktop diagnostic file cap, from FileLogTraceListener.MaxFileSize.</summary>
    public int DiagnosticLogMaxBytes { get; init; }
    /// <summary>Free space retained by Desktop diagnostics, from FileLogTraceListener.ReserveDiskSpace.</summary>
    public int DiagnosticDiskReserveBytes { get; init; }
    /// <summary>Chunk size for log readers. Source: 4096 bytes, the default buffer FileStream documents.</summary>
    public int LogReadBufferBytes { get; init; }
    /// <summary>Buffer for copying a stream. Source: 81,920 bytes, the default Microsoft Learn documents for Stream.CopyToAsync(Stream, int, CancellationToken).</summary>
    public int StreamCopyBufferBytes { get; init; }
    /// <summary>A quiet run reports that it is still working after this long. No source is recorded for the value.</summary>
    public int QuietSeconds { get; init; }
    /// <summary>Byte capacity for one journal read, at least one USN record page. No source is recorded for the value.</summary>
    public int JournalPageBufferBytes { get; init; }
    /// <summary>Time allowed to open a Dropbox connection, not a read or transfer limit. Source: dropbox-sdk-java HttpRequestor.DEFAULT_CONNECT_TIMEOUT_MILLIS, 20 s.</summary>
    public int DropboxConnectAllowanceSeconds { get; init; }
    /// <summary>Time allowed for the incumbent host probe and a client command to open the local pipe, not a read or transfer limit. No source is recorded for the value; it was carried over from the first local connection.</summary>
    public int HostPipeConnectTimeoutMilliseconds { get; init; }
    /// <summary>How long before expiry an access token is refreshed. Source: the documented policy of both official Dropbox SDKs, 5 minutes (https://github.com/dropbox/dropbox-sdk-java/blob/03eb97984df6/core/src/main/java/com/dropbox/core/oauth/DbxCredential.java#L42-L45; https://github.com/dropbox/dropbox-sdk-python/blob/a8abfc98d76a/dropbox/dropbox_client.py#L52); an SDK policy, not a service contract or a runtime measurement.</summary>
    public int TokenRefreshMarginMinutes { get; init; }
    /// <summary>Days the recovery bin keeps an item unless the user chooses otherwise. Source: owner decision, 30 days.</summary>
    public int RecycleBinTrimDays { get; init; }
    /// <summary>Gigabytes the recovery bins of all drives hold together unless the user chooses otherwise. Source: owner decision, 100 GB.</summary>
    public int RecycleBinMaxGigabytes { get; init; }
    /// <summary>Bytes of a run log that one piece in the device history covers. Every device numbers pieces by it, so pieces already sent keep their meaning only while it stays. Source: the approved design of the device history, 256 KB, chosen from a replay of 16 days of logs.</summary>
    public int DeviceHistoryPieceBytes { get; init; }
    /// <summary>Minutes between two tries to send this device's history to one account when no device asks for it. Source: the approved design of the device history, 5 minutes, chosen from the same replay.</summary>
    public int DeviceHistorySendMinutes { get; init; }
}
