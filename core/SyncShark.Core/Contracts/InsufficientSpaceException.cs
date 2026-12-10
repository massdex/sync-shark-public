using System.ComponentModel;

namespace SyncShark.Core.Contracts;

/// <summary>A write stopped because its volume is full. Storage wraps SQLite FULL in it; the cause stays inner.</summary>
public sealed class InsufficientSpaceException(Exception inner)
    : Exception(Text.Get(TextKey.FailLocalNoSpace), inner)
{
    // winerror.h: ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL and their exact HRESULT_FROM_WIN32 forms.
    internal static bool IsDiskFull(int hr) => hr is unchecked((int)0x80070070) or unchecked((int)0x80070027);
    internal static bool IsDiskFull(Exception error) => error switch
    {
        IOException { InnerException: Win32Exception native } => IsDiskFull(native),
        InsufficientSpaceException or Win32Exception { NativeErrorCode: 112 or 39 } => true,
        _ => IsDiskFull(error.HResult)
    };
}
