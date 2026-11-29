using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace SyncShark.Core.Tests.Convergence;

/// <summary>Read shell metadata directly; open payloads only for original paths in this world.</summary>
public sealed class RecycleBinReader
{
    public IEnumerable<string> RecoveredVersions(string runRoot) {
        using var user = WindowsIdentity.GetCurrent();
        var bin = Path.Combine(Path.GetPathRoot(Path.GetFullPath(runRoot))!, ResourceNames.WindowsBinFolder,user.User!.Value);
        if (!Directory.Exists(bin)) yield break;
        foreach (var meta in Directory.EnumerateFiles(bin,"$I*")) {
            using var input = File.Open(meta,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            using var reader = new BinaryReader(input,Encoding.Unicode);
            var version=reader.ReadInt64(); reader.ReadInt64(); reader.ReadInt64(); // original length and deletion time
            if(version!=1 && version!=2) continue;
            var chars=version==1 ? (input.Length-input.Position)/sizeof(char) : reader.ReadInt32();
            if(chars<=0 || chars>(input.Length-input.Position)/sizeof(char)) continue;
            var original=Encoding.Unicode.GetString(reader.ReadBytes(checked((int)chars*sizeof(char)))).TrimEnd('\0');
            if (!Path.IsPathFullyQualified(original) || PathNames.RelativeUnderLocalRoot(runRoot,original) is null) continue;
            var payload=Path.Combine(bin,"$R"+Path.GetFileName(meta)[2..]);
            if (File.GetAttributes(payload).HasFlag(FileAttributes.ReparsePoint)) continue;
            if (Directory.Exists(payload)) { foreach(var e in TreeCompare.Local(payload)) if(e.Bytes is {} bytes) yield return VersionLedger.Id(bytes); }
            else { using var file=File.OpenRead(payload); yield return Convert.ToHexString(SHA256.HashData(file)); }
        }
    }
}
