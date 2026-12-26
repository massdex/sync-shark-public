namespace SyncShark.Core.Contracts;

/// <summary>Which names Windows can use, and the repair of those it cannot.</summary>
public static class WindowsNames
{
    /// <summary>Whether the path is already in canonical Windows transfer form.</summary>
    public static bool IsWindowsTransferPath(string value)
    {
        try { return string.Equals(PathNames.NormalizeRelative(value), value, StringComparison.Ordinal); }
        catch (ArgumentException) { return false; }
    }

    /// <summary>What replaces each part of a name Windows cannot use unless the user chooses otherwise.</summary>
    public const string DefaultReplacement = "_";

    /// <summary>The refused parts that are not a character: a final dot, a final space, a reserved name.</summary>
    public const string EndsWithDot = RelativePaths.EndsWithDot, EndsWithSpace = RelativePaths.EndsWithSpace, ReservedName = RelativePaths.ReservedName;

    /// <summary>Null when Windows can use every segment of the path; otherwise the path up to and including its first refused segment,
    /// and that segment's first refused part.</summary>
    public static (string Target, string Part)? WindowsTarget(string path)
    {
        for (var start = 0; ; )
        {
            var end = path.IndexOf(PathNames.PathSeparator[0], start);
            if (RelativePaths.RefusedPart(path.AsSpan(start, (end < 0 ? path.Length : end) - start)) is { } part) return (end < 0 ? path : path[..end], part);
            if (end < 0) return null;
            start = end + 1;
        }
    }

    /// <summary>The name with each part Windows refuses repaired: a refused character or a final dot or space becomes the replacement, and a
    /// reserved stem gets the replacement after it. The given part uses its own replacement. The result may still be unusable; check it.</summary>
    public static string WindowsName(string name, string replacement, string? part = null, string? partReplacement = null) =>
        RelativePaths.Repair(name, refused => refused == part ? partReplacement ?? replacement : replacement);

    /// <summary>Every part of the name Windows refuses, each once, as <see cref="WindowsName"/> repairs them.</summary>
    public static IReadOnlySet<string> WindowsParts(string name)
    {
        var parts = new SortedSet<string>(StringComparer.Ordinal);
        RelativePaths.Repair(name, refused => { parts.Add(refused); return refused; });
        return parts;
    }

    /// <summary>True when the text is a part <see cref="WindowsTarget"/> reports: a refused character or one of the other refused parts.</summary>
    public static bool IsWindowsPart(string part) => part is EndsWithDot or EndsWithSpace or ReservedName || part.Length == 1 && RelativePaths.IsRefusedCharacter(part[0]);

    /// <summary>True when the name is one segment Windows can use.</summary>
    public static bool IsWindowsName(string name) => PathNames.IsSingleSegment(name) && RelativePaths.RefusedPart(name) == null;

    /// <summary>The first character of the text that Windows refuses in a name, a slash included, or null.</summary>
    public static char? RefusedCharacter(string text)
    {
        foreach (var c in text) if (c == PathNames.PathSeparator[0] || RelativePaths.IsRefusedCharacter(c)) return c;
        return null;
    }
}
