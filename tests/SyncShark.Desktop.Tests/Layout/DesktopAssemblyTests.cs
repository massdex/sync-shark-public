using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Tests.Layout;

/// <summary>R16: the Desktop assembly has no dependency on the engine, host or CLI.</summary>
public sealed class DesktopAssemblyTests
{
    [Fact]
    public void The_desktop_assembly_does_not_reference_host_engine_or_cli()
    {
        var references = typeof(PairsViewModel).Assembly.GetReferencedAssemblies()
            .Select(assembly => assembly.Name)
            .Where(name => name is not null)
            .ToArray();

        Assert.DoesNotContain(references, name =>
            name!.Contains("SyncShark.Engine", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("SyncShark.Cli", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Sync Shark", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_text_resource_loads()
    {
        Assert.False(string.IsNullOrWhiteSpace(DesktopText.Get("AppTitle")));
    }
}
