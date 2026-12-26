using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Android.Views;
using Android.Widget;
using Google.Android.Material.TextField;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;
using SettingsParser = SyncShark.Core.Contracts.SettingsParser;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;

namespace SyncShark.Android.Screens;

/// <summary>The Recycle Bin card of Settings: its size, the days that it keeps a file, and emptying it after a question.</summary>
internal sealed class SettingsBin(Main ui)
{
    internal void Show(LinearLayout card, string name, CancellationToken token)
    {
        var about = ClientText.Format(ClientKey.BinRecovery, DeviceWords.Device);
        SettingsCard.Note(card, string.Join(' ', about, ClientText.Get(ClientKey.BinWhenFull), ui.GetString(Resource.String.bin_uninstall)));
        if (Main.BinSize is not {} measure)
        {
            SettingsCard.Note(card, ui.GetString(Resource.String.bin_unavailable));
            ShowBinDays(card, name, token);
            return;
        }
        var see = ClientText.Get(ClientKey.SeeBinSize);
        View size = null!;
        async Task ReadSize()
        {
            var bytes = await Task.Run(() => measure(token), token);
            if (!token.IsCancellationRequested) SettingsCard.Say(size, see, ClientText.Format(ClientKey.BinBytes, ClientText.FormatSize((ulong)bytes)), null);
        }
        size = SettingsCard.Row(card, see, null, GlyphPaths.Refresh, () => { LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(ClientKey.SeeBinSize)); ui.Run(ReadSize, token); });
        ShowBinDays(card, name, token);
        var host = new ScreenHost(token);
        var method = ScreenHost.Method(CommandKeys.BinEmpty);
        var empty = DetailSheet.Styled(ui, ClientText.Get(ClientKey.EmptyBinNow), Resource.Attribute.shellDangerAction);
        empty.Icon = ActivityIcon.Sign(ui, GlyphPaths.Discard);
        empty.Click += (_, _) =>
        {
            var question = DetailSheet.Confirmation(ui).SetTitle(Resource.String.empty_question).SetMessage(ClientText.Get(ClientKey.EmptyBinWarning));
            var gone = new TextView(ui) { Text = about };
            gone.SetTextAppearance(Resource.Style.RowText);
            gone.SetPadding(0, ui.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_gap), 0, 0);
            question.SetView(gone).SetPositiveButton(ClientText.Get(ClientKey.EmptyBinNow), (_, _) => ui.Run(async () =>
                {
                    token.ThrowIfCancellationRequested();
                    try { await host.Call(method, new EmptyBin(Preview: false)); }
                    finally { await ReadSize(); }
                }, token), danger: true)
                .SetNegativeButton(ClientText.Get(ClientKey.Cancel), (_, _) => { }).Show();
        };
        card.AddView(empty, ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
    }

    // The row can be used once it shows the saved number.
    private void ShowBinDays(LinearLayout card, string bin, CancellationToken token)
    {
        var title = ClientText.Get(ClientKey.BinDays);
        var days = 0;
        View row = null!;
        row = SettingsCard.Row(card, title, null, GlyphPaths.Next, () => AskBinDays(bin, days, Show, token));
        row.Enabled = false;
        void Show(int saved)
        {
            days = saved;
            SettingsCard.Say(row, title, saved.ToString(CultureInfo.CurrentCulture), GlyphPaths.Next);
            row.Enabled = true;
        }
        ui.Run(async () =>
        {
            if (await Appearance.Saved() is { } saved && !token.IsCancellationRequested) Show(saved.TrimDays(SettingsParser.Load()));
        }, token);
    }

    // A number that cannot be saved changes nothing: the row keeps the saved one, and the page says why.
    private void AskBinDays(string bin, int days, Action<int> saved, CancellationToken token)
    {
        var form = new LinearLayout(ui) { Orientation = Orientation.Vertical };
        var field = EditorInput.Add(ui, form, ClientText.Get(ClientKey.BinDays), days.ToString(CultureInfo.InvariantCulture));
        field.InputType = global::Android.Text.InputTypes.ClassNumber;
        var chosen = days;
        var sheet = DetailSheet.Confirmation(ui).SetTitle(bin).SetView(form)
            .SetPositiveButton(ClientText.Get(ClientKey.Save), (_, _) => ui.Run(async () =>
            {
                await Appearance.Send(new HostSettings(RecycleBinTrimDays: chosen));
                saved(chosen);
            }, token))
            .SetNegativeButton(ClientText.Get(ClientKey.Cancel), (_, _) => { }).Dialog;
        var save = sheet.FindViewById(global::Android.Resource.Id.Button1)!;
        var box = (TextInputLayout)form.GetChildAt(0)!;
        field.TextChanged += (_, _) =>
        {
            save.Enabled = int.TryParse(field.Text, NumberStyles.None, CultureInfo.InvariantCulture, out chosen) && chosen > 0;
            box.Error = save.Enabled ? null : ClientText.Get(ClientKey.BinDaysInvalid);
        };
        sheet.Show();
    }
}
