namespace SyncShark.Core.Contracts;

/// <summary>The saved local volume and folder identity and the matching remote folder and namespace.</summary>
public sealed record RootIds(long VolumeSerial, string LocalRootFileId, string RemoteRootId, string RemoteNamespaceId)
{
    /// <summary>Android's primary shared volume. The sign bit separates it from legacy Linux device numbers.</summary>
    public const long AndroidPrimary = long.MinValue;
}
