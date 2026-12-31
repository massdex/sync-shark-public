using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Android.App;
using Android.OS;
using Android.Views;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Edits the one list of rules that every pair inherits.</summary>
[Activity(Theme = "@style/ShellTheme", Exported = false)]
public sealed class IgnoreActivity : ScreenActivity
{
    private IgnoreEditor? editor;
    internal static void Open(ScreenActivity ui) => ui.StartActivity(new global::Android.Content.Intent(ui,typeof(IgnoreActivity)));
    internal override bool SelectPeer(int id) => false;
    /// <summary>Reopen an unsaved draft against its original list, not a concurrent edit.</summary>
    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        Navigation.Visibility = ViewStates.Gone;
        Back.Enabled = true;
        StartPage(ClientText.Get(ClientKey.GlobalRulesLabel));
        int gap = Resources!.GetDimensionPixelSize(Resource.Dimension.shell_gutter);
        Page.SetPadding(gap, gap, gap, gap);
        Load();
        void Load() => Run(async () => {
            Page.RemoveAllViews();
            Message(ClientText.Get(ClientKey.LoadingRows));
            try {
                var opened = state?.GetString(nameof(IgnoreEditor.Baseline)) is {} original
                    ? JsonSerializer.Deserialize<IgnoreRule[]>(original)! : await IgnoreEditor.Read(this);
                if (IsDestroyed || IsFinishing) return;
                editor = new(this);
                editor.Open(opened,state);
            } catch (System.Exception e) when (InlineFolderLoad.Expected(e)) {
                if (!IsDestroyed && !IsFinishing) Page.AddView(InlineFolderLoad.Failed(this,LogFiles.Report(nameof(IgnoreEditor.Read),e),Load));
                return;
            } finally { if (!IsDestroyed) Message(null); }
            editor.Show(new(this,Page),false,Bar,ClientKey.RulesLabel);
            Bar();
        });
    }
    /// <summary>Keep the edits and the list against which the host will merge them.</summary>
    protected override void OnSaveInstanceState(Bundle state)
    {
        base.OnSaveInstanceState(state);
        editor?.Store(state);
        if (editor?.Edited == true) state.PutString(nameof(IgnoreEditor.Baseline),JsonSerializer.Serialize(editor.Baseline));
    }
    private void Bar() => Actions((ClientText.Get(ClientKey.Save),()=>Run(Save),true,editor!.Edited));
    internal override void LeaveTask() => Run(async () => {
        if (editor?.Edited != true) { Finish(); return; }
        var answer = await PairQuestions.Unsaved(this,ClientText.Get(ClientKey.SaveRulesPrompt));
        if (answer == PairQuestions.Alternate) Finish();
        else if (answer == PairQuestions.Accepted) await Save();
    });
    private async Task Save()
    {
        IgnoreRule[] staged;
        try { staged = editor!.Staged(); }
        catch (InvalidDataException error) { editor!.Field!.Error = error.Message; return; }
        if (!await editor!.Confirm(staged) || IsDestroyed || IsFinishing) return;
        if (PairDraft.IgnoreEdit("",editor!.Baseline,staged) is {} edit) {
            var wait = PairQuestions.Wait(this,ClientText.Get(ClientKey.Working));
            try { await Host.Call(ScreenHost.Method(CommandKeys.SettingsTheme),new HostSettings(Ignores:edit.Ignores,OriginalIgnores:edit.OriginalIgnores)); }
            finally { if (!IsDestroyed) wait.Dismiss(); }
        }
        if (!IsDestroyed) Finish();
    }
}
