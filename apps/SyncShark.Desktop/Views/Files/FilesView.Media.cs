using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using Massdex.SyncShark.Desktop.Text;
using Windows.Data.Pdf;
namespace Massdex.SyncShark.Desktop.Views.Files;

public partial class FilesView
{
    private byte[]? showing; private bool playing;
    private void ClearPreview(){showing=null;PdfPage.Source=null;PageCount.Text=string.Empty;Player.Close();Player.Source=null;playing=false;VideoPanel.Visibility=Visibility.Collapsed;}
    private async void RenderMedia(){
        if(Model.Video is {} url){if(Player.Source==url)return;ClearPreview();VideoPanel.Visibility=Visibility.Visible;Player.Source=url;Player.Play();playing=true;return;}
        if(Model.Pdf is not {} pdf){ClearPreview();return;}
        MemoryMarshal.TryGetArray<byte>(pdf,out var segment);var buffer=segment.Array;
        if(buffer!=null && ReferenceEquals(showing,buffer))return;ClearPreview();if(buffer==null)return;showing=buffer;
        try {using var bytes=new MemoryStream(buffer,segment.Offset,segment.Count,false);using var input=bytes.AsRandomAccessStream();var doc=await PdfDocument.LoadFromStreamAsync(input);
            if(!ReferenceEquals(showing,buffer))return;const uint firstIndex=0; // WinRT PdfDocument uses zero-based page indices.
            using var page=doc.GetPage(firstIndex);using var image=new MemoryStream();using var target=image.AsRandomAccessStream();await page.RenderToStreamAsync(target);
            if(!ReferenceEquals(showing,buffer))return;image.Position=0;var bitmap=new BitmapImage();bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=image;bitmap.EndInit();bitmap.Freeze();PdfPage.Source=bitmap;PageCount.Text=DesktopText.Format("FilesPageCount",doc.PageCount);
        }catch(Exception e) when(e is not OutOfMemoryException){if(ReferenceEquals(showing,buffer))PageCount.Text=e.Message;}
    }
    private void VideoFailed(object sender,ExceptionRoutedEventArgs e){if(attached!=null && Player.Source!=null){ClearPreview();Model.PreviewError=e.ErrorException.Message;}}
    private void VideoOpened(object sender,RoutedEventArgs e){if(Player.NaturalDuration.HasTimeSpan)Seek.Maximum=Player.NaturalDuration.TimeSpan.TotalSeconds;}
    private void PlayPause(object sender,RoutedEventArgs e){if(playing)Player.Pause();else Player.Play();playing=!playing;}
    private void SeekVideo(object sender,RoutedPropertyChangedEventArgs<double> e){if(Player.Source!=null)Player.Position=TimeSpan.FromSeconds(e.NewValue);}
}
