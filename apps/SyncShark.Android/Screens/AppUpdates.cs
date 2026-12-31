using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Android.Update;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Renders the current update selection and binds every action to this Settings visit.</summary>
internal sealed class AppUpdates(Main ui, LinearLayout card, CancellationToken visit)
{
    private UpdateCheck check = null!;
    private UpdateSelection updates = null!;
    private UpdateJob? selected;
    private View next = null!;
    private View remove = null!;
    private Action? tap;

    internal void Show()
    {
        try
        {
            check = UpdateCheck.Current;
            updates = UpdateSelection.Current;
            using var installed = UpdatePackageVerifier.Installed(ui);
            SettingsCard.Row(card, ClientText.Get(ClientKey.InstalledVersion), string.Format(ui.GetString(Resource.String.update_build), installed.VersionName,
                installed.LongVersionCode, (int)ui.ApplicationInfo!.TargetSdkVersion));
            next = SettingsCard.Row(card, ClientText.Get(ClientKey.CheckForUpdates), null, GlyphPaths.Refresh, () => Run(() => tap?.Invoke()));
            remove = SettingsCard.Row(card, ui.GetString(Resource.String.update_remove), null, GlyphPaths.Discard, () => Run(Clear));
            SettingsCard.Row(card, ui.GetString(Resource.String.update_changelog), null, GlyphPaths.Next, () => ui.Run(Changelog, visit));
            check.Changed += Render;
            updates.Changed += Render;
            visit.Register(() =>
            {
                check.Changed -= Render;
                updates.Changed -= Render;
            });
            Render();
        }
        catch (Exception error) when (UpdateFailure.Explains(error))
        {
            UpdateFailure.Log(nameof(AppUpdates), error);
            SettingsCard.Note(card, ui.GetString(Resource.String.update_storage));
        }
        SettingsCard.Row(card, ui.GetString(Resource.String.update_link), ui.GetString(Resource.String.opens_github), GlyphPaths.External, Link);
    }

    private void Clear()
    {
        if (selected is {} job) UpdateDownload.Clear(updates, job);
    }

    private void Run(Action command, int failure = Resource.String.update_storage)
    {
        if (visit.IsCancellationRequested) return;
        try { command(); }
        catch (Exception error) when (UpdateFailure.Explains(error))
        {
            UpdateFailure.Log(nameof(AppUpdates), error);
            ui.Message(ui.GetString(failure));
        }
    }

    // The row of the next step: what a tap does, when the last check was, how things stand, and the bar while something runs.
    private void Offer(string title, string sign, Action? command, string? status, bool busy = false, double? part = null)
    {
        tap = command;
        next.Enabled = command != null;
        var checkedAt = updates.State.Attempt is {} time ? string.Format(ui.GetString(Resource.String.update_attempt), time.ToLocalTime())
            : ui.GetString(Resource.String.update_never);
        SettingsCard.Say(next, title, status == null ? checkedAt : checkedAt + System.Environment.NewLine + status, sign);
        next.FindViewById<ProgressBar>(Resource.Id.row_progress)!.Indeterminate = busy && part == null;
        ListRow.Progress(next, busy ? part ?? 0 : null);
    }

    private void Render()
    {
        var state = updates.State;
        remove.Visibility = ViewStates.Gone;
        if (state.Job is {} job) { Download(job); return; }
        if (check.Phase is int phase) Offer(ui.GetString(Resource.String.update_checking), GlyphPaths.Refresh, null, ui.GetString(phase), busy: true);
        else if (state.Offer(updates.Installed) is {} offer) Offer(ui.GetString(Resource.String.update_get), GlyphPaths.Next, () => Confirm(offer), Versions(offer));
        else Offer(ClientText.Get(ClientKey.CheckForUpdates), GlyphPaths.Refresh, () => ui.Run(() => check.Run(Feedback, visit), visit), null);
    }

    private void Download(UpdateJob job)
    {
        var sample = updates.Progress;
        selected = job;
        if (job.Failed)
        {
            Offer(ClientText.Get(ClientKey.Retry), GlyphPaths.Refresh, () => {
                Clear();
                if (updates.State.Offer(updates.Installed) is {} offer) Confirm(offer);
                else ui.Run(() => check.Run(Feedback, visit), visit);
            }, ui.GetString(Resource.String.update_failed));
        }
        // The first sample is still being read.
        else if (sample?.Id != job.Id) Offer(ClientText.Get(ClientKey.Cancel), GlyphPaths.Close, Clear, Versions(job.Asset));
        else if (sample.Pending)
        {
            var part = sample.Fraction;
            Offer(ClientText.Get(ClientKey.Cancel), GlyphPaths.Close, Clear, Versions(job.Asset) + System.Environment.NewLine + Telemetry(sample, part), busy: true, part);
        }
        else if (sample.Complete)
        {
            remove.Visibility = ViewStates.Visible;
            Offer(ui.GetString(Resource.String.update_install), GlyphPaths.Next, () => ui.StartActivity(UpdateInstallActivity.For(ui, job.Id)),
                Versions(job.Asset) + System.Environment.NewLine + ui.GetString(Resource.String.update_ready));
        }
        else Offer(ClientText.Get(ClientKey.Clear), GlyphPaths.Discard, Clear, ui.GetString(Resource.String.update_storage));
    }

    private string Telemetry(UpdateDownloadState sample, double? part)
    {
        var text = sample.Stalled ? ui.GetString(Resource.String.update_stalled) : sample.Status switch
        {
            DownloadStatus.Paused => ui.GetString(Resource.String.update_paused),
            DownloadStatus.Pending => ui.GetString(Resource.String.update_pending),
            _ => ClientText.Get(ClientKey.HomeDownload)
        };
        if (part is double fraction) text += " · " + fraction.ToString("P0");
        // A download that waits keeps the numbers of its last transfer.
        if (sample.Status != DownloadStatus.Running) return text;
        if (sample.Rate > 0) text += string.Format(ui.GetString(Resource.String.update_speed), ClientText.FormatSize((ulong)sample.Rate));
        if (sample.Seconds is double seconds) text += string.Format(ui.GetString(Resource.String.update_eta), seconds);
        return text;
    }

    private string Versions(AndroidRelease release) => string.Format(ui.GetString(Resource.String.update_versions), updates.Installed, release.Version);
    private void Confirm(AndroidRelease offer)
    {
        var notes = string.IsNullOrWhiteSpace(offer.Notes) ? ui.GetString(Resource.String.update_no_notes) : offer.Notes;
        DetailSheet.Confirmation(ui).SetTitle(Versions(offer)).SetMessage(notes)
            .SetPositiveButton(Resource.String.update_both, (_, _) => Run(() => UpdateDownload.Start(updates, offer, true)))
            .SetNeutralButton(Resource.String.update_only, (_, _) => Run(() => UpdateDownload.Start(updates, offer, false)))
            .SetNegativeButton(Resource.String.not_now, (_, _) => { }).Show();
    }

    private async Task Changelog()
    {
        LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(Changelog));
        try
        {
            var notes = await check.Notes(visit);
            Notes(string.IsNullOrWhiteSpace(notes) ? ui.GetString(Resource.String.update_no_notes) : notes, false);
        }
        catch (Exception error) when (UpdateFailure.Explains(error))
        {
            UpdateFailure.Log(nameof(Changelog), error);
            var said = string.Format(ui.GetString(Resource.String.update_notes_failed), updates.Installed);
            if (error is HttpRequestException or OperationCanceledException)
                said = string.Join(' ', said, ui.GetString(NetworkPolicy.HasInternet(ui) ? Resource.String.update_network : Resource.String.no_internet));
            Notes(said, true);
        }
    }

    private void Notes(string text, bool failed)
    {
        if (visit.IsCancellationRequested) return;
        var sheet = DetailSheet.Create(ui, ui.GetString(Resource.String.update_changelog), out var body, out var actions);
        body.AddView(new TextView(ui) { Text = text });
        if (failed)
        {
            var again = DetailSheet.Styled(ui, ClientText.Get(ClientKey.TryAgain), Resource.Attribute.shellMainAction);
            again.Click += (_, _) =>
            {
                sheet.Dismiss();
                ui.Run(Changelog, visit);
            };
            DetailSheet.Beside(actions, again);
        }
        sheet.Show();
    }

    private void Feedback(int message)
    {
        if (visit.IsCancellationRequested) return;
        if (message == Resource.String.update_current) ui.Message(ui.GetString(message));
        else DetailSheet.Confirmation(ui).SetTitle(ClientText.Get(ClientKey.UpdatesTitle)).SetMessage(message)
            .SetPositiveButton(Resource.String.update_link, (_, _) => Link()).SetNegativeButton(Resource.String.close, (_, _) => { }).Show();
    }

    // A phone without a browser refuses the link; nothing stored is involved.
    private void Link() => Run(() =>
    {
        ui.StartActivity(new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(AndroidReleaseFeed.Releases)));
        LogFiles.Result(nameof(AndroidReleaseFeed.Releases), LogLine.Requested);
    }, Resource.String.request_not_completed);
}
