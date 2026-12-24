#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Android.Content;
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using CipherMode = Javax.Crypto.CipherMode;
using SyncShark.Android.Update;
using SyncShark.Dropbox;

namespace SyncShark.Android.Account;

/// <summary>Provides the shared store with authenticated, per-target files outside Android backup.</summary>
public sealed class TokenStore(Context context)
{
    private const string Provider = "AndroidKeyStore";
    private const string Alias = "dropbox-refresh";
    private const string Transformation = "AES/GCM/NoPadding";
    // The saved record starts with the 96-bit IV Android Keystore generates for GCM, with a full-length tag (NIST SP 800-38D).
    // Part of the stored format: another length could not open existing records.
    private const int IvBytes = 12;
    private const int TagBits = 128;

    /// <summary>Creates a shared credential store backed by the application's no-backup directory.</summary>
    public CredentialStore Open() => new(Read, Write, Delete);

    private string FileName(string target) => Path.Combine(context.NoBackupFilesDir!.AbsolutePath,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target))));

    private IKey Key(bool create)
    {
        using var store = KeyStore.GetInstance(Provider)!;
        store.Load(null);
        if (store.GetKey(Alias, null) is { } key) return key;
        if (!create) throw new CryptographicException(context.GetString(Resource.String.credential_key_unavailable));
        using var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, Provider)!;
        using var builder = new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt);
        using var parameters = builder.SetBlockModes(KeyProperties.BlockModeGcm)!.SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)!.Build();
        generator.Init(parameters);
        return generator.GenerateKey()!;
    }

    private (string Value, long Stamp)? Read(string target)
    {
        byte[] record;
        try { record = File.ReadAllBytes(FileName(target)); }
        catch (FileNotFoundException) { return null; }
        using var cipher = Cipher.GetInstance(Transformation)!;
        using var key = Key(false);
        using var parameters = new GCMParameterSpec(TagBits, record[..IvBytes]);
        cipher.Init(CipherMode.DecryptMode, key, parameters);
        cipher.UpdateAAD(Encoding.UTF8.GetBytes(target));
        var plaintext = cipher.DoFinal(record, IvBytes, record.Length - IvBytes)!;
        // The random IV also distinguishes successive writes of the same token for RemoveObserved.
        try { return (Encoding.UTF8.GetString(plaintext), BinaryPrimitives.ReadInt64BigEndian(record)); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    private void Write(string target, byte[] value)
    {
        using var cipher = Cipher.GetInstance(Transformation)!;
        using var key = Key(true);
        cipher.Init(CipherMode.EncryptMode, key);
        cipher.UpdateAAD(Encoding.UTF8.GetBytes(target));
        var ciphertext = cipher.DoFinal(value)!;
        var iv = cipher.GetIV()!;
        if (iv.Length != IvBytes) throw new CryptographicException(nameof(IvBytes));
        StagedFile.Replace(FileName(target), stream =>
        {
            stream.Write(iv);
            stream.Write(ciphertext);
        });
    }

    private void Delete(string target) => StagedFile.Delete(FileName(target));
}
