using System.IO.Pipes;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.Tests.Services;

/// <summary>A second launch forwarding to the first instance.</summary>
public sealed class SingleInstanceTests
{
    [Fact]
    public async Task A_first_instance_that_accepts_but_never_answers_does_not_hold_the_launch_open()
    {
        var names = ("Local\\" + Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        using var first = new Mutex(false, names.Item1, out _);
        using var stalled = new NamedPipeServerStream(names.Item2, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var accepted = stalled.WaitForConnectionAsync();
        using var second = new SingleInstance(null, _ => { }, names);
        Assert.False(second.IsFirstInstance);
        await Assert.ThrowsAsync<System.IO.IOException>(() => second.Forward(null));
        await accepted;
    }
}
