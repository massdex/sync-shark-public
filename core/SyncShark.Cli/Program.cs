using SyncShark.Cli.Shared;

namespace SyncShark.Cli;

/// <summary>Connect the CLI to console streams and its detached log reader.</summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var app = LogFiles.OpenApp(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), SettingsParser.Load().LogBufferCharacters);
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_,e) => { e.Cancel = true; stop.Cancel(); };
        var output = ColourWriter.For(Console.Out, error: false); var diagnostics = ColourWriter.For(Console.Error, error: true);
        try { return await Cli.RunAsync(args, new LogFiles(), output, diagnostics, stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 1; }
        catch (Exception error) { await diagnostics.WriteLineAsync(error.Message); return 1; }
        finally { await output.FlushAsync(); await diagnostics.FlushAsync(); }
    }
}
