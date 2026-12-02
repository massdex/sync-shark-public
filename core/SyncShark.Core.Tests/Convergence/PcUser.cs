using SyncShark.Core.LocalFeed;
using System.Security.AccessControl;
using System.ComponentModel;
using System.Runtime.InteropServices;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Convergence;

public sealed class PcUser : IDisposable
{
    private readonly TimeProvider clock;
    public PcUser() : this(new FakeTimeProvider()) { }
    internal PcUser(TimeProvider clock) => this.clock = clock;
    public string Root { get; } = Directory.CreateTempSubdirectory("ss-conv-").FullName;
    private readonly Dictionary<string, FileStream> holds = new(PathNames.Comparer);
    private readonly Dictionary<string, (FileStream File, FileSecurity Original)> denied = new(PathNames.Comparer);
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
        if(e.Access == EntryAccess.Unreadable) Deny(p,AclFixture.MetadataAccess);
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
            case StimulusKind.CreateReparseLink: if (s.Bytes is null) Directory.CreateSymbolicLink(p,target!); else File.CreateSymbolicLink(p,target!); break;
            case StimulusKind.CreatePlaceholder: File.WriteAllBytes(p,s.Bytes ?? []); File.SetAttributes(p,File.GetAttributes(p)|FileAttributes.Offline); break;
            default: throw new ArgumentOutOfRangeException(nameof(s),s.Operation,null);
        }
        if (s.Operation is StimulusKind.CreateFile or StimulusKind.Edit or StimulusKind.SafeSave or StimulusKind.ReplaceFolderWithFile or StimulusKind.CreateFolder or StimulusKind.ReplaceFileWithFolder)
        {
            var modified = (s.Modified ?? clock.GetUtcNow()).UtcDateTime;
            if (Directory.Exists(p)) Directory.SetLastWriteTimeUtc(p, modified);
            else File.SetLastWriteTimeUtc(p, modified);
        }
    }
    // A fixture stream follows its file on rename and disappears on replacement.
    // Windows stores the provider's identity blob; it does not interpret the revision.
    private const string CloudStream = ":convergence-cloud";
    internal (FileAttributes Bits, byte[] Identity) CloudInfo(string path) {
        try {
            using var input = new BinaryReader(File.OpenRead(At(path) + CloudStream));
            var bits = (FileAttributes)input.ReadInt32();
            return (bits, input.ReadBytes(checked((int)(input.BaseStream.Length - input.BaseStream.Position))));
        } catch (FileNotFoundException) { return (default, []); }
    }
    private void SetCloudInfo(string path, FileAttributes bits, byte[] identity) {
        using var output = new BinaryWriter(File.Create(At(path) + CloudStream));
        output.Write((int)bits);
        output.Write(identity);
    }
    internal void PlacePointer(string path, byte[] identity) {
        ArgumentOutOfRangeException.ThrowIfZero(identity.Length);
        var file = At(path);
        var (bits, _) = CloudInfo(path);
        File.WriteAllBytes(file, []);
        File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.Offline);
        SetCloudInfo(path, bits | FileAttributes.Offline | FileAttributes.ReparsePoint, identity);
    }
    internal void Pin(string path, FileAttributes pin) {
        _ = File.GetAttributes(At(path)); // A pin request cannot create a missing name.
        var (bits, identity) = CloudInfo(path);
        SetCloudInfo(path, (bits & ~(LocalFacts.Pinned | LocalFacts.Unpinned)) | pin, identity);
    }
    internal void Transfer(string path, byte[] bytes) {
        var (bits, identity) = CloudInfo(path);
        var file = At(path);
        File.WriteAllBytes(file, bytes);
        File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.Offline);
        SetCloudInfo(path, bits & ~(FileAttributes.Offline | LocalFacts.Unpinned), identity);
    }
    internal string? RegisteredRoot { get; private set; }
    internal void Register(string root) => RegisteredRoot = root;
    internal Func<string, byte[], CancellationToken, Task>? Fetch { get; set; }
    internal async Task<byte[]> OpenFile(string path, CancellationToken ct) {
        var (bits, identity) = CloudInfo(path);
        if (LocalFacts.IsOnlineOnlyAttributes(bits)) {
            await (Fetch ?? throw new IOException("Provider disconnected"))(path, identity, ct);
            Check.Require(!LocalFacts.IsOnlineOnlyAttributes(CloudInfo(path).Bits), "Fetch returned without transfer: " + path);
        }
        return await File.ReadAllBytesAsync(At(path), ct);
    }
    internal void Unregister(string root) {
        Check.Require(RegisteredRoot == root, "Root not registered: " + root);
        RegisteredRoot = null;
        Fetch = null;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (var file in Directory.EnumerateFiles(At(root), "*", options)) {
            var path = Path.GetRelativePath(Root, file).Replace(Path.DirectorySeparatorChar, '/');
            var (bits, identity) = CloudInfo(path);
            if (identity.Length != 0 && LocalFacts.IsOnlineOnlyAttributes(bits)) File.Delete(file);
        }
    }
    internal void Junction(string root,string path,string target) {
        var link=At(PathNames.Child(root,PathNames.NormalizeRelative(path)));
        var to=At(PathNames.Child(root,PathNames.NormalizeRelative(target)));
        // The command is constant. Validated filename arguments never become command text.
        var info=new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe")) {
            UseShellExecute=false, WorkingDirectory=Root,
            Arguments="/d /v:off /c mklink /j \"%SS_TEST_LINK%\" \"%SS_TEST_TARGET%\""
        };
        info.Environment["SS_TEST_LINK"]=link;
        info.Environment["SS_TEST_TARGET"]=to;
        using var cmd=System.Diagnostics.Process.Start(info)!;
        cmd.WaitForExit();
        Check.Require(cmd.ExitCode==0 && File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint),"NTFS junction creation failed");
    }
    internal void Block(string p,Fakes.Fault fault) {
        if(fault.Kind==Fakes.FaultKind.FileInUse) holds.Add(p,new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.None));
        else { // DELETE or FILE_READ_DATA for the named operation.
            var mask=fault.Call=="Recycle" ? 0x00010000u : 0x00000001u;
            Deny(p,mask);
        }
    }
    private void Deny(string path,uint mask) {
        var handle=LocalNative.Open(path,(uint)(FileSystemRights.ReadPermissions|FileSystemRights.ChangePermissions),FileShare.ReadWrite|FileShare.Delete);
        var file=new FileStream(handle,FileAccess.Read);
        try {
            var original=new FileSecurity();
            original.SetSecurityDescriptorBinaryForm(AclFixture.Deny(path,mask),AccessControlSections.Access);
            denied.Add(path,(file,original));
        } catch { file.Dispose(); throw; }
    }
    internal void Unblock(string p) {
        if(holds.Remove(p,out var f)) f.Dispose();
        else if(denied.Remove(p,out var acl)) { using(acl.File) acl.File.SetAccessControl(acl.Original); }
    }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    private static extern bool CreateHardLinkW(string name,string existing,IntPtr reserved);
    public void Dispose() {
        foreach (var f in holds.Values) f.Dispose();
        foreach (var path in denied.Keys.ToArray()) Unblock(path);
        RemoveLinks(new DirectoryInfo(Root));
        Directory.Delete(Root,true);
        static void RemoveLinks(DirectoryInfo dir) {
            foreach(var child in dir.EnumerateDirectories()) {
                if(child.Attributes.HasFlag(FileAttributes.ReparsePoint)) child.Delete(false);
                else RemoveLinks(child);
            }
        }
    }
}
