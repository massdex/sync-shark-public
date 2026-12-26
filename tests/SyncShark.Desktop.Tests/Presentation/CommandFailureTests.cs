using System.IO;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.Tests.Presentation;

/// <summary>What the user reads when a screen command fails.</summary>
public sealed class CommandFailureTests
{
    /// <summary>A .NET message is replaced by our wording; our own message is shown as it is.</summary>
    [Fact]
    public async Task A_failed_command_shows_our_words_only()
    {
        var page = new Page();
        await page.Run(() => { using var missing = File.OpenRead(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())); });
        Assert.Equal("Sync Shark could not do that. Check whether it took effect before trying again.", page.ErrorMessage);
        await page.Run(() => throw new IOException("Choose an unused drive letter."));
        Assert.Equal("Choose an unused drive letter.", page.ErrorMessage);
    }

    /// <summary>A failure of the action and of the guard both reach the handler and never the click.</summary>
    [Fact]
    public async Task Every_failure_reaches_the_handler()
    {
        var failures = new List<Exception>();
        await new AsyncRelayCommand(_ => throw new IOException(), null, failures.Add).ExecuteAsync();
        Assert.False(new AsyncRelayCommand(_ => Task.CompletedTask, _ => throw new IOException(), failures.Add).CanExecute(null));
        Assert.Equal(2, failures.OfType<IOException>().Count());
    }

    private sealed class Page : ViewModelBase
    {
        internal Task Run(Action action) => Command(action).ExecuteAsync();
    }
}
