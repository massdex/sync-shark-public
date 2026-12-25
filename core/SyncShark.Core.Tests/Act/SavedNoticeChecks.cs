namespace SyncShark.Core.Tests.Act;

/// <summary>The form of a saved notice, as databases already hold it.</summary>
internal static class SavedNoticeChecks
{
    public static Task Run()
    {
        Check.Require(SavedNotice.Of("FailNameForbidden", "folder/a:b") == "FailNameForbidden\tfolder/a:b" && SavedNotice.Of("InfoFolderKept", null) == "InfoFolderKept", "The saved form changed");
        foreach (var (saved, reason, detail) in new (string?, string?, string?)[] {
            (null, null, null), ("InfoFolderKept", "InfoFolderKept", null), ("InfoFolderKept\tchild", "InfoFolderKept", "child"),
            ("DownloadIncomplete\tone\ttwo", "DownloadIncomplete", "one\ttwo"), ("FailSkipped\t", "FailSkipped", "") })
            Check.Require(SavedNotice.Read(saved) == (reason, detail), $"Misread {saved}: {SavedNotice.Read(saved)}");
        // Only a notice that Dropbox's version won names a kept version, and one saved before entries were named has none.
        foreach (var (saved, entry) in new (string?, string?)[] { (null, null), ("InfoNewestRemoteWon", null), ("InfoNewestRemoteWon\tentry", "entry"), ("InfoTieRemoteWon\tentry", "entry"),
            ("InfoNewestPcWon\tentry", null), ("FailNameForbidden\tfolder/a:b", null) })
            Check.Require(SavedNotice.KeptEntry(saved) == entry, $"Wrong kept version for {saved}: {SavedNotice.KeptEntry(saved)}");
        return Task.CompletedTask;
    }
}
