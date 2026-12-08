namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>The two readable views of a run's lines.</summary>
public enum RunLineDetail
{
    /// <summary>Readable lines without per-file effect lines.</summary>
    Simple,

    /// <summary>Readable lines including per-file effect lines.</summary>
    Detailed,
}
