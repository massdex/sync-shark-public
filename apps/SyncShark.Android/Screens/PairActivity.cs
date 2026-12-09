using Android.App;
using Android.Content;
using Android.OS;
using Android.Views;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Hosts one pair draft; Up and Back resolve the same pending edits.</summary>
[Activity]
public sealed class PairActivity : ScreenActivity
{
    private Pair editor;
    private PairBack back;
    private Bundle pending;
    internal static void Open(Context context, string id = null, string appeared = null)
    {
        using var intent = new Intent(context, typeof(PairActivity));
        if (id != null) intent.PutExtra(nameof(PairId.Id), id);
        if (appeared != null) intent.PutExtra(nameof(FolderStateChange.Path), appeared);
        context.StartActivity(intent);
    }

    protected override void OnCreate(Bundle state)
    {
        base.OnCreate(state);
        editor = new Pair(this); pending = state;
        if (System.OperatingSystem.IsAndroidVersionAtLeast(33)) { back = new PairBack(editor.Leave); OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0,back); }
        StartPage(GetString(Resource.String.folder_settings));
        if (state?.GetBoolean("saving") == true) { Message(GetString(Resource.String.editor_interrupted)); return; }
        Run(async () => { await editor.Open(state, Intent.GetStringExtra(nameof(PairId.Id)), state == null ? Intent.GetStringExtra(nameof(FolderStateChange.Path)) : null); pending = null; });
    }

    protected override void OnSaveInstanceState(Bundle state) { base.OnSaveInstanceState(state); if (pending != null) state.PutAll(pending); editor.Store(state); }
    protected override void OnDestroy()
    {
        if (System.OperatingSystem.IsAndroidVersionAtLeast(33) && back != null) OnBackInvokedDispatcher.UnregisterOnBackInvokedCallback(back);
        base.OnDestroy();
    }
    public override void OnBackPressed() => editor.Leave();
    public override bool OnOptionsItemSelected(IMenuItem item)
    {
        if (item.ItemId == global::Android.Resource.Id.Home) { editor.Leave(); return true; }
        if (item.ItemId == 1) { editor.Remove(); return true; }
        return base.OnOptionsItemSelected(item);
    }
    public override bool OnCreateOptionsMenu(IMenu menu)
    {
        if (editor?.CanRemove == true) menu.Add(0, 1, 0, ClientText.Get("Remove"));
        return base.OnCreateOptionsMenu(menu) || menu.Size() != 0;
    }
}
