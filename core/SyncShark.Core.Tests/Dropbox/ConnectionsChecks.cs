using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SyncShark.Dropbox;

namespace SyncShark.Core.Tests.Dropbox;

internal static class ConnectionsChecks
{
    public static Task Run()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var readRoot = root;
            var list = new Connections();
            var one = Connections.CreateConnectionId("fixture-one");
            var two = Connections.CreateConnectionId("fixture-two");
            Check.Require(list.Read(root).Count == 0, "new connection list not empty");
            var state = Directory.CreateDirectory(Path.Combine(root, "state")).FullName;
            var path = Path.Combine(state, "dropbox-connection.jsonl");
            var binding = JsonSerializer.Serialize(new
            {
                AccountId = "fixture-two"
            });
            var bindingHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(binding)));
            File.WriteAllText(path,
                $$"""{"SchemaVersion":1,"Operation":"set","Value":{{binding}},"PayloadSha256":"{{bindingHash}}"}""" + "\n");
            Check.Require(list.Read(root).SequenceEqual(new[] { two }), "legacy append membership");
            var slotValue = JsonSerializer.Serialize(new
            {
                Present = true,
                Value = new
                {
                    ConnectionId = one
                }
            });
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(slotValue)));
            File.WriteAllText(Path.Combine(state, "dropbox-connection-a.json"),
                $$"""{"SchemaVersion":1,"Generation":1,"Value":{{slotValue}},"PayloadSha256":"{{digest}}"}""");
            Check.Require(list.Read(root).SequenceEqual([one]), "legacy append overruled the selected slot");
            File.WriteAllText(path, new string('x', 1024 * 1024 + 1));
            Check.Require(list.Read(root).SequenceEqual(new[] { one }),
                "oversized legacy append overruled the selected slot");
            list.SetConnected(root, ref readRoot, two, true);
            list.SetConnected(root, ref readRoot, two, true);
            Check.Require(list.Read(root).SequenceEqual(
                new[] { one, two }.Order(StringComparer.Ordinal)),
                "canonical membership must precede old slot");
            var expected = $"[\"{ExpectedId("dropbox", "connection-", "fixture-one")}\",\"{ExpectedId("dropbox", "connection-", "fixture-two")}\"]\n";
            Check.Require(File.ReadAllBytes(path).SequenceEqual(Encoding.UTF8.GetBytes(expected)),
                "released IDs, ordinal order or LF changed");
            list.SetConnected(root, ref readRoot, one, false);
            Check.Require(list.Read(root).SequenceEqual(new[] { two }),
                "disconnect changed another membership");
            list.RememberName(root, one, "Removed account");
            list.RememberName(root, two, "Pair A account");
            list.SetConnected(root, ref readRoot, two, true);
            Check.Require(new Connections().ReadAccounts(root).Single().Value == "Pair A account",
                "Label update revived a disconnected account or was not saved");
            var named = $"[{{\"id\":\"{two}\",\"displayName\":\"Pair A account\"}}]\n";
            Check.Require(File.ReadAllBytes(path).SequenceEqual(Encoding.UTF8.GetBytes(named)), "named Dropbox bytes changed");
            Mixed(list, root, path, two);
            File.WriteAllText(path, JsonSerializer.Serialize(
                new object[] { two, new { id = two, displayName = "retained" }, two }) + "\n");
            Check.Require(list.ReadAccounts(root).Single().Value == "retained",
                "duplicate anonymous id erased its retained name");
            var canonical = File.ReadAllText(path);
            File.AppendAllText(path, "partial");
            try
            {
                list.Read(root);
                throw new Exception("canonical partial tail accepted");
            }
            catch (InvalidDataException) { }
            File.WriteAllText(path, canonical);
            var good = File.ReadAllBytes(path);
            try
            {
                list.SetConnected(root, ref readRoot, "invalid", true);
                throw new Exception("accepted invalid connection");
            }
            catch (InvalidDataException) { }
            Check.Require(File.ReadAllBytes(path).SequenceEqual(good),
                "refused connection changed existing list");
        }
        finally
        {
            Directory.Delete(root, true);
        }
        return Task.CompletedTask;
    }

    // The published ID format, independent of the production prefix and hash-width constants.
    private static string ExpectedId(string service, string prefix, string subject) => prefix +
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{service}\n{subject}")))[..24];

    private static void Mixed(Connections list, string root, string path, string dropbox)
    {
        var google = Connections.CreateGoogleId("fixture-one");
        Check.Require(google == ExpectedId("google-drive", "google-drive-", "fixture-one"), "subject hash or prefix changed");
        var read = root;
        list.SetConnected(root, ref read, google, true);
        Check.Require(new Connections().ReadAccounts(root)[google] == null, "bare Google ID lost");
        list.SetConnected(root, ref read, google, true, "Pair B");
        var mixed = new Connections().ReadAccounts(root);
        Check.Require(mixed.Keys.SequenceEqual([dropbox, google]) && mixed[google] == "Pair B" &&
            mixed[dropbox] == "Pair A account", "mixed labels did not survive reopening");
        list.SetConnected(root, ref read, google, false);
        Check.Require(list.Read(root).Single() == dropbox, "Google detach removed Dropbox");
        list.SetConnected(root, ref read, google, true);
        list.SetConnected(root, ref read, dropbox, false);
        Check.Require(list.Read(root).Single() == google, "Dropbox detach removed Google");
        foreach (var bad in new[] { "other-" + google[^24..], google[..^1], google + "0", google[..^1] + "A" })
        {
            File.WriteAllText(path, JsonSerializer.Serialize(new[] {bad}) + "\n");
            try { list.Read(root); throw new Exception("bad service ID accepted"); }
            catch (InvalidDataException) { }
        }
    }
}
