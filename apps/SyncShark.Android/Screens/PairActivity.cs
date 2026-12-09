using System.Collections.Generic;
using System.Linq;
using Android.App;
using Android.OS;
using Android.Content;
using Android.Content.PM;
using Android.Views;
using SyncShark.Core.Contracts;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

/// <summary>Hosts the add or edit form, identified by the committed pair rather than a copied snapshot.</summary>
[Activity(Exported = false, Theme = "@style/ShellTheme", Label = "@string/folder_settings", WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.KeyboardHidden)]
public sealed class PairActivity : ScreenActivity
{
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
        var editor = new Pair(this);
        if (Intent.GetStringExtra(nameof(PairId.Id)) is not {} id) { editor.ShowPair(null); return; }
        StartPage(GetString(Resource.String.folder_settings));
        Run(async () => {
            var pair = ScreenHost.Value<PairInfo>(await Host.Call(ScreenHost.Method(CommandKeys.PairsExclusions), new PairId(id)));
            if (IsFinishing || IsDestroyed) return;
            editor.ShowPair(pair);
            if (Intent.GetStringExtra(nameof(FolderStateChange.Path)) is not {} path) return;
            var preview = await editor.Preview(id, new FolderStateChange(path));
            if (IsFinishing || IsDestroyed) return;
            var row = preview.Rows.Single();
            if (row.Appeared) editor.EditFolder(pair, row, new Dictionary<string, FolderStateChange>(PathNames.Comparer), FolderStateChange.Synced);
        });
    }
}
