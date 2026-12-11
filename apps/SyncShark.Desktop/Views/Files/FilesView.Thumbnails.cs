using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Massdex.SyncShark.Desktop.ViewModels.Files;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Views.Files;

public partial class FilesView
{
    private readonly Dictionary<Image,(FilesRow Row,string Size)> requested=new(); private readonly HashSet<Image> realized=[];
    private CancellationTokenSource? loading; private bool queued;
    private void ImageLoaded(object sender,RoutedEventArgs e){realized.Add((Image)sender);QueueImages();}
    private void ImageUnloaded(object sender,RoutedEventArgs e){var image=(Image)sender;realized.Remove(image);requested.Remove(image);image.Source=null;}
    private void ImageChanged(object sender,DependencyPropertyChangedEventArgs e){var image=(Image)sender;image.Source=null;requested.Remove(image);QueueImages();}
    private void CancelImages(){loading?.Cancel(); requested.Clear();foreach(var img in realized)img.Source=null;}
    private void QueueImages(){if(queued || loading!=null || !IsLoaded || attached?.Visible!=true)return;queued=true;Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(async ()=>{queued=false;await LoadImages();}));}
    private async Task LoadImages(){if(loading!=null || attached?.Visible!=true || !IsLoaded || Model.All)return;using var stop=new CancellationTokenSource();loading=stop;
        try {var size=FileThumbnail.ForView(Model.Grid);var pending=realized.Where(i=>i.IsVisible && i.DataContext is FilesRow r && r.Item.Deleted!=true && !r.Item.IsFolder && FileThumbnail.CanRead(r.Name) && (!requested.TryGetValue(i,out var old)||old!=(r,size))).Select(i=>(Image:i,Row:(FilesRow)i.DataContext)).ToArray();
            foreach(var batch in pending.Chunk(FileThumbnail.BatchMaximum)){var current=batch.Where(x=>realized.Contains(x.Image)&&x.Image.DataContext==x.Row).ToArray();if(current.Length==0)continue;foreach(var x in current)requested[x.Image]=(x.Row,size);
                var values=await Model.Thumbnails(current.Select(x=>x.Row.Path).ToArray(),size,stop.Token);stop.Token.ThrowIfCancellationRequested();
                // Each image is matched by the path the host echoes, and one that cannot be decoded keeps its type glyph without stopping the rest.
                var jpegs=new Dictionary<string,string>(StringComparer.Ordinal);foreach(var value in values)if(value.Jpeg!=null)jpegs[value.Path]=value.Jpeg;
                foreach(var entry in current){if(entry.Image.DataContext!=entry.Row || !realized.Contains(entry.Image) || !jpegs.TryGetValue(entry.Row.Path,out var jpeg))continue;
                    try{using var bytes=new MemoryStream(Convert.FromBase64String(jpeg));var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=bytes;bitmap.EndInit();bitmap.Freeze();entry.Image.Source=bitmap;}
                    catch(Exception ex) when(ex is FormatException or NotSupportedException){}}}
        }catch(Exception ex) when(ex is IOException or OperationCanceledException or FormatException or NotSupportedException){}finally{loading=null; if(attached!=null && realized.Any(i=>i.IsVisible && i.DataContext is FilesRow r && r.Item.Deleted!=true && !r.Item.IsFolder && FileThumbnail.CanRead(r.Name) && !requested.ContainsKey(i)))QueueImages();}}
}
