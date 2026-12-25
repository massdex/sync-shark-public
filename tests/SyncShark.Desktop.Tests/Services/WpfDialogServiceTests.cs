using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using Massdex.SyncShark.Desktop.Views.Dialogs;

namespace Massdex.SyncShark.Desktop.Tests.Services;

/// <summary>The rename prompt is a window of the app, in its theme, and tells Cancel from an empty name.</summary>
[Collection(nameof(WpfCollection))]
public sealed class WpfDialogServiceTests(WpfTestApp wpf)
{
    /// <summary>Rename gives the typed name and Cancel gives null, from a window painted with the theme's own brush.</summary>
    [Theory, InlineData(true, "new.txt"), InlineData(false, null)]
    public void Renaming_asks_in_the_apps_own_window(bool accept, string? expected) => wpf.Run(app =>
    {
        app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var window = Assert.Single(app.Windows.OfType<NameWindow>());
            try
            {
                Assert.Equal("old.txt", window.NameBox.Text);
                Assert.Same(app.FindResource("Canvas"), window.Background);
                window.NameBox.Text = "new.txt";
                var button = accept ? window.Footer.ConfirmButton : window.Footer.CancelButton;
                ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
            }
            catch { window.Close(); throw; }
        });
        Assert.Equal(expected, new WpfDialogService().FileName("old.txt"));
    });
}
