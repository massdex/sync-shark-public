using System.IO;
using System.Net;
using System.Security.AccessControl;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.Tests.Services;

public sealed class ReleaseUpdatesTests
{
    private sealed class Feed : HttpMessageHandler
    {
        public Uri? LastRequest; public HttpContent? Body; public int Calls; public bool Offline; public int SumsBytes = 12;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            LastRequest = request.RequestUri; Calls++; if (Offline) throw new HttpRequestException();
            if (Body != null) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = Body });
            Assert.Equal("https://api.github.com/repos/massdex/sync-shark-releases/releases/latest",request.RequestUri?.AbsoluteUri);
            var names = new[] { "SyncShark-Setup-v0.4.10-arm64.exe", "SyncShark-Setup-v0.4.10-x64.exe", "SHA256SUMS" };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new {
                tag_name = "v0.4.10", draft = false, prerelease = false, body = "Public notes", assets = names.Select(name => new { name,size=name=="SHA256SUMS" ? SumsBytes : 12,browser_download_url="https://github.com/massdex/sync-shark-releases/releases/download/v0.4.10/"+name }) })) });
        }
    }
    [Theory]
    [InlineData(Architecture.Arm64,"arm64")][InlineData(Architecture.X64,"x64")]
    public async Task Manual_retry_uses_native_architecture_and_numeric_version(Architecture arch,string suffix)
    {
        using var feed = new Feed { Offline = true }; using var http = new HttpClient(feed); var updates = new ReleaseUpdates(http);
        Assert.Equal(0,feed.Calls); await Assert.ThrowsAsync<HttpRequestException>(() => updates.CheckAsync(arch));
        feed.Offline = false; var offer = await updates.CheckAsync(arch); Assert.Equal(2,feed.Calls);
        Assert.Equal($"SyncShark-Setup-v0.4.10-{suffix}.exe",offer.Setup); Assert.True(offer.Version > ReleaseUpdates.Stable("0.4.9"));
        Assert.Equal(ReleaseUpdates.Stable("0.4.10"),offer.Version); Assert.True(offer.Version < ReleaseUpdates.Stable("0.4.11"));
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
        var service = new ReleaseUpdates(client);
        var operation = download ? service.DownloadAndLaunchAsync(offer) : service.CheckAsync(RuntimeInformation.OSArchitecture);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation.WaitAsync(http.Timeout));
    }
    /// <summary>A truncated checksum body is refused before the setup download is requested.</summary>
    [Fact]
    public async Task Discovered_offer_refuses_a_truncated_checksum_download_before_requesting_setup()
    {
        using var feed = new Feed(); using var http = new HttpClient(feed); var updates = new ReleaseUpdates(http);
        var offer = await updates.CheckAsync(RuntimeInformation.OSArchitecture);
        feed.Body = new ByteArrayContent([]);
        await Assert.ThrowsAsync<InvalidDataException>(() => updates.DownloadAndLaunchAsync(offer));
        Assert.Equal("https://github.com/massdex/sync-shark-releases/releases/download/v0.4.10/SHA256SUMS", feed.LastRequest?.AbsoluteUri);
        Assert.Equal(2, feed.Calls);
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
    [Theory][InlineData(2)][InlineData(4)]
    public async Task Truncated_or_oversized_download_is_not_accepted(int expected)
    {
        using var input=new MemoryStream([1,2,3]); using var output=new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseUpdates.CopyAssetAsync(input,output,expected,default));
    }
    [Fact]
    public void Reject_missing_duplicate_truncated_and_noncanonical_metadata()
    {
        var hex=new string('A',64); var line=hex+"  setup.exe\n";
        Assert.Equal(Convert.FromHexString(hex),ReleaseUpdates.Checksum(line,"setup.exe"));
        foreach (var bad in new[]{line+line,line[1..],line.Replace("setup.exe","other.exe"),line.Replace("AA","ZZ")})
            Assert.Throws<InvalidDataException>(() => ReleaseUpdates.Checksum(bad,"setup.exe"));
        foreach (var bad in new[]{"1.2","01.2.3","1.2.3-preview","1.2.3.4"}) Assert.Throws<InvalidDataException>(() => ReleaseUpdates.Stable(bad));
    }
}
