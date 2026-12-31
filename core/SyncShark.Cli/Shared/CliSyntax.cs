using System.Text.Json;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared;

/// <summary>Both executables parse and describe the same embedded command catalog.</summary>
public static class CliSyntax
{
    /// <summary>Exit code a definite pre-send host absence reports; a read renders HostNotRunning, a mutation may start the host.</summary>
    public const int HostAbsentExitCode = 3;

    /// <summary>A usage error (unknown command, missing or invalid option).</summary>
    public const int UsageExitCode = 2;

    /// <summary>A successful command.</summary>
    public const int SuccessExitCode = 0;

    /// <summary>A transient failure, such as a lost host reply.</summary>
    public const int TransientExitCode = 1;

    private sealed record Option(string Key, string Flag, bool TakesValue, string[] Values);
    private sealed record Command(string Key, string CommandText, string Usage, string Effect, string[] Options, string[] Choices);
    private static readonly (Command[] Commands, Dictionary<string, Option> Options, Dictionary<string,string> Methods, HashSet<string> Reads) Catalog = Load();

    private static (Command[], Dictionary<string, Option>, Dictionary<string,string>, HashSet<string>) Load()
    {
        using var doc = EmbeddedJson.Load(typeof(Text).Assembly, ResourceNames.Cli);
        var root = doc.RootElement;
        static string Word(JsonElement e, string key) => e.GetProperty(key).GetString() ?? throw new InvalidDataException(ResourceNames.Cli);
        static string[] Words(JsonElement e, string key) => e.GetProperty(key).EnumerateArray()
            .Select(v => v.GetString() ?? throw new InvalidDataException(ResourceNames.Cli)).ToArray();
        var commands = root.GetProperty("commands").EnumerateArray().Select(e => new Command(Word(e, "key"),
            Word(e, "command"), Word(e, "usage"), Word(e, "effect"), Words(e, "options"),
            e.TryGetProperty("choices", out _) ? Words(e, "choices") : [])).ToArray();
        var options = root.GetProperty("options").EnumerateArray().Select(e => new Option(Word(e, "key"),
            Word(e, "flag"), e.GetProperty("takesValue").GetBoolean(), Words(e, "values"))).ToDictionary(o => o.Flag, StringComparer.Ordinal);
        var reads = root.GetProperty("operations").EnumerateArray().Where(e => !CliCatalogResource.ChangesState(Word(e, "kind")))
            .SelectMany(e => Words(e, "cli")).ToHashSet(StringComparer.Ordinal);
        return (commands, options, CliCatalogResource.Methods(root), reads);
    }

    /// <summary>The Drive service word shared by the command line and desktop.</summary>
    public static string GoogleService { get; } = Catalog.Options.Values.Single(o => o.Key == OptionKeys.Service)
        .Values.Single(value => value != OptionKeys.DropboxValue);

    /// <summary>Each usage is a full line, followed by its catalog description.</summary>
    public static string Help() => string.Join(Environment.NewLine, Catalog.Commands.Select(c => c.Usage + Environment.NewLine +
        Text.Get(TextKey.CliHelpEffectLine, (TextArg.Value, c.Effect))));

    /// <summary>Match the longest exact command and accept only the options declared in its usage.</summary>
    public static CliInvocation? Parse(string[] args) => Parse(args, out _);

    /// <summary>Reports when an item action is missing its mandatory target.</summary>
    public static CliInvocation? Parse(string[] args, out string? problem)
    {
        problem = null;
        Command? command = null;
        var count = 0;
        foreach (var row in Catalog.Commands)
        {
            var words = row.CommandText.Split(' ');
            if (words.Length > count && args.AsSpan().StartsWith(words)) { command = row; count = words.Length; }
        }
        if (command is null) return null;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var flags = new HashSet<string>(StringComparer.Ordinal);
        for (var i = count; i < args.Length; i++)
        {
            if (!Catalog.Options.TryGetValue(args[i], out var option) || !command.Options.Contains(option.Key)) return null;
            if (!option.TakesValue) { if (!flags.Add(option.Key)) return null; continue; }
            if (++i == args.Length || Catalog.Options.ContainsKey(args[i]) ||
                (option.Values.Length != 0 && !option.Values.Contains(args[i])) || !values.TryAdd(option.Key, args[i])) return null;
        }
        var isPreview = false;
        foreach (var option in Catalog.Options.Values)
        {
            if (!command.Options.Contains(option.Key) || values.ContainsKey(option.Key) || flags.Contains(option.Key)) continue;
            if (!command.Usage.Contains("[" + option.Flag, StringComparison.Ordinal))
            {
                if (option.Key == OptionKeys.Rel) problem = Text.Get(TextKey.NoticePathRequired, (TextArg.Value, command.CommandText));
                return null;
            }
            if (option.Key == OptionKeys.Confirm || command.Key == CommandKeys.SettingsIgnores && option.Key == OptionKeys.Rules)
                isPreview = true;
        }
        return Accepts(command, values, ref problem) ? new CliInvocation(command.Key, values, flags, isPreview, command.Choices) : null;
    }

    private static bool Accepts(Command command, Dictionary<string, string> values, ref string? problem)
    {
        if (command.Key == CommandKeys.SettingsBinDays && WholeNumber(values[OptionKeys.Days]) == null) return false;
        if (command.Key == CommandKeys.SettingsBinLimit && values[OptionKeys.Gigabytes] != OptionKeys.NoneValue && WholeNumber(values[OptionKeys.Gigabytes]) == null) return false;
        // The usage brackets each flag on its own, but one of them has to be there, and a folder answers for one pair.
        if (command.Key == CommandKeys.SettingsStartWithWindows && values.Count == 0) return false;
        if (command.Key == CommandKeys.SettingsRestore && values.ContainsKey(OptionKeys.Pair) != values.ContainsKey(OptionKeys.Local)) return false;
        if (command.Key == CommandKeys.NoticesExclude && values.GetValueOrDefault(OptionKeys.Keep) == OptionKeys.PcValue) {
            problem = Text.Get(TextKey.NoticeKeepPcRefused);
            return false;
        }
        if(command.Key==CommandKeys.DrivesEnable && (values[OptionKeys.Letter].Length!=1 || !char.IsAsciiLetter(values[OptionKeys.Letter][0])))return false;
        if (command.Key == CommandKeys.FoldersCreate) {
            try { new Api.CreateFolder(values[OptionKeys.Account],values[OptionKeys.Path],values[OptionKeys.Name]).DropboxPath(); }
            catch (ArgumentException e) { problem = e.Message; return false; }
        }
        return true;
    }

    /// <summary>Reads a whole number of at least 1, written in digits alone; anything else is null.</summary>
    public static int? WholeNumber(string text) => int.TryParse(text, System.Globalization.NumberStyles.None,
        System.Globalization.CultureInfo.InvariantCulture, out var number) && number > 0 ? number : null;

    internal static string Verb(string key) => Catalog.Commands.First(c => c.Key == key).CommandText;
    internal static string Effect(string key) => Catalog.Commands.First(c => c.Key == key).Effect;
    internal static string Method(string key) => Catalog.Methods[key];

    /// <summary>Identifies read commands that report an absent host instead of starting it.</summary>
    public static bool IsRead(string key) => Catalog.Reads.Contains(key);
}
