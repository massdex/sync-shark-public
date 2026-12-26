using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Massdex.SyncShark.Desktop.Presentation;

/// <summary>Opens the attached action menu with the current button’s data context.</summary>
public sealed class OverflowMenuButton : Button
{
    /// <inheritdoc/>
    protected override void OnClick()
    {
        base.OnClick();
        if (ContextMenu is not {} menu) return;
        menu.PlacementTarget = this;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }
}
