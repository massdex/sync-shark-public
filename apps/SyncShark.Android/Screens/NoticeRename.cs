using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Android.App;
using static SyncShark.Android.Screens.Notices;
using Android.Widget;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

internal sealed class NoticeRename(ScreenActivity ui, Notices notices, NoticeActions actions)
{
    internal async Task Show(ItemRename asked, bool swap)
    {
        var lines = await Preview(RenameCheck.Preview(asked,[],swap,string.Empty));
        if (!notices.overlay.IsShowing) return;
        if (lines.Length == 0) { await notices.Load(result:T(ClientKey.NoticeChanged)); return; }
        Edit(asked,swap,lines);
    }

    // A group query asks for the whole group. Explicit previews may return only the paths requested.
    private async Task<RenameLine[]> Preview(ItemRename request) {
        var reply = await actions.Preview<RenameLine,ItemRename>(ScreenHost.Method(nameof(ItemRename)),request);
        var shown = RenameCheck.Shown(reply);
        if (request.GroupBy != null) return shown;
        var paths = request.Rows.Select(r=>r.Path).ToHashSet(StringComparer.Ordinal);
        return shown.Where(r=>paths.Contains(r.Path)).ToArray();
    }

    private void Edit(ItemRename asked,bool swap,RenameLine[] lines) {
        var form = new LinearLayout(ui) { Orientation = Orientation.Vertical }; var scroll = new ScrollView(ui); scroll.AddView(form);
        var fields = new Dictionary<string,EditText>(); var edited = new HashSet<string>();
        var replacement = new EditText(ui); replacement.SetSingleLine(true);
        if (swap) { ui.Label(RenameCheck.SwapLabel(true,asked.Part),form); form.AddView(replacement); }
        if (RenameCheck.Explanation(lines,ui.GetString(Resource.String.editor_phone)) is {} explanation) ui.Label(explanation,form);
        foreach (var line in lines) {
            ui.Label(line.Target,form);
            var field = new EditText(ui) { Text = line.NewName, ContentDescription = line.Target }; field.SetSingleLine(true);
            fields.Add(line.Path,field); form.AddView(field);
        }
        var status = ui.Label(string.Empty,form);
        var dialog = new AlertDialog.Builder(ui).SetTitle(RenameCheck.Title(swap)).SetView(scroll)
            .SetNegativeButton(Resource.String.cancel, (_, _) => { }).SetPositiveButton(Resource.String.save, (_, _) => { }).Create();
        dialog.Show(); var save = dialog.GetButton((int)global::Android.Content.DialogButtonType.Positive);
        RenameLine[] admitted = []; int generation = 0; bool rendering = false;
        void Display(RenameLine[] current) {
            admitted = current.Where(l => RenameCheck.Admitted(l,l.NewName ?? string.Empty)).ToArray();
            status.Text = string.Join(Environment.NewLine,current.Select(l => RenameCheck.Status(l,l.NewName ?? string.Empty)).Where(s=>s!=null).Distinct());
            if (current.Length == 0) status.Text = T(ClientKey.NoticeChanged);
            save.Text = ClientText.Format(ClientKey.RenameCount,admitted.Length); save.Enabled = admitted.Length != 0;
        }
        async Task Changed() {
            var version = ++generation; save.Enabled = false;
            var rows = lines.Select(l => l with { NewName = edited.Contains(l.Path) ? fields[l.Path].Text : null }).ToArray();
            var invalid = RenameCheck.Refused(swap,replacement.Text) ?? rows.Where(l=>l.NewName!=null).Select(l=>RenameCheck.Local(l.NewName)).FirstOrDefault(s=>s!=null);
            if (invalid != null || rows.Length == 0) { status.Text = invalid ?? T(ClientKey.NoticeChanged); return; }
            RenameLine[] preview;
            try { preview=await Preview(RenameCheck.Preview(asked,rows,swap,replacement.Text)); }
            catch (System.ComponentModel.WarningException e) { if (dialog.IsShowing && version==generation) status.Text=e.Message; return; }
            if (!dialog.IsShowing || version != generation) return;
            lines = preview; rendering = true;
            foreach (var l in lines) if (!edited.Contains(l.Path)) fields[l.Path].Text = l.NewName;
            rendering = false; Display(lines);
        }
        foreach (var (path,field) in fields) field.TextChanged += (_,_) => { if (!rendering) { edited.Add(path); ui.Run(Changed); } };
        replacement.TextChanged += (_,_) => ui.Run(Changed);
        Display(lines);
        save.Click += (_,_) => { if (save.Enabled) { save.Enabled = false; dialog.Dismiss(); ui.Run(()=>actions.Busy(()=>actions.Finished(ScreenHost.Method(nameof(ItemRename)),RenameCheck.Confirm(asked.Pair,admitted),true))); } };
    }
}
