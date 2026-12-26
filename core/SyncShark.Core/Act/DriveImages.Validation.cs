#if WINDOWS
using SyncShark.Core.LocalFeed;
namespace SyncShark.Core.Act;

public static partial class DriveImages
{
    internal static void ValidatePair(string path,string? reserved) {
        reserved ??= Root;
        // The images folder exists only once a drive was mounted; until then its nearest existing parent gives its place.
        var existing=reserved;
        while(!Directory.Exists(existing) && Path.GetDirectoryName(existing) is {} parent) existing=parent;
        using var pair=DriveIdentity.Open(path,followLinks:true);
        using var stage=DriveIdentity.Open(existing,followLinks:true);
        var a=IdentityPaths.FinalPath(pair,volumeGuid:true);
        var b=IdentityPaths.FinalPath(stage,volumeGuid:true)+reserved[existing.Length..];
        if(string.Equals(a,b,StringComparison.OrdinalIgnoreCase) || PathNames.RelativeUnderLocalRoot(a,b)!=null || PathNames.RelativeUnderLocalRoot(b,a)!=null)
            throw new ItemFailedException(path,TextKey.DriveImagesInsidePair,null);
    }
}
#endif
