#nullable enable
using System;
using System.IO;
using System.Linq;
using Android.App;
using Android.Content.PM;
using Android.OS;
using Com.Dropbox.Core;
using Com.Dropbox.Core.Android;
using SyncShark.Dropbox;

namespace SyncShark.Android.Account;

/// <summary>Initiates SDK authorization and consumes the SDK result when this activity resumes.</summary>
[Activity(Exported = false, LaunchMode = LaunchMode.SingleTask)]
public sealed class SignInReturn : Activity
{
    private const string Started = "sdkStarted";
    private const string KeyMetadata = "io.massdex.syncshark.dropboxKey";
    private const string MissingExpiry = "Dropbox did not supply an access token expiry.";
    private bool started;

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        started = state?.GetBoolean(Started) == true;
    }

    protected override void OnSaveInstanceState(Bundle state)
    {
        state.PutBoolean(Started, started);
        base.OnSaveInstanceState(state);
    }

    protected override void OnResume()
    {
        base.OnResume();
        var completion = SignInBrowser.ForAttempt(Intent?.GetStringExtra(SignInBrowser.AttemptExtra));
        if (completion is null) { Finish(); return; }
        try
        {
            if (!started)
            {
                var scheme = PackageManager!.GetApplicationInfo(PackageName!, PackageInfoFlags.MetaData)!.MetaData!.GetString(KeyMetadata)!;
                using var config = new DbxRequestConfig(PackageName!);
                started = true;
                Auth.StartPkce(this, scheme["db-".Length..], config, SignIn.RequiredScopes.ToArray());
                return;
            }
            using var credential = Auth.DbxCredential;
            if (credential is null) completion.TrySetCanceled();
            else completion.TrySetResult((credential.AccessToken!, credential.RefreshToken,
                DateTimeOffset.FromUnixTimeMilliseconds(credential.ExpiresAt?.LongValue() ?? throw new InvalidDataException(MissingExpiry)).UtcDateTime, null,
                (Auth.Scope ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries)));
        }
        catch (Exception error) { completion.TrySetException(error); }
        Finish();
    }
}
