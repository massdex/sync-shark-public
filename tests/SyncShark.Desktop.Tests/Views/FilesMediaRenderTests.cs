using System.Text;
using System.Text.Json;
using System.Threading;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Tests.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.Files;
using Massdex.SyncShark.Desktop.Views.Files;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Renders the Files PDF preview in both themes so the preview change can be shown to leave it identical.</summary>
[Collection(nameof(WpfCollection))]
public sealed class FilesMediaRenderTests(WpfTestApp wpf)
{
    /// <summary>The Files PDF preview renders in the light and dark themes; one that Windows cannot read says so in our words.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public async Task Files_pdf_preview_renders_in_both_themes(string theme) {
        var pdf=MinimalPdf();
        var source=new FilesReadTests.Source { Children=[new FolderChild("Report.pdf",false,Id:"id:pdf",Preview:true)] };
        source.Preview=async (input,output)=>{await output(JsonSerializer.SerializeToElement(new PreviewChunk(pdf),ApiWire.Json));return new ApiResult(ApiResult.Ok,new PreviewResult("pdf"));};
        var actions=new RecordingExternalActions();
        var vm=new FilesViewModel(source,new ConnectionsViewModel(source,actions),actions,()=>{},()=>{});
        vm.Scope("account"); vm.SetVisible(true);
        var row=vm.Rows.Single(r=>r.Name=="Report.pdf");
        Task capture=Task.CompletedTask; wpf.Run(app=>capture=Capture(app)); await capture;
        async Task Capture(Application app) {
            var resources=app.Resources.MergedDictionaries; var before=resources[0];
            resources[0]=new ResourceDictionary {Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
            var window=new Window {Width=1000,Height=600,ShowInTaskbar=false,ShowActivated=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=SystemParameters.VirtualScreenLeft-1100};
            try {
                var view=new FilesView {DataContext=vm}; window.Content=view; window.Show(); window.UpdateLayout();
                vm.Selection([row]);
                var preview=vm.RowActions.Single(entry=>entry.Icon=="file");
                await Render(()=>preview.Command.Execute(null));
                window.UpdateLayout();
                var image=(Image)view.FindName("PdfPage");
                Assert.NotNull(image.Source);
                var count=(TextBlock)view.FindName("PageCount");
                Assert.Equal(ClientText.Format(ClientKey.FilesPageCount,1),count.Text);
                foreach(FrameworkElement part in new FrameworkElement[]{image,count}) {
                    part.BringIntoView(); window.UpdateLayout(); // The window is lower than the details.
                    var bounds=part.TransformToAncestor(view).TransformBounds(new Rect(part.RenderSize));
                    Assert.True(bounds.Width>0 && bounds.Height>0 && new Rect(view.RenderSize).Contains(bounds),bounds.ToString());
                }
                FolderChangesRenderTests.PictureFile(view,"FilesPdf",theme);
                await Render(()=>vm.Selection([]));
                Assert.Null(image.Source);
                Assert.Empty(count.Text);
                pdf=[0]; vm.Selection([row]); using var log=new FailureLog();
                await Render(()=>preview.Command.Execute(null));
                Assert.Equal(FailureLog.Shown,count.Text);
                Assert.Collection(log.Lines(),line=>Assert.EndsWith("\tNavigate\tFilesPreview\t\tRequested",line),line=>Assert.Contains("\t"+nameof(FilesViewModel)+"\t",line));
            } finally { vm.SetVisible(false); window.DataContext=null; window.Close(); resources[0]=before; }
        }
    }

    // The view renders in async-void notification handlers, after the command returns.
    private static async Task Render(Action change) {
        var dispatcher=SynchronizationContext.Current;
        var render=new Xunit.Sdk.AsyncTestSyncContext(dispatcher);
        SynchronizationContext.SetSynchronizationContext(render);
        try { change(); }
        finally { SynchronizationContext.SetSynchronizationContext(dispatcher); }
        Assert.Null(await render.WaitForCompletionAsync().WaitAsync(TimeSpan.FromSeconds(10)));
    }

    // A one-page PDF with a correct cross-reference table so the Windows PDF reader loads it.
    private static byte[] MinimalPdf() {
        const string content="BT /F1 24 Tf 20 40 Td (Sync Shark preview) Tj ET";
        var body=new[]{
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 120] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"
        };
        var sb=new StringBuilder("%PDF-1.4\n");
        var offsets=new List<int>();
        for(int i=0;i<body.Length;i++) { offsets.Add(sb.Length); sb.Append($"{i+1} 0 obj\n{body[i]}\nendobj\n"); }
        var xref=sb.Length;
        sb.Append($"xref\n0 {body.Length+1}\n0000000000 65535 f \n");
        foreach(var offset in offsets) sb.Append($"{offset:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Size {body.Length+1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
