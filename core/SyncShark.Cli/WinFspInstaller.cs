using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using SyncShark.Core.Act;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared;

internal static class WinFspInstaller
{
    // Authenticode leaf subject (simple name) on the official MSI: https://github.com/winfsp/winfsp/releases/tag/v2.2
    private const string Package = "winfsp-2.2.26323.msi", Publisher = "NAVIMATICS LLC";
    private const long Bytes = 2220032;
    private const string Digest = "36ce01f9eedbbe6842b7fb4bedc79d7d4f71983e8aceb6877b46a07b331c7e19";
    private sealed class Sha256 : IContentHash {
        private readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public void Append(ReadOnlySpan<byte> bytes) => hash.AppendData(bytes);
        public string Finish() => Convert.ToHexString(hash.GetHashAndReset());
        public void Dispose() => hash.Dispose();
    }
    internal static async Task Install(IEnumerable<string> roots,CancellationToken ct)
    {
        var directory = new DriveImages(()=>roots).NewDirectory(); string? path=null;
        try {
            using var parent = SelectedFiles.HoldDirectory(directory);
            using var http = new HttpClient();
            using var response=await http.GetAsync("https://github.com/winfsp/winfsp/releases/download/v2.2/"+Package,HttpCompletionOption.ResponseHeadersRead,ct);
            response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentLength!=Bytes) throw new InvalidDataException(Text.Get(TextKey.WinFspSize));
            path=await SelectedFiles.Export(directory,Package,stage=>response.Content.CopyToAsync(stage,ct),ct);
            using var held=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            using var hash=new Sha256(); await ContentDigest.VerifyBody(path,Bytes,Digest,held,hash,ct);
            if(!PeerIdentity.SignedProduct(path,Publisher)) throw new InvalidDataException(Text.Get(TextKey.WinFspSignature));
            var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe")) {UseShellExecute=true,Verb="runas",WorkingDirectory=Environment.SystemDirectory};
            start.ArgumentList.Add("/i"); start.ArgumentList.Add(path); start.ArgumentList.Add("/norestart");
            using var process=Process.Start(start) ?? throw new IOException(Text.Get(TextKey.WinFspStart));
            await process.WaitForExitAsync(); // Keep both locks even if the original request is cancelled after elevation.
            if(process.ExitCode is 3010 or 1641) throw new IOException(Text.Get(TextKey.WinFspRestart));
            if(process.ExitCode!=0) throw new IOException(Text.Get(TextKey.WinFspExit,(TextArg.Value,process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        } finally { if(path!=null) File.Delete(path); Directory.Delete(directory); }
    }
}
