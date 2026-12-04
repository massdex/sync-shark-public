using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.Services;
namespace Massdex.SyncShark.Desktop.Tests.Services;
[Collection(nameof(WpfCollection))]
public sealed class ThemeServiceTests(WpfTestApp wpf)
{
    [Fact]
    public void Restart_loads_the_saved_theme_and_high_contrast_overrides_it() => wpf.Run(app =>
    {
        var directory = System.IO.Directory.CreateTempSubdirectory();
        var original = app.Resources.MergedDictionaries[0];
        try {
            var path = System.IO.Path.Combine(directory.FullName,"theme.txt");
            using (var first = new ThemeService(app,path)) first.Select(ThemeMode.Amoled);
            using var restarted = new ThemeService(app,path);
            Assert.Equal(ThemeMode.Amoled,restarted.Preference);
            Assert.Equal(ThemeMode.HighContrast,ThemeService.Resolve(restarted.Preference,true,false));
        } finally { app.Resources.MergedDictionaries[0] = original; directory.Delete(true); }
    });

    [Fact]
    public void Icon_style_updates_activity_marks_and_survives_restart_independently_of_theme() => wpf.Run(app =>
    {
        var directory = System.IO.Directory.CreateTempSubdirectory();
        var key = nameof(StatusIconStyle); var original = app.Resources[key];
        try {
            var path = System.IO.Path.Combine(directory.FullName,"theme.txt");
            using var first = new ThemeService(app,path); Assert.Equal(StatusIconStyle.Combined, first.IconStyle);
            foreach (var style in Enum.GetValues<StatusIconStyle>()) {
                first.SelectIcons(style); Assert.Equal(style, app.Resources[key]);
                using var restarted = new ThemeService(app,path);
                Assert.Equal(style, restarted.IconStyle); Assert.Equal(ThemeMode.System, restarted.Preference);
            }
        } finally { if (original == null) app.Resources.Remove(key); else app.Resources[key] = original; directory.Delete(true); }
    });

    [Theory]
    [InlineData(ThemeMode.System)] [InlineData(ThemeMode.Light)] [InlineData(ThemeMode.Dark)] [InlineData(ThemeMode.Amoled)]
    public void High_contrast_overrides_every_saved_choice(ThemeMode mode)
        => Assert.Equal(ThemeMode.HighContrast,ThemeService.Resolve(mode,true,true));
    [Fact] public void System_follows_Windows_but_explicit_choices_do_not()
    {
        Assert.Equal(ThemeMode.Dark,ThemeService.Resolve(ThemeMode.System,false,true));
        Assert.Equal(ThemeMode.Light,ThemeService.Resolve(ThemeMode.System,false,false));
        Assert.Equal(ThemeMode.Amoled,ThemeService.Resolve(ThemeMode.Amoled,false,false));
    }
}
