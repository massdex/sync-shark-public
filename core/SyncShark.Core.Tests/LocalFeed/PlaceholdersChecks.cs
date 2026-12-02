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
            if (RegistrationAvailable(dir.FullName, nameof(PlaceholdersChecks))) RegisteredPlaceholderChecks(dir.FullName);
            var path=Path.Combine(dir.FullName,"OffLine"); File.WriteAllText(path,"fixture"); File.SetAttributes(path,FileAttributes.Offline);
            Check.Require(LocalStat.Read(path) is {Size:-1},"An offline file must be present, not synced");
            var pair=LocalWalkChecks.Pair(dir.FullName); var skipped=false;
            await foreach(var b in LocalWalk.WalkAsync(dir.FullName,pair.Roots!,new(pair,DriveType.Fixed),null,default)) skipped |= b.Skipped.Contains(("OffLine",false));
            Check.Require(skipped && Placeholders.IsLinkReparseTag(0xa000000c),"Did not distinguish skipped entries from absent ones"); // IO_REPARSE_TAG_SYMLINK
        }
        finally { dir.Delete(true); }
    }
    internal static bool RegistrationAvailable(string root, string name)
    {
        CloudFiles.Binding(root, name, out bool supported);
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

    private static void RegisteredPlaceholderChecks(string root)
    {
        string id = Guid.NewGuid().ToString("N");
        byte[] body = new byte[65536]; body[^1] = 1;
        using var hash = new global::SyncShark.Dropbox.ContentHash(); hash.Append(body);
        var version = (Rev: "revision-A", Hash: hash.Finish(), Size: body.LongLength);
        Check.Require(CloudFiles.Binding(root, id) is null, "Fixture already belongs to a sync root");
        CloudFiles.Register(root, id);
        try
        {
            Check.Require(CloudFiles.Binding(root, id) == true && CloudFiles.Binding(root, id + "other") == false, "Root ownership misclassified");
            CheckProfile(root);
            int fetches = 0;
            const string fetchError = "fixture fetch failure";
            var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var connection = CloudFiles.CfConnectSyncRoot(root, (request, _, wanted, offset, length) =>
            {
                Interlocked.Increment(ref fetches);
                if (wanted != version) throw new IOException(fetchError);
                var chunk = body.AsSpan(checked((int)offset), checked((int)length)).ToArray();
                CloudFiles.CfExecute(request, offset, length, chunk);
            }, _ => { }, new Loop.RepairChecks.Log(errors.Enqueue));
            try
            {
                const string leaf = "cloud-file";
                var folder = Directory.CreateDirectory(Path.Combine(root, "folder")).FullName;
                CloudFiles.CfCreatePlaceholders(folder, leaf, version, DateTimeOffset.UtcNow);
                using var handle = LocalNative.Open(Path.Combine(folder, leaf), LocalNative.ReadData, FileShare.ReadWrite | FileShare.Delete);
                var info = CloudFiles.CfGetPlaceholderInfo(handle);
                Check.Require(info.Version == version && info.OnDiskBytes == 0 && Volatile.Read(ref fetches) == 0,
                    "Cold metadata must distinguish logical size from resident bytes without a fetch");
                CloudFiles.CfHydratePlaceholder(handle);
                var hydrated = CloudFiles.CfGetPlaceholderInfo(handle);
                Check.Require(hydrated.Version == version && hydrated.OnDiskBytes == body.Length && Volatile.Read(ref fetches) > 0 &&
                    File.ReadAllBytes(Path.Combine(folder, leaf)).AsSpan().SequenceEqual(body), "Held handle did not report the transferred bytes");
                using var parent = LocalNative.Open(folder, LocalNative.ReadData | LocalNative.WriteAttributes, FileShare.ReadWrite | FileShare.Delete);
                CloudFiles.CfSetPinState(parent, true);
                Check.Require((LocalNative.Info(handle).Attributes & LocalFacts.Pinned) != 0, "Folder pin did not reach the existing child");

                const string updateLeaf = "updated-file";
                var modified = DateTimeOffset.UtcNow;
                CloudFiles.CfCreatePlaceholders(root, updateLeaf, ("revision-B", version.Hash, version.Size), modified);
                string updatePath = Path.Combine(root, updateLeaf);
                try { File.ReadAllBytes(updatePath); throw new InvalidOperationException("Failed fetch supplied data"); }
                catch (IOException) { Check.Require(errors.Any(line => line.Contains(fetchError)), "Fetch failure did not reach the log"); }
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
