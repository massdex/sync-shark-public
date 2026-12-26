using System.Text.Json;

namespace Massdex.SyncShark.Desktop.Tests.Services;

/// <summary>One action on selected files matches every outcome to its item, once, and never sends an unknown one again.</summary>
public sealed class FileJobTests
{
    private readonly List<IFileSelection> sent=[];
    private readonly List<string> linked=[];
    private ApiResult taken=ApiResult.Success;
    private int ended;
    private Func<IFileSelection,Func<ItemOutcome,Task>,Task<ApiResult>> answer=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok));
    private FileJob Job()=>new("method",(request,output,_)=>{sent.Add(request);return answer(request,outcome=>output(JsonSerializer.SerializeToElement(outcome,ApiWire.Json)));},links=>{linked.Add(string.Join("|",links));return taken;},()=>ended++);
    private static string Totals(int done,int failed,int unknown,int cancelled)=>ClientText.Format(ClientKey.FilesActionTotals,"Name",done,failed,unknown,cancelled);

    /// <summary>Five items with five different ends: each is counted as what it is.</summary>
    [Fact] public async Task Every_item_is_counted_once_as_what_it_is(){
        answer=async(_,output)=>{await output(new("a",ApiResult.Ok));await output(new("b",ApiResult.Failed,"denied"));await output(new("c",ApiResult.Cancelled));await output(new("e","surprise"));return new(ApiResult.Partial);};
        var job=Job();int counted=0;job.Counted+=()=>counted++;await job.Run(new ItemLink("account",["a","b","c","d","e"]));
        Assert.Equal(Totals(1,1,2,1),job.Totals("Name"));Assert.Equal(5,counted);Assert.Equal(1,ended);Assert.False(job.Running);
        Assert.Equal(["b: denied","c: cancelled","e: unknown","d: unknown"],job.Problems.Split(Environment.NewLine));
    }

    /// <summary>A path that was selected twice takes one outcome for each entry; an outcome nobody asked for has nothing to send again.</summary>
    [Fact] public async Task A_repeated_path_and_a_foreign_path_keep_their_own_outcome(){
        answer=async(_,output)=>{await output(new("a",ApiResult.Ok));await output(new("a",ApiResult.Failed));await output(new("other",ApiResult.Failed));return new(ApiResult.Partial);};
        var job=Job();await job.Run(new ItemRestore("account",[new("a","1"),new("a","2")]));
        Assert.Equal(Totals(1,2,0,0),job.Totals("Name"));
        answer=async(request,output)=>{await output(new(request.PathAt(0),ApiResult.Ok));return new(ApiResult.Ok);};await job.Run();
        Assert.Equal("2",Assert.Single(Assert.IsType<ItemRestore>(Assert.Single(sent.Skip(1))).Items).Rev);
        Assert.Equal(Totals(2,1,0,0),job.Totals("Name"));Assert.False(job.CanRetry);
    }

    /// <summary>A question before Retry names what Retry sends: a failed item of the selection counts, one from outside it does not.</summary>
    [Fact] public async Task Retryable_is_the_number_of_items_that_retry_sends(){
        answer=async(_,output)=>{await output(new("a",ApiResult.Failed));await output(new("other",ApiResult.Failed));await output(new("b",ApiResult.Cancelled));return new(ApiResult.Partial);};
        var job=Job();await job.Run(new ItemDelete("account",[new("a","id:a"),new("b","id:b"),new("c","id:c")]));
        Assert.Equal(Totals(0,2,1,1),job.Totals("Name"));Assert.Single(job.Retryable);sent.Clear();
        answer=async(request,output)=>{await output(new(request.PathAt(0),ApiResult.Ok));return new(ApiResult.Ok);};
        await job.Run();Assert.Equal("a",Assert.Single(sent).PathAt(0));Assert.Empty(job.Retryable);
    }

    /// <summary>A file below an uploaded folder is not in the selection; Retry names its own destination.</summary>
    [Fact] public async Task A_failed_child_of_an_upload_is_sent_again_to_its_own_destination(){
        answer=async(_,output)=>{await output(new("C:/folder/child",ApiResult.Failed,Destination:"to/child"));await output(new("C:/folder",ApiResult.Ok));return new(ApiResult.Partial);};
        var job=Job();await job.Run(new ItemUpload("account",[new("C:/folder","to","rev")]));answer=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Unknown));await job.Run();
        Assert.Equal(new UploadEntry("C:/folder/child","to/child"),Assert.Single(Assert.IsType<ItemUpload>(sent[1]).Items));
    }

    /// <summary>Another app knows a picked file only by an address. The user reads the name it gets in Dropbox, also when no outcome came for it, and Retry sends the address. A path on the device is shown as it is.</summary>
    [Fact] public async Task An_address_is_shown_as_the_name_of_its_destination_and_is_sent_again(){
        UploadEntry[] items=[new("content://example/1","first/Report.txt"),new("C:/folder/child","to/child"),new("content://example/2","second/Report.txt")];
        answer=async(_,output)=>{await output(new(items[0].Source,ApiResult.Failed,"denied",Destination:items[0].To));await output(new(items[1].Source,ApiResult.Failed,"denied",Destination:items[1].To));return new(ApiResult.NotReady,Reason:"why");};
        var job=Job();await job.Run(new ItemUpload("account",items));
        Assert.Equal(["Report.txt: denied","C:/folder/child: denied","Report.txt: why"],job.Problems.Split(Environment.NewLine));
        Assert.Equal(items,job.Retryable.SelectMany(request=>Assert.IsType<ItemUpload>(request).Items));
    }

    /// <summary>What was delivered before an exception stays; the rest may have happened, so it is unknown and is not sent again.</summary>
    [Fact] public async Task An_exception_after_some_outcomes_leaves_the_rest_unknown(){
        answer=async(_,output)=>{await output(new("a",ApiResult.Ok));throw new InvalidOperationException("broken");};
        var job=Job();await job.Run(new ItemDelete("account",[new("a","id:a"),new("b","id:b")]));
        Assert.Equal(Totals(1,0,1,0),job.Totals("Name"));Assert.Equal("b: broken",job.Problems);Assert.False(job.CanRetry);Assert.Equal(1,ended);
    }

    /// <summary>A link counts as completed only when it was taken. One that was made and not taken has failed, with the reason, and is sent again; the others keep their own outcome. Each run hands over all its links in one call, also a retry with one request for each.</summary>
    [Fact] public async Task Links_that_were_not_taken_have_failed_and_are_sent_again(){
        answer=async(request,output)=>{for(int i=0;i<request.Count;i++)await output(request.PathAt(i)=="c"?new("c",ApiResult.Cancelled):new(request.PathAt(i),ApiResult.Ok,Value:"link "+request.PathAt(i)));return new(ApiResult.Partial);};
        taken=new(ApiResult.Failed,Reason:"refused");
        var job=Job();int counted=0;job.Counted+=()=>counted++;await job.Run(new ItemLink("account",["a","b","c"]));
        Assert.Equal(Totals(0,2,0,1),job.Totals("Name"));Assert.Equal(3,counted);Assert.Equal(["link a|link b"],linked);
        Assert.Equal(["c: cancelled","a: refused","b: refused"],job.Problems.Split(Environment.NewLine));
        await job.Run();Assert.Equal(Totals(0,2,0,1),job.Totals("Name"));
        taken=ApiResult.Success;sent.Clear();await job.Run();
        Assert.Equal(["a","b"],sent.Select(request=>Assert.Single(Assert.IsType<ItemLink>(request).Paths)));
        Assert.Equal(Totals(2,0,0,1),job.Totals("Name"));Assert.Equal("c: cancelled",job.Problems);Assert.False(job.CanRetry);
        Assert.Equal(["link a|link b","link a|link b","link a|link b"],linked);
    }

    /// <summary>An exception before the links were taken leaves the made ones failed and the rest unknown.</summary>
    [Fact] public async Task An_exception_before_the_links_were_taken_fails_only_the_made_ones(){
        answer=async(_,output)=>{await output(new("a",ApiResult.Ok,Value:"link"));throw new InvalidOperationException("broken");};
        var job=Job();await job.Run(new ItemLink("account",["a","b"]));
        Assert.Equal(Totals(0,1,1,0),job.Totals("Name"));Assert.Equal(["a: broken","b: broken"],job.Problems.Split(Environment.NewLine));
        Assert.Equal("a",Assert.Single(job.Retryable).PathAt(0));Assert.Empty(linked);
    }

    /// <summary>A retry whose later request ends with an exception still hands over the links of the earlier ones.</summary>
    [Fact] public async Task An_exception_in_a_retry_keeps_the_links_of_the_other_requests(){
        answer=async(request,output)=>{for(int i=0;i<request.Count;i++)await output(new(request.PathAt(i),ApiResult.Failed,"denied"));return new(ApiResult.Partial);};
        var job=Job();await job.Run(new ItemLink("account",["a","b"]));
        answer=async(request,output)=>{if(request.PathAt(0)=="b")throw new InvalidOperationException("broken");await output(new("a",ApiResult.Ok,Value:"link a"));return new(ApiResult.Ok);};
        await job.Run();
        Assert.Equal(["link a"],linked);Assert.Equal(Totals(1,0,1,0),job.Totals("Name"));Assert.Equal("b: broken",job.Problems);
    }

    /// <summary>A failure of .NET is said in our words beside the file, and its text stays in the log.</summary>
    [Fact] public async Task A_failure_of_NET_is_said_in_our_words(){
        using var log=new FailureLog();answer=(_,_)=>{FailureLog.Fail();return null!;};
        var job=Job();await job.Run(new ItemLink("account",["a"]));
        Assert.Equal("a: "+FailureLog.Shown,job.Problems);Assert.Contains(log.Lines(),line=>line.Contains(FailureLog.Raw));
    }

    /// <summary>Without any outcome, only a reply that means "nothing was done" lets an item fail.</summary>
    [Theory, InlineData(ApiResult.Invalid,1,0), InlineData(ApiResult.Absent,1,0), InlineData(ApiResult.NotReady,1,0), InlineData(ApiResult.Unsupported,1,0), InlineData(ApiResult.NotRunning,1,0), InlineData(ApiResult.NotTrusted,1,0), InlineData(ApiResult.Unavailable,1,0), InlineData(ApiResult.Stale,1,0), InlineData(ApiResult.Unknown,0,1), InlineData(ApiResult.Failed,0,1), InlineData(ApiResult.Cancelled,0,1), InlineData(ApiResult.Ok,0,1)]
    public async Task A_reply_without_outcomes_fails_an_item_only_when_nothing_was_done(string status,int failed,int unknown){
        answer=(_,_)=>Task.FromResult(new ApiResult(status,Reason:"why"));
        var job=Job();await job.Run(new ItemDelete("account",[new("a","id:a")]));
        Assert.Equal(Totals(0,failed,unknown,0),job.Totals("Name"));Assert.Equal("a: why",job.Problems);Assert.Equal(failed==1,job.CanRetry);
    }
}
