namespace Massdex.SyncShark.Desktop.Services;

/// <summary>How to handle an unsaved rules draft before leaving its editor.</summary>
public enum DraftChoice {
    /// <summary>Apply the pending rule edits before continuing.</summary>
    Save,
    /// <summary>Leave the stored rules unchanged and abandon the draft.</summary>
    Discard,
    /// <summary>Stay in the editor with its draft intact.</summary>
    Cancel }
