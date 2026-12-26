using SyncShark.Core.LocalFeed;
namespace SyncShark.Core.Tests.LocalFeed;
internal static class PlaceholdersChecks
{
    public static async Task Run()
    {
        RootQueryChecks();
        IdentityChecks();
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            if (RegistrationAvailable(dir.FullName, nameof(PlaceholdersChecks))) await RegisteredPlaceholderChecks(dir.FullName);
            var executable = Path.Combine(dir.FullName, "Dropbox.exe");
            var ownIcon = Environment.ProcessPath + ",0";
            Check.Require(ExplorerIcon.Resource(true,[executable]) == ownIcon, "Missing Dropbox must use the provider icon");
            File.WriteAllBytes(executable, []);
            Check.Require(ExplorerIcon.Resource(true,[executable]) == executable + ",0" && ExplorerIcon.Resource(false,[executable]) == ownIcon,
                "Installed Dropbox icon did not respect the pair preference");
            var path=Path.Combine(dir.FullName,"OffLine"); File.WriteAllText(path,"fixture"); File.SetAttributes(path,FileAttributes.Offline);
            Check.Require(LocalStat.Read(path) is {Size:-1, SkipReason:TextKey.SkipOnlineOnly},"An offline file must be present, not synced");
            var pair=LocalWalkChecks.Pair(dir.FullName); var skipped=false;
            await foreach(var b in LocalWalk.WalkAsync(dir.FullName,pair.Roots!,new(pair,DriveType.Fixed),null,default)) skipped |= b.Seen.Any(row=>row.Path=="OffLine" && row.Facts?.SkipReason==TextKey.SkipOnlineOnly);
            Check.Require(skipped && Placeholders.IsLinkReparseTag(0xa000000c),"Did not distinguish skipped entries from absent ones"); // IO_REPARSE_TAG_SYMLINK
        }
        finally { dir.Delete(true); }
    }
    internal static bool RegistrationAvailable(string root, string name)
    {
        // Windows can report a volume as unsupported until the first sync root is registered on it.
        var first = Directory.CreateTempSubdirectory();
        try
        {
            var pair = LocalWalkChecks.Pair(first.FullName) with { Id = Guid.NewGuid().ToString("N") };
            CloudFiles.Register(pair);
            CloudFiles.Unregister(pair.Id);
        }
        finally { first.Delete(true); }
        CloudFiles.Binding(root, name, out bool supported, out _);
        if (supported) return true;
        Check.Missing = $"{name}: CfGetSyncRootInfoByPath returned ERROR_INVALID_FUNCTION; Cloud Files is unavailable on this volume.";
        Console.WriteLine("NOT APPLICABLE " + Check.Missing);
        return false;
    }
    internal static void RootQueryChecks()
    {
        Check.Require(CloudFiles.DecodeBinding(unchecked((int)0x80070001), "", "", [], 0) == (false, (bool?)null),
            "Unsupported Cloud Files must mean ineligible, not unbound-and-eligible or foreign");
        Check.Require(CloudFiles.DecodeBinding(unchecked((int)0x80070186), "", "", [], 0) == (true, (bool?)null),
            "An unregistered supported root must remain eligible");
        const int notReady = unchecked((int)0x80070015); // HRESULT_FROM_WIN32(ERROR_NOT_READY), a card reader without a card
        try { CloudFiles.DecodeBinding(notReady, "", "", [], 0); throw new InvalidOperationException("A drive that is not ready had an answer"); }
        catch (FileNotFoundException) { } // As for a missing folder, which the removal of a pair goes past.
        try { CloudFiles.DecodeBinding(0, "", "", [], 0); throw new InvalidOperationException("An empty root reply was accepted"); }
        catch (InvalidDataException e) { Check.Require(e.Message.Contains("used=0"), "A short Cloud Files reply did not say what was wrong with it"); }
    }
    private static void IdentityChecks()
    {
        var version = (Rev: "revision-\u03b2", Hash: new string('a', 64), Size: (long)int.MaxValue + 1);
        var blob = PlaceholderIdentity.Format(version);
        Check.Require(PlaceholderIdentity.TryParse(blob, out var read) && read == version, "Identity lost a version field");
        for (int length = 0; length < blob.Length; length++)
            Check.Require(!PlaceholderIdentity.TryParse(blob.AsSpan(0, length), out _), "Truncated identity accepted");
        blob[0] ^= 1;
        Check.Require(!PlaceholderIdentity.TryParse(blob, out _), "Foreign identity accepted");
        var corrupt = PlaceholderIdentity.Format(version); corrupt[^1] = 0xff;
        Check.Require(!PlaceholderIdentity.TryParse(corrupt, out _), "Malformed revision accepted");
        try { PlaceholderIdentity.Format(version with { Rev = "" }); throw new InvalidOperationException("Blank revision accepted"); }
        catch (ArgumentException e) { Check.Require(e.ParamName == nameof(version), "A refused version did not name its argument"); }
    }

    private static void CheckProfile(string root)
    {
        System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(CloudFiles.ReadRootInfo(root, out var data, out int used));
        using var fields = new BinaryReader(new MemoryStream(data, 0, used));
        fields.ReadInt64(); // CF_SYNC_ROOT_STANDARD_INFO.SyncRootFileId precedes the policies.
        const ushort FullHydration = 2, NoModifier = 0, AlwaysFullPopulation = 3; // cfapi.h, not the WinRT setter enum.
        const uint TrackFileLastWrite = 0x100;
        Check.Require(fields.ReadUInt16() == FullHydration && fields.ReadUInt16() == NoModifier &&
            fields.ReadUInt16() == AlwaysFullPopulation && fields.ReadUInt16() == NoModifier && fields.ReadUInt32() == TrackFileLastWrite,
            "Windows recorded a different hydration, population or in-sync policy");
    }

    private static async Task ResidentMarks(string root,(string Rev,string Hash,long Size) version,byte[] body)
    {
        string[] names=["first","second"];
        var folder=Directory.CreateDirectory(Path.Combine(root,"marks")).FullName;
        foreach(var name in names) File.WriteAllBytes(Path.Combine(folder,name),body);
        var pair=LocalWalkChecks.Pair(folder);
        async Task<List<LocalSeen>> List()
        {
            var rows=new List<LocalSeen>();
            await foreach(var batch in LocalWalk.WalkAsync(folder,pair.Roots!,new(pair,DriveType.Fixed),null,default,nominate:true)) rows.AddRange(batch.Seen);
            return rows;
        }
        var rows=await List();
        Check.Require(rows.Count==names.Length && rows.All(r=>r.NeedsMark),"An unmarked file was not nominated");
        foreach(var row in rows)
        {
            using var handle=SyncShark.Core.Act.LocalWrites.Hold(Path.Combine(folder,row.Path),LocalNative.MarkAccess,row.Facts);
            CloudFiles.CfConvertToPlaceholder(handle,version,dehydrate:false);
            Check.Require(CloudFiles.CfGetPlaceholderInfo(handle,out var synced).Version==version && synced,"Resident mark lost identity or status");
        }
        var repeat=await List();
        Check.Require(repeat.Count==names.Length && !repeat.Any(r=>r.NeedsMark),"Unchanged repeat must not nominate a mark");
    }

    private static async Task ExclusionPinChecks(PairDef pair,(string Rev,string Hash,long Size) version,byte[] body)
    {
        const string folder="pin-check", leaf="pin-check/left-out";
        var dir=Directory.CreateDirectory(Path.Combine(pair.LocalRoot,folder)); var managedFile=Path.Combine(dir.FullName,"managed");
        File.WriteAllBytes(managedFile,body);
        using var placeholder=LocalNative.Open(managedFile,LocalNative.MarkAccess|LocalNative.ReadAttributes,FileShare.ReadWrite);
        CloudFiles.CfConvertToPlaceholder(placeholder,version,dehydrate:false);
        var file=Path.Combine(pair.LocalRoot,leaf); File.WriteAllText(file,"resident");
        var scope=new PathScope(pair with { Rules=new([new(leaf)],[]) },DriveType.Fixed);
        int changes=0;
        async Task<LocalSeen?> Walk()
        {
            LocalSeen? row=null;
            await foreach(var batch in LocalWalk.WalkAsync(pair.LocalRoot,pair.Roots!,scope,LocalStat.Read(pair,folder),default,reconcile:(path,id,excluded)=>{
                changes++; SyncShark.Core.Act.ExplorerMarks.ReconcilePin(pair,path,id,excluded,new Loop.RepairChecks.Log()); }))
                row ??= batch.Seen.SingleOrDefault(s=>s.Path==leaf);
            return row;
        }
        // A rule root is observed and marked excluded once; it is never decided.
        Check.Require(await Walk()!=null && await Walk()!=null && changes==1 && File.GetAttributes(file).HasFlag(LocalFacts.Excluded),
            "Repair must mark the left-out item excluded once and record only its root row");
        bool safe=true;
        foreach(bool keep in new[]{true,false})
        {
            SyncShark.Core.Act.ExplorerMarks.Pin(pair,scope,folder,keep);
            var attrs=File.GetAttributes(file); var managed=LocalNative.Info(placeholder).Attributes;
            var resident=!LocalFacts.IsOnlineOnlyAttributes(attrs); var intact=resident && File.ReadAllText(file)=="resident";
            Console.WriteLine($"Recursive keep={keep} ordinary=0x{(int)attrs:X8} placeholder=0x{(int)managed:X8} resident={resident} intact={intact}");
            safe &= intact && (managed & LocalFacts.Excluded)==(keep ? LocalFacts.Pinned : LocalFacts.Unpinned);
            Check.Require(await Walk()!=null && File.GetAttributes(file).HasFlag(LocalFacts.Excluded),
                "Repair must restore the excluded pin without admitting the file to sync");
        }
        Check.Require(safe,"Recursive Keep and Free must reach the placeholder and preserve the ordinary file's resident bytes");
        int beforeInclude=changes;
        scope=new(pair,DriveType.Fixed);
        Check.Require((await Walk())?.Facts is {} included && (included.Cloud & LocalFacts.Excluded)==0 && changes==beforeInclude+1 && File.ReadAllText(file)=="resident",
            "Removing the exclusion must clear both pin bits before inventory without changing content");
    }

    private static async Task ExcludedFolderChecks(PairDef pair)
    {
        const string leaf="excluded-folder";
        var folder=Directory.CreateDirectory(Path.Combine(pair.LocalRoot,leaf));
        File.WriteAllText(Path.Combine(folder.FullName,"child"),"resident");
        var scope=new PathScope(pair with { Rules=new([new(leaf)],[]) },DriveType.Fixed);
        var log=new Loop.RepairChecks.Log();
        int marks=0;
        for(int walk=0;walk<2;walk++)
        {
            int observedRoots = 0;
            await foreach(var batch in LocalWalk.WalkAsync(pair.LocalRoot,pair.Roots!,scope,null,default,reconcile:(path,id,excluded)=>{
                if(path==leaf) marks++;
                SyncShark.Core.Act.ExplorerMarks.ReconcilePin(pair,path,id,excluded,log); }))
            {
                observedRoots += batch.Seen.Count(row=>row.Path==leaf && row.Facts is { IsFolder:true, Size:0 });
                Check.Require(!batch.Seen.Any(row=>row.Path.StartsWith(leaf+"/",StringComparison.Ordinal)),"Repair entered the excluded folder");
            }
            Check.Require(observedRoots==1,"Each walk must observe the excluded folder itself");
            Check.Require(marks==1,"Repair must mark the existing folder once, not on every walk");
        }
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",throwOnError:true)!)!;
        object state=shell.Namespace(pair.LocalRoot).ParseName(leaf).ExtendedProperty("System.StorageProviderState");
        const int Excluded=9; // propkey.h: STORAGEPROVIDERSTATE_EXCLUDED
        Check.Require(Convert.ToInt32(state)==Excluded,"Explorer must report the ordinary folder as excluded, not pending upload");
    }

    private static async Task RegisteredPlaceholderChecks(string root)
    {
        byte[] body = new byte[65536]; body[^1] = 1;
        using var hash = new global::SyncShark.Dropbox.ContentHash(); hash.Append(body);
        var version = (Rev: "revision-A", Hash: hash.Finish(), Size: body.LongLength);
        var pair = LocalWalkChecks.Pair(root) with { Id = Guid.NewGuid().ToString("N") };
        Check.Require(CloudFiles.Binding(root, pair.Id) is null, "Fixture already belongs to a sync root");
        CloudFiles.Register(pair);
        try
        {
            RegistrationChecks(pair);
            var folder = Directory.CreateDirectory(Path.Combine(root, "folder")).FullName;
            int fetches = 0;
            var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var connection = CloudFiles.CfConnectSyncRoot(root, (request, path, wanted, offset, length) =>
            {
                if (PathNames.Same(path, Path.Combine(folder, ColdLeaf))) Interlocked.Increment(ref fetches);
                if (wanted != version) throw new IOException("fixture fetch failure");
                var chunk = body.AsSpan(checked((int)offset), checked((int)length)).ToArray();
                CloudFiles.CfExecute(request, offset, length, chunk);
            }, _ => { }, new Loop.RepairChecks.Log(errors.Enqueue));
            try
            {
                await ExcludedFolderChecks(pair);
                await ExclusionPinChecks(pair,version,body);
                await ResidentMarks(root,version,body);
                HydrationChecks(folder, version, body, () => Volatile.Read(ref fetches));
                UpdateChecks(root, version, errors);
            }
            finally { CloudFiles.CfDisconnectSyncRoot(connection); }
        }
        finally { CloudFiles.Unregister(pair.Id); }
        Check.Require(CloudFiles.Binding(root, pair.Id) is null, "Fixture registration survived unregister");
    }

    private static void RegistrationChecks(PairDef pair)
    {
        Check.Require(CloudFiles.Binding(pair.LocalRoot, pair.Id) == true && CloudFiles.Binding(pair.LocalRoot, pair.Id + "other") == false, "Root ownership misclassified");
        void CheckEntry(string label) {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager\" + CloudFiles.ShellId(pair.Id));
            Check.Require(Equals(key?.GetValue("DisplayNameResource"), label) &&
                Equals(key?.GetValue("IconResource"), Environment.ProcessPath + ",0"), "Explorer registered the wrong label or executable icon");
        }
        CheckEntry(pair.Name);
        var renamed = pair with { Name = "Second label" };
        CloudFiles.Register(renamed);
        CheckEntry(renamed.Name);
        CheckProfile(pair.LocalRoot);
    }

    private const string ColdLeaf = "cloud-file";
    private static void HydrationChecks(string folder, (string Rev, string Hash, long Size) version, byte[] body, Func<int> fetches)
    {
        CloudFiles.CfCreatePlaceholders(folder, ColdLeaf, version, DateTimeOffset.UtcNow);
        var path = Path.Combine(folder, ColdLeaf);
        using var handle = LocalNative.Open(path, LocalNative.ReadData, FileShare.ReadWrite | FileShare.Delete);
        var info = CloudFiles.CfGetPlaceholderInfo(handle);
        Check.Require(info.Version == version && info.OnDiskBytes == 0 && fetches() == 0,
            "Cold metadata must distinguish logical size from resident bytes without a fetch");
        CloudFiles.CfHydratePlaceholder(handle);
        var hydrated = CloudFiles.CfGetPlaceholderInfo(handle);
        Check.Require(hydrated.Version == version && hydrated.OnDiskBytes == body.Length && fetches() > 0 &&
            File.ReadAllBytes(path).AsSpan().SequenceEqual(body), "Held handle did not report the transferred bytes");
    }

    private static void UpdateChecks(string root, (string Rev, string Hash, long Size) version, System.Collections.Concurrent.ConcurrentQueue<string> errors)
    {
        const string leaf = "updated-file";
        var modified = DateTimeOffset.UtcNow;
        CloudFiles.CfCreatePlaceholders(root, leaf, version with { Rev = "revision-B" }, modified);
        string path = Path.Combine(root, leaf);
        Check.Require(errors.IsEmpty, "Unexpected callback failure before the rejected fetch");
        try { File.ReadAllBytes(path); throw new InvalidOperationException("Failed fetch supplied data"); }
        catch (IOException)
        {
            Check.Require(errors.SequenceEqual([LogLine.Of("Issue", nameof(CloudFiles.CfConnectSyncRoot), "", "", nameof(IOException))]),
                "Expected one typed fetch failure without exception text");
        }
        using var update = LocalNative.Open(path, LocalNative.WriteData | LocalNative.ReadAttributes, FileShare.Read);
        using var emptyHash = new global::SyncShark.Dropbox.ContentHash();
        var empty = ("revision-empty", emptyHash.Finish(), 0L);
        File.SetAttributes(update, File.GetAttributes(update) | FileAttributes.Hidden);
        var attributes = File.GetAttributes(update);
        var created = File.GetCreationTimeUtc(update);
        CloudFiles.CfUpdatePlaceholder(update, empty, modified, false);
        Check.Require(File.GetCreationTimeUtc(update) == created && File.GetAttributes(update) == attributes,
            "Zero-byte update changed creation time or file attributes");
        Check.Require(LocalNative.Info(update).Size == 0 && CloudFiles.CfGetPlaceholderInfo(update).Version == empty,
            "Zero-byte update did not change both logical length and identity");
    }
}
