using System.Text.RegularExpressions;

namespace Massdex.SyncShark.Desktop.Tests.Services;

/// <summary>Instance object names are scoped to the Windows user, not only a terminal session.</summary>
public sealed class InstanceNameTests
{
    [Fact]
    public void Two_users_get_different_global_names()
    {
        var first = Massdex.SyncShark.Desktop.Services.InstanceName.ForUser("S-1-5-21-111");
        var second = Massdex.SyncShark.Desktop.Services.InstanceName.ForUser("S-1-5-21-222");

        Assert.StartsWith(@"Global\SyncSharkDesktop.S-1-5-21-111.", first.Mutex, StringComparison.Ordinal);
        Assert.NotEqual(first.Mutex, second.Mutex);
        Assert.NotEqual(first.Pipe, second.Pipe);
    }

    /// <summary>A launch takes its names from the signed-in Windows user. A failure must not print that user's ID.</summary>
    [Fact]
    public void The_current_user_has_global_names()
    {
        var names = Massdex.SyncShark.Desktop.Services.InstanceName.ForCurrentUser();
        static string Masked(string name) => Regex.Replace(name, @"\d", "0");
        Assert.Matches(@"^Global\\SyncSharkDesktop\.S-0-[0-]+\.SingleInstance$", Masked(names.Mutex));
        Assert.Matches(@"^SyncSharkDesktop\.S-0-[0-]+\.Activate$", Masked(names.Pipe));
    }

    /// <summary>Shutdown closes a silent activation connection.</summary>
    [Fact]
    public async Task Shutdown_closes_a_connected_sender_that_sends_nothing()
    {
        var names = Massdex.SyncShark.Desktop.Services.InstanceName.ForUser(Guid.NewGuid().ToString("N"));
        using var owner = new Massdex.SyncShark.Desktop.Services.SingleInstance(null, _ => { }, names);
        using var silent = new System.IO.Pipes.NamedPipeClientStream(".", names.Pipe, System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
        await silent.ConnectAsync();
        owner.Dispose();

        Assert.Equal(0, await silent.ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
    }
}
