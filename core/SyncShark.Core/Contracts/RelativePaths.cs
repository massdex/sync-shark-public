using System.Text;

namespace SyncShark.Core.Contracts;

/// <summary>The rules for the parts of a relative path.</summary>
public static class RelativePaths
{
    // Win32 "Naming Files, Paths, and Namespaces": U+0000 to U+001F and these nine, on every device that names or repairs a Windows name.
    private static readonly char[] WindowsCharacters = [.. "\"<>|:*?\\/", .. Enumerable.Range('\0', ' ').Select(c => (char)c)];
    private static readonly char[] DeviceCharacters = Path.GetInvalidFileNameChars();
    // How a listed part that is no name is marked. The escapes are character numbers in decimal: composition joins no accent to a digit, and a digit has no capital.
    private const string UnusableMark = "?:";

    // SQLite's text functions stop at NUL, so a stored path never holds one.
    internal static bool IsStoredPart(string part) => part.Length != 0 && part is not ("." or "..") && !part.Contains('\\') && !part.Contains('\0');

    /// <summary>A listed path as the store keeps it: a part that no stored path may hold gets a spelling that every device refuses.</summary>
    public static string StoredPath(string listed) => string.Join('/', listed.Split('/').Select(part =>
        IsStoredPart(part) ? part : UnusableMark + part.Replace("\\", "%92").Replace("\0", "%00")));

    /// <summary>One listed name, reserving refused spellings even when the name literally looks like one.</summary>
    public static string StoredPart(string name, string id) =>
        IsStoredPart(name) && !name.Contains('/') && !IsRespelledPart(name) ? name : RefusedSpelling(name, id);

    /// <summary>A refused name or one of several claimants. Hex keeps case-sensitive IDs distinct under path folding.</summary>
    public static string RefusedSpelling(string name, string id) => UnusableMark +
        PathNames.Composed(name).Replace("%", "%37").Replace("/", "%47").Replace("\\", "%92").Replace("\0", "%00") +
        "%00" + Convert.ToHexStringLower(Encoding.UTF8.GetBytes(id));

    /// <summary>The name in a refused part. Only the last NUL separates the ID; restore literal percents last.</summary>
    public static string RealName(string part) => part[UnusableMark.Length..part.LastIndexOf("%00", StringComparison.Ordinal)]
        .Replace("%00", "\0").Replace("%92", "\\").Replace("%47", "/").Replace("%37", "%");

    /// <summary>Whether a part of the path has a spelling <see cref="StoredPath"/> or <see cref="RefusedSpelling"/> makes.</summary>
    public static bool IsRespelled(string path) => path.Split('/').Any(IsRespelledPart);
    private static bool IsRespelledPart(string part) => part.StartsWith(UnusableMark, StringComparison.Ordinal) &&
        !IsStoredPart(part[UnusableMark.Length..].Replace("%92", "\\").Replace("%00", "\0"));

    /// <summary>The most UTF-8 bytes a name can have on Android: NAME_MAX of the Linux UAPI limits.h, which leaves out the NUL (byte.MaxValue).</summary>
    public const int AndroidNameBytes = byte.MaxValue;

    /// <summary>Whether Android cannot use this part of a path: no name, one with a NUL, one that is too long, or a spelling <see cref="StoredPath"/> or <see cref="RefusedSpelling"/> makes.</summary>
    public static bool AndroidRefuses(string part) => part is "" or "." or ".." || part.Contains('\0') || IsRespelledPart(part) || Encoding.UTF8.GetByteCount(part) > AndroidNameBytes;
    internal static string JoinSegments(ReadOnlySpan<char> span)
    {
        var builder = new StringBuilder(span.Length);
        foreach (var segment in span.SplitAny('/', '\\'))
        {
            if (span[segment].IsEmpty) continue;
            if (builder.Length > 0) builder.Append('/');
            builder.Append(span[segment]);
        }
        return builder.ToString();
    }

    internal static bool ValidSegments(ReadOnlySpan<char> span, out bool changed)
    {
        changed = span.Contains('\\');
        foreach (var segment in span.SplitAny('/', '\\'))
        {
            var part = span[segment];
            if (part.IsEmpty) changed = true;
            else if (part is "." or ".." || RefusedPart(part, DeviceCharacters) != null) return false;
        }
        return true;
    }

    // The parts of a segment Windows refuses that are not a character.
    internal const string EndsWithDot = "endsWithDot", EndsWithSpace = "endsWithSpace", ReservedName = "reservedName";

    internal static bool IsRefusedCharacter(char value) => Array.IndexOf(WindowsCharacters, value) >= 0;

    /// <summary>The first part of a segment Windows refuses, left to right: a reserved stem, a refused character, a final dot or space; null when usable.</summary>
    internal static string? RefusedPart(ReadOnlySpan<char> segment) => RefusedPart(segment, WindowsCharacters);

    private static string? RefusedPart(ReadOnlySpan<char> segment, char[] characters)
    {
        if (IsReservedStem(Stem(segment))) return ReservedName;
        var refused = segment.IndexOfAny(characters);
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
