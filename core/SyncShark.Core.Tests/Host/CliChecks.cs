extern alias cli;
using System.Text.Json;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SyncShark.Core.Tests.Dropbox;
using cli::SyncShark.Cli.Shared;
using Client = cli::SyncShark.Cli.Cli;

namespace SyncShark.Core.Tests.Host;

/// <summary>Contract checks for Cli.</summary>
public static class CliChecks
{
    /// <summary>Verifies the Cli contract through the module surface.</summary>
    public static async Task Run()
    {
        // Help is driven from the catalog: every published usage is an exact help line (matches Layout/CliParityChecks).
        var help = CliSyntax.Help().Split(Environment.NewLine);
        Check.Require(help.Take(2).SequenceEqual(new[]{"pairs list", "  List the configured pairs."}), "help changed the first usage or its indented effect");
        using var stream = typeof(Text).Assembly.GetManifestResourceStream(ResourceNames.Cli)
            ?? throw new InvalidDataException(ResourceNames.Cli);
        using var document = JsonDocument.Parse(stream);
        var usages = document.RootElement.GetProperty("commands").EnumerateArray()
            .Select(row => row.GetProperty("usage").GetString()!).ToArray();
        Check.Require(usages.Length > 0 && usages.Distinct().Count() == usages.Length, "empty or duplicate command registry");
        foreach (var usage in usages)
            Check.Require(help.Contains(usage, StringComparer.Ordinal), "help missing usage line: " + usage);

        Check.Require(CliSyntax.Parse(["update", "--confirm", "--confirm"]) == null &&
            CliSyntax.Parse(["update", "--pair", "p"]) == null, "Update accepted an extra option");
        Check.Require(CliSyntax.Parse(["dropbox","api","--route","files/download"]) == null &&
            CliSyntax.Parse(["dropbox","api","--account","a","--route","files/upload","--token","x"]) == null &&
            CliSyntax.Parse(["dropbox","routes","--confirm"]) == null,"Dropbox commands accepted an incomplete request or extra flag");
        await Update();

        // Parsing is catalogue-driven: a full invocation keeps its option values and flags.
        var parsed = CliSyntax.Parse(["pairs", "exclude", "--pair", "p1", "--rel", "Child"]);
        Check.Require(parsed is not null, "valid pairs exclude did not parse");
        Check.Require(parsed!.Value("Pair") == "p1" && parsed.Value("Keep") == null &&
            parsed.Value("Rel") == "Child", "option values lost");
        Check.Require(CliSyntax.Parse(["cancel-repair"]) == null && CliSyntax.Parse(["cancel-repair","--pair","p"]) is {} cancel &&
            CliSyntax.Method(cancel.CommandKey) == "pair.cancelRepair", "Cancel must name one pair");
        Check.Require(CliSyntax.Parse(["repair", "--pair", "p", "--show-files"])!.Flag(OptionKeys.ShowFiles), "flag lost");

        Check.Require(CliSyntax.Parse(["bogus"]) is null, "unknown command accepted");
        Check.Require(CliSyntax.Parse(["status", "--pair"]) is null, "missing option value accepted");
        Check.Require(CliSyntax.Parse(["pairs", "remove"]) is null, "missing required option accepted");
        Check.Require(CliSyntax.Parse(["pairs", "exclude", "--pair", "p", "--keep", "everywhere", "--rel", "x"]) is null,
            "invalid choice value accepted");
        Check.Require(CliSyntax.Parse(["notices", "exclude", "--pair", "p", "--rel", "x", "--keep", "pc"], out var reason) is null &&
            reason == Text.Get(TextKey.NoticeKeepPcRefused), "Missing notice exclusion reason");
        Check.Require(CliSyntax.Parse(["status", "--nope"]) is null, "unknown option accepted");

        string[] create = ["folders", "create-local"];
        Check.Require(CliSyntax.Parse([..create, "--local", @"C:\Parent", "--name", "Child"])?.CommandKey == CommandKeys.FoldersCreateLocal &&
            CliSyntax.Parse([..create, "--local", @"C:\Parent"]) == null && CliSyntax.Parse([..create, "--name", "Child"]) == null,
            "Local creation requires both a parent and a name");

        // the CLI's own send decision (the branch RunAsync uses) reaches HostNotRunning for a non-log read
        // when the result is definite pre-send absence (null ExitCode); it must not start the host or re-send.
        static Task<(int? ExitCode, bool ReceivedExit)> NeverSend(CancellationToken c) =>
            throw new InvalidDataException("absent read must not send again");
        static Task<int> NeverStart(CancellationToken c) =>
            throw new InvalidDataException("absent read must not start the host");
        using var absent = new StringWriter();
        var absentCode = await Client.ResolveSend(CliSyntax.Parse(["status"])!, (null, false), absent, NeverSend, NeverStart, default);
        Check.Require(absentCode == CliSyntax.HostAbsentExitCode, "absent read must report a non-zero exit");
        Check.Require(absent.ToString().Contains(Text.Get(TextKey.HostNotRunning), StringComparison.Ordinal),
            "absent read did not reach HostNotRunning through the CLI decision");
        Check.Require(!absent.ToString().Contains(Text.Get(TextKey.StatusUnavailable), StringComparison.Ordinal),
            "absent read rendered the generic unavailable status");

        foreach (var args in new[] { new[] {"bin", "empty"}, new[] {"online-only", "list"}, new[] {"online-only", "list", "--pair", "p"} }) {
            using var list = new StringWriter();
            var code = await Client.ResolveSend(CliSyntax.Parse(args)!, (null, false), list, NeverSend, NeverStart, default);
            Check.Require(code == CliSyntax.HostAbsentExitCode && list.ToString().TrimEnd() == Text.Get(TextKey.HostNotRunning),
                "Read-only invocation did not report host absence");
        }
        Check.Require(await Client.ResolveSend(CliSyntax.Parse(["host","stop"])!, (null,false), absent, NeverSend, NeverStart, default) == 0, "absent host stop must already be complete");

        // a received command result, even a failure, is terminal; a lost reply (non-null exit, not received) is
        // not replayed.
        Check.Require(await Client.ResolveSend(CliSyntax.Parse(["repair", "--pair", "pair-a"])!, (5, true), new StringWriter(), NeverSend, NeverStart, default) == 5,
            "received command failure was not preserved as terminal");
        Check.Require(await Client.ResolveSend(CliSyntax.Parse(["repair", "--pair", "pair-a"])!, (2, false), new StringWriter(), NeverSend, NeverStart, default) == 2,
            "a lost reply was replayed");

        // on definite absence an eligible command may start the host and send exactly once.
        var started = 0;
        var resent = 0;
        Task<int> Start(CancellationToken c) { started++; return Task.FromResult(0); }
        Task<(int? ExitCode, bool ReceivedExit)> SendAgain(CancellationToken c) { resent++; return Task.FromResult<(int? ExitCode, bool ReceivedExit)>((7, true)); }
        var mutationCode = await Client.ResolveSend(CliSyntax.Parse(["repair", "--pair", "pair-a"])!, (null, false), new StringWriter(), SendAgain, Start, default);
        Check.Require(started == 1 && resent == 1 && mutationCode == 7, "absent mutation did not start and send exactly once");
    }

    private static async Task Update()
    {
        Check.Require(Text.Get(TextKey.UpdateLaunched) == "Setup started.", "Unexpected CLI setup confirmation");
        var stamp = typeof(Client).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        var current = Version.Parse(stamp.Split('+')[0]);
        var newer = new Version(current.Major, current.Minor, current.Build + 1);
        var scratch = Directory.CreateTempSubdirectory();
        try {
            await CheckOffer(current, true, TextKey.UpdateCurrent);
            await CheckOffer(new Version(0, 0, 0), true, TextKey.UpdateOlder);
            await CheckOffer(newer, false, TextKey.UpdateAvailable);
            Check.Require(!scratch.EnumerateFileSystemInfos().Any(), "Preview or non-upgrade staged a file");
            await CheckOffer(newer, true, TextKey.UpdateAvailable, obstruct: true);
            await CheckOffer(newer, true, TextKey.UpdateAvailable);
            using var stopped = new CancellationTokenSource(); stopped.Cancel();
            using var error = new StringWriter();
            var code = await Client.RunAsync(["update", "--confirm"], new LogFiles(), TextWriter.Null, error, stopped.Token);
            Check.Require(code == CliSyntax.TransientExitCode && error.ToString().Trim() == new OperationCanceledException(stopped.Token).Message,
                "Cancelled update did not take the local command path");
        } finally { scratch.Delete(true); }

        async Task CheckOffer(Version version, bool confirm, TextKey status, bool obstruct = false)
        {
            var setup = $"SyncShark-Setup-v{version}-{RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}.exe";
            var image = "unsigned"u8.ToArray();
            var sums = $"{Convert.ToHexString(SHA256.HashData(image))}  {setup}\n";
            var prefix = $"https://github.com/massdex/sync-shark-releases/releases/download/v{version}/";
            var calls = new List<string>();
            using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((request, _) => {
                calls.Add(request.RequestUri!.AbsoluteUri);
                if (calls.Count == 1) return DropboxProviderChecks.Json(JsonSerializer.Serialize(new {
                    tag_name = $"v{version}", draft = false, prerelease = false, body = "Release notes",
                    assets = new[] { setup, "SHA256SUMS" }.Select(name => new {
                        name, size = name == setup ? image.Length : sums.Length, browser_download_url = prefix + name }) }));
                if (obstruct && calls.Count == 3) {
                    File.WriteAllText(Path.Combine(scratch.EnumerateDirectories().Single().FullName, "other"), "foreign");
                    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
                }
                return Task.FromResult(new HttpResponseMessage { Content = calls.Count == 2 ? new StringContent(sums) : new ByteArrayContent(image) });
            }));
            using var output = new StringWriter(); using var error = new StringWriter();
            var invocation = CliSyntax.Parse(confirm ? ["update", "--confirm"] : ["update"])!;
            var logs = Directory.CreateTempSubdirectory(); int result; string[] lines;
            try {
                using (LogFiles.OpenApp(logs.FullName)) {
                    result = await cli::SyncShark.Cli.UpdateCommand.RunAsync(invocation, new ReleaseUpdates(http, scratch.FullName), output, error, default);
                    if (!confirm) LogFiles.Result("preview", "ok"); // A preview writes nothing, so no file would exist.
                }
                lines = RunLogChecks.ProcessLines(logs.FullName);
            } finally { logs.Delete(true); }
            var expected = Text.Get(status, (TextArg.Value, version.ToString()));
            if (status == TextKey.UpdateAvailable) expected += Environment.NewLine + "Release notes";
            Check.Require(output.ToString().TrimEnd() == expected, "Unexpected update preview or false launch claim");
            var requests = new List<string> { "https://api.github.com/repos/massdex/sync-shark-releases/releases/latest" };
            var download = confirm && status == TextKey.UpdateAvailable;
            if (download) requests.AddRange([prefix + "SHA256SUMS", prefix + setup]);
            Check.Require(calls.SequenceEqual(requests) && result == (download ? CliSyntax.TransientExitCode : CliSyntax.SuccessExitCode),
                "Unexpected update request or result");
            var cause = obstruct ? nameof(HttpRequestException) + ": " : nameof(InvalidDataException) + ": ";
            Check.Require(lines.Length == 1 && lines[0].Contains(download ? cause : confirm ? "\tUpdate\t" : "\tpreview\t", StringComparison.Ordinal),
                "A failed installation is not one log line with its cause: " + string.Join(" | ", lines));
            var diagnostic = error.ToString().TrimEnd();
            if (obstruct) Check.Require(diagnostic.StartsWith(Text.Get(TextKey.UpdateOffline) + Environment.NewLine +
                Text.Get(TextKey.UpdateCleanup, (TextArg.Message, "")), StringComparison.Ordinal), "Cleanup hid the original failure");
            else Check.Require(diagnostic == (download ? Text.Get(TextKey.UpdateInvalid) : ""), "Unexpected update diagnostic");
        }
    }
}
