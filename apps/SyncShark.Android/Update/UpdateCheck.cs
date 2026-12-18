using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using SyncShark.Android.Storage;
using static SyncShark.Cli.Shared.ReleaseMetadata;

namespace SyncShark.Android.Update;

/// <summary>Serializes the screen and completion receiver's changes to the one saved offer and selection.</summary>
internal sealed class UpdateCheck(string path, AndroidReleaseFeed feed, Version installed)
{
    private static UpdateCheck instance;
    internal static UpdateCheck Current => instance ??= Create();
    internal Version Installed => installed;
    internal UpdateState State { get; private set; } = UpdateState.Read(path);
    internal int? Phase { get; private set; }
    internal UpdateDownloadState Progress { get; private set; }
    internal event Action Changed;

    private static UpdateCheck Create()
    {
        var context = Application.Context;
        using var info = UpdatePackageVerifier.Installed(context);
        return new(Path.Combine(FolderAccess.DataRoot(context), "app-update.json"),
            new AndroidReleaseFeed(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })), Stable(info.VersionName));
    }

    private void Save(UpdateState state)
    {
        state.Save(path);
        State = state;
        Changed?.Invoke();
    }

    internal void Select(UpdateJob expected, UpdateJob next)
    {
        if (State.Job != expected) throw Invalid();
        if (next == null) Progress = null;
        Save(State with { Job = next });
    }

    internal void Display(UpdateDownloadState sample)
    {
        Progress = sample;
        Changed?.Invoke();
    }

    private void Show(int? phase)
    {
        Phase = phase;
        Changed?.Invoke();
    }

    internal static bool Failure(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or FormatException
        or KeyNotFoundException or Java.Lang.RuntimeException or Java.IO.IOException
        or global::Android.Content.PM.PackageManager.NameNotFoundException or System.Security.Cryptography.CryptographicException;

    internal async Task Run(Action<int> feedback = null, CancellationToken visit = default)
    {
        if (Phase.HasValue) return;
        Show(Resource.String.update_tags);
        int? message = null;
        try
        {
            Save(State with { Attempt = DateTimeOffset.UtcNow });
            // A visit owns the answer, not the lifetime of the app-wide request.
            var release = await feed.Latest(() => Show(Resource.String.update_release), CancellationToken.None);
            Save(State with { Latest = release });
            if (State.Offer(installed) == null) message = Resource.String.update_current;
        }
        catch (Exception error) when (Failure(error))
        {
            message = error switch {
                HttpRequestException or OperationCanceledException => Resource.String.update_network,
                IOException or UnauthorizedAccessException => Resource.String.update_storage,
                _ => Resource.String.update_invalid
            };
        }
        finally { Show(null); }
        if (message.HasValue && !visit.IsCancellationRequested) feedback?.Invoke(message.Value);
    }

    internal Task<string> Notes(CancellationToken visit) => feed.Notes(installed, State.Latest, visit);
}
