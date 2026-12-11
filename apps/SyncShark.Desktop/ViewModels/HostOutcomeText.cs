using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>Turns a host reply's outcome into the sentence the Desktop shows.</summary>
public static class HostOutcomeText
{
    internal static string ForPair(string name,string text) => name + ": " + text;
    internal static string ForPair(string name,ApiResult result) => ForPair(name,Display(result));
    internal static string? Failure(string name,ApiResult result) => result.IsOk() ? null : ForPair(name,result);
    internal static string Display(ApiResult result) => result.ShownReason() ?? (result.Status switch { ApiResult.Ok => DesktopText.Get("RunOutcomeCompleted"), ApiResult.Unknown=>DesktopText.Get("ResultUnknown"), _=>result.Status });
    internal static T? Data<T>(ApiResult reply) => ApiExchange.Optional<T>(reply);
}
