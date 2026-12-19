using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>Turns a host reply's outcome into the sentence the Desktop shows.</summary>
public static class HostOutcomeText
{
    internal static bool SaveFailed(ApiResult result) => result is { Status: ApiResult.Failed, Refusal: TextKey.SettingsSaveFailed };
    internal static bool TryAgain(ApiResult result, Services.IDialogService dialogs) => SaveFailed(result) &&
        dialogs.Confirm(new(ClientText.Get(ClientKey.SettingsPage), Display(result), ClientText.Get(ClientKey.TryAgain), ClientText.Get(ClientKey.CancelSafe), false));
    internal static string ForPair(string name,string text) => name + ": " + text;
    internal static string ForPair(string? name,ApiResult result)
    {
        var text = result.ShownReason();
        if (text == null) {
            switch (result.Status) {
                case ApiResult.Unavailable: return ClientText.Get(ClientKey.ConnectionNoAnswerTitle);
                case ApiResult.NotRunning: return ClientText.Get(ClientKey.ConnectionNotRunningTitle);
                case ApiResult.NotTrusted: return ClientText.Get(ClientKey.ConnectionNotTrustedTitle);
            }
            text = result.Status switch { ApiResult.Ok => DesktopText.Get("RunOutcomeCompleted"), ApiResult.Unknown => DesktopText.Get("ResultUnknown"), _ => ClientText.Get(ClientKey.SyncSharkDidNotComplete) };
        }
        return name == null ? text : ForPair(name,text);
    }
    internal static string? Failure(string name,ApiResult result) => result.IsOk() ? null : ForPair(name,result);
    internal static string Display(ApiResult result) => ForPair(null,result);
    internal static T? Data<T>(ApiResult reply) => ApiExchange.Optional<T>(reply);
}
