using Massdex.SyncShark.Desktop.Services;
namespace Massdex.SyncShark.Desktop.Tests.Services;
public sealed class ThemeServiceTests
{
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
