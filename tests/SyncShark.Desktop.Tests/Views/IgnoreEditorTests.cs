using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Views.Dialogs;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The Exclusions tab of a pair: its own ignore rules and those it inherits from Settings.</summary>
[Collection(nameof(WpfCollection))]
public sealed class IgnoreEditorTests(WpfTestApp wpf)
{
    private static readonly PairInfo Pair = TestHost.Pair("p", "Pair A", @"C:\Folder", "/Folder", "account");

    /// <summary>The tab shows the pair's rules, then the group from Settings, then the locked folder.</summary>
    [Theory]
    [InlineData("Light", "empty", "", "No ignore rules")]
    [InlineData("Dark", "empty", "", "No ignore rules")]
    [InlineData("Light", "own", "FileExtension:.bak;FolderName:node_modules", "Folder name, Also in Settings")]
    [InlineData("Dark", "own", "FileExtension:.bak;FolderName:node_modules", "Folder name, Also in Settings")]
    [InlineData("Light", "all", null, "All listed above")]
    [InlineData("Dark", "all", null, "All listed above")]
    public void The_tab_shows_own_and_inherited_rules(string theme, string name, string? own, string shown) => wpf.Run(theme, app =>
    {
        var page = TestHost.Editor(new ReleasedCommandHost([Pair]), new RecordingDialogService());
        page.Inherited = own == null ? [new(IgnoreRule.KindName.FolderName, "cache")] : IgnoreRule.Defaults;
        page.Draft = IgnoreRule.Parse(own ?? "FolderName:cache");
        var view = new PairEditor { DataContext = page };
        var window = new Window { Content = view, Width = 900, Height = 760, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            XamlSmokeTests.FindVisualChildren<TabControl>(view).First().SelectedIndex = 2;
            window.UpdateLayout();
            FolderChangesRenderTests.PictureFile(view, "Rules-" + name, theme);
            double Top(string text) => XamlSmokeTests.FindVisualChildren<TextBlock>(view).First(block => block.IsVisible && new System.Windows.Documents.TextRange(block.ContentStart, block.ContentEnd).Text == text).TranslatePoint(new(), view).Y;
            double[] order = [Top("Ignore Rules for This Pair"), Top("Matching files and folders won't sync. Adding a rule won't delete anything. Online-only files aren\u2019t downloaded."), Top("From Settings"), Top("Sync Shark Activity")];
            Assert.Equal(order.Order(), order);
            Assert.True(Top(shown) > order[1]);
            page.Draft = IgnoreRule.Parse("FileExtension:.bak");
            page.Inherited = IgnoreRule.Defaults;
            Type(page, new(IgnoreRule.KindName.FolderName, "build"));
            window.UpdateLayout();
            FolderChangesRenderTests.PictureFile(view, "Rules-typed", theme);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>Picks the kind of a rule and types its name, without the plus.</summary>
    internal static void Type(IgnoreEditor editor, IgnoreRule rule)
    {
        editor.RuleKind = rule.Kind;
        editor.RuleInput = rule.Value;
    }

    /// <summary>A name with a semicolon is one rule from the plus through Save to the next opening. The plus empties the box and keeps the kind; a name without the plus counts at Save with the picked kind.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task A_name_with_a_semicolon_is_one_rule(bool plus)
    {
        var host = new ReleasedCommandHost([Pair]);
        var page = TestHost.Editor(host, new RecordingDialogService());
        Assert.Equal(IgnoreRule.KindName.FolderName, page.RuleKind);
        var rule = new IgnoreRule(IgnoreRule.KindName.FileName, "a;b");
        Type(page, rule);
        if (plus)
        {
            await page.AddRule.ExecuteAsync();
            Assert.Equal(("", rule.Kind), (page.RuleInput, page.RuleKind));
            Assert.Equal([rule], page.Draft);
        }
        await page.Save.ExecuteAsync();
        Assert.Equal([rule], host.Pairs.Single().Definition.Rules.Ignores);
        Assert.Equal(("", rule.Kind, false), (page.RuleInput, page.RuleKind, page.Edited));
        var reopened = TestHost.Editor(host, new RecordingDialogService());
        Assert.Equal(("a;b", "File name"), (Assert.Single(reopened.IgnoreRows).Title, reopened.IgnoreRows.Single().Subtitle));
        await reopened.IgnoreRows.Single().PrimaryCommand.ExecuteAsync();
        await reopened.Save.ExecuteAsync();
        Assert.Empty(host.Pairs.Single().Definition.Rules.Ignores);
    }

    /// <summary>The plus adds no empty name and none that the host would refuse; it says why and leaves the box as it is.</summary>
    [Theory, InlineData(""), InlineData(" "), InlineData("a:b"), InlineData("a/b")]
    public async Task A_wrong_name_adds_nothing_and_says_why(string name)
    {
        var host = new ReleasedCommandHost([Pair]);
        var page = TestHost.Editor(host, new RecordingDialogService());
        page.RuleInput = name;
        var sends = host.Sends;
        await page.AddRule.ExecuteAsync();
        Assert.Empty(page.Draft);
        Assert.Equal((name, global::SyncShark.Core.Contracts.Text.Get(TextKey.InvalidIgnoreValue)), (page.RuleInput, page.ErrorMessage));
        await page.Save.ExecuteAsync();
        Assert.Equal(sends, host.Sends);
    }

    /// <summary>A refused pair Save leaves one line in the log and keeps its sentence.</summary>
    [Fact]
    public async Task A_refused_pair_save_is_logged_once()
    {
        var rule = new IgnoreRule(IgnoreRule.KindName.FolderName, "cache");
        var pair = Pair with { Definition = Pair.Definition with { Rules = Pair.Definition.Rules with { Ignores = [rule] } } };
        var host = new ReleasedCommandHost([pair]);
        var dialogs = new RecordingDialogService();
        var page = TestHost.Editor(host, dialogs);
        page.Draft = [];
        page.RuleInput = "a/b";
        var sends = host.Sends;
        using var log = new FailureLog();
        await page.Save.ExecuteAsync();
        var sentence = global::SyncShark.Core.Contracts.Text.Get(TextKey.InvalidIgnoreValue);
        Assert.Equal((sentence, true), (page.ErrorMessage, page.HasError));
        Assert.Equal(sends, host.Sends);
        Assert.Empty(dialogs.Confirmations);
        Assert.Contains(sentence, Assert.Single(log.Lines()));
    }

    /// <summary>A refused name at the plus adds nothing, says why and leaves no line in the log.</summary>
    [Fact]
    public async Task A_wrong_name_at_the_plus_logs_nothing()
    {
        var page = TestHost.Editor(new ReleasedCommandHost([Pair]), new RecordingDialogService());
        page.RuleInput = "a/b";
        using var log = new FailureLog();
        await page.AddRule.ExecuteAsync();
        var sentence = global::SyncShark.Core.Contracts.Text.Get(TextKey.InvalidIgnoreValue);
        Assert.Equal((sentence, "a/b", 0), (page.ErrorMessage, page.RuleInput, page.Draft.Count));
        Assert.Empty(log.Lines());
    }

    /// <summary>At the smallest window, 500 wide with the sidebar open and a scroll bar, the name box is not more than one pixel of the screen narrower than the kind, shows its example, and the whole line lies inside the part of the page that is seen; the line at the usual width keeps the approved form.</summary>
    [Theory, InlineData("Pairs", "Light"), InlineData("Pairs", "Dark"), InlineData("Settings", "Light"), InlineData("Settings", "Dark")]
    public void The_name_box_keeps_its_room_in_a_narrow_window(string page, string theme) => wpf.Run(theme, app => XamlSmokeTests.WithThemes(app, theme == "Light" ? ThemeMode.Light : ThemeMode.Dark, themes =>
    {
        var fake = TestHost.CreateHost();
        var proxy = new TestHostProxy(fake)
        {
            StatusHook = async ct =>
            {
                var status = await fake.GetStatusAsync(ct);
                return status with { Host = status.Host! with { Settings = new AppSettings { Theme = themes.Preference, Ignores = [.. IgnoreRule.Defaults] } } };
            }
        };
        using var shell = new ShellViewModel(proxy, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), fake.Commands, themes);
        shell.LoadAsync().GetAwaiter().GetResult();
        var main = new MainWindow { DataContext = shell, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            main.Show();
            if (page == "Pairs")
            {
                shell.SelectedNavigation = shell.Navigation.Single(item => ReferenceEquals(item.ViewModel, shell.PairsPage));
                shell.PairsPage.SelectPair(fake.Commands.Pairs.First().Definition.Id);
                XamlSmokeTests.Settle(main);
                XamlSmokeTests.FindVisualChildren<TabControl>(main).First(control => ReferenceEquals(control.DataContext, shell.PairsPage)).SelectedIndex = 2;
            }
            else
            {
                shell.SelectedNavigation = shell.Navigation.Single(item => ReferenceEquals(item.ViewModel, shell.Settings));
                shell.Settings!.SelectedTab = 1;
            }
            XamlSmokeTests.Settle(main);
            var editor = page == "Pairs" ? (IgnoreEditor)shell.PairsPage : shell.Settings!.Rules!;
            main.Width = 1240;
            XamlSmokeTests.Settle(main);
            var kind = XamlSmokeTests.FindVisualChildren<ComboBox>(main).Single(control => control.Name == "Kind" && ReferenceEquals(control.DataContext, editor));
            var box = IgnoreSettingsTests.RuleBox(main);
            var example = ExampleBox(main);
            var plus = XamlSmokeTests.FindVisualChildren<Button>(main).Single(button => ReferenceEquals(button.DataContext, editor) && ReferenceEquals(button.Command, editor.AddRule));
            Assert.Equal((double)app.FindResource("AppearanceWidth"), kind.ActualWidth);
            Assert.Equal((true, true, true), (box.IsVisible, example.IsVisible, plus.IsVisible));
            FolderChangesRenderTests.PictureFile((FrameworkElement)main.Content, page + "-ignore-line-usual", theme);
            main.Width = 500;
            main.Height = 400;
            XamlSmokeTests.Settle(main);
            Assert.Contains(XamlSmokeTests.FindVisualChildren<System.Windows.Controls.Primitives.ScrollBar>(main), bar => bar.IsVisible && bar.Orientation == Orientation.Vertical);
            // The box and the kind take equal star shares of the line; an odd share leaves the box one pixel of the screen narrower.
            var scale = System.Windows.Media.VisualTreeHelper.GetDpi(box).DpiScaleX;
            Assert.True(Math.Round(box.ActualWidth * scale) >= Math.Round(kind.ActualWidth * scale) - 1, $"{page} {theme}: box {box.ActualWidth * scale:F1} px narrower than kind {kind.ActualWidth * scale:F1} px");
            Assert.Equal((true, true), (example.IsVisible, example.ActualWidth > 0));
            var right = Right(plus, main);
            var pageRight = page == "Pairs" ? Right(XamlSmokeTests.FindVisualChildren<PairEditor>(main).Single(control => control.IsVisible), main) : main.ActualWidth;
            Assert.True(right <= pageRight, $"{page} {theme}: plus right {right:F1} beyond the page width {pageRight:F1}");
            if (page == "Pairs")
            {
                box.BringIntoView();
                XamlSmokeTests.Settle(main);
            }
            FolderChangesRenderTests.PictureFile((FrameworkElement)main.Content, page + "-ignore-line-small", theme);
        }
        finally
        {
            main.Hide();
            main.DataContext = null;
            main.Close();
        }
    }));

    private static double Right(FrameworkElement control, FrameworkElement root) => control.TranslatePoint(new Point(control.ActualWidth, 0), root).X;

    private static TextBlock ExampleBox(FrameworkElement view) => XamlSmokeTests.FindVisualChildren<TextBlock>(view).Single(text => System.Windows.Data.BindingOperations.GetBinding(text, TextBlock.TextProperty)?.Path.Path == nameof(IgnoreEditor.RuleExample));

    /// <summary>The question names the pair and the rules, and stands on Cancel.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void The_question_shows_what_stops_being_ignored(string theme) => wpf.Run(theme, app =>
    {
        var dialogs = new RecordingDialogService { ConfirmResult = false };
        var own = Pair with { Definition = Pair.Definition with { Rules = Pair.Definition.Rules with { Ignores = [new(IgnoreRule.KindName.FileExtension, ".bak")] } } };
        var page = TestHost.Editor(new ReleasedCommandHost([own]), dialogs);
        page.Draft = [];
        page.Save.Execute(null);
        var window = new ConfirmWindow(Assert.Single(dialogs.Confirmations)) { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            IgnoreSettingsTests.ShownQuestion(window, texts => Assert.Contains(texts, text => text.Text.Contains("Pair A") && text.Text.Contains("File extension: .bak") && text.Text.Contains(ClientText.Get(ClientKey.RemovePairRulesHint))));
            FolderChangesRenderTests.PictureFile((FrameworkElement)window.Content, "Rules-question", theme);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>The page takes the inherited rules from the settings the host sends; the cog asks about the draft before it opens Settings, and Cancel leaves the tab chosen there alone.</summary>
    [Fact]
    public void The_shell_brings_the_saved_rules_and_the_cog_opens_Settings() => wpf.Run(app => XamlSmokeTests.WithThemes(app, ThemeMode.Light, themes =>
    {
        var fake = TestHost.CreateHost();
        AppSettings? settings = new() { Ignores = [new(IgnoreRule.KindName.FolderName, "cache")] };
        var proxy = new TestHostProxy(fake)
        {
            StatusHook = async ct =>
            {
                var status = await fake.GetStatusAsync(ct);
                return status with { Host = status.Host! with { Settings = settings } };
            }
        };
        var dialogs = new RecordingDialogService();
        using var shell = new ShellViewModel(proxy, new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), fake.Commands, themes);
        shell.LoadAsync().GetAwaiter().GetResult();
        var page = shell.PairsPage;
        Assert.Equal("cache", Assert.Single(page.InheritedRows).Value);
        settings = null;
        shell.RefreshAsync().GetAwaiter().GetResult();
        Assert.Equal("cache", Assert.Single(page.InheritedRows).Value);
        shell.SelectedNavigation = shell.Navigation.Single(item => item.ViewModel == page);
        page.SelectPair(fake.Commands.Pairs.First().Definition.Id);
        Type(page, new(IgnoreRule.KindName.FileName, "typed"));
        page.EditInSettings!.Execute(null);
        Assert.Equal(1, dialogs.DraftQuestions);
        Assert.Same(page, shell.CurrentViewModel);
        Assert.Equal(0, shell.Settings!.SelectedTab);
        dialogs.DraftAnswer = DraftChoice.Discard;
        page.EditInSettings.Execute(null);
        Assert.Same(shell.Settings, shell.CurrentViewModel);
        Assert.Equal(1, shell.Settings.SelectedTab);
    }));
}
