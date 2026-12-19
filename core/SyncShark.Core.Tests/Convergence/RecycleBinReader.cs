using SyncShark.Core.LocalFeed;
using System.Security.Principal;
using System.Text;

namespace SyncShark.Core.Tests.Convergence;

/// <summary>Read private fixture payloads. Shell metadata is used only to clean up the separate user-shell operation.</summary>
public sealed class RecycleBinReader
{
    private static string? OriginalPath(string meta) {
        try {
            using var input = File.Open(meta,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            using var reader = new BinaryReader(input,Encoding.Unicode);
            var version=reader.ReadInt64(); reader.ReadInt64(); reader.ReadInt64(); // original length and deletion time
            if(version!=1 && version!=2) return null;
            var chars=version==1 ? (input.Length-input.Position)/sizeof(char) : reader.ReadInt32();
            if(chars<=0 || chars>(input.Length-input.Position)/sizeof(char)) return null;
            var count = checked((int)chars * sizeof(char));
            var bytes = reader.ReadBytes(count);
            return bytes.Length == count ? Encoding.Unicode.GetString(bytes).TrimEnd('\0') : null;
        } catch (IOException e) when (e is FileNotFoundException or DirectoryNotFoundException or EndOfStreamException) { return null; }
    }
    private static IEnumerable<(string Meta,string Payload,string Relative)> Owned(string runRoot) {
        using var user = WindowsIdentity.GetCurrent();
        var bin = Path.Combine(Path.GetPathRoot(Path.GetFullPath(runRoot))!, ResourceNames.WindowsBinFolder,user.User!.Value);
        if (!Directory.Exists(bin)) yield break;
        var extendedRoot = DriveIdentity.ToExtendedWindowsPath(runRoot);
        foreach (var meta in Directory.EnumerateFiles(bin,"$I*")) {
            var original = OriginalPath(meta);
            if (original == null || original.Contains('\0') || !Path.IsPathFullyQualified(original) || PathNames.RelativeUnderLocalRoot(extendedRoot,DriveIdentity.ToExtendedWindowsPath(original)) is not {} relative) continue;
            var payload=Path.Combine(bin,"$R"+Path.GetFileName(meta)[2..]);
            if (File.GetAttributes(payload).HasFlag(FileAttributes.ReparsePoint)) continue;
            yield return (meta,payload,relative);
        }
    }
    public IEnumerable<string> RecoveredVersions(string runRoot) => RecoveredFiles(runRoot).Select(v => v.Digest);
    internal IEnumerable<(string? Path, string Digest)> RecoveredFiles(string runRoot) {
        if (!Directory.Exists(PcUser.Bin)) yield break;
        foreach (var entry in Directory.EnumerateDirectories(PcUser.Bin))
            foreach (var file in PcUser.Local(entry))
                if (file is { Access: EntryAccess.Normal, Bytes: {} bytes }) yield return (null, VersionLedger.Id(bytes));
    }
    internal static async Task CheckTrim(PcUser pc,TimeProvider clock,TrimBin step,CancellationToken ct) {
        var bin = pc.At("trim");
        var files = new SyncShark.Core.Act.LocalWrites { RecoveryRoot = bin };
        var cutoff = clock.GetUtcNow().AddDays(-SettingsParser.Load().RecycleBinTrimDays);
        var names = new Dictionary<string,string>();
        foreach (var item in step.Entries) {
            var path = pc.At(item.Entry.Path);
            if (item.Entry.Bytes == null) Directory.CreateDirectory(path); else File.WriteAllBytes(path,item.Entry.Bytes);
            var pair = LocalFeed.LocalWalkChecks.Pair(pc.Root);
            ILocalFiles device = files;
            var copy = (await device.Recycle(pair,item.Entry.Path,device.Read(pair,item.Entry.Path)!,ct))!.Value;
            names.Add(copy.Entry,item.Entry.Path);
            Directory.SetLastWriteTimeUtc(Path.Combine(bin,copy.Entry),(cutoff+item.CreationOffsetFromCutoff).UtcDateTime);
        }
        var remaining = await files.TrimBinAsync([],clock,ct);
        TreeCompare.Multiset(step.ExpectedSurvivors,remaining.Select(id=>names[id]),"trim survivors");
        await CheckLegacyTrim(pc,clock,step,ct,files);
    }
    // Only the disposable mapped volume may be trimmed, never the host drive.
    private static async Task CheckLegacyTrim(PcUser pc,TimeProvider clock,TrimBin step,CancellationToken ct,ILocalFiles files) {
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
            await files.TrimBinAsync([root],clock,ct);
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
        if (!PcUser.InvocationRoot.IsValueCreated) return;
        var root = PcUser.InvocationRoot.Value;
        foreach(var (meta,payload,_) in Owned(root.FullName).ToArray()) {
            if(Directory.Exists(payload)) Directory.Delete(payload,true); else File.Delete(payload);
            File.Delete(meta);
        }
        if (Directory.Exists(PcUser.Bin)) Directory.Delete(PcUser.Bin,true);
        root.Delete();
    }
}
