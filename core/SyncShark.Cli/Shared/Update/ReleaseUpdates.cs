using System.Buffers;
using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using SyncShark.Core.Contracts;
using static SyncShark.Cli.Shared.ReleaseMetadata;

namespace SyncShark.Cli.Shared;

/// <summary>Manual stable release discovery and verified detached setup launch.</summary>
internal sealed class ReleaseUpdates(HttpClient http, string? downloadRoot = null)
{
    private static readonly string Latest = new Uri(ReleaseApi, "releases/latest").AbsoluteUri;
    private const string Sums = "SHA256SUMS";
    private const string SetupStart = "SyncShark-Setup-v", SetupEnd = ".exe";
    // The claim is held while a download runs. The marker stands beside each verified folder, and only from such a folder is a setup started.
    private const string ClaimName = "download.lock", Complete = ".complete";
    // winerror.h.
    private const int ErrorAccessDenied = 5, ErrorSharingViolation = 32;
    // ShlObj_core.h KF_FLAG_NO_PACKAGE_REDIRECTION.
    private const uint NoPackageRedirection = 0x00010000;
    // processthreadsapi.h GetCurrentProcess pseudo handle; winnt.h DUPLICATE_SAME_ACCESS and THREAD_SUSPEND_RESUME; winbase.h CREATE_SUSPENDED.
    private static readonly IntPtr CurrentProcess = new(-1);
    private const uint DuplicateSameAccess = 0x2, ThreadSuspendResume = 0x2;
    private const int CreateSuspended = 0x4;
    internal static readonly ReleaseUpdates Default = new(new HttpClient());
    private string DownloadRoot => downloadRoot ?? Path.Combine(
        KnownFolder(new Guid("F1B32785-6FBA-4FCF-9D55-7B8E7F157091"),NoPackageRedirection),ResourceNames.ProductFolder,"updates"); // FOLDERID_LocalAppData; bypass package redirection.
    private static string SetupName(Version version, Architecture arch) =>
        // Source: Get-SyncSharkSetupName, tools/SyncShark.Release.psm1.
        $"{SetupStart}{version}-{(arch switch { Architecture.X64 => "x64", Architecture.Arm64 => "arm64", _ => throw new PlatformNotSupportedException(Text.Get(TextKey.UpdateUnsupported)) })}{SetupEnd}";
    private static bool IsSetupName(string name) => name.StartsWith(SetupStart,StringComparison.Ordinal) && name.EndsWith(SetupEnd,StringComparison.Ordinal) &&
        name[SetupStart.Length..^SetupEnd.Length].Split('-') is [var release, _] && IsStable(release,out var version) &&
        (name == SetupName(version,Architecture.X64) || name == SetupName(version,Architecture.Arm64));
    private static string Asset(Version version, string name) => $"{ReleaseSite}releases/download/v{version}/{name}";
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
    internal static string? InstalledVersion { get; } = typeof(ReleaseUpdates).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

    internal async Task<(ReleaseUpdate? Offer, string Message)> PreviewAsync(CancellationToken ct = default)
    {
        var latest = await CheckAsync(RuntimeInformation.OSArchitecture, ct).ConfigureAwait(false);
        var installed = Stable(InstalledVersion?.Split('+')[0]);
        if (latest.Version <= installed)
            return (null, Text.Get(latest.Version == installed ? TextKey.UpdateCurrent : TextKey.UpdateOlder));
        return (latest, Text.Get(TextKey.UpdateAvailable, (TextArg.Value, latest.Version.ToString())) + Environment.NewLine + latest.Notes);
    }

    internal static string? CheckFailure(Exception error) => error switch {
        HttpRequestException or OperationCanceledException => Text.Get(TextKey.UpdateOffline),
        JsonException or KeyNotFoundException or InvalidOperationException or InvalidDataException or FormatException => Text.Get(TextKey.UpdateInvalid),
        _ => null
    };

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
    internal async Task<bool> DownloadAndLaunchAsync(ReleaseUpdate offer, CancellationToken ct = default, Func<Task<bool>>? ask = null)
    {
        var name = SetupName(offer.Version,RuntimeInformation.OSArchitecture); if (name != offer.Setup) throw Invalid();
        var digest = await DownloadChecksumAsync(offer,ct).ConfigureAwait(false);
        var root = DownloadRoot;
        var held = SetupFileSystem.OpenAncestry(root,true);
        try {
            using var claim = SetupFileSystem.OpenClaim(Path.Combine(root,ClaimName));
            CleanCompleted(root);
            var folder = Path.Combine(root,Guid.NewGuid().ToString("N"));
            if (!CreateDirectory(folder,0)) throw new System.ComponentModel.Win32Exception();
            var attempt = SetupFileSystem.OpenDirectory(folder); held.Add(attempt); var path = Path.Combine(folder,name);
            string? created = null; SetupFileSystem? exe = null;
            try {
                using (var response = await Get(Asset(offer.Version,name),ct).ConfigureAwait(false)) {
                    await using var target = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                    created = SetupFileSystem.IdentityOf(target.SafeFileHandle, path);
                    using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    await CopyAssetAsync(input,target,offer.Bytes,ct).ConfigureAwait(false);
                }
                exe = SetupFileSystem.OpenFile(path); held.Add(exe);
                SealLaunchDirectory(folder,path);
                if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(exe.Hash()),digest) || !PeerIdentity.SignedProduct(path,name)) throw Invalid();
                ct.ThrowIfCancellationRequested();
                // Only completed, verified directories are candidates for later exact, non-recursive cleanup.
                using (var marker = new StreamWriter(new FileStream(folder+Complete,FileMode.CreateNew,FileAccess.Write,FileShare.None))) marker.Write(string.Join((char)10,name,attempt.Identity,exe.Identity,Convert.ToHexString(digest)));
            } catch (Exception failure) {
                exe?.Dispose();
                if (created != null) DeleteAttemptEntry(path, created, SetupFileSystem.OpenMutableFile, failure);
                attempt.Dispose();
                DeleteAttemptEntry(folder, attempt.Identity, SetupFileSystem.OpenMutableDirectory, failure);
                throw;
            }
            return await AskAndLaunchAsync(path,exe,held,ask).ConfigureAwait(false);
        } finally { foreach (var item in held) item.Dispose(); }
    }
    /// <summary>Starts the verified setup unless the question, where there is one, is answered with no; says whether it was started.</summary>
    internal static async Task<bool> AskAndLaunchAsync(string path, SetupFileSystem image, List<SetupFileSystem> held, Func<Task<bool>>? ask)
    {
        var start = ask == null || await ask().ConfigureAwait(false);
        if (start) Launch(path,image,held);
        LogFiles.Result(CommandKeys.Update, start ? LogFiles.Requested : LogFiles.Stopped);
        return start;
    }
    private static void DeleteAttemptEntry(string path, string identity, Func<string, SetupFileSystem> open, Exception failure)
    {
        try {
            using var entry = open(path);
            if (entry.Identity == identity) entry.Delete();
        } catch (Exception cleanup) when (cleanup is not OutOfMemoryException) {
            failure.Data[TextKey.UpdateCleanup] = failure.Data[TextKey.UpdateCleanup] + Environment.NewLine +
                Text.Get(TextKey.UpdateCleanup, (TextArg.Message, cleanup.Message));
        }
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
        var buffer = ArrayPool<byte>.Shared.Rent(SettingsParser.Load().StreamCopyBufferBytes);
        try {
            int read;
            while ((read = await input.ReadAsync(buffer,ct).ConfigureAwait(false)) != 0) {
                if (read > bytes) throw Invalid();
                await output.WriteAsync(buffer.AsMemory(0,read),ct).ConfigureAwait(false); bytes -= read;
            }
            if (bytes != 0) throw Invalid();
        } finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
    /// <summary>Removes what finished updates and cut-off downloads left on this PC. A running download holds its claim and a running setup its files, so theirs stay.</summary>
    internal void ClearLeftovers()
    {
        try {
            var root = DownloadRoot;
            if (!Directory.Exists(root)) return;
            var held = SetupFileSystem.OpenAncestry(root,false); // Refuses a link at the folder or above it, which would lead to someone else's files.
            try {
                CleanCompleted(root);
                using var claim = SetupFileSystem.OpenClaim(Path.Combine(root,ClaimName));
                foreach (var folder in Directory.GetDirectories(root)) CleanCutOff(folder);
            } finally { foreach (var item in held) item.Dispose(); }
        }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == ErrorSharingViolation) { /* A download runs: the next start looks again. */ }
        catch (Exception error) when (error is not OutOfMemoryException) { LogFiles.Report(nameof(ClearLeftovers),error); }
    }
    // Called under the claim. A folder that a download made and did not finish has no marker and holds its setup file at most; no setup was started from it.
    private static void CleanCutOff(string folder)
    {
        if (!Guid.TryParseExact(Path.GetFileName(folder),"N",out _) || SetupFileSystem.Exists(folder+Complete)) return;
        try {
            using var attempt = SetupFileSystem.OpenDirectory(folder); // Refuses a link, and keeps the folder in its place while it is read.
            var files = new DirectoryInfo(folder).GetFileSystemInfos();
            if (files.Length > 1 || files.Any(file => file is not FileInfo || !IsSetupName(file.Name))) return;
            var failure = new IOException();
            foreach (var file in files) {
                string identity; using (var setup = SetupFileSystem.OpenFile(file.FullName)) identity = setup.Identity;
                DeleteAttemptEntry(file.FullName, identity, SetupFileSystem.OpenMutableFile, failure);
            }
            attempt.Dispose();
            DeleteAttemptEntry(folder, attempt.Identity, SetupFileSystem.OpenMutableDirectory, failure);
            if (failure.Data[TextKey.UpdateCleanup] is string left) throw new IOException(left);
        } catch (Exception error) when (error is not OutOfMemoryException) { LogFiles.Report(nameof(ClearLeftovers),error); } // The other folders still go.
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
            } catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode is ErrorAccessDenied or ErrorSharingViolation) { /* Still running or no delete grant: leave intact. */ }
        }
    }
    private static void Launch(string path, SetupFileSystem image, List<SetupFileSystem> held)
    {
        // WMI detaches from the packaged Desktop. Suspend until the child itself holds loader inputs. Values go through Properties_: a second object refuses the property number that .NET keeps from the first.
        dynamic services = ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator",true)!)!).ConnectServer(".","root\\cimv2");
        dynamic startup = services.Get("Win32_ProcessStartup").SpawnInstance_();
        dynamic process = services.Get("Win32_Process"); dynamic input = process.Methods_.Item("Create").InParameters.SpawnInstance_();
        foreach (var (target, name, value) in new (dynamic, string, object)[] { (startup, "CreateFlags", CreateSuspended), (input, "CommandLine", "\"" + path + "\""), (input, "CurrentDirectory", Path.GetDirectoryName(path)!), (input, "ProcessStartupInformation", startup) })
            target.Properties_.Item(name).Value = value;
        dynamic result = services.ExecMethod("Win32_Process","Create",input).Properties_;
        if ((uint)result.Item("ReturnValue").Value != 0 || (uint)result.Item("ProcessId").Value == 0) throw new IOException(Text.Get(TextKey.UpdateHandoff));
        using var child = Process.GetProcessById(checked((int)result.Item("ProcessId").Value));
        try {
            if (!image.IsProcessImage(child.SafeHandle)) throw new IOException(Text.Get(TextKey.UpdateHandoff));
            using var self = Process.GetCurrentProcess();
            if (child.SessionId != self.SessionId) throw new IOException(Text.Get(TextKey.UpdateHandoff));
            foreach (var item in held) HoldThrough(item.handle, child.SafeHandle);
            using var main = child.Threads.Cast<ProcessThread>().Single();
            using var thread = OpenThread(ThreadSuspendResume,false,main.Id);
            if (thread.IsInvalid || ResumeThread(thread) != 1) throw new IOException(Text.Get(TextKey.UpdateHandoff));
        }
        catch { child.Kill(); throw; }
    }

    /// <summary>Gives the detached process a non-inheritable hold until its own exit.</summary>
    private static void HoldThrough(SafeFileHandle handle, SafeProcessHandle process)
    {
        IntPtr copy;
        if (!DuplicateHandle(CurrentProcess, handle, process, out copy, 0, false, DuplicateSameAccess)) throw new System.ComponentModel.Win32Exception();
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(IntPtr source, SafeFileHandle file, SafeProcessHandle target, out IntPtr copy, uint access, bool inherit, uint options);
    internal static string KnownFolder(Guid folder, uint flags = default) {
        Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(ref folder,flags,0,out var buffer));
        try { return Marshal.PtrToStringUni(buffer)!; } finally { Marshal.FreeCoTaskMem(buffer); }
    }
    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath(ref Guid folder,uint flags,nint token,out nint path);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern bool CreateDirectory(string path,nint attributes);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern SafeWaitHandle OpenThread(uint access,bool inherit,int id);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern uint ResumeThread(SafeWaitHandle thread);
}
