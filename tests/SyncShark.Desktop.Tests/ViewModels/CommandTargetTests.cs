using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using TextKey = SyncShark.Core.Contracts.TextKey;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>A command with several steps ends at the device it began on, also when another device is picked between two of them.</summary>
public sealed class CommandTargetTests
{
    private const string Design = TestHost.DesignPairId, Team = TestHost.TeamPairId;
    private static readonly ApiResult Ok = new(ApiResult.Ok), Download = new(ApiResult.Choice, Reason: "1 file"), NotSaved = new(ApiResult.Failed, Refusal: TextKey.SettingsSaveFailed),
        Done = new(ApiResult.Ok, NoticeActionResult.Of([NoticeActionResult.Done])), Missing = new(ApiResult.Refused, Reason: "Folder missing");

    private sealed class Rig(ShellViewModel shell, DeviceHost host) : IDisposable
    {
        internal ShellViewModel Shell => shell;
        internal DeviceHost Host => host;
        /// <summary>A third device, picked between the laptop and the return.</summary>
        private static readonly DeviceInfo Desk = DeviceHost.Laptop with { Id = new('d', DeviceHost.LaptopId.Length), Name = "Desk" };
        internal HomeViewModel Home => shell.Navigation.Select(n => n.ViewModel).OfType<HomeViewModel>().Single();
        internal NoticesViewModel Notices => shell.Navigation.Select(n => n.ViewModel).OfType<NoticesViewModel>().Single();
        /// <summary>The pair of each step that reached this device's host.</summary>
        internal List<string?> Steps { get; } = [];

        internal static async Task<Rig> Open()
        {
            var (shell, host, dialogs) = await ShellViewModelTests.WithDevices(TestHost.CreateHost(), Desk);
            dialogs.Choice = true;
            return new(shell, host);
        }

        /// <summary>Gives the steps these answers in turn, null for the sample host's own; the laptop is picked while the first is on its way.</summary>
        internal void Script(params ApiResult?[] answers) => host.Answer = (method, input) => {
            if (!HostMethods.Changing.Contains(method)) return null;
            var pair = input switch { RemovePair i => i.Id, AcceptRoots i => i.Id, SetPaused i => i.Id, SetExclusion i => i.Id, ItemRename i => i.Pair, ItemList i => i.Pair, _ => null };
            Steps.Add(pair);
            if (Steps.Count == 1) shell.Runs.Devices.Selected = (DeviceHost.Account, DeviceHost.LaptopId);
            return answers[Math.Min(Steps.Count, answers.Length) - 1];
        };

        internal async Task Show(ClientKey page)
        {
            shell.SelectedNavigation = shell.Navigation.Single(n => n.Title == ClientText.Get(page));
            await Task.WhenAll(Notices.Load, Home.Notices.Load);
        }

        internal void PickDesk() => shell.Runs.Devices.Selected = (Desk.Account, Desk.Id);

        internal async Task Return()
        {
            shell.Runs.Devices.Selected = (string.Empty, string.Empty);
            await Task.WhenAll(Notices.Load, Home.Notices.Load);
        }

        /// <summary>The laptop's pages hold its own pair and no word of this device.</summary>
        internal async Task ShowsOnlyTheLaptop()
        {
            Assert.True(shell.Runs.Devices.Away);
            await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported());
            Assert.Equal(DeviceHost.PairId, Assert.Single(shell.PairsPage.Pairs).Facts.Definition.Id);
            Assert.Equal((null, null, null, string.Empty), (Notices.ErrorMessage, Notices.ActionText, Home.Notices.ErrorMessage, Home.Output));
        }

        public void Dispose() => shell.Dispose();
    }

    private static NoticeTarget Notice(string pair, string? path, string code, params string[] actions) => new(pair, "Pair", new(path, code, Actions: actions), false);

    /// <summary>Every step of a command goes to the pairs of this device, though the laptop is picked during the first step, and leaves no word on the pages of either.</summary>
    [Theory]
    [InlineData("remove", ClientKey.Pairs, 2), InlineData("remove, not saved", ClientKey.Pairs, 2), InlineData("keep", ClientKey.Pairs, 2), InlineData("reset", ClientKey.Pairs, 2), InlineData("pause", ClientKey.Pairs, 2), InlineData("pause on Home", ClientKey.HomePage, 2)]
    [InlineData("keep on its notice", ClientKey.Notices, 2), InlineData("reset on its notice", ClientKey.Notices, 2), InlineData("reset on Home", ClientKey.HomePage, 2), InlineData("exclude one", ClientKey.Notices, 2), InlineData("rename one", ClientKey.Notices, 2), InlineData("exclude a set", ClientKey.Notices, 4)]
    public async Task Every_step_goes_to_the_device_of_the_first(string command, ClientKey where, int steps)
    {
        using var rig = await Rig.Open();
        var page = rig.Shell.PairsPage;
        await rig.Show(where);
        PairInfo Here(string id) => rig.Host.Pairs.Single(p => p.Definition.Id == id);
        var changed = Notice(Team, null, nameof(TextKey.FailRootChanged)); // The pair is stopped, which Reset looks up again after its question.
        string[] expected = [.. Enumerable.Repeat(command.StartsWith("keep") || command.StartsWith("reset") ? Team : Design, steps)];
        switch (command) {
            case "remove":
                rig.Script(new(ApiResult.Choice, new Removal(Removal.NeedsChoice, ["download", "now"])), Ok);
                await page.Remove.ExecuteAsync(Here(Design));
                break;
            case "remove, not saved":
                rig.Script(NotSaved, Ok);
                await page.Remove.ExecuteAsync(Here(Design));
                break;
            case "keep" or "reset":
                rig.Script(Download, Ok);
                await (command == "keep" ? page.KeepRoots : page.ResetRoots).ExecuteAsync(Here(Team));
                break;
            case "pause":
                rig.Script(NotSaved, Ok);
                await page.Pause.ExecuteAsync((Here(Design), (string?)null));
                break;
            case "pause on Home":
                rig.Script(NotSaved, Ok);
                rig.Home.SelectedPairId = Design;
                await rig.Home.TogglePause.ExecuteAsync(null);
                break;
            case "keep on its notice" or "reset on its notice":
                rig.Script(Download, Ok);
                await (command.StartsWith("keep") ? rig.Notices.KeepRoots : rig.Notices.ResetRoots).ExecuteAsync(changed);
                break;
            case "reset on Home":
                rig.Script(Download, Ok);
                await rig.Home.Notices.ResetRoots.ExecuteAsync(changed);
                break;
            case "exclude one":
                rig.Script(null, null);
                await rig.Notices.Exclude.ExecuteAsync(Notice(Design, "Folder", nameof(TextKey.FailKindDiffers), NoticeOffer.Exclude));
                break;
            case "rename one":
                rig.Script(new(ApiResult.Ok, new Page<RenameLine>([new("a:", nameof(TextKey.FailNameForbidden), "a:", "id:a", "a_")], null)), Done);
                await rig.Notices.Rename.ExecuteAsync(Notice(Design, "a:", nameof(TextKey.FailNameForbidden), NoticeOffer.Rename));
                break;
            default:
                rig.Notices.Choices.Reasons[0].Selected = true;
                await rig.Notices.Load;
                ApiResult preview = new(ApiResult.Ok, new Page<FolderStateOutcome>([new("Folder", "synced", "synced", false, "both", "stopSync", null, null, "notKnown", [], [])], null));
                rig.Script(preview, preview, Done);
                await rig.Notices.Exclude.ExecuteAsync(rig.Notices.Choices);
                expected = [Design, Team, Design, Team];
                break;
        }
        Assert.Equal(expected, rig.Steps);
        await rig.ShowsOnlyTheLaptop();
        await rig.Return();
        Assert.Equal((false, false, false, null, string.Empty), (page.HasError, rig.Notices.HasError, rig.Home.Notices.HasError, rig.Notices.ActionText, rig.Home.Output));
        Assert.Contains(rig.Shell.Runs.Host.Pairs, p => p.Definition.Id == Design);
    }

    /// <summary>What failed meanwhile is told once, on this device's own page after the return, also when a third device was picked in between.</summary>
    [Theory, InlineData("remove"), InlineData("pause on Home"), InlineData("keep on Home"), InlineData("ignore a set")]
    public async Task A_failure_waits_for_the_return(string command)
    {
        using var rig = await Rig.Open();
        Func<string?> told;
        if (command == "remove") {
            await rig.Show(ClientKey.Pairs);
            rig.Script(new(ApiResult.Choice, new Removal(Removal.NeedsChoice, ["download", "now"])), Missing);
            await rig.Shell.PairsPage.Remove.ExecuteAsync(rig.Host.Pairs.Single(p => p.Definition.Id == Design));
            told = () => rig.Shell.PairsPage.ErrorMessage;
        } else if (command == "pause on Home") {
            rig.Script(NotSaved, Missing);
            rig.Home.SelectedPairId = Design;
            await rig.Home.TogglePause.ExecuteAsync(null);
            told = () => rig.Home.Output is { Length: > 0 } text ? text : null;
        } else if (command == "keep on Home") {
            rig.Script(Download, Missing);
            await rig.Home.Notices.KeepRoots.ExecuteAsync(Notice(Team, null, nameof(TextKey.FailRootChanged)));
            told = () => rig.Home.Notices.ErrorMessage;
        } else {
            await rig.Show(ClientKey.Notices);
            rig.Script(Done, Missing);
            await rig.Notices.Ignore.ExecuteAsync(rig.Notices.Choices);
            told = () => rig.Notices.ErrorMessage;
        }
        Assert.Equal(2, rig.Steps.Count);
        await rig.ShowsOnlyTheLaptop();
        rig.PickDesk();
        Assert.Equal((null, null, string.Empty), (rig.Notices.ErrorMessage, rig.Home.Notices.ErrorMessage, rig.Home.Output));
        await rig.Return();
        Assert.Contains("Folder missing", told());
        rig.Shell.Runs.Devices.Selected = (DeviceHost.Account, DeviceHost.LaptopId);
        await rig.Return();
        Assert.Null(told());
    }

    /// <summary>A set that stops after the user went to another device and came back has lost its progress line, so the error line tells it.</summary>
    [Fact]
    public async Task A_set_that_stops_after_a_round_trip_is_told()
    {
        using var rig = await Rig.Open();
        await rig.Show(ClientKey.Notices);
        rig.Script(Done, Missing);
        var script = rig.Host.Answer!;
        rig.Host.Answer = (method, input) => {
            var answer = script(method, input);
            if (rig.Shell.Runs.Devices.Away) rig.Shell.Runs.Devices.Selected = (string.Empty, string.Empty);
            return answer;
        };
        await rig.Notices.Ignore.ExecuteAsync(rig.Notices.Choices);
        await rig.Notices.Load;
        Assert.Equal(2, rig.Steps.Count);
        Assert.Contains("Folder missing", rig.Notices.ErrorMessage);
        Assert.Null(rig.Notices.ActionText);
    }

    /// <summary>A failure that waits for the return outlives the answer of another command that went well.</summary>
    [Fact]
    public async Task A_waiting_failure_is_not_taken_back_by_another_command()
    {
        using var rig = await Rig.Open();
        await rig.Show(ClientKey.Notices);
        var notice = Notice(Design, "Folder", nameof(TextKey.FailSkipped), NoticeOffer.Ignore, NoticeOffer.Retry);
        var refused = Task.CompletedTask;
        rig.Host.Answer = (method, _) => {
            if (method == HostMethods.ItemRetry) {
                rig.Shell.Runs.Devices.Selected = (DeviceHost.Account, DeviceHost.LaptopId);
                return Missing;
            }
            if (method != HostMethods.ItemSetIgnored) return null;
            refused = rig.Notices.Retry.ExecuteAsync(notice);
            return Ok;
        };
        await rig.Notices.Ignore.ExecuteAsync(notice);
        await refused;
        await rig.ShowsOnlyTheLaptop();
        await rig.Return();
        Assert.Contains("Folder missing", rig.Notices.ErrorMessage);
    }
}
