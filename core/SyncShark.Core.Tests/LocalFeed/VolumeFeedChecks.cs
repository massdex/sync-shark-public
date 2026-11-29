using SyncShark.Core.LocalFeed;
namespace SyncShark.Core.Tests.LocalFeed;
internal static class VolumeFeedChecks
{
    public static async Task Run()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var journal=new UsnJournal(); var start=journal.Current(dir.FullName);
            var name="probe"; var path=Path.Combine(dir.FullName,name); File.WriteAllText(path,"journal fixture");
            var file=unchecked((ulong)LocalStat.Read(path)!.FileId); var parent=DriveIdentity.Read(dir.FullName).Identity.FileId;
            var end=journal.Current(dir.FullName); var position=start; var found=false;
            while(position.NextUsn<end.NextUsn)
            {
                var page=await journal.ReadAsync(dir.FullName,position,end,SettingsParser.Load().JournalPageBufferBytes,default);
                Check.Require(page.Records is not null && page.ConsumedNextUsn>position.NextUsn && page.ConsumedNextUsn<=end.NextUsn,$"Journal page {page.Status}, native error {page.NativeError}");
                found |= page.Records!.Any(row=>row.FileId==file && row.ParentId==parent && row.Name==name);
                position=position with {NextUsn=page.ConsumedNextUsn};
            }
            Check.Require(found,"Hosted NTFS journal did not return the closed fixture's V2 record");
        }
        finally { dir.Delete(true); }
    }
}
