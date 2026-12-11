#if WINDOWS
using SyncShark.Core.LocalFeed;
namespace SyncShark.Core.Act;

public static partial class DriveImages
{
    internal static void ValidatePair(string path) => ValidatePair(path,EnsureRoot().FullName);
    internal static void ValidatePair(string path,string reserved) {
        using var pair=DriveIdentity.Open(path,followLinks:true);
        using var stage=DriveIdentity.Open(reserved,followLinks:true);
        var a=IdentityPaths.FinalPath(pair,volumeGuid:true); var b=IdentityPaths.FinalPath(stage,volumeGuid:true);
        if(string.Equals(a,b,StringComparison.OrdinalIgnoreCase) || PathNames.RelativeUnderLocalRoot(a,b)!=null || PathNames.RelativeUnderLocalRoot(b,a)!=null)
            throw new ItemFailedException(path,TextKey.DriveImagesInsidePair,null);
    }
}
#endif
