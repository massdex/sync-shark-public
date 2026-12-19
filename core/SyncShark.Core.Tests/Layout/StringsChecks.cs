using SyncShark.Core.Store;
using SyncShark.Host.Presentation;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SyncShark.Core.Tests.Layout;

/// <summary>Loads the real text catalog; missing, repeated or unknown keys are errors.</summary>
public static class StringsChecks
{
    public static Task Run()
    {
        Check.Require(Text.All.Count == Enum.GetValues<TextKey>().Length, "Incomplete text registry");
        Check.Require(ClientText.Strings.Count == Enum.GetValues<ClientKey>().Length, "Incomplete client text registry");
        Check.Require(Sql.All.Count == Enum.GetValues<SqlKey>().Length, "Incomplete SQL registry");
        Check.Require(Text.Get(TextKey.InfoMoveDeleted, (TextArg.Path, "new")) ==
            "The moved item was kept at new. It was no longer at its old path on the other side.", "A split move must not be reported as a deletion");
        var android = OperatingSystem.IsAndroid();
        Check.Require(ClientText.Get(ClientKey.PcNoun) == (android ? "phone" : "PC") &&
            ClientText.Get(ClientKey.RecycleBin) == (android ? "app-private bin" : "private recovery bin"), "Incorrect device words");
        Check.Require(Text.All[TextKey.InfoNewestRemoteWon] == (android
            ? "The newer Dropbox version was used. The previous phone version is in the app-private bin."
            : "The newer Dropbox version was used. The previous PC version is in the private recovery bin."), "Incorrect platform template");
        Check.Require(Text.Get(TextKey.ReadLocalFailed, (TextArg.Path, "{0}"), (TextArg.Message, "{1}")) ==
            $"Could not read {{0}} on this {DeviceWords.Device}. {{1}}", "Argument braces were reinterpreted");
        return StringsChecks.ProviderLimitsAsync();
    }
    /// <summary>Wire limits belong to the provider data, not the transport or its callers.</summary>
    public static Task ProviderLimitsAsync()
    {
        using var stream=typeof(global::SyncShark.Dropbox.Routes).Assembly.GetManifestResourceStream(ResourceNames.Routes) ?? throw new InvalidDataException(ResourceNames.Routes);
        using var doc=System.Text.Json.JsonDocument.Parse(stream);var root=doc.RootElement;
        var actual=root.GetProperty("routes").EnumerateArray().Where(row=>row.TryGetProperty("maxEntries",out _)).ToDictionary(row=>row.GetProperty("name").GetString()!,row=>row.GetProperty("maxEntries").GetInt32());
        (string Name,int Max)[] expected=[("files/search_v2",1000),("files/get_thumbnail_batch",25),("files/delete_batch",1000),("files/create_folder_batch",10000),("files/move_batch_v2",1000),("files/copy_batch_v2",1000),("files/upload_session/finish_batch_v2",1000)];
        Check.Require(actual.Count==expected.Length && expected.All(x=>actual.GetValueOrDefault(x.Name)==x.Max),"Incorrect route limit (D05/D07)");
        var limits=root.GetProperty("limits");Check.Require(limits.GetProperty("contentRequestMiB").GetInt64()==150 && limits.GetProperty("relocationFiles").GetInt32()==10000,"Incorrect content or relocation limit (D06/D07)");
        return Task.CompletedTask;
    }
}
