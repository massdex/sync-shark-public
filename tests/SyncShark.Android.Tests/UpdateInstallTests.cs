using System.Security.Cryptography;
using SyncShark.Android.Update;

namespace SyncShark.Android.Tests;

internal static class UpdateInstallTests
{
    internal static async Task Run()
    {
        const string package = "io.massdex.syncshark";
        bool Accept(string name, long next, string[] signers) => UpdatePackageVerifier.Accepts(package, 1000, ["A", "B"], name, next, signers);
        Check.Require(Accept(package, 1001, ["B", "A"]), "Current signer set order");
        Check.Require(!Accept("other", 1001, ["A", "B"]) && !Accept(package, 1000, ["A", "B"]) &&
            !Accept(package, 999, ["A", "B"]) && !Accept(package, 1001, ["A"]) && !Accept(package, 1001, ["A", "C"]) &&
            !UpdatePackageVerifier.Accepts(package, 1000, [], package, 1001, []), "Package, higher code and same nonempty signers required");
        byte[] bytes = [1, 2, 3];
        var asset = new AndroidRelease(new Version(0, 1, 1), bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)), null);
        using var source = new MemoryStream(bytes);
        using var target = new MemoryStream();
        await UpdateArtifact.Copy(source, target, asset, default);
        Check.Require(target.ToArray().SequenceEqual(bytes), "Exact submitted bytes");
        foreach (var (input, proof) in new[] { (bytes[..^1], asset), (new byte[] { 1, 3, 2 }, asset), (bytes, asset with { Size = 4 }) })
        {
            using var changed = new MemoryStream(input);
            try { await UpdateArtifact.Copy(changed, Stream.Null, proof, default); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Changed or incomplete APK accepted");
        }
    }
}
