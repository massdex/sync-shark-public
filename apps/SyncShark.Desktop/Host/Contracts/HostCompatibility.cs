namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>Whether the connected host can serve this Desktop.</summary>
public enum HostCompatibility
{
    /// <summary>The host can serve the Desktop.</summary>
    Compatible,

    /// <summary>The host cannot serve the Desktop; the status supplies a plain message.</summary>
    Incompatible,
}
