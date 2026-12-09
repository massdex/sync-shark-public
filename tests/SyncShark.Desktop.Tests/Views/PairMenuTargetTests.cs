using System.Reflection;
using System.Windows.Controls;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.Views.FolderPairs;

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
}
