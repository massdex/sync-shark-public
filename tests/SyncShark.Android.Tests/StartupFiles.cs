using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Android.Tests;

/// <summary>Observes the real host startup after membership creation, before StartAsync returns.</summary>
internal sealed class StartupFiles(ILocalFiles files, Func<Task> atTrim) : PortableNames(files), ILocalFiles
{
    public new async Task<IReadOnlySet<string>> TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, int days, CancellationToken ct)
    {
        var entries = await base.TrimBinAsync(pairRoots, clock, days, ct);
        await atTrim();
        return entries;
    }
}
