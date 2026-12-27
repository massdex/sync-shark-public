using System;
using System.ComponentModel;
using System.Text.Json;
using System.Threading.Tasks;
using Android.Content;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>What stands under a folder while it is read, and when that failed.</summary>
internal static class InlineFolderLoad
{
    /// <summary>The ways the work of a page can fail without ending the app.</summary>
    internal static bool Expected(Exception error) => error is System.IO.IOException or UnauthorizedAccessException
        or Java.IO.IOException or Java.Lang.SecurityException or WarningException or JsonException or InvalidOperationException;
    /// <summary>What a page says when the reason is technical.</summary>
    internal static string General => global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed);
    /// <summary>A reply that is not the requested answer, as a failure to throw: the host's sentence for the user, and its technical reason for the log.</summary>
    internal static WarningException Refused(ApiResult reply) => new(ScreenHost.DisplayRefusal(reply) ?? General,new InvalidOperationException(reply.Reason ?? reply.Status));
    /// <summary>The one line that stands for rows still being read. A page that says something else in it gives its own <paramref name="word"/>.</summary>
    internal static View Loading(Context context,TextView? word=null) {
        var line=new LinearLayout(context);line.SetGravity(GravityFlags.CenterVertical);
        var fin=new ImageView(context);int size=context.Resources!.GetDimensionPixelSize(Resource.Dimension.inline_fin);
        fin.SetImageResource(Resource.Drawable.shark_fin);line.AddView(fin,size,size);
        fin.StartAnimation(global::Android.Views.Animations.AnimationUtils.LoadAnimation(context,Resource.Animation.inline_fin_pulse));
        line.AddView(word ?? new TextView(context){Text=ClientText.Get(ClientKey.LoadingRows)});return line;
    }
    /// <summary>What stands in place of rows that could not be read: the reason and Retry.</summary>
    internal static View Failed(Context ui,string said,Action retry) {
        var column=new LinearLayout(ui){Orientation=Orientation.Vertical};
        column.AddView(new TextView(ui){Text=said});
        var button=new Google.Android.Material.Button.MaterialButton(ui){Text=ClientText.Get(ClientKey.Retry)};button.Click+=(_,_)=>{ LogFiles.Result(LogFiles.Navigate,LogFiles.Requested,nameof(ClientKey.Retry)); retry(); };
        column.AddView(button,ViewGroup.LayoutParams.WrapContent,ViewGroup.LayoutParams.WrapContent);
        return column;
    }
    /// <summary>Reads one folder and shows it. <paramref name="line"/> gets the view that stands under the folder, and whether the read still runs; null when nothing stands there.</summary>
    internal static async Task Show(Context ui,Func<Task<FolderChild[]>> load,Action<FolderChild[]> show,Action<View?,bool> line,Action retry){
        View? said=null;
        try {
            var read=load();if(!read.IsCompleted)line(Loading(ui),true);
            show(await read);
        }catch(Exception error) when(Expected(error)){
            said=Failed(ui,LogFiles.Report(nameof(FolderChildren),error),retry);
        }finally{line(said,false);}
    }
}
