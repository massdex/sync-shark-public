namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public class FixNamesPreferenceTests
{
    [Fact]
    public void The_pair_choice_saves_as_in_settings_on_and_off()
    {
        var host = new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account")]);
        var external = new RecordingExternalActions();
        var preference = new PairsViewModel(host, new RecordingDialogService(), external, new(host, external)).FixNames;
        Assert.Equal(PairUpdate.AsApp, preference.Value);
        foreach (var choice in new[] { PairUpdate.On, PairUpdate.Off, PairUpdate.AsApp })
        {
            preference.Value = choice;
            Assert.Equal(choice, preference.Value);
            Assert.Equal(choice switch { PairUpdate.On => true, PairUpdate.Off => false, _ => (bool?)null }, host.Pairs.Single().Definition.Rules.FixWindowsNames);
        }
        Assert.Equal(3, preference.Choices.Count);
    }

    /// <summary>A pair setting and a pause that could not be saved ask Try Again through the page's own dialogs.</summary>
    [Fact]
    public async Task Changes_that_could_not_be_saved_ask_through_the_given_dialogs()
    {
        var external = new RecordingExternalActions(); var dialogs = new RecordingDialogService { ConfirmResult = false };
        var host = new UnsavedHost(new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account")]));
        var page = new PairsViewModel(host, dialogs, external, new(host, external));
        page.FixNames.Value = PairUpdate.On; Assert.Single(dialogs.Confirmations);
        await page.Pause.ExecuteAsync(page.Selected); Assert.Equal(2, dialogs.Confirmations.Count);
        Assert.All(dialogs.Confirmations, asked => Assert.Equal("Sync Shark", asked.Title)); // Not a page of the app: neither action was made in Settings.
    }

    // No change of a pair can be saved.
    private sealed class UnsavedHost(ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        public override Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default) =>
            input is PairUpdate or SetPaused ? Task.FromResult(new ApiResult(ApiResult.Failed, Refusal: global::SyncShark.Core.Contracts.TextKey.SettingsSaveFailed)) : Host.Call(method, input, ct);
    }
}
