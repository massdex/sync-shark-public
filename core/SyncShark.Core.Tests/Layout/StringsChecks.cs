using SyncShark.Core.Store;
using SyncShark.Dropbox;
using SyncShark.Host.Presentation;

namespace SyncShark.Core.Tests.Layout;

/// <summary>Loads the real text and data catalogs; missing, repeated or unknown keys are errors.</summary>
public static class StringsChecks
{
    public static Task Run()
    {
        Check.Require(Text.All.Count == Enum.GetValues<TextKey>().Length, "Incomplete text registry");
        Check.Require(ClientText.Strings.Count == Enum.GetValues<ClientKey>().Length, "Incomplete client text registry");
        Check.Require(Sql.All.Count == Enum.GetValues<SqlKey>().Length, "Incomplete SQL registry");
        Check.Require(Text.Get(TextKey.InfoMoveDeleted, (TextArg.Path, "new")) ==
            "The moved item was kept at new. It was no longer at its old path on the other side.", "A split move must not be reported as a deletion");
        var android = OperatingSystem.IsAndroid();
        Check.Require(ClientText.Get(ClientKey.LocalDeviceNoun) == (android ? "phone" : "PC") &&
            ClientText.Get(ClientKey.LocalRecoveryBin) == (android ? "bin" : "private recovery bin"), "Incorrect device words");
        Check.Require(Text.All[TextKey.InfoNewestRemoteWon] == (android
            ? "The newer Dropbox version was used. The previous phone version is in the bin, unless it was online-only."
            : "The newer Dropbox version was used. The previous PC version is in the private recovery bin, unless it was online-only."), "Incorrect platform template");
        Check.Require(Text.Get(TextKey.ReadLocalFailed, (TextArg.Path, "{0}"), (TextArg.Message, "{1}")) ==
            $"Could not read {{0}} on this {DeviceWords.Device}. {{1}}", "Argument braces were reinterpreted");
        var os = android ? "Android" : "Windows";
        Check.Require(Text.Get(TextKey.OutcomeUnusable) == os + " cannot use the new name either" && RenameCheck.OutcomeText("unusable") == os + " cannot use this name either.",
            "A refused new name does not name this system");
        // The other system's name shows that the word has a place and is not written into the sentence.
        using (var catalog = EmbeddedJson.Load(typeof(Text).Assembly, ResourceNames.Strings))
            Check.Require(catalog.RootElement.GetProperty(nameof(TextKey.OutcomeUnusable)).GetString() == "{2} cannot use the new name either" &&
                ClientText.Format(ClientKey.RenameUnusable, "Android") == "Android cannot use this name either.", "A refused new name has no place for the system");
        var escaped = LogLine.EscapeField("\u0001");
        Check.Require(escaped == "\\u0001" && escaped.Length == LogLine.LongestFieldEscape && LogLine.TryUnescape(escaped, out var read) && read == "\u0001" &&
            !LogLine.TryUnescape(escaped[..^1], out _), "A control character did not survive its log escape");
        Check.Require(FilePreview.Kind("a.PDF") == "pdf" && FilePreview.Kind("a.docx") == "document" && FilePreview.Kind("a.mov") == "video" && FilePreview.Kind("a.xlsx") == null,
            "A preview type was lost");
        Check.Require(typeof(Text).Assembly.GetManifestResourceInfo(ResourceNames.FileThumbnails) == null, "The file types of Dropbox stand outside its module");
        return Task.CompletedTask;
    }
}
