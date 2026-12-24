#nullable enable
using System;
using System.Threading;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Widget;
using AndroidX.AppCompat.App;
using SyncShark.Android.Screens;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;
using static SyncShark.Cli.Shared.ReleaseMetadata;
using SystemSettings = Android.Provider.Settings;

namespace SyncShark.Android.Update;

/// <summary>Owns the user-requested verification, per-source permission and Android confirmation handoff.</summary>
// A turned or resized screen keeps this instance, so the running check goes on instead of ending with it.
[Activity(Exported = false, Theme = "@style/ShellTheme", ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize |
    ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.KeyboardHidden)]
public sealed class UpdateInstallActivity : AppCompatActivity
{
    private readonly CancellationTokenSource lifetime = new();
    private TextView stage = null!;
    private UpdateJob? selected;
    private bool waiting;
    private bool verifying;
    private const int PermissionRequest = 1; // This screen has only the install-source settings result.

    internal static Intent For(Context context, long id) => new Intent(context, typeof(UpdateInstallActivity))
        .SetIdentifier(id.ToString())!.PutExtra(DownloadManager.ExtraDownloadId, id)!;

    /// <summary>Binds this installation to its originating download.</summary>
    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        stage = new TextView(this) { Gravity = global::Android.Views.GravityFlags.Center };
        SetContentView(stage);
        if (UpdateInstallResult.Owner != null) { Finish(); LogFiles.Result(nameof(UpdateInstallActivity), ApiResult.Refused); return; }
        waiting = state?.GetBoolean(nameof(waiting)) == true;
        try
        {
            var updates = UpdateSelection.Current;
            var job = updates.State.Job;
            if (job == null || job.Asset.Version <= updates.Installed || job.Id != Intent!.GetLongExtra(DownloadManager.ExtraDownloadId, -1) || !UpdateDownload.Complete(updates, job)) throw Invalid();
            if (job.Session is int previous) UpdateInstallerSession.Abandon(previous);
            selected = job with { InstallWhenReady = false, Session = null };
            if (selected != job) updates.Select(job, selected);
            UpdateInstallResult.Owner = this;
            UpdateDownloadReceiver.Dismiss(job);
        }
        catch (Exception error) when (UpdateFailure.Explains(error))
        {
            UpdateFailure.Log(nameof(UpdateInstallActivity), error);
            Fail(Resource.String.update_verify_failed);
        }
    }

    /// <summary>Preserves the outstanding system permission request.</summary>
    protected override void OnSaveInstanceState(Bundle state)
    {
        state.PutBoolean(nameof(waiting), waiting);
        base.OnSaveInstanceState(state);
    }

    /// <summary>Verifies the selected APK upon entry and return from system settings.</summary>
    protected override void OnResume()
    {
        base.OnResume();
        if (selected is {} job && !waiting && !verifying && !lifetime.IsCancellationRequested) Verify(job);
    }

    /// <summary>Cancel an interrupted verification, except during the permission round trip.</summary>
    protected override void OnStop()
    {
        if (!waiting && !IsFinishing)
        {
            lifetime.Cancel();
            Finish();
        }
        base.OnStop();
    }

    /// <summary>Releases the installer callback and cancels verification.</summary>
    protected override void OnDestroy()
    {
        if (UpdateInstallResult.Owner == this) UpdateInstallResult.Owner = null;
        lifetime.Cancel();
        lifetime.Dispose();
        base.OnDestroy();
    }

    private async void Verify(UpdateJob job)
    {
        verifying = true;
        stage.SetText(Resource.String.update_verifying);
        try
        {
            if (!PackageManager!.CanRequestPackageInstalls())
            {
                stage.SetText(Resource.String.update_allow);
                waiting = true;
                FolderAccess.OpenSettings(this, SystemSettings.ActionManageUnknownAppSources, PermissionRequest);
                LogFiles.Result(nameof(PermissionRequest), LogLine.Requested);
                return;
            }
            var token = lifetime.Token;
            await UpdateArtifact.Verify(UpdateSelection.Current, job, stream => {
                if (UpdateForeground.Visible != this) throw Invalid();
                stage.SetText(Resource.String.update_submitting);
                return UpdateInstallerSession.Submit(UpdateSelection.Current, job, stream, token);
            }, token);
        }
        catch (Exception error) when (UpdateFailure.Explains(error))
        {
            UpdateFailure.Log(nameof(UpdateInstallActivity), error);
            Fail(Resource.String.update_verify_failed);
        }
    }

    /// <summary>Handles denial before verification can resume.</summary>
    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != PermissionRequest || !waiting || lifetime.IsCancellationRequested) return;
        waiting = verifying = false;
        var allowed = PackageManager!.CanRequestPackageInstalls();
        LogFiles.Result(nameof(PermissionRequest), allowed ? ApiResult.Ok : ApiResult.Refused);
        if (allowed) return;
        Fail(Resource.String.update_allow);
    }

    internal void Fail(int message)
    {
        if (IsFinishing || IsDestroyed || lifetime.IsCancellationRequested) return;
        lifetime.Cancel();
        stage.SetText(message);
        DetailSheet.Confirmation(this).SetTitle(ClientText.Get(ClientKey.UpdatesTitle)).SetMessage(message)
            .SetPositiveButton(Resource.String.close, (_, _) => Finish())!.SetCancelable(false)!.Show();
    }
}
