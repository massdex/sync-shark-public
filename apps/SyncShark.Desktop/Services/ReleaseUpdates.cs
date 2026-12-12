using System.Buffers;
using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using Massdex.SyncShark.Desktop.Text;
using Microsoft.Win32.SafeHandles;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Manual stable release discovery and verified detached setup launch.</summary>
internal sealed class ReleaseUpdates(HttpClient http)
{
    private const string Repository = "massdex/sync-shark-releases";
    private const string Latest = "https://api.github.com/repos/" + Repository + "/releases/latest";
    private const string Sums = "SHA256SUMS";
    internal static readonly ReleaseUpdates Default = new(new HttpClient());
    private static InvalidDataException Invalid() => new(DesktopText.Get("UpdateInvalid"));
    internal static Version Stable(string? text) => Version.TryParse(text, out var v) && v.Build >= 0 && v.Revision < 0 && v.ToString() == text ? v : throw Invalid();
    private static string SetupName(Version version, Architecture arch) =>
        // Source: Get-SyncSharkSetupName, tools/SyncShark.Release.psm1:121.
        $"SyncShark-Setup-v{version}-{(arch switch { Architecture.X64 => "x64", Architecture.Arm64 => "arm64", _ => throw new PlatformNotSupportedException(DesktopText.Get("UpdateUnsupported")) })}.exe";
    private static string Asset(Version version, string name) => $"https://github.com/{Repository}/releases/download/v{version}/{name}";
    private CancellationTokenSource RequestDeadline(CancellationToken ct)
    {
        // ResponseHeadersRead stops HttpClient's timer before the streamed body is consumed.
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(http.Timeout);
        return deadline;
    }
    private async Task<HttpResponseMessage> Get(string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.UserAgent.ParseAdd("SyncShark-Desktop");
        var response = await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
        try { response.EnsureSuccessStatusCode(); return response; } catch { response.Dispose(); throw; }
    }
    internal async Task<ReleaseUpdate> CheckAsync(Architecture architecture, CancellationToken ct = default)
    {
        using var deadline = RequestDeadline(ct);
        ct = deadline.Token;
        using var response = await Get(Latest,ct).ConfigureAwait(false);
        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var release = await JsonDocument.ParseAsync(stream,cancellationToken:ct).ConfigureAwait(false);
        var root = release.RootElement; var tag = root.GetProperty("tag_name").GetString();
        if (tag is not ['v', ..] || root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) throw Invalid();
        var version = Stable(tag[1..]); var name = SetupName(version,architecture);
        long Size(string asset) {
            var matches = root.GetProperty("assets").EnumerateArray().Where(x => x.GetProperty("name").GetString() == asset).ToArray();
            if (matches.Length != 1 || matches[0].GetProperty("browser_download_url").GetString() != Asset(version,asset) || !matches[0].GetProperty("size").TryGetInt64(out var size) || size <= 0) throw Invalid();
            return size;
        }
        var sumsBytes = Size(Sums);
        // Two ASCII lines: a SHA-256 hex digest, two spaces, the native setup name and at most CRLF.
        int LineLength(Architecture arch) => SHA256.HashSizeInBytes * 2 + "  ".Length + SetupName(version,arch).Length + "\r\n".Length;
        var maxSumsBytes = LineLength(Architecture.X64) + LineLength(Architecture.Arm64);
        if (sumsBytes > maxSumsBytes) throw Invalid();
        var notes = root.GetProperty("body").GetString();
        return new(version,!string.IsNullOrWhiteSpace(notes) ? notes : throw Invalid(),name,Size(name),sumsBytes);
    }
    internal static byte[] Checksum(string manifest, string name)
    {
        var lines = manifest.Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(x => Regex.Match(x.TrimEnd('\r'), @"\A([a-fA-F0-9]{64})  ([^/\\\s]+)\z")).ToArray();
        if (lines.Any(x => !x.Success)) throw Invalid();
        var matches = lines.Where(x => x.Groups[2].Value == name).ToArray();
        return matches.Length == 1 ? Convert.FromHexString(matches[0].Groups[1].Value) : throw Invalid();
    }
    private async Task<byte[]> DownloadChecksumAsync(ReleaseUpdate offer, CancellationToken ct)
    {
        using var deadline = RequestDeadline(ct);
        ct = deadline.Token;
        using var sums = await Get(Asset(offer.Version,Sums),ct).ConfigureAwait(false);
        using var sumsStream = await sums.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var manifest = new MemoryStream();
        await CopyAssetAsync(sumsStream,manifest,offer.SumsBytes,ct).ConfigureAwait(false);
        return Checksum(System.Text.Encoding.ASCII.GetString(manifest.GetBuffer(),0,(int)manifest.Length),offer.Setup);
    }
    internal async Task DownloadAndLaunchAsync(ReleaseUpdate offer, CancellationToken ct = default)
    {
        var name = SetupName(offer.Version,RuntimeInformation.OSArchitecture); if (name != offer.Setup) throw Invalid();
        var digest = await DownloadChecksumAsync(offer,ct).ConfigureAwait(false);
        var local = new Guid("F1B32785-6FBA-4FCF-9D55-7B8E7F157091"); // FOLDERID_LocalAppData; bypass package redirection.
        Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(ref local,0x10000,0,out var buffer));
        string root; try {root = Path.Combine(Marshal.PtrToStringUni(buffer)!,ResourceNames.ProductFolder,"updates");} finally {Marshal.FreeCoTaskMem(buffer);}
        var held = SetupFileSystem.OpenAncestry(root,true);
        try {
            using var claim = SetupFileSystem.OpenClaim(Path.Combine(root,"download.lock"));
            CleanCompleted(root);
            var folder = Path.Combine(root,Guid.NewGuid().ToString("N"));
            if (!CreateDirectory(folder,0)) throw new System.ComponentModel.Win32Exception();
            var attempt = SetupFileSystem.OpenDirectory(folder); held.Add(attempt); var path = Path.Combine(folder,name);
            using (var deadline = RequestDeadline(ct))
            using (var response = await Get(Asset(offer.Version,name),deadline.Token).ConfigureAwait(false))
            await using (var target = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                using var input = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                await CopyAssetAsync(input,target,offer.Bytes,deadline.Token).ConfigureAwait(false);
            }
            var exe = SetupFileSystem.OpenFile(path); held.Add(exe);
            SealLaunchDirectory(folder,path);
            if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(exe.Hash()),digest) || !PeerIdentity.SignedProduct(path,name)) throw Invalid();
            // Only completed, verified directories are candidates for later exact, non-recursive cleanup.
            using (var marker = new StreamWriter(new FileStream(folder+".complete",FileMode.CreateNew,FileAccess.Write,FileShare.None))) marker.Write(string.Join((char)10,name,attempt.Identity,exe.Identity,Convert.ToHexString(digest)));
            Launch(path,exe,held);
        } finally { foreach (var item in held) item.Dispose(); }
    }
    internal static void SealLaunchDirectory(string folder,string path)
    {
        var security = new DirectorySecurity(); security.SetAccessRuleProtection(true,false);
        using var user = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new FileSystemAccessRule(user.User!,FileSystemRights.ReadAndExecute | FileSystemRights.Delete,InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        new DirectoryInfo(folder).SetAccessControl(security);
        if (!Directory.EnumerateFileSystemEntries(folder).SequenceEqual([path])) throw Invalid();
    }
    internal static async Task CopyAssetAsync(Stream input, Stream output, long bytes, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(EngineSettings.StreamCopyBufferBytes);
        try {
            int read;
            while ((read = await input.ReadAsync(buffer,ct).ConfigureAwait(false)) != 0) {
                if (read > bytes) throw Invalid();
                await output.WriteAsync(buffer.AsMemory(0,read),ct).ConfigureAwait(false); bytes -= read;
            }
            if (bytes != 0) throw Invalid();
        } finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
    internal static void CleanCompleted(string root)
    {
        foreach (var marker in Directory.EnumerateFiles(root,"*.complete")) {
            var id = Path.GetFileNameWithoutExtension(marker); if (!Guid.TryParseExact(id,"N",out _)) continue;
            try {
                using var record = SetupFileSystem.OpenMutableFile(marker); var folder = Path.Combine(root,id);
                if (!SetupFileSystem.Exists(folder)) {record.Delete(); continue;}
                using var dir = SetupFileSystem.OpenMutableDirectory(folder);
                using var stream = new FileStream(marker,FileMode.Open,FileAccess.Read,FileShare.Read | FileShare.Delete);
                using var reader = new StreamReader(stream); var fields = reader.ReadToEnd().Split((char)10);
                if (fields.Length != 4 || fields[1] != dir.Identity) continue;
                var name = fields[0]; if (name != Path.GetFileName(name) || !name.EndsWith(".exe",StringComparison.Ordinal)) continue;
                var file = Path.Combine(folder,name); if (!Directory.EnumerateFileSystemEntries(folder).SequenceEqual([file])) continue;
                using var exe = SetupFileSystem.OpenMutableFile(file);
                if (exe.Identity != fields[2] || exe.Hash() != fields[3]) continue;
                exe.Delete(); dir.Delete(); record.Delete();
            } catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode is 5 or 32) { /* Still running or no delete grant: leave intact. */ }
        }
    }
    private static void Launch(string path, SetupFileSystem image, List<SetupFileSystem> held)
    {
        // WMI detaches from the packaged Desktop. Suspend until the child itself holds loader inputs.
        dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator",true)!)!;
        dynamic services = locator.ConnectServer(".","root\\cimv2");
        dynamic startup = services.Get("Win32_ProcessStartup").SpawnInstance_(); startup.CreateFlags = 4; // CREATE_SUSPENDED
        dynamic process = services.Get("Win32_Process"); dynamic input = process.Methods_.Item("Create").InParameters.SpawnInstance_();
        input.CommandLine = "\"" + path + "\""; input.CurrentDirectory = Path.GetDirectoryName(path); input.ProcessStartupInformation = startup;
        dynamic result = services.ExecMethod_("Win32_Process","Create",input);
        if ((uint)result.ReturnValue != 0 || (uint)result.ProcessId == 0) throw new IOException(DesktopText.Get("UpdateHandoff"));
        using var child = Process.GetProcessById(checked((int)result.ProcessId));
        try {
            if (!image.IsProcessImage(child.SafeHandle)) throw new IOException(DesktopText.Get("UpdateHandoff"));
            using var self = Process.GetCurrentProcess();
            if (child.SessionId != self.SessionId) throw new IOException(DesktopText.Get("UpdateHandoff"));
            foreach (var item in held) item.HoldThrough(child.SafeHandle);
            using var main = child.Threads.Cast<ProcessThread>().Single();
            using var thread = OpenThread(2,false,main.Id); // THREAD_SUSPEND_RESUME, winnt.h.
            if (thread.IsInvalid || ResumeThread(thread) != 1) throw new IOException(DesktopText.Get("UpdateHandoff"));
        }
        catch { child.Kill(); throw; }
    }
    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath(ref Guid folder,uint flags,nint token,out nint path);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern bool CreateDirectory(string path,nint attributes);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern SafeWaitHandle OpenThread(uint access,bool inherit,int id);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern uint ResumeThread(SafeWaitHandle thread);
}
