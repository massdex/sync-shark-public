using System.Text;

namespace SyncShark.Core.Contracts;

public static partial class PathNames
{
    /// <summary>The only other device spelling to try after a definite miss on a composed component.</summary>
    public static string? Alternate(string component, Action<string> checkName)
    {
        if (Ascii.IsValid(component)) return null;
        try
        {
            var other = component.Normalize(NormalizationForm.FormD);
            if (other == component) return null;
            checkName(other);
            return other;
        }
        catch (ArgumentException) { return null; }
        catch (ItemFailedException e) when (e.Cause == TextKey.FailNameForbidden) { return null; }
    }

    /// <summary>After a full composed path miss, select each component once with exact reads. Null means unproved; null facts mean absent.</summary>
    public static LocalSeen? Resolve(string root, string path, Func<string, LocalFacts?> read, Action<string> checkName)
    {
        var parent = string.Empty;
        var parts = path.Split('/');
        for (var i = 0; ; i++)
        {
            var selected = Child(parent, parts[i]);
            var facts = selected == path ? null : read(Path.Combine(root, selected));
            if (facts == null && Alternate(parts[i], checkName) is { } other)
            {
                selected = Child(parent, other);
                facts = read(Path.Combine(root, selected));
            }
            if (facts == null) return new(path, null);
            if (i == parts.Length - 1) return new(selected, facts);
            if (!facts.IsFolder || facts.Size < 0) return null;
            parent = selected;
        }
    }
}
