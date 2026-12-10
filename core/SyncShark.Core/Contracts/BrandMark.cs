namespace SyncShark.Core.Contracts;

/// <summary>Filled fin and wave outlines on the shared 100 by 100 brand canvas.</summary>
public static class BrandMark
{
    public static string FinPath => Text.Get(TextKey.FinPath);
    public const string WavePath = "M13 85C39 73 63 76 88 85C62 83 42 91 13 91Z";
}
