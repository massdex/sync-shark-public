using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Offers the administrator approval again while something of it is missing; its failure stays on its own row.</summary>
public sealed class ApprovalOption : ViewModelBase
{
    internal ApprovalOption(AdministratorApproval approval) => Action = Bind(async request => {
        ClearError();
        Missing = await approval.IsMissing(request != null);
        OnPropertyChanged(nameof(Missing));
    }, _ => true);

    /// <summary>Looks what is missing; with a parameter it asks for the approval first.</summary>
    public AsyncRelayCommand Action { get; }

    /// <summary>Whether the last look found something missing.</summary>
    public bool Missing { get; private set; }
}
