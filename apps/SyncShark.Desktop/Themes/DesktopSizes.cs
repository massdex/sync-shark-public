using System.Text.Json;
using System.Windows;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Themes;

/// <summary>Projects the shared desktop dimensions into WPF layout resources.</summary>
public sealed class DesktopSizes : ResourceDictionary
{
    /// <summary>Loads the dimensions once when Workspace is constructed.</summary>
    public DesktopSizes()
    {
        using var sizes = CliCatalogResource.Load(typeof(DesktopSizes).Assembly, "SyncShark.DesktopSizes.json");
        foreach (var entry in sizes.RootElement.EnumerateObject())
        {
            var key = entry.Name;
            var value = entry.Value;
            if (key.EndsWith("Radius", StringComparison.Ordinal))
                Add(key, new CornerRadius(value.GetDouble()));
            else if (key.EndsWith("Column", StringComparison.Ordinal))
                Add(key, new GridLength(value.GetDouble()));
            else if (key.EndsWith("Margin", StringComparison.Ordinal) || key.EndsWith("Padding", StringComparison.Ordinal) ||
                     key.EndsWith("Border", StringComparison.Ordinal))
            {
                if (value.GetArrayLength() != 4) throw new JsonException(key);
                Add(key, new Thickness(value[0].GetDouble(), value[1].GetDouble(), value[2].GetDouble(), value[3].GetDouble()));
            }
            else
                Add(key, value.GetDouble());
        }
    }
}
