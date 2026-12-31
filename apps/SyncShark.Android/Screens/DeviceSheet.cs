using System;
using System.Linq;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>The choice behind the device button: this phone, the other devices, and Refresh while one of them is shown. Opening it lists them once.</summary>
internal static class DeviceSheet
{
    internal static void Show(Main ui)
    {
        var sheet = ChoiceMenu.Sheet(ui, ClientText.Get(ClientKey.DeviceChoice));
        var rows = sheet.FindViewById<LinearLayout>(Resource.Id.sheet_body)!;
        int head = rows.ChildCount;
        DeviceInfo[] devices = ui.Chosen is {} shown ? [shown] : [];
        var token = DetailSheet.ShowReading(ui, sheet);
        List();

        void List() => ui.Run(async () => {
            Paint(InlineFolderLoad.Loading(ui));
            string? fault;
            try {
                var result = await ui.Host.With(token).Request(ScreenHost.Method(nameof(DeviceList)), new DeviceList());
                token.ThrowIfCancellationRequested();
                // A list that is not whole keeps the shown device.
                if ((result.IsOk() || result.Status == ApiResult.Partial) && ApiExchange.Optional<DeviceInfo[]>(result) is {} found)
                    devices = [.. devices.Where(d => Main.Same(d, ui.Chosen) && !found.Any(other => Main.Same(other, d))), .. found];
                fault = result.IsOk() ? null : ScreenHost.DisplayRefusal(result) ?? InlineFolderLoad.General;
            } catch (Exception error) when (InlineFolderLoad.Expected(error)) { fault = LogFiles.Report(nameof(DeviceList), error); }
            token.ThrowIfCancellationRequested();
            Paint(fault == null ? null : InlineFolderLoad.Failed(ui, fault, List));
        }, token);
        void Paint(View? said)
        {
            rows.RemoveViews(head, rows.ChildCount - head);
            Entry(null, Main.ThisDevice);
            foreach (var (device, name) in devices.Zip(ui.DeviceNames(devices))) Entry(device, name);
            if (said != null) rows.AddView(said);
            if (ui.Chosen != null) ChoiceMenu.Add(sheet, ClientText.Get(ClientKey.Refresh), GlyphPaths.Refresh, ui.Refresh);
        }
        void Entry(DeviceInfo? device, string name) => ChoiceMenu.Add(sheet, name, Main.Same(device, ui.Chosen) ? GlyphPaths.For(TrayState.Watching) : null, () => {
            // The log keeps that a device was chosen, never which one.
            LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(ClientKey.DeviceChoice));
            ui.Choose(device);
        });
    }
}
