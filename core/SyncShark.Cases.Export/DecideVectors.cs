using System.Text.Json.Nodes;
using SyncShark.Core.Decide;
using SyncShark.Cases.Tests.Decide;

namespace SyncShark.Cases.Export;

/// <summary>Writes the shared decision examples, each with the answer its table expects.</summary>
internal static class DecideVectors
{
    public static JsonObject Build() => new()
    {
        ["decider"] = Json.Array(DecideCases.Decisions.Select(c => new JsonObject { ["id"] = Json.Text(c.Id), ["input"] = InputJson(c.Input), ["result"] = StepJson(c.Expected) })),
        ["move_rule"] = Json.Array(DecideCases.Moves().Select(Move)),
        ["time_rules"] = Json.Array(DecideCases.Times().Select(Time)),
    };

    private static JsonObject Move(MoveCase c) => new()
    {
        ["id"] = Json.Text(c.Id),
        ["input"] = new JsonObject { ["from"] = ContractJson.Row(c.From), ["to"] = ContractJson.Row(c.To), ["moved_on"] = Json.Text(c.MovedOn.ToString()), ["moved_twice"] = JsonValue.Create(c.MovedTwice) },
        ["result"] = new JsonObject { ["move"] = c.Move is { } move ? StepJson(move) : null, ["note"] = Json.Text(c.Note) },
    };

    private static JsonObject Time(TimeCase c)
    {
        var args = new JsonObject();
        foreach (var (name, value) in c.Arguments) args[name] = Value(value);
        return new() { ["id"] = Json.Text(c.Id), ["call"] = Json.Text(c.Rule), ["args"] = args, ["result"] = Value(c.Expected) };
    }

    private static JsonNode? Value(object? value) => value switch
    {
        null => null,
        DateTimeOffset time => Json.Time(time),
        ValueTuple<TimeSpan, TimeSpan> clock => ContractJson.Clock(clock),
        TimeOrder order => Json.Text(order.ToString()),
        bool answer => JsonValue.Create(answer),
        long seconds => Json.Ticks(seconds),
        _ => throw new NotSupportedException(value.GetType().FullName),
    };

    private static JsonObject InputJson(DecideInput input) => new()
    {
        ["row"] = ContractJson.Row(input.Row),
        ["first"] = ContractJson.Range(input.First),
        ["now"] = Json.Time(input.Now),
        ["local_hash"] = Json.Text(input.LocalHash),
        ["is_deleted_name"] = JsonValue.Create(input.IsDeletedName),
        ["deletion"] = input.Deletion is { } deletion ? ContractJson.Deletion(deletion) : null,
        ["clock"] = ContractJson.Clock(input.Clock),
        ["case_rename_suffix"] = Json.Text(input.CaseRenameSuffix),
        ["want_online"] = JsonValue.Create(input.WantOnline),
    };

    private static JsonObject StepJson(Step step) => new()
    {
        ["op"] = Json.Text(step.Op.ToString()),
        ["target"] = Json.Text(step.Target),
        ["note"] = Json.Text(step.Note),
        ["other_path"] = Json.Text(step.Other?.Path),
    };
}
