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

    private sealed class Rig(ShellViewModel shell, DeviceHost host, RecordingDialogService dialogs) : IDisposable
    {
        internal ShellViewModel Shell => shell;
        internal DeviceHost Host => host;
        /// <summary>A third device, picked between the laptop and the return.</summary>
        private static readonly DeviceInfo Desk = DeviceHost.Laptop with { Id = new('d', DeviceHost.LaptopId.Length), Name = "Desk" };
        internal HomeViewModel Home => shell.Navigation.Select(n => n.ViewModel).OfType<HomeViewModel>().Single();
        internal NoticesViewModel Notices => shell.Navigation.Select(n => n.ViewModel).OfType<NoticesViewModel>().Single();
        /// <summary>The pair of each step that reached this device's host.</summary>
        internal List<string?> Steps { get; } = [];
        internal RecordingDialogService Dialogs => dialogs;
        /// <summary>The page opened after the pick; null stays.</summary>
        internal ClientKey? Then { get; set; }
        /// <summary>How many questions had opened when the laptop was picked.</summary>
        internal int AskedBefore { get; private set; }

        internal static async Task<Rig> Open()
        {
            var (shell, host, dialogs) = await ShellViewModelTests.WithDevices(TestHost.CreateHost(), Desk);
            dialogs.Choice = true;
            return new(shell, host, dialogs);
        }

        /// <summary>Gives the steps these answers in turn, null for the sample host's own; the laptop is picked while the first is on its way.</summary>
        internal void Script(params ApiResult?[] answers) => host.Answer = (method, input) => {
            if (!HostMethods.Changing.Contains(method)) return null;
            var pair = input switch { RemovePair i => i.Id, AcceptRoots i => i.Id, SetPaused i => i.Id, SetExclusion i => i.Id, ItemRename i => i.Pair, ItemList i => i.Pair, _ => null };
            Steps.Add(pair);
            if (Steps.Count == 1 && input is not ItemRename) PickLaptop();
            return answers[Math.Min(Steps.Count, answers.Length) - 1];
        };

        internal void PickLaptop()
        {
            AskedBefore = dialogs.Confirmations.Count;
            shell.Runs.Devices.Selected = (DeviceHost.Account, DeviceHost.LaptopId);
            if (Then is { } page) shell.SelectedNavigation = shell.Navigation.Single(n => n.Title == ClientText.Get(page));
        }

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

    /// <summary>The laptop is picked while the first answer is on its way: a question that would come after it stays closed and ends as Cancel, so nothing more is sent. Only a question that was open before sends its answer.</summary>
    [Theory]
    [InlineData("remove", ClientKey.Pairs), InlineData("remove, not saved", ClientKey.Pairs, true), InlineData("keep", ClientKey.Pairs), InlineData("reset", ClientKey.Pairs), InlineData("pause", ClientKey.Pairs, true), InlineData("pause on Home", ClientKey.HomePage, true)]
    [InlineData("keep on its notice", ClientKey.Notices), InlineData("reset on its notice", ClientKey.Notices), InlineData("reset on Home", ClientKey.HomePage), InlineData("exclude one", ClientKey.Notices), InlineData("rename one", ClientKey.Notices), InlineData("exclude a set", ClientKey.Notices)]
    [InlineData("exclude a set, then Accounts", ClientKey.Notices)]
    public async Task Every_step_goes_to_the_device_of_the_first_and_no_late_question_opens(string command, ClientKey where, bool told = false)
    {
        using var rig = await Rig.Open();
        var page = rig.Shell.PairsPage;
        await rig.Show(where);
        PairInfo Here(string id) => rig.Host.Pairs.Single(p => p.Definition.Id == id);
        var changed = Notice(Team, null, nameof(TextKey.FailRootChanged)); // The pair is stopped, which Reset looks up again after its question.
        string[] expected = [command.StartsWith("keep") || command.StartsWith("reset") ? Team : Design];
        var folders = 0;
        rig.Dialogs.EditFolders = _ => { folders++; return true; };
        if (command.EndsWith("then Accounts")) rig.Then = ClientKey.ConnectionsPage;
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
                rig.Dialogs.EditRename = _ => { rig.PickLaptop(); return true; }; // Its box opens at the click.
                expected = [Design, Design];
                await rig.Notices.Rename.ExecuteAsync(Notice(Design, "a:", nameof(TextKey.FailNameForbidden), NoticeOffer.Rename));
                break;
            default:
                rig.Notices.Choices.Reasons[0].Selected = true;
                await rig.Notices.Load;
                ApiResult preview = new(ApiResult.Ok, new Page<FolderStateOutcome>([new("Folder", "synced", "synced", false, "both", "stopSync", null, null, "notKnown", [], [])], null));
                rig.Script(preview, preview, Done);
                await rig.Notices.Exclude.ExecuteAsync(rig.Notices.Choices);
                expected = [Design, Team]; // The previews.
                break;
        }
        Assert.Equal((0, rig.AskedBefore), (folders, rig.Dialogs.Confirmations.Count));
        Assert.Equal(expected, rig.Steps);
        if (rig.Then != null) await rig.Show(where); // Accounts does not follow the laptop.
        await rig.ShowsOnlyTheLaptop();
        await rig.Return();
        Assert.Equal((false, false, null), (rig.Notices.HasError, rig.Home.Notices.HasError, rig.Notices.ActionText));
        Assert.Equal((told && where == ClientKey.Pairs, told && where == ClientKey.HomePage), (page.HasError, rig.Home.Output.Length != 0));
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
            rig.Script(Missing);
            await rig.Shell.PairsPage.Remove.ExecuteAsync(rig.Host.Pairs.Single(p => p.Definition.Id == Design));
            told = () => rig.Shell.PairsPage.ErrorMessage;
        } else if (command == "pause on Home") {
            rig.Script(Missing);
            rig.Home.SelectedPairId = Design;
            await rig.Home.TogglePause.ExecuteAsync(null);
            told = () => rig.Home.Output is { Length: > 0 } text ? text : null;
        } else if (command == "keep on Home") {
            rig.Script(Missing);
            await rig.Home.Notices.KeepRoots.ExecuteAsync(Notice(Team, null, nameof(TextKey.FailRootChanged)));
            told = () => rig.Home.Notices.ErrorMessage;
        } else {
            await rig.Show(ClientKey.Notices);
            rig.Script(Done, Missing);
            await rig.Notices.Ignore.ExecuteAsync(rig.Notices.Choices);
            told = () => rig.Notices.ErrorMessage;
        }
        Assert.Equal(command == "ignore a set" ? 2 : 1, rig.Steps.Count);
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
