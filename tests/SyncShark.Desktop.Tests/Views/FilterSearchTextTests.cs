using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Shared;

namespace Massdex.SyncShark.Desktop.Tests.Views;

[Collection(nameof(WpfCollection))]
public sealed class FilterSearchTextTests(WpfTestApp wpf)
{
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Folder_tree_filter_popup_fits_typed_text(string theme) {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account");
        var host=new ReleasedCommandHost([pair]); var external=new RecordingExternalActions(); var dialogs=new RecordingDialogService();
        var vm=new PairsViewModel(host,dialogs,external,new(host,external));
        const string typed="Photos 2024 archive";
        wpf.Run(app=>{
            var resources=app.Resources.MergedDictionaries; var before=resources[0];
            resources[0]=new ResourceDictionary {Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
            var clipped=new List<string>();
            try {
                var editor=new PairEditor {DataContext=vm}; Layout(editor,760,540);
                foreach(var filter in Tree(editor).OfType<FolderFilter>()) {
                    var side=filter.DataContext==vm.PcBrowser?"PC":"Dropbox";
                    filter.ShowSearch(); var popup=(FrameworkElement)filter.FilterPopup.Child;
                    var field=Tree(popup).OfType<TextBox>().Single();
                    field.Text=typed;
                    popup.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                    Layout(popup,(int)Math.Ceiling(popup.DesiredSize.Width),(int)Math.Ceiling(popup.DesiredSize.Height));
                    field.UpdateLayout();
                    Picture(popup,$"filter-{side}-{theme}.png");
                    var content=Tree(popup).OfType<ScrollViewer>().First(view=>view.Name=="PART_ContentHost");
                    var line=LineHeight(field,typed);
                    if(field.ActualHeight<line) clipped.Add($"{side} at {theme}: box {field.ActualHeight:F1}px is shorter than the {line:F1}px line (font {field.FontSize})");
                    if(content.ViewportHeight<content.ExtentHeight) clipped.Add($"{side} at {theme}: a {field.ActualHeight:F0}px box with {field.Padding} padding leaves a {content.ViewportHeight:F1}px content viewport for a {content.ExtentHeight:F1}px line, so the typed text is clipped");
                }
            } finally { resources[0]=before; }
            Assert.Empty(clipped);
            void Layout(FrameworkElement view,int width,int height) {
                if(view is Control control) {control.Background=(Brush)app.FindResource("Canvas"); control.Foreground=(Brush)app.FindResource("Ink");}
                view.Width=width; view.Height=height; view.Measure(new Size(width,height)); view.Arrange(new Rect(0,0,width,height)); view.UpdateLayout();
            }
            void Picture(FrameworkElement view,string name) {
                if(Environment.GetEnvironmentVariable("SYNC_SHARK_FOLDER_SCREENSHOTS") is not {} destination) return;
                var bitmap=new RenderTargetBitmap((int)view.Width,(int)view.Height,96,96,PixelFormats.Pbgra32); bitmap.Render(view);
                var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap)); using var stream=File.Create(Path.Combine(destination,name)); png.Save(stream);
            }
        });
    }
    private static double LineHeight(TextBox field,string text) =>
        new FormattedText(text,System.Globalization.CultureInfo.CurrentUICulture,field.FlowDirection,new Typeface(field.FontFamily,field.FontStyle,field.FontWeight,field.FontStretch),field.FontSize,Brushes.Black,1.0).Height;
    private static IEnumerable<DependencyObject> Tree(DependencyObject parent) {
        yield return parent;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++) foreach(var node in Tree(VisualTreeHelper.GetChild(parent,i))) yield return node;
    }
}
