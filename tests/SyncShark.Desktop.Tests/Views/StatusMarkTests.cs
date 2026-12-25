namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The status mark in each icon style.</summary>
[Collection(nameof(WpfCollection))]
public sealed class StatusMarkTests(WpfTestApp wpf)
{
    /// <summary>The mark follows each of the three styles.</summary>
    [Fact]
    public void Status_mark_honours_colour_symbols_and_combined() => wpf.Run(app =>
    {
        var key=nameof(StatusIconStyle); var prior=app.Resources[key];
        var window=new Window {ShowInTaskbar=false,ShowActivated=false};
        try {
            var mark=new ContentPresenter {Content=TrayState.Paused,ContentTemplate=(DataTemplate)app.FindResource("StatusMark")};
            window.Content=mark; window.Show();
            foreach(var mode in Enum.GetValues<StatusIconStyle>()) {
                app.Resources[key]=mode; window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle); window.UpdateLayout();
                var fin=FindVisualChildren<System.Windows.Shapes.Path>(mark).Single(p=>p.Name=="Fin");
                Assert.Same(mode==StatusIconStyle.Symbol ? mark.FindResource("Ink") : StatusColour.For(TrayState.Paused).Colour,fin.Fill);
                var corner=FindVisualChildren<Border>(mark).Single(b=>b.Name=="Corner");
                Assert.Equal(mode==StatusIconStyle.Colour ? Visibility.Collapsed : Visibility.Visible,corner.Visibility);
            }
        } finally { window.Close(); if(prior==null) app.Resources.Remove(key); else app.Resources[key]=prior; }
    });
}
