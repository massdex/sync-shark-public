using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Android.Tests;

/// <summary>Observes the real host startup after membership creation, before StartAsync returns.</summary>
internal sealed class StartupFiles(ILocalFiles files, Func<Task> atTrim) : PortableNames(files), ILocalFiles
{
    public new async Task TrimBinAsync(IEnumerable<string> pairRoots, TimeProvider clock, CancellationToken ct)
    {
        await base.TrimBinAsync(pairRoots, clock, ct);
        await atTrim();
    }
}
