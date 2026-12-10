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
            var readRoot = root; var list = new Connections();
            var one = Connections.CreateConnectionId("fixture-one"); var two = Connections.CreateConnectionId("fixture-two");
            Check.Require(list.Read(root).Count == 0, "new connection list not empty");
            var state = Directory.CreateDirectory(Path.Combine(root, "state")).FullName;
            var path = Path.Combine(state, "dropbox-connection.jsonl");
            var binding = JsonSerializer.Serialize(new { AccountId = "fixture-two" });
            var bindingHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(binding)));
            File.WriteAllText(path, $$"""{"SchemaVersion":1,"Operation":"set","Value":{{binding}},"PayloadSha256":"{{bindingHash}}"}""" + "\n");
            Check.Require(list.Read(root).SequenceEqual(new[] { two }), "legacy append membership");
            var slotValue = JsonSerializer.Serialize(new { Present = true, Value = new { ConnectionId = one } });
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(slotValue)));
            File.WriteAllText(Path.Combine(state, "dropbox-connection-a.json"), $$"""{"SchemaVersion":1,"Generation":1,"Value":{{slotValue}},"PayloadSha256":"{{digest}}"}""");
            Check.Require(list.Read(root).SequenceEqual(new[] { one }), "legacy slot identity");
            list.SetConnected(root, ref readRoot, two, true); list.SetConnected(root, ref readRoot, two, true);
            Check.Require(list.Read(root).SequenceEqual(new[] { one, two }.Order(StringComparer.Ordinal)), "canonical membership must precede old slot");
            list.SetConnected(root, ref readRoot, one, false);
            Check.Require(list.Read(root).SequenceEqual(new[] { two }), "disconnect changed another membership");
            list.RememberName(root,one,"Removed account");
            list.RememberName(root,two,"Pair A account");
            list.SetConnected(root, ref readRoot, two, true);
            Check.Require(new Connections().ReadAccounts(root).Single().Value == "Pair A account", "Label update revived a disconnected account or was not saved");
            var good = File.ReadAllBytes(path);
            try { list.SetConnected(root, ref readRoot, "invalid", true); throw new Exception("accepted invalid connection"); } catch (InvalidDataException) { }
            Check.Require(File.ReadAllBytes(path).SequenceEqual(good), "refused connection changed existing list");
        }
        finally { Directory.Delete(root, true); }
        return Task.CompletedTask;
    }
}
