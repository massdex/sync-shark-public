using System.Reflection;

namespace Massdex.SyncShark.Desktop.Tests.Services;

/// <summary>R13: instance object names are scoped to the Windows user, not only a terminal session.</summary>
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

    [Fact]
    public void There_is_no_session_local_fallback_scope()
    {
        Assert.Null(typeof(Massdex.SyncShark.Desktop.Services.InstanceName)
            .GetMethod("LocalForUser", BindingFlags.Public | BindingFlags.Static));
        Assert.StartsWith(@"Global\", Massdex.SyncShark.Desktop.Services.InstanceName
            .ForUser("S-1-5-21-111").Mutex, StringComparison.Ordinal);
    }

    [Fact]
    public void The_current_user_names_are_nonempty()
    {
        var names = Massdex.SyncShark.Desktop.Services.InstanceName.ForCurrentUser();

        Assert.False(string.IsNullOrWhiteSpace(names.Mutex));
        Assert.False(string.IsNullOrWhiteSpace(names.Pipe));
    }

    /// <summary>A silent client sees end of stream rather than occupying the instance pipe indefinitely.</summary>
    [Fact]
    public async Task A_connected_sender_that_sends_nothing_is_closed_after_one_attempt()
    {
        var names = Massdex.SyncShark.Desktop.Services.InstanceName.ForUser(Guid.NewGuid().ToString("N"));
        using var owner = new Massdex.SyncShark.Desktop.Services.SingleInstance(null, _ => { }, names);
        using var silent = new System.IO.Pipes.NamedPipeClientStream(".", names.Pipe, System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
        await silent.ConnectAsync();

        Assert.Equal(0, await silent.ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
    }
}
