using System.Windows.Markup;

namespace Massdex.SyncShark.Desktop.Text;

/// <summary>Looks up one Desktop wording key from XAML.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TextExtension : MarkupExtension
{
    /// <summary>The string key.</summary>
    public string Key { get; set; } = string.Empty;

    /// <inheritdoc />
    /// <summary>Resolves the Desktop string key for a XAML text binding.</summary>
    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        return DesktopText.Get(Key);
    }
}
