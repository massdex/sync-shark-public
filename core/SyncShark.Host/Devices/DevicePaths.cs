using System.Globalization;
using SyncShark.Cli.Shared;

namespace SyncShark.Host;

/// <summary>The names in the Dropbox folder that holds the history of the user's devices. A path is built only from checked IDs; an empty or malformed one throws.
/// The files a device may write are those made with its own ID as <c>device</c> or <c>asking</c>.</summary>
internal static class DevicePaths
{
    /// <summary>The reserved folder; its folders are named by device ID.</summary>
    internal static string Root { get; } = PathNames.RootedDropboxPath("", IgnoreRule.Reserved.Value);
    internal static string Folder(string device) => PathNames.Child(Root, Checked(device, ResourceNames.IsId(device)));
    internal static string Record(string device) => PathNames.Child(Folder(device), ResourceNames.DeviceRecordFile);

    /// <summary>One piece of one run log; pieces count from 0.</summary>
    internal static string Piece(string device, string pair, string run, int number)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(number);
        return PathNames.Child(Folder(device), Joined(Checked(pair, LogFiles.IsPairId(pair)), Checked(run, ResourceNames.IsId(run)),
            number.ToString(CultureInfo.InvariantCulture)) + ResourceNames.PieceSuffix);
    }

    /// <summary>The file by which one device asks another for its latest history.</summary>
    internal static string Request(string asked, string asking) => PathNames.Child(Root,
        Joined(ResourceNames.RequestPrefix, Checked(asked, ResourceNames.IsId(asked)), Checked(asking, ResourceNames.IsId(asking))));

    /// <summary>What a listed name stands for as a piece, or null when it is not exactly the name of one.</summary>
    internal static (string Pair, string Run, int Number)? PieceOf(string name) =>
        name.EndsWith(ResourceNames.PieceSuffix, StringComparison.Ordinal) &&
        name[..^ResourceNames.PieceSuffix.Length].Split(ResourceNames.LogNameSeparator) is [var pair, var run, var digits] &&
        LogFiles.IsPairId(pair) && ResourceNames.IsId(run) &&
        int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number.ToString(CultureInfo.InvariantCulture) == digits
            ? (pair, run, number) : null;

    /// <summary>What a listed name stands for as a request, or null when it is not exactly the name of one.</summary>
    internal static (string Asked, string Asking)? RequestOf(string name) =>
        name.Split(ResourceNames.LogNameSeparator) is [ResourceNames.RequestPrefix, var asked, var asking] && ResourceNames.IsId(asked) && ResourceNames.IsId(asking)
            ? (asked, asking) : null;

    private static string Joined(params string[] parts) => string.Join(ResourceNames.LogNameSeparator, parts);
    private static string Checked(string id, bool valid) => valid ? id : throw new ArgumentException(null, nameof(id));
}
