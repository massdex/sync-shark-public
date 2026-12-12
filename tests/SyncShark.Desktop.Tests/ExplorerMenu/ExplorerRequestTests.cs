namespace Massdex.SyncShark.Desktop.Tests;

public sealed class ExplorerRequestTests
{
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
