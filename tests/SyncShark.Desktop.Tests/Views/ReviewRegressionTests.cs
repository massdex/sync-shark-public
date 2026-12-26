namespace Massdex.SyncShark.Desktop.Tests.Views;

[Collection(nameof(WpfCollection))]
public sealed partial class ReviewRegressionTests(WpfTestApp wpf)
{
    internal static ReleasedCommandHost Host() => new(new[] { TestHost.Pair("sample", "Documents", @"C:\sample", "/Documents", "account") });

    internal static IEnumerable<Button> Buttons(DependencyObject root) => XamlSmokeTests.FindVisualChildren<Button>(root);

    /// <summary>Every state colour loads as a brush that can be seen, in each shipped theme.</summary>
    [Theory, InlineData("Light"), InlineData("Dark"), InlineData("Amoled"), InlineData("HighContrast")]
    public void State_brushes_load_opaque(string theme) => wpf.Run(theme, app =>
    {
        foreach (var key in new[] { "RunningBrush", "AttentionBrush", "PausedBrush", "MutedInkBrush", "FinishedBrush" })
            Assert.Equal(byte.MaxValue, Assert.IsType<System.Windows.Media.SolidColorBrush>(app.TryFindResource(key)).Color.A);
    });

    internal static void WithView(UserControl view, Action<UserControl> test)
    {
        var window = new Window { Content = view, Width = 1000, Height = 680, ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = SystemParameters.VirtualScreenLeft - 1100 };
        try { window.Show(); window.UpdateLayout(); test(view); }
        finally { window.Close(); }
    }
}
