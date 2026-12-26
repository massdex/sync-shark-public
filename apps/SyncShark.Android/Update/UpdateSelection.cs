using System;
using System.IO;
using Android.App;
using SyncShark.Android.Storage;
using static SyncShark.Cli.Shared.ReleaseMetadata;

namespace SyncShark.Android.Update;

/// <summary>Owns the one saved offer and selected job, and that job's live progress.</summary>
internal sealed class UpdateSelection(string path, Version installed)
{
    private static UpdateSelection? current;
    internal static UpdateSelection Current => current ??= Open();
    internal Version Installed => installed;
    internal UpdateState State { get; private set; } = UpdateState.Read(path);
    internal UpdateDownloadState? Progress { get; private set; }
    internal event Action? Changed;

    private static UpdateSelection Open()
    {
        var context = Application.Context;
        using var info = UpdatePackageVerifier.Installed(context);
        return new(Path.Combine(FolderAccess.DataRoot(context), "app-update.json"), Stable(info.VersionName));
    }

    private void Save(UpdateState next)
    {
        next.Save(path);
        State = next;
    }

    /// <summary>Saves the time of a check as it starts, so that a check without an answer counts too.</summary>
    internal void Begin()
    {
        Save(State with { Attempt = DateTimeOffset.UtcNow });
        Changed?.Invoke();
    }

    internal void Accept(AndroidRelease release)
    {
        Save(State with { Latest = release });
        Changed?.Invoke();
    }

    internal void Select(UpdateJob? expected, UpdateJob? next)
    {
        Save(State.Job == expected ? State with { Job = next } : throw Invalid());
        if (next == null) Progress = null;
        Changed?.Invoke();
    }

    /// <summary>Clears the selected job's request to install when a sample completes it, before the installer starts;
    /// true only for that call, so each finished download starts the installer once.</summary>
    internal bool Launch(UpdateJob job, UpdateDownloadState sample)
    {
        if (State.Job != job || !job.Launch(sample)) return false;
        Select(job, job with { InstallWhenReady = false });
        return true;
    }

    /// <summary>Shows a sample only while its job is the selected one; a late answer about a replaced job is dropped.</summary>
    internal bool Display(UpdateJob job, UpdateDownloadState sample)
    {
        if (State.Job != job) return false;
        Progress = sample;
        Changed?.Invoke();
        return true;
    }
}
