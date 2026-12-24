#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Android.Content;
using Android.Content.PM;
using static SyncShark.Cli.Shared.ReleaseMetadata;

namespace SyncShark.Android.Update;

/// <summary>Compares only current signing certificates; a signing history is not a current signer.</summary>
internal static class UpdatePackageVerifier
{
    internal static PackageInfo Installed(Context context) => context.PackageManager!.GetPackageInfo(context.PackageName!, PackageInfoFlags.SigningCertificates)!;

    internal static void Verify(Context context, string path)
    {
        using var archive = context.PackageManager!.GetPackageArchiveInfo(path, PackageInfoFlags.SigningCertificates) ?? throw Invalid();
        using var installed = Installed(context);
        if (!Accepts(installed.PackageName, installed.LongVersionCode, Signers(installed),
            archive.PackageName, archive.LongVersionCode, Signers(archive))) throw Invalid();
    }

    private static string[] Signers(PackageInfo info) => info.SigningInfo?.GetApkContentsSigners()?
        .Select(signature => Convert.ToHexString(signature.ToByteArray()!)).ToArray() ?? [];

    internal static bool Accepts(string? package, long code, string[] current, string? candidate, long next, string[] signers) =>
        !string.IsNullOrEmpty(package) && package == candidate && next > code && current.Length > 0 && current.All(s => !string.IsNullOrEmpty(s)) &&
        new HashSet<string>(current, StringComparer.Ordinal).SetEquals(signers);
}
