using SyncShark.Core.Decide;

namespace SyncShark.Core.Tests.Decide;

internal static class TimeRulesChecks
{
    public static Task Run()
    {
        var t = DecideChecks.Stamp;
        var second = TimeSpan.FromSeconds(1);
        var now = t + second;
        Check.Require(TimeRules.Compare(t, t.AddTicks(1), now) == TimeOrder.Equal, "whole seconds tie");
        Check.Require(TimeRules.Compare(now, t, now) == TimeOrder.LeftNewer, "left newer");
        Check.Require(TimeRules.Compare(t, now, now) == TimeOrder.RightNewer, "right newer");
        Check.Require(TimeRules.Compare(now.AddTicks(1), t, now) == TimeOrder.Unreliable, "future time");
        var epoch = new DateTimeOffset(DateTime.FromFileTimeUtc(0));
        Check.Require(TimeRules.Unreliable(epoch, now) && !TimeRules.Unreliable(epoch.AddTicks(1), now), "file time epoch is exclusive");
        Check.Require(!TimeRules.DefinitelyDeletedLater(t, now, null), "unknown clock");
        var clock = (Offset: second, Uncertainty: second);
        var edge = t + clock.Offset + clock.Uncertainty;
        Check.Require(!TimeRules.DefinitelyDeletedLater(t, edge, clock), "uncertainty interval includes endpoint");
        Check.Require(TimeRules.DefinitelyDeletedLater(t, edge.AddTicks(1), clock), "strictly beyond interval");
        return Task.CompletedTask;
    }
}
