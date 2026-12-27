using System;
using System.Linq;
using Android.Views;
using Android.Widget;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Folder state and first-sync choices shared by the pair editor and its questions.</summary>
internal static class PairChoices
{
    internal const float Unavailable = 0.55f; // A choice that cannot be made, as in the approved drawing.

    // A state inherited from above need not be offered here. Like a dash it has a plan, but no selected option.
    internal static void FolderChoice(ScreenActivity ui,LinearLayout form,FolderStateOutcome row,PairDef pair,FolderListings listings,
        FolderDraft ticks,string planned,Action<string> choose,bool showPlan = false)
    {
        var states = FolderDraft.Choices(row,pair,listings).ToArray();
        bool mixed = ticks.Tick(row.Path,global::SyncShark.Cli.Shared.OptionKeys.LocalValue,row.Appeared) == null;
        int selected = mixed ? -1 : Array.IndexOf(states,planned);
        var dash = mixed ? ui.Label(ClientText.Get(ClientKey.FolderPartlyTicked),form) : null;
        var plan = showPlan && selected < 0 ? ui.Label(FolderChangeText.StateName(planned,DeviceWords.Device),form) : null;
        var picker = new EditorChoice(ui,form,ui.GetString(Resource.String.folder_state),
            states.Select(state => FolderChangeText.StateName(state,DeviceWords.Device)).ToArray(),selected < 0 ? null : selected);
        picker.Changed += () => {
            if (picker.Index == selected) return;
            if (dash != null) dash.Visibility = ViewStates.Gone;
            if (plan != null) plan.Visibility = ViewStates.Gone;
            selected = picker.Index;
            choose(states[selected]);
        };
    }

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
}
