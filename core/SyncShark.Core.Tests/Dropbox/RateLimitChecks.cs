using SyncShark.Dropbox;
namespace SyncShark.Core.Tests.Dropbox;
internal static class RateLimitChecks
{
    private sealed class Clock : TimeProvider
    {
        public long Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Ticks;
    }
    public static async Task Run()
    {
        var clock = new Clock(); var settings = SettingsParser.Load(); var limiter = new RateLimit(clock, settings);
        var wait = TimeSpan.FromSeconds(7);
        limiter.Pause("a", true, wait, 1);
        Check.Require(limiter.Remaining("a", true) == wait && limiter.Remaining("a", false) == default && limiter.Remaining("b", true) == default, "namespace write scope");
        using var http=new HttpClient(new DropboxProviderChecks.ReplyWire((_,_)=>DropboxProviderChecks.Json("{}")));
        var api=DropboxProviderChecks.BoundApi(http,clock); api.Limiter.Pause("",true,wait,1);
        var observed=PairActivitySlot.Current.Value=new();
        await api.CallJsonAsync(DropboxProtocol.GetMetadata,"{}",default); Check.Require(observed.Wait==null,"Read inherited a write-only floor");
        using(var stop=new CancellationTokenSource()) {
            var pending=new DropboxProvider(api,new Dispatcher(api)).CreateFoldersAsync(["/Pair/Waiting"],stop.Token);
            Check.Require(observed.Wait is {Kind:PairActivityKind.WaitForDropbox,RetryAtUtc:not null,ReadPath:"/Pair/Waiting"},"Actual limited wait was not reported");
            stop.Cancel(); try { await pending; throw new InvalidOperationException("Engine write swallowed cancellation before submission"); } catch(OperationCanceledException) { }
            Check.Require(observed.Wait==null,"Cancelled limiter wait persisted");
        }
        limiter.Pause("b", false, wait, 1); clock.Ticks += wait.Ticks / 2;
        limiter.Pause("a", false, TimeSpan.Zero, 1);
        Check.Require(limiter.Remaining("a", false) == wait / 2 && limiter.Remaining("b", true) == wait / 2, "overlap shortened authorization floor");
        clock.Ticks += wait.Ticks; Check.Require(limiter.Remaining("a", true) == default, "expired floor");
        Check.Require(limiter.Pause("a", false, null, 1) > TimeSpan.Zero, "missing delay must back off");
        var single = new RateLimit(clock, settings with { InitialLimiterLevel = 1 });
        var first = await single.AdmitAsync(default); var next = single.AdmitAsync(default);
        Check.Require(!next.IsCompleted, "second transfer bypassed capacity"); await first.DisposeAsync(); await (await next).DisposeAsync();
        single.TransferFinished(true); Check.Require(single.Level == 2, "successful transfer did not grow capacity");
    }
}
