namespace Massdex.SyncShark.Engine;

/// <summary>The connection's retained sign-in was definitely refused: the pair's one account notice, never an item's. No item
/// handler catches it; the host saves it once and keeps its retry, so the pair resumes on its own after the user signs in again.</summary>
public sealed class SignInRequiredException() : Exception(Text.Get(TextKey.SignInReturnRetry));
