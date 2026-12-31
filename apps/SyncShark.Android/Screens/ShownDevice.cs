using System.Collections.Generic;
using SyncShark.Host.Presentation;
using EngineText = SyncShark.Core.Contracts.Text;

namespace SyncShark.Android.Screens;

/// <summary>The other device that the app shows in place of this phone, and what has arrived of it. It holds data only, so turning the phone keeps it; it ends with the app, as the downloads do.</summary>
internal sealed class ShownDevice : AndroidX.Lifecycle.ViewModel
{
    /// <summary>The chosen device as it last described itself; null for this phone.</summary>
    internal DeviceInfo? Device { get; private set; }
    /// <summary>The last message of the follow; null until one came.</summary>
    internal DeviceActivity? News { get; private set; }
    /// <summary>The pairs of its report; null until it is here and when the device has not reported.</summary>
    internal IReadOnlyList<PairInfo>? Pairs { get; private set; }
    /// <summary>The pairs with activity, also those the device no longer has.</summary>
    internal IReadOnlyList<PairInfo> Known { get; private set; } = [];
    /// <summary>How often something new has arrived. It only rises, so a page that kept another number has to read once more.</summary>
    internal int Arrivals { get; private set; }
    /// <summary>Why something is missing.</summary>
    internal string? Problem;
    /// <summary>Whether the running follow still reads, or its first message is awaited.</summary>
    internal bool Loading;
    /// <summary>A choice or refresh asks; a failed request is retried only when Retry clears the problem.</summary>
    internal bool Ask;
    /// <summary>The last failure on this phone while the other device was shown; it is told after the return.</summary>
    internal string? Untold;

    /// <summary>Whether its format needs an update of this app: then only its name is shown.</summary>
    internal bool Newer => Device?.Problem == TextKey.DeviceFormatNewer;
    /// <summary>Whether the device's first report can still come, so that nobody knows yet whether it has reported.</summary>
    internal bool Awaited => !Newer && (News == null || Loading && News.Report == null);

    /// <summary>What a page says beside its rows or in their place, and whether Retry can help; null when nothing is to be said.</summary>
    internal (string Text, bool Retry)? Said
    {
        get
        {
            var none = News is { Report: null } && !Loading ? ClientText.Get(ClientKey.DeviceNoReport) : null;
            if (Newer) return (EngineText.Get(TextKey.DeviceFormatNewer), false);
            if (Problem != null) return (none == null ? Problem : Problem + System.Environment.NewLine + none, true);
            if (Awaited) return (News is { Busy: true } ? ClientText.Format(ClientKey.DeviceWait, Device!.Name) : ClientText.Get(ClientKey.LoadingRows), false);
            return none != null ? (none, false) : null;
        }
    }

    /// <summary>Takes another device, or this phone for null, without a report. A choice asks.</summary>
    internal void Choose(DeviceInfo? device)
    {
        Show(device, null);
        (Problem, Loading, Ask) = (null, false, device != null);
    }

    /// <summary>A follow begins: it asks no second time, and the wait of the one before is over. As with a new status of this phone its pairs are new objects, by which a page knows to read again what had failed.</summary>
    internal void Begin()
    {
        (Ask, Loading, Problem) = (false, true, null);
        Show(Device, News is { } last ? last with { Busy = false } : null);
    }

    /// <summary>Takes a message of the follow. Each tells the whole present state, so only one that brings something new is an arrival.</summary>
    internal void Take(DeviceActivity news)
    {
        Loading = news.Reading && news.Device.Problem != TextKey.DeviceFormatNewer;
        // A host that has only begun to read knows less than what is shown.
        if (Loading && News != null && news is { Report: null, Latest: null, History: 0 }) news = News with { Reading = true, Busy = news.Busy, RetryAtUtc = news.RetryAtUtc };
        Ask = !Loading && news.Device.Problem == TextKey.RequestFailed;
        Problem = Loading ? null : OtherDevices.ProblemText(news.Device);
        bool arrived = !OtherDevices.SameReport(news, News) || History(news) != History(News);
        (Device, News) = (news.Device, news);
        if (!arrived) return;
        Show(news.Device, news);
        Arrivals++;
    }

    // What was joined of its history, and why some is missing; that a request failed brings nothing.
    private static (long Pieces, TextKey? Missing) History(DeviceActivity? news) =>
        (news?.History ?? 0, news?.Device.Problem is TextKey.RequestFailed ? null : news?.Device.Problem);

    private void Show(DeviceInfo? device, DeviceActivity? news)
    {
        (Device, News) = (device, news);
        Known = device == null ? [] : OtherDevices.Pairs(device);
        Pairs = device == null || Newer || news?.Report is not { } report ? null : OtherDevices.Reported(device, report);
    }
}
