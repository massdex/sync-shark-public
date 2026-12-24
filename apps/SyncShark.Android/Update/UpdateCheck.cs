#nullable enable
using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Update;

/// <summary>Runs one release check at a time and hands its answer to the saved selection.</summary>
internal sealed class UpdateCheck(UpdateSelection updates, AndroidReleaseFeed feed)
{
    private static UpdateCheck? current;
    internal static UpdateCheck Current => current ??= new(UpdateSelection.Current, AndroidReleaseFeed.Default);
    internal int? Phase { get; private set; }
    internal event Action? Changed;

    private void Show(int? phase)
    {
        Phase = phase;
        Changed?.Invoke();
    }

    internal async Task Run(Action<int>? feedback = null, CancellationToken visit = default)
    {
        if (Phase.HasValue) return;
        Show(Resource.String.update_tags);
        int? message = null;
        try
        {
            // A visit owns the answer, not the lifetime of the app-wide request.
            var release = await feed.Latest(() => Show(Resource.String.update_release), CancellationToken.None);
            updates.Accept(release);
            if (updates.State.Offer(updates.Installed) == null) message = Resource.String.update_current;
            LogFiles.Result(nameof(UpdateCheck), ApiResult.Ok, detail: release.Version.ToString());
        }
        catch (Exception error) when (UpdateFailure.Explains(error))
        {
            UpdateFailure.Log(nameof(UpdateCheck), error);
            message = error switch
            {
                HttpRequestException or OperationCanceledException => Resource.String.update_network,
                IOException or UnauthorizedAccessException => Resource.String.update_storage,
                _ => Resource.String.update_invalid
            };
        }
        finally { Show(null); }
        if (message.HasValue && !visit.IsCancellationRequested) feedback?.Invoke(message.Value);
    }

    internal Task<string?> Notes(CancellationToken visit) => feed.Notes(updates.Installed, updates.State.Latest, visit);
}
