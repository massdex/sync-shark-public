using System.Windows.Controls;
using Massdex.SyncShark.Desktop.ViewModels.Files;

namespace Massdex.SyncShark.Desktop.Views.Files;

/// <summary>Restore a range as one WPF selection transaction after the sorted rows change.</summary>
public sealed class FilesList : ListBox
{
    internal void Restore(IEnumerable<FilesRow> rows) => SetSelectedItems(rows);
}
