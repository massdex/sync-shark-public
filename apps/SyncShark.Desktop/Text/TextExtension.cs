using System.Windows.Markup;

namespace Massdex.SyncShark.Desktop.Text;

/// <summary>Looks up one Desktop wording key from XAML.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TextExtension : MarkupExtension
{
    /// <summary>The wording's key; a name that is not one fails when the view loads.</summary>
    public ClientKey Key { get; set; }

    /// <summary>Whether the wording has a place for the device's word.</summary>
    public bool Device { get; set; }

    /// <inheritdoc />
    public override object ProvideValue(IServiceProvider serviceProvider) =>
        Device ? ClientText.Format(Key, DesktopText.Device) : ClientText.Get(Key);
}
