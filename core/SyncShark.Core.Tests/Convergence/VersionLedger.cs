using System.Security.Cryptography;

namespace SyncShark.Core.Tests.Convergence;

/// <summary>Track user versions by content, not by the name the engine may move them to.</summary>
public sealed class VersionLedger
{
    private readonly HashSet<string> required = [];
    internal static string Id(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    internal void Observe(IEnumerable<TreeEntry> entries) {
        foreach(var e in entries) if(e.Bytes is {} bytes && e.Access == EntryAccess.Normal) required.Add(Id(bytes));
    }
    internal void UserRemoved(IEnumerable<TreeEntry> before,IEnumerable<TreeEntry> after) {
        var retained=after.Where(e=>e.Bytes!=null).Select(e=>Id(e.Bytes!)).ToHashSet();
        foreach(var e in before) if(e.Bytes is {} bytes && !retained.Contains(Id(bytes))) required.Remove(Id(bytes));
        Observe(after);
    }
    internal void AssertRecoverable(IEnumerable<string> available) {
        var missing=new HashSet<string>(required);
        if(missing.Count==0) return;
        foreach(var version in available) if(missing.Remove(version) && missing.Count==0) return;
        Check.Require(missing.Count==0,"Unrecoverable versions: "+string.Join(",",missing));
    }
}
