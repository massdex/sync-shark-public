using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.Runs;

public sealed class ActivityChoicesTests
{
    [Theory]
    [InlineData("Upload", "Upload", "")]
    [InlineData("Download", "Download", "")]
    [InlineData("CreateRemoteFolder", "Folder created", "")]
    [InlineData("CreateLocalFolder", "Folder created", "")]
    [InlineData("MoveRemote", "Rename", "docs/old.txt")]
    [InlineData("RenameCaseLocal", "Rename", "")]
    [InlineData("MoveLocal", "Move", "previous/old.txt")]
    [InlineData("MoveRemote", "Move", "")]
    [InlineData("DeleteRemote", "Delete/Recycle", "")]
    [InlineData("DeleteLocal", "Delete/Recycle", "")]
    [InlineData("Keep", "Keep on this PC", "")]
    [InlineData("Release", "Online-only / free space", "")]
    [InlineData("PlaceOnline", "Online-only / free space", "")]
    public void Operation_matches_exactly_one_choice(string op,string expected,string prior) =>
        AssertOperation(new(RunEventKind.Effect,op,"docs/new.txt",prior,"Remote"),expected);

    [Fact]
    public void Failed_attempt_is_not_success_and_wait_is_not_an_item_failure()
    {
        AssertOperation(new(RunEventKind.Effect,"Upload","file","","Failed"),"Failed");
        AssertOperation(new(RunEventKind.Failed,"Record","file","",""),"Failed");
        AssertOperation(new(RunEventKind.Wait,"","","",""),"Waiting");
    }
    private static void AssertOperation(RunEvent entry,string expected)
    {
        var choices = new ActivityChoices(()=>{});
        Assert.Single(choices.Operations, choice => choice.Label == expected);
        foreach(var choice in choices.Operations) {
            choice.Selected = true;
            Assert.Equal(choice.Label == expected,choices.Matches(entry));
            choice.Selected = false;
        }
    }
    [Theory]
    [InlineData("note.docx","Documents")][InlineData("sheet.xlsx","Spreadsheets")][InlineData("talk.pptx","Presentations")]
    [InlineData("scan.PDF","PDF")][InlineData("photo.png","Images")][InlineData("clip.mkv","Video")]
    [InlineData("song.flac","Audio")][InlineData("package.tar.gz","Archives")][InlineData("settings.JsOn","Code/text")]
    [InlineData("README","Other")][InlineData("item.unknown","Other")]
    public void Groups_use_the_recorded_name_not_a_missing_size(string name,string expected)
    {
        var choices = new ActivityChoices(()=>{});
        var item = new RunEvent(RunEventKind.Effect,"DeleteLocal",name,"","Local");
        Assert.Single(choices.FileTypes, choice => choice.Label == expected);
        Assert.Single(choices.FileTypes, choice => choice.Label == "Folders");
        foreach(var choice in choices.FileTypes) {
            choice.Selected=true; Assert.Equal(choice.Label==expected,choices.Matches(item));
            Assert.Equal(choice.Label==expected,choices.Matches(item with {What="Keep"}));
            Assert.Equal(choice.Label==expected,choices.Matches(item with {Kind=RunEventKind.Failed}));
            Assert.False(choices.Matches(item with {Path=""}));
            Assert.Equal(choice.Label=="Folders",choices.Matches(item with {What="CreateRemoteFolder"}));
            Assert.False(choices.Matches(item with {Kind=RunEventKind.Stage,Path=""})); choice.Selected=false;
        }
    }
    [Fact]
    public void Both_sections_compose_with_search_and_clear_resets_the_dot()
    {
        var host=TestHost.CreateHost(); using var vm=new RunsViewModel(host,new SynchronousDispatcher(),host);
        var f=vm.Choices; var item=new RunEvent(RunEventKind.Effect,"Upload","sample.json","","Remote");
        Assert.False(vm.FilterActive); f.Operations.Single(x=>x.Label=="Upload").Selected=true;
        f.Operations.Single(x=>x.Label=="Download").Selected=true; f.FileTypes.Single(x=>x.Label=="Code/text").Selected=true;
        vm.Search="sample"; Assert.True(vm.FilterActive); Assert.True(f.Matches(item)); Assert.True(f.Matches(item with {What="Download"}));
        Assert.False(f.Matches(item with {What="DeleteRemote"})); Assert.False(f.Matches(item with {Path="sample.pdf"}));
        vm.ClearFilters.Execute(null); Assert.False(vm.FilterActive); Assert.Empty(vm.Search);
        Assert.All(f.FileTypes.Concat(f.Operations),x=>Assert.False(x.Selected)); Assert.True(f.Matches(item with {What="DeleteRemote"}));
    }
}
