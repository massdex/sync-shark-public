using System.Globalization;
using SyncShark.Core.Store;

namespace SyncShark.Host;

public sealed class Status
{
    public static async Task<string> Line(PairDef pair, DateTimeOffset? end, IPairStore pairs, CancellationToken ct)
    {
        long count = 0;
        await foreach (var _ in pairs.NoticesAsync(pair.Id, ct)) count++;
        return Text.Get(end.HasValue ? TextKey.ResultStatusLine : TextKey.ResultStatusLineNever,
            (TextArg.Pair, pair.Id), (TextArg.Name, pair.Name), (TextArg.Finished, end?.ToString("O", CultureInfo.InvariantCulture) ?? ""),
            (TextArg.Count, count.ToString(CultureInfo.InvariantCulture)));
    }
}
