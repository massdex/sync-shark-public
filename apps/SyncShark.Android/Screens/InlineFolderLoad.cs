using System;
using System.ComponentModel;
using System.Text.Json;
using System.Threading.Tasks;
using Android.Content;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Displays feedback underneath the requested row only while that read is outstanding or needs retry.</summary>
internal static class InlineFolderLoad
{
    /// <summary>The ways the work of a page can fail without ending the app.</summary>
    internal static bool Expected(Exception error) => error is System.IO.IOException or UnauthorizedAccessException
        or Java.IO.IOException or Java.Lang.SecurityException or WarningException or JsonException or InvalidOperationException;
    /// <summary>What a page says when the reason is technical.</summary>
    internal static string General => global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed);
    /// <summary>A reply that is not the requested answer, as a failure to throw: the host's sentence for the user, and its technical reason for the log.</summary>
    internal static WarningException Refused(ApiResult reply) => new(ScreenHost.DisplayRefusal(reply) ?? General,new InvalidOperationException(reply.Reason ?? reply.Status));
    /// <summary>The one line that stands for rows still being read.</summary>
    internal static View Loading(Context context) {
        var line=new LinearLayout(context);line.SetGravity(GravityFlags.CenterVertical);
        var fin=new ImageView(context);int size=context.Resources.GetDimensionPixelSize(Resource.Dimension.inline_fin);
        fin.SetImageResource(Resource.Drawable.shark_fin);line.AddView(fin,size,size);
        fin.StartAnimation(global::Android.Views.Animations.AnimationUtils.LoadAnimation(context,Resource.Animation.inline_fin_pulse));
        line.AddView(new TextView(context){Text=ClientText.Get("LoadingRows")});return line;
    }
    /// <summary>What stands in place of rows that could not be read: the reason and Retry.</summary>
    internal static View Failed(Context ui,string said,Action retry) {
        var column=new LinearLayout(ui){Orientation=Orientation.Vertical};
        column.AddView(new TextView(ui){Text=said});
        var button=new Google.Android.Material.Button.MaterialButton(ui){Text=ClientText.Get(ClientKey.Retry)};button.Click+=(_,_)=>retry();
        column.AddView(button,ViewGroup.LayoutParams.WrapContent,ViewGroup.LayoutParams.WrapContent);
        return column;
    }
    internal static async Task Show(View row,LinearLayout group,Func<Task<FolderChild[]>> load,Action<FolderChild[]> show,Action retry){
        group.RemoveAllViews();row.Enabled=false;
        try {
            var read=load();if(!read.IsCompleted){
                group.AddView(Loading(group.Context));
            }
            var children=await read;if(!row.IsAttachedToWindow)return;
            group.RemoveAllViews();show(children);
        }catch(Exception error) when(Expected(error)){
            var said=LogFiles.Report(nameof(FolderChildren),error);
            if(!row.IsAttachedToWindow)return;group.RemoveAllViews();
            group.AddView(Failed(group.Context,said,retry));
        }finally{row.Enabled=true;}
    }
}
