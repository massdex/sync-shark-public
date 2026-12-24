using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
namespace Massdex.SyncShark.Desktop.Views.Shared;

/// <summary>Edits a row name with Enter, Escape and focus-loss completion.</summary>
public sealed class InlineNameBox : TextBox
{
    /// <summary>Select the editable name when the row enters rename mode.</summary>
    public InlineNameBox() { IsVisibleChanged+=(_,e)=>{ if(e.NewValue is true) FocusName(); }; }
    internal void FocusName() { Focus(); SelectAll(); }
    /// <summary>Identifies the commit binding.</summary>
    public static readonly DependencyProperty CommitProperty=DependencyProperty.Register(nameof(Commit),typeof(ICommand),typeof(InlineNameBox));
    /// <summary>Accepts the edited name.</summary>
    public ICommand? Commit { get=>(ICommand?)GetValue(CommitProperty); set=>SetValue(CommitProperty,value); }
    /// <summary>Identifies the cancellation binding.</summary>
    public static readonly DependencyProperty CancelProperty=DependencyProperty.Register(nameof(Cancel),typeof(ICommand),typeof(InlineNameBox));
    /// <summary>Leaves editing without changing the name.</summary>
    public ICommand? Cancel { get=>(ICommand?)GetValue(CancelProperty); set=>SetValue(CancelProperty,value); }
    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs e) {
        if(e.Key is Key.Escape or Key.Enter){e.Handled=true;(e.Key==Key.Enter?Commit:Cancel)?.Execute(null);} else base.OnKeyDown(e);
    }
    /// <inheritdoc/>
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) {
        base.OnLostKeyboardFocus(e);
        // Editing goes on when focus returns by itself: from the box's own menu, or from another program (no new focus here).
        if(IsVisible && e.NewFocus is not (null or MenuBase or MenuItem)) Commit?.Execute(null);
    }
}
