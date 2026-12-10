namespace SyncShark.Core.Contracts;

/// <summary>A Windows volume letter and label for one account connection.</summary>
public sealed record DrivePreference(char Letter, string Title)
{
    public DrivePreference Validate()
    {
        if (!char.IsAsciiLetter(Letter) || string.IsNullOrWhiteSpace(Title) || Title.Length > 32 ||
            Title.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Choose one drive letter and a valid Windows volume label (1-32 characters).");
        return this with { Letter = char.ToUpperInvariant(Letter) };
    }
}
