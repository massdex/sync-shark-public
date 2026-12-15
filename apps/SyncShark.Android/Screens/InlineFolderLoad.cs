using System;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Displays feedback underneath the requested row only while that read is outstanding or needs retry.</summary>
internal static class InlineFolderLoad
{
    internal static async Task Show(View row,LinearLayout group,Func<Task<FolderChild[]>> load,Action<FolderChild[]> show,Action retry){
        group.RemoveAllViews();row.Enabled=false;
        try {
            var read=load();if(!read.IsCompleted){
                var line=new LinearLayout(group.Context);line.SetGravity(GravityFlags.CenterVertical);group.AddView(line);
                var fin=new ImageView(group.Context);int size=group.Resources.GetDimensionPixelSize(Resource.Dimension.inline_fin);
                fin.SetImageResource(Resource.Drawable.shark_fin);line.AddView(fin,size,size);
                fin.StartAnimation(global::Android.Views.Animations.AnimationUtils.LoadAnimation(group.Context,Resource.Animation.inline_fin_pulse));
                line.AddView(new TextView(group.Context){Text=ClientText.Get("LoadingRows")});
            }
            var children=await read;if(!row.IsAttachedToWindow)return;
            group.RemoveAllViews();show(children);
        }catch(Exception error) when(error is IOException or UnauthorizedAccessException or WarningException or JsonException or InvalidOperationException){
            if(!row.IsAttachedToWindow)return;group.RemoveAllViews();
            var button=new Google.Android.Material.Button.MaterialButton(group.Context){Text=ClientText.Get("Retry")};button.Click+=(_,_)=>retry();group.AddView(button);
        }finally{row.Enabled=true;}
    }
}
