using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using EngineText = SyncShark.Core.Contracts.Text;
using LogFiles = SyncShark.Cli.Shared.LogFiles;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>The window's one choice of device, and the one request that brings the chosen device's report and activity here while a page that shows them is on screen.</summary>
public sealed class DeviceChoice : ViewModelBase, IDisposable
{
    private static readonly (string Account, string Id) ThisDevice = (string.Empty, string.Empty);
    private readonly IStructuredHost commands;
    private readonly FreshnessGate listing, following;
    private DeviceInfo[] devices = [];
    private (string Account, string Id) selected = ThisDevice;
    private DeviceFollow? request; // What the running, stopped or failed follow asks for; null until the chosen device's page is read.
    private DeviceActivity? last; // The newest answer for the chosen device; null until one came.
    private string? message, listStatus, tip;
    private bool loading, readingList;
    private bool open, started, visible = true, screenOn = true;
    private bool asked; // A pick or Refresh asks once, also on a page that does not follow the device.

    /// <summary>Starts on this device, with no other device known.</summary>
    public DeviceChoice(IUiDispatcher dispatcher, IStructuredHost commands)
    {
        this.commands = commands;
        listing = new(dispatcher);
        following = new(dispatcher);
        ListAgain = Command(() => {
            LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, ClientKey.Retry.ToString());
            return List();
        });
        Refresh = Command(() => {
            LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, ClientKey.Refresh.ToString());
            request = request! with { Ask = asked = true };
            Start();
        }, () => request != null && Usable!()); // Set before the command can be asked.
    }

    /// <summary>The chosen account's ID, empty for all accounts.</summary>
    public required Func<string> Account { get; init; }
    /// <summary>The names of the connected accounts by ID.</summary>
    public required Func<IReadOnlyDictionary<string, string>?> AccountNames { get; init; }
    /// <summary>Whether the host can be asked.</summary>
    public required Func<bool> Usable { get; init; }
    /// <summary>Shows the page of the device that was picked.</summary>
    public required Func<Task> Picked { get; init; }
    /// <summary>Shows what has arrived; the next arrival waits for it.</summary>
    public required Func<Task> Arrived { get; init; }
    /// <summary>Asks about an unsaved edit before a pick; false when the user kept the old choice.</summary>
    internal Func<Task<bool>>? ResolveDraft { get; set; }
    /// <summary>Empties the pages of the device before, told whether that was this one, and chooses the new one's account; true when Activity was read with it.</summary>
    internal Func<bool, bool>? Switched { get; set; }
    /// <summary>Shows the report and activity that have arrived; the next arrival waits for it.</summary>
    internal Func<Task>? ReportArrived { get; set; }
    /// <summary>The first day that Home shows while it is open.</summary>
    internal Func<DateTime?>? HomeSince { get; set; }
    /// <summary>Reads the window's accounts again for the account of a follow that ended because it is gone.</summary>
    internal Func<string, Task>? AccountMissing { get; set; }

    /// <summary>Asks the chosen device again for what it has not sent.</summary>
    public AsyncRelayCommand Refresh { get; }
    /// <summary>Reads the list of devices again.</summary>
    public AsyncRelayCommand ListAgain { get; }

    /// <summary>This device first, then the devices of the chosen account.</summary>
    public IReadOnlyList<KeyValuePair<(string Account, string Id), string>> Options { get; private set; } =
        [new(ThisDevice, ClientText.Format(ClientKey.ThisDevice, DesktopText.Device))];

    private void NameOptions()
    {
        var account = Account();
        var shown = devices.Where(d => account.Length == 0 || d.Account == account).ToArray();
        var names = OtherDevices.Names(shown, account.Length == 0, AccountNames());
        var options = shown.Zip(names, (d, name) => KeyValuePair.Create((d.Account, d.Id), name)).Prepend(Options[0]).ToArray();
        if (Options.SequenceEqual(options)) return;
        Options = options;
        Describe();
        OnPropertyChanged(nameof(Options));
        OnPropertyChanged(nameof(Selected));
    }

    /// <summary>The chosen entry. The picker sets null while its entries change, which is no choice.</summary>
    public (string Account, string Id)? Selected
    {
        get => selected;
        set { if (value is { } key && key != selected) _ = Pick(key); }
    }

    /// <summary>Whether the picker is open; opening it reads the list of devices.</summary>
    public bool IsOpen { get => open; set { if (SetProperty(ref open, value) && value) _ = List(); } }

    /// <summary>Whether the device picker is waiting for its rows.</summary>
    public bool Listing { get => readingList; private set => SetProperty(ref readingList, value); }
    /// <summary>Why the device list may be incomplete.</summary>
    public string? ListStatus { get => listStatus; private set => SetProperty(ref listStatus, value); }

    /// <summary>Whether another device is shown.</summary>
    public bool Away => selected != ThisDevice;

    /// <summary>Whether the first answer of the running request is still awaited.</summary>
    public bool Loading { get => loading; private set => SetProperty(ref loading, value); }

    /// <summary>That the chosen device's activity is loading, or why it may be incomplete; null for this device.</summary>
    public string? Message { get => message; private set => SetProperty(ref message, value); }

    /// <summary>The chosen device's name, the times of its report and of its newest downloaded line, and its folder; null for this device.</summary>
    public string? Tip { get => tip; private set => SetProperty(ref tip, value); }
    private void Describe() => Tip = Chosen is not { } device ? null : NewerFormat ? device.Name : OtherDevices.Describe(Options.First(o => o.Key == selected).Value, device, last);

    internal DeviceInfo? Chosen { get; private set; }
    internal bool NewerFormat => Chosen?.Problem == TextKey.DeviceFormatNewer;

    /// <summary>The pairs with activity of the chosen device, also those it no longer has. None of them runs here, so none is followed or shows files in progress.</summary>
    internal IReadOnlyCollection<PairInfo> Pairs { get; private set; } = [];
    /// <summary>The chosen device's current pairs as it last reported them, by ID; null when it has not.</summary>
    internal IReadOnlyDictionary<string, DevicePair>? LastReport { get; private set; }
    /// <summary>The pairs of the last report as the pages show them, made once for each arrival.</summary>
    internal IReadOnlyCollection<PairInfo> Reported { get; private set; } = [];
    /// <summary>What an empty page says: the words for no rows; of another device that it has not reported, once it answered without a report.</summary>
    internal string EmptyText(ClientKey noRows) => !Away || LastReport != null ? ClientText.Get(noRows) : last == null || NewerFormat ? string.Empty : ClientText.Get(ClientKey.DeviceNoReport);
    private void ShowDevice(DeviceInfo? device)
    {
        var report = device == null ? null : last?.Report;
        LastReport = report?.ToDictionary(pair => pair.Id);
        Reported = report == null ? [] : OtherDevices.Reported(device!, report);
        Pairs = device == null ? [] : OtherDevices.Pairs(device);
        Chosen = device;
    }

    /// <summary>Brings the chosen device's activity since a day; a running request that already covers the day goes on.</summary>
    internal void Follow(DateTime since)
    {
        if (!Away) return;
        if (HomeSince?.Invoke() is { } home && home < since) since = home;
        bool covered = request != null && since >= request.Since;
        if (!covered) request = new(selected.Account, selected.Id, since, request?.Ask ?? true);
        if (!covered || !started) Start();
    }

    /// <summary>Brings what an earlier first day of Home needs; a pick starts with Activity's day and Home's together.</summary>
    internal void Widen() { if (request != null) Follow(request.Since); }

    /// <summary>Ends the request until <see cref="Follow"/> or the return to the screen starts it again.</summary>
    internal void Stop()
    {
        following.Advance();
        started = asked = Loading = false;
        Message = null;
        Refresh.RaiseCanExecuteChanged();
    }

    internal void SetVisible(bool value) => Show(ref visible, value);

    /// <summary>Whether the display is on.</summary>
    internal void SetScreen(bool on) => Show(ref screenOn, on);

    private void Show(ref bool part, bool value)
    {
        if (part == value) return;
        part = value;
        if (!value) Stop();
        else if (!started) Start();
    }

    private bool IsConnected(string account) => AccountNames()?.ContainsKey(account) != false;

    /// <summary>Returns to this device unless the chosen one belongs to the account, forgets the devices of accounts that are gone and names the entries; true when it returned.</summary>
    internal bool KeepIn(string account)
    {
        bool leaves = Away && (selected.Account != account || !IsConnected(account));
        if (leaves) Leave();
        devices = [.. devices.Where(d => IsConnected(d.Account))];
        NameOptions();
        return leaves;
    }

    /// <summary>Returns to this device; the caller reads its activity.</summary>
    internal void Leave() => Choose(ThisDevice);

    /// <summary>Ends the list read and the request.</summary>
    public void Dispose()
    {
        listing.Advance();
        Stop();
    }

    // The log keeps that a device was chosen, never which one.
    private async Task Pick((string Account, string Id) key)
    {
        LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(ClientKey.DeviceChoice));
        bool goes = ResolveDraft == null || await ResolveDraft();
        // The list can change while the question is open.
        if (!goes || key != ThisDevice && !Options.Any(o => o.Key == key)) { OnPropertyChanged(nameof(Selected)); return; }
        if (!Choose(key)) await Picked();
    }

    // The old device's pages are empty before the new name shows; true when Activity was read with it.
    private bool Choose((string Account, string Id) key)
    {
        bool wasAway = Away;
        selected = key;
        last = null;
        ShowDevice(Away ? devices.First(d => (d.Account, d.Id) == key) : null);
        request = null;
        Stop();
        asked = Away;
        bool read = Switched?.Invoke(!wasAway) == true;
        OnPropertyChanged(nameof(Selected));
        if (Away != wasAway) OnPropertyChanged(nameof(Away));
        Describe();
        return read;
    }

    private async Task List()
    {
        var account = Account();
        long generation = listing.Advance();
        var token = listing.Token;
        ListStatus = null;
        Listing = true;
        DeviceInfo[]? found = null;
        string? fault;
        try {
            var result = await commands.Call(HostMethods.For<DeviceList>(), new DeviceList(account.Length == 0 ? null : account), token);
            if (result.IsOk() || result.Status == ApiResult.Faults.Partial) found = ApiExchange.Optional<DeviceInfo[]>(result);
            fault = result.IsOk() ? null : Refusal(result);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            return;
        } catch (Exception error) {
            fault = Report(error);
        }
        await listing.FinishReadAsync(generation, () => {
            if (found != null) {
                // Only the follow can replace the shown device, even if an older listing finishes later.
                var listed = found.Select(d => (d.Account, d.Id)).ToHashSet();
                devices = [.. devices.Where(d => !listed.Contains((d.Account, d.Id)) &&
                    ((d.Account, d.Id) == selected || account.Length != 0 && d.Account != account)),
                    .. found.Select(d => (d.Account, d.Id) == selected ? Chosen! : d)];
                devices = [.. devices.Where(d => IsConnected(d.Account))];
                NameOptions();
            }
            Listing = false;
            ListStatus = fault;
        });
    }

    internal void Start()
    {
        if (request == null || !visible && !asked || !screenOn || !Usable()) return;
        asked = false;
        started = Loading = true;
        Message = ClientText.Get(ClientKey.ActivityReading);
        Refresh.RaiseCanExecuteChanged();
        _ = Run(request with { Once = !visible });
    }

    private async Task Run(DeviceFollow asked)
    {
        long generation = following.Advance();
        var token = following.Token;
        string? fault;
        bool unasked = asked.Ask;
        request = asked with { Ask = false }; // The host finishes a request that has begun.
        try {
            var result = await commands.StreamAsync(HostMethods.For<DeviceFollow>(), asked, async part => {
                var news = part.Deserialize<DeviceActivity>(ApiWire.Json)!;
                var shown = Task.CompletedTask;
                await following.FinishReadAsync(generation, () => shown = Take(news));
                await shown;
            }, token);
            fault = result.IsOk() ? null : Refusal(result);
            if (result.Refusal == TextKey.AccountMissing && AccountMissing is { } readAccounts) await readAccounts(asked.Account);
            unasked &= !result.IsOk() && result.Status != ApiResult.Faults.Partial || result.Refusal == TextKey.RequestFailed;
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            return;
        } catch (Exception error) { // Any other end must also end the loading, or the page waits for ever.
            fault = Report(error);
        }
        await following.FinishReadAsync(generation, () => {
            Loading = false;
            Message = fault;
            if (unasked) request = request! with { Ask = true };
            started = visible && (!asked.Once || request!.Ask); // A page opened since a call that ends follows now, or waits for Retry when the request failed.
            if (!started) Start();
        });
    }

    private Task Take(DeviceActivity news)
    {
        last = news;
        ShowDevice(news.Device);
        devices[Array.FindIndex(devices, d => (d.Account, d.Id) == selected)] = news.Device;
        NameOptions();
        Describe();
        request = request! with { Ask = news.Device.Problem == TextKey.RequestFailed };
        Loading = false;
        Message = news.Device.Problem switch {
            TextKey.RequestFailed => ClientText.Format(ClientKey.HomeLine, ClientText.Get(ClientKey.Refresh), EngineText.Get(TextKey.RequestFailed)),
            { } key => EngineText.Get(key),
            null => null
        };
        return Task.WhenAll(ReportArrived?.Invoke() ?? Task.CompletedTask, Arrived());
    }

    private static string Refusal(ApiResult result) => result.Refusal is { } key ? EngineText.Get(key) : ClientText.Get(ClientKey.ActivityUnreadable);
}
