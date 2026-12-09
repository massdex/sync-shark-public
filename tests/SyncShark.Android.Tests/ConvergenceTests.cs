using Android.App;
using Android.OS;
using Android.Runtime;
[assembly: UsesPermission(global::Android.Manifest.Permission.ManageExternalStorage)]
namespace SyncShark.Android.Tests;

/// <summary>Emulator instrumentation entry point; reports all independent failures and each excluded case.</summary>
[Instrumentation(Name = "runner.AndroidChecks", TargetPackage = "io.massdex.syncshark.tests")]
public sealed class ConvergenceTests : Instrumentation
{
    public ConvergenceTests() { }
    public ConvergenceTests(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

    public override void OnCreate(Bundle? arguments) { base.OnCreate(arguments); Start(); }
    public override async void OnStart()
    {
        try { await Task.Run(RunSuite); }
        catch (Exception e) { var error = new Bundle(); error.PutString("stream", e.ToString()); Finish(Result.Canceled, error); }
    }

    private async Task RunSuite()
    {
        var result = new Bundle();
        var failures = new List<string>();
        var skipped = new List<string>();
        async Task Run(string id, Func<Task> test)
        {
            try { await test().ConfigureAwait(false); }
            catch (Exception e) { failures.Add(id + ": " + e); }
        }
        var rows = Cases.Rows.Concat(CasesB.Rows).Concat(new[] { 2, 3, 4 }.SelectMany(cap => Cases.FolderOperations().Select(row => row with { TurnSize = cap }))).ToArray();
        Check.Require(rows.Length != 0, "No shared cases available");
        foreach (var row in rows)
        {
            if (WindowsOnly.Reason(row) is { } reason) { skipped.Add(row.Id + ": " + reason); continue; }
            await Run($"{row.Id} cap={row.TurnSize?.ToString() ?? "default"}", () =>
                new World(row.World, 0, clock => new AndroidFixture(TargetContext!, clock)).RunAsync(row, CancellationToken.None));
        }
        foreach (var scenario in new[] { "occupied target", "failed bin copy", "full bin", "changed upload" })
            await Run(scenario, async () => { using var disk = new TestStorage(TargetContext!); await LocalSafetyTests.Run(disk, TargetContext!, scenario); });
        await Run("interrupted Save and Sync again", async () => { await using var world = new TestHost(TargetContext!); await FolderSettingsTests.InterruptedSave(world); });
        foreach (var interruption in new[] { "cursor", "root", "permission", "volume" })
            await Run("walk interrupted: " + interruption, async () => { await using var world = new TestHost(TargetContext!); await StartupCursorTests.Run(world, interruption); });
        foreach (var boundary in new[] { "walk", "download", "recycle", "record" })
            await Run("kill " + boundary, () => CrashProbe.Restart(TargetContext!, boundary));
        foreach (var entry in skipped) global::Android.Util.Log.Info("SyncTests", "SKIP " + entry);
        foreach (var entry in failures) global::Android.Util.Log.Error("SyncTests", entry);
        result.PutString("stream", string.Join("\n", skipped.Select(s => "SKIP " + s).Concat(failures.Select(s => "FAIL " + s))));
        Finish(failures.Count == 0 ? Result.Ok : Result.Canceled, result);
    }
}
