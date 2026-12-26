namespace SyncShark.Core.Contracts;

/// <summary>A set of keys that also covers their descendants at a path-segment boundary.</summary>
public sealed class PrefixSet
{
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    // Only an ancestor as long as a stored key is looked up.
    // Built on the first Add: most sets stay empty for their whole selection.
    private HashSet<int>? _lengths;
    private volatile HashSet<string>? _ancestors;

    /// <summary>Marks key and its descendants as covered.</summary>
    public void Add(string key)
    {
        _keys.Add(key);
        (_lengths ??= []).Add(key.Length);
        _ancestors = null;
    }

    /// <summary>True when key covers or is covered by a stored key at a path-segment boundary.</summary>
    public bool Overlaps(string key)
    {
        if (_keys.Count == 0) return false;
        if (Covers(key)) return true;
        // Add finishes before row readers start, so racing builds produce identical sets.
        var ancestors = _ancestors ??= new HashSet<string>(_keys.SelectMany(PathNames.Ancestors), StringComparer.Ordinal);
        return ancestors.Contains(key);
    }

    /// <summary>Responsibility covers descendants, and descendants block a considered folder; root covers all.</summary>
    internal static bool ResponsibilityOverlaps(string key, string otherKey, bool isFolder) =>
        otherKey.Length == 0 || PathNames.IsSelfOrUnderKey(key, otherKey) ||
        isFolder && (key.Length == 0 || PathNames.IsUnderKey(otherKey, key));

    /// <summary>The indexed form of the single-key responsibility predicate.</summary>
    internal bool ResponsibilityOverlaps(string key, bool isFolder) =>
        _keys.Contains(string.Empty) || isFolder && key.Length == 0 && _keys.Count != 0 ||
        (isFolder ? Overlaps(key) : Covers(key));

    /// <summary>Forgets every key.</summary>
    public void Clear()
    {
        _keys.Clear();
        _lengths?.Clear();
        _ancestors = null;
    }

    /// <summary>True when key equals a stored key or sits under one at a path-segment boundary.</summary>
    public bool Covers(string key) => _keys.Count != 0 && (_keys.Contains(key) || CoversAbove(key));

    /// <summary>True when key sits strictly under a stored key at a path-segment boundary.</summary>
    public bool CoversAbove(string key)
    {
        // Most rows meet empty sets; skip the per-ancestor substrings then.
        if (_keys.Count == 0) return false;
        for (var boundary = PathNames.NextSeparator(key, 0); boundary > 0;
             boundary = PathNames.NextSeparator(key, boundary + 1))
        {
            if (_lengths!.Contains(boundary) && _keys.Contains(key[..boundary])) return true;
        }
        return false;
    }
}
