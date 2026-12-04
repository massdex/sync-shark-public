using Massdex.SyncShark.Desktop.Services;
namespace Massdex.SyncShark.Desktop.Tests.Services;
public sealed class ThemeServiceTests
{
    [Fact]
    public void Restart_loads_the_saved_theme_and_high_contrast_overrides_it() => TestSupport.WpfTestApp.Run(app =>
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
