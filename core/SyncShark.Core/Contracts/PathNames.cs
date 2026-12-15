using System.Runtime.CompilerServices;
using System.Text;

namespace SyncShark.Core.Contracts;

// One path-identity owner: the frozen case table backs the key, comparison and spelling rules, and the name, parent, child and bounds helpers are the same path grammar every caller uses.
/// <summary>Frozen path identity and key rules, and the engine's facade over
/// the shared transfer-path validation; Core name mapping is retained but dormant.</summary>
public static partial class PathNames
{
    /// <summary>The engine's relative-path separator, always '/'.</summary>
    public const string PathSeparator = "/";

    private const int MissingBoundary = -1;

    /// <summary>The one frozen case-insensitive comparison for raw path spellings.</summary>
    public static IEqualityComparer<string> Comparer { get; } = new FrozenPathComparer();

    /// <summary>Comparison spelling, leaving unpaired UTF-16 units intact between valid runs.</summary>
    public static string Composed(string path)
    {
        if (Ascii.IsValid(path)) return path;
        try { return path.Normalize(); }
        catch (ArgumentException)
        {
            var result = new StringBuilder(path.Length);
            var start = 0;
            for (var i = 0; i < path.Length; i++)
            {
                if (char.IsSurrogatePair(path, i)) { i++; continue; }
                if (!char.IsSurrogate(path[i]) && path[i] != '\ufffe') continue;
                result.Append(path[start..i].Normalize()).Append(path[i]);
                start = i + 1;
            }
            return result.Append(path[start..].Normalize()).ToString();
        }
    }

    internal static int Hash(string path)
    {
        path = Composed(path);
        if (PathCaseTable.AsciiFastPath && Ascii.IsValid(path))
            return path.GetHashCode(StringComparison.OrdinalIgnoreCase);
        var hash = new HashCode();
        for (var index = 0; index < path.Length;)
            hash.Add(PathCaseTable.FoldNext(path, ref index));
        return hash.ToHashCode();
    }

    /// <summary>Identity under the frozen case table, without name mapping or trimming; two nulls are equal.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Same(string? left, string? right) =>
        ReferenceEquals(left, right) || left is not null && right is not null && SameSpelling(Composed(left), Composed(right));

    /// <summary>True when the spellings differ only in case.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool CaseOnly(string left, string right)
    {
        left = Composed(left); right = Composed(right);
        return left != right && SameSpelling(left, right);
    }

    /// <summary>The frozen case key; unpaired UTF-16 surrogates keep their original code units.</summary>
    public static string Key(string path) => Fold(Composed(path));

    /// <summary>Case fold only, for checking a previously emitted key without recomposing it.</summary>
    public static string Fold(string path)
    {
        var length = path.Length;
        if (PathCaseTable.AsciiFastPath && Ascii.IsValid(path))
            return string.Create(length, path, static (output, source) =>
            {
                for (var index = 0; index < source.Length; index++) output[index] = PathCaseTable.UpperAscii(source[index]);
            });
        return string.Create(length, path, static (output, source) =>
        {
            var written = 0;
            for (var index = 0; index < source.Length;)
            {
                var scalar = PathCaseTable.FoldNext(source, ref index);
                if (scalar <= char.MaxValue) output[written++] = (char)scalar;
                else written += new Rune(scalar).EncodeToUtf16(output[written..]);
            }
        });
    }
    /// <summary>The Dropbox spelling of a finished case rename.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string CaseRenamePath(string path, string suffix) => path + suffix;
    /// <summary>Appends one name to a relative path, omitting the separator at the root.</summary>
    public static string Child(string parentPath, string name) =>
        parentPath.Length == 0 ? name : parentPath + PathSeparator + name;

    /// <summary>The index of the last '/' in a relative path, or -1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int LastSeparator(ReadOnlySpan<char> path) => path.LastIndexOf(PathSeparator[0]);

    /// <summary>The index of the next '/' at or after <paramref name="startIndex"/>, or -1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int NextSeparator(string path, int startIndex) => path.IndexOf(PathSeparator[0], startIndex);

    /// <summary>The leaf name of a relative path; "" for an empty path or a trailing separator.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string Name(string path)
    {
        _ = path.Length; // the old LastIndexOf threw NullReferenceException for a null path
        var cut = LastSeparator(path);
        return cut < 0 ? path : path[(cut + 1)..];
    }

    /// <summary>The spelling up to and including the last '/'; "" at top level. Folder(p) + Name(p) == p.</summary>
    public static string Folder(string path) => path[..(LastSeparator(path) + 1)];

    /// <summary>Whether the leaf names have identical spelling, ignoring ancestor spelling without allocating names.</summary>
    public static bool SameName(string left, string right)
    {
        left = Composed(left); right = Composed(right);
        return left.AsSpan(LastSeparator(left) + 1).SequenceEqual(right.AsSpan(LastSeparator(right) + 1));
    }
    /// <summary>Immediate children outside the selected continuation branches, in listing order.</summary>
    public static IEnumerable<string> SiblingExclusions(IEnumerable<string> children, IEnumerable<string> continuations) => children.Except(continuations, Comparer);

    /// <summary>The parent of a relative path; "" for a top-level path.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string Parent(string path)
    {
        _ = path.Length; // the old LastIndexOf threw NullReferenceException for a null path
        var cut = LastSeparator(path);
        return cut < 0 ? "" : path[..cut];
    }
    /// <summary>The non-root folders strictly above a relative path, deepest first.</summary>
    public static IEnumerable<string> Ancestors(string path)
    {
        for (var slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
            yield return path[..slash];
    }

    /// <summary>True when an ordinal key lies strictly under another, at a segment boundary.
    /// An empty prefix therefore matches "/Child" but not "Child" or "".</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsUnderKey(string key, string prefix) =>
        key.Length > prefix.Length && key[prefix.Length] == PathSeparator[0] &&
        key.AsSpan().StartsWith(prefix, StringComparison.Ordinal);

    /// <summary>True when an ordinal key is the prefix itself or lies strictly under it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSelfOrUnderKey(string key, string prefix) => key == prefix || IsUnderKey(key, prefix);
    /// <summary>The ordinal key range of a path's strict descendants: it starts with key + separator, and the
    /// next code unit after the separator ends that range.</summary>
    public static (string Low, string High) DescendantBounds(string key) =>
        (key + PathSeparator, key + (char)(PathSeparator[0] + 1));
    /// <summary>Number of path segments: one plus the '/' count; "" has depth one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Depth(string path)
    {
        _ = path.Length; // a null path must throw NullReferenceException, as the old separator count did
        return path.AsSpan().Count(PathSeparator[0]) + 1;
    }

    /// <summary>True when a name is one path segment: non-empty, not all dots, and no separator.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSingleSegment(string? name) => !string.IsNullOrEmpty(name) && !name.AsSpan().Trim('.').IsEmpty &&
        name.IndexOf(PathSeparator, StringComparison.Ordinal) < 0 &&
        name.IndexOf(Path.DirectorySeparatorChar) < 0 && name.IndexOf(Path.AltDirectorySeparatorChar) < 0;
    /// <summary>A root without its trailing separators; all-slash and empty roots become "".</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string TrimDropboxRoot(string root) => root.TrimEnd(PathSeparator[0]);

    /// <summary>A Dropbox path under a root: the trimmed root itself for an empty relative path.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string RootedDropboxPath(string root, string relative)
    {
        var trimmed = TrimDropboxRoot(root);
        return relative.Length == 0 ? trimmed : trimmed + PathSeparator + relative;
    }

    /// <summary>The path below a trimmed Dropbox root, or null when it is not strictly inside that root.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string? RelativeUnderDropboxRoot(string root, string path)
    {
        path = Composed(path);
        var boundary = UnderBoundary(path, Composed(root));
        return boundary >= 0 ? path[(boundary + 1)..] : null;
    }

    /// <summary>Case-only comparison of physical names, without changing their encoding.</summary>
    public static bool SameSpelling(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        if (left.Length != right.Length) return false;
        if (PathCaseTable.AsciiFastPath)
        {
            if (Ascii.EqualsIgnoreCase(left, right)) return true;
            if (Ascii.IsValid(left)) return false;
        }
        var leftIndex = 0;
        var rightIndex = 0;
        while (leftIndex < left.Length && rightIndex < right.Length)
            if (PathCaseTable.FoldNext(left, ref leftIndex) != PathCaseTable.FoldNext(right, ref rightIndex)) return false;
        return leftIndex == left.Length && rightIndex == right.Length;
    }

    private static int UnderBoundary(string path, string prefix)
    {
        var prefixLength = prefix.Length;
        return path.Length > prefixLength && path[prefixLength] == PathSeparator[0] &&
            SameSpelling(path.AsSpan()[..prefixLength], prefix) ? prefixLength : MissingBoundary;
    }

    /// <summary>The real full path without a trailing separator; the volume root keeps its separator.</summary>
    public static string NormalizeLocalPath(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>Returns the normalized relative suffix, or null when the prefix does not match; equal volume roots
    /// return an empty suffix.</summary>
    public static string? RelativeUnderLocalRoot(string root, string candidate)
    {
        var outer = NormalizeLocalPath(root);
        var inner = NormalizeLocalPath(candidate);
        var prefix = outer.EndsWith(Path.DirectorySeparatorChar) ? outer : outer + Path.DirectorySeparatorChar;
        return inner.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? inner[prefix.Length..].Replace(Path.DirectorySeparatorChar, PathSeparator[0])
            : null;
    }

    /// <summary>Normalizes a relative path after rejecting unsafe segments.</summary>
    public static string NormalizeRelative(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var path = value.AsSpan().Trim("/\\");
        if (path.IsEmpty || Path.IsPathRooted(path)) throw new ArgumentException(Text.Get(TextKey.RelativePathRequired), nameof(value));
        if (!RelativePaths.ValidSegments(path, out var changed)) throw new ArgumentException(Text.Get(TextKey.UnsafePathSegment), nameof(value));
        return changed ? RelativePaths.JoinSegments(path) : path.Length == value.Length ? value : path.ToString();
    }

    /// <summary>Accept shell path separators without restricting names to Windows transfer names.</summary>
    public static string NormalizeCommandPath(string value) => NormalizeCommandPath(value, allowDriveName: false);

    /// <summary>A stored notice can have a bare drive name, such as A:, that is ambiguous in other commands.</summary>
    public static string NormalizeCommandPath(string value, bool allowDriveName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var path = value.AsSpan().Trim("/\\");
        // check the untrimmed value too: trimming would turn a UNC path (\\server\share) into a relative one
        if (path.IsEmpty || Path.IsPathFullyQualified(value) || Path.IsPathFullyQualified(path) ||
            (!allowDriveName && Path.IsPathRooted(path) && Path.GetPathRoot(path).Length == path.Length)) throw new ArgumentException(Text.Get(TextKey.RelativePathRequired), nameof(value));
        return NormalizeInventoryPath(RelativePaths.JoinSegments(path));
    }

    /// <summary>Validates a stored relative path, including provider names that cannot be created on Windows.</summary>
    public static string NormalizeInventoryPath(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        if (value.StartsWith('/') || value.Contains('\\') ||
            value.Any(char.IsControl) || value.Split('/').Any(part => part.Length == 0 || part is "." or ".."))
            throw new ArgumentException(Text.Get(TextKey.InvalidInventoryPath), nameof(value));
        return value;
    }

    /// <summary>Whether the path is already in canonical Windows transfer form.</summary>
    public static bool IsWindowsTransferPath(string value)
    {
        try { return string.Equals(NormalizeRelative(value), value, StringComparison.Ordinal); }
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
            var end = path.IndexOf(PathSeparator[0], start);
            if (RelativePaths.RefusedPart(path.AsSpan(start, (end < 0 ? path.Length : end) - start)) is { } part) return (end < 0 ? path : path[..end], part);
            if (end < 0) return null;
            start = end + 1;
        }
    }

    /// <summary>The name with each part Windows refuses repaired: a refused character or a final dot or space becomes the replacement, and a
    /// reserved stem gets the replacement after it. The given part uses its own replacement. The result may still be unusable; check it.</summary>
    public static string WindowsName(string name, string replacement, string? part = null, string? partReplacement = null) =>
        Repair(name, refused => refused == part ? partReplacement ?? replacement : replacement);

    /// <summary>Every part of the name Windows refuses, each once, as <see cref="WindowsName"/> repairs them.</summary>
    public static IReadOnlySet<string> WindowsParts(string name)
    {
        var parts = new SortedSet<string>(StringComparer.Ordinal);
        Repair(name, refused => { parts.Add(refused); return refused; });
        return parts;
    }

    private static string Repair(string name, Func<string, string> replace)
    {
        var stem = RelativePaths.Stem(name).Length;
        var reserved = RelativePaths.IsReservedStem(name.AsSpan(0, stem));
        var final = name.EndsWith('.') ? EndsWithDot : name.EndsWith(' ') ? EndsWithSpace : null;
        var repaired = new StringBuilder(name.Length + 1);
        for (var i = 0; i <= name.Length; i++)
        {
            if (i == stem && reserved) repaired.Append(replace(ReservedName));
            if (i == name.Length) break;
            if (i == name.Length - 1 && final != null) repaired.Append(replace(final));
            else if (RelativePaths.IsRefusedCharacter(name[i])) repaired.Append(replace(name[i].ToString()));
            else repaired.Append(name[i]);
        }
        return repaired.ToString();
    }

    /// <summary>True when the text is a part <see cref="WindowsTarget"/> reports: a refused character or one of the other refused parts.</summary>
    public static bool IsWindowsPart(string part) => part is EndsWithDot or EndsWithSpace or ReservedName || part.Length == 1 && RelativePaths.IsRefusedCharacter(part[0]);

    /// <summary>True when the name is one segment Windows can use.</summary>
    public static bool IsWindowsName(string name) => IsSingleSegment(name) && RelativePaths.RefusedPart(name) == null;

    /// <summary>The first character of the text that Windows refuses in a name, a slash included, or null.</summary>
    public static char? RefusedCharacter(string text)
    {
        foreach (var c in text) if (c == PathSeparator[0] || RelativePaths.IsRefusedCharacter(c)) return c;
        return null;
    }

    /// <summary>Removes the case-hop suffix if the name contains a nonempty original name.</summary>
    public static string? CaseHopOf(string name, string suffix) => suffix.Length > 0 && name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal) ? name[..^suffix.Length] : null;
}
