using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>Turns a changing-call outcome into the sentence the Desktop shows.</summary>
public static class HostOutcomeText
{
    /// <summary>Show both command streams without changing their content.</summary>
    internal static string Display(CommandReply reply) => string.Join(Environment.NewLine, new[] {reply.Stdout,reply.Stderr}.Where(s => s.Length != 0));

    /// <summary>The host's refusal text, or the honest fallback sentence for each non-success outcome.</summary>
    public static string? Message(ChangeOutcome outcome, string? refusalText)
    {
        return outcome switch
        {
            ChangeOutcome.Done => null,
            ChangeOutcome.Refused => refusalText ?? DesktopText.Get("SyncSharkRefusedChange"),
            ChangeOutcome.HostNotRunning => DesktopText.Get("SyncSharkNotRunning"),
            ChangeOutcome.HostNotTrusted => DesktopText.Get("SyncSharkNotTrusted"),
            ChangeOutcome.LostReply => DesktopText.Get("ResultUnknown"),
            _ => refusalText ?? DesktopText.Get("SyncSharkDidNotComplete"),
        };
    }
}
