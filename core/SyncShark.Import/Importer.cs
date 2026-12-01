using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SyncShark.Core.Store;

namespace SyncShark.Import;

public static class Importer
{
    private const int SourceVersion = 18;
    public static string SourceFile => $"state-v{SourceVersion}.db";

    // One import validates the source and commits its pairs before publication.
    public static async Task RunAsync(string oldStorePath, IBaseStore target, CancellationToken ct)
    {
        try
        {
            using var source = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = oldStorePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            await source.OpenAsync(ct);
            using var version = Command(source, SqlKey.Version);
            var actual = (long)(await version.ExecuteScalarAsync(ct))!;
            if (actual != SourceVersion) throw new InvalidDataException(Text.Get(TextKey.ImportUnexpectedSchema, (TextArg.First, SourceVersion.ToString()), (TextArg.Second, actual.ToString())));
            using var pairs = Command(source, SqlKey.ImportPairs);
            using var p = await pairs.ExecuteReaderAsync(ct);
            while (await p.ReadAsync(ct))
            {
                ct.ThrowIfCancellationRequested();
                var key = p.GetInt64(0);
                var legs = new List<Exclusion>();
                using (var keep = Command(source, SqlKey.ImportKeep, key))
                using (var flags = await keep.ExecuteReaderAsync(ct))
                    while (await flags.ReadAsync(ct)) OldEncoding.AddKeep(flags, legs);
                var pair = OldEncoding.Pair(p.GetString(1), p.GetString(2), p.GetInt64(3) != 0, legs);
                long skipped = 0;
                await target.ImportAsync(pair, Rows(ct), ct);
                if (skipped != 0) Console.Error.WriteLine(Text.Get(TextKey.ImportSkippedRows, (TextArg.Pair, pair.Id), (TextArg.Operation, nameof(SqlKey.ImportRows)), (TextArg.Count, skipped.ToString())));

                async IAsyncEnumerable<ItemRow> Rows([EnumeratorCancellation] CancellationToken token)
                {
                    using var rows = Command(source, SqlKey.ImportRows, key);
                    using var r = await rows.ExecuteReaderAsync(token);
                    while (await r.ReadAsync(token))
                    {
                        token.ThrowIfCancellationRequested();
                        if (!r.IsDBNull(2)) { skipped++; continue; }
                        yield return OldEncoding.Row(r);
                    }
                }
            }
        }
        catch (Exception e) when (e is SqliteException or JsonException or FormatException or InvalidCastException or InvalidOperationException or OverflowException)
        {
            throw new InvalidDataException(e.Message, e);
        }
    }

    private static SqliteCommand Command(SqliteConnection source, SqlKey key, long? pair = null)
    {
        var cmd = source.CreateCommand();
        cmd.CommandText = Sql.Get(key);
        if (pair.HasValue) cmd.Parameters.AddWithValue("$p", pair.Value);
        return cmd;
    }
}
