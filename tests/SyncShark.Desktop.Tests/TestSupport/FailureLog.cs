using System.IO;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.TestSupport;

/// <summary>Opens the app log in its own folder and gives a .NET failure whose text belongs there and not on the screen.</summary>
internal sealed class FailureLog : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private readonly LogFiles log;

    internal FailureLog() => log = LogFiles.OpenApp(root.FullName);

    /// <summary>What the screen says for a failure that .NET reports.</summary>
    internal static string Shown => global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed);

    /// <summary>Fails inside .NET with the text <see cref="Raw"/>.</summary>
    internal static void Fail() => Convert.FromBase64String("!");

    /// <summary>A sentence our own code wrote into an exception; the screen shows it as it is.</summary>
    internal const string Own = "Choose an unused drive letter.";

    /// <summary>Fails with our own sentence, or inside .NET.</summary>
    internal static void Fail(bool ours)
    {
        if (ours) throw new IOException(Own);
        Fail();
    }

    /// <summary>What the screen says for <see cref="Fail(bool)"/>, and the text the log keeps.</summary>
    internal static (string Shown, string Logged) Expected(bool ours) => ours ? (Own, Own) : (Shown, Raw);

    internal static string Raw { get; } = Assert.Throws<FormatException>(Fail).Message;

    /// <summary>Closes the log and returns its lines.</summary>
    internal string[] Lines()
    {
        log.Dispose();
        var folder = ResourceNames.LogDirectory(root.FullName); // The first line makes it.
        return Directory.Exists(folder) ? Directory.GetFiles(folder).SelectMany(File.ReadAllLines).ToArray() : [];
    }

    /// <summary>Runs one action with a log of its own and returns the failures it left there, so that no other action can stand in for a missing line.</summary>
    internal static async Task<(string Operation, string Text)[]> Of(Func<Task> action)
    {
        using var log = new FailureLog();
        await action();
        return log.Lines().Select(line => line.Split('\t')).Where(fields => fields[5].EndsWith(nameof(Exception), StringComparison.Ordinal))
            .Select(fields => (fields[2], fields[4])).ToArray();
    }

    /// <summary>The same for an action that ends at once.</summary>
    internal static (string Operation, string Text)[] Of(Action action) => Of(() => { action(); return Task.CompletedTask; }).GetAwaiter().GetResult();

    /// <summary>Runs one action with a log of its own and expects one line for each named press, and nothing else in the log.</summary>
    internal static async Task Presses(Func<Task> action, params string[] names)
    {
        using var log = new FailureLog();
        await action();
        Assert.Equal(names.Select(name => $"Navigate\t{name}\t\tRequested"), log.Lines().Select(line => line.Split('\t', 3)[2]));
    }

    /// <summary>The same for an action that ends at once.</summary>
    internal static Task Presses(Action action, params string[] names) => Presses(() => { action(); return Task.CompletedTask; }, names);

    public void Dispose()
    {
        log.Dispose();
        root.Delete(true);
    }
}
