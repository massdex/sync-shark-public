using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Checks the real Activity row template against retained item facts.</summary>
[Collection(nameof(WpfCollection))]
public sealed class ActivityEventRenderTests(WpfTestApp wpf)
{
    /// <summary>Checks both themes and saves renders when requested.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Activity_rows_show_recorded_folder_file_and_download(string theme) => wpf.Run(app => {
        var resources=app.Resources.MergedDictionaries; var prior=resources[0];
        resources[0]=new ResourceDictionary { Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative) };
        try {
            var rows=new StackPanel { Background=(Brush)app.FindResource("Canvas") };
            foreach(var (op,path,fact,icon) in new[]{("DeleteLocal","Archive.zip","\tFolder","folder"),("DeleteLocal","Notes","","file"),("Download","Report.txt","\t5","file")}) {
                var item=RunEvent.Parse($"Effect\t{op}\t{path}\t\tLocal{fact}");
                var row=new RunLineRowViewModel(new(1,"p","log",null,item),new("p","Pair A",true));
                Assert.Equal(icon=="folder",ActivityMatch.Matches(item,new HashSet<string>{"FilterDelete"},new HashSet<FileGroup>{FileGroup.Folders}));
                Assert.False(ActivityMatch.Matches(item,new HashSet<string>{"FilterFolderCreated"},new HashSet<FileGroup>()));
                rows.Children.Add(new ContentControl { Content=row, ContentTemplate=(DataTemplate)app.FindResource("ActivityRow"), Foreground=(Brush)app.FindResource("Ink") });
            }
            rows.Measure(new Size(820,double.PositiveInfinity)); rows.Arrange(new Rect(0,0,820,rows.DesiredSize.Height)); rows.UpdateLayout();
            Assert.Equal(new[]{"folder","file","file"},XamlSmokeTests.FindVisualChildren<CommandGlyph>(rows).Where(g=>g.Name=="ItemIcon").Select(g=>g.IconName));
            FolderChangesRenderTests.PictureFile(rows,"Activity-events",theme);
        } finally { resources[0]=prior; }
    });
}
