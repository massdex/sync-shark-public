#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using Android.Content;
using SyncShark.Dropbox;
using Grant = (string AccessToken, string? RefreshToken, System.DateTime ExpiresUtc, string? AccountId, System.Collections.Generic.IReadOnlyList<string> Scopes);

namespace SyncShark.Android.Account;

/// <summary>Connects one shared sign-in attempt to its private Android return activity.</summary>
public sealed class SignInBrowser(Context context) : SignIn.IAuthorizer
{
    internal const string AttemptExtra = "attempt";
    private static readonly object Gate = new();
    private static TaskCompletionSource<Grant>? pending;
    private static string? attempt;

    /// <summary>Waits for the SDK's grant, or releases the attempt on caller cancellation.</summary>
    public async Task<Grant> AuthorizeAsync(DropboxApi api, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource<Grant>(TaskCreationOptions.RunContinuationsAsynchronously);
        string id = Guid.NewGuid().ToString();
        lock (Gate) { pending = completion; attempt = id; }
        try
        {
            using var intent = new Intent(context, typeof(SignInReturn));
            intent.PutExtra(AttemptExtra, id);
            intent.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(intent);
            return await completion.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally { lock (Gate) { pending = null; attempt = null; } }
    }

    // An old or process-restored activity cannot complete a newer attempt.
    internal static TaskCompletionSource<Grant>? ForAttempt(string? id)
    {
        lock (Gate) return id == attempt ? pending : null;
    }
}
