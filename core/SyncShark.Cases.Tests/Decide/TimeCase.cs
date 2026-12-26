namespace SyncShark.Cases.Tests.Decide;

/// <summary>One example of a time rule: the rule's name and named arguments, the call itself and the answer it must give.</summary>
public sealed record TimeCase(string Id, string Rule, IReadOnlyList<(string Name, object? Value)> Arguments, Func<object> Answer, object Expected);
