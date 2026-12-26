using Massdex.SyncShark.Desktop.Presentation;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Offers the administrator approval again while something of it is missing; its failure stays on its own row.</summary>
public sealed class ApprovalOption : ViewModelBase
{
    internal ApprovalOption(AdministratorApproval approval) => Action = Bind(async request => {
        Missing = await approval.IsMissing(request != null);
        OnPropertyChanged(nameof(Missing));
        ClearError(); // Only now: the row of a first look that failed stands by its error alone, and must not go while it is tried again.
        if (request != null) LogFiles.Result(GetType().Name, Missing ? ApiResult.Faults.Missing : ApiResult.Success.Status);
    }, _ => true);

    /// <summary>Looks what is missing; with a parameter it asks for the approval first.</summary>
    public AsyncRelayCommand Action { get; }

    /// <summary>Whether the last look found something missing.</summary>
    public bool Missing { get; private set; }
}
