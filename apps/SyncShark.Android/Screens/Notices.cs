using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Android.App;
using Android.Widget;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>The Main overlay displays one pair's current filter, using the host's reason and part counts.</summary>
internal sealed class Notices(ScreenActivity ui)
{
    internal readonly NoticeFilter filter = new();
    internal PairInfo pair;
    internal bool hidden;
    internal string search;
    internal bool working;
    internal AlertDialog overlay;
    private LinearLayout body;
    private IReadOnlyList<PairInfo> availablePairs;
    internal string Id => pair.Definition.Id;
    internal static string T(ClientKey key) => ClientText.Get(key);
    internal async Task Show()
    {

        body = new LinearLayout(ui) { Orientation = Orientation.Vertical };
        overlay = new AlertDialog.Builder(ui).SetTitle(Resource.String.notices).SetView(body)
            .SetNegativeButton(Resource.String.close, (_, _) => { }).Show();
        var pairs = ui.Snapshot.Items;
        if (pairs == null) {
            ui.Label(T(ClientKey.LoadingRows), body);
            try { pairs = await ui.Host.Rows<PairInfo>(ScreenHost.Method(SyncShark.Cli.Shared.CommandKeys.PairsList), after => new PageFrom(after)); }
            catch (Exception e) when (e is System.ComponentModel.WarningException or System.Text.Json.JsonException or InvalidOperationException or System.IO.IOException) {
                if (overlay.IsShowing) { body.RemoveAllViews(); ui.Label(T(ClientKey.NoticeUnreadable),body); }
                return;
            }
        }
        if (!overlay.IsShowing) return;
        availablePairs = pairs;
        pair = pairs.FirstOrDefault(p => p.Notices > 0) ?? pairs.FirstOrDefault();
        if (pair != null) await Load();
        else { body.RemoveAllViews(); ui.Label(T(ClientKey.EmptyNotices),body); }
    }

    private void Button(string text, Action tap) {
        var button = new Button(ui) { Text = text }; body.AddView(button); button.Click += (_, _) => { if (!working) tap(); };
    }
    internal void Choose(string title, string[] labels, Action<int> chosen) => new AlertDialog.Builder(ui).SetTitle(title)
        .SetItems(labels, (_, e) => chosen(e.Which)).SetNegativeButton(Resource.String.cancel, (_, _) => { }).Show();
    private void Refresh() => ui.Run(() => Load());
    internal Task<List<ItemInfo>> All(ItemList query) => ui.Host.Rows<ItemInfo>(ScreenHost.Method(nameof(ItemList)), after => query with { After = after });

    internal async Task Load(string after = null, string result = null)
    {
        try { await Read(after,result); }
        catch (Exception e) when (e is System.ComponentModel.WarningException or System.Text.Json.JsonException or InvalidOperationException or System.IO.IOException) {
            if (!overlay.IsShowing) return;
            body.RemoveAllViews(); ui.Label(e is System.ComponentModel.WarningException ? e.Message : T(ClientKey.NoticeUnreadable),body); Button(ui.GetString(Resource.String.refresh),Refresh);
        }
    }
    private async Task Read(string after, string result)
    {
        if (!overlay.IsShowing) return;
        body.RemoveAllViews(); body.AddView(new ProgressBar(ui));
        var reasons = await All(NoticeFilter.Summary(Id, hidden, search));
        var parts = filter.ReadsCharacters ? await All(NoticeFilter.CharacterSummary(Id, hidden, search)) : [];
        var rows = ScreenHost.Value<Page<ItemInfo>>(await ui.Host.Call(ScreenHost.Method(nameof(ItemList)), filter.Page(Id, hidden, after, search)));
        if (!overlay.IsShowing) return;
        filter.Show([.. reasons], NoticeFilter.WindowsParts(parts));
        body.RemoveAllViews();
        if (result != null) ui.Label(result, body);
        Button(pair.Definition.Name + ui.GetString(Resource.String.row_separator) + T(hidden ? ClientKey.IgnoredRows : ClientKey.NoticeShowCurrent), () => {
            var pairs = (ui.Snapshot.Items ?? availablePairs).ToArray();
            Choose(T(ClientKey.Notices), [.. pairs.Select(p => p.Definition.Name), T(hidden ? ClientKey.NoticeShowCurrent : ClientKey.IgnoredRows)], i => {
                if (i == pairs.Length) hidden = !hidden; else pair = pairs[i]; filter.Clear(); Refresh();
            });
        });
        Button(T(ClientKey.ActivityFilters), Filters);
        var menu = new NoticeActions(ui,this); var actions = menu.Offered(null);
        if (actions.Length != 0) Button(string.Format(ui.GetString(Resource.String.bulk_actions), NoticeOffer.Count(filter.Scope)), () => menu.Menu(null, actions));
        if (rows.Next is {} next) Button(T(ClientKey.NoticeNextPage), () => ui.Run(() => Load(next)));
        if (rows.Items.Count == 0) ui.Label(T(ClientKey.EmptyNotices), body);
        var list = new ListView(ui); body.AddView(list);
        list.Adapter = new ArrayAdapter<string>(ui, global::Android.Resource.Layout.SimpleListItem1,
            rows.Items.Select(n => string.Format(ui.GetString(Resource.String.notice_row), pair.Definition.Name, n.Path, n.Text)).ToArray());
        list.ItemClick += (_, e) => { if (working) return; var item = rows.Items[e.Position]; menu.Menu(item, menu.Offered(item)); };
    }

    private void Filters() => Choose(T(ClientKey.ActivityFilters), [T(ClientKey.NoticeReason), .. filter.Characters.Count == 0 ? Array.Empty<string>() : new[]{T(ClientKey.NoticeCharacter)}, T(ClientKey.NoticeSearch), T(ClientKey.ClearFilters)], i => {
        var character = i == 1 && filter.Characters.Count != 0;
        if (i == 0 || character) {
            var options = character ? filter.Characters : filter.Reasons;
            Choose(T(character ? ClientKey.NoticeCharacter : ClientKey.NoticeReason), [ui.GetString(Resource.String.all_choices), .. options.Select(r => character ? NoticeFilter.PartLabel(r) : NoticeFilter.ReasonLabel(r,ui.GetString(Resource.String.editor_phone),ui.GetString(Resource.String.editor_bin)))], n => {
                var code = n == 0 ? null : options[n-1].Code;
                if (character) filter.ChoosePart(code); else filter.ChooseReason(code); Refresh();
            });
        } else if (i == (filter.Characters.Count == 0 ? 1 : 2)) {
            var input = new EditText(ui) { Text = search, Hint = T(ClientKey.NoticeSearch) }; input.SetSingleLine(true);
            new AlertDialog.Builder(ui).SetTitle(T(ClientKey.NoticeSearch)).SetView(input).SetNegativeButton(Resource.String.cancel, (_, _) => { })
                .SetPositiveButton(T(ClientKey.NoticeSearch), (_, _) => { search = input.Text; Refresh(); }).Show();
        } else { search = null; hidden = false; filter.Clear(); Refresh(); }
    });
}
