namespace SyncShark.Core.Contracts;

/// <summary>One ignore rule, shared by configuration edits and path filtering.</summary>
public sealed partial record IgnoreRule([property: System.Text.Json.Serialization.JsonRequired] IgnoreRule.KindName Kind, [property: System.Text.Json.Serialization.JsonRequired] string Value)
{
    /// <summary>Matches a file extension, file name, folder component or file prefix.</summary>
    public enum KindName { FileExtension, FileName, FolderName, FileNamePrefix }

    /// <summary>Matching ignores case, but editing keeps the exact spelling a user opened.</summary>
    public static IEqualityComparer<IgnoreRule> ByKindAndValue { get; } = EqualityComparer<IgnoreRule>.Create(
        (a, b) => a?.Kind == b?.Kind && StringComparer.OrdinalIgnoreCase.Equals(a?.Value, b?.Value),
        rule => HashCode.Combine(rule.Kind, StringComparer.OrdinalIgnoreCase.GetHashCode(rule.Value)));

    private const char Separator = ':';

    /// <summary>Parses one 'kind:value;kind:value' rule list as written by 'ignores set'; does not normalize.</summary>
    public static IReadOnlyList<IgnoreRule> Parse(string spec)
    {
        var parsed = new List<IgnoreRule>();
        foreach (var entry in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = entry.IndexOf(Separator, StringComparison.Ordinal);
            if (separator <= 0 || separator == entry.Length - 1)
                throw new InvalidDataException(Text.Get(TextKey.InvalidIgnoreFormat, (TextArg.Value, entry)));
            var kindText = entry[..separator].Replace("-", string.Empty, StringComparison.Ordinal);
            // The parser also reads a number, declared or not, or a comma list as a kind; only one kind's own name counts.
            if (!Enum.TryParse<KindName>(kindText, ignoreCase: true, out var kind) || !Enum.IsDefined(kind) || !kind.ToString().Equals(kindText.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Text.Get(TextKey.InvalidIgnoreKind, (TextArg.Value, entry[..separator]), (TextArg.Kind, string.Join(',', Enum.GetNames<KindName>()))));
            parsed.Add(new IgnoreRule(kind, entry[(separator + 1)..]));
        }
        return parsed;
    }

    /// <summary>Formats one rule as the canonical 'kind:value' text 'Parse' reads back.</summary>
    public static string Format(IgnoreRule rule) => $"{rule.Kind}{Separator}{rule.Value}";

    /// <summary>Parses an edited rule list, where a whole value of 'none' clears it; does not normalize.</summary>
    public static IReadOnlyList<IgnoreRule> ParseForEdit(string spec)
    {
        if (string.Equals(spec.Trim(), "none", StringComparison.OrdinalIgnoreCase)) return [];
        return Parse(spec);
    }

    /// <summary>Validates, canonicalizes, deduplicates and sorts rules, treating a null list as empty.</summary>
    public static IReadOnlyList<IgnoreRule> Normalize(IReadOnlyList<IgnoreRule>? rules)
    {
        if (Edit([], null, rules ?? [], out var result) is {} error) throw new InvalidDataException(Text.Get(error));
        return result;
    }

    /// <summary>Orders distinct spellings without preparing their values.</summary>
    public static IgnoreRule[] Ordered(IEnumerable<IgnoreRule> rules) =>
        rules.Distinct().OrderBy(rule => rule.Kind).ThenBy(rule => rule.Value, StringComparer.Ordinal).ToArray();

    /// <summary>Applies an editor change, replacement (no original) or single add/remove; returns the current list on no change.</summary>
    public static TextKey? Edit(IReadOnlyList<IgnoreRule> current, IReadOnlyList<IgnoreRule>? original,
        IReadOnlyList<IgnoreRule> submitted, out IReadOnlyList<IgnoreRule> result, bool? added = null)
    {
        var error = PrepareEdit(current, original, submitted, out var edit, added);
        result = error == null ? edit(current) : current;
        return error;
    }

    /// <summary>Prepares submitted values once; the returned edit merges them into the writer's latest list.</summary>
    public static TextKey? PrepareEdit(IReadOnlyList<IgnoreRule> current, IReadOnlyList<IgnoreRule>? original,
        IReadOnlyList<IgnoreRule> submitted, out Func<IReadOnlyList<IgnoreRule>, IReadOnlyList<IgnoreRule>> edit, bool? added = null)
    {
        edit = null!;
        var known = current.ToHashSet();
        var opened = original?.ToHashSet();
        var target = new HashSet<IgnoreRule>();
        foreach (var rule in submitted.Distinct())
        {
            // Preparing a saved spelling again can compose characters that lowercasing left separate.
            if (known.Contains(rule) || opened?.Contains(rule) == true) { target.Add(rule); continue; }
            if (!Enum.IsDefined(rule.Kind)) return TextKey.UnsupportedIgnoreKind;
            var value = (rule.Value ?? "").Trim().Normalize().ToLowerInvariant();
            if (rule.Kind == KindName.FileExtension)
            {
                if (value.StartsWith("*.")) value = value[1..];
                if (!value.StartsWith('.')) value = "." + value;
            }
            if (value.Length == 0 || value is "." or ".." ||
                value.Any(ch => char.IsControl(ch) || RelativePaths.IsRefusedCharacter(ch)) || value.EndsWith('.'))
                return TextKey.InvalidIgnoreValue;
            target.Add(new(rule.Kind, value));
        }
        edit = latest => {
            var saved = added == null && opened == null ? target : latest.ToHashSet();
            if (added == true) saved.UnionWith(target);
            else if (added == false) saved.ExceptWith(target);
            else if (opened != null)
            {
                saved.RemoveWhere(rule => opened.Contains(rule) && !target.Contains(rule));
                saved.UnionWith(target.Where(rule => !opened.Contains(rule)));
            }
            return saved.SetEquals(latest) ? latest : Ordered(saved);
        };
        return null;
    }

    /// <summary>Matches folder rules along the path and file rules only against the leaf of a file path.</summary>
    public static bool IsIgnored(string relativePath, bool isDirectory, IReadOnlyList<IgnoreRule> rules)
    {
        if (relativePath.Length == 0 || rules.Count == 0) return false;
        string path;
        try { path = PathNames.NormalizeInventoryPath(relativePath.Replace('\\', '/')); }
        catch (ArgumentException) { return false; }
        var components = path.Split('/');
        foreach (ref var component in components.AsSpan())
        {
            try { component = component.Normalize(); }
            catch (ArgumentException) { component = string.Empty; } // Invalid UTF-16 cannot match a rule; its ancestors still can.
        }
        var folders = isDirectory ? components.AsSpan() : components.AsSpan()[..^1];
        var name = components[^1];
        foreach (var rule in rules)
        {
            if (rule.Kind == KindName.FolderName)
                foreach (var folder in folders)
                    if (string.Equals(folder, rule.Value, StringComparison.OrdinalIgnoreCase)) return true;
            if (isDirectory) continue;
            if (rule.Kind == KindName.FileName && string.Equals(name, rule.Value, StringComparison.OrdinalIgnoreCase)) return true;
            if (rule.Kind == KindName.FileNamePrefix && name.StartsWith(rule.Value, StringComparison.OrdinalIgnoreCase)) return true;
            if (rule.Kind == KindName.FileExtension && name.EndsWith(rule.Value, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
