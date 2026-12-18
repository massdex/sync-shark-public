using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
namespace SyncShark.Cli.Shared;
/// <summary>Connects to a local pipe peer and authenticates it against its process identity and product signer.</summary>
public static class PeerIdentity
{
    /// <summary>
    /// Connects <paramref name="pipe"/> to the pipe <paramref name="name"/> and authenticates its server in the connect's continuation, not on the
    /// caller's context, so a pending connect started on a screen thread does not verify the signature there. Absent is definite absence: the
    /// connect timed out and no instance of the pipe exists. A timeout with the pipe present throws <see cref="TimeoutException"/>. Peer is null when the server is not trusted.
    /// </summary>
    public static async Task<(bool Absent, Process? Peer)> ConnectAsync(NamedPipeClientStream pipe, string name, int timeout, CancellationToken ct)
    {
        try { await pipe.ConnectAsync(timeout, ct).ConfigureAwait(false); }
        catch (TimeoutException) when (!WaitNamedPipe(@"\\.\pipe\" + name, ProbeOnly) && Marshal.GetLastWin32Error() == ErrorFileNotFound) { return (true, null); }
        return (false, AuthenticatedPeer(pipe));
    }
    // WaitNamedPipe (Win32): the shortest wait only probes for the pipe; 0 would mean the pipe's default wait (NMPWAIT_USE_DEFAULT_WAIT).
    private const uint ProbeOnly = 1;
    // ERROR_FILE_NOT_FOUND (Win32 system error 2): no instance of the pipe exists, so no host is listening.
    private const int ErrorFileNotFound = 2;
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WaitNamedPipe(string name, uint timeout);

    /// <summary>Authenticate a local peer by its token SID and the Authenticode signer of its process image.</summary>
    public static Process? AuthenticatedPeer(PipeStream pipe) => AuthenticatedPeer(pipe,out _);
    internal static Process? AuthenticatedPeer(PipeStream pipe,out bool userClient)
    {
        userClient=false;
        if (!pipe.IsConnected) return null;
        Process? peer = null;
        try {
            uint pid;
            if (!(pipe is NamedPipeServerStream ? GetNamedPipeClientProcessId(pipe.SafePipeHandle,out pid) : GetNamedPipeServerProcessId(pipe.SafePipeHandle,out pid))) return null;
            peer = Process.GetProcessById(checked((int)pid)); using var own = Process.GetCurrentProcess();
            if (pid == own.Id || !OpenProcessToken(peer.SafeHandle, TokenAccessLevels.Query, out var token)) return null;
            using (token) using (var other = new WindowsIdentity(token.DangerousGetHandle())) using (var me = WindowsIdentity.GetCurrent()) {
                if (me.User is not { } selfSid || other.User is not { } peerSid || !selfSid.Equals(peerSid)) return null;
            }
            var actual = Image(peer);
            if(actual==null) return null;
            var name=Path.GetFileName(actual); var image=@"\\?\GLOBALROOT"+actual;
            bool client=pipe is NamedPipeServerStream;
            if(!ExpectedImage(name,client))return null;
            var original=VerifiedRole(peer,()=>{
                using var held=File.Open(image,FileMode.Open,FileAccess.Read,FileShare.Read);
                return SignedProduct(image) ? FileVersionInfo.GetVersionInfo(image).OriginalFilename : null;
            });
            if(original==null || !string.Equals(Path.GetFileNameWithoutExtension(original),Path.GetFileNameWithoutExtension(name),StringComparison.OrdinalIgnoreCase) || peer.HasExited || !pipe.IsConnected) return null;
            userClient=client && IsUserClient(original);
            var authenticated = peer; peer = null; return authenticated;
        } catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception or UnauthorizedAccessException or IOException or CryptographicException) { return null; }
        finally { peer?.Dispose(); }
    }
    // Limit: one entry per verified peer process still running; each entry is removed when its process exits.
    private static readonly Dictionary<int, (Process Process,string Role)> Verified = new();
    internal static string? VerifiedRole(Process peer, Func<string?> verify)
    {
        // The caller already holds the peer handle (token and image lookup), pinning this PID throughout verification.
        var pid = peer.Id;
        lock (Verified) if (Verified.TryGetValue(pid, out var held)) return Live(held.Process)?held.Role:null;
        if (peer.HasExited || verify() is not {} role) return null;
        lock (Verified) {
            if (Verified.TryGetValue(pid, out var held)) return Live(held.Process)?held.Role:null;
            var entry = Process.GetProcessById(pid);
            try {
                _ = entry.SafeHandle; // Keep a separate handle to the same process after the caller disposes its own.
                entry.Exited += (_, _) => {
                    lock (Verified) if (Verified.TryGetValue(pid, out var current) && ReferenceEquals(current.Process, entry)) {
                        Verified.Remove(pid); entry.Dispose();
                    }
                };
                Verified.Add(pid,(entry,role));
                entry.EnableRaisingEvents = true;
                return Live(entry)?role:null;
            } catch { Verified.Remove(pid); entry.Dispose(); throw; }
        }
    }
    // WAIT_TIMEOUT is the only result proving the held process is still running.
    private static bool Live(Process process) => WaitForSingleObject(process.SafeHandle, 0) == WaitHandle.WaitTimeout;
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
    internal static bool IsUserClient(string signedOriginal) =>
        string.Equals(signedOriginal,Path.ChangeExtension(InstallerNames.DesktopExecutable,"dll"),StringComparison.OrdinalIgnoreCase) ||
        string.Equals(signedOriginal,Path.ChangeExtension(InstallerNames.CliExecutable,"dll"),StringComparison.OrdinalIgnoreCase);
    internal static bool ExpectedImage(string name, bool client) => client
        ? name.Equals(InstallerNames.DriveExecutable,StringComparison.OrdinalIgnoreCase) || name.Equals(InstallerNames.CliExecutable, StringComparison.OrdinalIgnoreCase) || name.Equals(InstallerNames.DesktopExecutable, StringComparison.OrdinalIgnoreCase)
        : name.Equals(InstallerNames.HostExecutable, StringComparison.OrdinalIgnoreCase);

    // Windows verifies the PE digest. Read the signer from that very trust state (not a separate certificate lookup).
    // The updater holds the file and ancestry throughout this check and process creation.
    internal static bool SignedProduct(string image, string? expectedSetupName = null) => SignedImage(image, expectedSetupName, null);
    internal static bool SignedPackage(string image, string publisher) => SignedImage(image, null, publisher);

    private static bool SignedImage(string image, string? expectedSetupName, string? packagePublisher)
    {
        var file = new TrustFile { Size = (uint)Marshal.SizeOf<TrustFile>(), Path = image };
        var ptr = Marshal.AllocHGlobal((int)file.Size);
        Marshal.StructureToPtr(file, ptr, false);
        var trust = new TrustData { Size=(uint)Marshal.SizeOf<TrustData>(), Ui=WtdUiNone, Choice=WtdChoiceFile, File=ptr, Action=WtdStateActionVerify, Revocation=packagePublisher==null ? WtdRevokeNone : WtdRevokeWholeChain, Flags=packagePublisher==null ? WtdOfflineUrlRetrieval : WtdFlagsNone };
        var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        try {
            var status = WinVerifyTrust(-1, ref action, ref trust);
            // winerror.h CERT_E_UNTRUSTEDROOT: only the independently pinned signer is eligible.
            if ((packagePublisher == null ? status is not (0 or 0x800B0109) : status != 0) || trust.State == 0) return false;
            var provider = WTHelperProvDataFromStateData(trust.State);
            var signer = provider == 0 ? 0 : WTHelperGetProvSignerFromChain(provider, 0, false, 0);
            var leaf = signer == 0 ? 0 : WTHelperGetProvCertFromChain(signer, 0);
            if (leaf == 0) return false;
            using var cert = new X509Certificate2(Marshal.ReadIntPtr(leaf, IntPtr.Size));
            if (packagePublisher != null) return cert.GetNameInfo(X509NameType.SimpleName,false)==packagePublisher &&
                WTHelperGetProvSignerFromChain(provider,0,RequireCounterSigner,0)!=0;
            using var resource = typeof(PeerIdentity).Assembly.GetManifestResourceStream("SyncShark.SignerIdentity.json");
            if (resource == null) return false;
            using var pins = JsonDocument.Parse(resource);
            var pin = pins.RootElement.GetProperty("roles").GetProperty("publisher");
            var spki = Convert.ToHexString(SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo()));
            var leaves = pin.GetProperty("thumbprints");
            if (expectedSetupName != null && (status != 0 || cert.Thumbprint != leaves[leaves.GetArrayLength()-1].GetString() ||
                FileVersionInfo.GetVersionInfo(image).OriginalFilename != expectedSetupName)) return false;
            return cert.Subject == pin.GetProperty("subject").GetString() && cert.Issuer == cert.Subject &&
                pin.GetProperty("thumbprints").EnumerateArray().Any(x => string.Equals(x.GetString(),cert.Thumbprint,StringComparison.OrdinalIgnoreCase)) &&
                pin.GetProperty("spki").EnumerateArray().Any(x => string.Equals(x.GetString(),spki,StringComparison.OrdinalIgnoreCase));
        } finally {
            trust.Action=WtdStateActionClose; WinVerifyTrust(-1,ref action,ref trust);
            Marshal.DestroyStructure<TrustFile>(ptr); Marshal.FreeHGlobal(ptr);
        }
    }
    // WINTRUST_DATA values from wintrust.h.
    // Pinned local binaries are checked offline; a downloaded installer must pass whole-chain revocation.
    private const uint WtdRevokeNone = 0, WtdRevokeWholeChain = 1;
    // The installer must also have a timestamp signer, not just the expected publisher.
    private const bool RequireCounterSigner = true;
    private const uint WtdUiNone = 2;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;
    private const uint WtdFlagsNone = 0;
    private const uint WtdOfflineUrlRetrieval = 0x1000; // wintrust.h WTD_CACHE_ONLY_URL_RETRIEVAL
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] private struct TrustFile { public uint Size; public string Path; public nint File,Subject; }
    [StructLayout(LayoutKind.Sequential)] private struct TrustData {
        public uint Size; public nint Policy,Sip; public uint Ui,Revocation,Choice; public nint File;
        public uint Action; public nint State,Url; public uint Flags,Context; public nint Settings;
    }
    [DllImport("wintrust.dll",ExactSpelling=true)] private static extern uint WinVerifyTrust(nint window,ref Guid action,ref TrustData trust);
    [DllImport("wintrust.dll")] private static extern nint WTHelperProvDataFromStateData(nint state);
    [DllImport("wintrust.dll")] private static extern nint WTHelperGetProvSignerFromChain(nint provider,uint index,bool counter,uint counterIndex);
    [DllImport("wintrust.dll")] private static extern nint WTHelperGetProvCertFromChain(nint signer,uint index);
    // winbase.h PROCESS_NAME_NATIVE (1) identifies the loaded image.
    private static string? Image(Process process) {
        // ProcessImageFileName uses UNICODE_STRING.Length (bytes, ushort); QueryFullProcessImageNameW needs a UTF-16 terminator.
        const int NativeImagePathCapacity = ushort.MaxValue / sizeof(char) + 1;
        int length = NativeImagePathCapacity; var path = new StringBuilder(length);
        return QueryFullProcessImageName(process.SafeHandle, 1, path, ref length) ? path.ToString() : null;
    }
    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] private static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, StringBuilder path, ref int length);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(SafeProcessHandle process, TokenAccessLevels rights, out SafeAccessTokenHandle token);
}
