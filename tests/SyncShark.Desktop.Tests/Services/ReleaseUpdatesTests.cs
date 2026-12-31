using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text.Json;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.Services;

/// <summary>Checks release discovery, the verified download and the start of setup.</summary>
public sealed class ReleaseUpdatesTests : IDisposable
{
    private readonly DirectoryInfo scratch = Directory.CreateTempSubdirectory();

    /// <summary>Remove only this test's scratch tree.</summary>
    public void Dispose() => scratch.Delete(true);

    internal sealed class Feed : HttpMessageHandler
    {
        public Uri? LastRequest; public HttpContent? Body; public int Calls; public bool Offline; public int SumsBytes = 12;
        public string Tag = "v0.4.10";
        public byte[] Image = "not a setup!"u8.ToArray();
        public void PrepareManifest() {
            var digest = SHA256.HashData(Image);
            var hex = Convert.ToHexString(digest);
            Sums = $"{hex}  SyncShark-Setup-{Tag}-x64.exe\r\n{hex}  SyncShark-Setup-{Tag}-arm64.exe\r\n";
        }
        public string? Sums;
        public int SizeDelta;
        public CancellationTokenSource? CancelSetup;
        public Func<HttpResponseMessage>? SetupResponse;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            LastRequest = request.RequestUri; Calls++; if (Offline) throw new HttpRequestException();
            if (Body != null) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = Body });
            if (Sums != null && Calls > 1) {
                if (Calls == 2) Assert.Equal($"https://github.com/massdex/sync-shark-releases/releases/download/{Tag}/SHA256SUMS", LastRequest?.AbsoluteUri);
                if (Calls == 3 && SetupResponse != null) return Task.FromResult(SetupResponse());
                if (Calls == 3) CancelSetup?.Cancel();
                HttpContent content = Calls == 2 ? new StringContent(Sums) : new ByteArrayContent(Image);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            }
            Assert.Equal("https://api.github.com/repos/massdex/sync-shark-releases/releases/latest",request.RequestUri?.AbsoluteUri);
            var names = new[] { $"SyncShark-Setup-{Tag}-arm64.exe", $"SyncShark-Setup-{Tag}-x64.exe", "SHA256SUMS" };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new {
                tag_name = Tag, draft = false, prerelease = false, body = "Public notes", assets = names.Select(name => new { name,size=name=="SHA256SUMS" ? Sums?.Length ?? SumsBytes : Image.Length + SizeDelta,browser_download_url=$"https://github.com/massdex/sync-shark-releases/releases/download/{Tag}/{name}" }) })) });
        }
    }
    [Theory]
    [InlineData(Architecture.Arm64,"arm64")][InlineData(Architecture.X64,"x64")]
    public async Task Manual_retry_uses_native_architecture_and_numeric_version(Architecture arch,string suffix)
    {
        using var feed = new Feed { Offline = true }; using var http = new HttpClient(feed); var updates = new ReleaseUpdates(http);
        Assert.Equal(0,feed.Calls); await Assert.ThrowsAsync<HttpRequestException>(() => updates.CheckAsync(arch));
        feed.Offline = false; var offer = await updates.CheckAsync(arch); Assert.Equal(2,feed.Calls);
        Assert.Equal($"SyncShark-Setup-v0.4.10-{suffix}.exe",offer.Setup); Assert.True(offer.Version > ReleaseMetadata.Stable("0.4.9"));
        Assert.Equal(ReleaseMetadata.Stable("0.4.10"),offer.Version); Assert.True(offer.Version < ReleaseMetadata.Stable("0.4.11"));
        feed.Tag = "v0.4.9";
        Assert.True(offer.Version > (await updates.CheckAsync(arch)).Version);
        feed.Tag = "v0.4.11";
        Assert.True(offer.Version < (await updates.CheckAsync(arch)).Version);
        await Assert.ThrowsAsync<PlatformNotSupportedException>(() => updates.CheckAsync(Architecture.X86));
        feed.SumsBytes = int.MaxValue;
        await Assert.ThrowsAsync<InvalidDataException>(() => updates.CheckAsync(arch));
    }
    private sealed class StalledBody : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            Assert.True(ct.CanBeCanceled, "The body read has no deadline.");
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
    }
    /// <summary>A body that stalls after its headers still reaches the HTTP timeout on the check and download paths.</summary>
    [Theory][InlineData(false)][InlineData(true)]
    public async Task Http_timeout_still_cancels_a_stalled_body_after_headers(bool download)
    {
        using var feed = new Feed(); using var http = new HttpClient(feed);
        var updates = new ReleaseUpdates(http); var offer = await updates.CheckAsync(RuntimeInformation.OSArchitecture);
        using var stalled = new Feed { Body = new StreamContent(new StalledBody()) };
        using var client = new HttpClient(stalled) { Timeout = TimeSpan.FromSeconds(1) };
        var service = new ReleaseUpdates(client, scratch.FullName);
        Task operation = download ? service.DownloadAndLaunchAsync(offer) : service.CheckAsync(RuntimeInformation.OSArchitecture);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation.WaitAsync(http.Timeout));
    }
    /// <summary>Invalid checksums and body lengths fail before the setup request.</summary>
    [Fact]
    public async Task Discovered_offer_refuses_invalid_checksums_before_requesting_setup()
    {
        var arch = RuntimeInformation.OSArchitecture;
        using var discovery = new HttpClient(new Feed());
        var setup = (await new ReleaseUpdates(discovery).CheckAsync(arch)).Setup;
        var line = new string('A',64) + "  " + setup + "\n";
        foreach (var (body, declared) in new (string, int?)[] {
            ("", line.Length), (line, line.Length + 1), (line + "\n", line.Length),
            (line + line, null), (line.Replace("  ", " "), null), (line.Replace("  ", "   "), null),
            ("A" + line, null), (line + "bad\n", null), (line.Replace(setup, "./" + setup), null), (line[1..], null), (line.Replace(setup, "other.exe"), null), (line.Replace("AA", "ZZ"), null) })
        {
            var bytes = System.Text.Encoding.ASCII.GetBytes(body);
            using var feed = new Feed { SumsBytes = declared ?? bytes.Length };
            using var http = new HttpClient(feed);
            var updates = new ReleaseUpdates(http, scratch.FullName);
            var offer = await updates.CheckAsync(arch);
            feed.Body = new ByteArrayContent(bytes);
            await Assert.ThrowsAsync<InvalidDataException>(() => updates.DownloadAndLaunchAsync(offer));
            Assert.Equal("https://github.com/massdex/sync-shark-releases/releases/download/v0.4.10/SHA256SUMS", feed.LastRequest?.AbsoluteUri);
            Assert.Equal(2, feed.Calls);
            Assert.Empty(scratch.EnumerateFileSystemInfos());
        }
    }
    [Fact]
    public void Sealed_attempt_refuses_a_neighbour_even_after_handles_close()
    {
        var dir=Directory.CreateTempSubdirectory();var security=dir.GetAccessControl();
        var file=Path.Combine(dir.FullName,"setup.exe");File.WriteAllBytes(file,[1]);
        try {
            ReleaseUpdates.SealLaunchDirectory(dir.FullName,file);
            using (var setup = new FileInfo(file).Create(FileMode.Open,FileSystemRights.ReadAndExecute,FileShare.Read,new FileStreamOptions().BufferSize,FileOptions.None,new FileSecurity()))
                Assert.Equal(1,setup.ReadByte());
            Assert.Throws<UnauthorizedAccessException>(()=>File.WriteAllText(file+".config","fixture"));
            Assert.False(File.Exists(file+".config"));
        } finally {dir.SetAccessControl(security);dir.Delete(true);}
    }
    [Fact]
    public void Completed_sealed_attempt_is_removed_only_after_release()
    {
        var root=Directory.CreateTempSubdirectory(); var dir=root.CreateSubdirectory(Guid.NewGuid().ToString("N"));
        var file=Path.Combine(dir.FullName,"setup.exe"); var marker=dir.FullName+".complete";
        try {
            File.WriteAllBytes(file,[1]);
            using (var folder=SetupFileSystem.OpenDirectory(dir.FullName))
            using (var exe=SetupFileSystem.OpenFile(file)) {
                ReleaseUpdates.SealLaunchDirectory(dir.FullName,file);
                File.WriteAllText(marker,string.Join((char)10,"setup.exe",folder.Identity,exe.Identity,exe.Hash()));
                ReleaseUpdates.CleanCompleted(root.FullName);
                Assert.True(File.Exists(marker)); Assert.True(File.Exists(file));
            }
            ReleaseUpdates.CleanCompleted(root.FullName);
            Assert.Empty(root.EnumerateFileSystemInfos());
        } finally { root.Delete(true); }
    }
    /// <summary>At the start of the app a finished update goes; a download that runs, and a setup that still runs, stay whole.</summary>
    [Fact]
    public void Leftovers_of_a_finished_update_go_and_running_ones_stay()
    {
        using var http = new HttpClient(new Feed()); var root = Path.Combine(scratch.FullName, "updates"); var updates = new ReleaseUpdates(http, root);
        Assert.Empty(FailureLog.Of(() => updates.ClearLeftovers())); // No update was ever downloaded.
        const string name = "SyncShark-Setup-v0.4.10-x64.exe"; var claimed = Path.Combine(root, "download.lock");
        string Attempt() { var folder = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName; File.WriteAllBytes(Path.Combine(folder, name), [1]); return folder; }
        (SetupFileSystem Folder, SetupFileSystem Setup) Finish(string folder)
        {
            var file = Path.Combine(folder, name); var (held, exe) = (SetupFileSystem.OpenDirectory(folder), SetupFileSystem.OpenFile(file));
            File.WriteAllText(folder + ".complete", string.Join('\n', name, held.Identity, exe.Identity, exe.Hash()));
            return (held, exe);
        }
        var (finished, downloading, installing) = (Attempt(), Attempt(), Attempt());
        var old = Finish(finished); old.Setup.Dispose(); old.Folder.Dispose();
        var (folder, setup) = Finish(installing);
        using var claim = SetupFileSystem.OpenClaim(claimed); // As the running download holds it.
        using (folder) using (setup)
        {
            updates.ClearLeftovers();
            Assert.Equal(new[] { claimed, downloading, Path.Combine(downloading, name), installing, installing + ".complete", Path.Combine(installing, name) }.Order(StringComparer.Ordinal),
                Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        }
        updates.ClearLeftovers();
        Assert.Equal(new[] { claimed, downloading }.Order(StringComparer.Ordinal), Directory.GetFileSystemEntries(root).Order(StringComparer.Ordinal));
    }
    /// <summary>What a cut-off download left goes at the start, once no download holds its claim. A folder that does not look like one, or that has a marker, stays.</summary>
    [Fact]
    public void Leftovers_of_a_cut_off_download_go_and_nothing_else()
    {
        using var http = new HttpClient(new Feed()); var root = Path.Combine(scratch.FullName, "updates"); var updates = new ReleaseUpdates(http, root);
        static string Attempt() => Guid.NewGuid().ToString("N");
        const string x64 = "SyncShark-Setup-v0.4.10-x64.exe", arm64 = "SyncShark-Setup-v0.4.10-arm64.exe";
        void Folder(string name, params string[] files)
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
            foreach (var file in files) File.WriteAllBytes(Path.Combine(folder, file), [1]);
        }
        string[] Left() => [.. Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];
        var marked = Attempt();
        Folder("Other", x64); Folder(Attempt(), "other.exe"); Folder(Attempt(), x64, "other.txt"); Folder(marked, x64);
        Folder(Attempt(), "SyncShark-Setup-vnotes.exe"); Folder(Attempt(), "SyncShark-Setup-v0.4-x64.exe"); // No name that a download gives.
        Directory.CreateDirectory(Path.Combine(root, Attempt(), x64)); // A folder with the name of a setup.
        File.WriteAllText(Path.Combine(root, marked + ".complete"), "changed");
        File.WriteAllText(Path.Combine(root, "download.lock"), "");
        var kept = Left();
        Folder(Attempt(), x64); Folder(Attempt(), arm64); Folder(Attempt()); // Cut off in the transfer, and before the file was made.
        var all = Left();

        using (SetupFileSystem.OpenClaim(Path.Combine(root, "download.lock")))
            Assert.Empty(FailureLog.Of(() => updates.ClearLeftovers())); // A download runs.
        Assert.Equal(all, Left());
        updates.ClearLeftovers();
        Assert.Equal(kept, Left());
    }
    /// <summary>Keep valid digest parsing isolated from the real installer handoff.</summary>
    [Fact]
    public void Accept_canonical_checksum_and_reject_noncanonical_versions()
    {
        var hex=new string('A',64); var line=hex+"  setup.exe\n";
        Assert.Equal(Convert.FromHexString(hex),ReleaseUpdates.Checksum(line,"setup.exe"));
        foreach (var bad in new[]{"1.2","01.2.3","1.2.3-preview","1.2.3.4"}) Assert.Throws<InvalidDataException>(() => ReleaseMetadata.Stable(bad));
    }

    /// <summary>Discovery must reject noncanonical tags even when the advertised assets match them.</summary>
    [Theory]
    [InlineData("v1.2")][InlineData("v01.2.3")][InlineData("v1.2.3-preview")][InlineData("v1.2.3.4")][InlineData("1.2.3")]
    public async Task Reject_noncanonical_tag(string tag)
    {
        using var http = new HttpClient(new Feed { Tag = tag });
        await Assert.ThrowsAsync<InvalidDataException>(() => new ReleaseUpdates(http).CheckAsync(Architecture.X64));
    }

    private static async Task<ReleaseUpdate> Download(string root, Feed feed, bool wrongDigest = false)
    {
        using var http = new HttpClient(feed);
        var updates = new ReleaseUpdates(http, root);
        var arch = RuntimeInformation.OSArchitecture;
        feed.PrepareManifest();
        if (wrongDigest) feed.Sums = new string('A', 64) + $"  SyncShark-Setup-{feed.Tag}-{arch.ToString().ToLowerInvariant()}.exe\n";
        var offer = await updates.CheckAsync(arch);
        Assert.Equal(new Version(0, 4, 10), offer.Version);
        var operation = updates.DownloadAndLaunchAsync(offer, feed.CancelSetup?.Token ?? default);
        if (feed.CancelSetup != null) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
        else await Assert.ThrowsAsync<InvalidDataException>(() => operation);
        Assert.Equal(3, feed.Calls);
        Assert.Equal($"https://github.com/massdex/sync-shark-releases/releases/download/{feed.Tag}/{offer.Setup}", feed.LastRequest?.AbsoluteUri);
        return offer;
    }

    /// <summary>Even an exact-length transfer cannot launch an untrusted or mismatched image.</summary>
    [Theory][InlineData(false, false)][InlineData(true, false)][InlineData(false, true)]
    public async Task Refused_image_leaves_nothing_behind(bool wrongDigest, bool wrongRole)
    {
        using var feed = new Feed();
        if (wrongRole) feed.Image = File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "kernel32.dll"));
        await Download(scratch.FullName, feed, wrongDigest);
        Assert.Equal("download.lock", Assert.Single(scratch.EnumerateFileSystemInfos()).Name);
    }

    /// <summary>The download seals its own folder before it judges the image: nothing can be added beside it any more.</summary>
    [Fact]
    public async Task A_download_seals_its_folder()
    {
        SetupFileSystem? held = null; var folder = "";
        using var feed = new Feed();
        feed.SetupResponse = () =>
        {
            folder = Assert.Single(scratch.EnumerateDirectories()).FullName;
            held = SetupFileSystem.OpenDirectory(folder); // Keeps the folder of the refused image, so that it can be looked at.
            return new HttpResponseMessage { Content = new ByteArrayContent(feed.Image) };
        };
        try
        {
            await Download(scratch.FullName, feed);
            Assert.True(new DirectoryInfo(folder).GetAccessControl().AreAccessRulesProtected);
            Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(Path.Combine(folder, "setup.exe.config"), "fixture"));
            Assert.Empty(Directory.EnumerateFileSystemEntries(folder)); // The refused image went, and nothing came.
        }
        finally { held?.Dispose(); }
    }

    /// <summary>Short, overlong and cancelled setup bodies never reach a completed attempt.</summary>
    [Theory][InlineData(-1)][InlineData(1)][InlineData(0)]
    public async Task Incomplete_setup_is_not_marked(int sizeDelta)
    {
        using var cancel = new CancellationTokenSource();
        using var feed = new Feed { SizeDelta = sizeDelta, CancelSetup = sizeDelta == 0 ? cancel : null };
        await Download(scratch.FullName, feed);
        Assert.Equal("download.lock", Assert.Single(scratch.EnumerateFileSystemInfos()).Name);
    }

    /// <summary>A no starts nothing and leaves one line in the log. A yes, or no question at all, goes straight on to the start, which Windows refuses here: the file is text and no program.</summary>
    [Theory][InlineData(false)][InlineData(true)][InlineData(null)]
    public async Task Setup_starts_unless_the_answer_is_no(bool? answer)
    {
        var file = Path.Combine(scratch.FullName, "setup.exe");
        File.WriteAllBytes(file, new Feed().Image);
        using var image = SetupFileSystem.OpenFile(file);
        using var log = new FailureLog();
        var asked = 0;
        Task<bool> Ask()
        {
            asked++;
            return Task.FromResult(answer!.Value);
        }
        var start = ReleaseUpdates.AskAndLaunchAsync(file, image, [image], answer == null ? null : Ask);
        if (answer == false) Assert.False(await start);
        else Assert.Equal(global::SyncShark.Core.Contracts.Text.Get(global::SyncShark.Core.Contracts.TextKey.UpdateHandoff), (await Assert.ThrowsAsync<IOException>(() => start)).Message);
        Assert.Equal(answer == null ? 0 : 1, asked);
        string[] logged = answer == false ? [CommandKeys.Update + " " + LogFiles.Stopped] : [];
        Assert.Equal(logged, log.Lines().Select(line => line.Split('\t')).Select(fields => fields[2] + " " + fields[5]));
    }

    /// <summary>The last step starts a program and lets it run, twice in one process. After its end its files are free and nothing of it is left. The program is the copy of a Windows tool that prints its help.</summary>
    [Fact]
    public async Task The_last_step_starts_a_program_that_runs_to_its_end()
    {
        for (var round = 0; round < 2; round++)
        {
            var name = Guid.NewGuid().ToString("N");
            var folder = scratch.CreateSubdirectory(name).FullName;
            var file = Path.Combine(folder, name + ".exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), file);
            using (var held = SetupFileSystem.OpenDirectory(folder))
            using (var image = SetupFileSystem.OpenFile(file))
                Assert.True(await ReleaseUpdates.AskAndLaunchAsync(file, image, [held, image], null));
            foreach (var child in Process.GetProcessesByName(name)) child.WaitForExit();
            Directory.Delete(folder, true);
            Assert.False(Directory.Exists(folder));
        }
    }

    internal sealed class BrokenBody : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            throw new IOException("body read failed");
    }

    /// <summary>Before creation, at EOF and on read failure, leave only the claim and earlier unmarked attempt.</summary>
    [Theory][InlineData("http")][InlineData("zero")][InlineData("read")]
    public async Task Failed_transfer_releases_claim_and_preserves_old_attempt(string failure)
    {
        var old = scratch.CreateSubdirectory(Guid.NewGuid().ToString("N"));
        var saved = Path.Combine(old.FullName, "prior.exe");
        File.WriteAllText(saved, "prior");
        using var feed = new Feed { SetupResponse = () => failure switch {
            "http" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
            "zero" => new HttpResponseMessage { Content = new ByteArrayContent([]) },
            _ => new HttpResponseMessage { Content = new StreamContent(new BrokenBody()) }
        } };
        feed.PrepareManifest();
        using var http = new HttpClient(feed);
        var updates = new ReleaseUpdates(http, scratch.FullName);
        var offer = await updates.CheckAsync(RuntimeInformation.OSArchitecture);
        var error = await Record.ExceptionAsync(() => updates.DownloadAndLaunchAsync(offer));
        if (failure == "http") Assert.IsType<HttpRequestException>(error);
        else if (failure == "zero") Assert.IsType<InvalidDataException>(error);
        else Assert.Equal("body read failed", Assert.IsType<IOException>(error).Message);
        Assert.Equal(old.FullName, Assert.Single(scratch.EnumerateDirectories()).FullName);
        Assert.Equal("download.lock", Assert.Single(scratch.EnumerateFiles()).Name);
        await Download(scratch.FullName, new Feed());
        Assert.Equal("prior", File.ReadAllText(saved));
    }

    // Response disposal follows closing the exclusive writer, before failed-transfer cleanup.
    private sealed class FailedClose(Action replace) : HttpResponseMessage
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) { replace(); throw new IOException("transfer close failed"); }
        }
    }

    /// <summary>Neither a failed exclusive create nor a changed name grants permission to delete another entry.</summary>
    [Theory][InlineData("occupied")][InlineData("neighbor")][InlineData("replace")][InlineData("hardlink")][InlineData("junction")]
    public async Task Foreign_entries_survive_failed_download(string kind)
    {
        using var feed = new Feed(); feed.PrepareManifest();
        using var http = new HttpClient(feed);
        var updates = new ReleaseUpdates(http, scratch.FullName);
        var offer = await updates.CheckAsync(RuntimeInformation.OSArchitecture);
        var saved = Path.Combine(scratch.FullName, "saved");
        string? junction = null;
        feed.SetupResponse = () => {
            var dir = Assert.Single(scratch.EnumerateDirectories());
            var path = Path.Combine(dir.FullName, offer.Setup);
            if (kind == "occupied") {
                File.WriteAllText(path, "foreign");
                return new HttpResponseMessage { Content = new ByteArrayContent(feed.Image) };
            }
            return new FailedClose(() => {
                if (kind == "neighbor") File.WriteAllText(Path.Combine(dir.FullName, "other"), "foreign");
                if (kind == "replace") { File.Move(path, saved); File.WriteAllText(path, "foreign"); }
                if (kind is "hardlink" or "junction") {
                    if (kind == "junction") { File.Move(path, saved); Directory.CreateDirectory(Path.Combine(dir.FullName, "target")); }
                    var args = kind == "hardlink" ? $"/d /c mklink /h other {offer.Setup}" : $"/d /c mklink /j {offer.Setup} target";
                    using var child = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), args) {
                        UseShellExecute = false, WorkingDirectory = dir.FullName })!;
                    child.WaitForExit();
                    Assert.Equal(0, child.ExitCode);
                    if (kind == "junction") junction = path;
                }
            }) { Content = new ByteArrayContent(feed.Image) };
        };
        try {
            var error = await Assert.ThrowsAnyAsync<IOException>(() => updates.DownloadAndLaunchAsync(offer));
            if (kind != "occupied") Assert.Equal("transfer close failed", error.Message);
            Assert.NotEmpty(Assert.IsType<string>(error.Data[global::SyncShark.Core.Contracts.TextKey.UpdateCleanup]));
            var folder = Assert.Single(scratch.EnumerateDirectories());
            var file = Path.Combine(folder.FullName, offer.Setup);
            if (kind == "neighbor") { Assert.False(File.Exists(file)); Assert.Equal("foreign", File.ReadAllText(Path.Combine(folder.FullName, "other"))); }
            else if (kind == "hardlink") { Assert.Equal(feed.Image, File.ReadAllBytes(file)); Assert.Equal(feed.Image, File.ReadAllBytes(Path.Combine(folder.FullName, "other"))); }
            else if (kind == "junction") Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint));
            else Assert.Equal("foreign", File.ReadAllText(file));
            if (kind is "replace" or "junction") Assert.Equal(feed.Image, File.ReadAllBytes(saved));
        } finally {
            if (junction != null) Directory.Delete(junction);
        }
    }

    /// <summary>Only an unchanged, released, marked attempt in the selected root is reclaimed.</summary>
    [Fact]
    public async Task Next_download_cleans_only_the_released_match()
    {
        var root = scratch.CreateSubdirectory("first").FullName;
        var other = scratch.CreateSubdirectory("second").FullName;
        // A new attempt reclaims any valid marker, so seed the stale digest first.
        var changed = Seed(root, changed: true);
        var completed = Seed(root);
        var separate = Seed(other);
        var unmarked = Path.GetDirectoryName(Attempt(root))!;
        using (File.OpenRead(completed)) {
            await Download(root, new Feed());
            AssertPresent(completed);
        }
        await Download(root, new Feed());
        Assert.False(Directory.Exists(Path.GetDirectoryName(completed)));
        Assert.False(File.Exists(Path.GetDirectoryName(completed) + ".complete"));
        AssertPresent(changed);
        AssertPresent(separate);
        Assert.Single(Directory.EnumerateFiles(unmarked));

        static void AssertPresent(string file) {
            Assert.True(File.Exists(file));
            Assert.True(File.Exists(Path.GetDirectoryName(file) + ".complete"));
        }
    }

    private static string Attempt(string root)
    {
        var file = Path.Combine(root, Guid.NewGuid().ToString("N"), "setup.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, new Feed().Image);
        return file;
    }

    // What an earlier download left: one that fails its checks, as every one of these tests does, is deleted at once.
    private static string Seed(string root, bool changed = false)
    {
        var file = Attempt(root);
        var dir = Path.GetDirectoryName(file)!;
        using var folder = SetupFileSystem.OpenDirectory(dir);
        using var exe = SetupFileSystem.OpenFile(file);
        var digest = changed ? Convert.ToHexString(SHA256.HashData("prior"u8)) : exe.Hash();
        File.WriteAllText(dir + ".complete", string.Join('\n', Path.GetFileName(file), folder.Identity, exe.Identity, digest));
        return file;
    }

    /// <summary>A junction in the supplied ancestry cannot redirect staging into another folder.</summary>
    [Fact]
    public async Task Reparse_ancestor_refuses_before_setup_request()
    {
        var target = scratch.CreateSubdirectory("target");
        var link = Path.Combine(scratch.FullName, "link");
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")) {
            UseShellExecute = false, WorkingDirectory = scratch.FullName, Arguments = "/d /c mklink /j link target"
        };
        using var child = Process.Start(start)!;
        await child.WaitForExitAsync();
        Assert.Equal(0, child.ExitCode);
        try {
            using var feed = new Feed();
            using var http = new HttpClient(feed);
            feed.PrepareManifest();
            var updates = new ReleaseUpdates(http, Path.Combine(link, "updates"));
            var offer = await updates.CheckAsync(RuntimeInformation.OSArchitecture);
            await Assert.ThrowsAsync<InvalidDataException>(() => updates.DownloadAndLaunchAsync(offer));
            Assert.Equal(2, feed.Calls);
            Assert.Empty(target.EnumerateFileSystemInfos());
            // Nor does the clean-up at the start reach through it.
            var foreign = Path.Combine(target.CreateSubdirectory(Path.Combine("updates", Guid.NewGuid().ToString("N"))).FullName, "SyncShark-Setup-v0.4.10-x64.exe");
            File.WriteAllBytes(foreign, [1]);
            Assert.NotEmpty(FailureLog.Of(() => updates.ClearLeftovers()));
            Assert.True(File.Exists(foreign));
        } finally { Directory.Delete(link); }
    }
}
