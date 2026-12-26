using System.Globalization;

namespace SyncShark.Core.LocalFeed;

/// <summary>The native signed text representation of a local file identity.</summary>
internal static class LocalIdentity
{
    // The store and the listing hold these bits as a signed number.
    internal static string FileIdText(ulong fileId) =>
        unchecked((long)fileId).ToString(CultureInfo.InvariantCulture);
}
