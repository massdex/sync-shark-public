namespace SyncShark.Core.Act;

/// <summary>Recycles a pair's abandoned download stages; the device answers whether each one may be moved now.</summary>
public static class StageSweep
{
    /// <summary>Moves this pair's own stages in the pair root to the bin through <paramref name="local"/>; leaves every other file,
    /// and any stage the device may not move now or cannot keep in the bin.</summary>
    public static async Task RecycleAsync(ILocalFiles local, PairDef pair, CancellationToken ct, ILog? log = null)
    {
        if (pair.Roots == null || StageNames.Pattern(pair.Id) is not {} pattern) return;
        try
        {
            foreach (var path in Directory.EnumerateFiles(pair.LocalRoot, pattern, SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(path);
                if (!StageNames.IsStage(name, pair.Id)) continue;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    // Read checks the bound root before the device question touches the file.
                    if (local.Read(pair, name) is not {} expected || expected.IsFolder || expected.Size < 0 || LocalFacts.IsPointer(expected)) continue;
                    if (!local.MayMoveStage(pair, name)) continue;
                    await local.Recycle(pair, name, expected, ct);
                    log.Result(nameof(RecycleAsync), nameof(Outcome.Done), name, pair.Id);
                }
                catch (Exception e) when (LocalErrors.IsFileFailure(e) || e is ChangedUnderneathException or ItemFailedException or InsufficientSpaceException or System.Runtime.InteropServices.COMException) { log.Result(nameof(RecycleAsync), e.GetType().Name, name, pair.Id); } // Busy, replaced, not recyclable or no room to keep it: leave it in place.
            }
        }
        catch (Exception e) when (e is ChangedUnderneathException || LocalErrors.IsFileFailure(e)) { } // Missing or inaccessible root.
    }
}
