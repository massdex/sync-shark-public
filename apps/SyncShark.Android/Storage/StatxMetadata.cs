using System;
using System.ComponentModel;
using System.IO;
using Android.Systems;
using Microsoft.Win32.SafeHandles;
using SyncShark.Core.Contracts;
using Metadata = SyncShark.Cli.Shared.StatxMetadata;

namespace SyncShark.Android.Storage;

/// <summary>Which item stands at a path or behind an open file, and which version of it; the shared reader makes the call and this owns Android's answer to a refusal.</summary>
internal static class StatxMetadata
{
    internal static bool TryRead(string path, out Metadata stat)
    {
        var error = Metadata.Read(path, out stat);
        if (error == OsConstants.Enoent || error == OsConstants.Enotdir) return false;
        if (error != 0) throw Failure(path, error);
        Require(path, stat.HasIdentity);
        return true;
    }

    /// <summary>The folder at a path, for a later look whether the same one is still there.</summary>
    internal static (long Device, long Inode) Identity(string path)
    {
        if (!TryRead(path, out var stat)) throw new ChangedUnderneathException(path);
        return (stat.Device, stat.Inode);
    }

    /// <summary>The version of the file at a path; a link is never its target.</summary>
    internal static (long Device, long Inode, long Size, long Modified, long ModifiedNs, long Changed, long ChangedNs) Stamp(string path) =>
        TryRead(path, out var stat) ? Version(stat, path) : throw new ChangedUnderneathException(path);

    /// <summary>The version of an open file, also after another file has taken its <paramref name="path"/>.</summary>
    internal static (long Device, long Inode, long Size, long Modified, long ModifiedNs, long Changed, long ChangedNs) Stamp(SafeFileHandle file, string path)
    {
        var error = Metadata.Read(file, out var stat);
        if (error == 0) return Version(stat, path);
        // Shared storage can answer for an open file by its name, which may be gone.
        throw error == OsConstants.Enoent ? new ChangedUnderneathException(path) : Failure(path, error);
    }

    private static (long, long, long, long, long, long, long) Version(in Metadata stat, string path)
    {
        Require(path, stat.HasVersion);
        return (stat.Device, stat.Inode, stat.Length, stat.Modified, stat.ModifiedNanos, stat.Changed, stat.ChangedNanos);
    }

    internal static void RequireFileData(this in Metadata stat, string path) => Require(path, stat.HasFileData);

    private static void Require(string path, bool supplied)
    {
        if (!supplied) throw Failure(path, OsConstants.Eio);
    }

    /// <summary>The managed exception the engine knows for a refused metadata call; the native error stays inner.</summary>
    internal static Exception Failure(string path, int errno)
    {
        var native = new Win32Exception(errno);
        var message = Text.Get(TextKey.PathFailure, (TextArg.Path, path), (TextArg.Message, native.Message));
        return errno == OsConstants.Eacces || errno == OsConstants.Eperm
            ? new UnauthorizedAccessException(message, native) : new IOException(message, native);
    }
}
