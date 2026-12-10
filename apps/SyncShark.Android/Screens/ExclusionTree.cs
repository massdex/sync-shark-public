using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Android.Widget;
using Google.Android.Material.Button;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Each disclosure lists one directory of the saved pair; both sides edit the same relative-path draft.</summary>
internal sealed class ExclusionTree(ScreenActivity ui,PairDef pair,FolderDraft draft,Action<string> edit,Action<string> history)
{
    private readonly Dictionary<(string Side,string Path),FolderChild[]> expanded = new();
    private readonly LinearLayout pane = new(ui) { Orientation=Orientation.Vertical };
    internal void Show(LinearLayout parent) { parent.AddView(pane); Refresh(); }
    internal void Refresh()
    {
        pane.RemoveAllViews();
        Node(OptionKeys.LocalValue,"",ui.GetString(Resource.String.editor_phone_folder),false,pane);
        Node(SetExclusion.Remote,"",ui.GetString(Resource.String.editor_dropbox_folder),false,pane);
    }
    private void Node(string side,string path,string title,bool appeared,LinearLayout parent)
    {
        bool open = expanded.TryGetValue((side,path),out var children);
        var toggle = new MaterialButton(ui) { Text=string.Format(ui.GetString(Resource.String.editor_caption),ui.GetString(open ? Resource.String.editor_collapse : Resource.String.editor_expand),title) };
        parent.AddView(toggle); toggle.Click+=(_,_)=>ui.Run(()=>Toggle(side,path,toggle));
        if (path.Length != 0) {
            var caption = FolderChangeText.StateName(Displayed(draft,path,appeared),ui.GetString(Resource.String.editor_phone));
            if (draft.Tick(path,side,appeared) == null) caption=string.Format(ui.GetString(Resource.String.editor_mixed),caption);
            var state = new MaterialButton(ui) { Text=string.Format(ui.GetString(Resource.String.editor_caption),ui.GetString(Resource.String.folder_state),caption) };
            state.ContentDescription=string.Format(ui.GetString(Resource.String.editor_description),path,state.Text); parent.AddView(state); state.Click+=(_,_)=>edit(path);
            state.LongClick+=(_,e)=>{e.Handled=true; HistoryMenu.Show(state,()=>history(path));};
        }
        if (!open) return;
        var group = new LinearLayout(ui) { Orientation=Orientation.Vertical }; parent.AddView(group);
        group.SetPaddingRelative(ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gap),0,0,0);
        if (children.Length == 0) ui.Label(ui.GetString(Resource.String.editor_empty),group);
        foreach (var item in children) Node(side,PathNames.Child(path,item.Name),item.Name,item.NotSynced == true,group);
    }
    internal static string Displayed(FolderDraft draft,string path,bool appeared) =>
        appeared && draft.HasRule(path) && !draft.Staged.ContainsKey(path) ? FolderStateChange.NotSynced : Outcome(draft,path);
    private static string Outcome(FolderDraft draft,string path)
    {
        foreach (var current in PathNames.Ancestors(path).Prepend(path)) {
            if (draft.Staged.TryGetValue(current,out var staged)) return staged;
            if (draft.HasRule(current)) return draft.CurrentState(current);
        }
        return FolderStateChange.Synced;
    }
    private async Task Toggle(string side,string path,MaterialButton button)
    {
        if (!expanded.Remove((side,path))) {
            button.Enabled=false;
            try {
                var rows = ScreenHost.Value<FolderChild[]>(await ui.Host.Call("folder.children",new FolderChildren(pair.Id,side,path)));
                if (!button.IsAttachedToWindow) return;
                expanded[(side,path)] = FolderPicker.ListOrder(FolderPicker.Listable(rows).Where(r=>r.IsFolder),StringComparer.CurrentCultureIgnoreCase).ToArray();
            } finally { button.Enabled=true; }
        }
        Refresh();
    }
}
