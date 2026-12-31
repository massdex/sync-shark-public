using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using SyncShark.Cli.Shared;
using EngineText = SyncShark.Core.Contracts.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Checks for a release and installs the offered one.</summary>
public sealed class AppUpdates : ViewModelBase
{
    private readonly ReleaseUpdates updates;
    internal Func<Task<bool>>? ResolveDrafts { get; init; }
    private ReleaseUpdate? offer;

    internal AppUpdates(ReleaseUpdates updates)
    {
        this.updates = updates;
        // Keep the button parameter null: foreground events pass EventArgs so failed automatic checks stay silent.
        Check = Bind(parameter => CheckAsync(parameter is EventArgs), _ => !Busy);
        Install = Command(() => InstallAsync(() => updates.DownloadAndLaunchAsync(offer!, ask: ResolveDrafts)), () => !Busy && offer != null);
    }

    /// <summary>Looks for a newer release.</summary>
    public AsyncRelayCommand Check { get; }

    /// <summary>Downloads and starts the offered release's setup.</summary>
    public AsyncRelayCommand Install { get; }

    /// <summary>Whether a check or an installation is running; from its press to its end no check replaces the offer.</summary>
    public bool Busy { get; private set; }

    /// <summary>Whether a newer release was found.</summary>
    public bool HasOffer => offer != null;

    /// <summary>What the last check or installation said.</summary>
    public string? Text { get; private set; }

    internal async Task InstallAsync(Func<Task<bool>> install)
    {
        var before = Text;
        Begin(ClientKey.UpdateDownloading);
        try
        {
            Text = await install() ? ClientText.Format(ClientKey.UpdateLaunchedFormat, EngineText.Get(TextKey.UpdateLaunched)) : before;
        }
        catch (Exception ex)
        {
            Text = ClientText.Get(ClientKey.UpdateFailed) + ex.Data[TextKey.UpdateCleanup];
            throw;
        }
        finally { End(); }
    }

    private async Task CheckAsync(bool automatic)
    {
        if (automatic)
        {
            Busy = true;
            Install.RaiseCanExecuteChanged();
        }
        else
        {
            Begin(ClientKey.UpdateChecking);
            offer = null;
        }
        try
        {
            (offer, Text) = await updates.PreviewAsync();
            LogFiles.Result(nameof(SettingsViewModel.CheckForUpdates), ApiResult.Success.Status);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var failure = LogFiles.Report(nameof(SettingsViewModel.CheckForUpdates), ex);
            if (automatic) return;
            Text = ReleaseUpdates.CheckFailure(ex);
            if (Text == null) ErrorMessage = failure;
        }
        finally { End(); }
    }

    private void Begin(ClientKey text)
    {
        ClearError();
        Busy = true;
        Text = ClientText.Get(text);
        Notify();
    }

    private void End()
    {
        Busy = false;
        Notify();
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(Busy));
        OnPropertyChanged(nameof(HasOffer));
        OnPropertyChanged(nameof(Text));
        Check.RaiseCanExecuteChanged();
        Install.RaiseCanExecuteChanged();
    }
}
