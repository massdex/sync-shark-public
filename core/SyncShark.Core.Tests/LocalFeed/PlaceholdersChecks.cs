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
        CloudFiles.Binding(root, name, out bool supported, out _);
        if (supported) return true;
        Console.WriteLine($"NOT APPLICABLE {name}: CfGetSyncRootInfoByPath returned ERROR_INVALID_FUNCTION; Cloud Files is unavailable on this volume.");
        return false;
    }
    internal static void RootQueryChecks()
    {
        Check.Require(CloudFiles.DecodeBinding(unchecked((int)0x80070001), "", "", [], 0) == (false, (bool?)null),
            "Unsupported Cloud Files must mean ineligible, not unbound-and-eligible or foreign");
        Check.Require(CloudFiles.DecodeBinding(unchecked((int)0x80070186), "", "", [], 0) == (true, (bool?)null),
            "An unregistered supported root must remain eligible");
    }
    private static void IdentityChecks()
    {
        var version = (Rev: "revision-\u03b2", Hash: new string('a', 64), Size: (long)int.MaxValue + 1);
        var blob = CloudFiles.FormatIdentity(version);
        Check.Require(CloudFiles.TryParseIdentity(blob, out var read) && read == version, "Identity lost a version field");
        for (int length = 0; length < blob.Length; length++)
            Check.Require(!CloudFiles.TryParseIdentity(blob.AsSpan(0, length), out _), "Truncated identity accepted");
        blob[0] ^= 1;
        Check.Require(!CloudFiles.TryParseIdentity(blob, out _), "Foreign identity accepted");
        var corrupt = CloudFiles.FormatIdentity(version); corrupt[^1] = 0xff;
        Check.Require(!CloudFiles.TryParseIdentity(corrupt, out _), "Malformed revision accepted");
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

    private static void TimeResidentMarks(string root,(string Rev,string Hash,long Size) version,byte[] body)
    {
        const int files = 1000;
        var folder = Directory.CreateDirectory(Path.Combine(root,"timing"));
        foreach(var n in Enumerable.Range(0,files)) File.WriteAllBytes(Path.Combine(folder.FullName,n.ToString()),body);
        var pair=LocalWalkChecks.Pair(folder.FullName);
        async Task<List<LocalSeen>> List()
        {
            var rows=new List<LocalSeen>();
            await foreach(var batch in LocalWalk.WalkAsync(folder.FullName,pair.Roots!,new(pair,DriveType.Fixed),null,default,nominate:true)) rows.AddRange(batch.Seen);
            return rows;
        }
        var wall=System.Diagnostics.Stopwatch.StartNew(); var rows=List().GetAwaiter().GetResult(); var baseline=wall.Elapsed;
        var successfulTime=TimeSpan.Zero; int marked=0,failed=0;
        foreach(var row in rows.Where(r=>r.NeedsMark))
        {
            using var handle=SyncShark.Core.Act.LocalWrites.Hold(Path.Combine(folder.FullName,row.Path),LocalNative.MarkAccess,row.Facts);
            var start=System.Diagnostics.Stopwatch.GetTimestamp();
            try { CloudFiles.CfConvertToPlaceholder(handle,version,dehydrate:false); }
            catch(Exception) { failed++; continue; }
            successfulTime+=System.Diagnostics.Stopwatch.GetElapsedTime(start); marked++;
            Check.Require(CloudFiles.CfGetPlaceholderInfo(handle,out var synced).Version==version && synced,"Resident mark lost identity or status");
        }
        var elapsed=wall.Elapsed; var repeat=List().GetAwaiter().GetResult();
        Console.WriteLine($"Explorer marks: {marked} succeeded, {failed} failed; native {successfulTime.TotalMilliseconds/marked:F3} ms/mark; batch {elapsed.TotalMilliseconds/files:F3} ms/file; baseline walk {baseline.TotalMilliseconds:F1} ms; repeat nominations {repeat.Count(r=>r.NeedsMark)}");
        Check.Require(marked==files && failed==0 && repeat.Count==files && !repeat.Any(r=>r.NeedsMark),"Unchanged repeat must not nominate a mark");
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
                changes++; SyncShark.Core.Act.Actor.ReconcilePin(pair,path,id,excluded,new Loop.RepairChecks.Log()); }))
                row ??= batch.Seen.SingleOrDefault(s=>s.Path==leaf);
            return row;
        }
        // A rule root is observed and marked excluded once; it is never decided.
        Check.Require(await Walk()!=null && await Walk()!=null && changes==1 && File.GetAttributes(file).HasFlag(LocalFacts.Excluded),
            "Repair must mark the left-out item excluded once and record only its root row");
        bool safe=true;
        foreach(bool keep in new[]{true,false})
        {
            SyncShark.Core.Act.Actor.Pin(pair,scope,folder,keep);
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
                SyncShark.Core.Act.Actor.ReconcilePin(pair,path,id,excluded,log); }))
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
        string id = Guid.NewGuid().ToString("N");
        byte[] body = new byte[65536]; body[^1] = 1;
        using var hash = new global::SyncShark.Dropbox.ContentHash(); hash.Append(body);
        var version = (Rev: "revision-A", Hash: hash.Finish(), Size: body.LongLength);
        Check.Require(CloudFiles.Binding(root, id) is null, "Fixture already belongs to a sync root");
        var pair = LocalWalkChecks.Pair(root) with { Id = id };
        CloudFiles.Register(pair);
        try
        {
            Check.Require(CloudFiles.Binding(root, id) == true && CloudFiles.Binding(root, id + "other") == false, "Root ownership misclassified");
            var renamed = pair with { Name = "Second label" };
            void CheckEntry(string label) {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager\" + CloudFiles.ShellId(id));
                Check.Require(Equals(key?.GetValue("DisplayNameResource"), label) &&
                    Equals(key?.GetValue("IconResource"), Environment.ProcessPath + ",0"), "Explorer registered the wrong label or executable icon");
            }
            CheckEntry(pair.Name);
            CloudFiles.Register(renamed);
            CheckEntry(renamed.Name);
            CheckProfile(root);
            const string leaf = "cloud-file";
            var folder = Directory.CreateDirectory(Path.Combine(root, "folder")).FullName;
            var coldPath = Path.Combine(folder, leaf);
            int fetches = 0;
            const string fetchError = "fixture fetch failure";
            var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var connection = CloudFiles.CfConnectSyncRoot(root, (request, path, wanted, offset, length) =>
            {
                if (PathNames.Same(path, coldPath)) Interlocked.Increment(ref fetches);
                if (wanted != version) throw new IOException(fetchError);
                var chunk = body.AsSpan(checked((int)offset), checked((int)length)).ToArray();
                CloudFiles.CfExecute(request, offset, length, chunk);
            }, _ => { }, new Loop.RepairChecks.Log(errors.Enqueue));
            try
            {
                await ExcludedFolderChecks(pair);
                await ExclusionPinChecks(pair,version,body);
                TimeResidentMarks(root,version,body);
                CloudFiles.CfCreatePlaceholders(folder, leaf, version, DateTimeOffset.UtcNow);
                using var handle = LocalNative.Open(coldPath, LocalNative.ReadData, FileShare.ReadWrite | FileShare.Delete);
                var info = CloudFiles.CfGetPlaceholderInfo(handle);
                Check.Require(info.Version == version && info.OnDiskBytes == 0 && Volatile.Read(ref fetches) == 0,
                    "Cold metadata must distinguish logical size from resident bytes without a fetch");
                CloudFiles.CfHydratePlaceholder(handle);
                var hydrated = CloudFiles.CfGetPlaceholderInfo(handle);
                Check.Require(hydrated.Version == version && hydrated.OnDiskBytes == body.Length && Volatile.Read(ref fetches) > 0 &&
                    File.ReadAllBytes(coldPath).AsSpan().SequenceEqual(body), "Held handle did not report the transferred bytes");

                const string updateLeaf = "updated-file";
                var modified = DateTimeOffset.UtcNow;
                CloudFiles.CfCreatePlaceholders(root, updateLeaf, ("revision-B", version.Hash, version.Size), modified);
                string updatePath = Path.Combine(root, updateLeaf);
                Check.Require(errors.IsEmpty, "Unexpected callback failure before the rejected fetch");
                try { File.ReadAllBytes(updatePath); throw new InvalidOperationException("Failed fetch supplied data"); }
                catch (IOException)
                {
                    Check.Require(errors.SequenceEqual([LogLine.Of("Issue", nameof(CloudFiles.CfConnectSyncRoot), "", "", nameof(IOException))]),
                        "Expected one typed fetch failure without exception text");
                }
                using var update = LocalNative.Open(updatePath, LocalNative.WriteData | LocalNative.ReadAttributes, FileShare.Read);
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
            finally { CloudFiles.CfDisconnectSyncRoot(connection); }
        }
        finally { CloudFiles.Unregister(id); }
        Check.Require(CloudFiles.Binding(root, id) is null, "Fixture registration survived unregister");
    }
}
