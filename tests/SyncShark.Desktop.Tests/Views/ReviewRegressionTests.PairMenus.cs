using System.Reflection;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Home;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The menus of the pair cards, Home and Notices act on the row they were opened from.</summary>
public sealed partial class ReviewRegressionTests
{
    [Fact]
    public void Right_click_menu_copies_the_clicked_pairs_path() => wpf.Run(_ =>
    {
        var a = TestHost.Pair("a", "Pair A", @"C:\A", "/A", "account");
        var b = TestHost.Pair("b", "Pair B", @"C:\B", "/B", "account");
        var host = new ReleasedCommandHost([a, b]);
        var external = new RecordingExternalActions();
        var vm = new PairsViewModel(host, new RecordingDialogService(), external, new(host, external));
        WithView(new PairsView { DataContext = vm }, view =>
        {
            Assert.Equal(a, vm.Selected);
            var list = ((Grid)view.Content).Children.OfType<ListBox>().Single();
            list.ScrollIntoView(vm.Pairs.Single(row=>row.Facts==b)); list.UpdateLayout();
            var button = Buttons(view).Single(x => Equals(x.DataContext, b) && x.ContextMenu != null);
            var menu = RightClick(button);
            try {
                Assert.True(menu.IsOpen);
                Assert.Equal(System.Windows.Controls.Primitives.PlacementMode.Bottom, menu.Placement);
                vm.Selected=a;
                var copy = menu.Items.OfType<MenuItem>().SelectMany(group=>group.Items.OfType<MenuItem>()).Single(x => x.Command == vm.CopyLocal);
                copy.Command.Execute(copy.CommandParameter);
                Assert.Equal(b.Definition.LocalRoot, Assert.Single(external.CopiedTexts));
            } finally { menu.IsOpen = false; }
        });
    });

    // WPF constructs the mouse-originated ContextMenuOpening event internally.
    internal static ContextMenu RightClick(Button button)
    {
        var opening = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
            BindingFlags.Instance | BindingFlags.NonPublic, null, [button, true, 0d, 0d], null)!;
        button.RaiseEvent(opening);
        Assert.True(opening.Handled);
        return button.ContextMenu!;
    }

    [Fact]
    public void Home_and_pair_card_pause_menus_list_the_shared_durations_and_send_the_chosen_one() => wpf.Run(_ =>
    {
        var choices = global::SyncShark.Cli.Shared.Api.PauseChoice.All;
        var a = TestHost.Pair("a", "Pair A", @"C:\A", "/A", "account");
        var b = TestHost.Pair("b", "Pair B", @"C:\B", "/B", "account");
        var host = new PauseRecorder(new ReleasedCommandHost([a, b]));
        var home = new HomeViewModel(host, _ => Task.CompletedTask, _ => {}, _ => {}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions()) { SelectedPairId = "a" };
        WithView(new HomeView { DataContext = home }, view =>
        {
            var button = Buttons(view).Single(x => x is Massdex.SyncShark.Desktop.Presentation.OverflowMenuButton && x.IsVisible && x.ContextMenu?.ItemsSource != null);
            var menu = button.ContextMenu!; menu.PlacementTarget = button; menu.IsOpen = true;
            try {
                menu.UpdateLayout();
                var items = menu.Items.Cast<MenuItem>().ToArray();
                Assert.Equal(choices.Select(c => c.Choice), items.Select(x => x.CommandParameter));
                Assert.Equal(choices.Select(c => ClientText.Get(c.TextKey)), items.Select(x => x.Header));
                items[0].Command.Execute(items[0].CommandParameter);
                Assert.True(host.Last is { Paused: true, ResumeAt: not null } last && last.Id == home.Selected!.Definition.Id);
            } finally { menu.IsOpen = false; }
        });
        var pairs = new PairsViewModel(host, new RecordingDialogService(), new RecordingExternalActions(), new(host, new RecordingExternalActions()));
        var target = host.Pairs.Single(p => !p.Definition.Rules.Paused);
        WithView(new PairsView { DataContext = pairs }, view =>
        {
            var button = Buttons(view).Single(x => Equals(x.DataContext, target) && x.ContextMenu != null);
            var menu = RightClick(button);
            try {
                var pause = menu.Items.OfType<MenuItem>().Single(x => x.Tag == pairs.Pause);
                var items = pause.Items.Cast<MenuItem>().ToArray();
                Assert.Equal(choices.Select(c => (object)(target, (string?)c.Choice)), items.Select(x => x.CommandParameter));
                pause.IsSubmenuOpen = true; pause.UpdateLayout();
                items[1].Command.Execute(items[1].CommandParameter);
                Assert.True(host.Last is { Paused: true, ResumeAt: not null } last && last.Id == target.Definition.Id);
            } finally { menu.IsOpen = false; }
        });
    });

    /// <summary>Only a root-change notice's row menu shows Keep roots and Reset roots.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public async Task Root_change_notice_menu_offers_both_root_actions(string theme)
    {
        var host = new ReleasedCommandHost([TestHost.Pair("p", "Pair A", @"C:\A", "/A", "account")]);
        host.Items("p").Add((new(null, nameof(global::SyncShark.Core.Contracts.TextKey.FailRootChanged), "Folder changed"), false));
        host.Items("p").Add(TestHost.Notice("In use", "Notes/one.txt", null));
        var vm = new NoticesViewModel(host, new RecordingDialogService(), new RecordingExternalActions());
        vm.Refresh(); await vm.Load;
        wpf.Run(theme, app => {
            WithView(new Massdex.SyncShark.Desktop.Views.Notices.NoticesView { DataContext = vm }, view =>
            {
                var menus = Buttons(view).Where(x => x.Name == "More" && x.IsVisible).ToArray();
                Assert.Equal(2, menus.Length);
                foreach (var button in menus) {
                    var row = Assert.IsType<NoticeRow>(button.DataContext); var rootChanged = row.Target.Item.Path == null;
                    var menu = button.ContextMenu!; menu.PlacementTarget = button; menu.IsOpen = true;
                    try {
                        menu.UpdateLayout();
                        FolderChangesRenderTests.PictureFile(menu, rootChanged ? "Notice-menu-root-changed" : "Notice-menu-file", theme);
                        var shown = menu.Items.OfType<MenuItem>().Where(x => x.Visibility == System.Windows.Visibility.Visible).Select(x => x.Command).ToArray();
                        Assert.Equal(rootChanged, shown.Contains(vm.KeepRoots)); Assert.Equal(rootChanged, shown.Contains(vm.ResetRoots));
                    } finally { menu.IsOpen = false; }
                }
            });
        });
    }

    /// <summary>The row menu, the title row and the detail panel show exactly the actions the notice offers, each with its own command.</summary>
    [Fact]
    public async Task Each_place_shows_the_notice_actions_that_are_offered()
    {
        string[] offered = [NoticeOffer.Retry, NoticeOffer.Ignore, NoticeOffer.Mute, NoticeOffer.SyncAgain, NoticeOffer.KeepNotSynced, NoticeOffer.Exclude,
            NoticeOffer.KeepDropboxOnly, NoticeOffer.Rename, NoticeOffer.Swap, NoticeOffer.DeleteRefusedVersion, NoticeOffer.UseThisVersion];
        var host = new ReleasedCommandHost([TestHost.Pair("p", "Pair A", @"C:\A", "/A", "account")]);
        host.Items("p").Add((new("one.txt", nameof(global::SyncShark.Core.Contracts.TextKey.RecycleUnavailable), "Offers all", Actions: offered, Version: "v1"), false));
        var vm = new NoticesViewModel(host, new RecordingDialogService(), new RecordingExternalActions()); vm.Refresh(); await vm.Load; vm.Detail = Assert.Single(vm.ActivityRows);
        wpf.Run(_ => WithView(new Massdex.SyncShark.Desktop.Views.Notices.NoticesView { DataContext = vm }, view =>
        {
            var buttons = Buttons(view).Where(b => b.IsVisible).ToArray(); var more = Assert.Single(buttons, b => b.Name == "More");
            Assert.Equal([vm.Retry, vm.Ignore, vm.Exclude, vm.KeepDropboxOnly, vm.Rename, vm.Swap, vm.KeepNotSynced], buttons.Where(b => b.CommandParameter == vm.Choices).Select(b => b.Command));
            Assert.Equal([vm.SyncAgain, vm.KeepNotSynced], buttons.Where(b => Equals(b.CommandParameter, vm.Detail.Target)).Select(b => b.Command));
            var menu = more.ContextMenu!; menu.PlacementTarget = more; menu.IsOpen = true;
            try {
                menu.UpdateLayout();
                var shown = menu.Items.OfType<MenuItem>().Where(x => x.Visibility == System.Windows.Visibility.Visible && Equals(x.CommandParameter, vm.Detail.Target)).ToArray();
                Assert.Equal([vm.UseThisVersion, vm.Retry, vm.Ignore, vm.Mute, vm.SyncAgain, vm.KeepNotSynced, vm.Exclude, vm.KeepDropboxOnly, vm.Rename, vm.Swap, vm.Delete], shown.Select(x => x.Command));
                Assert.Equal(ClientText.Get(ClientKey.NoticeMuteFile), shown[3].Header); Assert.Equal("Use This PC's Version", shown[0].Header);
            } finally { menu.IsOpen = false; }
        }));
    }

    // Records the last pause request so a test can see the resume time each duration sends.
    private sealed class PauseRecorder(ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        public SetPaused? Last { get; private set; }
        public override Task<ApiResult> StreamAsync<T>(string method, T input, Func<System.Text.Json.JsonElement, Task> output, CancellationToken ct) => Host.StreamAsync(method, input, output, ct);
        public override Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default) { if (input is SetPaused pause) Last = pause; return Host.Call(method, input, ct); }
    }
}
