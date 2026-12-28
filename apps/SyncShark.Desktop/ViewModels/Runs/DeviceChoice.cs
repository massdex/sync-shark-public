using System.Globalization;
using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using EngineText = SyncShark.Core.Contracts.Text;
using LogFiles = SyncShark.Cli.Shared.LogFiles;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>The devices Activity can show, and the one request that brings the chosen device's activity here while its page is on screen.</summary>
public sealed class DeviceChoice : ViewModelBase, IDisposable
{
    private static readonly (string Account, string Id) ThisDevice = (string.Empty, string.Empty);
    private readonly IStructuredHost commands;
    private readonly FreshnessGate listing, following;
    private DeviceInfo[] devices = [];
    private (string Account, string Id) selected = ThisDevice;
    private DeviceFollow? request; // What the running, stopped or failed follow asks for; null until the chosen device's page is read.
    private DateTimeOffset? latest;
    private string? message, listStatus, subtitle;
    private bool loading, readingList;
    private bool open, started, visible = true, screenOn = true;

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
            request = request! with { Ask = true };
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
    /// <summary>Chooses the account of a device picked among all accounts; false when the user kept the old scope.</summary>
    internal Func<string, Task<bool>>? ChooseAccount { get; set; }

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
        var shared = shown.GroupBy(d => d.Name).Where(g => g.DistinctBy(d => d.Id).Skip(1).Any()).Select(g => g.Key).ToHashSet();
        var options = shown.Select(d => {
            // The start of an ID is the first group of its GUID.
            var name = shared.Contains(d.Name) ? ClientText.Format(ClientKey.DeviceDetail, d.Name, Guid.Parse(d.Id).ToString().Split('-')[0]) : d.Name;
            return KeyValuePair.Create((d.Account, d.Id),
                account.Length == 0 ? ClientText.Format(ClientKey.DeviceDetail, name, AccountName.Label(AccountNames(), d.Account)) : name);
        }).Prepend(Options[0]).ToArray();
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

    /// <summary>The chosen device's name, the time of its newest downloaded line and its folder; null for this device.</summary>
    public string? Subtitle { get => subtitle; private set => SetProperty(ref subtitle, value); }
    private void Describe() => Subtitle = Chosen is not { } device ? null : NewerFormat ? device.Name : string.Join(Environment.NewLine, new[] {
        Options.First(o => o.Key == selected).Value,
        latest?.LocalDateTime is { } at ? ClientText.Format(ClientKey.DeviceLatest, at.ToString(CultureInfo.CurrentCulture.DateTimeFormat.MonthDayPattern), at.ToShortTimeString()) : null,
        ClientText.Format(ClientKey.DeviceFolder, device.Id) }.Where(line => line != null));

    internal DeviceInfo? Chosen { get; private set; }
    internal bool NewerFormat => Chosen?.Problem == TextKey.DeviceFormatNewer;

    /// <summary>The chosen device's pairs. None of them runs here, so none is followed or shows files in progress.</summary>
    internal IReadOnlyCollection<PairInfo> Pairs { get; private set; } = [];
    private void ShowDevice(DeviceInfo? device)
    {
        Pairs = device == null ? [] : device.Pairs.Select(pair => new PairInfo(
            new(pair.Key, pair.Value, string.Empty, string.Empty, string.Empty, device.Account, new([], []), null, null), false, null, null, null)).ToArray();
        Chosen = device;
    }

    /// <summary>Brings the chosen device's activity since a day; a running request that already covers the day goes on.</summary>
    internal void Follow(DateTime since)
    {
        if (!Away) return;
        bool covered = request != null && since >= request.Since;
        if (!covered) request = new(selected.Account, selected.Id, since, request?.Ask ?? true);
        if (!covered || !started) Start();
    }

    /// <summary>Ends the request until <see cref="Follow"/> or the return to the screen starts it again.</summary>
    internal void Stop()
    {
        following.Advance();
        started = Loading = false;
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
        if (value) Start(); else Stop();
    }

    /// <summary>Returns to this device unless the chosen one belongs to the account, and names the entries for that account.</summary>
    internal void KeepIn(string account)
    {
        if (Away && selected.Account != account) Leave();
        NameOptions();
    }

    /// <summary>Returns to this device; the caller shows its page.</summary>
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
        Choose(key);
        if (key != ThisDevice && key.Account != Account())
        {
            if (await ChooseAccount!(key.Account)) return; // The account's own page read already showed the device.
            Leave();
        }
        await Picked();
    }

    private void Choose((string Account, string Id) key)
    {
        bool wasAway = Away;
        selected = key;
        ShowDevice(Away ? devices.First(d => (d.Account, d.Id) == key) : null);
        request = null;
        latest = null;
        Stop();
        OnPropertyChanged(nameof(Selected));
        if (Away != wasAway) OnPropertyChanged(nameof(Away));
        Describe();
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
                NameOptions();
            }
            Listing = false;
            ListStatus = fault;
        });
    }

    internal void Start()
    {
        if (request == null || !visible || !screenOn || !Usable()) return;
        started = Loading = true;
        Message = ClientText.Get(ClientKey.ActivityReading);
        Refresh.RaiseCanExecuteChanged();
        _ = Run(request);
    }

    private async Task Run(DeviceFollow asked)
    {
        long generation = following.Advance();
        var token = following.Token;
        string fault;
        try {
            var result = await commands.StreamAsync(HostMethods.For<DeviceFollow>(), asked, async part => {
                var news = part.Deserialize<DeviceActivity>(ApiWire.Json)!;
                var shown = Task.CompletedTask;
                await following.FinishReadAsync(generation, () => shown = Take(news));
                await shown;
            }, token);
            fault = Refusal(result);
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            return;
        } catch (Exception error) { // Any other end must also end the loading, or the page waits for ever.
            fault = Report(error);
        }
        await following.FinishReadAsync(generation, () => {
            Loading = false;
            Message = fault;
        });
    }

    private Task Take(DeviceActivity news)
    {
        ShowDevice(news.Device);
        devices[Array.FindIndex(devices, d => (d.Account, d.Id) == selected)] = news.Device;
        latest = news.Latest;
        NameOptions();
        Describe();
        request = request! with { Ask = news.Device.Problem == TextKey.RequestFailed };
        Loading = false;
        Message = news.Device.Problem switch {
            TextKey.RequestFailed => ClientText.Format(ClientKey.HomeLine, ClientText.Get(ClientKey.Refresh), EngineText.Get(TextKey.RequestFailed)),
            { } key => EngineText.Get(key),
            null => null
        };
        return Arrived();
    }

    private static string Refusal(ApiResult result) => result.Refusal is { } key ? EngineText.Get(key) : ClientText.Get(ClientKey.ActivityUnreadable);
}
