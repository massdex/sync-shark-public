using System.Globalization;
using System.Reflection;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Text;

/// <summary>
/// The one owner of user-visible Desktop wording. Text lives in Text/desktop-strings.json; code and
/// XAML ask this module by key, so a wording change never needs a code or view edit (R16).
/// </summary>
public static class DesktopText
{
    private const string ResourceName = "Massdex.SyncShark.Desktop.Text.desktop-strings.json";
    private static readonly IReadOnlyDictionary<string, string> Strings = Load();

    /// <summary>The wording for one key, or the key itself when it is missing.</summary>
    public static string Get(string key)
    {
        return Strings.TryGetValue(key, out var value) ? value : key;
    }

    /// <summary>The wording for one key with its arguments formatted.</summary>
    public static string Format(string key, params object?[] arguments)
    {
        return string.Format(CultureInfo.CurrentCulture, Get(key), arguments);
    }

    /// <summary>Shows the provider's display name when known, otherwise its stable connection ID.</summary>
    internal static string AccountLabel(IReadOnlyDictionary<string,string>? names,string id) => names?.GetValueOrDefault(id) ?? id;

    private static IReadOnlyDictionary<string, string> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The Desktop strings resource is missing.");
        using var document = JsonDocument.Parse(stream);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            values[property.Name] = property.Value.GetString() ?? string.Empty;
        }

        return values;
    }

    internal static bool IsCompletedEffect(global::SyncShark.Cli.Shared.RunEvent item) =>
        item.Kind == global::SyncShark.Cli.Shared.RunEventKind.Effect && item.Outcome is nameof(global::SyncShark.Core.Contracts.Side.Local) or nameof(global::SyncShark.Core.Contracts.Side.Remote);

    internal static bool HasMovePaths(RunEvent item) => IsCompletedEffect(item) && item.Path.Length != 0 && item.Detail.Length != 0 &&
        MoveOperation.IsMove(item.What);

    internal static string ActionText(RunEvent item)
    {
        if (HasMovePaths(item)) {
            var parent = PathNames.Parent(item.Path);
            return PathNames.Same(parent, PathNames.Parent(item.Detail)) ? Format("RenamedTo", PathNames.Name(item.Path)) :
                Format("MovedTo", parent.Length == 0 ? Get("PairRoot") : parent);
        }
        return IsCompletedEffect(item) && Strings.TryGetValue("Effect" + item.What, out var text) ? text :
            string.Join(" ", new[] { item.What, item.Outcome }.Where(value => !string.IsNullOrEmpty(value)));
    }

    internal static string OperationLabel(RunEvent item) => Strings.GetValueOrDefault("ActivityOperation" + item.What)
        ?? Get("ActivityKind" + item.Kind);

    internal static string OutcomeLabel(string outcome) => outcome switch {
        "" => "", nameof(Side.Local) => Get("ThisPc"), nameof(Side.Remote) => Get("Dropbox"),
        LogLine.InProgressOutcome => Get("RunOutcomeRunning"), LogLine.EndedOutcome => Get("RunEnded"),
        RunHistory.Failure => Get("RunOutcomeFailed"), nameof(Outcome.Done) => Get("RunOutcomeCompleted"),
        _ => Strings.GetValueOrDefault("ActivityOutcome" + outcome) ?? Get("Unavailable") };

    internal static string FormatSize(ulong bytes)
    {
        ReadOnlySpan<string> units = ["SizeB", "SizeKB", "SizeMB", "SizeGB", "SizeTB", "SizePB", "SizeEB"];
        decimal size = bytes; int unit = 0;
        while (size >= 1000) { size /= 1000; unit++; }
        return $"{size:0.#} {Get(units[unit])}";
    }
}
