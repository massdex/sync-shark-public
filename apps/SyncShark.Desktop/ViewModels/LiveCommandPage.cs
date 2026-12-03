using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>Displays raw replies. Only explicit user input supplies write targets.</summary>
public sealed class LiveCommandPage : ViewModelBase
{
    private readonly IReleasedHost host;
    private readonly IDialogService dialogs;
    private readonly CancellationToken lifetime;
    private CancellationTokenSource? invocation;
    private ReleasedCommand selected;
    private string output = string.Empty;

    internal event Action<ReleasedCommand, CommandReply>? Completed;

    internal LiveCommandPage(string title, IEnumerable<ReleasedCommand> commands, IReleasedHost host,
        IDialogService dialogs, CancellationToken lifetime)
    {
        Title = title;
        Commands = commands.ToArray();
        selected = Commands[0];
        Fields = MakeFields(selected);
        this.host = host;
        this.dialogs = dialogs;
        this.lifetime = lifetime;
        Run = Command(SubmitAsync);
        Cancel = Command(() => invocation?.Cancel(), () => invocation != null);
    }

    public string Title { get; }
    public IReadOnlyList<ReleasedCommand> Commands { get; }
    public IReadOnlyList<OptionField> Fields { get; private set; }
    public string Output { get => output; internal set => SetProperty(ref output, value); }
    public AsyncRelayCommand Run { get; }
    public AsyncRelayCommand Cancel { get; }
    public bool CanSelect => invocation == null;
    public ReleasedCommand Selected
    {
        get => selected;
        set
        {
            if (!CanSelect || value == null || !SetProperty(ref selected, value)) return;
            Fields = MakeFields(value);
            Output = string.Empty;
            OnPropertyChanged(nameof(Fields));
        }
    }

    private static OptionField[] MakeFields(ReleasedCommand command) => command.Options
        .Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(flag => new OptionField(flag)).ToArray();

    private async Task SubmitAsync()
    {
        var command = Selected;
        var args = Fields.Where(f => f.Switch ? f.Included : !f.Optional || f.Value.Length != 0)
            .Select(f => (f.Flag, f.Value)).ToArray();
        if (args.Any(a => string.IsNullOrWhiteSpace(a.Value) && a.Flag is not ("--rules" or "--show-files")) ||
            !command.Accepts(args.ToDictionary(a => a.Flag, a => a.Value)))
        {
            Output = DesktopText.Get("InvalidCliOptions");
            return;
        }
        if (!command.IsRead && !dialogs.Confirm(command.Key == "DeleteNotice"
            ? ConfirmRequest.DeletePcFile(args.Single(a => a.Flag == "--pair").Value, args.Single(a => a.Flag == "--rel").Value)
            : new(command.Spelling, string.Join(Environment.NewLine, args.Select(a => a.Flag + ": " + a.Value)),
                DesktopText.Get("ConfirmChange"), DesktopText.Get("CancelSafe"), true))) return;
        Output = string.Empty;
        using var current = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        SetInvocation(current);
        var context = SynchronizationContext.Current;
        string? pending = null;
        void Progress(string text)
        {
            if (Interlocked.Exchange(ref pending, text) != null) return;
            context?.Post(_ => {
                var latest = Interlocked.Exchange(ref pending, null);
                if (invocation == current && !current.IsCancellationRequested && latest != null) Output = latest;
            }, null);
        }
        try
        {
            var reply = await host.ExecuteAsync(command, args, Progress, current.Token);
            if (lifetime.IsCancellationRequested) return;
            Output = HostOutcomeText.Terminal(reply);
            Completed?.Invoke(command, reply);
        }
        finally { SetInvocation(null); }
    }

    private void SetInvocation(CancellationTokenSource? value)
    {
        invocation = value;
        OnPropertyChanged(nameof(CanSelect));
        Cancel.RaiseCanExecuteChanged();
    }

    /// <summary>One argv option; never split or unquote user input.</summary>
    public sealed class OptionField(string option)
    {
        public string Flag { get; } = option.TrimStart('?');
        public bool Optional { get; } = option.StartsWith('?');
        public bool Switch => Flag == "--show-files";
        public string Value { get; set; } = string.Empty;
        public bool Included { get; set; }
    }
}
