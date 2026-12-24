#nullable enable
using System;
using Android.App;

namespace SyncShark.Android.Update;

/// <summary>One selected Android job's progress, with rates measured only between its own samples.</summary>
internal sealed record UpdateDownloadState(long Id, DownloadStatus Status, long Bytes, long Total, long Modified, long Sampled)
{
    // Reference Android updater 2.0.3, MainActivity:2214-2219, weights the latest advance at 35%.
    private static readonly double StallMilliseconds = TimeSpan.FromSeconds(
        Application.Context.Resources!.GetInteger(Resource.Integer.update_stall_seconds)).TotalMilliseconds;
    private const double Recent = 0.35;
    /// <summary>The sample of a job whose download Android no longer has or could not report.</summary>
    internal static UpdateDownloadState Unavailable(UpdateJob job) => new(job.Id, default, default, default, default, default);
    private long? LastAdvance { get; init; }
    /// <summary>Android's reason code for a failed or paused transfer, for the log.</summary>
    internal long Reason { get; init; }
    internal double Rate { get; private init; }
    internal bool Pending => Status is DownloadStatus.Pending or DownloadStatus.Running or DownloadStatus.Paused;
    internal bool Complete => Status == DownloadStatus.Successful;
    internal bool Stalled => Pending && Modified > 0 && Sampled - Modified >= StallMilliseconds;
    internal double? Fraction => Total > 0 ? (double)Math.Clamp(Bytes, default(long), Total) / Total : null;
    internal double? Seconds => Rate > 0 && Total >= Bytes && !Stalled ? (Total - Bytes) / Rate : null;

    internal UpdateDownloadState Measure(UpdateDownloadState? previous)
    {
        // Only a sample of a running transfer carries a time and a byte count to measure from.
        if (previous is not { Pending: true } || previous.Id != Id || !Pending || Stalled || Bytes < previous.Bytes) return this;
        var since = previous.LastAdvance ?? previous.Sampled;
        if (Bytes == previous.Bytes || Sampled <= since)
            return this with { Rate = previous.Rate, LastAdvance = since };
        var speed = (Bytes - previous.Bytes) / TimeSpan.FromMilliseconds(Sampled - since).TotalSeconds;
        return this with { Rate = previous.Rate > 0 ? previous.Rate * (1 - Recent) + speed * Recent : speed };
    }
}
