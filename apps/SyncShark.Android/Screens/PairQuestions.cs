using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Android.App;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Color;
using SyncShark.Android.Storage;
using SyncShark.Host.Presentation;
using Id = global::Android.Resource.Id;

namespace SyncShark.Android.Screens;

/// <summary>The questions of the pair editor, built from one set of parts: what a question is about and its choices scroll, what can go stands beside the buttons.</summary>
internal sealed class PairQuestions
{
    /// <summary>The answers of a question; every other way of closing it is Cancel.</summary>
    internal const int Cancelled = 0, Accepted = 1, Alternate = 2;
    private const float Unavailable = 0.55f; // A choice that cannot be made, as in the approved drawing.
    private readonly ScreenActivity ui;
    private readonly ConfirmationSheet sheet;
    private readonly LinearLayout about, after, beside;
    private readonly TaskCompletionSource<int> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Action fill = () => { };

    private PairQuestions(ScreenActivity ui)
    {
        this.ui = ui;
        LinearLayout Column() => new(ui) { Orientation = Orientation.Vertical };
        (about,after,beside) = (Column(),Column(),Column());
        sheet = DetailSheet.Confirmation(ui).SetView(about).SetView(after).SetSummary(beside);
    }

    /// <summary>Before a pair is created, gets another folder or starts over. Without <paramref name="changed"/> it asks for no first sync.</summary>
    internal static Task<int> Roots(ScreenActivity ui,PairDef pair,PairDef? old,IReadOnlyDictionary<string,string> accounts,(string Title,string Main) calm,(string Title,string Main) danger,
        FolderStateOutcome[] rows,FirstRunPolicy winner = default,string single = "",Action<FirstRunPolicy,string>? changed = null)
    {
        var box = new PairQuestions(ui);
        if (pair.RemoteRoot == FolderPicker.Location) box.Say(box.about,ClientText.Get(ClientKey.CreateWholeHint));
        box.Fact(ClientKey.Pair,pair.Name);
        box.Say(box.about,ClientText.Get(ClientKey.WillSyncTitle));
        box.AddLine(box.about,box.Places(pair,accounts,whole:pair.RemoteRoot == FolderPicker.Location && rows.Length == 0 && pair.Rules.Exclusions.Count == 0),Resource.Style.RowLabel).Id = Id.Message;
        if (old != null) {
            box.Fact(ClientKey.UntilNow,box.Places(old,accounts,pair));
            box.Say(box.about,ClientText.Get(ClientKey.OldFolderKept));
        }
        string[] Kept(string state) => rows.Where(r => r.State == state).Select(r => r.Path).ToArray();
        string[] cloud = Kept(FolderStateChange.DropboxOnly), phone = Kept(FolderStateChange.PcOnly);
        box.Names(ClientText.Format(ClientKey.StayInDropboxCount,cloud.Length),cloud);
        box.Names(ClientText.Format(ClientKey.StayOnDeviceCount,DeviceWords.Device,phone.Length),phone);
        box.Names(ClientText.Get(ClientKey.WillNotSync),Kept(FolderStateChange.NotSynced));
        foreach (var row in rows) box.Say(box.about,FolderChangeText.Replaces(row));
        int device = rows.Count(r => r.Outcome == FolderStateOutcome.RemovePc), dropbox = rows.Count(r => r.Outcome == FolderStateOutcome.RemoveDropbox);
        if (changed != null) {
            box.Say(box.about,ui.GetString(Resource.String.editor_first_sync),Resource.Style.SectionTitle);
            Choices(ui,box.about,winner,single,(a,b) => { (winner,single) = (a,b); changed(a,b); box.Fill(); },kept:rows.Length == 0);
        }
        return box.Ask(() => {
            bool match = changed != null && single == FolderStateChange.Match, removes = device + dropbox != 0;
            box.Name(match || removes ? danger : calm,match || removes);
            if (changed == null) return;
            if (rows.Length != 0) box.Say(box.after,ClientText.Get(ClientKey.FolderCountsOnce));
            if (removes) box.Say(box.after,ClientText.Get(ClientKey.IgnoredInside));
            // Only this choice leaves the phone's own copies alone.
            box.Say(box.after,ClientText.Format(match && winner == FirstRunPolicy.LocalWins && device == 0 ? ClientKey.CheckDeletedFiles : ClientKey.BinRecovery,DeviceWords.Device));
            if (device != 0) box.Goes(true,ClientText.Format(ClientKey.RemovedFromDeviceCount,DeviceWords.Device,device));
            if (dropbox != 0) box.Goes(false,ClientText.Format(ClientKey.RemovedFromDropboxCount,dropbox));
            if (removes && single == FolderStateChange.Respect) box.Goes(true,ClientText.Format(ClientKey.RespectMayRemove,DeviceWords.Device));
            if (match) box.Matched([winner],device == 0);
            box.SyncsFirst(rows);
        });
    }

    /// <summary>Before the folder changes of a saved pair are stored.</summary>
    // One function: the rows that offer a choice at the top are the ones that the text and the button below read again after each change of a choice.
    internal static Task<int> Folders(ScreenActivity ui,PairDef pair,FolderStateOutcome[] rows,Func<string,(FirstRunPolicy Winner,string Single)> chosen,Action<string,FirstRunPolicy,string> changed)
    {
        var box = new PairQuestions(ui);
        bool device = rows.Any(r => r.Outcome == FolderStateOutcome.RemovePc), dropbox = rows.Any(r => r.Outcome == FolderStateOutcome.RemoveDropbox), removes = device || dropbox;
        var only = removes && rows.Length == 1 ? rows[0] : null;
        var again = new List<string>();
        // Folders whose two copies come together, with or without a choice: of a file that differs, one version is replaced.
        bool copies = rows.Any(r => r.Outcome is FolderStateOutcome.CopyToPc or FolderStateOutcome.CopyToDropbox), joins = copies || rows.Any(r => r.Outcome == FolderStateOutcome.SyncAgain);
        box.Fact(ClientKey.Pair,pair.Name);
        foreach (var row in rows) {
            box.AddLine(box.about,row.Path,Resource.Style.SectionTitle).Id = Id.Message;
            box.Say(box.about,ClientText.Format(ClientKey.FolderCurrent,FolderChangeText.StateName(row.Displayed,DeviceWords.Device)));
            box.Fact(ClientKey.AfterSaving,row.Outcome switch {
                FolderStateOutcome.RemoveDropbox => ClientText.Get(ClientKey.WillBeRemovedFromDropbox),
                FolderStateOutcome.CopyToPc => ClientText.Format(ClientKey.WillCopyToDevice,DeviceWords.Device),
                _ => Pair.Planned(row.State,false) });
            box.Say(box.about,FolderChangeText.Explanation(row.Outcome,row.Path,DeviceWords.Device));
            if (only == null) box.Say(box.about,FolderChangeText.Counts(row));
            // That a removal waits for the sync stands once for all rows, beside the buttons.
            box.Say(box.about,row.SyncsFirst() ? FolderChangeText.Replaces(row) : FolderChangeText.Nested(row));
            if (row.Outcome != FolderStateOutcome.SyncAgain) continue;
            again.Add(row.Path);
            var now = chosen(row.Path);
            Choices(ui,box.about,now.Winner,now.Single,(a,b) => { changed(row.Path,a,b); box.Fill(); },rejoin:true);
        }
        return box.Ask(() => {
            var choices = again.Select(chosen).ToArray();
            var matches = choices.Where(c => c.Single == FolderStateChange.Match).Select(c => c.Winner).Distinct().ToArray();
            bool respects = choices.Any(c => c.Single == FolderStateChange.Respect), danger = removes || matches.Length != 0;
            // Said once, and only when no row of this Save takes a file from the phone or, without a choice, can replace one there.
            bool nothing = !device && !copies && !respects && !matches.Contains(FirstRunPolicy.DropboxWins);
            box.Name(only == null ? (ClientText.Get(ClientKey.ConfirmFolders),ClientText.Get(danger ? ClientKey.SaveAndRemove : ClientKey.Save))
                : dropbox ? (ClientText.Format(ClientKey.RemoveFromDropboxTitle,PathNames.Name(only.Path)),ClientText.Get(ClientKey.RemoveFromDropbox))
                : (ClientText.Format(ClientKey.RemoveFromDeviceTitle,ui.GetString(Resource.String.phone),PathNames.Name(only.Path)),ClientText.Format(ClientKey.RemoveFromDevice,ui.GetString(Resource.String.phone))),danger);
            if (removes) box.Say(box.after,ClientText.Format(ClientKey.NewItemsStillSync,pair.Name));
            if (device || joins) box.Say(box.after,ClientText.Format(ClientKey.BinRecovery,DeviceWords.Device));
            if (removes || respects) {
                box.Say(box.beside,ClientText.Get(ClientKey.CanBeRemoved),Resource.Style.RowTitle);
                if (device || respects) box.Goes(true,only == null ? ClientText.Format(ClientKey.DeviceCopies,ui.GetString(Resource.String.phone)) : FolderChangeText.Counts(only));
                else if (nothing) box.Goes(true,ClientText.Format(ClientKey.NothingFromDevice,DeviceWords.Device),nothing:true);
                if (dropbox || respects) box.Goes(false,only == null ? ClientText.Get(ClientKey.DropboxCopies) : FolderChangeText.Counts(only));
            }
            box.Matched(matches,nothing && !removes);
            if (!removes && !joins && !rows.Any(r => r.SyncsFirst())) box.Say(box.beside,ClientText.Get(ClientKey.NoFilesRemoved));
            box.SyncsFirst(rows);
        });
    }

    /// <summary>Changes that are not saved: Save, Discard (the alternate) or Cancel.</summary>
    internal static Task<int> Unsaved(ScreenActivity ui,string text) =>
        Plain(ui,ClientKey.UnsavedRules,text,ClientKey.SaveRules,ClientText.Get(ClientKey.DiscardRules));
    /// <summary>A new pair that cannot be created yet: Discard or Cancel.</summary>
    internal static Task<int> DiscardNew(ScreenActivity ui)
    {
        var box = new PairQuestions(ui);
        box.AddLine(box.about,ClientText.Get(ClientKey.DiscardNewPairHint)).Id = Id.Message;
        return box.Ask(() => box.Name((ClientText.Get(ClientKey.DiscardNewPairTitle),ui.GetString(Resource.String.picker_confirm_discard)),false));
    }
    /// <summary>Says that a folder cannot change until its removal has finished.</summary>
    internal static Task<int> StillRemoving(ScreenActivity ui,string path)
    {
        var box = new PairQuestions(ui);
        box.AddLine(box.about,ClientText.Format(ClientKey.StillBeingRemovedHint,path)).Id = Id.Message;
        return box.Ask(() => box.Name((ClientText.Format(ClientKey.StillBeingRemovedTitle,PathNames.Name(path)),ClientText.Get(ClientKey.Ok)),false),cancel:false);
    }
    /// <summary>Before a pair leaves the list; no file goes.</summary>
    internal static Task<int> Remove(ScreenActivity ui,PairDef pair)
    {
        var box = new PairQuestions(ui);
        box.Fact(ClientKey.Pair,pair.Name);
        box.Say(box.about,string.Join(' ',ClientText.Get(ClientKey.RemoveConfig),ClientText.Get(ClientKey.RemovePairHistory)));
        box.AddLine(box.about,box.Places(pair,null),Resource.Style.RowLabel).Id = Id.Message;
        return box.Ask(() => box.Name((ClientText.Get(ClientKey.RemoveConfigTitle),ClientText.Get(ClientKey.RemovePair)),false));
    }
    /// <summary>The second question before a pair with online-only files goes: download them first, or not (the alternate).</summary>
    internal static Task<int> CloudCopies(ScreenActivity ui) =>
        Plain(ui,ClientKey.RemoveConfigTitle,ClientText.Get(ClientKey.RemoveCloudCopies),ClientKey.RemoveDownload,ClientText.Get(ClientKey.RemoveNow));

    /// <summary>The two first-sync choices with the effect of the chosen ones. Match exactly is grey until a side wins. <paramref name="rejoin"/> is for a folder that syncs again.</summary>
    internal static void Choices(ScreenActivity ui,LinearLayout form,FirstRunPolicy initial,string single,Action<FirstRunPolicy,string> changed,bool rejoin = false,bool kept = true)
    {
        var a = new EditorChoice(ui,form,ClientText.Get(ClientKey.FirstDiffers),FirstSyncChoice.Differs.Select(v => FirstSyncChoice.DiffersText(v,DeviceWords.Device)).ToArray(),FirstSyncChoice.Differs.ToList().IndexOf(initial));
        var wins = Effect();
        var b = new EditorChoice(ui,form,ClientText.Get(ClientKey.FirstOneSide),FirstSyncChoice.OneSide.Select(FirstSyncChoice.OneSideText).ToArray(),FirstSyncChoice.OneSide.ToList().IndexOf(single));
        var match = (TextView)form.GetChildAt(form.ChildCount-1)!.FindViewById<ViewGroup>(Resource.Id.choice_options)!.GetChildAt(FirstSyncChoice.OneSide.ToList().IndexOf(FolderStateChange.Match))!;
        var goes = Effect();
        a.Changed += Update; b.Changed += Update; Update();

        TextView Effect() { var line = ui.Label("",form); line.SetTextAppearance(Resource.Style.RowText); return line; }
        void Update() {
            var winner = FirstSyncChoice.Differs[a.Index]; var side = FirstSyncChoice.OneSide[b.Index];
            wins.Text = Joined(FirstSyncChoice.WinnerEffect(winner,DeviceWords.Device),ClientText.Get(ClientKey.FirstSyncSameFiles));
            bool can = FirstSyncChoice.Refusal(winner,FolderStateChange.Match) == null; var first = ClientText.Get(ClientKey.FirstSyncChooseSide);
            match.Enabled = can; match.Alpha = can ? 1 : Unavailable;
            match.Text = string.Join('\n',new[] { FirstSyncChoice.OneSideText(FolderStateChange.Match),can ? null : first }.OfType<string>());
            goes.Text = FirstSyncChoice.Refusal(winner,side) != null ? first
                : Joined(kept && !rejoin ? ClientText.Get(ClientKey.FirstSyncKeptSide) : null,FirstSyncChoice.Effect(winner,side,DeviceWords.Device,rejoin,newest:false));
            changed(winner,side);
        }
        static string Joined(params string?[] parts) => string.Join(' ',parts.OfType<string>());
    }

    /// <summary>Dims the whole screen and says what is running, until it is dismissed.</summary>
    internal static Dialog Wait(ScreenActivity ui,string text)
    {
        var line = new TextView(ui) { Text = text, Gravity = GravityFlags.Center };
        line.SetTextAppearance(Resource.Style.SectionTitle);
        var sizes = ui.Resources!; int pad = sizes.GetDimensionPixelSize(Resource.Dimension.shell_gutter), size = sizes.GetDimensionPixelSize(Resource.Dimension.empty_mark_size);
        line.SetPadding(pad,pad,pad,pad); line.CompoundDrawablePadding = pad;
        var fin = ui.GetDrawable(Resource.Drawable.shark_fin)!; fin.SetBounds(0,0,size,size); line.SetCompoundDrawablesRelative(null,fin,null,null);
        var dialog = new Dialog(ui); dialog.RequestWindowFeature((int)WindowFeatures.NoTitle);
        dialog.SetContentView(line); dialog.SetCancelable(false); dialog.Window!.SetBackgroundDrawableResource(Resource.Drawable.popup_surface);
        dialog.Show(); return dialog;
    }

    /// <summary>A phone folder as the user sees it: below the phone's storage, or its whole path elsewhere.</summary>
    internal static string PhonePlace(ScreenActivity ui,string address)
    {
        var path = Path.GetRelativePath(FolderAccess.SharedRoot,address);
        return address == FolderAccess.SharedRoot ? ui.GetString(Resource.String.picker_storage) : PathNames.RelativeUnderLocalRoot(FolderAccess.SharedRoot,address) == null ? address : path;
    }
    /// <summary>A Dropbox folder as the user sees it.</summary>
    internal static string DropboxPlace(string address) => address == FolderPicker.Location ? ClientText.Get(ClientKey.DropboxTop) : address.Trim('/');

    private static Task<int> Plain(ScreenActivity ui,ClientKey title,string text,ClientKey main,string alternate)
    {
        var box = new PairQuestions(ui);
        box.AddLine(box.about,text).Id = Id.Message;
        return box.Ask(() => box.Name((ClientText.Get(title),ClientText.Get(main)),false),alternate);
    }

    // The folders of both sides, one line each; with another pair only those that are different there. Whole: everything in Dropbox is ticked.
    private string Places(PairDef pair,IReadOnlyDictionary<string,string>? accounts,PairDef? other = null,bool whole = false)
    {
        string Line(params string?[] parts) => string.Join(ui.GetString(Resource.String.row_separator),parts.OfType<string>());
        var lines = new List<string>();
        if (pair.LocalRoot != other?.LocalRoot) lines.Add(Line(PhonePlace(ui,pair.LocalRoot),ui.GetString(Resource.String.this_phone)));
        if ((pair.RemoteRoot,pair.ConnectionId) != (other?.RemoteRoot,other?.ConnectionId))
            lines.Add(Line(whole ? ClientText.Get(ClientKey.AllOfDropbox) : DropboxPlace(pair.RemoteRoot),ClientText.Get(ClientKey.Dropbox),accounts == null ? null : AccountName.Label(accounts,pair.ConnectionId)));
        return string.Join('\n',lines);
    }

    // Nothing to say adds no line.
    private void Say(LinearLayout part,string? text,int? style = null) { if (!string.IsNullOrEmpty(text)) AddLine(part,text,style); }
    private TextView AddLine(LinearLayout part,string text,int? style = null)
    {
        var line = ui.Label(text,part); line.SetTextAppearance(style ?? Resource.Style.RowText);
        int gap = ui.Resources!.GetDimensionPixelSize(Resource.Dimension.row_text_gap); line.SetPadding(0,gap,0,gap);
        return line;
    }
    private void Fact(ClientKey label,string value)
    {
        Say(about,ClientText.Get(label));
        Say(about,value,Resource.Style.RowLabel);
    }
    private void Names(string heading,string[] names)
    {
        if (names.Length == 0) return;
        var head = AddLine(about,heading,Resource.Style.RowLabel); head.SetMinHeight(ui.Resources!.GetDimensionPixelSize(Resource.Dimension.touch_target)); head.Gravity = GravityFlags.CenterVertical;
        var list = AddLine(about,string.Join('\n',names.Order(StringComparer.CurrentCultureIgnoreCase)));
        head.Click += (_,_) => Open(list.Visibility != ViewStates.Visible); Open(false);
        void Open(bool open) {
            list.Visibility = open ? ViewStates.Visible : ViewStates.Gone;
            head.SetCompoundDrawablesRelativeWithIntrinsicBounds(null,null,ActivityIcon.Sign(ui,open ? GlyphPaths.Up : GlyphPaths.Down),null);
        }
    }
    // One line beside the buttons: what can go from this side, in red, or that nothing goes.
    private void Goes(bool device,string text,bool nothing = false)
    {
        var line = AddLine(beside,text); line.Gravity = GravityFlags.CenterVertical;
        Drawable sign = device ? ActivityIcon.Sign(ui,GlyphPaths.Phone) : ActivityIcon.Dropbox();
        sign.SetTint(MaterialColors.GetColor(ui,nothing ? Resource.Attribute.colorOnSurfaceVariant : Resource.Attribute.colorError,nameof(PairQuestions)));
        line.SetCompoundDrawablesRelativeWithIntrinsicBounds(sign,null,null,null);
        line.CompoundDrawablePadding = ui.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_gap);
    }
    // Match exactly: the side that does not win loses the files that only it has.
    private void Matched(FirstRunPolicy[] winners,bool nothing)
    {
        bool device = winners.Contains(FirstRunPolicy.DropboxWins), dropbox = winners.Contains(FirstRunPolicy.LocalWins);
        if (!device && !dropbox) return;
        Say(beside,ClientText.Get(ClientKey.RemovedWithoutCopying),Resource.Style.RowTitle);
        if (device) Goes(true,ClientText.Format(ClientKey.FoundOnlyOnDevice,DeviceWords.Device));
        else if (nothing) Goes(true,ClientText.Format(ClientKey.NothingFromDevice,DeviceWords.Device),nothing:true);
        if (dropbox) Goes(false,ClientText.Get(ClientKey.FoundOnlyInDropbox));
    }
    private void SyncsFirst(FolderStateOutcome[] rows)
    {
        if (!rows.Any(r => r.SyncsFirst())) return;
        Say(beside,global::SyncShark.Core.Contracts.Text.Get(TextKey.FolderSyncsFirst)); Say(beside,global::SyncShark.Core.Contracts.Text.Get(TextKey.FolderLeaveUnchanged));
    }

    private void Name((string Title,string Main) words,bool danger)
    {
        // The look of the main button belongs to the choices as they are now.
        if (sheet.Dialog.FindViewById(Id.Button1) is {} old) ((ViewGroup)old.Parent!).RemoveView(old);
        var sign = sheet.Dialog.FindViewById<ImageView>(Resource.Id.sheet_sign)!; sign.SetImageResource(Resource.Drawable.shark_fin); sign.ImageTintList = null;
        sheet.SetTitle(words.Title).SetPositiveButton(words.Main,(_,_) => answer.TrySetResult(Accepted),danger);
    }
    private void Fill() { after.RemoveAllViews(); beside.RemoveAllViews(); fill(); }

    private async Task<int> Ask(Action content,string? alternate = null,bool cancel = true)
    {
        if (ui.IsFinishing || ui.IsDestroyed || ui.Token.IsCancellationRequested) return Cancelled;
        fill = content; Fill();
        void Close(object? sender,EventArgs e) => answer.TrySetResult(Cancelled);
        if (alternate != null) sheet.SetNegativeButton(alternate,(_,_) => answer.TrySetResult(Alternate)).SetNeutralButton(ClientText.Get(ClientKey.Cancel),Close);
        else if (cancel) sheet.SetNegativeButton(ClientText.Get(ClientKey.Cancel),Close);
        var dialog = sheet.Dialog; dialog.DismissEvent += Close; dialog.Show();
        using var cancellation = ui.Token.Register(() => answer.TrySetCanceled());
        return await answer.Task;
    }
}
