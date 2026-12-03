namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>One ignore rule of the four kinds.</summary>
public sealed record IgnoreRule(IgnoreRuleKind Kind, string Value);
