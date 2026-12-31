using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Tests.ViewModels.Settings;
using Massdex.SyncShark.Desktop.ViewModels.Settings;
using Massdex.SyncShark.Desktop.Views.Dialogs;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Settings;
using SyncShark.Core.Contracts;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Data;
using System.Windows.Threading;
using SyncShark.Cli.Shared;
using static Massdex.SyncShark.Desktop.Tests.Services.ReleaseUpdatesTests;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The ignore rules for all pairs on the Settings page: what is shown, one Save, its question, and a draft that is never left without one.</summary>
[Collection(nameof(WpfCollection))]
public sealed class IgnoreSettingsTests(WpfTestApp wpf)
{
    private const string Hint = "Files no longer ignored will sync again in every pair. Edits made meanwhile will sync too, and deletions will remove unchanged copies on the other side.";
    private static readonly IgnoreRule Backups = new(IgnoreRule.KindName.FileExtension, ".bak");
    private static readonly IgnoreRule Cache = new(IgnoreRule.KindName.FolderName, "cache");
    private static readonly IgnoreRule Old = new(IgnoreRule.KindName.FileName, "old.txt");

    // The window on a host that saves the rules as the real one does; a test changes what stands there, or refuses.
    private sealed class Store
    {
        internal readonly DeviceHost Host = new();
        internal readonly RecordingDialogService Dialogs = new();
        internal readonly List<HostSettings> Sent = [];
        internal IReadOnlyList<IgnoreRule> Rules;
        internal ApiResult? Refusal;

        internal Store(params IgnoreRule[] rules)
        {
            Rules = rules;
            Host.Answer = (method, input) => input is HostSettings change && method == HostMethods.HostSetSettings ? Save(change) : null;
        }

        private ApiResult Save(HostSettings change)
        {
            Sent.Add(change);
            if (Refusal is { } refusal) return refusal;
            Assert.Null(IgnoreRule.Edit(Rules, change.OriginalIgnores, change.Ignores!, out var saved));
            Rules = saved;
            return new(ApiResult.Ok, new AppSettings { Ignores = saved });
        }

        internal ShellViewModel Open(ThemeService themes, IStructuredHost? released = null, ReleaseUpdates? updates = null)
        {
            var client = TestHost.CreateHost();
            var proxy = new TestHostProxy(client)
            {
                StatusHook = async ct =>
                {
                    var status = await client.GetStatusAsync(ct);
                    return status with { Host = status.Host! with { Settings = new(Theme: themes.Preference) { Ignores = Rules } } };
                }
            };
            var shell = new ShellViewModel(proxy, new WpfUiDispatcher(), Dialogs, new RecordingExternalActions(), released ?? Host, themes, updates: updates);
            shell.LoadAsync().GetAwaiter().GetResult();
            Go(shell, shell.Settings!);
            return shell;
        }
    }

    // Device host whose settings replies the test holds until it ends them.
    private sealed class SettingsHost(DeviceHost host) : IStructuredHost
    {
        internal TaskCompletionSource<ApiResult> Reply = new();
        internal readonly List<HostSettings> Sent = [];
        public string? UnavailableReason => host.UnavailableReason;
        public event Action? Changed { add => host.Changed += value; remove => host.Changed -= value; }
        public IReadOnlyCollection<PairInfo> Pairs => host.Pairs;
        public Task<ApiResult> StreamAsync<T>(string method, T input, Func<System.Text.Json.JsonElement, Task> output, CancellationToken ct) => host.StreamAsync(method, input, output, ct);
        public async Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            if (input is HostSettings change && method == HostMethods.HostSetSettings)
            {
                Sent.Add(change);
                return await Reply.Task;
            }
            return await host.Call(method, input, ct);
        }
    }

    private static void Invoke(Button button) => ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();

    private static string NextTag()
    {
        var installed = ReleaseMetadata.Stable(ReleaseUpdates.InstalledVersion?.Split('+')[0]);
        return $"v{installed.Major}.{installed.Minor}.{installed.Build + 1}";
    }

    internal static void ShownQuestion(ConfirmWindow window, Action<TextBlock[]> texts)
    {
        window.Show();
        window.UpdateLayout();
        texts(FindVisualChildren<TextBlock>((FrameworkElement)window.Content).Where(text => text.IsVisible).ToArray());
        Assert.True(window.Footer.CancelButton.IsDefault && window.Footer.CancelButton.IsCancel);
        Assert.Equal(ClientText.Get(ClientKey.Cancel), window.Footer.CancelButton.ToolTip);
    }

    private static (Store Store, SettingsHost Host) DraftShell(string outcome)
    {
        var store = new Store(Cache);
        var host = new SettingsHost(store.Host);
        if (outcome == "refused") host.Reply.SetResult(new(ApiResult.Refused, Reason: "Not now"));
        if (outcome == "saved") host.Reply.SetResult(new(ApiResult.Ok, new AppSettings { Ignores = [Backups, Cache] }));
        store.Dialogs.DraftAnswer = outcome switch { "discard" => DraftChoice.Discard, "refused" or "early" or "saved" => DraftChoice.Save, _ => DraftChoice.Cancel };
        return (store, host);
    }

    private static Task BeginSave(SettingsHost host, IgnoreEditor rules)
    {
        host.Reply = new();
        var list = rules.SaveList!;
        var saving = list.ExecuteAsync();
        Assert.True(list.IsExecuting);
        return saving;
    }

    private void WithUpdates(Store store, SettingsHost host, Feed feed, Action<ShellViewModel> check)
    {
        var temp = Directory.CreateTempSubdirectory();
        using var http = new HttpClient(feed);
        try
        {
            wpf.Run(app => XamlSmokeTests.WithThemes(app, ThemeMode.Light, themes =>
            {
                using var shell = store.Open(themes, host, new ReleaseUpdates(http, temp.FullName));
                check(shell);
            }));
        }
        finally { temp.Delete(true); }
    }

    private static void Go(ShellViewModel shell, object page) => shell.SelectedNavigation = shell.Navigation.Single(item => item.ViewModel == page);

    private void WithShell(Store store, Action<ShellViewModel, IgnoreEditor> check, ThemeMode mode = ThemeMode.Light) => wpf.Run(app => XamlSmokeTests.WithThemes(app, mode, themes =>
    {
        using var shell = store.Open(themes);
        check(shell, shell.Settings!.Rules!);
    }));

    private static string[] Rows(IgnoreEditor rules) => rules.IgnoreRows.Select(row => row.Subtitle + ": " + row.Title).ToArray();

    /// <summary>One Save sends the staged and the opened list once and shows the list of the reply; the pair then inherits it.</summary>
    [Fact]
    public void One_save_sends_both_lists_and_the_pair_inherits_the_saved_one()
    {
        var store = new Store(Cache);
        WithShell(store, (shell, rules) =>
        {
            Assert.Equal(["Folder name: cache"], Rows(rules));
            Assert.False(rules.SaveList!.CanExecute(null));
            Assert.False(rules.DiscardList!.CanExecute(null));
            store.Rules = [Cache, Old];
            IgnoreEditorTests.Type(rules, new(IgnoreRule.KindName.FileExtension, "*.BAK"));
            Assert.True(rules.SaveList.CanExecute(null));
            rules.SaveList.Execute(null);
            var sent = Assert.Single(store.Sent);
            Assert.Equal([Cache], sent.OriginalIgnores!);
            Assert.Equal([new(IgnoreRule.KindName.FileExtension, "*.BAK"), Cache], sent.Ignores!);
            Assert.Equal(["File extension: .bak", "File name: old.txt", "Folder name: cache"], Rows(rules));
            Assert.Equal(("", null), (rules.RuleInput, rules.ErrorMessage));
            Assert.False(rules.SaveList.CanExecute(null));
            Assert.False(rules.DiscardList.CanExecute(null));
            Assert.Empty(store.Dialogs.Confirmations);
            shell.RefreshAsync().GetAwaiter().GetResult();
            Assert.Equal(store.Rules, shell.PairsPage.Inherited);
        });
    }

    /// <summary>A list the user emptied stays empty when the window starts again.</summary>
    [Fact]
    public void An_empty_list_stays_empty_after_a_restart()
    {
        var store = new Store(Cache);
        WithShell(store, (_, rules) =>
        {
            Assert.Single(rules.IgnoreRows).PrimaryCommand.Execute(null);
            rules.SaveList!.Execute(null);
            Assert.Empty(Assert.Single(store.Sent).Ignores!);
        });
        WithShell(store, (_, rules) =>
        {
            Assert.Empty(rules.IgnoreRows);
            IgnoreEditorTests.Type(rules, new(IgnoreRule.KindName.FolderName, "cache"));
            rules.SaveList!.Execute(null);
            Assert.Empty(store.Sent[^1].OriginalIgnores!);
            Assert.Equal([Cache], store.Rules);
        });
    }

    /// <summary>A name with a semicolon is one rule for all pairs too, from the box through Save to the next start.</summary>
    [Fact]
    public void A_name_with_a_semicolon_is_one_rule_for_all_pairs()
    {
        var store = new Store(Cache);
        WithShell(store, (_, rules) =>
        {
            rules.RuleInput = "a;b";
            rules.SaveList!.Execute(null);
            Assert.Equal(["Folder name: a;b", "Folder name: cache"], Rows(rules));
        });
        WithShell(store, (_, rules) => Assert.Equal(["Folder name: a;b", "Folder name: cache"], Rows(rules)));
    }

    /// <summary>The line offers the four kinds, Folder name first. The grey example follows the picked kind, goes while a name is typed and cannot be hit; the box is named by the kind. A picked kind alone is no edit.</summary>
    [Theory, InlineData(ThemeMode.Light), InlineData(ThemeMode.Dark)]
    public void The_kind_is_picked_and_the_example_follows(ThemeMode mode)
    {
        var store = new Store([.. IgnoreRule.Defaults]);
        WithShell(store, (shell, rules) => Shown(new SettingsView { DataContext = shell.Settings }, view =>
        {
            PickTab(Tabs(view), ClientKey.RulesLabel);
            var box = RuleBox(view);
            var kinds = FindVisualChildren<ComboBox>(view).Single(picker => BindingOperations.GetBinding(picker, ComboBox.SelectedValueProperty)?.Path.Path == nameof(IgnoreEditor.RuleKind));
            var example = FindVisualChildren<TextBlock>(view).Single(text => BindingOperations.GetBinding(text, TextBlock.TextProperty)?.Path.Path == nameof(IgnoreEditor.RuleExample));
            Assert.Equal(["Folder name", "File name", "File extension", "File name prefix"], kinds.Items.Cast<KeyValuePair<IgnoreRule.KindName, string>>().Select(kind => kind.Value));
            Assert.False(example.IsHitTestVisible);
            string[] examples = ["node_modules", "thumbs.db", ".tmp", "~$"];
            for (var index = 0; index < examples.Length; index++)
            {
                kinds.SelectedIndex = index;
                view.UpdateLayout();
                var peer = new TextBoxAutomationPeer(box);
                Assert.Equal((examples[index], true), (example.Text, example.IsVisible));
                Assert.Equal((kinds.Text, ""), (peer.GetName(), peer.GetHelpText()));
                Assert.False(rules.SaveList!.CanExecute(null));
            }
            kinds.IsDropDownOpen = true;
            XamlSmokeTests.Settle(Window.GetWindow(view));
            FolderChangesRenderTests.PictureFile(view, "Settings-ignorerules-kind", mode.ToString());
            FolderChangesRenderTests.PictureFile((FrameworkElement)((System.Windows.Controls.Primitives.Popup)kinds.Template.FindName("PART_Popup", kinds)).Child, "Settings-ignorerules-kind-open", mode.ToString());
            kinds.IsDropDownOpen = false;
            box.Text = "a";
            view.UpdateLayout();
            Assert.False(example.IsVisible);
            Assert.Equal((IgnoreRule.KindName.FileNamePrefix, "a", true), (rules.RuleKind, rules.RuleInput, rules.SaveList!.CanExecute(null)));
        }), mode);
    }

    /// <summary>A change from elsewhere shows while nothing is edited, and leaves a draft alone.</summary>
    [Fact]
    public void A_change_from_elsewhere_does_not_touch_a_draft()
    {
        var store = new Store(Cache);
        WithShell(store, (shell, rules) =>
        {
            store.Rules = [Old];
            shell.RefreshAsync().GetAwaiter().GetResult();
            Assert.Equal(["File name: old.txt"], Rows(rules));
            IgnoreEditorTests.Type(rules, new(IgnoreRule.KindName.FileExtension, ".bak"));
            store.Rules = [Cache];
            shell.RefreshAsync().GetAwaiter().GetResult();
            Assert.Equal(["File name: old.txt"], Rows(rules));
            Assert.Equal(".bak", rules.RuleInput);
            rules.DiscardList!.Execute(null);
            Assert.Empty(rules.RuleInput);
            shell.RefreshAsync().GetAwaiter().GetResult();
            Assert.Equal(["Folder name: cache"], Rows(rules));
            Assert.Empty(store.Sent);
        });
    }

    /// <summary>A refused Save and a refused name keep the draft and say why; Discard drops both.</summary>
    [Fact]
    public void A_refused_save_keeps_the_draft()
    {
        var store = new Store(Cache) { Refusal = new(ApiResult.Refused, Reason: "Not now") };
        WithShell(store, (_, rules) =>
        {
            rules.Draft = IgnoreRule.Parse("FolderName:cache;FileName:old.txt");
            IgnoreEditorTests.Type(rules, new(IgnoreRule.KindName.FileExtension, ".bak"));
            rules.SaveList!.Execute(null);
            Assert.Single(store.Sent);
            Assert.Equal([Cache, Old], rules.Draft);
            Assert.Equal((".bak", "Not now"), (rules.RuleInput, rules.ErrorMessage));
            rules.RuleInput = "no:name";
            rules.SaveList.Execute(null);
            Assert.Single(store.Sent);
            Assert.Equal(global::SyncShark.Core.Contracts.Text.Get(TextKey.InvalidIgnoreValue), rules.ErrorMessage);
            rules.DiscardList!.Execute(null);
            Assert.Equal([Cache], rules.Draft);
            Assert.Equal(("", null), (rules.RuleInput, rules.ErrorMessage));
        });
    }

    /// <summary>A Save for all pairs refused because of the typed name leaves one line in the log and keeps its sentence; the plus leaves none.</summary>
    [Fact]
    public void A_refused_save_is_logged_once()
    {
        var store = new Store(Backups, Cache);
        WithShell(store, (_, rules) =>
        {
            rules.Draft = IgnoreRule.Parse("FolderName:cache");
            rules.RuleInput = "a/b";
            using (var plus = new FailureLog())
            {
                rules.AddRule!.Execute(null);
                Assert.Equal(("a/b", global::SyncShark.Core.Contracts.Text.Get(TextKey.InvalidIgnoreValue)), (rules.RuleInput, rules.ErrorMessage));
                Assert.Empty(plus.Lines());
            }
            var sentence = global::SyncShark.Core.Contracts.Text.Get(TextKey.InvalidIgnoreValue);
            using var log = new FailureLog();
            rules.SaveList!.Execute(null);
            Assert.Equal((sentence, true), (rules.ErrorMessage, rules.HasError));
            Assert.Empty(store.Sent);
            Assert.Empty(store.Dialogs.Confirmations);
            Assert.Contains(sentence, Assert.Single(log.Lines()));
        });
    }

    /// <summary>A rule taken out for all pairs is asked about once; Cancel sends nothing and keeps the draft.</summary>
    [Fact]
    public void Cancel_at_the_question_sends_nothing()
    {
        var store = new Store(Backups, Cache);
        WithShell(store, (_, rules) =>
        {
            store.Dialogs.ConfirmResult = false;
            rules.Draft = IgnoreRule.Parse("FolderName:cache");
            rules.SaveList!.Execute(null);
            Assert.Empty(store.Sent);
            Assert.Equal(IgnoreRule.Parse("FolderName:cache"), rules.Draft);
            var asked = Assert.Single(store.Dialogs.Confirmations);
            Assert.Equal(("Remove This Ignore Rule?", "Save Changes", "Cancel", true), (asked.Title, asked.ConfirmText, asked.CancelText, asked.IsDestructive));
            Assert.Equal(string.Join(Environment.NewLine, "File extension: .bak", "", Hint), asked.Message);
            store.Dialogs.ConfirmResult = true;
            rules.Draft = [];
            rules.SaveList.Execute(null);
            Assert.Equal("Remove These Ignore Rules?", store.Dialogs.Confirmations[1].Title);
            Assert.Equal(string.Join(Environment.NewLine, "File extension: .bak", "Folder name: cache", "", Hint), store.Dialogs.Confirmations[1].Message);
            Assert.Empty(store.Rules);
        });
    }

    /// <summary>Every way out of Settings asks once about a draft, Cancel stays there with it, and without a draft none asks.</summary>
    [Theory]
    [InlineData("page")]
    [InlineData("home")]
    [InlineData("pair")]
    [InlineData("explorer")]
    [InlineData("connections")]
    [InlineData("tray")]
    [InlineData("quit")]
    [InlineData("close")]
    [InlineData("account")]
    [InlineData("device")]
    public void Every_way_out_asks_once_about_a_draft(string way)
    {
        var store = new Store(Cache);
        WithShell(store, (shell, rules) =>
        {
            var left = 0;
            shell.QuitRequested += () => left++;
            var pair = shell.PairsPage.Pairs.First().Facts.Definition.Id;
            Action leave = way switch
            {
                "page" => () => Go(shell, shell.PairsPage),
                "home" => () => Go(shell, shell.Navigation[0].ViewModel),
                "pair" => () => shell.Runs.OpenPair!(pair).GetAwaiter().GetResult(),
                "explorer" => () => shell.ShowItemHistory(pair, "Folder", true).GetAwaiter().GetResult(),
                "connections" => () => shell.Accounts.EnterConnections!().GetAwaiter().GetResult(),
                "tray" => () => shell.Tray.SyncAllCommand.Execute(null),
                "quit" => () => shell.Tray.QuitCommand.Execute(null),
                "close" => () => shell.HideWindow.Execute((Action)(() => left++)),
                "account" => () => shell.SelectedAccountId = shell.SelectedAccountId.Length == 0 ? DeviceHost.Account : "",
                _ => () => shell.Runs.Devices.Selected = shell.Runs.Devices.Away ? default : (DeviceHost.Account, DeviceHost.LaptopId),
            };
            shell.Runs.Devices.IsOpen = true;
            string State() => $"{shell.CurrentViewModel!.GetType().Name} {left} {shell.Tray.LastOutcome} {shell.SelectedAccountId} {shell.Runs.Devices.Away}";
            var before = State();
            IgnoreEditorTests.Type(rules, new(IgnoreRule.KindName.FileExtension, ".bak"));
            leave();
            Assert.Equal((1, before, ".bak"), (store.Dialogs.DraftQuestions, State(), rules.RuleInput));
            store.Dialogs.DraftAnswer = DraftChoice.Discard;
            leave();
            Assert.Equal((2, ""), (store.Dialogs.DraftQuestions, rules.RuleInput));
            Assert.NotEqual(before, State());
            Go(shell, shell.Settings!);
            leave();
            Assert.Equal(2, store.Dialogs.DraftQuestions);
            Assert.Empty(store.Sent);
        });
    }

    /// <summary>Save in the question saves the list and leaves; a refused one stays.</summary>
    [Fact]
    public void Save_in_the_question_leaves_only_when_it_is_saved()
    {
        var store = new Store(Cache) { Refusal = new(ApiResult.Refused, Reason: "Not now") };
        store.Dialogs.DraftAnswer = DraftChoice.Save;
        WithShell(store, (shell, rules) =>
        {
            IgnoreEditorTests.Type(rules, new(IgnoreRule.KindName.FileExtension, ".bak"));
            Go(shell, shell.PairsPage);
            Assert.Same(shell.Settings, shell.CurrentViewModel);
            Assert.Equal(("Not now", ".bak"), (rules.ErrorMessage, rules.RuleInput));
            store.Refusal = null;
            Go(shell, shell.PairsPage);
            Assert.Same(shell.PairsPage, shell.CurrentViewModel);
            Assert.Equal([Backups, Cache], store.Rules);
        });
    }

    /// <summary>A Save on its way is not sent twice and makes the list read-only: Discard and a new rule do nothing, and the reply then shows the saved list.</summary>
    [Fact]
    public void A_save_on_its_way_is_not_left() => wpf.Run(app => XamlSmokeTests.WithThemes(app, ThemeMode.Light, themes =>
    {
        var host = new DriveSettingsTests.Source();
        var dialogs = new RecordingDialogService();
        var settings = new SettingsViewModel(themes, new RecordingExternalActions(), host, dialogs: dialogs);
        Assert.Null(settings.Rules);
        var status = TestHost.CreateHost().GetStatusAsync(CancellationToken.None).GetAwaiter().GetResult();
        settings.ApplyStatus(status with { Host = status.Host! with { Settings = new() { Ignores = [Cache] } } });
        var rules = settings.Rules!;
        Shown(new SettingsView { DataContext = settings }, view =>
        {
            PickTab(Tabs(view), ClientKey.RulesLabel);
            var buttons = FindVisualChildren<Button>(view).ToArray();
            var save = buttons.Single(button => ReferenceEquals(button.Command, rules.SaveList));
            var discard = buttons.Single(button => ReferenceEquals(button.Command, rules.DiscardList));
            var add = buttons.Single(button => ReferenceEquals(button.Command, rules.AddRule));
            var box = RuleBox(view);
            rules.RuleKind = Old.Kind;
            box.Text = Old.Value;
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("old.txt", rules.RuleInput);
            var draft = (rules.Draft, rules.RuleInput);
            save.Command!.Execute(save.CommandParameter);
            save.Command.Execute(save.CommandParameter);
            Assert.True(rules.SaveList!.IsExecuting);
            Assert.Single(host.SettingsChanges);
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            view.UpdateLayout();
            Assert.False(box.IsEnabled);
            Assert.False(add.IsEnabled);
            Assert.False(discard.IsEnabled);
            Assert.False(save.IsEnabled);
            Assert.Throws<ElementNotEnabledException>(() => Invoke(discard));
            Assert.Throws<ElementNotEnabledException>(() => Invoke(add));
            Assert.Equal(draft, (rules.Draft, rules.RuleInput));
            Assert.False(rules.ResolveList().GetAwaiter().GetResult());
            Assert.Equal(0, dialogs.DraftQuestions);
            host.SetReply.SetResult(new(ApiResult.Ok, new AppSettings { Ignores = [Old, Cache] }));
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            view.UpdateLayout();
            Assert.False(rules.SaveList.IsExecuting);
            Assert.Equal(("", null), (rules.RuleInput, rules.ErrorMessage));
            Assert.Equal(["File name: old.txt", "Folder name: cache"], Rows(rules));
            Assert.True(box.IsEnabled);
            Assert.True(add.IsEnabled);
        });
    }));

    // Runs the window's queue until the work has ended; its answers come back on this thread.
    private static void Ended(Task work)
    {
        Assert.True(SpinWait.SpinUntil(() =>
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return work.IsCompleted;
        }, TimeSpan.FromSeconds(5)));
        work.GetAwaiter().GetResult();
    }

    /// <summary>From the press on Update Now is busy: no check starts and the pressed offer is downloaded. Nothing is asked before or during the download, nor about a setup that is refused.</summary>
    [Fact]
    public void Update_now_asks_nothing_before_setup_is_verified()
    {
        var (store, host) = DraftShell("cancel");
        var pressed = NextTag();
        var feed = new Feed { Tag = pressed };
        feed.PrepareManifest();
        WithUpdates(store, host, feed, shell =>
        {
            var rules = shell.Settings!.Rules!;
            var updates = shell.Settings.Updates;
            Ended(updates.Check.ExecuteAsync());
            IgnoreEditorTests.Type(rules, new(IgnoreRule.KindName.FileExtension, ".bak"));
            var seen = new List<(bool Busy, int Calls, int Questions)>();
            void TryChecks()
            {
                updates.Check.Execute(null);
                updates.Check.Execute(EventArgs.Empty);
                seen.Add((updates.Busy, feed.Calls, store.Dialogs.DraftQuestions));
            }
            feed.SetupResponse = () =>
            {
                feed.Tag = "v999.0.0";
                TryChecks();
                IgnoreEditorTests.Type(rules, new(IgnoreRule.KindName.FileName, "old.txt"));
                return new HttpResponseMessage { Content = new ByteArrayContent(feed.Image) };
            };
            void Pressed(object? sender, System.ComponentModel.PropertyChangedEventArgs change)
            {
                updates.PropertyChanged -= Pressed;
                TryChecks();
            }
            updates.PropertyChanged += Pressed;
            Ended(updates.Install.ExecuteAsync());
            Assert.Equal([(true, 1, 0), (true, 3, 0)], seen);
            Assert.Equal((3, 0), (feed.Calls, store.Dialogs.DraftQuestions));
            Assert.Contains($"/{pressed}/SyncShark-Setup-{pressed}-", feed.LastRequest!.AbsoluteUri);
            Assert.Equal("old.txt", rules.RuleInput);
            Assert.StartsWith(ClientText.Get(ClientKey.UpdateFailed), updates.Text);
            Assert.True(updates.HasOffer);
            Assert.Empty(host.Sent);
        });
    }

    /// <summary>A rule typed after the press is asked about on the window's thread when setup is ready. Saved or discarded, setup may start; Cancel, a refused Save or a Save on its way keeps the draft and puts the offer back.</summary>
    [Theory]
    [InlineData("cancel", false)]
    [InlineData("refused", false)]
    [InlineData("early", false)]
    [InlineData("saved", true)]
    [InlineData("discard", true)]
    [InlineData("none", true)]
    public void A_rule_typed_during_the_download_is_asked_about(string outcome, bool starts)
    {
        var (store, host) = DraftShell(outcome);
        WithUpdates(store, host, new Feed { Tag = NextTag() }, shell =>
        {
            var rules = shell.Settings!.Rules!;
            var updates = shell.Settings.Updates;
            Ended(updates.Check.ExecuteAsync());
            var offered = updates.Text;
            var ready = new TaskCompletionSource();
            var installing = updates.InstallAsync(() => Task.Run(async () =>
            {
                await ready.Task;
                return await updates.ResolveDrafts!();
            }));
            Assert.True(updates.Busy);
            if (outcome != "none") IgnoreEditorTests.Type(rules, new(IgnoreRule.KindName.FileExtension, ".bak"));
            var saving = outcome == "early" ? BeginSave(host, rules) : Task.CompletedTask;
            var window = Dispatcher.CurrentDispatcher;
            var elsewhere = 0;
            rules.PropertyChanged += (_, _) => elsewhere += window.CheckAccess() ? 0 : 1;
            Assert.Equal(0, store.Dialogs.DraftQuestions);
            ready.SetResult();
            Ended(installing);
            Assert.Equal((outcome is "early" or "none" ? 0 : 1, 0), (store.Dialogs.DraftQuestions, elsewhere));
            Assert.Equal(outcome is "refused" or "early" or "saved" ? 1 : 0, host.Sent.Count);
            Assert.Equal(starts ? "" : ".bak", rules.RuleInput);
            Assert.Equal(outcome == "saved" ? ["File extension: .bak", "Folder name: cache"] : ["Folder name: cache"], Rows(rules));
            Assert.Equal(starts, updates.Text != offered);
            Assert.Equal((false, true, null), (updates.Busy, updates.HasOffer, updates.ErrorMessage));
            Assert.True(updates.Install.CanExecute(null));
            if (outcome != "early") return;
            host.Reply.SetResult(new(ApiResult.Ok, new AppSettings { Ignores = [Backups, Cache] }));
            Ended(saving);
        });
    }

    /// <summary>Without a draft Update Now keeps its one step: it downloads the offered release.</summary>
    [Fact]
    public void Update_now_without_a_draft_downloads_as_today()
    {
        var (store, host) = DraftShell("cancel");
        var feed = new Feed { Tag = NextTag(), SetupResponse = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) };
        feed.PrepareManifest();
        WithUpdates(store, host, feed, shell =>
        {
            shell.Settings!.Updates.Check.ExecuteAsync().GetAwaiter().GetResult();
            Assert.True(shell.Settings.Updates.HasOffer);
            shell.Settings.Updates.Install.ExecuteAsync().GetAwaiter().GetResult();
            Assert.Equal(0, store.Dialogs.DraftQuestions);
            Assert.Equal(3, feed.Calls);
            Assert.StartsWith(ClientText.Get(ClientKey.UpdateFailed), shell.Settings.Updates.Text);
            Assert.Empty(host.Sent);
        });
    }

    /// <summary>Tray Open Pair and Explorer history show the window, ask about the draft, and only then return to this device; Cancel, a refused Save or a Save on its way leaves the other device chosen.</summary>
    [Theory]
    [InlineData("tray", "cancel")]
    [InlineData("tray", "discard")]
    [InlineData("tray", "refused")]
    [InlineData("tray", "early")]
    [InlineData("explorer", "cancel")]
    [InlineData("explorer", "discard")]
    [InlineData("explorer", "refused")]
    [InlineData("explorer", "early")]
    public void Tray_and_explorer_ask_before_returning_to_this_device(string way, string outcome)
    {
        var feed = new Feed { Tag = NextTag() };
        var (store, host) = DraftShell(outcome);
        WithUpdates(store, host, feed, shell =>
        {
            var rules = shell.Settings!.Rules!;
            var pair = shell.PairsPage.Pairs.First().Facts.Definition.Id;
            shell.Runs.Devices.IsOpen = true;
            shell.Runs.Devices.Selected = (DeviceHost.Account, DeviceHost.LaptopId);
            Assert.True(shell.Runs.Devices.Away);
            var shown = 0;
            shell.ShowWindowRequested += () => shown++;
            IgnoreEditorTests.Type(rules, new(IgnoreRule.KindName.FileExtension, ".bak"));
            Task Go() => way == "tray" ? shell.Tray.Notices!.OpenPair!(pair) : shell.ShowItemHistory(pair, "Folder", true);
            if (outcome == "early")
            {
                var saving = BeginSave(host, rules);
                Go().GetAwaiter().GetResult();
                Assert.Equal((1, 0, true, ".bak"), (shown, store.Dialogs.DraftQuestions, shell.Runs.Devices.Away, rules.RuleInput));
                host.Reply.SetResult(new(ApiResult.Ok, new AppSettings { Ignores = [Cache] }));
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                saving.GetAwaiter().GetResult();
                return;
            }
            Go().GetAwaiter().GetResult();
            if (outcome == "discard")
            {
                Assert.Equal((1, 1, false, ""), (shown, store.Dialogs.DraftQuestions, shell.Runs.Devices.Away, rules.RuleInput));
                Assert.Same(way == "tray" ? shell.PairsPage : shell.Runs, shell.CurrentViewModel);
                return;
            }
            Assert.Equal((1, 1, true, ".bak"), (shown, store.Dialogs.DraftQuestions, shell.Runs.Devices.Away, rules.RuleInput));
            if (outcome == "refused") Assert.Equal("Not now", rules.ErrorMessage);
        });
    }

    /// <summary>General no longer holds the list; the Ignore Rules tab right after General does, with its heading and its signs on the heading's line; the pair's list has none of them.</summary>
    [Theory]
    [InlineData(ThemeMode.Light, "saved")]
    [InlineData(ThemeMode.Dark, "saved")]
    [InlineData(ThemeMode.Light, "edited")]
    [InlineData(ThemeMode.Dark, "edited")]
    [InlineData(ThemeMode.Light, "empty")]
    [InlineData(ThemeMode.Dark, "empty")]
    [InlineData(ThemeMode.Light, "refused")]
    [InlineData(ThemeMode.Dark, "refused")]
    public void The_section_shows_the_list_and_its_state(ThemeMode mode, string state)
    {
        var store = new Store(state == "empty" ? [] : [.. IgnoreRule.Defaults]) { Refusal = new(ApiResult.Refused, Refusal: TextKey.InvalidIgnoreValue) };
        WithShell(store, (shell, rules) =>
        {
            var edited = state is "edited" or "refused";
            if (edited) IgnoreEditorTests.Type(rules, new(IgnoreRule.KindName.FileName, "a/b"));
            if (state == "refused") rules.SaveList!.Execute(null);
            Shown(new SettingsView { DataContext = shell.Settings }, view =>
            {
                var tabs = Tabs(view);
                var headers = tabs.Items.Cast<TabItem>().Select(tab => tab.Header?.ToString() ?? string.Empty).ToArray();
                Assert.Equal([ClientText.Get(ClientKey.GeneralTab), ClientText.Get(ClientKey.RulesLabel), ClientText.Get(ClientKey.AccountDrives), ClientText.Get(ClientKey.AboutTab)], headers);
                Assert.Equal(ClientText.Get(ClientKey.GeneralTab), ((TabItem)tabs.SelectedItem).Header);
                Assert.DoesNotContain(XamlSmokeTests.FindVisualChildren<TextBlock>(view), block => block.IsVisible && block.Text == ClientText.Get(ClientKey.GlobalRulesLabel));
                FolderChangesRenderTests.PictureFile(view, "Settings-general-" + state, mode.ToString());
                PickTab(tabs, ClientKey.RulesLabel);
                FolderChangesRenderTests.PictureFile(view, "Settings-ignorerules-" + state, mode.ToString());
                double Top(string text) => XamlSmokeTests.FindVisualChildren<TextBlock>(view).First(block => block.IsVisible && block.Text == text).TranslatePoint(new(), view).Y;
                List<double> order = [Top(ClientText.Get(ClientKey.GlobalRulesLabel))];
                if (state == "refused") order.Add(Top(rules.ErrorMessage!));
                order.Add(Top(state == "empty" ? "No ignore rules" : "thumbs.db"));
                Assert.Equal(order.Order(), order);
                Assert.DoesNotContain(XamlSmokeTests.FindVisualChildren<TextBlock>(view), block => block.Text == IgnoreRule.Reserved.Value);
                Assert.Equal([edited, edited], Signs(view).Select(button => button.IsEnabled));
                Assert.All(Signs(view), button => Assert.True(Math.Abs(button.TranslatePoint(new(0, button.ActualHeight / 2), view).Y - order[0]) < button.ActualHeight));
            });
            var tab = new PairEditor { DataContext = shell.PairsPage };
            Shown(tab, view =>
            {
                XamlSmokeTests.FindVisualChildren<TabControl>(view).First().SelectedIndex = 2;
                view.UpdateLayout();
                Assert.Equal([shell.PairsPage.Save, shell.PairsPage.Discard], Signs(view).Select(button => button.Command));
            });
        }, mode);
    }

    /// <summary>The rules tab is not there until the host has sent its list, then stands right after General.</summary>
    [Fact]
    public void The_rules_tab_is_not_there_until_the_host_sends_the_list() => wpf.Run(app => XamlSmokeTests.WithThemes(app, ThemeMode.Light, themes =>
    {
        var host = new DriveSettingsTests.Source();
        var settings = new SettingsViewModel(themes, new RecordingExternalActions(), host, dialogs: new RecordingDialogService());
        Assert.Null(settings.Rules);
        Shown(new SettingsView { DataContext = settings }, view =>
        {
            var tabs = Tabs(view);
            Assert.DoesNotContain(tabs.Items.Cast<TabItem>(), tab => tab.IsVisible && Equals(tab.Header, ClientText.Get(ClientKey.RulesLabel)));
            var status = TestHost.CreateHost().GetStatusAsync(CancellationToken.None).GetAwaiter().GetResult();
            settings.ApplyStatus(status with { Host = status.Host! with { Settings = new() { Ignores = [Cache] } } });
            view.UpdateLayout();
            var visible = tabs.Items.Cast<TabItem>().Where(tab => tab.IsVisible).Select(tab => tab.Header?.ToString() ?? string.Empty).ToArray();
            Assert.Equal([ClientText.Get(ClientKey.GeneralTab), ClientText.Get(ClientKey.RulesLabel), ClientText.Get(ClientKey.AccountDrives), ClientText.Get(ClientKey.AboutTab)], visible);
        });
    }));

    /// <summary>A change of tab inside Settings asks nothing and leaves the draft and typed rule as they are.</summary>
    [Fact]
    public void A_tab_change_keeps_the_draft_and_asks_nothing()
    {
        var store = new Store(Cache);
        WithShell(store, (shell, rules) =>
        {
            Shown(new SettingsView { DataContext = shell.Settings }, view =>
            {
                var tabs = Tabs(view);
                PickTab(tabs, ClientKey.RulesLabel);
                rules.Draft = IgnoreRule.Parse("FolderName:cache;FileName:old.txt");
                IgnoreEditorTests.Type(rules, new(IgnoreRule.KindName.FileExtension, ".bak"));
                PickTab(tabs, ClientKey.GeneralTab);
                Assert.Equal([Cache, Old], rules.Draft);
                Assert.Equal((IgnoreRule.KindName.FileExtension, ".bak"), (rules.RuleKind, rules.RuleInput));
                PickTab(tabs, ClientKey.RulesLabel);
                Assert.Equal(["Folder name: cache", "File name: old.txt"], Rows(rules));
                Assert.Equal((IgnoreRule.KindName.FileExtension, ".bak"), (rules.RuleKind, rules.RuleInput));
                Assert.Equal(0, store.Dialogs.DraftQuestions);
                Assert.Empty(store.Sent);
            });
        });
    }

    /// <summary>The cog opens Settings on the Ignore Rules tab from another tab and from Pairs; another opening shows the tab chosen last, General at first.</summary>
    [Fact]
    public void The_cog_opens_the_rules_tab_from_settings_and_from_pairs()
    {
        var store = new Store(Cache);
        WithShell(store, (shell, _) =>
        {
            ShowSettings(shell, tabs =>
            {
                Assert.Equal(ClientText.Get(ClientKey.GeneralTab), ((TabItem)tabs.SelectedItem).Header);
                PickTab(tabs, ClientKey.AccountDrives);
                Assert.Equal(ClientText.Get(ClientKey.AccountDrives), ((TabItem)tabs.SelectedItem).Header);
            });
            Go(shell, shell.Navigation[0].ViewModel);
            Go(shell, shell.Settings!);
            ShowSettings(shell, tabs => Assert.Equal(ClientText.Get(ClientKey.AccountDrives), ((TabItem)tabs.SelectedItem).Header));
            Go(shell, shell.PairsPage);
            shell.PairsPage.EditInSettings!.Execute(null);
            Assert.Same(shell.Settings, shell.CurrentViewModel);
            ShowSettings(shell, tabs => Assert.Equal(ClientText.Get(ClientKey.RulesLabel), ((TabItem)tabs.SelectedItem).Header));
            Go(shell, shell.Navigation[0].ViewModel);
            Go(shell, shell.Settings!);
            ShowSettings(shell, tabs => Assert.Equal(ClientText.Get(ClientKey.RulesLabel), ((TabItem)tabs.SelectedItem).Header));
        });
    }

    /// <summary>The rules tab is reached and named like the other tabs.</summary>
    [Fact]
    public void The_rules_tab_is_focusable_and_named() => WithSettingsView(ThemeMode.Light, (_, tabs) =>
    {
        var tab = Tab(tabs, ClientKey.RulesLabel);
        var general = Tab(tabs, ClientKey.GeneralTab);
        var peer = new System.Windows.Automation.Peers.TabItemAutomationPeer(tab, new System.Windows.Automation.Peers.TabControlAutomationPeer(tabs));
        Assert.Equal(ClientText.Get(ClientKey.RulesLabel), peer.GetName());
        Assert.Equal(general.IsTabStop, tab.IsTabStop);
        Assert.Equal(general.IsEnabled, tab.IsEnabled);
        Assert.Equal(general.Visibility, tab.Visibility);
    });

    private void WithSettingsView(ThemeMode mode, Action<ShellViewModel, TabControl> check)
    {
        var store = new Store(Cache);
        WithShell(store, (shell, _) => ShowSettings(shell, tabs => check(shell, tabs)), mode);
    }

    private static void ShowSettings(ShellViewModel shell, Action<TabControl> check)
    {
        Shown(new SettingsView { DataContext = shell.Settings }, view => check(Tabs(view)));
    }

    internal static TextBox RuleBox(FrameworkElement view) => FindVisualChildren<TextBox>(view).Single(text => BindingOperations.GetBinding(text, TextBox.TextProperty)?.Path.Path == nameof(IgnoreEditor.RuleInput));

    private static Button[] Signs(FrameworkElement view) => XamlSmokeTests.FindVisualChildren<Button>(view).Where(button => button.IsVisible && button.ToolTip is "Save Changes" or "Discard Changes").ToArray();

    private static TabControl Tabs(FrameworkElement view) => XamlSmokeTests.FindVisualChildren<TabControl>(view).Single();

    private static TabItem Tab(TabControl tabs, ClientKey key) => tabs.Items.Cast<TabItem>().Single(tab => Equals(tab.Header, ClientText.Get(key)));

    private static void PickTab(TabControl tabs, ClientKey key)
    {
        Tab(tabs, key).IsSelected = true;
        tabs.UpdateLayout();
    }

    private static void Shown(FrameworkElement view, Action<FrameworkElement> check)
    {
        var window = new Window { Content = view, Width = 900, Height = 1800, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.UpdateLayout();
            check(view);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The question names each rule that goes, one or several.</summary>
    [Theory]
    [InlineData(ThemeMode.Light, "FolderName:cache", "one")]
    [InlineData(ThemeMode.Dark, "FolderName:cache", "one")]
    [InlineData(ThemeMode.Light, "", "several")]
    [InlineData(ThemeMode.Dark, "", "several")]
    public void The_question_names_the_rules(ThemeMode mode, string draft, string name)
    {
        var store = new Store(Backups, Old, Cache);
        if (name == "one") store.Rules = [Backups, Cache];
        store.Dialogs.ConfirmResult = false;
        WithShell(store, (_, rules) =>
        {
            rules.Draft = IgnoreRule.Parse(draft);
            rules.SaveList!.Execute(null);
            var window = new ConfirmWindow(Assert.Single(store.Dialogs.Confirmations)) { ShowActivated = false, ShowInTaskbar = false };
            try
            {
                IgnoreSettingsTests.ShownQuestion(window, texts =>
                {
                    var removed = name == "one" ? new[] { "File extension: .bak" } : new[] { "File extension: .bak", "File name: old.txt", "Folder name: cache" };
                    Assert.Contains(texts, text => removed.All(text.Text.Contains) && text.Text.Contains(Hint));
                });
                FolderChangesRenderTests.PictureFile((FrameworkElement)window.Content, "Settings-rules-question-" + name, mode.ToString());
            }
            finally
            {
                window.Close();
            }
        }, mode);
    }
}
