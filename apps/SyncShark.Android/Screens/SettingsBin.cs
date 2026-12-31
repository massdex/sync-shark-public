using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.Views;
using Android.Widget;
using Google.Android.Material.TextField;
using SyncShark.Android.Runtime;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Recovery Bin in Settings: retention, current size and confirmed emptying. Its failures stay in the row of the size.</summary>
internal sealed class SettingsBin(Main ui, LinearLayout card, string name, CancellationToken token)
{
    private View size = null!, empty = null!;
    private string? bytes;
    private ApiResult? refused, unread;
    private EmptyBin? wanted, asked;

    internal void Show()
    {
        ShowRetention();
        size = SettingsCard.Row(card, ClientText.Get(ClientKey.FilesSize), null, GlyphPaths.Refresh, () => { LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(EmptyBin.Recount)); ui.Run(() => Read(recount: true), token); });
        size.TooltipText = ClientText.Get(ClientKey.Refresh);
        var button = DetailSheet.Styled(ui, ClientText.Get(ClientKey.EmptyBinNow), Resource.Attribute.shellDangerAction);
        button.Icon = ActivityIcon.Sign(ui, GlyphPaths.Discard);
        button.Click += (_, _) =>
        {
            var question = DetailSheet.Confirmation(ui).SetTitle(Resource.String.empty_question).SetMessage(ClientText.Get(ClientKey.EmptyBinWarning));
            var gone = new TextView(ui) { Text = ClientText.Format(ClientKey.BinRecovery, DeviceWords.Device) };
            gone.SetTextAppearance(Resource.Style.RowText);
            gone.SetPadding(0, ui.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_gap), 0, 0);
            question.SetView(gone).SetPositiveButton(ClientText.Get(ClientKey.EmptyBinNow), (_, _) => ui.Run(Empty, token), danger: true)
                .SetNegativeButton(ClientText.Get(ClientKey.Cancel), (_, _) => { }).Show();
        };
        card.AddView(empty = button, ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        ui.Run(() => Read(), token);
        SyncService.Status.Changed += Follow;
        token.Register(() => SyncService.Status.Changed -= Follow);
        void Follow(Exception? _) => ui.Run(() => SyncService.Status.Items == null ? Task.CompletedTask : Read(), token);
    }

    // One loop, which asks again for what was wanted meanwhile. Not by itself after a count that failed, which could then run without end; a host that was not there has not failed to count.
    private async Task Read(bool recount = false)
    {
        wanted = new(Preview: true, recount || wanted?.Recount == true);
        while (asked == null && wanted is {} next && (next.Recount || unread?.NothingDone() != false))
        {
            (asked, wanted) = (next, null);
            (unread, asked) = (await Ask(next), null);
            if (unread == null && (refused?.Status == ApiResult.Unknown || refused?.NothingDone() == true)) refused = null;
        }
        Tell();
    }

    private async Task Empty()
    {
        empty.Enabled = false;
        refused = unread = null;
        (refused, unread) = (await Ask(new(Preview: false)), null); // What a status could not read meanwhile does not keep the new size away.
        empty.Enabled = true;
        await Read();
    }

    private async Task<ApiResult?> Ask(EmptyBin request)
    {
        Tell();
        ApiResult reply;
        try { reply = await ui.Host.With(token).Request(ScreenHost.Method(CommandKeys.BinEmpty), request); }
        // Without an answer the host was not there, or it stopped and so ended its count as cancelled.
        catch (Exception error) when (error is not OutOfMemoryException && !token.IsCancellationRequested) { reply = new(ApiResult.Unavailable, Reason: LogFiles.Report(nameof(EmptyBin), error)); }
        token.ThrowIfCancellationRequested();
        if (request.Preview && reply.IsOk() && ApiExchange.Optional<PrivateBinSize[]>(reply) is [{ Bytes: {} known }]) bytes = ClientText.FormatSize((ulong)known);
        return reply.IsOk() ? null : reply;
    }

    private void Tell()
    {
        size.Enabled = empty.Enabled && asked?.Recount != true && wanted?.Recount != true && (bytes != null || asked == null);
        string?[] lines = [bytes, size.Enabled ? null : ClientText.Get(ClientKey.LoadingRows), .. new[] { refused, unread }.OfType<ApiResult>().Select(ScreenHost.Failure)];
        SettingsCard.Say(size, ClientText.Get(ClientKey.FilesSize), string.Join(Environment.NewLine, lines.OfType<string>()), null);
    }

    private void ShowRetention()
    {
        var about = SettingsCard.Note(card, string.Empty);
        SettingsCard.Note(card, ui.GetString(Resource.String.bin_uninstall));
        var days = Row(ClientKey.KeepFilesFor);
        var limit = Row(ClientKey.MaximumSize);
        ui.Run(async () =>
        {
            if (await Appearance.Saved() is not { } saved || token.IsCancellationRequested) return;
            var defaults = SettingsParser.Load();
            days(saved.TrimDays(defaults));
            limit(saved.BinGigabytes(defaults));
        }, token);

        Action<int> Row(ClientKey key)
        {
            var gigabytes = key == ClientKey.MaximumSize;
            var title = ClientText.Get(key);
            var chosen = 0;
            View row = null!;
            row = SettingsCard.Row(card, title, null, GlyphPaths.Next, () => AskNumber(gigabytes, chosen, Show));
            row.Enabled = false;
            return Show;

            void Show(int saved)
            {
                chosen = saved;
                if (!gigabytes) about.Text = ClientText.Format(ClientKey.BinLocation, saved, PrivateBin.Folder(FolderAccess.DataRoot(ui)));
                var detail = !gigabytes ? string.Join(' ', saved, ClientText.Get(ClientKey.KeepFilesDays)) :
                    saved == 0 ? ClientText.Get(ClientKey.NoLimit) : ClientText.Format(ClientKey.SizeValue, saved, ClientText.Get(ClientKey.SizeGB));
                SettingsCard.Say(row, title, detail, GlyphPaths.Next);
                row.Enabled = true;
            }
        }
    }

    // A number that cannot be saved changes nothing: the row keeps the saved one, and the page says why.
    private void AskNumber(bool gigabytes, int chosen, Action<int> saved)
    {
        var form = new LinearLayout(ui) { Orientation = Orientation.Vertical };
        var field = EditorInput.Add(ui, form, ClientText.Get(gigabytes ? ClientKey.BinLimit : ClientKey.BinDays),
            chosen == 0 ? string.Empty : chosen.ToString(CultureInfo.InvariantCulture));
        field.InputType = global::Android.Text.InputTypes.ClassNumber;
        var sheet = DetailSheet.Confirmation(ui).SetTitle(name).SetView(form)
            .SetPositiveButton(ClientText.Get(ClientKey.Save), (_, _) => ui.Run(async () =>
            {
                await Appearance.Send(gigabytes ? new HostSettings(RecycleBinMaxGigabytes: chosen) : new HostSettings(RecycleBinTrimDays: chosen));
                saved(chosen);
            }, token))
            .SetNegativeButton(ClientText.Get(ClientKey.Cancel), (_, _) => { }).Dialog;
        var save = sheet.FindViewById(global::Android.Resource.Id.Button1)!;
        field.TextChanged += (_, _) =>
        {
            var text = field.Text ?? string.Empty;
            var number = gigabytes && text.Length == 0 ? 0 : CliSyntax.WholeNumber(text);
            save.Enabled = number.HasValue;
            chosen = number.GetValueOrDefault();
            ((TextInputLayout)form.GetChildAt(0)!).Error = save.Enabled ? null : ClientText.Get(gigabytes ? ClientKey.BinLimitInvalid : ClientKey.BinDaysInvalid);
        };
        sheet.Show();
    }
}
