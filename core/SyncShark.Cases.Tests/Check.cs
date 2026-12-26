using System.Text.Json.Nodes;

namespace SyncShark.Cases.Tests;

/// <summary>A named check and the assertion used by the runner.</summary>
public sealed record Check(string Name, Func<Task> Run)
{
    /// <summary>Fails the check with the message unless the condition holds.</summary>
    public static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    /// <summary>What the device lacks for a part of the running check; the runner then does not call the check passed.</summary>
    internal static string? Missing { get; set; }

    /// <summary>Runs independent checks and reports all their failures together, so the first one hides none of the others.</summary>
    internal static async Task All(params Check[] checks)
    {
        List<string> failures = [];
        foreach (var check in checks)
            try { await check.Run(); }
            catch (Exception error) { failures.Add($"{check.Name}: {error}"); }
        Require(failures.Count == 0, $"{failures.Count} of {checks.Length} failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    /// <summary>Changes a saved copy of the settings as text, for what the app under check would not write itself.</summary>
    internal static void Edit(string path, Action<JsonNode> change)
    {
        var root = JsonNode.Parse(File.ReadAllText(path))!;
        change(root);
        File.WriteAllText(path, root.ToJsonString());
    }

    /// <summary>Only ends a wait for something that never comes; a passing check ends on the event it waits for. 30 s is the longest limit the checks had before they shared this one.</summary>
    internal static readonly TimeSpan HangLimit = TimeSpan.FromSeconds(30);

    /// <summary>Runs a wait under <see cref="HangLimit"/>; when it runs out, the failure says what never came and the state it was left in.</summary>
    internal static async Task Within(string awaited, Func<CancellationToken, Task> wait, CancellationToken ct = default, Func<string>? state = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(HangLimit);
        try { await wait(deadline.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        { throw new TimeoutException($"Not within {HangLimit}: {awaited}{(state == null ? "" : ": " + state())}"); }
    }
}
