using System.ComponentModel;
using System.Runtime.InteropServices;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Convergence;

public sealed class PcUser : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("ss-conv-").FullName;
    private readonly Dictionary<string, FileStream> holds = new(PathNames.Comparer);
    private readonly Dictionary<string, byte[]> denied = new(PathNames.Comparer);
    internal string At(string relative) {
        var path = Root;
        foreach (var segment in PathNames.NormalizeRelative(relative).Split('/')) {
            if ((File.Exists(path) || Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException(path);
            path = Path.Combine(path, segment);
        }
        return path;
    }
    internal void Seed(string root, TreeEntry e) {
        var op = e.Access switch { EntryAccess.ReparseLink => StimulusKind.CreateReparseLink, EntryAccess.Placeholder => StimulusKind.CreatePlaceholder,
            _ => e.Bytes is null ? StimulusKind.CreateFolder : StimulusKind.CreateFile };
        Apply(root,new("",Side.Local,op,e.Path,e.LinkTarget,e.Bytes,e.Modified));
        var p = At(PathNames.Child(root,e.Path));
        if(e.Access == EntryAccess.Unreadable) denied.Add(p,AclFixture.Deny(p,AclFixture.MetadataAccess));
    }
    internal void Apply(string root, Stimulus s) {
        string Resolve(string value) => At(PathNames.Child(root,PathNames.NormalizeRelative(value)));
        var p = Resolve(s.Path); var target = s.Target is null ? null : Resolve(s.Target);
        bool folder = Directory.Exists(p);
        if ((folder || File.Exists(p)) && File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint) && s.Operation != StimulusKind.Delete) throw new IOException(p);
        switch (s.Operation) {
            case StimulusKind.ReplaceFileWithFolder: File.Delete(p); goto case StimulusKind.CreateFolder;
            case StimulusKind.CreateFolder: Directory.CreateDirectory(p); break;
            case StimulusKind.ReplaceFolderWithFile: Directory.Delete(p,true); goto case StimulusKind.CreateFile;
            case StimulusKind.CreateFile:
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                using (var f = new FileStream(p,FileMode.CreateNew)) f.Write(s.Bytes ?? throw new InvalidDataException(p)); break;
            case StimulusKind.EditKeepingSizeAndTime: case StimulusKind.Edit:
                var stamp = File.GetLastWriteTimeUtc(p);
                using (var f = new FileStream(p,FileMode.Open)) {
                    var bytes = s.Bytes ?? throw new InvalidDataException(p);
                    if (s.Operation == StimulusKind.EditKeepingSizeAndTime) Check.Require(f.Length == bytes.Length,p);
                    f.Write(bytes); f.SetLength(bytes.Length);
                }
                if (s.Operation == StimulusKind.EditKeepingSizeAndTime) File.SetLastWriteTimeUtc(p,stamp);
                break;
            case StimulusKind.Move: case StimulusKind.RenameCase:
                if (folder) Directory.Move(p,target!); else File.Move(p,target!); break;
            case StimulusKind.Delete: if (folder) Directory.Delete(p,!File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint)); else File.Delete(p); break;
            case StimulusKind.HardLink: if (!CreateHardLinkW(target!,p,IntPtr.Zero)) throw new Win32Exception(); break;
            case StimulusKind.OpenInUse: holds.Add(p,new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.None)); break;
            case StimulusKind.CloseInUse: holds[p].Dispose(); holds.Remove(p); break;
            case StimulusKind.SafeSave:
                var temp=p+Guid.NewGuid().ToString("N"); File.WriteAllBytes(temp,s.Bytes!); File.Move(temp,p,true); break;
            case StimulusKind.CreateReparseLink: if (Directory.Exists(target)) Directory.CreateSymbolicLink(p,target!); else File.CreateSymbolicLink(p,target!); break;
            case StimulusKind.CreatePlaceholder: File.WriteAllBytes(p,s.Bytes ?? []); File.SetAttributes(p,File.GetAttributes(p)|FileAttributes.Offline); break;
            default: throw new ArgumentOutOfRangeException(nameof(s),s.Operation,null);
        }
        if (s.Modified is {} time && s.Operation is StimulusKind.CreateFile or StimulusKind.Edit or StimulusKind.SafeSave) File.SetLastWriteTimeUtc(p,time.UtcDateTime);
    }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    private static extern bool CreateHardLinkW(string name,string existing,IntPtr reserved);
    public void Dispose() {
        foreach (var f in holds.Values) f.Dispose();
        foreach (var (path,acl) in denied) AclFixture.Restore(path,acl);
        Directory.Delete(Root,true);
    }
}
