using Android.App;
using SyncShark.Android.Storage;

namespace SyncShark.Android.Tests;

// Only the synthetic external tree moves out of Android/data. TestStorage still owns both lifetimes.
internal sealed class SharedStorage(Context context) : ContextWrapper(context)
{
    /// <summary>Place the disposable tree on the same volume as a user-selected pair.</summary>
    public override Java.IO.File GetExternalFilesDir(string? type) => new(FolderAccess.SharedRoot);

    // Only the API 30 emulator's primary user is used for these fixtures.
    internal static Task ExecuteLower(Instrumentation runner, string root, string operation)
    {
        var lower = Path.Combine("/data/media/0", Path.GetRelativePath(FolderAccess.SharedRoot, root));
        return Execute(runner, root, $"su 0 nsenter -t 1 -m -- sh -c 'cd \"{lower}\" && {operation}'");
    }

    internal static async Task Execute(Instrumentation runner, string root, string operation)
    {
        // UiAutomation tokenizes on whitespace, not shell quotes. Keep the script in one argument.
        var script = $"cd '{root}' && {operation} && echo OK";
        var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(script));
        using var result = runner.UiAutomation!.ExecuteShellCommand("sh -c echo${IFS}" + encoded + "|base64${IFS}-d|sh");
        using var descriptor = new Microsoft.Win32.SafeHandles.SafeFileHandle((IntPtr)result!.Fd, ownsHandle: false);
        using var stream = new StreamReader(new FileStream(descriptor, FileAccess.Read));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
        var output = await stream.ReadToEndAsync(deadline.Token).WaitAsync(deadline.Token);
        Check.Require(output.Trim() == "OK", $"Instrumentation shell failed: {operation}: {output}");
    }

    internal static void Report(Instrumentation runner, string text)
    {
        using var status = new global::Android.OS.Bundle();
        status.PutString("stream", text + "\n");
        runner.SendStatus(0, status);
    }
}
