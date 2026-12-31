using System.IO;
using System.Reflection.Emit;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.Files;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using Massdex.SyncShark.Desktop.ViewModels.Settings;
using LogLine = SyncShark.Core.Contracts.LogLine;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>Every screen says a failure of .NET or Windows in our words and leaves its text in the log; a sentence of our own stays.</summary>
public sealed class FailureWordingTests
{
    private readonly PairInfo pair = TestHost.Pair("p", "Pair A", @"C:\Pair", "/Pair", "account");

    /// <summary>The preview of a folder change, the Dropbox folder search and Save on the Pairs page.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Pairs_and_folders(bool ours)
    {
        var (shown, logged) = FailureLog.Expected(ours);
        var released = new ReleasedCommandHost([pair]);
        var host = new BrokenHost(released);
        var form = new FolderSave(host, "p", [new("Photos", FolderChangeRow.Both, FolderChangeRow.Synced)]);
        var page = new PairsViewModel(host, new RecordingDialogService(), new RecordingExternalActions(), new ConnectionsViewModel(released, new RecordingExternalActions()));
        page.SelectPair("p");
        host.Fail = _ => FailureLog.Fail(ours);

        async Task Fails(Func<Task> action) => Assert.Contains(logged, Assert.Single(await FailureLog.Of(action)).Text);
        await Fails(form.Preview);
        Assert.Equal(shown, form.ErrorMessage);
        var browser = page.Folders.Browser!;
        browser.Search = "Documents";
        await Fails(() => browser.SubmitSearch.ExecuteAsync());
        Assert.Equal(shown, browser.ErrorMessage);
        page.Draft = IgnoreRule.Parse("FileName:pending.txt");
        await Fails(() => page.Save.ExecuteAsync());
        Assert.Equal(shown, page.ErrorMessage);
    }

    /// <summary>Home, when the list of logs cannot be read.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void Home(bool ours)
    {
        using var log = new FailureLog();
        var (shown, logged) = FailureLog.Expected(ours);
        var rig = new HomeRefreshTests.Rig { ListGate = _ => { FailureLog.Fail(ours); return null!; } };
        rig.Show();
        Assert.Equal(shown, rig.Home.ErrorMessage);
        Assert.Contains(log.Lines(), line => line.Contains(logged));
    }

    /// <summary>A log that Home follows, when the host's answer holds nothing: Home says that its history is partial, and the word of the protocol is in the log.</summary>
    [Fact]
    public void A_followed_log()
    {
        using var log = new FailureLog();
        var rig = new HomeRefreshTests.Rig();
        rig.Show();
        Assert.Null(rig.Home.PartialStatus);
        rig.Tails["cur"].SetResult(new(ApiResult.Ok));
        Assert.Equal(ClientText.Get(ClientKey.HomePartial), rig.Home.PartialStatus);
        rig.Home.StopHistory();
        Assert.Single(log.Lines(), line => line.Contains(ApiResult.Malformed));
    }

    /// <summary>The preserved saves above the notice list.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Notices(bool ours)
    {
        using var log = new FailureLog();
        var (shown, logged) = FailureLog.Expected(ours);
        var host = new BrokenHost(new([pair])) { Fail = method => { if (method == HostMethods.FailedSaves) FailureLog.Fail(ours); } };
        var page = new NoticesViewModel(host, new RecordingDialogService(), new RecordingExternalActions());
        page.Refresh();
        await page.Load;
        Assert.Contains(shown, page.SavesError);
        Assert.Contains(logged, Assert.Single(log.Lines()));
    }

    /// <summary>The list of the Notices page and the short one on Home and in the tray: our words on the screen, the cause once in the log.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Notice_lists(bool preview)
    {
        using var log = new FailureLog();
        var host = new BrokenHost(new([pair])) { Fail = method => { if (method == HostMethods.For<ItemList>()) FailureLog.Fail(); } };
        var page = new NoticesViewModel(host, new RecordingDialogService(), new RecordingExternalActions(), hasPicker: !preview) { PreviewPairs = preview ? () => [pair] : null };
        page.Refresh();
        await page.Load;
        Assert.Contains(ClientText.Get(ClientKey.NoticeUnreadable).TrimEnd('.'), page.ReadError);
        Assert.Contains(FailureLog.Raw, Assert.Single(log.Lines()));
    }

    /// <summary>Delete on Files and Enable on a drive, when the call to the host fails: one failure in the log for each, with its cause.</summary>
    [Fact]
    public async Task A_thrown_action_is_logged_once()
    {
        var host = new BrokenHost(new([pair])) { Fail = _ => FailureLog.Fail() };
        var files = Files(host);
        Assert.Equal((HostMethods.For<ItemDelete>(), nameof(FormatException) + ": " + FailureLog.Raw), Assert.Single(await FailureLog.Of(() => files.DeleteFiles.ExecuteAsync())));
        Assert.Contains(FailureLog.Shown, Assert.Single(files.Actions).Problems);
        var drive = new DriveSettings(host) { Selected = new("account", null, false, null, null) };
        Assert.Equal((nameof(DriveSettings), nameof(FormatException) + ": " + FailureLog.Raw), Assert.Single(await FailureLog.Of(() => drive.Enable.ExecuteAsync())));
        Assert.Equal(FailureLog.Shown, drive.ErrorMessage);
    }

    /// <summary>Delete on Files while no host has answered: the real way to the host refuses and logs it, and the page adds no second refusal.</summary>
    [Fact]
    public async Task A_refused_action_is_logged_once()
    {
        using var live = new LiveHost(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), Guid.NewGuid().ToString("N"));
        var files = Files(live);
        using var log = new FailureLog();
        await files.DeleteFiles.ExecuteAsync();
        // The start and the totals of the action stand around the one refusal.
        Assert.Equal([LogLine.InProgressOutcome, ApiResult.Unavailable, LogLine.EndedOutcome],
            log.Lines().Select(line => line.Split('\t')).Where(fields => fields[2] == HostMethods.For<ItemDelete>()).Select(fields => fields[5]));
        Assert.Single(files.Actions);
    }

    // The Files page of an account with one file selected.
    private static FilesViewModel Files(IStructuredHost host)
    {
        var external = new RecordingExternalActions();
        var files = new FilesViewModel(host, new ConnectionsViewModel(host, external), external, () => { }, () => { }, new RecordingDialogService());
        files.Scope("account");
        files.Selection([new(new("A", false, Id: "id:A", Rev: "1"), "")]);
        return files;
    }

    /// <summary>Activity has its own words for an unreadable list, so either text only goes to the log.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Activity(bool ours)
    {
        using var log = new FailureLog();
        var logged = FailureLog.Expected(ours).Logged;
        var host = TestHost.CreateHost();
        var proxy = new TestHostProxy(host) { ActivityRequestHook = (_, _) => { FailureLog.Fail(ours); return null!; } };
        using var page = new RunsViewModel(new SynchronousDispatcher(), proxy, new RecordingExternalActions());
        await page.ApplyPairsAsync(host.Pairs, true, requestedPair: TestHost.DesignPairId);
        Assert.Equal("Some history could not be read.", page.ReadError); // Retry stands beside it only where there is one.
        Assert.Contains(log.Lines(), line => line.Contains(logged));
    }

    /// <summary>A saved choice that cannot be read, and the recovery bin when emptying fails alone and when measuring it again fails too.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Settings(bool ours)
    {
        var (shown, logged) = FailureLog.Expected(ours);
        var row = new SettingPreference<int>("row", () => { FailureLog.Fail(ours); return 1; }, _ => { });
        Assert.Contains(logged, Assert.Single(FailureLog.Of(() => Assert.Equal(0, row.Value))).Text);
        Assert.Equal(shown, row.ErrorMessage);

        var empty = new EmptyBin(false, Folder: RecoveryBin.Folder, Shown: RecoveryBin.Folder);
        var host = new BrokenHost(new([pair]));
        host.Fail = _ => { if (empty.Equals(host.Sent[^1])) FailureLog.Fail(ours); };
        var bin = new RecoveryBin(host, new RecordingDialogService { ConfirmResult = true });
        Assert.Contains(logged, Assert.Single(await FailureLog.Of(() => bin.Action.ExecuteAsync(true))).Text);
        Assert.Equal(shown, bin.ErrorMessage);
        // The two failures of one click have different causes, so that each is asked for by its own.
        var measured = FailureLog.Expected(!ours);
        host.Sent.Clear();
        host.Fail = _ => { if (host.Sent.Contains(empty)) FailureLog.Fail(empty.Equals(host.Sent[^1]) ? ours : !ours); };
        var both = await FailureLog.Of(() => bin.Action.ExecuteAsync(true));
        Assert.Equal(shown + Environment.NewLine + measured.Shown, bin.ErrorMessage);
        Assert.Equal(2, both.Length);
        Assert.Contains(logged, both[0].Text);
        Assert.Contains(measured.Logged, both[1].Text);
    }

    /// <summary>The connection panel of the window.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Shell(bool ours)
    {
        using var log = new FailureLog();
        var (shown, logged) = FailureLog.Expected(ours);
        var proxy = new TestHostProxy(TestHost.CreateHost()) { StatusHook = _ => { FailureLog.Fail(ours); return null!; } };
        using var shell = new ShellViewModel(proxy, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), ReleasedCommandHost.Sample());
        await shell.LoadAsync();
        Assert.Equal(shown, shell.ConnectionDetail);
        Assert.Contains(log.Lines(), line => line.Contains(logged));
    }

    /// <summary>Repair of a pair, offered by the tray, Activity and Pairs: the failure of the call and one the call did not foresee.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Pair_actions(bool ours)
    {
        var (shown, logged) = FailureLog.Expected(ours);
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        void Read() { if (ours) FailureLog.Fail(true); else File.OpenRead(missing).Dispose(); }
        var host = new BrokenHost(new([pair])) { Fail = _ => Read() };
        var page = new PairsViewModel(host, new RecordingDialogService(), new RecordingExternalActions(), new ConnectionsViewModel(host, new RecordingExternalActions()));
        page.SelectPair("p");
        async Task<string> Repair() => Assert.Single(await FailureLog.Of(() => page.Sync.ExecuteAsync()), line => line.Operation == nameof(PairActions)).Text;
        Assert.Contains(ours ? FailureLog.Own : Path.GetFileName(missing), await Repair());
        Assert.Equal("Pair A: " + shown, page.ErrorMessage);
        host.Fail = _ => { if (ours) throw new ArgumentException(FailureLog.Own); FailureLog.Fail(); };
        Assert.Equal((ours ? nameof(ArgumentException) : nameof(FormatException)) + ": " + logged, await Repair());
        Assert.Equal(shown, page.ErrorMessage);
    }

    /// <summary>A failed sign-in, from Connections or from the pair editor, and a failed disconnect each leave one line that names the action.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Sign_in_and_disconnect(bool ours)
    {
        var (shown, logged) = FailureLog.Expected(ours);
        var host = new BrokenHost(new([pair]));
        var accounts = new ConnectionsViewModel(host, new RecordingExternalActions(), dialogs: new RecordingDialogService());
        await accounts.LoadAccounts();
        var page = new PairsViewModel(host, new RecordingDialogService(), new RecordingExternalActions(), accounts);
        host.Fail = _ => FailureLog.Fail(ours);
        async Task Fails(string method, Func<Task> action)
        {
            var (operation, text) = Assert.Single(await FailureLog.Of(action));
            Assert.Equal(method, operation);
            Assert.Contains(logged, text);
        }
        await Fails(HostMethods.AccountConnect, () => accounts.Connect.ExecuteAsync());
        Assert.Equal(shown, accounts.ErrorMessage);
        await Fails(HostMethods.AccountConnect, () => page.ConnectAccount.ExecuteAsync());
        Assert.Equal(shown, page.ErrorMessage);
        accounts.ErrorMessage = null;
        await Fails(HostMethods.AccountDisconnect, () => accounts.Disconnect.ExecuteAsync(Assert.Single(accounts.Names).Key));
        Assert.Equal(shown, accounts.ErrorMessage);
    }

    /// <summary>What our own code throws with the words of Windows, or with none, is not our sentence.</summary>
    [Fact]
    public void Our_throw_without_our_words()
    {
        var host = new BrokenHost(new([pair]));
        var accounts = new ConnectionsViewModel(host, new RecordingExternalActions());
        string? Say(Exception error)
        {
            host.Fail = _ => throw error;
            Assert.Equal(error.GetType().Name + ": " + error.Message, Assert.Single(FailureLog.Of(() => accounts.RefreshAccount.Execute(null))).Text);
            return accounts.ReadFailure;
        }
        const int sharing = 32; // winerror.h ERROR_SHARING_VIOLATION
        var windows = new System.ComponentModel.Win32Exception(sharing);
        Assert.Equal(FailureLog.Shown, Say(windows));
        Assert.Equal(FailureLog.Shown, Say(new IOException(windows.Message, unchecked((int)0x80070000) | sharing)));
        Assert.Equal(FailureLog.Shown, Say(new InvalidDataException()));
        Assert.Equal(FailureLog.Own, Say(new ArgumentException(FailureLog.Own)));
    }

    /// <summary>No method that opens a message box reads the text of an exception itself, so a box can only show what the report gives back.</summary>
    [Fact]
    public void Message_boxes_never_take_the_text_of_an_exception()
    {
        static bool Raw(System.Reflection.MethodBase method)
        {
            var calls = CompiledMethods.Instructions(method).Where(i => i.Code == OpCodes.Call || i.Code == OpCodes.Callvirt)
                .Select(i => method.Module.ResolveMethod(BitConverter.ToInt32(i.Il, i.Operand), method.DeclaringType?.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null)).ToArray();
            return calls.Any(call => call?.DeclaringType == typeof(System.Windows.MessageBox)) && calls.Any(call => call?.Name == "get_Message" && typeof(Exception).IsAssignableFrom(call.DeclaringType));
        }
        Assert.Empty(typeof(DesktopText).Assembly.GetTypes().SelectMany(CompiledMethods.Of).Where(Raw).Select(method => $"{method.DeclaringType}.{method.Name}"));
        Action<Exception> bad = error => System.Windows.MessageBox.Show(error.Message);
        Assert.True(Raw(bad.Method));
    }

    internal sealed class BrokenHost(ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        internal Action<string> Fail { get; set; } = _ => { };
        internal List<object?> Sent { get; } = [];
        public override Task<ApiResult> StreamAsync<T>(string method, T input, Func<System.Text.Json.JsonElement, Task> output, CancellationToken ct)
        {
            Fail(method);
            return Host.StreamAsync(method, input, output, ct);
        }
        public override Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            Sent.Add(input);
            Fail(method);
            return Host.Call(method, input, ct);
        }
    }
}
