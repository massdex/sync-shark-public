namespace Massdex.SyncShark.Desktop.Host;

/// <summary>Tests the installer's exclusive claim, not the presence of a leftover file.</summary>
internal static class SetupClaim
{
    internal static bool IsHeld(string path)
    {
        try { File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete).Dispose(); }
        catch (IOException ex) when (ex.HResult == unchecked((int)0x80070020)) { return true; } // ERROR_SHARING_VIOLATION
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        return false;
    }
}
