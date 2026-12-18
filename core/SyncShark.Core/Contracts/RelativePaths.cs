using System.Text;

namespace SyncShark.Core.Contracts;

internal static class RelativePaths
{
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();
    internal static string JoinSegments(ReadOnlySpan<char> span)
    {
        var builder = new StringBuilder(span.Length);
        var partStart = 0;
        for (var i = 0; i <= span.Length; i++)
        {
            if (i != span.Length && span[i] != '/' && span[i] != '\\') continue;
            var part = span[partStart..i];
            if (part.Length > 0)
            {
                if (builder.Length > 0) builder.Append('/');
                builder.Append(part);
            }
            partStart = i + 1;
        }
        return builder.ToString();
    }

    internal static bool ValidSegments(ReadOnlySpan<char> span, out bool changed)
    {
        changed = false;
        var partStart = 0;
        for (var i = 0; i <= span.Length; i++)
        {
            if (i != span.Length && span[i] != '/' && span[i] != '\\') continue;
            var part = span[partStart..i];
            if (part.Length == 0)
            {
                changed = true;
            }
            else
            {
                if (part.SequenceEqual(".") || part.SequenceEqual("..") || RefusedPart(part) != null)
                    return false;
                if (i != span.Length && span[i] == '\\') changed = true;
            }
            partStart = i + 1;
        }
        return true;
    }

    // The parts of a segment Windows refuses that are not a character.
    internal const string EndsWithDot = "endsWithDot", EndsWithSpace = "endsWithSpace", ReservedName = "reservedName";

    internal static bool IsRefusedCharacter(char value) => Array.IndexOf(InvalidFileNameChars, value) >= 0;

    /// <summary>The first part of a segment Windows refuses, left to right: a reserved stem, a refused character, a final dot or space; null when usable.</summary>
    internal static string? RefusedPart(ReadOnlySpan<char> segment)
    {
        if (IsReservedStem(Stem(segment))) return ReservedName;
        var refused = segment.IndexOfAny(InvalidFileNameChars);
        if (refused >= 0) return segment[refused].ToString();
        return segment.EndsWith(".") ? EndsWithDot : segment.EndsWith(" ") ? EndsWithSpace : null;
    }

    internal static string Repair(string name, Func<string, string> replace)
    {
        var stem = Stem(name).Length;
        var reserved = IsReservedStem(name.AsSpan(0, stem));
        var final = name.EndsWith('.') ? EndsWithDot : name.EndsWith(' ') ? EndsWithSpace : null;
        var repaired = new StringBuilder(name.Length + 1);
        for (var i = 0; i <= name.Length; i++)
        {
            if (i == stem && reserved) repaired.Append(replace(ReservedName));
            if (i == name.Length) break;
            if (i == name.Length - 1 && final != null) repaired.Append(replace(final));
            else if (IsRefusedCharacter(name[i])) repaired.Append(replace(name[i].ToString()));
            else repaired.Append(name[i]);
        }
        return repaired.ToString();
    }

    internal static ReadOnlySpan<char> Stem(ReadOnlySpan<char> segment) => segment.IndexOf('.') is var dot and >= 0 ? segment[..dot] : segment;

    internal static bool IsReservedStem(ReadOnlySpan<char> stem) =>
        stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
        stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
        stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
        stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
        stem.Length == "COM1".Length &&
        (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
         stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
        stem[^1] is >= '1' and <= '9' or '¹' or '²' or '³';
}
