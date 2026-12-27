namespace SyncShark.Core.Contracts;

public sealed partial record IgnoreRule
{
    /// <summary>The rules a new pair starts with; the user can remove each of them.</summary>
    public static IReadOnlyList<IgnoreRule> Defaults { get; } = Normalize(Parse(SettingsParser.Load().DefaultIgnoreRules));
    /// <summary>Every pair ignores the Dropbox folder that holds device history, including at its roots. Translating the name would protect a different folder. No pair stores this rule and no user can remove it.</summary>
    public static IgnoreRule Reserved { get; } = new(KindName.FolderName, "Sync Shark Activity");
}
