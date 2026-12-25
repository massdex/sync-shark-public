using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>A notice action as a button: in the title row for the filtered set, in the detail panel for one row.</summary>
public sealed class NoticeButton(NoticeActionDisplay action, NoticesViewModel view, object target) : ViewModelBase
{
    /// <summary>The action's words, with the number of notices where the title row gives it.</summary>
    public string Label
    {
        get
        {
            if (action.CountKey is not { } key || target != view.Choices) return action.Label;
            var count = NoticeOffer.Count(view.Choices.Scope.Where(t => view.actions.CanRun(t, action.Action.Word)).Select(t => t.Item));
            return key == ClientKey.NoticeIgnoreAll && count == 1 ? ClientText.Get(ClientKey.IgnoreOneNotice) : ClientText.Format(key, count);
        }
    }
    /// <summary>The action's glyph name.</summary>
    public string Icon => action.Icon;
    /// <summary>The command that runs the action.</summary>
    public AsyncRelayCommand Run => action.Command(view);
    /// <summary>What the command acts on.</summary>
    public object Target => target;
    /// <summary>Whether the filtered set offers the action but no pair of it can run it now: the button then stays, disabled.</summary>
    public bool Waits => target == view.Choices && view.actions.SetWaits(action.Action.Word);
    internal void Changed() { OnPropertyChanged(nameof(Label)); OnPropertyChanged(nameof(Waits)); }
}
