using SyncShark.Cases.Tests.Convergence;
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
    /// <summary>Content IDs in one private bin; a check reads the bin its own case wrote to.</summary>
    public IEnumerable<string> RecoveredVersions(string bin) => RecoveredFiles(bin).Select(v => v.Digest);
    internal IEnumerable<(string? Path, string Digest)> RecoveredFiles(string bin) {
        if (!Directory.Exists(bin)) yield break;
        foreach (var entry in Directory.EnumerateDirectories(bin))
            foreach (var file in PcUser.Local(entry))
                if (file is { Access: EntryAccess.Normal, Bytes: {} bytes }) yield return (null, VersionLedger.Id(bytes));
    }
    internal static async Task CheckTrim(PcUser pc,TimeProvider clock,TrimBin step,CancellationToken ct) {
        var bin = pc.At("trim");
        var files = new SyncShark.Core.Act.LocalWrites { RecoveryRoot = bin };
        var days = SettingsParser.Load().RecycleBinTrimDays;
        var cutoff = clock.GetUtcNow().AddDays(-days);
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
        var remaining = await files.TrimBinAsync([],clock,days,ct);
        TreeCompare.Multiset(step.ExpectedSurvivors,remaining.Select(id=>names[id]),"trim survivors");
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
