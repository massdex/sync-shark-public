using Android.App;
using Android.Widget;
using Google.Android.Material.Tabs;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using Id = global::Android.Resource.Id;
using static SyncShark.Android.Tests.FolderSettingsTests;

namespace SyncShark.Android.Tests;

/// <summary>Drives the global editor and its pair view against the same isolated host.</summary>
internal static class IgnoreActivityTests
{
    internal static async Task Run(Instrumentation runner,Main main,TestHost fixture,string id)
    {
        var original=fixture.Store.AppSettings.Ignores.ToArray();
        var own=fixture.Definition(id).Rules.Ignores.ToArray();
        var typed=new IgnoreRule(IgnoreRule.KindName.FolderName,"typed");
        var other=typed with {Value="elsewhere"};
        var staged=typed with {Value="staged"};
        IgnoreActivity page=null!;
        PairActivity? pair=null;
        async Task Open() {
            await UiWait.Rendered(runner,main,()=>InlineTreeTests.Row(main.Page,ClientText.Get(ClientKey.RulesLabel))!=null);
            page=await UiWait.Opened<IgnoreActivity>(runner,()=>InlineTreeTests.Row(main.Page,ClientText.Get(ClientKey.RulesLabel))!.PerformClick());
            await UiWait.Rendered(runner,page,()=>page.Title==ClientText.Get(ClientKey.GlobalRulesLabel) && Field()!=null);
        }
        EditText Field()=>page.FindViewById<EditText>(Resource.Id.editor_input)!;
        try {
            await fixture.Call("host.setSettings",new HostSettings(Ignores:[]));
            runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_settings);
            await Open();
            runner.RunOnMainSync(()=>{
                Field().Text="bad/path";
                MainAction(page).PerformClick();
                Check.Require(Field().Text=="bad/path" && Field().Error==global::SyncShark.Core.Contracts.Text.Get(TextKey.InvalidIgnoreValue),"Refusal lost the name or reason");
                Field().Text=staged.Value;
                AddTyped(page);
                Field().Text=typed.Value;
                page.LeaveTask();
            });
            await Answer(runner,page,ClientKey.UnsavedRules,Id.Button3);
            await UiWait.Rendered(runner,page,()=>page.HasWindowFocus && Field().Text==typed.Value);
            await fixture.Call("host.setSettings",new HostSettings(Ignores:[other]));
            page=await UiWait.Opened<IgnoreActivity>(runner,page.Recreate);
            await UiWait.Rendered(runner,page,()=>Field()?.Text==typed.Value && MainAction(page).Enabled);
            runner.RunOnMainSync(()=>{
                Check.Require(RulesOnPage(page)==IgnoreRule.Format(staged),"Rebuilding lost the draft");
                MainAction(page).PerformClick();
            });
            await UiWait.Rendered(runner,page,()=>Question() is {} prompt && prompt.Contains(ClientText.Get(ClientKey.RemoveGlobalRulesHint)) &&
                prompt.Contains(ClientText.Format(ClientKey.HomeLine,ClientText.Get(ClientKey.FolderName),other.Value)));
            await Answer(runner,page,ClientKey.RemoveIgnoreRule,Id.Button2);
            await UiWait.Rendered(runner,page,()=>page.HasWindowFocus && MainAction(page).Enabled);
            Check.Require(fixture.Store.AppSettings.Ignores.SequenceEqual([other]),"Cancel replaced the current rules");
            runner.RunOnMainSync(()=>MainAction(page).PerformClick());
            await Answer(runner,page,ClientKey.RemoveIgnoreRule,Id.Button1);
            await UiWait.Rendered(runner,main,()=>main.HasWindowFocus);
            Check.Require(fixture.Store.AppSettings.Ignores.SequenceEqual([staged,typed]),"Rebuilt Save lost the draft or typed rule");

            // Without a rebuild the host merges an independent edit against the list we opened.
            await fixture.Call("host.setSettings",new HostSettings(Ignores:[staged]));
            await Open();
            runner.RunOnMainSync(()=>Field().Text=typed.Value);
            await fixture.Call("host.setSettings",new HostSettings(Ignores:[other,staged]));
            runner.RunOnMainSync(()=>MainAction(page).PerformClick());
            await UiWait.Rendered(runner,main,()=>main.HasWindowFocus);
            Check.Require(fixture.Store.AppSettings.Ignores.SequenceEqual([other,staged,typed]),"Save lost the other edit or the typed name");
            await Open();
            runner.RunOnMainSync(()=>{
                Check.Require(RulesOnPage(page)==string.Join(';',IgnoreRule.Format(other),IgnoreRule.Format(staged),IgnoreRule.Format(typed)),"Reopening lost a rule");
                ListRow.Trailing(InlineTreeTests.Row(page.Page,other.Value)!).GetChildAt(0)!.PerformClick();
                MainAction(page).PerformClick();
            });
            await UiWait.Rendered(runner,page,()=>Question() is {} text && text.Contains(ClientText.Get(ClientKey.RemoveGlobalRulesHint)) &&
                text.Contains(ClientText.Format(ClientKey.HomeLine,ClientText.Get(ClientKey.FolderName),other.Value)));
            await Answer(runner,page,ClientKey.RemoveIgnoreRule,Id.Button2);
            await UiWait.Rendered(runner,page,()=>page.HasWindowFocus && MainAction(page).Enabled);
            Check.Require(fixture.Store.AppSettings.Ignores.SequenceEqual([other,staged,typed]),"Cancel saved a removal");
            runner.RunOnMainSync(page.LeaveTask);
            await Answer(runner,page,ClientKey.UnsavedRules,Id.Button2);
            await UiWait.Rendered(runner,main,()=>main.HasWindowFocus);
            await fixture.Call("pair.update",new PairUpdate(id,[other]));
            pair=await UiWait.Opened<PairActivity>(runner,()=>PairActivity.Open(main,id));
            await Inherited(runner,pair,fixture,id,typed,other);
        } finally {
            runner.RunOnMainSync(()=>{
                if (page is {IsDestroyed:false,IsFinishing:false}) page.Finish();
                if (pair is {IsDestroyed:false,IsFinishing:false}) pair.Finish();
            });
            await fixture.Call("host.setSettings",new HostSettings(Ignores:original));
            await fixture.Call("pair.update",new PairUpdate(id,own));
            runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_pairs);
        }
    }

    private static async Task Inherited(Instrumentation runner,PairActivity pair,TestHost fixture,string id,IgnoreRule typed,IgnoreRule other)
    {
        await UiWait.Rendered(runner,pair,()=>pair.FindViewById(Resource.Id.editor_tabs)?.IsShown==true);
        runner.RunOnMainSync(()=>pair.FindViewById<TabLayout>(Resource.Id.editor_tabs)!.GetTabAt(1)!.Select());
        var kind=ClientText.Get(ClientKey.FolderName);
        await UiWait.Rendered(runner,pair,()=>InlineTreeTests.Row(pair.Page,kind)?.FindViewById<TextView>(Resource.Id.row_detail)?.Text=="staged, typed");
        runner.RunOnMainSync(()=>{
            Check.Require(InlineTreeTests.Row(pair.Page,other.Value)?.FindViewById<TextView>(Resource.Id.row_detail)?.Text==ClientText.Format(ClientKey.AlsoInSettings,kind) &&
                RulesOnPage(pair)==IgnoreRule.Format(other),"The pair does not identify the rule in both lists");
            pair.FindViewById<EditText>(Resource.Id.editor_input)!.Text="local";
        });
        var global=await UiWait.Opened<IgnoreActivity>(runner,()=>InlineTreeTests.Row(pair.Page,ClientText.Get(ClientKey.EditInSettings))!.PerformClick());
        try {
            await UiWait.Rendered(runner,global,()=>global.FindViewById(Resource.Id.editor_input)!=null);
            runner.RunOnMainSync(()=>{
                global.FindViewById<EditText>(Resource.Id.editor_input)!.Text="added";
                MainAction(global).PerformClick();
            });
            await UiWait.Rendered(runner,pair,()=>pair.HasWindowFocus && InlineTreeTests.Row(pair.Page,kind)?.FindViewById<TextView>(Resource.Id.row_detail)?.Text=="added, staged, typed");
            runner.RunOnMainSync(()=>{
                Check.Require(pair.FindViewById<EditText>(Resource.Id.editor_input)!.Text=="local","Returning from Settings lost the pair draft");
                MainAction(pair).PerformClick();
            });
            await UiWait.Rendered(runner,pair,()=>pair.IsFinishing || pair.IsDestroyed);
            Check.Require(fixture.Definition(id).Rules.Ignores.SequenceEqual([other,typed with {Value="local"}]),"The pair stored an inherited rule");
        } finally { runner.RunOnMainSync(()=>{ if (!global.IsDestroyed && !global.IsFinishing) global.Finish(); }); }
    }
}
