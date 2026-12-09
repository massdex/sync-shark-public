using System.Reflection;
using System.Windows.Controls;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Home;

namespace Massdex.SyncShark.Desktop.Tests.Views;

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
            // WPF constructs the mouse-originated ContextMenuOpening event internally.
            var opening = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
                BindingFlags.Instance | BindingFlags.NonPublic, null, [button, true, 0d, 0d], null)!;
            button.RaiseEvent(opening);
            var menu = button.ContextMenu!;
            try {
                Assert.True(opening.Handled);
                Assert.True(menu.IsOpen);
                vm.Selected=a;
                var copy = menu.Items.OfType<MenuItem>().SelectMany(group=>group.Items.OfType<MenuItem>()).Single(x => x.Command == vm.CopyLocal);
                copy.Command.Execute(copy.CommandParameter);
                Assert.Equal(b.Definition.LocalRoot, Assert.Single(external.CopiedTexts));
            } finally { menu.IsOpen = false; }
        });
    });

    [Fact]
    public void Home_and_pair_card_pause_menus_list_the_shared_durations_and_send_the_chosen_one() => wpf.Run(_ =>
    {
        var choices = global::SyncShark.Host.Presentation.PauseChoice.All;
        var a = TestHost.Pair("a", "Pair A", @"C:\A", "/A", "account");
        var b = TestHost.Pair("b", "Pair B", @"C:\B", "/B", "account");
        var host = new PauseRecorder(new ReleasedCommandHost([a, b]));
        var home = new HomeViewModel(host, _ => Task.CompletedTask, _ => {}, _ => {});
        WithView(new HomeView { DataContext = home }, view =>
        {
            var button = Buttons(view).Single(x => x is Massdex.SyncShark.Desktop.Presentation.OverflowMenuButton && x.IsVisible && x.ContextMenu?.ItemsSource != null);
            var menu = button.ContextMenu!; menu.PlacementTarget = button; menu.IsOpen = true;
            try {
                menu.UpdateLayout();
                var items = menu.Items.Cast<MenuItem>().ToArray();
                Assert.Equal(choices.Select(c => c.Choice), items.Select(x => x.CommandParameter));
                Assert.Equal(choices.Select(c => Massdex.SyncShark.Desktop.Text.DesktopText.Get(c.TextKey)), items.Select(x => x.Header));
                items[0].Command.Execute(items[0].CommandParameter);
                Assert.True(host.Last is { Paused: true, ResumeAt: not null } last && last.Id == home.Selected!.Definition.Id);
            } finally { menu.IsOpen = false; }
        });
        var pairs = new PairsViewModel(host, new RecordingDialogService(), new RecordingExternalActions(), new(host, new RecordingExternalActions()));
        var target = host.Pairs.Single(p => !p.Definition.Rules.Paused);
        WithView(new PairsView { DataContext = pairs }, view =>
        {
            var button = Buttons(view).Single(x => Equals(x.DataContext, target) && x.ContextMenu != null);
            var opening = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
                BindingFlags.Instance | BindingFlags.NonPublic, null, [button, true, 0d, 0d], null)!;
            button.RaiseEvent(opening);
            var menu = button.ContextMenu!;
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

    // Records the last pause request so a test can see the resume time each duration sends.
    private sealed class PauseRecorder(Massdex.SyncShark.Desktop.Host.IStructuredHost inner) : Massdex.SyncShark.Desktop.Host.IStructuredHost
    {
        public SetPaused? Last { get; private set; }
        public string? UnavailableReason => inner.UnavailableReason;
        public event Action? Changed { add => inner.Changed += value; remove => inner.Changed -= value; }
        public IReadOnlyCollection<PairInfo> Pairs => inner.Pairs;
        public Task<ApiResult> StreamAsync<T>(string method, T input, Func<System.Text.Json.JsonElement, Task> output, CancellationToken ct) => inner.StreamAsync(method, input, output, ct);
        public Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default) { if (input is SetPaused pause) Last = pause; return inner.Call(method, input, ct); }
    }
}
