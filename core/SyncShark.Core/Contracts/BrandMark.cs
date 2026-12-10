namespace SyncShark.Core.Contracts;

/// <summary>Filled fin and wave outlines on the shared 100 by 100 brand canvas.</summary>
public static class BrandMark
{
    public static string FinPath => Text.Get(TextKey.FinPath);
    public static string WavePath => Text.Get(TextKey.WavePath);
}
