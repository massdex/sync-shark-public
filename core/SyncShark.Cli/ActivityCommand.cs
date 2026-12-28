using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Cli;

/// <summary>Reads one page of file changes: today's, or the older one whose bookmark is piped in. Another device is asked for its activity before its first page.</summary>
internal static class ActivityCommand
{
    internal static async Task RunAsync(CliCalls calls, CliInvocation cmd, TextWriter output, CancellationToken ct)
    {
        var request = await PipedAsync(cmd, ct) ?? Today(cmd);
        var asked = request is { Action: ActivityRead.Open, Device: { } device } ? await Ask(calls, request, device) : ApiResult.Success;
        var result = await calls.Stream(cmd.CommandKey, request, _ => Task.CompletedTask);
        if (result.Status is ApiResult.Ok or ApiResult.Partial)
            await output.WriteLineAsync(JsonSerializer.Serialize(CliCalls.Value<ActivityPage>(result), ApiWire.Json));
        if (!result.IsOk()) throw new CallFailed(result);
        if (!asked.IsOk()) throw new CallFailed(asked);
    }

    // What arrived earlier is still shown when only part of the rest came.
    private static async Task<ApiResult> Ask(CliCalls calls, ActivityRequest request, string device)
    {
        if (request.Account is not { } account) throw new CallFailed(new(ApiResult.Invalid, Refusal: TextKey.DeviceAccountRequired));
        var asked = await calls.Stream(nameof(DeviceFollow), new DeviceFollow(account, device, request.Query.Since, Ask: true, Once: true), _ => Task.CompletedTask);
        return asked.Status is ApiResult.Ok or ApiResult.Partial ? asked : throw new CallFailed(asked);
    }

    private static ActivityRequest Today(CliInvocation cmd)
    {
        var (since, until) = ActivityFilter.Bounds(DateTime.Today, ActivityFilter.Days(ActivityFilter.DefaultPeriod));
        var query = new ActivityQuery(since, until, ActivityFilter.DefaultShow, cmd.Value(OptionKeys.Search) ?? string.Empty, [], []);
        return new(ActivityRead.Open, query, cmd.Value(OptionKeys.Account), cmd.Value(OptionKeys.Pair), Device: cmd.Value(OptionKeys.Device));
    }

    // A bookmark carries its own selection, so a read with filters never takes one from the input.
    private static async Task<ActivityRequest?> PipedAsync(CliInvocation cmd, CancellationToken ct)
    {
        if (cmd.Values.Count != 0 || !Console.IsInputRedirected) return null;
        using var input = Console.OpenStandardInput();
        var buffer = new byte[PipeFrame.MaximumPayload + 1];
        // A console or pipe read ignores its token, so the wait for it takes the cancel instead.
        int length = await input.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken: ct).AsTask().WaitAsync(ct);
        if (length == 0) return null;
        if (length > PipeFrame.MaximumPayload) throw new CallFailed(new(ApiResult.Invalid));
        ActivityRequest request;
        try
        {
            using var doc = JsonDocument.Parse(buffer.AsMemory(0, length), new JsonDocumentOptions { AllowDuplicateProperties = false });
            request = ApiWire.Input<ActivityRequest>(doc.RootElement);
        }
        catch (JsonException) { throw new CallFailed(new(ApiResult.Invalid)); }
        return request is { Action: ActivityRead.Older, Prefix: null, Growth: null, Anchor: not null, Positions: not null }
            ? request
            : throw new CallFailed(new(ApiResult.Invalid));
    }
}
