using System.Diagnostics;
using System.IO;
using Massdex.SyncShark.Desktop.Tests.Layout;
using Microsoft.Data.Sqlite;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.Services;

/// <summary>Checks that setup's copy of the store opens with every committed row.</summary>
public sealed class UpdateBackupTests
{
    [Fact]
    public async Task Cold_backup_with_uncheckpointed_WAL_reopens_with_committed_data()
    {
        var root=Directory.CreateTempSubdirectory(); var engine=root.CreateSubdirectory(ResourceNames.EngineFolder);
        var database=Path.Combine(root.FullName,ResourceNames.DatabaseFile);
        try {
            using (var writer=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Pooling=false}.ToString())) {
                writer.Open(); using var sql=writer.CreateCommand(); sql.CommandText="PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; CREATE TABLE proof(value); INSERT INTO proof VALUES(42);"; sql.ExecuteNonQuery();
                // Nothing changes during this copy. Closing the writer then checkpoints only the source, not this cold fixture.
                foreach (var suffix in new[]{"","-wal","-shm"}) File.Copy(database+suffix,Path.Combine(engine.FullName,ResourceNames.DatabaseFile+suffix));
            }
            var fixture=Path.GetFullPath(Path.Combine(SourceTextFenceTests.DesktopSource(),"../../tools/Import-SyncSharkSetupFixture.ps1"));
            var start=new ProcessStartInfo("powershell.exe") { UseShellExecute=false };
            foreach (var word in new[]{"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-Command","$ErrorActionPreference='Stop'; . $env:BACKUP_FIXTURE; $pipe=Open-SetupHostReservation; try { Backup-SetupDatabase $env:BACKUP_ROOT ([version]'1.2.3') } finally {$pipe.Dispose()}"}) start.ArgumentList.Add(word);
            start.Environment["BACKUP_FIXTURE"]=fixture;start.Environment["BACKUP_ROOT"]=root.FullName;
            using var child=Process.Start(start)!;await child.WaitForExitAsync();Assert.Equal(0,child.ExitCode);
            var copy=Assert.Single(Directory.GetDirectories(Path.Combine(root.FullName,"backups")));
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(copy,ResourceNames.DatabaseFile),Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
            db.Open();using var read=db.CreateCommand();read.CommandText="SELECT value FROM proof";Assert.Equal(42L,read.ExecuteScalar());
        } finally { root.Delete(true); }
    }
}
