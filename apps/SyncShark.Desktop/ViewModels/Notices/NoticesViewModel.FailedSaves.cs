using SyncShark.Core.Contracts;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

public sealed partial class NoticesViewModel
{
    private readonly IExternalActions external;
    /// <summary>Account drives that have stopped.</summary>
    public DriveStateRow[] StoppedDrives {get;private set;}=[];
    /// <summary>Preserved saves reported by the host.</summary>
    public FailedRow[] FailedSaves {get;private set;}=[];
    private CancellationTokenSource? savesRead;
    private string? savesError;
    /// <summary>Why the stopped drives or the preserved saves could not be read, or null.</summary>
    public string? SavesError {get=>savesError;private set=>SetProperty(ref savesError,value);}
    // Another device's page shows none of them, also not from a read that is still on its way.
    private void ForgetSaves() {
        savesRead?.Cancel(); StoppedDrives=[]; FailedSaves=[]; SavesError=null;
        OnPropertyChanged(nameof(StoppedDrives)); OnPropertyChanged(nameof(FailedSaves));
    }
    private async Task ReadFailedSaves() {
        savesRead?.Cancel();using var stop=new CancellationTokenSource();savesRead=stop;var ct=stop.Token;
        try {
            var saves=host.Call(HostMethods.FailedSaves,new Empty(),ct);var drives=host.Call(HostMethods.DriveList,new Empty(),ct);
            await Task.WhenAll(saves,drives);if(ct.IsCancellationRequested)return;
            var stopped=await drives;var result=await saves;
            if(stopped.IsOk()) {StoppedDrives=(ApiExchange.Optional<DriveStateRow[]>(stopped) ?? []).Where(row=>!row.Mounted && row.Error!=null).ToArray();OnPropertyChanged(nameof(StoppedDrives));}
            if(result.IsOk()) {FailedSaves=(ApiExchange.Optional<FailedSaveRow[]>(result) ?? []).Select(s=>new FailedRow(s,copyPath(s.LocalPath),Command(()=>external.OpenLocalFolder(s.LocalPath)))).ToArray(); OnPropertyChanged(nameof(FailedSaves));}
            SavesError=!result.IsOk()?RefreshFailed(ReadFailure(result)):!stopped.IsOk()?RefreshFailed(ReadFailure(stopped)):null;
        } catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
        catch(Exception e) when(e is not OutOfMemoryException) {if(!ct.IsCancellationRequested)SavesError=RefreshFailed(Report(e));}
        finally {if(savesRead==stop)savesRead=null;}
    }
}
