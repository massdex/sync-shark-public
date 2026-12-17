using System.Windows.Controls;
namespace Massdex.SyncShark.Desktop.Presentation;

/// <summary>Closes the picker without selecting an account before starting the connect command.</summary>
public sealed class AccountConnectButton : Button
{
    /// <inheritdoc/>
    protected override void OnClick() {
        if(DataContext is ComboBox picker) picker.IsDropDownOpen=false;
        base.OnClick();
    }
}
