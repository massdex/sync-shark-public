namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>Turns a host reply's outcome into the sentence the Desktop shows.</summary>
public static class HostOutcomeText
{
    internal static bool SaveFailed(ApiResult result) => result is { Status: ApiResult.Failed, Refusal: TextKey.SettingsSaveFailed };
    internal static bool TryAgain(ApiResult result, Services.IDialogService dialogs) => SaveFailed(result) &&
        dialogs.Confirm(new(ClientText.Get(ClientKey.SettingsPage), Display(result), ClientText.Get(ClientKey.TryAgain), ClientText.Get(ClientKey.Cancel), false));
    internal static string ForPair(string name,string text) => name + ": " + text;
    /// <summary>The reply's sentence, naming the pair if one is given; <paramref name="other"/> replaces the general sentences for a reply that does not say why.</summary>
    internal static string ForPair(string? name,ApiResult result,ClientKey? other = null)
    {
        var text = result.ShownReason();
        if (text == null) {
            switch (result.Status) {
                case ApiResult.Unavailable: return ClientText.Get(ClientKey.ConnectionFailedTitle);
                case ApiResult.NotRunning: return ClientText.Get(ClientKey.ConnectionNotRunningTitle);
                case ApiResult.NotTrusted: return ClientText.Get(ClientKey.ConnectionNotTrustedTitle);
            }
            text = other is {} key ? ClientText.Get(key) : result.Status switch { ApiResult.Ok => ClientText.Get(ClientKey.RunOutcomeCompleted), ApiResult.Unknown => ClientText.Get(ClientKey.ResultUnknown), _ => ClientText.Get(ClientKey.SyncSharkDidNotComplete) };
        }
        return name == null ? text : ForPair(name,text);
    }
    internal static string? Failure(string name,ApiResult result) => result.IsOk() ? null : ForPair(name,result);
    internal static string Display(ApiResult result) => ForPair(null,result);
    internal static T? Data<T>(ApiResult reply) => ApiExchange.Optional<T>(reply);
}
