using System.Globalization;
using System.Reflection;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;
using SyncShark.Dropbox;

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

    /// <summary>The wording for one key, or null when the table has none.</summary>
    public static string? Find(string key) => Strings.TryGetValue(key, out var value) ? value : null;

    /// <summary>The wording for one key with its arguments formatted.</summary>
    public static string Format(string key, params object?[] arguments)
    {
        return string.Format(CultureInfo.CurrentCulture, Get(key), arguments);
    }

    /// <summary>Shows the provider's display name when known, otherwise its stable connection ID.</summary>
    internal static string AccountLabel(IReadOnlyDictionary<string,string>? names,string id) => names?.GetValueOrDefault(id) ?? id;

    private static IReadOnlyDictionary<string, string> Load()
    {
        using var document = CliCatalogResource.Load(Assembly.GetExecutingAssembly(), ResourceName);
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

    private static string FailureKey(RunEvent item) => nameof(RunEventKind.Failed) + item.What;

    internal static bool IsExplorerStatusFailure(RunEvent item) => item.Kind == RunEventKind.Effect && item.Outcome == nameof(RunEventKind.Failed) &&
        FailureKey(item) is "FailedReconcilePin" or "FailedMarkAgreedRoot";

    internal static string ActionText(RunEvent item)
    {
        if (item.Kind == RunEventKind.Wait) return item.What switch {
            "" => Get("ActivityRateWait"),
            DropboxProtocol.ListFolder or DropboxProtocol.ListFolderContinue or DropboxProtocol.ListFolderLongpoll => Get("ActivityListingWait"),
            _ => Strings.GetValueOrDefault(nameof(RunEventKind.Wait) + item.What, Get("ActivitySessionWait")) };
        if (item.Kind == RunEventKind.Failed || item.Outcome == nameof(RunEventKind.Failed))
            return Strings.GetValueOrDefault(FailureKey(item), Get("ActivityItemFailed"));
        var op = DisplayOperation(item);
        return IsCompletedEffect(item) && Strings.TryGetValue("Effect" + op, out var text) ? text :
            string.Join(" ", new[] { item.What, item.Outcome }.Where(value => !string.IsNullOrEmpty(value)));
    }

    internal static string DisplayOperation(RunEvent item)
    {
        var op = item.What;
        if (HasMovePaths(item) && PathNames.Same(PathNames.Parent(item.Path), PathNames.Parent(item.Detail)))
            op = op is nameof(Op.MoveLocal) or nameof(Op.RenameCaseLocal) ? nameof(Op.RenameCaseLocal) : nameof(Op.RenameCaseRemote);
        return op;
    }

    internal static string SideName(Side? side) => Get(side==Side.Local?"ThisPc":"Dropbox");

    internal static string FormatSize(ulong bytes)
    {
        ReadOnlySpan<string> units = ["SizeB", "SizeKB", "SizeMB", "SizeGB", "SizeTB", "SizePB", "SizeEB"];
        decimal size = bytes; int unit = 0;
        while (size >= 1000) { size /= 1000; unit++; }
        return $"{size:0.#} {Get(units[unit])}";
    }
}
