using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.ViewModels.Settings;

namespace Massdex.SyncShark.Desktop.Tests.Services;

[Collection(nameof(TestSupport.WpfCollection))]
public sealed class ActivityDensityTests(TestSupport.WpfTestApp wpf)
{
    [Fact]
    public void Compact_rows_apply_immediately_and_survive_restart() => wpf.Run(app =>
    {
        var directory = System.IO.Directory.CreateTempSubdirectory();
        var key = nameof(ActivityDensity); var original = app.Resources[key]; var icons = app.Resources[nameof(StatusIconStyle)];
        var presentation = app.Resources[nameof(ActivityPresentation)];
        try {
            var path = System.IO.Path.Combine(directory.FullName, "theme.txt");
            using var themes = new ThemeService(app, path); var settings = new SettingsViewModel(themes);
            Assert.False(settings.CompactActivity); settings.CompactActivity = true;
            Assert.Equal(ActivityDensity.Compact, app.Resources[key]);
            Assert.True(settings.Compact); Assert.False(settings.DetailedActivity);
            settings.DetailedActivity = true;
            Assert.True(settings.CompactActivity); Assert.False(settings.Compact);
            using var reopened = new ThemeService(app, path);
            Assert.True(new SettingsViewModel(reopened).CompactActivity);
            Assert.True(new SettingsViewModel(reopened).DetailedActivity);
            settings.CompactActivity = false; Assert.True(settings.DetailedActivity); Assert.Equal(ActivityDensity.Roomy, app.Resources[key]);
        } finally {
            if (original == null) app.Resources.Remove(key); else app.Resources[key] = original;
            if (icons == null) app.Resources.Remove(nameof(StatusIconStyle)); else app.Resources[nameof(StatusIconStyle)] = icons;
            if (presentation == null) app.Resources.Remove(nameof(ActivityPresentation)); else app.Resources[nameof(ActivityPresentation)] = presentation;
            directory.Delete(true);
        }
    });
}
