using System.Runtime.CompilerServices;

namespace SyncShark.Core.Contracts;

/// <summary>Names of the engine's data: embedded resources, and the files under the product folder
/// (&lt;ProductRoot&gt;/engine/core-v1.db, logs/).</summary>
public static class ResourceNames
{
    /// <summary>Embedded resource name of the complete engine settings defaults.</summary>
    public const string Settings = "SyncShark.EngineSettings.json";
    /// <summary>Embedded resource name of the user-visible text templates.</summary>
    public const string Strings = "SyncShark.EngineStrings.json";
    /// <summary>Embedded resource name of the platform device and bin nouns.</summary>
    public const string DeviceWords = "SyncShark.DeviceWords.json";
    /// <summary>Embedded resource name of the SQL statements and shared fragments.</summary>
    public const string Sql = "SyncShark.EngineSql.json";
    /// <summary>Embedded resource name of the logo, badge and command outlines.</summary>
    public const string GlyphPaths = "SyncShark.GlyphPaths.json";
    /// <summary>Embedded resource name of the file types Dropbox can preview or thumbnail.</summary>
    public const string FileThumbnails = "SyncShark.FileThumbnails.json";
    // The csproj LogicalName for the frozen case mapping matches this value.
    public const string PathCase = "SyncShark.EnginePathCase.json";

    /// <summary>Product directory below the user’s local application data.</summary>
    public static readonly string ProductFolder=Path.Combine("Massdex","SyncShark");
    /// <summary>Absolute engine database path under this installation’s local application data.</summary>
    public static string DatabasePath(string localAppData) => Path.Combine(localAppData,ProductFolder,EngineFolder,DatabaseFile);
    /// <summary>The folder beside this database that holds the notes of running downloads by hand.</summary>
    public static string DownloadNotes(string database) => Path.Combine(Path.GetDirectoryName(database)!,"downloads");
    /// <summary>Absolute log directory under the same product root.</summary>
    public static string LogDirectory(string localAppData) => Path.Combine(localAppData,ProductFolder,LogsFolder);
    /// <summary>The recovery bin on the drive of this local application data.</summary>
    public static string RecoveryRoot(string localAppData) => Path.Combine(localAppData, ProductFolder, "Recovery");
    /// <summary>Folder under the product folder that holds the file images of mounted drives.</summary>
    public const string DriveImagesFolder = "Drive images";
    internal const string VolumeBinPrefix = "SyncShark-Recovery-";
    public const string RootBinFolder = "Recycle Bin";
    public const string WindowsBinFolder = "$Recycle.Bin";
    /// <summary>The file in a device's history folder that names the device and its pairs.</summary>
    public const string DeviceRecordFile = "device.json";
    /// <summary>Opens the name of a file by which one device asks another for its latest history.</summary>
    public const string RequestPrefix = "request";
    /// <summary>Ends the name of a compressed piece of a run log.</summary>
    public const string PieceSuffix = LogExtension + ".gz";
    /// <summary>The folder under the product folder that holds the account list and this device's ID.</summary>
    public const string StateFolder = "state";
    internal const string DeviceIdFile = "device-id";
    internal const string DownloadedHistoryFolder = "device-history";
    public const string Cli = "SyncShark.EngineCli.json";
    public const string Routes = "SyncShark.DropboxRoutes.json";
    public const string EngineFolder = "engine";
    // A store file is named for its schema; an upgrade writes the next name and retires its source in place.
    public const string DatabaseFile = "core-v1.db";
    /// <summary>The host's app-wide settings, beside the database.</summary>
    public const string SettingsFile = "settings.json";
    internal const string SettingsPreviousSuffix = ".previous";
    internal const string SettingsTemporarySuffix = ".new";
    public const string HostReadyArgument = "--notify-ready";
    /// <summary>Exclusive installer claim under the product root.</summary>
    public const string SetupLockFile = "setup.lock";
    /// <summary>Returns the setup lock path under the product's local application data.</summary>
    public static string SetupLockPath(string localAppData) => Path.Combine(localAppData,ProductFolder,SetupLockFile);
    public const string LogsFolder = "logs";
    /// <summary>Private search data appended to an exact run-log name.</summary>
    public const string ActivitySuffix = ".activity";
    public const string LogExtension = ".log";
    /// <summary>Names a log from its extensionless basename.</summary>
    public static string LogFileName(string basename) => basename + LogExtension;
    public const string LogPattern = "*" + LogExtension;
    /// <summary>Separates the pair id from the run id in a run-log file name.</summary>
    public const string LogNameSeparator = "-";
    /// <summary>The environment variable that turns console colour off when present and not empty (no-color.org).</summary>
    public const string NoColorVariable = "NO_COLOR";
    /// <summary>Guid format of pair and run ids: 32 hex digits (the same form as stage names).</summary>
    public const string IdFormat = "N";

    /// <summary>Length of an id in <see cref="IdFormat"/>; stage grammar reuses it.</summary>
    public const int IdLength = 32;

    /// <summary>Whether the text is an id exactly as <see cref="NewId"/> writes it.</summary>
    public static bool IsId(string text) => Guid.TryParseExact(text, IdFormat, out var id) && id.ToString(IdFormat) == text;

    /// <summary>A fresh pair, run, device or stage id in <see cref="IdFormat"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string NewId() => Guid.NewGuid().ToString(IdFormat);
}
