using System.Globalization;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using static SyncShark.Cli.Shared.CommandKeys;

namespace SyncShark.Cli;

/// <summary>Turns the options of an acting command into the request its host call takes.</summary>
internal static class CliRequest
{
    /// <summary>The request of an acting command.</summary>
    /// <param name="cmd">The parsed command.</param>
    /// <param name="notice">The listed notice the command names, for a command that acts on one.</param>
    // One row for each command: a table, so its length is the number of commands.
    internal static object Of(CliInvocation cmd, ItemInfo? notice)
    {
        var key = cmd.CommandKey;
        string V(string option) => cmd.Value(option)!;
        IgnoreRule[] Rules() => IgnoreRule.ParseForEdit(V(OptionKeys.Rules)).ToArray();
        string Id() => V(OptionKeys.Pair);
        string Rel() => V(OptionKeys.Rel);
        return key switch
        {
            DropboxApi => new DropboxCall(V(OptionKeys.Account), V(OptionKeys.Route), cmd.IsPreview,
                cmd.Value(OptionKeys.Body), cmd.Value(OptionKeys.In), cmd.Value(OptionKeys.Out)),
            BinEmpty => new EmptyBin(Preview: !cmd.Flag(OptionKeys.Confirm)),
            HostStop => new Empty(),
            AccountsConnect => new ConnectAccount(cmd.Value(OptionKeys.Service),
                cmd.Value(OptionKeys.ClientFile), cmd.Value(OptionKeys.Account)),
            AccountsDisconnect => new AccountId(V(OptionKeys.Account)),
            PairsAdd => new AddPair(V(OptionKeys.Name), V(OptionKeys.Local), V(OptionKeys.Path), V(OptionKeys.Account),
                cmd.Value(OptionKeys.FirstSync), cmd.Value(OptionKeys.OneSide), Download: cmd.Flag(OptionKeys.Download), RemoteRootId: cmd.Value(OptionKeys.ParentId)),
            PairsRemove => new RemovePair(Id(), cmd.Value(OptionKeys.Choice)),
            PairsRoot => new AcceptRoots(Id(), V(OptionKeys.Choice), cmd.Value(OptionKeys.Differs), cmd.Value(OptionKeys.OneSide),
                Download: cmd.Flag(OptionKeys.Download)),
            PairsAccount => new AcceptRoots(Id(), OptionKeys.FirstSyncValue, cmd.Value(OptionKeys.Differs), cmd.Value(OptionKeys.OneSide),
                V(OptionKeys.Account), V(OptionKeys.Path), cmd.Value(OptionKeys.Local), Download: cmd.Flag(OptionKeys.Download), RemoteRootId: cmd.Value(OptionKeys.ParentId)),
            DrivesDisable => new DriveSet(V(OptionKeys.Account)),
            DrivesEnable => new DriveSet(V(OptionKeys.Account), new DrivePreference(V(OptionKeys.Letter)[0], V(OptionKeys.Title))),
            FilesDelete => new ItemDelete(V(OptionKeys.Account), [new(V(OptionKeys.Path), V(OptionKeys.ItemId), cmd.Value(OptionKeys.Version))]),
            FilesMove => new ItemMove(V(OptionKeys.Account),
                [new(new(V(OptionKeys.Path), V(OptionKeys.ItemId)), new(V(OptionKeys.ParentPath), V(OptionKeys.ParentId)), V(OptionKeys.Name))],
                cmd.Flag(OptionKeys.CopyFile)),
            FilesLink => new ItemLink(V(OptionKeys.Account), [V(OptionKeys.Path)]),
            FilesDownload => new ItemDownload(V(OptionKeys.Account), [new(V(OptionKeys.Path), cmd.Value(OptionKeys.Version))], V(OptionKeys.Local)),
            FilesUpload => new ItemUpload(V(OptionKeys.Account), [new(V(OptionKeys.Local), V(OptionKeys.Path), cmd.Value(OptionKeys.Version))]),
            FilesRestore => new ItemRestore(V(OptionKeys.Account), [new(V(OptionKeys.Path), cmd.Value(OptionKeys.Version))]),
            FoldersCreate => new CreateFolder(V(OptionKeys.Account), V(OptionKeys.Path), V(OptionKeys.Name)),
            FoldersCreateLocal => new CreateLocalFolder(V(OptionKeys.Local), V(OptionKeys.Name)),
            PairsRename => new PairUpdate(Id(), Name: V(OptionKeys.Name)),
            PairsExplorerIcon => new PairUpdate(Id(), DropboxIcon: V(OptionKeys.Choice) == OptionKeys.DropboxValue),
            PairsNewFiles => new PairUpdate(Id(), NewFilesOnlineOnly: V(OptionKeys.Choice) == OptionKeys.OnlineOnlyValue),
            PairsFixNames => new PairUpdate(Id(), FixWindowsNames: V(OptionKeys.Choice)),
            IgnoresSet => new PairUpdate(Id(), Ignores: Rules()),
            SettingsIgnores => new HostSettings(Ignores: Rules()),
            SettingsTheme => new HostSettings(Theme: OptionKeys.Appearance<ThemeMode>(V(OptionKeys.Choice))),
            SettingsStatusIcons => new HostSettings(StatusIcons: OptionKeys.Appearance<StatusIconStyle>(V(OptionKeys.Choice))),
            SettingsBinDays => new HostSettings(RecycleBinTrimDays: int.Parse(V(OptionKeys.Days), CultureInfo.InvariantCulture)),
            SettingsBinLimit => new HostSettings(RecycleBinMaxGigabytes: V(OptionKeys.Gigabytes) == OptionKeys.NoneValue ? 0 : int.Parse(V(OptionKeys.Gigabytes), CultureInfo.InvariantCulture)),
            SettingsDeviceName => new HostSettings(DeviceName: V(OptionKeys.Name)),
            SettingsSave => new BackupSave(V(OptionKeys.Path)),
            SettingsRestore => new BackupRestore(V(OptionKeys.Path), Preview: true),
            SettingsFixNames => new HostSettings(FixWindowsNames: V(OptionKeys.Choice) == PairUpdate.On),
            PairsExclude => new SetExclusion(Id(), [new(Rel(), cmd.Value(OptionKeys.Keep) ?? FolderStateChange.NotSynced)]),
            PairsInclude => new SetExclusion(Id(), [new(Rel(), FolderStateChange.Synced, cmd.Value(OptionKeys.Differs), cmd.Value(OptionKeys.OneSide))]),
            MakeOnlineOnly or KeepOnThisPc => new Pin(Id(), Rel(), key == KeepOnThisPc),
            Pause or Resume => new SetPaused(key == Pause, cmd.Value(OptionKeys.Pair), PauseChoice.ResumeAt(cmd.Value(OptionKeys.For))),
            CancelRepair => new PairId(Id()),
            Repair => new RepairPair(Id(), cmd.Flag(OptionKeys.ShowFiles)),
            Retry or UseThisVersion or ChooseDevice or ChooseDropbox => new ItemPath(Id(), Rel()),
            Ignore or MuteNotice => new SetIgnored(Id(), Rel(), key == Ignore, Mute: key == MuteNotice),
            RestoreNotice => new SetIgnored(Id(), notice!.Path!, false, notice.Code),
            DeleteNotice => new DeleteRefusedVersion(Id(), Rel(), V(OptionKeys.Version)),
            _ => throw new InvalidDataException(key)
        };
    }
}
