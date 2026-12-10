using SyncShark.Core.Contracts;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

public sealed partial class NoticesViewModel
{
    private readonly IExternalActions external;
    public sealed record FailedRow(FailedSaveRow Save,AsyncRelayCommand Copy,AsyncRelayCommand Open);
    public DriveStateRow[] StoppedDrives {get;private set;}=[];
    public FailedRow[] FailedSaves {get;private set;}=[];
    private async Task ReadFailedSaves(long read,CancellationToken ct) {
        try {
            var saves=host.Call(HostMethods.FailedSaves,new Empty(),ct);var drives=host.Call(HostMethods.DriveList,new Empty(),ct);
            await Task.WhenAll(saves,drives);if(read!=generation)return;
            if((await drives).IsOk()) {StoppedDrives=(HostOutcomeText.Data<DriveStateRow[]>(await drives) ?? []).Where(row=>!row.Mounted && row.Error!=null).ToArray();OnPropertyChanged(nameof(StoppedDrives));}
            var result=await saves;
            if(read!=generation || !result.IsOk()) return;
            FailedSaves=(HostOutcomeText.Data<FailedSaveRow[]>(result) ?? []).Select(s=>new FailedRow(s,copyPath(s.LocalPath),Command(()=>external.OpenLocalFolder(s.LocalPath)))).ToArray(); OnPropertyChanged(nameof(FailedSaves));
        } catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
    }
}
