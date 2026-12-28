namespace SyncShark.Core.Tests;

/// <summary>What one run of the checks was asked for: repository, command inventory, seed, and one named check or one part of the registry.</summary>
public sealed record CheckArguments(string Root, string Inventory, int? Seed, string? CheckName, (int Number, int Count)? Part)
{
    public static CheckArguments Parse(string[] args)
    {
        if (args.Length < 2 || !Directory.Exists(args[0]) || !File.Exists(args[1])) throw new ArgumentException("Expected repository root and command inventory.");
        int? seed = null; string? checkName = null; (int Number, int Count)? part = null;
        for (int i = 2; i < args.Length; i++) {
            if (args[i] == "--seed" && seed is null && ++i < args.Length && int.TryParse(args[i], out var number)) seed = number;
            else if (args[i] == "--check" && checkName == null && ++i < args.Length) checkName = args[i];
            else if (args[i] == "--part" && part is null && ++i < args.Length && args[i].Split('/') is [var k, var n]
                && int.TryParse(k, out var share) && int.TryParse(n, out var count) && share >= 1 && share <= count) part = (share, count);
            else throw new ArgumentException("Invalid check runner options.");
        }
        if (checkName != null && part != null) throw new ArgumentException("Invalid check runner options.");
        return new(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), seed, checkName, part);
    }

    /// <summary>The checks this run was asked for, in registry order; a part takes every Count-th check.</summary>
    internal IReadOnlyList<Check> Select(IReadOnlyList<Check> checks)
    {
        if (CheckName != null) return [checks.Single(c => c.Name == CheckName)];
        if (Part is not var (number, count)) return checks;
        Check[] share = [.. checks.Where((_, index) => index % count == number - 1)];
        return share.Length > 0 ? share : throw new ArgumentException("This part of the registry holds no check.");
    }
}
