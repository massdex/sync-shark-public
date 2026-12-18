namespace Massdex.SyncShark.Desktop.Tests;

/// <summary>Checks the folder path that Explorer launch requests carry.</summary>
public sealed class ExplorerRequestTests
{
    /// <summary>The command-line and pipe forms of a request both return the canonical path.</summary>
    [Theory]
    [InlineData(@"C:\Pair\Child\..\", @"C:\Pair")]
    [InlineData(@"C:\", @"C:\")]
    public void Both_launch_boundaries_return_the_canonical_path(string input, string expected)
    {
        var request = new ExplorerRequest("open", input);
        Assert.Equal(expected, ExplorerRequest.Parse([ExplorerHandlers.Argument, request.Operation, input])!.Path);
        Assert.Equal(expected, ExplorerRequest.Deserialize(request.Serialize()).Path);
    }
}
