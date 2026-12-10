using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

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
}
