using SyncShark.Core.LocalFeed;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace SyncShark.Core.Tests.Convergence;

/// <summary>Read shell metadata directly; open payloads only for original paths in this world.</summary>
public sealed class RecycleBinReader
{
    private static IEnumerable<(string Meta,string Payload)> Owned(string runRoot) {
        using var user = WindowsIdentity.GetCurrent();
        var bin = Path.Combine(Path.GetPathRoot(Path.GetFullPath(runRoot))!, ResourceNames.WindowsBinFolder,user.User!.Value);
        if (!Directory.Exists(bin)) yield break;
        var extendedRoot = DriveIdentity.ToExtendedWindowsPath(runRoot);
        foreach (var meta in Directory.EnumerateFiles(bin,"$I*")) {
            using var input = File.Open(meta,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            using var reader = new BinaryReader(input,Encoding.Unicode);
            var version=reader.ReadInt64(); reader.ReadInt64(); reader.ReadInt64(); // original length and deletion time
            if(version!=1 && version!=2) continue;
            var chars=version==1 ? (input.Length-input.Position)/sizeof(char) : reader.ReadInt32();
            if(chars<=0 || chars>(input.Length-input.Position)/sizeof(char)) continue;
            var original=Encoding.Unicode.GetString(reader.ReadBytes(checked((int)chars*sizeof(char)))).TrimEnd('\0');
            if (!Path.IsPathFullyQualified(original) || PathNames.RelativeUnderLocalRoot(extendedRoot,DriveIdentity.ToExtendedWindowsPath(original)) is null) continue;
            var payload=Path.Combine(bin,"$R"+Path.GetFileName(meta)[2..]);
            if (File.GetAttributes(payload).HasFlag(FileAttributes.ReparsePoint)) continue;
            yield return (meta,payload);
        }
    }
    public IEnumerable<string> RecoveredVersions(string runRoot) {
        foreach(var (_,payload) in Owned(runRoot)) {
            if (Directory.Exists(payload)) { foreach(var e in TreeCompare.Local(payload)) if(e.Bytes is {} bytes) yield return VersionLedger.Id(bytes); }
            else { using var file=File.OpenRead(payload); yield return Convert.ToHexString(SHA256.HashData(file)); }
        }
    }
    // TrimAsync acts on an entire volume. Map only the disposable fixture, never its host volume.
    internal static async Task CheckTrim(PcUser pc,TimeProvider clock,TrimBin step,CancellationToken ct) {
        var sandbox=Directory.CreateDirectory(pc.At("trim-volume")).FullName;
        var drive=Enumerable.Range('A','Z'-'A'+1).Reverse().Select(c=>(char)c+":").First(d=>!DriveInfo.GetDrives().Any(v=>v.Name.StartsWith(d,StringComparison.OrdinalIgnoreCase)));
        var root=drive+Path.DirectorySeparatorChar;
        var marker=Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(sandbox,marker),marker);
        Map(sandbox);
        try {
            Check.Require(File.ReadAllText(Path.Combine(root,marker))==marker,"Trim volume is not the fixture");
            var bin=Directory.CreateDirectory(Path.Combine(sandbox,ResourceNames.RootBinFolder)).FullName;
            var cutoff=clock.GetUtcNow().AddDays(-SettingsParser.Load().RecycleBinTrimDays);
            foreach(var item in step.Entries) {
                Check.Require(PathNames.IsSingleSegment(item.Entry.Path),item.Entry.Path);
                var path=Path.Combine(bin,item.Entry.Path);
                if(item.Entry.Bytes==null) Directory.CreateDirectory(path); else File.WriteAllBytes(path,item.Entry.Bytes);
                File.SetCreationTimeUtc(path,(cutoff+item.CreationOffsetFromCutoff).UtcDateTime);
            }
            await global::SyncShark.Core.Act.RecycleBin.TrimAsync([root],clock,ct);
            TreeCompare.Multiset(step.ExpectedSurvivors,Directory.EnumerateFileSystemEntries(bin).Select(p=>Path.GetFileName(p)!),"trim survivors");
        } finally { Map("/D"); }
        void Map(string arg) {
            var info=new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"subst.exe")){UseShellExecute=false};
            info.ArgumentList.Add(drive);
            info.ArgumentList.Add(arg);
            using var process=System.Diagnostics.Process.Start(info)!;
            process.WaitForExit();
            Check.Require(process.ExitCode==0,"Could not map or release fixture volume");
        }
    }
    internal static void CleanInvocation() {
        foreach(var (meta,payload) in Owned(PcUser.InvocationRoot.FullName).ToArray()) {
            if(Directory.Exists(payload)) Directory.Delete(payload,true); else File.Delete(payload);
            File.Delete(meta);
        }
        PcUser.InvocationRoot.Delete();
    }
}
