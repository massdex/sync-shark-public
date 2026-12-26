using System.Windows.Controls.Primitives;
using System.Xml;
using Massdex.SyncShark.Desktop.Presentation;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.IO;
using System.Reflection;
using System.Xml.Linq;

namespace Massdex.SyncShark.Desktop.Tests.Layout;

/// <summary>
/// XAML string-ownership fence: every valid XAML attribute form is parsed with an XML
/// parser; an explicit formatting-only list is the only allowance. The C# side is checked against
/// the compiled assembly in CompiledWordingTests. The source folder is supplied by the build
/// as assembly metadata, so the check works from any checkout location and a redirected build.</summary>
public sealed class SourceTextFenceTests
{
    private static readonly HashSet<string> FormattingOnly = new(StringComparer.Ordinal)
    {
        " - ",
        ": ",
        " ",
        "⇅",
    };

    [Fact]
    public void Xaml_attributes_do_not_hardcode_product_words()
    {
        var app = DesktopSource();
        var names = CatalogNames(app);
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(app, "*.xaml", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (var key in CatalogKeys(XDocument.Parse(text)))
                if (!names.Contains(key)) offenders.Add(Path.GetFileName(file) + ": unknown key " + key);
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

    /// <summary>The keys of the two text files the Desktop reads: the shared one and the Windows one.</summary>
    internal static HashSet<string> CatalogNames(string app)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in new[] { "client-strings.json", "client-strings-windows.json" })
        {
            using var catalog = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(app, "..", "..", "core", "SyncShark.Host", "Presentation", file)));
            names.UnionWith(catalog.RootElement.EnumerateObject().Select(key => key.Name));
        }
        return names;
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
        var values = new List<string>();
        foreach (var element in XDocument.Parse(xaml).Descendants())
        {
            var tag = element.Name.LocalName;
            foreach (var attribute in element.Attributes())
            {
                var prop = attribute.Name.LocalName == "Value" ? (string?)element.Attribute("Property") : attribute.Name.LocalName;
                if (IsCopy(prop)) Add(attribute.Value);
                if (IsCopy(prop) && attribute.Value.StartsWith("{Binding", StringComparison.Ordinal))
                    foreach (Match match in Regex.Matches(attribute.Value, @"(?:FallbackValue|TargetNullValue|StringFormat)\s*=\s*(?:'([^']*)'|""([^""]*)""|([^,}]+))"))
                        Add(match.Groups.Cast<Group>().Skip(1).Single(g => g.Success).Value.Trim(), match.Value.StartsWith("StringFormat", StringComparison.Ordinal));
                if (tag is "Binding" or "MultiBinding" && attribute.Name.LocalName is "FallbackValue" or "TargetNullValue" or "StringFormat")
                    Add(attribute.Value, attribute.Name.LocalName == "StringFormat");
            }
            if (IsCopy(tag) || IsCopy(tag[(tag.IndexOf('.')+1)..]) || tag is "String" or "TextBlock" or "Run" or "AccessText" ||
                tag is "Setter.Value" && IsCopy((string?)element.Parent?.Attribute("Property")))
                foreach (var text in element.Nodes().OfType<XText>()) Add(text.Value.Trim());
        }
        return values;

        void Add(string value, bool format = false)
        {
            if (value.StartsWith("{}", StringComparison.Ordinal)) value = value[2..];
            else if (value.StartsWith('{') && !char.IsDigit(value.ElementAtOrDefault(1))) return;
            if (format) value = Regex.Replace(value, @"\{\d+(?:,[+-]?\d+)?(?::[^}]*)?\}", "");
            if (!string.IsNullOrWhiteSpace(value) && !(format && value.Length == 1 && "dDfFgGMmOoRrstTuUYy".Contains(value[0]))) values.Add(value);
        }
    }

    private static bool IsCopy(string? name) => name is "Text" or "Content" or "Header" or "Title" or "ToolTip" or "AutomationProperties.Name" or "AutomationProperties.HelpText";

    internal static IEnumerable<string> CatalogKeys(XDocument document)
    {
        var owner = "clr-namespace:" + typeof(global::Massdex.SyncShark.Desktop.Text.TextExtension).Namespace;
        bool IsText(XNamespace? ns) => ns?.NamespaceName == owner || ns?.NamespaceName == owner + ";assembly=" + typeof(global::Massdex.SyncShark.Desktop.Text.TextExtension).Assembly.GetName().Name;
        foreach (var element in document.Descendants())
        {
            if (IsText(element.Name.Namespace) && element.Name.LocalName is "Text" or "TextExtension" && element.Attribute("Key") is {} key) yield return key.Value;
            foreach (var a in element.Attributes())
            foreach (Match m in Regex.Matches(a.Value, @"\{([\w.-]+):Text(?:Extension)?\s+(?:Key\s*=\s*)?['""]?([\w.-]+)['""]?\s*(?:,\s*Device\s*=\s*True\s*)?\}"))
                if (IsText(element.GetNamespaceOfPrefix(m.Groups[1].Value))) yield return m.Groups[2].Value;
        }
    }

    /// <summary>Catalog keys are read only through the Desktop text extension namespace, in each XAML form.</summary>
    [Fact]
    public void Catalog_keys_follow_the_extension_namespace_in_each_Xaml_form()
    {
        var document = XDocument.Parse("""
            <Root xmlns:t="clr-namespace:Massdex.SyncShark.Desktop.Text" xmlns:o="clr-namespace:Other.Desktop.Text">
                <Button Content="{t:TextExtension Key = 'First'}" ToolTip="{o:Text Key=Ignored}"/>
                <t:TextExtension Key="Second"/>
                <Button Content="{t:Text Key=Third, Device=True}" ToolTip="{o:Text Key=Ignored, Device=True}"/>
            </Root>
            """);
        Assert.Equal(["First", "Second", "Third"], CatalogKeys(document));
    }

    [Fact]
    public void Ui_setters_resources_accessibility_and_binding_fallbacks_are_not_escape_routes()
    {
        var values = LiteralAttributeValues("<Root><AutomationProperties.HelpText>Help</AutomationProperties.HelpText><AutomationProperties.Name>Label</AutomationProperties.Name><Button.Content>Write</Button.Content><Setter Property='ToolTip' Value='Explain'/><String>Notice</String><TextBox AutomationProperties.Name='Search' Text=\"{Binding Path, FallbackValue='No path'}\"/><Binding StringFormat='Folder {0}'/></Root>");
        Assert.Equal(new[] { "Help", "Label", "Write", "Explain", "Notice", "Search", "No path", "Folder " }, values);
    }

    [Fact]
    public void Shipped_themes_supply_the_same_keys_and_own_authored_brushes()
    {
        var root = DesktopSource();
        var themes = Path.Combine(root, "Themes");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var palettes = Directory.GetFiles(themes, "*Theme.xaml").ToDictionary(file => file,
            file => ThemeEntries(file).Select(e => (string)e.Attribute(x + "Key")!).ToHashSet());
        var reference = palettes[Path.Combine(themes, "LightTheme.xaml")];
        foreach (var palette in palettes) Assert.True(reference.SetEquals(palette.Value), palette.Key);
        // A colour is one of Windows or written without transparency.
        Assert.All(palettes.Keys.SelectMany(ThemeEntries).Attributes("Color"), colour => Assert.Matches(@"^(\{x:Static SystemColors\.\w+\}|#[0-9A-F]{6})$", colour.Value));
        foreach (var file in Directory.EnumerateFiles(root, "*.xaml", SearchOption.AllDirectories).Except(palettes.Keys))
        foreach (var element in XDocument.Load(file).Descendants())
        foreach (var attribute in element.Attributes())
        {
            var property = attribute.Name.LocalName == "Value" ? (string?)element.Attribute("Property") : attribute.Name.LocalName;
            if (property is not ("Foreground" or "Background" or "BorderBrush" or "Fill" or "Stroke" or "CaretBrush" or "SelectionBrush" or "OpacityMask")) continue;
            var value = attribute.Value;
            if (value is "Transparent" or "{x:Null}" || value.StartsWith("{Binding ", StringComparison.Ordinal) ||
                value.StartsWith("{TemplateBinding ", StringComparison.Ordinal)) continue;
            const string token = "{DynamicResource ";
            Assert.True(value.StartsWith(token, StringComparison.Ordinal) && value.EndsWith('}') && reference.Contains(value[token.Length..^1]),
                $"{file}: {property} = {value}");
        }
    }

    // A theme's own entries and those of the theme it builds on.
    private static IEnumerable<XElement> ThemeEntries(string file)
    {
        var entries = XDocument.Load(file).Root!.Elements().ToLookup(e => e.Name.LocalName == "ResourceDictionary.MergedDictionaries");
        return entries[false].Concat(entries[true].Elements().SelectMany(e => ThemeEntries(Path.Combine(Path.GetDirectoryName(file)!, (string)e.Attribute("Source")!))));
    }

    internal static bool HouseKind(Type? type) => type != null &&
        (typeof(ButtonBase).IsAssignableFrom(type) || typeof(TextBoxBase).IsAssignableFrom(type) || typeof(RangeBase).IsAssignableFrom(type) || typeof(ToolTip).IsAssignableFrom(type) || typeof(Popup).IsAssignableFrom(type) || typeof(Selector).IsAssignableFrom(type) || typeof(HeaderedItemsControl).IsAssignableFrom(type) || typeof(HeaderedContentControl).IsAssignableFrom(type) || typeof(MenuBase).IsAssignableFrom(type));

    private static Type? XamlType(XName name)
    {
        const string clr = "clr-namespace:";
        if (name.NamespaceName.StartsWith(clr, StringComparison.Ordinal))
            return typeof(WorkspaceMenuItem).Assembly.GetType(name.NamespaceName[clr.Length..].Split(';')[0] + "." + name.LocalName);
        return System.Windows.Markup.XamlReader.GetWpfSchemaContext().GetXamlType(new System.Xaml.Schema.XamlTypeName(name.NamespaceName, name.LocalName))?.UnderlyingType;
    }

    private static Type? Target(XElement node, string? name)
    {
        if (name == null) return null;
        name = name.Replace("{x:Type ", "", StringComparison.Ordinal).TrimEnd('}');
        var parts = name.Split(':');
        var ns = parts.Length == 1 ? node.GetDefaultNamespace() : node.GetNamespaceOfPrefix(parts[0]);
        return ns == null ? null : XamlType(ns + parts[^1]);
    }

    private static IEnumerable<string> ControlFindings(XDocument doc, Dictionary<object,Type> styles)
    {
        foreach (var e in doc.Descendants())
        {
            var tag = e.Name.LocalName;
            var type = XamlType(e.Name.Namespace + tag.Split('.')[0]);
            var style = (string?)e.Attribute("Style");
            bool forbidden(string prop) => prop is "Template" or "ItemContainerStyle" or "OverridesDefaultStyle";
            bool bad = tag == "Style" && HouseKind(Target(e, (string?)e.Attribute("TargetType")));
            if (HouseKind(type))
            {
                if (tag.Contains('.')) bad |= tag.Split('.')[1] is "Style" || forbidden(tag.Split('.')[1]);
                else
                {
                    object? key = type;
                    if (style != null) key = style.StartsWith("{StaticResource ", StringComparison.Ordinal) && style.EndsWith('}') ? style["{StaticResource ".Length..^1] : null;
                    if (key is string typed && typed.StartsWith("{x:Type ", StringComparison.Ordinal)) key = Target(e,typed);
                    bad |= key == null || !styles.TryGetValue(key, out var target) || !target.IsAssignableFrom(type);
                    bad |= e.Attributes().Any(a => forbidden(a.Name.LocalName));
                    if (key is "IconButton" or "DangerIconButton") bad |= string.IsNullOrWhiteSpace((string?)e.Attribute("ToolTip")) || !e.Descendants().Any(g=>XamlType(g.Name)==typeof(CommandGlyph));
                    if (typeof(MenuItem).IsAssignableFrom(type)) bad |= type != typeof(WorkspaceMenuItem) ||
                        string.IsNullOrWhiteSpace((string?)e.Attribute("Header")) || !e.Elements().Where(c=>c.Name.LocalName.EndsWith(".Icon",StringComparison.Ordinal)).Elements().Any(c=>XamlType(c.Name)==typeof(CommandGlyph) && !string.IsNullOrWhiteSpace((string?)c.Attribute("IconName")));
                    if (typeof(MenuBase).IsAssignableFrom(type)) bad |= type != typeof(ContextMenu) || !Equals(key,"WorkspaceMenu");
                    if (typeof(MenuBase).IsAssignableFrom(type) || typeof(MenuItem).IsAssignableFrom(type))
                        bad |= e.Elements().Where(c=>!c.Name.LocalName.Contains('.')).Any(c=>XamlType(c.Name) is not {} entry || entry != typeof(WorkspaceMenuItem) && entry != typeof(Separator));
                }
            }
            if (bad) yield return $"{((IXmlLineInfo)e).LineNumber}: {tag} {style}";
        }
    }

    internal static Dictionary<object,Type> WorkspaceStyles(string workspace)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        return  XDocument.Load(workspace).Root!.Elements().Where(e=>e.Name.LocalName == "Style")
            .Select(e=>(Node:e, Type:Target(e,(string?)e.Attribute("TargetType"))))
            .Where(s=>s.Type != null).ToDictionary(s=>(object?)s.Node.Attribute(x+"Key")?.Value ?? s.Type!, s=>s.Type!);
    }

    [Fact]
    public void Authored_controls_use_their_workspace_owner()
    {
        var root = DesktopSource();
        var workspace = Path.Combine(root, "Themes", "Workspace.xaml");
        var styles = WorkspaceStyles(workspace);
        var violations = Directory.EnumerateFiles(root,"*.xaml",SearchOption.AllDirectories).Where(f=>f!=workspace)
            .SelectMany(f=>ControlFindings(XDocument.Load(f,LoadOptions.SetLineInfo), styles).Select(issue=>$"{Path.GetRelativePath(root,f)}:{issue}"));
        Assert.Empty(violations);
        const string ns = " xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'";
        Assert.NotEmpty(ControlFindings(XDocument.Parse("<MenuItem"+ns+"/>"),styles));
        Assert.NotEmpty(ControlFindings(XDocument.Parse("<CheckBox"+ns+"/>"),new Dictionary<object,Type>()));
        Assert.NotEmpty(ControlFindings(XDocument.Parse("<Button"+ns+" Style='{StaticResource IconButton}'/>"),styles));
        Assert.NotEmpty(ControlFindings(XDocument.Parse("<ContextMenu"+ns+" Style='{StaticResource WorkspaceMenu}' OverridesDefaultStyle='True'/>"),styles));
        Assert.Empty(ControlFindings(XDocument.Parse("<ContextMenu"+ns+" Style='{StaticResource WorkspaceMenu}'/>"),styles));
    }

    internal static string DesktopSource()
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
