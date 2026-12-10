namespace SyncShark.Core.Contracts;

/// <summary>Local storage for the per-open image; a retained image stays readable after an unconfirmed save.</summary>
public interface IDriveImages
{
    string NewDirectory(IEnumerable<string> pairRoots);
    string CreateEmpty(string directory);
    FileStream OpenWrite(string path);
    void SetWriteTime(string path, DateTime utc);
    void Release(string? image, string? directory);
}
