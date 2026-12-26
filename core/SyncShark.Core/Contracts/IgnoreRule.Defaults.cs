namespace SyncShark.Core.Contracts;

public sealed partial record IgnoreRule
{
    /// <summary>The rules a new pair starts with; the user can remove each of them.</summary>
    public static IReadOnlyList<IgnoreRule> Defaults { get; } = Normalize(Parse(SettingsParser.Load().DefaultIgnoreRules));
}
