extern alias cli;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using SyncShark.Host.Presentation;
using cli::SyncShark.Cli;
using cli::SyncShark.Cli.Shared;
using cli::SyncShark.Cli.Shared.Api;

namespace SyncShark.Core.Tests.Host;

/// <summary>What the command line tells its user when a host stops, refuses an item, speaks another version, or waits for input.</summary>
internal static class CliAnswerChecks
{
    public static async Task Run()
    {
        var failures = new List<string>();
        void Expect(bool condition, string message) { if (!condition) failures.Add(message); }

        var lost = await Call(["pairs", "rename", "--pair", "p", "--name", "n"], async host => { await Hello(host); await PipeFrame.ReadAsync(host, default); });
        Expect(lost.Exit == (CliSyntax.TransientExitCode, false) && lost.Error == Text.Get(TextKey.CliOutcomeUnknown), "Lost reply: " + lost);

        var partial = await Call(["files", "delete", "--account", "a", "--path", "/x", "--id", "i", "--confirm"], async host => {
            await Hello(host);
            await PipeFrame.ReadAsync(host, default);
            await PipeFrame.WriteAsync(host, ApiWire.Frame(PipeFrame.Output, new ItemOutcome("/x", ApiResult.Failed, "in use")), default);
            await Reply(host, new(ApiResult.Partial));
        });
        Expect(partial.Exit == (CliSyntax.TransientExitCode, true) &&
            partial.Error == Text.Get(TextKey.NoticeGroupNotDone, (TextArg.Count, "1"), (TextArg.Reason, "in use")), "Partial delete: " + partial);

        var version = await Call(["status"], async host => { await PipeFrame.ReadAsync(host, default); await Reply(host, Host(ApiWire.Version + 1)); });
        Expect(version.Exit == (CliSyntax.TransientExitCode, true) && version.Error == Text.Get(TextKey.StatusUnavailable), "Other version: " + version);

        foreach (var words in new string[][] { ["accounts", "connect"], ["pairs", "account", "--pair", "p", "--account", "a", "--path", "/New"],
            ["dropbox", "api", "--account", "a", "--route", "files/delete_v2", "--confirm"] })
        {
            var stopping = await Call(words, async host => {
                await Hello(host);
                await PipeFrame.ReadAsync(host, default);
                await Reply(host, new(ApiResult.NotReady));
            });
            Expect(stopping.Exit == (CliSyntax.TransientExitCode, true) && stopping.Error == Text.Get(TextKey.RequestFailed), $"Not ready, {words[0]}: {stopping}");
        }

        var folder = ClientText.Format(ClientKey.DeviceDetail, ClientText.Get(ClientKey.GoogleDrive), "FolderId");
        foreach (var paused in new[] { false, true })
        {
            var drive = new PairDef("p", "Pair A", "P", "/", PairDef.GoogleDrive, "a", new([], [], Paused: paused), null, null) { RemoteRootId = "FolderId" };
            var line = CommandText.Pair(drive);
            var dropbox = drive with { Provider = OptionKeys.DropboxValue, RemoteRootId = null };
            var expected = Text.Get(TextKey.ResultPairLine, (TextArg.Pair, dropbox.Id), (TextArg.Name, dropbox.Name),
                (TextArg.LocalRoot, dropbox.LocalRoot), (TextArg.DropboxRoot, dropbox.RemoteRoot), (TextArg.Account, dropbox.ConnectionId), (TextArg.FirstRun, string.Empty));
            if (paused) expected = Text.Get(TextKey.ResultPairLinePaused, (TextArg.Value, expected));
            Expect(CommandText.Pair(dropbox) == expected, $"Dropbox pair (paused: {paused}): {expected}");
            Expect(line == expected.Replace($"<-> {drive.RemoteRoot}", $"<- {folder}", StringComparison.Ordinal), $"Drive pair (paused: {paused}): {line}");
        }
        await LostPreview(failures);
        await OddNames(failures);
        await Input(failures);
        RunBoundaries(failures);
        foreach (var period in new[] { ActivityFilter.Retention, "Yesterday" })
            try { ActivityFilter.Days(period); failures.Add("A period without a fixed width got one: " + period); }
            catch (ArgumentOutOfRangeException) { }
        Check.Require(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>A lost answer to a preview is not logged here: the caller of the exchange logs it, as it does every lost answer.</summary>
    private static async Task LostPreview(List<string> failures)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using (LogFiles.OpenApp(folder.FullName))
            {
                var lost = await Call(["settings", "restore", "--path", "P"], async host => { await Hello(host); await PipeFrame.ReadAsync(host, default); });
                if (lost.Exit != (CliSyntax.TransientExitCode, false)) failures.Add("Lost preview: " + lost);
                LogFiles.Result("end", ApiResult.Ok); // Without a line there would be no file.
            }
            var lines = RunLogChecks.ProcessLines(folder.FullName);
            if (lines.Length != 1) failures.Add("A lost preview was logged twice: " + string.Join(" | ", lines));
        }
        finally { folder.Delete(true); }
    }

    /// <summary>A line break or an escape character in a name stays inside its one line, in a refusal and in an answer; a JSON answer is not touched.</summary>
    private static async Task OddNames(List<string> failures)
    {
        const string name = "a\nb\u001b[2J", shown = @"a\nb\u001b[2J";
        string[] api = ["dropbox", "api", "--account", "a", "--route", "files/delete_v2", "--confirm"];
        async Task<Answer> Answered(string[] words, ApiResult result) => await Call(words, async host => {
            await Hello(host);
            await PipeFrame.ReadAsync(host, default);
            await Reply(host, result);
        });
        foreach (var words in new string[][] { ["pairs", "rename", "--pair", "p", "--name", "n"], api })
        {
            var refused = await Answered(words, new(ApiResult.Refused, Reason: name));
            if (refused.Exit != (CliSyntax.UsageExitCode, true) || refused.Error != shown) failures.Add($"Refusal of an odd name, {words[0]}: {refused}");
        }
        // The command refuses this value by itself and names it.
        var value = await Call(["ignores", "set", "--pair", "p", "--rules", name], Hello);
        if (value.Exit != (CliSyntax.UsageExitCode, true) || value.Error != Text.Get(TextKey.InvalidIgnoreFormat, (TextArg.Value, shown))) failures.Add("Refused option value with an odd name: " + value);
        foreach (var words in new string[][] { ["folders", "create", "--account", "a", "--path", "/P", "--name", "n"], ["settings", "save", "--path", "s.json"] })
        {
            var made = await Answered(words, new(ApiResult.Ok, name));
            if (made.Output != shown) failures.Add($"Answer with an odd name, {words[0]}: {made}");
        }
        var local = await Answered(["folders", "create-local", "--local", "P", "--name", name], new(ApiResult.Ok));
        if (local.Output != Path.Combine("P", shown)) failures.Add("Local folder with an odd name: " + local);
        var pair = new PairDef("p", name, "P", "/P", "dropbox", "a", new([], []), null, null);
        var added = await Answered(["pairs", "add", "--name", "n", "--local", "P", "--path", "/P", "--account", "a"], new(ApiResult.Ok, pair));
        if (added.Output != CommandText.Pair(pair with { Name = shown }).Trim()) failures.Add("Added pair with an odd name: " + added);
        var json = await Answered(api, new(ApiResult.Ok, new { name }));
        using var read = JsonDocument.Parse(json.Output);
        if (read.RootElement.GetProperty("name").GetString() != name) failures.Add("A JSON answer changed: " + json);
    }

    /// <summary>An input that its owner leaves open neither holds back a filtered read nor outlives a cancel.</summary>
    private static async Task Input(List<string> failures)
    {
        Check.Require(Console.IsInputRedirected, "Run this check with a redirected input");
        var saved = GetStdHandle(InputHandle);
        using var held = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.None);
        Check.Require(SetStdHandle(InputHandle, held.ClientSafePipeHandle.DangerousGetHandle()), "Could not hold the input open");
        try {
            using var stop = new CancellationTokenSource();
            var plain = Call(["activity"], async host => {
                await Hello(host);
                // Once the command has taken this byte, it is reading its input and waits for the rest.
                held.WriteByte((byte)' ');
                held.WaitForPipeDrain();
                stop.Cancel();
                await PipeFrame.ReadAsync(host, default);
            }, stop.Token);
            try { await plain; failures.Add("A cancelled activity read reported a result"); }
            catch (OperationCanceledException) { }
            catch (TimeoutException late) { failures.Add("Cancel did not stop an activity read that waits for its input: " + late.Message); }
            var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var filtered = Call(["activity", "--pair", "p"], async host => {
                await Hello(host);
                await PipeFrame.ReadAsync(host, default);
                asked.SetResult();
                await Reply(host, new(ApiResult.Refused));
            });
            try { await HostWaits.Comes("a filtered activity read called its host", asked.Task, filtered); }
            catch (TimeoutException late) { failures.Add("A filtered activity read waited for its input: " + late.Message); }
            held.Dispose();
            try { await filtered; }
            catch (TimeoutException late) { failures.Add("A filtered activity read did not end: " + late.Message); }
        } finally { SetStdHandle(InputHandle, saved); }
    }

    private static void RunBoundaries(List<string> failures)
    {
        var run = new RunHistory(RunHistory.AutoSync, LogLine.Automatic, DateTimeOffset.UnixEpoch, RunHistory.Running);
        var end = DateTimeOffset.UnixEpoch.AddSeconds(83);
        var started = LogText.Format(RunEvent.Parse(run.Line()), run.Start);
        var paused = LogText.Format(RunEvent.Parse((run with { Outcome = RunHistory.Paused, Uploads = 2, Failed = 1 }).Line()), end);
        var completed = LogText.Format(RunEvent.Parse((run with { Kind = RunHistory.Repair, Outcome = RunHistory.Completed }).Line()), end);
        var stage = LogText.Format(new(RunEventKind.Stage, nameof(TextKey.StageDropboxPages), "", "", LogLine.EndedOutcome), end);
        foreach (var text in new[] { started, paused, completed, stage })
            if (text.Contains(nameof(RunHistory)) || text.Contains('{') || text.Contains(Text.Get(TextKey.HumanNotMeasured))) failures.Add("Raw log text: " + text);
        if (!started.Contains(RunHistory.AutoSync)) failures.Add("The run start lost its name: " + started);
        if (!paused.Contains("Interrupted  00:01:23") || !paused.Contains(Text.Get(TextKey.HumanOperationUpload) + " 2") ||
            !paused.Contains(Text.Get(TextKey.HumanAttentionFileNotSynced) + " 1")) failures.Add("The run end lost its time or totals: " + paused);
        if (!completed.Contains("Complete  00:01:23")) failures.Add("The completed run lost its time: " + completed);
    }

    private readonly record struct Answer((int?, bool) Exit, string Output, string Error);

    private static async Task<Answer> Call(string[] words, Func<Stream, Task> serve, CancellationToken ct = default)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await Served(serve, client => new CliExchange(client, CliSyntax.Parse(words)!, output, error, ct).Run(), "the command ended: " + string.Join(' ', words));
        return new(exit, output.ToString().Trim(), error.ToString().Trim());
    }

    /// <summary>The two connected ends of a fresh pipe.</summary>
    internal static async Task<(NamedPipeServerStream Host, NamedPipeClientStream Client)> Connected()
    {
        var name = Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try {
            await Check.Within("both ends of the test pipe connected", async ct => {
                var waiting = server.WaitForConnectionAsync(ct);
                await client.ConnectAsync(ct);
                await waiting;
            });
            return (server, client);
        } catch {
            client.Dispose();
            server.Dispose();
            throw;
        }
    }

    /// <summary>Runs a client against a host that serve plays on the other end of the pipe, until the client is done.</summary>
    internal static async Task<T> Served<T>(Func<NamedPipeServerStream, Task> serve, Func<NamedPipeClientStream, Task<T>> run, string awaited = "the client was done with its host")
    {
        var (server, client) = await Connected();
        var serving = Task.Run(async () => {
            try { await serve(server); server.WaitForPipeDrain(); }
            catch (IOException) { }
            finally { server.Dispose(); }
        });
        try { return await HostWaits.Comes(awaited, run(client)); }
        finally { client.Dispose(); await HostWaits.Comes("the host's end of the test pipe closed", serving); }
    }

    private static async Task Hello(Stream host) { await PipeFrame.ReadAsync(host, default); await Reply(host, Host(ApiWire.Version)); }
    private static ApiResult Host(int version) => new(ApiResult.Ok, new HostInfo("i", version, [], HostInfo.Ready, null, 1));
    private static Task Reply(Stream host, ApiResult result) => PipeFrame.WriteAsync(host, ApiWire.ResultFrame(result), default);

    // winbase.h STD_INPUT_HANDLE.
    private const int InputHandle = -10;
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetStdHandle(int which);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetStdHandle(int which, nint handle);
}
