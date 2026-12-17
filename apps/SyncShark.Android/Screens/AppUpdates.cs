using System;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Update;

namespace SyncShark.Android.Screens;

/// <summary>Renders the current update selection and binds every action to this Settings visit.</summary>
internal sealed class AppUpdates(Main ui, CancellationToken visit)
{
    private UpdateCheck check;
    private UpdateJob selected;
    private TextView status;
    private TextView attempt;
    private Button action;
    private Button remove;
    private ProgressBar progress;
    private Action tap;

    internal void Show()
    {
        try
        {
            check = UpdateCheck.Current;
            using var installed = UpdatePackageVerifier.Installed(ui);
            ui.Label(string.Format(ui.GetString(Resource.String.update_build), installed.VersionName,
                installed.LongVersionCode, (int)ui.ApplicationInfo.TargetSdkVersion));
            attempt = ui.Label(null);
            status = ui.Label(null);
            progress = new ProgressBar(ui, null, global::Android.Resource.Attribute.ProgressBarStyleHorizontal);
            ui.Page.AddView(progress);
            action = ui.Button(null, () => Run(tap));
            remove = ui.Button(ui.GetString(Resource.String.update_remove), () => Run(Clear));
            ui.Button(ui.GetString(Resource.String.update_changelog), () => ui.Run(Changelog, visit));
            check.Changed += Render;
            visit.Register(() => check.Changed -= Render);
            Render();
        }
        catch (Exception error) when (UpdateCheck.Failure(error)) { ui.Label(ui.GetString(Resource.String.update_storage)); }
        ui.Button(ui.GetString(Resource.String.update_link), () => Run(Link));
    }

    private void Clear() => UpdateDownload.Clear(selected);
    private void Run(Action command)
    {
        if (visit.IsCancellationRequested) return;
        try { command(); }
        catch (Exception error) when (UpdateCheck.Failure(error)) { ui.Message(ui.GetString(Resource.String.update_storage)); }
    }

    private void SetAction(int text, Action command)
    {
        action.SetText(text);
        action.Enabled = command != null;
        tap = command;
    }

    private void Render()
    {
        var state = check.State;
        attempt.Text = state.Attempt is {} time ? string.Format(ui.GetString(Resource.String.update_attempt), time.ToLocalTime())
            : ui.GetString(Resource.String.update_never);
        remove.Visibility = ViewStates.Gone;
        progress.Visibility = ViewStates.Gone;
        if (state.Job is {} job) { Download(job); return; }
        if (check.Phase is int phase)
        {
            status.SetText(phase);
            progress.Visibility = ViewStates.Visible;
            progress.Indeterminate = true;
            SetAction(Resource.String.update_checking, null);
        }
        else if (state.Offer(check.Installed) is {} offer)
        {
            status.Text = Versions(offer);
            SetAction(Resource.String.update_get, () => Confirm(offer));
        }
        else
        {
            status.Text = state.Latest == null ? null : ui.GetString(Resource.String.update_current);
            SetAction(Resource.String.update_check, () => ui.Run(() => check.Run(Feedback, visit), visit));
        }
    }

    private void Download(UpdateJob job)
    {
        var sample = check.Progress;
        selected = job;
        if (job.Failed)
        {
            status.SetText(Resource.String.update_failed);
            SetAction(Resource.String.update_retry, () => {
                Clear();
                if (check.State.Offer(check.Installed) is {} offer) Confirm(offer);
                else ui.Run(() => check.Run(Feedback, visit), visit);
            });
        }
        else if (sample?.Id != job.Id)
        {
            status.SetText(Resource.String.update_storage);
            SetAction(Resource.String.update_clear, Clear);
        }
        else if (sample.Pending)
        {
            progress.Visibility = ViewStates.Visible;
            var fraction = sample.Fraction;
            progress.Indeterminate = fraction == null;
            if (fraction is double part) progress.Progress = (int)(part * progress.Max);
            status.Text = Versions(job.Asset) + System.Environment.NewLine + Telemetry(sample, fraction);
            SetAction(Resource.String.cancel, Clear);
        }
        else if (sample.Complete)
        {
            status.Text = Versions(job.Asset) + System.Environment.NewLine + ui.GetString(Resource.String.update_ready);
            remove.Visibility = ViewStates.Visible;
            SetAction(Resource.String.update_install, () => ui.StartActivity(UpdateInstallActivity.For(ui, job.Id)));
        }
    }

    private string Telemetry(UpdateDownloadState sample, double? part)
    {
        var label = sample.Stalled ? Resource.String.update_stalled : sample.Status switch {
            DownloadStatus.Paused => Resource.String.update_paused,
            DownloadStatus.Pending => Resource.String.update_pending,
            _ => Resource.String.update_running
        };
        var text = ui.GetString(label);
        if (part is double fraction) text += " · " + fraction.ToString("P0");
        if (sample.Rate > 0) text += string.Format(ui.GetString(Resource.String.update_speed), SyncShark.Host.Presentation.ClientText.FormatSize((ulong)sample.Rate));
        if (sample.Seconds is double seconds) text += string.Format(ui.GetString(Resource.String.update_eta), seconds);
        return text;
    }

    private string Versions(AndroidRelease release) => string.Format(ui.GetString(Resource.String.update_versions), check.Installed, release.Version);
    private void Confirm(AndroidRelease offer)
    {
        var notes = string.IsNullOrWhiteSpace(offer.Notes) ? ui.GetString(Resource.String.update_no_notes) : offer.Notes;
        DetailSheet.Confirmation(ui).SetTitle(Versions(offer)).SetMessage(notes)
            .SetPositiveButton(Resource.String.update_both, (_, _) => Run(() => UpdateDownload.Start(offer, true)))
            .SetNeutralButton(Resource.String.update_only, (_, _) => Run(() => UpdateDownload.Start(offer, false)))
            .SetNegativeButton(Resource.String.not_now, (_, _) => { }).Show();
    }

    private async Task Changelog()
    {
        try
        {
            var notes = await check.Notes(visit);
            if (visit.IsCancellationRequested) return;
            DetailSheet.Confirmation(ui).SetTitle(Resource.String.update_changelog)
                .SetMessage(string.IsNullOrWhiteSpace(notes) ? ui.GetString(Resource.String.update_no_notes) : notes)
                .SetPositiveButton(Resource.String.close, (_, _) => { }).Show();
        }
        catch (Exception error) when (UpdateCheck.Failure(error)) { Feedback(Resource.String.update_notes_failed); }
    }

    private void Feedback(int message)
    {
        if (visit.IsCancellationRequested) return;
        if (message == Resource.String.update_current) ui.Message(ui.GetString(message));
        else DetailSheet.Confirmation(ui).SetTitle(Resource.String.app_updates).SetMessage(message)
            .SetPositiveButton(Resource.String.update_link, (_, _) => Run(Link)).SetNegativeButton(Resource.String.close, (_, _) => { }).Show();
    }

    private void Link() => ui.StartActivity(new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(AndroidReleaseFeed.Releases)));
}
