using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.LocalFeed;
using SyncShark.Host;
using System.Security.AccessControl;
using System.ComponentModel;
using System.Runtime.InteropServices;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Core.Act;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Convergence;

/// <summary>The Windows device fixture: NTFS user changes, snapshots, the private bin, LocalWrites and the USN journal feed.</summary>
public sealed class PcUser : IDeviceFixture
{
    private readonly TimeProvider clock;
    public PcUser() : this(new FakeTimeProvider()) { }
    internal PcUser(TimeProvider clock) => this.clock = clock;
    internal static readonly Lazy<DirectoryInfo> InvocationRoot = new(() => Directory.CreateTempSubdirectory());
    internal static string Bin => Path.Combine(InvocationRoot.Value.FullName, "Recovery");
    internal static LocalWrites Device(string? bin = null) => new()
    {
        RecoveryRoot = bin ?? Bin, DownloadNotes = ResourceNames.DownloadNotes(Path.Combine(InvocationRoot.Value.FullName, ResourceNames.DatabaseFile))
    };
    public string Root { get; } = InvocationRoot.Value.CreateSubdirectory(Path.GetRandomFileName()).FullName;
    /// <summary>This user's own bin, beside its files, so nothing another case displaced can stand in for a lost version.</summary>
    internal string OwnBin => Root + "-bin";
    private readonly Dictionary<string, FileStream> holds = new(PathNames.Comparer);
    private readonly Dictionary<string, (FileStream File, FileSecurity Original)> denied = new(PathNames.Comparer);
    public string At(string relative) {
        var path = Root;
        foreach (var segment in PathNames.NormalizeRelative(relative).Split('/')) {
            if ((File.Exists(path) || Directory.Exists(path)) && IsLink(path, File.GetAttributes(path))) throw new IOException(path);
            path = Path.Combine(path, segment);
        }
        return path;
    }
    internal static IEnumerable<TreeEntry> Local(string root,bool inFlight=false) {
        return Directory.Exists(root) ? Read(new DirectoryInfo(root).EnumerateFileSystemInfos()) : [];
        IEnumerable<TreeEntry> Read(IEnumerable<FileSystemInfo> entries) {
            foreach(var file in entries) {
                if(inFlight && StageNames.IsStage(file.Name)) continue;
                var name=Path.GetRelativePath(root,file.FullName).Replace(Path.DirectorySeparatorChar,'/');
                var dir=file is DirectoryInfo;
                TreeEntry entry;
                FileSystemInfo[]? children=null;
                try {
                    var attr=File.GetAttributes(file.FullName);
                    // A file the user freed is the engine's to dehydrate; an in-flight read would hydrate it again (Windows recalls on the open), so it reads as online-only.
                    var freeing=inFlight && !dir && attr.HasFlag(LocalFacts.Unpinned);
                    var access=PcUser.IsLink(file.FullName, attr) ? EntryAccess.ReparseLink : LocalFacts.IsOnlineOnlyAttributes(attr) || freeing ? EntryAccess.Placeholder : EntryAccess.Normal;
                    if(dir && access==EntryAccess.Normal) children=((DirectoryInfo)file).GetFileSystemInfos();
                    byte[]? bytes=dir ? null : [];
                    if(!dir && access==EntryAccess.Normal) {
                        using var input=File.Open(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete);
                        using var buffer=new MemoryStream(); input.CopyTo(buffer); bytes=buffer.ToArray();
                    }
                    entry=new(name,bytes,Access:access);
                } catch(IOException ex) when(inFlight && ex is FileNotFoundException or DirectoryNotFoundException) {
                    continue;
                } catch(Exception ex) when(ex is UnauthorizedAccessException || ex is IOException && (ex.HResult & ushort.MaxValue) is 32 or 33) {
                    entry=new(name,dir ? null : [],Access:EntryAccess.Unreadable);
                }
                yield return entry;
                if(children!=null) foreach(var child in Read(children)) yield return child;
            }
        }
    }
    public ILocalFiles Files => Device(OwnBin);
    public ILocalObserver Observe(IObservedStore observed, ILog log) => new VolumeFeed(Path.GetPathRoot(Root)!, observed, log);
    public long FileId(string path) => LocalStat.Read(path)!.FileId;
    public IEnumerable<string> RecoveredVersions() => new RecycleBinReader().RecoveredVersions(OwnBin);
    /// <inheritdoc/>
    public IEnumerable<(string? Path, string Digest)> RecoveredFiles() => new RecycleBinReader().RecoveredFiles(OwnBin);
    private (PairDef Pair, SyncRoot Root)? registration;
    /// <inheritdoc/>
    public PairLoop OnlineLoop(PairDef pair, Db db, ILocalObserver observer, FakeDropbox account, ILog log) {
        Check.Require(SyncRoot.Eligible(pair.Id, SyncRoot.Paths([pair])), "Online-only fixture needs a fixed NTFS volume");
        var root = new SyncRoot(pair, log);
        registration = (pair, root);
        return root.Entry = new(pair, db, observer, Files, _ => new((account, account)), SettingsParser.Load(), log, clock,
            () => root.State(true), root.SetBound);
    }
    /// <inheritdoc/>
    public void Disconnect() => registration?.Root.Disconnect();
    public Task Trim(TrimBin step, CancellationToken ct) => RecycleBinReader.CheckTrim(this, clock, step, ct);
    IEnumerable<TreeEntry> IDeviceFixture.Local(string root, bool inFlight) => Local(root, inFlight);
    public void Pin(PairLoop loop, string path, bool pinned) => loop.Pin(path, pinned);
    public async Task Reset(PairDef pair, FakeDropbox account, string database, CancellationToken ct) {
        // Exercise the host's own first-sync command instead of writing the store.
        var host = new SyncShark.Host.Host(_ => Task.FromResult<(IRemoteReader, IRemoteWriter, IAccountFiles?)>((account, account, null))) { PublishTopology = _ => { } };
        host.Attach(await Db.OpenAsync(database, ct, clock), null, database, Root, () => { });
        try {
            await host.Pause(null, true, ct);
            await host.Root(pair, new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), await host.ReadRoots(pair,ct), ct, download: true);
        } finally { await host.StopAsync(CancellationToken.None); }
    }
    public bool CanRun(CaseRow row) =>
        row.Random?.Family != RandomFamily.OnlineOnly || PlaceholdersChecks.RegistrationAvailable(Root, row.Id);
    public string? Residency(string path, bool cold) {
        var bits = File.GetAttributes(path);
        using var handle = LocalNative.Open(path, LocalNative.ReadAttributes, FileShare.ReadWrite | FileShare.Delete);
        if (File.Exists(path) && LocalFacts.IsOnlineOnlyAttributes(bits) == cold && (!cold || CloudFiles.CfGetPlaceholderInfo(handle).Version != null)) return null;
        var info = CloudFiles.CfGetPlaceholderInfo(handle);
        return $"attributes=0x{(int)bits:X8} placeholder={info.Version?.Rev ?? "none"} resident={info.Item2} ";
    }
    internal static bool IsLink(string path, FileAttributes attr) =>
        attr.HasFlag(FileAttributes.ReparsePoint) && LocalStat.Read(path) is not { Size: >= 0 };
    public void Seed(string root, TreeEntry e) {
        var op = e.Access switch { EntryAccess.ReparseLink => StimulusKind.CreateReparseLink, EntryAccess.Placeholder => StimulusKind.CreatePlaceholder,
            _ => e.Bytes is null ? StimulusKind.CreateFolder : StimulusKind.CreateFile };
        Apply(root,new("",Side.Local,op,e.Path,e.LinkTarget,e.Bytes,e.Modified));
        var p = At(PathNames.Child(root,e.Path));
        if(e.Access == EntryAccess.Unreadable) Deny(p,AclFixture.MetadataAccess);
    }
    public void Apply(string root, Stimulus s) {
        string Resolve(string value) => At(PathNames.Child(root,PathNames.NormalizeRelative(value)));
        var p = Resolve(s.Path); var target = s.Target is null ? null : Resolve(s.Target);
        bool folder = Directory.Exists(p);
        if ((folder || File.Exists(p)) && IsLink(p, File.GetAttributes(p)) && s.Operation != StimulusKind.Delete) throw new IOException(p);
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
            case StimulusKind.RegistrationLoss:
                Check.Require(File.Exists(p), "Pointer missing before unregister: " + s.Path);
                registration!.Value.Root.Unregister();
                Check.Require(!File.Exists(p), "Unregister did not drop the unopened pointer: " + s.Path);
                break;
            case StimulusKind.OpenFile:
                Check.Require(LocalFacts.IsOnlineOnlyAttributes(File.GetAttributes(p)), "Expected a cold open: " + s.Path);
                Check.Require(File.ReadAllBytes(p).AsSpan().SequenceEqual(s.Bytes!), "Open returned wrong version: " + s.Path);
                break;
            case StimulusKind.SafeSave:
                var temp=p+Guid.NewGuid().ToString("N"); File.WriteAllBytes(temp,s.Bytes!);
                // Windows replaces no file that is open, and the running pair may be reading this one: like any program, the user saves again.
                Check.Require(SpinWait.SpinUntil(() => { try { File.Move(temp,p,true); return true; } catch (UnauthorizedAccessException) { return false; } }, Check.HangLimit), "Not saved, the file stayed open: " + s.Path);
                break;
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
    public void Junction(string root,string path,string target) {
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
        if (!cmd.WaitForExit(Check.HangLimit)) { cmd.Kill(); throw new TimeoutException($"Not within {Check.HangLimit}: the junction {path} was made"); }
        Check.Require(cmd.ExitCode==0 && File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint),"NTFS junction creation failed");
    }
    public void Block(string p,Fault fault) {
        // A parent granting DELETE_CHILD can override a file's delete ACL. Deny delete sharing instead.
        if (fault.Call == "Recycle") holds.Add(p,new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.ReadWrite));
        else Deny(p,(uint)FileSystemRights.ReadData);
    }
    /// <summary>Refuses new names in the folder (FILE_ADD_FILE) until Unblock.</summary>
    public void DenyAddFile(string folder) => Deny(folder,0x00000002u);
    private void Deny(string path,uint mask) {
        var handle=LocalNative.Open(path,(uint)(FileSystemRights.ReadPermissions|FileSystemRights.ChangePermissions),FileShare.ReadWrite|FileShare.Delete);
        var file=new FileStream(handle,FileAccess.Read);
        try {
            var original=new FileSecurity();
            original.SetSecurityDescriptorBinaryForm(AclFixture.Deny(path,mask),AccessControlSections.Access);
            denied.Add(path,(file,original));
        } catch { file.Dispose(); throw; }
    }
    public void Unblock(string p) {
        if(holds.Remove(p,out var f)) f.Dispose();
        else if(denied.Remove(p,out var acl)) { using(acl.File) acl.File.SetAccessControl(acl.Original); }
    }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    private static extern bool CreateHardLinkW(string name,string existing,IntPtr reserved);
    public void Dispose() {
        try { if (registration is {} bound && SyncRoot.Binding(bound.Pair) == true) bound.Root.Unregister(); }
        finally {
            foreach (var f in holds.Values) f.Dispose();
            foreach (var path in denied.Keys.ToArray()) Unblock(path);
            RemoveLinks(new DirectoryInfo(Root));
            Directory.Delete(Root,true);
            if (Directory.Exists(OwnBin)) Directory.Delete(OwnBin,true);
        }
        static void RemoveLinks(DirectoryInfo dir) {
            foreach(var child in dir.EnumerateDirectories()) {
                if(child.Attributes.HasFlag(FileAttributes.ReparsePoint)) child.Delete(false);
                else RemoveLinks(child);
            }
        }
    }
}
