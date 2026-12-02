namespace SyncShark.Core.Tests;

public sealed record CheckArguments(string Root, string Inventory, bool Strict, int? Seed, string? Case = null, int? CaseCap = null, int Repeat = 1, int ConvergenceRepeat = 0)
{
    public static CheckArguments Parse(string[] args)
    {
        if (args.Length < 2 || !Directory.Exists(args[0]) || !File.Exists(args[1])) throw new ArgumentException("Expected repository root and command inventory.");
        bool strict = false; int? seed = null; string? onlyCase = null; int? onlyCap = null; int repeat = 1; int convergence = 0;
        for (int i = 2; i < args.Length; i++) {
            if (args[i] == "--strict" && !strict) strict = true;
            else if (args[i] == "--seed" && seed is null && ++i < args.Length && int.TryParse(args[i], out var number)) seed = number;
            else if (args[i] == "--case" && onlyCase is null && ++i < args.Length) onlyCase = args[i];
            else if (args[i] == "--cap" && onlyCap is null && ++i < args.Length && int.TryParse(args[i], out var cap)) onlyCap = cap;
            else if (args[i] == "--repeat" && ++i < args.Length && int.TryParse(args[i], out var times)) repeat = Math.Max(1, times);
            else if (args[i] == "--convergence" && ++i < args.Length && int.TryParse(args[i], out var rounds)) convergence = Math.Max(1, rounds);
            else throw new ArgumentException("Invalid check runner options.");
        }
        return new(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), strict, seed, onlyCase, onlyCap, repeat, convergence);
    }
}
