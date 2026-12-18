using System.Text;

namespace SyncShark.Core.Contracts;

/// <summary>Path identity as a comparer: equality and hash follow the frozen case table PathNames owns, so a
/// dictionary and <see cref="PathNames.Key"/> agree. Holds no mapping of its own.</summary>
internal sealed class FrozenPathComparer : IEqualityComparer<string>
{
    /// <summary>True when both spellings have the same frozen identity.</summary>
    public bool Equals(string? left, string? right) => PathNames.Same(left, right);

    /// <summary>Hashes the composed path with the same case folding as equality.</summary>
    public int GetHashCode(string value)
    {
        if (value is null) return default;
        var path = PathNames.Composed(value);
        if (PathCaseTable.AsciiFastPath && Ascii.IsValid(path))
            return path.GetHashCode(StringComparison.OrdinalIgnoreCase);
        var hash = new HashCode();
        for (var index = 0; index < path.Length;)
            hash.Add(PathCaseTable.FoldNext(path, ref index));
        return hash.ToHashCode();
    }
}
