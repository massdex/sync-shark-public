using System;
using System.Linq;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

/// <summary>Retain row controls across draft changes, keyed by their physical address.</summary>
internal sealed class FolderItems
{
    private sealed record Item(string Path,string Title,FolderRow Model);
    private readonly StableRows<string,Item> rows;
    internal FolderItems(View root,Action<string> open) {
        var column=root.FindViewById<LinearLayout>(Resource.Id.folder_children);
        rows=new(column,item=>item.Path,item=>FolderRow.Create(column,()=>open(item.Path)),
            (row,item)=>FolderRow.Bind(row,item.Title,item.Model));
    }
    internal void Update((FolderChild Child,string Path)[] entries,bool searching,Func<string,FolderChild,Action,FolderRow> model,Action changed) =>
        rows.Update(entries.Select(e=>new Item(e.Path,searching?e.Path:e.Child.Name,model?.Invoke(e.Path,e.Child,changed))).ToArray());
}
