namespace SyncShark.Core.Contracts;

/// <summary>A Windows volume letter and label for one account connection.</summary>
public sealed record DrivePreference(char Letter, string Title)
{
    /// <summary>The stable per-account WinFsp network prefix, independent of drive letter and display title.</summary>
    public static string NetworkPrefix(string account) => @"\SyncShark\" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(account)));
    // Win32 SetVolumeLabelW: NTFS volume labels are limited to 32 characters.
    private const int NtfsVolumeLabelLength = 32;
    /// <summary>Validates the volume label and returns the drive letter in uppercase.</summary>
    public DrivePreference Validate()
    {
        if (!char.IsAsciiLetter(Letter) || string.IsNullOrWhiteSpace(Title) || Title.Length > NtfsVolumeLabelLength ||
            Title.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException(Text.Get(TextKey.DriveInvalidLabel,(TextArg.Count,NtfsVolumeLabelLength.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        return this with { Letter = char.ToUpperInvariant(Letter) };
    }
}
