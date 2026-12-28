#if WINDOWS
using SyncShark.Core.Act;
#endif
using SyncShark.Core.Store;
using SyncShark.Host.Presentation;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>Saves a copy of the settings, and restores one through the ordinary settings, drive and pair admissions.</summary>
public sealed partial class HostApi
{
    private readonly SemaphoreSlim backup = new(1);
    // One save or restore at a time, whichever client asks; the list before a restore changes nothing and does not wait.
    private void BindBackup() {
        dispatch.Bind<BackupSave>(nameof(BackupSave),(p,ct) => Alone(() => SaveBackup(p,ct),ct));
        dispatch.Bind<BackupRestore>(nameof(BackupRestore),(p,ct) => p.Preview ? ListBackup(p,ct) : Alone(() => RestoreBackup(p,ct),ct));
    }
    private async Task<ApiResult> Alone(Func<Task<ApiResult>> work,CancellationToken ct) {
        await backup.WaitAsync(ct);
        try { return await work(); }
        finally { backup.Release(); }
    }
    private async Task<ApiResult> SaveBackup(BackupSave p,CancellationToken ct) {
        if (!Path.IsPathFullyQualified(p.Path) || Path.GetDirectoryName(p.Path) is not {} folder) return new(ApiResult.Invalid);
        try { return new(ApiResult.Ok,await Publish(folder,Path.GetFileName(p.Path),file => SettingsBackup.WriteAsync(host.Store,file,ct),ct)); }
        catch (Exception e) when (LocalErrors.IsFileFailure(e) || e is ChangedUnderneathException) { return new(ApiResult.Failed,Reason:LogFiles.Report(nameof(BackupSave),e)); }
    }

    private async Task<ApiResult> ListBackup(BackupRestore p,CancellationToken ct) {
        if (p.Path == null || !Path.IsPathFullyQualified(p.Path) || p.Pair != null || p.Local != null || p.Listed != null) return new(ApiResult.Invalid);
        var (app,pairs) = await SettingsBackup.ReadAsync(p.Path,ct);
        return new(ApiResult.Ok,new RestoreList([.. Contents(app,pairs)],app,pairs));
    }

    // Applies what the user confirmed, whatever the file holds by now. A folder answer names one pair, so it repeats neither the app settings nor the drives.
    private async Task<ApiResult> RestoreBackup(BackupRestore p,CancellationToken ct) {
        if (p.Listed is not {} listed || p.Path != null || p.Pair == null != (p.Local == null)) return new(ApiResult.Invalid);
        // The list comes back from a client, so it passes the checks of the file again before anything is applied, and brings no more than a file can hold.
        var (app,pairs) = (listed.App,SettingsBackup.Validate(listed.App,listed.Pairs));
        var rows = new List<RestoreRow>();
        if (p.Pair == null) {
            var saved = await SetAppSettings(new(app.FixWindowsNames,app.Theme,app.StatusIcons,app.RecycleBinTrimDays,app.MobileData,app.PinFilesHeader,app.MagicCapsule,app.DeviceName),ct);
            if (!saved.IsOk()) return saved;
            foreach (var (account,drive) in app.Drives ?? new Dictionary<string,DrivePreference>())
                if (host.DrivePreferences?.Drives?.ContainsKey(account) != true && await Restored(drive.Title,account,() => RestoreDrive(account,drive,ct)) is { Status: not ApiResult.Ok } failed)
                    rows.Add(failed);
        }
        else if ((pairs = [.. pairs.Where(pair => pair.Id == p.Pair)]).Count == 0) return new(ApiResult.Absent);
        foreach (var pair in pairs) rows.Add(await Restored(pair.Name,pair.ConnectionId,() => RestorePair(pair,p.Local,ct),pair));
        return new(rows.All(row => row.Status is ApiResult.Ok or ApiResult.Conflict) ? ApiResult.Ok : ApiResult.Partial,new Page<RestoreRow>(rows,null));
    }

    private Task<ApiResult> RestorePair(PairDef pair,string? chosen,CancellationToken ct) {
        // A path from another platform is never looked up: Windows would resolve it on the current drive.
        var local = chosen ?? (Path.IsPathFullyQualified(pair.LocalRoot) && host.LocalFiles.RootExists(pair.LocalRoot) ? pair.LocalRoot : null);
        return local == null ? Task.FromResult(new ApiResult(ApiResult.Missing)) : PairEndpoints.Add(host,new(pair.Name,local,pair.RemoteRoot,pair.ConnectionId,
            OptionKeys.NewestValue,FolderStateChange.Keep,[.. pair.Rules.Ignores]),ct,pair.Rules);
    }

    // One pair's or drive's failure is its own; the rest still go ahead.
    private async Task<RestoreRow> Restored(string name,string account,Func<Task<ApiResult>> apply,PairDef? pair = null) {
        ApiResult result;
        try { result = pair != null && host.Paired(pair) is {} paired ? paired : Connected(account) ? await apply()
            : Dropbox.Connections.IsGoogle(account) ? new(ApiResult.Absent, Refusal: TextKey.GoogleFoldersOnly)
            : new(ApiResult.Absent,Reason:Text.Get(TextKey.AccountMissing,(TextArg.Account,account))); }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException)) { result = HostDispatch.Failed(e); }
        LogFiles.Result(nameof(BackupRestore),result.Status,detail:string.Join(LogLine.FactSeparator,new[] { pair?.Id,result.Refusal?.ToString() }.OfType<string>()));
        return new(result.Status,ClientText.RestoreLine(name,result),pair?.Id,name);
    }

    private IEnumerable<RestoreRow> Contents(AppSettings app,IReadOnlyList<PairDef> pairs) {
        var names = commands.Connections.ReadAccounts(commands.ProductRoot);
        string Account(string id) => AccountName.Readable(new(id,names.GetValueOrDefault(id)));
        static RestoreRow Line(ClientKey label,object value) => new(ApiResult.Ok,ClientText.Format(ClientKey.HomeLine,ClientText.Get(label),value));
        yield return Line(ClientKey.FixWindowsNames,ClientText.Get(app.FixWindowsNames ? ClientKey.FixNamesOn : ClientKey.FixNamesOff));
        if (app.Theme is {} theme) yield return Line(ClientKey.ThemeChoice,ClientText.Get(theme.ToString()));
        if (app.StatusIcons is {} icons) yield return Line(ClientKey.StatusIconStyle,ClientText.Get(icons.ToString()));
        if (app.RecycleBinTrimDays is {} days) yield return Line(ClientKey.BinDays,days);
        if (app.DeviceName is {} name) yield return Line(ClientKey.DeviceName,name);
        foreach (var choice in ClientText.PhoneChoices(app)) yield return new(ApiResult.Ok,choice);
        foreach (var (account,drive) in app.Drives ?? new Dictionary<string,DrivePreference>())
            yield return Line(ClientKey.AccountDrives,ClientText.BackupLine(Account(account),drive));
        foreach (var pair in pairs) yield return new(ApiResult.Ok,ClientText.BackupLine(Account(pair.ConnectionId),pair),pair.Id);
        if (pairs.Count == 0) yield return new(ApiResult.Ok,ClientText.Get(ClientKey.EmptyPairs));
    }

    // The phone app names a new file of its own, which the system's file chooser then places: a taken name is refused there, not numbered.
    private static async Task<string> Publish(string folder,string name,Func<FileStream,Task> fill,CancellationToken ct) {
#if WINDOWS
        return await SelectedFiles.Export(folder,name,fill,ct);
#else
        ct.ThrowIfCancellationRequested();
        var path = Path.Combine(folder,name);
        await using var file = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await fill(file);
        return path;
#endif
    }

    private Task<ApiResult> RestoreDrive(string account,DrivePreference drive,CancellationToken ct) =>
#if WINDOWS
        SetDrive(account,drive,ct);
#else
        // A phone has no drives. It only keeps the choice for the next copy, as Windows keeps the choices of the phone app.
        host.Mutate(async () => {
            IDrivePreferences settings = await host.OpenStore(ct);
            await settings.SetDriveAsync(account,drive,ct);
            return new(ApiResult.Ok);
        },ct);
#endif
}
