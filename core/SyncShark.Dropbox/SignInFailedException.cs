namespace SyncShark.Dropbox;

/// <summary>A sign-in attempt ended without a grant; <see cref="Cause"/> is the display-safe text
/// key that says why.</summary>
public sealed class SignInFailedException(TextKey cause, Exception? inner = null)
    : Exception(Text.Get(cause), inner)
{
    /// <summary>The text key shown to the person and returned as the refusal.</summary>
    public TextKey Cause { get; } = cause;
}
