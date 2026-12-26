using SyncShark.Cli.Shared;

namespace SyncShark.Cli;

/// <summary>Connects the command line to the console streams, Ctrl+C and the process log.</summary>
public static class Program
{
    /// <summary>Runs one command and returns its exit code.</summary>
    public static async Task<int> Main(string[] args)
    {
        using var app = LogFiles.OpenApp(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), SettingsParser.Load().LogBufferCharacters);
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => {
            e.Cancel = true;
            stop.Cancel();
        };
        var output = ColourWriter.For(Console.Out, error: false);
        var diagnostics = ColourWriter.For(Console.Error, error: true);
        try { return await Cli.RunAsync(args, new LogFiles(), output, diagnostics, stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return CliSyntax.TransientExitCode; }
        catch (Exception error)
        {
            await diagnostics.WriteLineAsync(error.Message);
            return CliSyntax.TransientExitCode;
        }
        finally
        {
            await output.FlushAsync();
            await diagnostics.FlushAsync();
        }
    }
}
