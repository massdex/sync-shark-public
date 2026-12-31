using Android.App;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;
using Secure = global::Android.Provider.Settings.Secure;

namespace SyncShark.Android.Tests;

/// <summary>Walks the screens and themes of the visual fixture in the order a user reaches them.</summary>
internal sealed class VisualTour(Instrumentation runner, Main main, string profile) : VisualCapture(runner, main, profile)
{
    internal async Task Run()
    {
        await Ready(() => main.Pairs.Count == 2, "two synthetic pairs");
        await Home();
        await Pairs();
        await Capture("activity", () => main.HasWindowFocus && main.Navigation.SelectedItemId == Resource.Id.tab_activity &&
            Id(Resource.Id.activity_filter) != null && Text(ClientText.Get(ClientKey.EffectDeleteRemote)) != null);
        await Tap(() => Id(Resource.Id.activity_filter), "Activity filter");
        await Capture("activity-filter", () => Text(ClientText.Get(ClientKey.ActivityShow)) != null);
        foreach (var (name, choice) in new[] { ("activity-filter-show", ClientKey.ActivityShow), ("activity-filter-operation", ClientKey.ActivityOperation) })
        {
            await Tap(() => Text(ClientText.Get(choice)), name);
            await Capture(name, () => Id(Resource.Id.choice_options) != null);
            await Tap(() => Text(ClientText.Get(choice)), "close " + name);
        }
        await FilterKeyboard();
        Back();
        await Tap(() => Id(Resource.Id.activity_filter), "filter to no results");
        await Ready(() => Id(Resource.Id.editor_input) is EditText, "activity search ready");
        runner.RunOnMainSync(() => ((EditText)Id(Resource.Id.editor_input)!).Text="absent-visual-fixture");
        await Tap(() => Text(main.GetString(Resource.String.apply_filters)), "apply empty filter");
        await Capture("activity-filter-empty", () => (Id(Resource.Id.empty_text) as TextView)?.Text == ClientText.Get(ClientKey.ActivityNoMatch));
        await Tap(() => Id(Resource.Id.empty_action), "clear empty filter");
        await CaptureOpened("activity-menu", () => Id(Resource.Id.activity_menu));
        await Tap(() => Text(Leaf), "Activity event");
        await Capture("activity-details", () => Text(ClientText.Get(ClientKey.ActivityOutcome)) != null); Back();
        await Tap(() => Id(Resource.Id.tab_settings), "Settings tab");
        await Capture("settings", () => main.IsSettings && Text(main.GetString(Resource.String.dropbox_accounts)) != null && Bin(ClientKey.RecoveryBinTitle) != null);
        await CaptureOpened("settings-theme", () => Text(ClientText.Get(ClientKey.ThemeChoice)));
        await CaptureOpened("settings-background", () => Text(main.GetString(Resource.String.background_setup)));
        // The row stands there at once, but opens nothing until it has the saved number.
        await CaptureOpened("settings-bin-days", () => Bin(ClientKey.KeepFilesFor)?.Parent?.Parent as View);
        await Tap(() => Named(ClientText.Get(ClientKey.Notices)), "Notices bell");
        await Capture("notices", () => Id(Resource.Id.notice_filter)?.Enabled == true && Text("blocked")!=null &&
            Views.OfType<TextView>().Any(v=>v.Id==Resource.Id.row_pair && v.Text=="samples") && Id(Resource.Id.notice_bulk)?.ContentDescription==string.Format(main.GetString(Resource.String.bulk_menu), 1));
        await Tap(() => Id(Resource.Id.notice_filter), "Notices filter");
        await Capture("notices-filter", () => Text(ClientText.Get(ClientKey.AllPairs)) != null);
        await Tap(() => Text(ClientText.Get(ClientKey.Pair)), "pair choices");
        await Capture("notices-pairs", () => Id(Resource.Id.choice_options) != null);
        Back();
        await Tap(() => Named(string.Format(main.GetString(Resource.String.notice_actions_for), "samples")), "root actions");
        await Capture("notice-root-actions", () => Text(ClientText.Get(ClientKey.ConfirmKeepRootsTitle)) != null && Text(ClientText.Get(ClientKey.ConfirmResetRootsTitle)) != null);
        await Tap(() => Text(ClientText.Get(ClientKey.ConfirmKeepRootsTitle)), "Keep roots");
        await Capture("notice-keep-confirm", () => Text(ClientText.Get(ClientKey.ConfirmKeepRootsTitle)) != null && Id(global::Android.Resource.Id.Button2) != null);
        Back();
        await Ready(() => Id(Resource.Id.notice_filter) != null, "root confirmation dismissed");
        await CaptureOpened("notice-actions", () => Named(string.Format(main.GetString(Resource.String.notice_actions_for), "blocked")));
    }

    // In a dark theme Android builds a screen again while it opens and ends the first one, which never gets the focus.
    private async Task<PairActivity> LivingPair(PairActivity opened)
    {
        var living = opened;
        await UiWait.Rendered(runner, opened, () => {
            if (UiWait.Owner(Top?.FindViewById(Resource.Id.screen_shell)) is not PairActivity { HasWindowFocus: true } current) return false;
            living = current;
            return true;
        }, "the pair in front");
        return living;
    }

    private async Task FilterKeyboard()
    {
        // A hardware keyboard on the emulator otherwise suppresses the software keyboard even on a tap.
        const string key = "show_ime_with_hard_keyboard";
        var resolver = main.ContentResolver!;
        var original = Secure.GetString(resolver, key);
        void SetKeyboard(string? value) {
            var automation = runner.UiAutomation!;
            automation.AdoptShellPermissionIdentity(global::Android.Manifest.Permission.WriteSecureSettings);
            try { Check.Require(Secure.PutString(resolver, key, value), key); }
            finally { automation.DropShellPermissionIdentity(); }
        }
        SetKeyboard("1");
        try {
            await Tap(() => Id(Resource.Id.editor_input), "Activity search");
            var ime = WindowInsets.Type.Ime();
            await Capture("activity-filter-keyboard", () => Id(Resource.Id.editor_input) is EditText { HasFocus: true } field &&
                field.RootWindowInsets is {} insets && insets.IsVisible(ime) && insets.GetInsets(ime).Bottom > 0 && Id(Resource.Id.sheet_actions) != null);
            Back();
            await Ready(() => Id(Resource.Id.editor_input)?.RootWindowInsets?.IsVisible(ime) == false, "keyboard closed");
        } finally { SetKeyboard(original); }
    }

    internal async Task SavedFolder(string id)
    {
        await Tap(() => Id(Resource.Id.notice_close), "close notices");
        await Tap(() => Id(Resource.Id.tab_pairs), "return to Pairs");
        await Ready(() => main.HasWindowFocus && main.Navigation.SelectedItemId == Resource.Id.tab_pairs, "Pairs visible");
        var pair = await LivingPair(await UiWait.Opened<PairActivity>(runner, () => PairActivity.Open(main, id)));
        page = pair;
        View? Chosen() => Views.OfType<ImageButton>().FirstOrDefault(v => v.ContentDescription == Account);
        await Tap(Chosen, "selected account");
        await Capture("account-selector-populated", () => Text(Account) != null && Text(ClientText.Get(ClientKey.AddAccount)) != null);
        await Tap(() => Text(Account), Account);
        // The editor names the account whose folders the next page shows; that page has no line below its title.
        await Ready(() => pair.HasWindowFocus && Chosen() != null, "the pair editor names the chosen account");
        await Tap(() => Named(ClientText.Format(ClientKey.ChangeFolderSpoken, ClientText.Get(ClientKey.Dropbox))), "open selected account");
        // Only the folder page has this title and its own bar, with Up and the bell instead of Main's logo and device choice.
        var title = ClientText.Get(ClientKey.DropboxFolderBrowserTitle);
        await Ready(() => Text(title) is TextView line && line.Parent is View bar && bar.Id == Resource.Id.screen_bar &&
            line.LineCount == (profile == "large" ? 2 : 1) && VisualHome.Fits(line) && VisualHome.Whole(line), "the title is whole");
        await Capture("account-selected", () => string.IsNullOrEmpty(pair.SupportActionBar!.Subtitle) && Text(Folder) != null && Id(Resource.Id.folder_new)?.Enabled == true);
        runner.RunOnMainSync(() => {
            var primary = Google.Android.Material.Color.MaterialColors.GetColor(page, Resource.Attribute.colorPrimary, nameof(SavedFolder));
            Check.Require(BackgroundPixel(Id(Resource.Id.folder_save)!) == primary, "Folder Save must be filled");
            Check.Require(Color.GetAlphaComponent(BackgroundPixel(Id(Resource.Id.folder_cancel)!)) == 0, "Folder Cancel must be unfilled");
        });
        await Tap(() => Id(Resource.Id.folder_cancel), "return to editor");
        await Tap(() => Named(ClientText.Format(ClientKey.ChangeFolderSpoken, DeviceWords.Device)), "open the phone page");
        await Ready(() => Id(Resource.Id.folder_new) != null, "the signs of the phone page");
        // A list keeps only the rows on screen, and with large text its last row starts below them: the picture at the end of the list must show it.
        // The signs scroll away with the list, which still finds them.
        // The folder left out here is unticked in Dropbox only: on the phone everything is ticked, and no row says that it is partly ticked.
        await Capture("phone-folder-page", () => pair.FindViewById(Resource.Id.folder_new)?.Enabled == true && Text(ClientText.Get("LoadingRows")) == null && Text(ClientText.Get(ClientKey.FolderPartlyTicked)) == null &&
            Id(Resource.Id.folder_children) is ListView list && (list.CanScrollVertically(1) || Text(main.GetString(Resource.String.picker_system)) != null));
        await Tap(() => Id(Resource.Id.folder_cancel), "return to editor");
        await Tap(() => Text(ClientText.Get(ClientKey.Exclusions)), "saved rules");
        // The rule that holds in every pair: the last row of its card, its reason laid out to fit and its Remove greyed out.
        View? Reserved() => Text(IgnoreRule.Reserved.Value)?.Parent?.Parent is View { Parent: ViewGroup card } row &&
            card.GetChildAt(card.ChildCount - 1) == row && FolderSettingsTests.SaysReserved(row) &&
            row.FindViewById<TextView>(Resource.Id.row_detail) is {} reason && VisualHome.Fits(reason) ? row : null;
        await CaptureWhole("reserved-folder", Reserved);
        View? Rule() => Views.FirstOrDefault(v => v.Id == Resource.Id.row_title && v is TextView name && name.Text == Folder)?.Parent?.Parent as View;
        await CaptureWhole("saved-folder", Rule);
        await Tap(Rule, "saved folder actions");
        await Capture("saved-folder-actions", () => Text(Folder) != null && Text(main.GetString(Resource.String.apply_to_draft)) != null);
        Back();
        await Ready(() => page.HasWindowFocus && Rule() != null, "saved rule restored");
        runner.RunOnMainSync(() => Check.Require(Rule()!.PerformLongClick(), "saved folder history"));
        await Capture("saved-folder-history", () => Text(main.GetString(Resource.String.show_history)) != null);
        Back();
        await Tap(Rule, "edit the saved folder");
        await Tap(() => Id(Resource.Id.choice_head), "choose a folder state");
        await Tap(() => Text(FolderChangeText.StateName(FolderStateChange.Synced,DeviceWords.Device)), "sync the saved folder");
        await Tap(() => Text(main.GetString(Resource.String.apply_to_draft)), "stage the state");
        await Tap(() => Text(ClientText.Get(ClientKey.Save)), "preview the saved folder");
        await Tap(() => Id(Resource.Id.choice_head), "open the choice in Save");
        await Capture("saved-folder-confirm", () => Text(Folder) != null && Id(Resource.Id.choice_options) != null && Id(global::Android.Resource.Id.Button1) != null);
        Back();
        await Tap(() => Named(main.GetString(Resource.String.close)), "close sample pair");
        await Tap(() => Text(ClientText.Get(ClientKey.DiscardRules)), "discard the staged change");
        page = main;
        await Ready(() => main.HasWindowFocus, "sample editor closed");
    }

    private ListView? List() => Views.OfType<ListView>().FirstOrDefault(v => v.Adapter is ActivityRows);

    private bool Window(string[] names, int start) => List()?.Adapter is ActivityRows rows &&
        rows.Count == names.Length - 1 && Enumerable.Range(0, rows.Count).All(i => rows[i].Line.Event.Path == names[i + start]);

    private int SavedSize()
    {
        using var state = new Bundle();
        runner.CallActivityOnSaveInstanceState(main, state);
        var history = state.GetBundle("history")!;
        Check.Require(!history.ContainsKey("Reading") && !history.ContainsKey("parentReading"), "Bundle contains a continuation");
        using var parcel = Parcel.Obtain()!;
        parcel.WriteBundle(history);
        return parcel.DataSize();
    }

    private void Press(Keycode key) => runner.RunOnMainSync(() => {
        using var ev = new KeyEvent(KeyEventActions.Down, key);
        Check.Require(List()!.DispatchKeyEvent(ev), key.ToString());
    });

    internal async Task<Main> ActivityWindows(string pair, string[] names, string prefix)
    {
        runner.RunOnMainSync(() => main.ShowChanges(pair, ActivityFilter.Today, RunHistory.Download));
        await Capture(prefix + "-empty", () => Text(ClientText.Get(ClientKey.ActivityNoMatch)) != null);
        await Tap(() => Id(Resource.Id.tab_pairs), "leave empty Activity");
        await Ready(() => main.Navigation.SelectedItemId == Resource.Id.tab_pairs, "Pairs selected");
        runner.RunOnMainSync(() => main.PairHistory(pair));
        await Ready(() => Window(names, 0) && Text(names[0]) != null, prefix);
        using var newest = await Settled(prefix, () => Window(names, 0) && Text(names[0]) != null);
        Save(newest, prefix + "-long");
        int shallow = 0;
        runner.SetInTouchMode(false);
        runner.RunOnMainSync(() => {
            shallow = SavedSize();
            var list = List()!;
            Check.Require(list.RequestFocus(), nameof(View.RequestFocus));
            list.SetSelectionFromTop(names.Length - 2, 0);
        });
        await Ready(() => Window(names, 0) && !List()!.CanScrollVertically(1), "layout alone must not read older rows");
        Press(Keycode.DpadDown);
        runner.SetInTouchMode(true);
        await Ready(() => Window(names, 1), prefix + " older");
        using var older = await Settled(prefix, () => Window(names, 1));
        Save(older, prefix + "-scrolled");
        await Reopen(names, prefix, shallow);
        return main;
    }

    // Leaves and rebuilds Activity at the older window, then returns to the newest one.
    private async Task Reopen(string[] names, string prefix, int shallow)
    {
        (int Row, int Top) anchor = default;
        runner.RunOnMainSync(() => {
            Check.Require(SavedSize() == shallow, "history depth changed saved selection size");
            anchor = Offset(List()!);
            main.Navigation.SelectedItemId = Resource.Id.tab_pairs;
            main.Navigation.SelectedItemId = Resource.Id.tab_activity;
        });
        await Ready(() => Window(names, 1) && Offset(List()!) == anchor, "return to reading position");
        main = await UiWait.Opened<Main>(runner, main.Recreate);
        page = main;
        await Ready(() => Window(names, 1) && Offset(List()!) == anchor, "recreate at the same physical row and offset");
        runner.SetInTouchMode(false);
        runner.RunOnMainSync(() => {
            var list = List()!;
            Check.Require(list.RequestFocus(), nameof(View.RequestFocus));
            list.SetSelectionFromTop(0, 0);
        });
        await Ready(() => Window(names, 1) && !List()!.CanScrollVertically(-1), "newer edge");
        Press(Keycode.DpadUp);
        runner.SetInTouchMode(true);
        await Ready(() => Window(names, 0) && Text(names[1]) != null, "newer window and surviving anchor");
    }

    internal async Task ThemedPopups(ThemeMode palette)
    {
        var name = palette == ThemeMode.Amoled ? "amoled" : "high-contrast";
        await Ready(() => main.HasWindowFocus && Text(Leaf) != null, name);
        // Both palettes paint a black canvas; only High contrast also paints a black raised panel.
        int Role(int attr) => Google.Android.Material.Color.MaterialColors.GetColor(main, attr, name);
        runner.RunOnMainSync(() => Check.Require(Role(Resource.Attribute.colorSurface) == Color.Black.ToArgb() &&
            (Role(Resource.Attribute.colorSurfaceContainerHigh) == Color.Black.ToArgb()) == (palette == ThemeMode.HighContrast), name));
        await CaptureOpened(name + "-pair-selector", () => Id(Resource.Id.home_pair_picker));
        runner.RunOnMainSync(() => Check.Require(BackgroundPixel(main.Navigation) ==
            Role(Resource.Attribute.colorSurfaceContainer), name + " navigation fill"));
        await Tap(() => Id(Resource.Id.tab_settings), "Settings tab");
        await CaptureWhole(name + "-theme", () => Id(Resource.Id.account_menu) != null ? Text(main.Appearance.Label(palette)) : null);
        await CaptureOpened(name + "-confirmation", () => Bin(ClientKey.EmptyBinNow),
            () => Check.Require(BackgroundPixel(Id(Resource.Id.design_bottom_sheet)!) == Role(Resource.Attribute.colorSurfaceContainerHigh), name + " confirmation fill"));
        await Tap(() => Named(ClientText.Get(ClientKey.Notices)), "Notices bell");
        await Capture(name + "-notices", () => Id(Resource.Id.notice_filter)?.Enabled == true && Text("blocked") != null);
        runner.RunOnMainSync(() => Check.Require(BackgroundPixel(Id(Resource.Id.design_bottom_sheet)!) ==
            Role(Resource.Attribute.colorSurfaceContainerHigh), name + " notices fill"));
        Back();
        await Ready(() => main.HasWindowFocus, "notices closed");
    }

    // A text of the bin's group once the group has its days and its size, so that nothing moves any more.
    private View? Bin(ClientKey key) => Whole(ClientKey.KeepFilesFor) && Whole(ClientKey.FilesSize) ? Text(ClientText.Get(key)) : null;
    private bool Whole(ClientKey row) => Text(ClientText.Get(row))?.Parent?.Parent is View { Enabled: true };

    private async Task Home()
    {
        await Capture("home-all", () => Id(Resource.Id.home_pair_picker)?.TooltipText == ClientText.Get(ClientKey.AllPairs) && Text(Leaf) != null);
        await CaptureWhole("home-all-changes", ChangesCard);
        await Tap(() => Id(Resource.Id.home_health_toggle), "collapse health");
        await CaptureWhole("home-health-hidden", () => Named(main.GetString(Resource.String.health_show)));
        await Tap(() => Id(Resource.Id.home_health_toggle), "restore health");
        await Tap(() => Id(Resource.Id.home_pair_picker), "pair selector");
        await Capture("pair-selector", () => Text("samples") != null);
        await Tap(() => Text("pair"), "choose pair");
        await Capture("home-selected", () => Id(Resource.Id.home_pair_picker)?.TooltipText == "pair" && Text(Leaf) != null);
        await CaptureWhole("home-selected-changes", ChangesCard);
        await Tap(() => Id(Resource.Id.home_period_picker), "period selector");
        await Capture("period-selector", () => Text(ClientText.Get(ClientKey.ActivityWeek)) != null); Back();
    }

    private async Task Pairs()
    {
        await Tap(() => Id(Resource.Id.tab_pairs), "Pairs tab");
        View? PairMenu() => Named(string.Format(main.GetString(Resource.String.pair_action), "pair", main.GetString(Resource.String.row_options)));
        using var bounds = new Rect();
        await Capture("pairs", () => main.Navigation.SelectedItemId == Resource.Id.tab_pairs &&
            PairMenu() is {} menu && menu.GetGlobalVisibleRect(bounds));
        await Tap(PairMenu, "pair options");
        var edit = main.GetString(Resource.String.pair_edit_action);
        await Capture("pair-overflow", () => Text(edit) != null);
        page = await LivingPair(await UiWait.Opened<PairActivity>(runner, openAsync: () => Tap(() => Text(edit), edit)));
        await Capture("edit-folders", () => Id(Resource.Id.editor_input) != null && Named(ClientText.Format(ClientKey.ChangeFolderSpoken, ClientText.Get(ClientKey.Dropbox))) != null);
        await Tap(() => Views.OfType<ImageButton>().FirstOrDefault(v => v.TooltipText == ClientText.Get(ClientKey.Account) || v.ContentDescription == "pair"), "account selector");
        await Capture("account-selector", () => Text(ClientText.Get(ClientKey.AddAccount)) != null); Back();
        await Ready(() => page.HasWindowFocus && Id(Resource.Id.editor_input) is EditText, "account selector closed");
        runner.RunOnMainSync(() => ((EditText)Id(Resource.Id.editor_input)!).Text = "Updated pair");
        await Tap(() => Id(Resource.Id.tab_activity), "leave edited draft");
        await Capture("confirmation", () => Text(ClientText.Get("DiscardRules")) != null);
        await Tap(() => Text(ClientText.Get("DiscardRules")), "discard fixture edit"); page = main;
    }

    // Home cards are children of the page; the period picker sits in the Changes card's header.
    private View? ChangesCard()
    {
        for (View? v = Id(Resource.Id.home_period_picker); v?.Parent is View parent; v = parent) if (parent == main.Page) return v;
        return null;
    }
}
