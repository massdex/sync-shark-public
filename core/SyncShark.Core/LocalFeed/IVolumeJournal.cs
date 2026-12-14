namespace SyncShark.Core.LocalFeed;

internal interface IVolumeJournal
{
    (ulong First,JournalPosition Tail) Retained(string root);
    Task<NtfsUsnPage> ReadAsync(string root,JournalPosition from,JournalPosition? end,int bytes,CancellationToken ct);
}
