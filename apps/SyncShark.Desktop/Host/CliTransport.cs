using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.Host;

/// <summary>Executes one installed CLI child per invocation, without a shell or shared process state.</summary>
internal sealed class CliTransport(string executable, string missingMessage)
{
    internal static string InstalledPath => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), @"Massdex\SyncShark\active\syncshark.exe");

    internal Task<CommandReply> RunAsync(IReadOnlyList<string> arguments, Action<string>? line = null,
        CancellationToken cancellation = default) => Task.Run(async () =>
    {
        if (cancellation.IsCancellationRequested) return new CommandReply(-1, "", "", ReplyState.Lost);
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var key in start.Environment.Keys.Where(key =>
            key.Equals("HTTPS_PROXY", StringComparison.OrdinalIgnoreCase) ||
            key.Equals("HTTP_PROXY", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);

        using var child = new Process { StartInfo = start };
        try { child.Start(); }
        catch (Win32Exception error) when (error.NativeErrorCode is 2 or 3)
        {
            return new CommandReply(-1, "", missingMessage, ReplyState.NotSent);
        }
        catch (Win32Exception error) { return new CommandReply(-1, "", error.Message, ReplyState.NotSent); }

        void StopChild()
        {
            try { child.Kill(); } catch (InvalidOperationException) when (child.HasExited) { }
            catch (Win32Exception) when (child.HasExited) { }
        }
        using var stop = cancellation.Register(StopChild);
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        try
        {
            await Task.WhenAll(ReadAsync(child.StandardOutput, stdout, line, cancellation),
                ReadAsync(child.StandardError, stderr, null, cancellation), child.WaitForExitAsync(cancellation));
            return new CommandReply(child.ExitCode, stdout.ToString(), stderr.ToString(),
                cancellation.IsCancellationRequested ? ReplyState.Lost : ReplyState.Received);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        {
            // Never kill the tree: a host started by this CLI is independent. Do not replay.
            StopChild();
            await child.WaitForExitAsync();
            return new CommandReply(child.ExitCode, stdout.ToString(), stderr + error.Message, ReplyState.Lost);
        }
    });

    // Keep at most 64 Ki characters per stream plus a marker, including for unterminated lines.
    private const int TailLimit = 64 * 1024;
    private static async Task ReadAsync(StreamReader reader, StringBuilder tail, Action<string>? line, CancellationToken token)
    {
        var buffer = new char[4096];
        var begin = 0;
        bool truncated = false;
        try
        {
            int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory(), token)) != 0)
            {
                var offset = tail.Length;
                tail.Append(buffer, 0, count);
                if (line != null)
                    for (int i = 0; i < count; i++)
                        if (buffer[i] == '\n')
                        {
                            int end = offset + i;
                            if (end > begin && tail[end - 1] == '\r') end--;
                            line(tail.ToString(begin, end - begin));
                            begin = offset + i + 1;
                        }
                if (tail.Length <= TailLimit) continue;
                int removed = tail.Length - TailLimit;
                tail.Remove(0, removed);
                begin = Math.Max(0, begin - removed);
                truncated = true;
            }
            if (line != null && begin < tail.Length) line(tail.ToString(begin, tail.Length - begin));
        }
        finally { if (truncated) tail.Insert(0, DesktopText.Get("CliTruncated") + Environment.NewLine); }
    }
}
