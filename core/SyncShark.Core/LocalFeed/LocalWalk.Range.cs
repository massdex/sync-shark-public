namespace SyncShark.Core.LocalFeed;

public static partial class LocalWalk
{
    internal static DirectoryIdentity Expected(RootIds ids)
    {
        var bits = ids.LocalRootFileId.Split(':');
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        if (bits.Length is < 1 or > 2 || !ulong.TryParse(bits[^1], System.Globalization.NumberStyles.None, culture, out var low)) throw new InvalidDataException(Text.Get(TextKey.RootLocalIdentityUnavailable));
        return new(unchecked((ulong)ids.VolumeSerial), low, bits.Length == 1 ? null : ulong.Parse(bits[0], culture));
    }

    internal static LocalSeen? ReadRangeRoot(string root, RootIds expected, string range)
    {
        var names = PathNames.NormalizeRelative(range).Split('/');
        var dir = DriveIdentity.Open(root, list: true, expectedRoot: Expected(expected));
        try
        {
            var path = string.Empty;
            for (var i = 0; ; i++)
            {
                var row = Named(dir, names[i]);
                if (row == null) return null;
                path = PathNames.Child(path, row.Name);
                if (i == names.Length - 1) return new(path, LocalStat.Read(Path.Combine(root, path)));
                if (!row.Attributes.HasFlag(FileAttributes.Directory)) return null;
                var child = OpenListed(dir, row.Name, row.FileId, path, out _, out var skip, out _);
                if (skip is not null) { child.Dispose(); throw new ChangedUnderneathException(path); }
                dir.Dispose(); dir = child;
            }
        }
        finally { dir.Dispose(); }
    }
}
