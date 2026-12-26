namespace SyncShark.Core.Tests;

/// <summary>What one run of the checks was asked for: repository, command inventory, seed and one named check.</summary>
public sealed record CheckArguments(string Root, string Inventory, int? Seed, string? CheckName)
{
    public static CheckArguments Parse(string[] args)
    {
        if (args.Length < 2 || !Directory.Exists(args[0]) || !File.Exists(args[1])) throw new ArgumentException("Expected repository root and command inventory.");
        int? seed = null; string? checkName = null;
        for (int i = 2; i < args.Length; i++) {
            if (args[i] == "--seed" && seed is null && ++i < args.Length && int.TryParse(args[i], out var number)) seed = number;
            else if (args[i] == "--check" && checkName == null && ++i < args.Length) checkName = args[i];
            else throw new ArgumentException("Invalid check runner options.");
        }
        return new(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), seed, checkName);
    }
}
