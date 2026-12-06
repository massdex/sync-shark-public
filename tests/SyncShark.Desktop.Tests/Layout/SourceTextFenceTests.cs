using System.IO;
using System.Reflection;
using System.Xml.Linq;

namespace Massdex.SyncShark.Desktop.Tests.Layout;

/// <summary>
/// R16/R21 XAML string-ownership fence: every valid XAML attribute form is parsed with an XML
/// parser; an explicit formatting-only list is the only allowance. The C# side is checked against
/// the compiled assembly in DesktopCompiledFencesTests. The source folder is supplied by the build
/// as assembly metadata, so the check works from any checkout location and a redirected build.</summary>
public sealed class SourceTextFenceTests
{
    private static readonly HashSet<string> FormattingOnly = new(StringComparer.Ordinal)
    {
        " - ",
        ": ",
        " ",
        "⇅", "⋯",
    };

    [Fact]
    public void Xaml_attributes_do_not_hardcode_product_words()
    {
        var app = DesktopSource();
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(app, "*.xaml", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (var value in LiteralAttributeValues(text))
            {
                if (!FormattingOnly.Contains(value))
                {
                    offenders.Add(Path.GetFileName(file) + ": " + value);
                }
            }
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void Xaml_attribute_forms_and_punctuation_are_checked()
    {
        var values = LiteralAttributeValues(
            "<Root><TextBlock Header = '!' Text = \"Visible ?\" Content='{}{!}' " +
            "ToolTip=\"A &amp; B\" /></Root>");

        Assert.Contains("!", values);
        Assert.Contains("Visible ?", values);
        Assert.Contains("{!}", values);
        Assert.Contains("A & B", values);
    }

    internal static IReadOnlyList<string> LiteralAttributeValues(string xaml)
    {
        var document = XDocument.Parse(xaml);
        var values = new List<string>();
        foreach (var element in document.Root?.DescendantsAndSelf() ?? [])
        {
            foreach (var attribute in element.Attributes())
            {
                if (attribute.Name.LocalName is not ("Text" or "Content" or "Header" or "Title" or "ToolTip"))
                {
                    continue;
                }

                if (!attribute.Value.StartsWith("{", StringComparison.Ordinal))
                {
                    values.Add(attribute.Value);
                    continue;
                }

                if (attribute.Value.StartsWith("{}", StringComparison.Ordinal))
                {
                    var literal = attribute.Value.Substring(2);
                    if (literal.Length > 0)
                    {
                        values.Add(literal);
                    }
                }
            }
        }

        return values;
    }

    private static string DesktopSource()
    {
        var metadata = typeof(SourceTextFenceTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "DesktopSourceDir")?.Value;
        if (string.IsNullOrWhiteSpace(metadata) || !Directory.Exists(metadata))
        {
            throw new InvalidOperationException(
                "The test build did not supply an existing DesktopSourceDir.");
        }

        return metadata;
    }
}
