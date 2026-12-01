using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.LocalFeed;
namespace SyncShark.Core.Tests.Act;
internal static class InUseChecks
{
    public static Task Run()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var pair=LocalWalkChecks.Pair(dir.FullName); var path=Path.Combine(dir.FullName,"file"); File.WriteAllText(path,"locked");
            var expected=LocalStat.Read(path); using(var held=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            {
                try {using var read=LocalWrites.Source(pair,"file",expected); throw new InvalidDataException("Read a locked source");}
                catch(IOException e) when(LocalErrors.Cause(e,TextKey.ReadLocalFailed)==TextKey.FailLocalInUse) { }
            }
            using var available=LocalWrites.Source(pair,"file",expected); Check.Require(available.Length==expected!.Size,"Source did not recover after release");
        }
        finally {dir.Delete(true);}
        return Task.CompletedTask;
    }
}
