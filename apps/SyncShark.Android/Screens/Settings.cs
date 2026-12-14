using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Button;
using Google.Android.Material.Dialog;
using Google.Android.Material.MaterialSwitch;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;

namespace SyncShark.Android.Screens;

/// <summary>Device preferences and provider connections for the Settings destination.</summary>
internal sealed class Settings(Main ui)
{
    private string pendingAccountFailure;
    internal bool NeedsRefresh { get; set; }
    private CancellationTokenSource visible;
    internal void Stop()
    {
        visible?.Cancel(); visible?.Dispose(); visible = null;
        NeedsRefresh = true;
    }
    internal void Show()
    {
        Stop();
        visible = CancellationTokenSource.CreateLinkedTokenSource(ui.Token);
        var token = visible.Token;
        NeedsRefresh = false;
        ui.StartPage(ui.GetString(Resource.String.settings));
        if (pendingAccountFailure != null) { ui.Message(pendingAccountFailure); pendingAccountFailure=null; }
        var page = ui.Page;
        var gap = ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gutter);
        page.SetPadding(gap,0,gap,gap);
        Section(ui.GetString(Resource.String.dropbox_accounts));
        var accounts = new LinearLayout(ui) { Orientation=Orientation.Vertical }; page.AddView(accounts);
        ActionRow(Resource.String.connect_dropbox_account,()=>ui.Run(()=>Change(Connect(ui))));
        Section(ui.GetString(Resource.String.network_heading));
        ui.Page.AddView(MobileSwitch(ui, ui.Message));
        Section(ClientText.Get(ClientKey.AppearanceRow));
        Choice(ClientText.Get(ClientKey.ThemeChoice), ui.Appearance.Theme, ui.Appearance.Label, v=>{ui.Appearance.Select(v); ui.Recreate();});
        Choice(ClientText.Get(ClientKey.StatusIconStyle), ui.Appearance.Badges, v=>ClientText.Get(v.ToString()), v=>{ui.Appearance.Select(v); ui.Recreate();});
        ShowServiceSettings();
        ShowBin(token);
        Section(ui.GetString(Resource.String.app_updates));
        new AppUpdates(ui, token).Show();
        Section(ui.GetString(Resource.String.diagnostics));
        ActionRow(Resource.String.health_title,()=>HealthActivity.Open(ui));
#if SYNC_SHARK_DIAGNOSTICS
        ActionRow(Resource.String.export_diagnostics,()=>ui.Run(()=>Diagnostics.Share(ui,token),token));
#endif
        ui.Run(async()=>{
            AccountInfo[] rows=null;
            try { rows=ScreenHost.Value<AccountInfo[]>(await new ScreenHost(token).Call(ScreenHost.Method(nameof(AccountList)),new AccountList())); }
            finally { if(!token.IsCancellationRequested) HealthChecks.AccountsChecked(rows); }
            if (token.IsCancellationRequested || ui.Page!=page) return;
            if (rows.Length==0) ui.Label(ui.GetString(Resource.String.no_accounts),accounts);
            foreach(var account in rows) Account(accounts,account);
        },token);
    }
    private void ShowBin(CancellationToken token)
    {
        Section(TitleCase(DeviceWords.Bin));
        var size = ui.Label(ui.GetString(Resource.String.bin_unavailable));
        if (Main.BinSize is not {} measure) return;
        async Task ReadSize() {
            var bytes = await Task.Run(() => measure(token), token);
            if (!token.IsCancellationRequested) size.Text = string.Format(ui.GetString(Resource.String.bin_bytes), bytes);
        }
        ui.Run(ReadSize, token);
        var host = new ScreenHost(token);
        var method = ScreenHost.Method(CommandKeys.BinEmpty);
        ActionRow(Resource.String.empty_bin, () => ui.Run(async () => {
            await host.Call(method, new EmptyBin(Preview: true));
            if (token.IsCancellationRequested) return;
            var dialog = DetailSheet.Confirmation(ui).SetTitle(Resource.String.empty_question).SetMessage(Resource.String.empty_warning)
                .SetNegativeButton(Resource.String.cancel, (_,_) => {})
                .SetPositiveButton(Resource.String.empty, (_,_) => ui.Run(async () => {
                    token.ThrowIfCancellationRequested();
                    await host.Call(method, new EmptyBin(Preview: false));
                    await ReadSize();
                }, token)).Show();
            DetailSheet.Destructive(dialog.GetButton((int)global::Android.Content.DialogButtonType.Positive));
        }, token));
    }
    private static string TitleCase(string words) => string.Join(' ',words.Split(' ').Select(word=>string.Join('-',word.Split('-').Select(part=>part.Length==0?part:char.ToUpperInvariant(part[0])+part[1..]))));
    internal static Task<ApiResult> Connect(ScreenActivity ui)
    {
        if (!NetworkPolicy.HasInternet(ui)) { ui.Message(ui.GetString(Resource.String.sign_in_offline)); return Task.FromResult<ApiResult>(null); }
        return ui.Host.Request(ScreenHost.Method(CommandKeys.AccountsConnect),new Empty());
    }
    private void ShowServiceSettings()
    {
        Section(ui.GetString(Resource.String.background_sync));
        ActionRow(Resource.String.notification_settings, () => BatterySetup.OpenNotifications(ui));
        ActionRow(Resource.String.background_setup, () => BatterySetup.ShowGuidance(ui));
    }
    internal static MaterialSwitch MobileSwitch(global::Android.Content.Context context, Action<string> message)
    {
        var mobile = new MaterialSwitch(context) { Text=context.GetString(Resource.String.allow_sync_on_mobile_data) };
        mobile.Checked = NetworkPolicy.AllowsMobileData(context);
        mobile.JumpDrawablesToCurrentState();
        mobile.CheckedChange += (_,e) => {
            try { NetworkPolicy.SetMobileData(context,e.IsChecked); }
            catch (Exception error) when (SyncShark.Core.Contracts.LocalErrors.IsManagedIoFailure(error)) {
                // CompoundButton suppresses recursive CheckedChange during this callback.
                mobile.Checked = NetworkPolicy.AllowsMobileData(context);
                message(context.GetString(Resource.String.storage_operation_failed));
            }
        };
        return mobile;
    }
    private void ActionRow(int label,Action action)
    {
        var row=ui.LayoutInflater.Inflate(Resource.Layout.choice_row,ui.Page,false);
        row.FindViewById<TextView>(Resource.Id.row_title).SetText(label);
        row.FindViewById(Resource.Id.row_detail).Visibility=ViewStates.Gone;
        row.Focusable=true; row.Click+=(_,_)=>action(); ui.Page.AddView(row);
    }
    private void Section(string title)
    {
        var heading=ui.Label(title); heading.SetTextAppearance(Resource.Style.SectionTitle); heading.AccessibilityHeading=true;
        heading.SetPadding(0,ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gutter),0,0);
    }
    private void Choice<T>(string title,T current,Func<T,string> label,Action<T> select) where T:struct,Enum
    {
        var values=Enum.GetValues<T>();
        var row=ui.LayoutInflater.Inflate(Resource.Layout.choice_row,ui.Page,false);
        row.FindViewById<TextView>(Resource.Id.row_title).Text=title;
        row.FindViewById<TextView>(Resource.Id.row_detail).Text=label(current); ui.Page.AddView(row);
        row.Click+=(_,_)=>DetailSheet.Confirmation(ui).SetTitle(title).SetSingleChoiceItems(values.Select(label).ToArray(),Array.IndexOf(values,current),
            (sender,e)=>{((AndroidX.AppCompat.App.AlertDialog)sender).Dismiss(); if(!values[e.Which].Equals(current))select(values[e.Which]);})
            .SetNegativeButton(Resource.String.cancel,(_,_)=>{}).Show();
    }
    private void Account(LinearLayout accounts,AccountInfo account)
    {
        var name=AccountName.Readable(account);
        var row=ui.LayoutInflater.Inflate(Resource.Layout.account_row,accounts,false);
        row.FindViewById<TextView>(Resource.Id.row_title).Text=string.Format(ui.GetString(Resource.String.connected_account),name);
        var menuButton=row.FindViewById<ImageButton>(Resource.Id.account_menu);
        var action=string.Format(ui.GetString(Resource.String.disconnect_account),name); menuButton.ContentDescription=action;
        menuButton.Click+=(_,_)=>{
            var popup=new PopupMenu(ui,menuButton); popup.Menu.Add(action);
            popup.MenuItemClick+=(_,e)=>{ e.Handled=true; DetailSheet.Confirmation(ui).SetTitle(name).SetMessage(Resource.String.disconnect_question)
                .SetNegativeButton(Resource.String.cancel,(_,_)=>{}).SetPositiveButton(Resource.String.disconnect,(_,_)=>ui.Run(()=>Change(ui.Host.Request(ScreenHost.Method(CommandKeys.AccountsDisconnect),new AccountId(account.Id))))).Show();};
            popup.Show();
        }; accounts.AddView(row);
    }
    private async Task Change(Task<ApiResult> request)
    {
        var result=await request;if(result==null)return;
        if(ui.IsDestroyed||ui.IsFinishing)return;
        if(!result.IsOk())pendingAccountFailure=ScreenHost.Failure(result);
        if(ui.IsSettings && visible != null)Show();
    }
}
