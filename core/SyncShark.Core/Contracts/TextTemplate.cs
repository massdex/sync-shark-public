using System.Text;

namespace SyncShark.Core.Contracts;

/// <summary>Fills {name} templates.</summary>
public static class TextTemplate
{
    private const char PlaceholderOpen = '{';
    private const char PlaceholderClose = '}';

    /// <summary>Fills each {name} placeholder (ordinal) in one pass over the original template, so text inserted for
    /// one placeholder is never read as another.</summary>
    public static string Fill(string template, IReadOnlyList<(string Name, string Value)> values)
    {
        var filled = new StringBuilder(template.Length);
        for (var index = default(int); index < template.Length; index++)
        {
            if (template[index] == PlaceholderOpen)
            {
                var close = template.IndexOf(PlaceholderClose, index + 1);
                if (close > index && ValueFor(values, template.AsSpan(index + 1, close - index - 1)) is { } value)
                {
                    filled.Append(value);
                    index = close;
                    continue;
                }
            }
            filled.Append(template[index]);
        }
        return filled.ToString();
    }

    private static string? ValueFor(IReadOnlyList<(string Name, string Value)> values, ReadOnlySpan<char> name)
    {
        foreach (var (candidate, value) in values)
            if (name.SequenceEqual(candidate)) return value;
        return null;
    }
}
