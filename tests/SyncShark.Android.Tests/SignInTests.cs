using Android.App;
using System.Security.Cryptography;
using System.Text;
using SyncShark.Android.Account;
using SyncShark.Dropbox;

namespace SyncShark.Android.Tests;

internal sealed class SignInTests(Context context) : ContextWrapper(context)
{
    // Consent is completed by a person, so this opt-in test allows the same five minutes as one
    // production authorization attempt (SignIn's AuthorizationBound); it is not a settle window.
    private static readonly TimeSpan ConsentBound = TimeSpan.FromMinutes(5);
    private Intent? launched;
    public override void StartActivity(Intent? intent) => launched = new Intent(intent!);

    internal static async Task AttemptCorrelation(Context context)
    {
        using var capture = new SignInTests(context);
        var browser = new SignInBrowser(capture);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
        // The Android browser adapter delegates OAuth to the SDK, not the shared HTTP client.
        var pending = browser.AuthorizeAsync(null!, timeout.Token);
        using var intent = capture.launched!;
        using var expected = new Intent(context, typeof(SignInReturn));
        string? id = intent.GetStringExtra(SignInBrowser.AttemptExtra);
        Check.Require(id != null && intent.Component!.Equals(expected.Component) && SignInBrowser.ForAttempt(ResourceNames.NewId()) == null, nameof(SignInReturn));
        var completion = SignInBrowser.ForAttempt(id)!;
        var grant = (ResourceNames.NewId(), ResourceNames.NewId(), DateTime.UtcNow, (string?)null, SignIn.RequiredScopes);
        Check.Require(completion.TrySetResult(grant), nameof(SignInBrowser.ForAttempt));
        var result = await pending;
        Check.Require(result.AccessToken == grant.Item1 && result.RefreshToken == grant.Item2 && SignInBrowser.ForAttempt(id) == null, nameof(SignInBrowser.AuthorizeAsync));
    }

    // Opt-in on an instrumented install built with the registered app key. A tester completes consent.
    internal static async Task SameAppReturn(Context context)
    {
        using var uri = global::Android.Net.Uri.Parse($"db-{SignIn.ClientId}://1/connect");
        using var callback = new Intent(Intent.ActionView,uri);
        callback.AddCategory(Intent.CategoryBrowsable);
        callback.SetPackage(context.PackageName);
        using var target = callback.ResolveActivity(context.PackageManager!);
        Check.Require(target?.PackageName == context.PackageName && target?.ClassName == "com.dropbox.core.android.AuthActivity",nameof(SameAppReturn));
        var grant = await SignIn.RunAuthorizationAttemptAsync(CancellationToken.None,ConsentBound,
            token=>new SignInBrowser(context).AuthorizeAsync(null!,token));
        Check.Require(!string.IsNullOrEmpty(grant.AccessToken) && !string.IsNullOrEmpty(grant.RefreshToken) &&
            grant.ExpiresUtc > DateTime.UtcNow && SignIn.GrantAccepted(grant.Scopes),nameof(SameAppReturn));
    }

    internal static Task Run(Instrumentation runner)
    {
        var context = runner.TargetContext!;
        using var disk = new TestStorage(context);
        using var isolated = new TestStorage.BinContext(context, disk.State);
        var id = Connections.CreateConnectionId(ResourceNames.NewId());
        var marker = ResourceNames.NewId(); // Synthetic, never an account credential.
        var store = new TokenStore(isolated).Open();
        var plain = Encoding.UTF8.GetBytes(marker);
        try
        {
            store.Save(id, marker);
            Check.Require(new TokenStore(isolated).Open().ReadOwn(id) == marker, nameof(TokenStore.Open));
            var record = Directory.EnumerateFiles(disk.State).Single();
            Check.Require(Path.GetRelativePath(context.NoBackupFilesDir!.AbsolutePath, record).Split(Path.DirectorySeparatorChar)[0] != "..", nameof(Context.NoBackupFilesDir));
            Check.Require(File.ReadAllBytes(record).AsSpan().IndexOf(plain) < 0, nameof(TokenStore));
            // The account list is the serializable projection; it carries membership, not the refresh token.
            var list = new Connections(); string root = disk.State, readRoot = root;
            list.SetConnected(root, ref readRoot, id, true);
            Check.Require(list.Read(root).Single() == id, nameof(Connections.Read));
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                Check.Require(File.ReadAllBytes(file).AsSpan().IndexOf(plain) < 0, nameof(CredentialStore));
            var ciphertext = File.ReadAllBytes(record);
            // Original on-disk format: 12-byte nonce, plaintext-sized ciphertext, 16-byte tag.
            Check.Require(ciphertext.Length == 12 + plain.Length + 16, nameof(TokenStore));
            WriteLegacyRecord(record, CredentialStore.AccountTarget(id), plain);
            Check.Require(store.ReadOwn(id) == marker, "Original Android token encoding no longer opens");
            ciphertext[^1] ^= 1; File.WriteAllBytes(record, ciphertext);
            try { store.ReadOwn(id); throw new InvalidDataException(nameof(CredentialStore.ReadOwn)); }
            catch (Javax.Crypto.AEADBadTagException) { }
            CheckLog(marker);
        }
        finally { store.Remove(id); CryptographicOperations.ZeroMemory(plain); }
        Check.Require(store.ReadOwn(id) == null, nameof(CredentialStore.Remove));
        return Task.CompletedTask;
    }

    // Use the old writer independently: Android's generated IV, then DoFinal, with no length prefix.
    private static void WriteLegacyRecord(string path, string target, byte[] plain)
    {
        using var keys = Java.Security.KeyStore.GetInstance("AndroidKeyStore")!;
        keys.Load(null);
        using var key = keys.GetKey("dropbox-refresh", null)!;
        using var cipher = Javax.Crypto.Cipher.GetInstance("AES/GCM/NoPadding")!;
        cipher.Init(Javax.Crypto.CipherMode.EncryptMode, key);
        cipher.UpdateAAD(Encoding.UTF8.GetBytes(target));
        using var file = File.Create(path);
        file.Write(cipher.GetIV()!);
        file.Write(cipher.DoFinal(plain)!);
    }

    private static void CheckLog(string marker)
    {
        string witness = ResourceNames.NewId();
        global::Android.Util.Log.Info("SyncTests", witness);
        // A unique witness proves the dump includes this attempt; never echo the dump.
        using var logger = new Java.Lang.ProcessBuilder("logcat", "-d").Start()!;
        using var stream = logger.InputStream!;
        using var captured = new MemoryStream();
        stream.CopyTo(captured);
        string output = Encoding.UTF8.GetString(captured.ToArray());
        Check.Require(logger.WaitFor() == 0 && output.Contains(witness, StringComparison.Ordinal) && !output.Contains(marker, StringComparison.Ordinal), nameof(CheckLog));
    }
}
