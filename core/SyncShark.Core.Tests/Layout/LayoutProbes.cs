using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SyncShark.Core.Tests.Layout;

/// <summary>Sources that break one rule each: a rule that no longer catches its own is a fault.</summary>
internal static class LayoutProbes
{
    internal static void Installer(CSharpCompilation compilation, string core, string cli, List<string> faults)
    {
        // Mutate only the linked syntax trees, never the installer files or the file system.
        foreach (var (link, owner, rule) in new[] { (InstallerCalls.SetupMessages, "Text", "C3 file write"),
            (InstallerCalls.SetupFiles, "IsEmpty", "C3 file write"), (InstallerCalls.SetupFiles, "Rename", "C3 native arguments") })
        {
            var path = Path.GetFullPath(link, cli);
            var tree = compilation.SyntaxTrees.Single(t => t.FilePath == path);
            var root = tree.GetRoot();
            var body = root.DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.ValueText == owner).Body!;
            var changed = owner == "Rename"
                ? body.ReplaceNode(body.DescendantNodes().OfType<IdentifierNameSyntax>().Single(n => n.Identifier.ValueText == "FileRenameInfo"), SyntaxFactory.IdentifierName("FileDispositionInfo"))
                : body.WithStatements(body.Statements.Insert(0, SyntaxFactory.ParseStatement("File.Delete(string.Empty);")));
            var probe = tree.WithRootAndOptions(root.ReplaceNode(body, changed), tree.Options);
            var candidate = compilation.ReplaceSyntaxTree(tree, probe);
            if (candidate.GetSemanticModel(probe).GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error)) faults.Add($"Invalid {owner} fixture");
            if (!CoreLayoutChecks.Scan(candidate, probe, core, cli, new(StringComparer.OrdinalIgnoreCase)).Any(f => f.StartsWith($"{path}: {rule}", StringComparison.Ordinal)))
                faults.Add($"Undetected {rule} in {path}: {owner}");
        }
    }

    // Use the Dropbox compilation so even its internal members have to pass the module boundary.
    internal static void Accounts(CSharpCompilation compilation, string core, string folder, List<string> faults)
    {
        const string nested = "Google/Nested/Probe.cs", host = "../SyncShark.Host/GoogleAccounts.cs";
        const string google = "namespace SyncShark.Google.Nested; class Probe { object Read() => SyncShark.Dropbox.";
        const string start = "class Probe { Action<Uri> Open => SyncShark.Dropbox.LoopbackReturn.StartBrowser; }";
        const string wire = "namespace SyncShark.Google.Nested { internal class Wire {} } class Probe { object Read() => new SyncShark.Google.Nested.Wire(); }";
        Probe(nested, google + "SignIn.CreatePkceFlow(); }", null);
        Probe(nested, google + "LoopbackReturn.ReceiveAsync(null!,null!,null!,default,null); }", null);
        Probe(nested, google + "LoopbackReturn.AcknowledgementPage(true); }", "C6 Google -> LoopbackReturn.AcknowledgementPage");
        Probe(nested, google + "SignIn.RequiredScopes; }", "C6 Google -> SignIn.RequiredScopes");
        Probe(nested, google + "Connections.CreateConnectionId(null!); }", "C6 Google -> Connections");
        Probe(nested, "namespace SyncShark.Dropbox; class Probe {}", "C1 Google path");
        Probe("Probe.cs", "namespace SyncShark.Google; class Probe {}", "C1 Google path");
        Probe(nested, "namespace SyncShark.Google; public class Wire {}", "C1 public Google");
        Probe("Probe.cs", wire, "C6 Dropbox -> Wire");
        Probe("../SyncShark.Host/Other.cs", wire, "C6 Host -> Wire");
        Probe(host, wire, "C6 Host -> Wire");
        Probe(host, start, null);
        Probe("SignInCallback.cs", "namespace SyncShark.Dropbox; " + start, null);
        Probe("../SyncShark.Host/Other.cs", start, "C3 browser launch");
        Probe("Other.cs", start, "C3 browser launch");
        Probe(nested, "namespace SyncShark.Google; " + start, "C3 browser launch");

        void Probe(string file, string source, string? rule)
        {
            var path = Path.GetFullPath(file, folder);
            var tree = CSharpSyntaxTree.ParseText(source, LiteralsChecks.WindowsSource, path);
            var candidate = compilation.AddSyntaxTrees(tree);
            if (candidate.GetSemanticModel(tree).GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
                faults.Add($"Invalid account fixture: {source}");
            var found = CoreLayoutChecks.Scan(candidate, tree, core, folder, new(StringComparer.OrdinalIgnoreCase));
            if (rule == null ? found.Any() : !found.Any(f => f.StartsWith($"{path}: {rule}", StringComparison.Ordinal)))
                faults.Add($"Unexpected account boundary in {file}: {source}");
        }
    }

    internal static void Core(CSharpCompilation compilation, List<string> faults)
    {
        (string Rule, string Module, string File, string Source)[] cases = [
            ("C1", "Contracts", "Namespace.cs", "namespace Massdex.Probe { class A {} } class P { Massdex.Probe.A? field; }"),
            ("C2", "Repair", "DecideCall.cs", "class P { void M() => SyncShark.Core.Decide.Decider.For(null!); }"),
            ("C3 file write", "Host", "HostServer.cs", "class P { void M(string file) => File.Delete(file); }"),
            ("C3 file write", "Shared", "ReleaseUpdates.cs", "class P { object DownloadAndLaunchAsync(string path) => new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.None); }"),
            ("C3 file write", "Host", "Host.cs", "class P { void Other(string path) => Directory.CreateDirectory(path); }"),
            ("C3", "LocalFeed", "DeleteFile.cs", "class P { void M() => System.IO.File.Delete(string.Empty); }"),
            ("C3 file write", "DriveMount", "DriveNode.cs", "class P { object M(string path) => System.IO.File.Open(path, System.IO.FileMode.Create); }"),
            ("C3", "LocalFeed", "DeleteInfo.cs", "class P { void M(System.IO.FileInfo info) => info.Delete(); }"),
            ("C3", "LocalFeed", "Attributes.cs", "class P { void M() => System.IO.File.SetAttributes(string.Empty, default); }"),
            ("C3", "LocalFeed", "Writer.cs", "class P { object M() => new System.IO.StreamWriter(string.Empty); }"),
            ("C3", "LocalFeed", "Handle.cs", "class P { object M() => System.IO.File.OpenHandle(string.Empty, System.IO.FileMode.Open, System.IO.FileAccess.Write); }"),
            ("C3", "LocalFeed", "NativeOpen.cs", "class P { void M() => SyncShark.Core.LocalFeed.LocalNative.Open(string.Empty, 0x00010000, default); }"),
            ("C3", "LocalFeed", "NativeWrite.cs", "class P { [System.Runtime.InteropServices.DllImport(\"probe\", EntryPoint=\"SetFileInformationByHandle\")] static extern void Probe(); }"),
            ("C3", "LocalFeed", "DeviceControl.cs", "class P { void M() => SyncShark.Core.LocalFeed.JournalDevice.ReadPageAsync(null!,0x000900ef,[],[],default); }"),
            ("C3 native arguments", "LocalFeed", "ReadOplock.cs", "class P { void M() => SyncShark.Core.LocalFeed.LocalNative.DeviceIoControlOverlapped(null!,0x00090240,0,0,0,0,out _,0); }"),
            ("C6 Act -> ReadOplock..ctor", "Act", "LocalReadStream.cs", "class LocalReadStream { object Checked() => new SyncShark.Core.LocalFeed.ReadOplock(null!,null!); }"),
            ("C6 Act -> ReadOplock.Verify", "Act", "Other.cs", "class Other { void M(SyncShark.Core.LocalFeed.ReadOplock proof) => proof.Verify(); }"),
            ("C3", "Host", "HostPin.cs", "class P { [System.Runtime.InteropServices.DllImport(\"cldapi.dll\", EntryPoint=\"CfSetPinState\")] static extern int Pin(); }"),
            ("C3 native declaration", "LocalFeed", "CloudFiles.cs", "class CloudFiles { [System.Runtime.InteropServices.DllImport(\"cldapi.dll\")] static extern int CfRevertPlaceholder(); }"),
            ("C3 LocalFeed -> CloudFiles.CfSetPinState", "LocalFeed", "Placeholders.cs", "namespace SyncShark.Probe.LocalFeed { static class CloudFiles { internal static void CfSetPinState() {} } class P { void M() => CloudFiles.CfSetPinState(); } }"),
            ("C3 Dropbox request", "Host", "Commands.cs", "namespace SyncShark.Dropbox { class DropboxApi { public void WriteAsync() {} } } class P { void M(SyncShark.Dropbox.DropboxApi api) => api.WriteAsync(); }"),
            ("C4", "LocalFeed", "BaseWrite.cs", "class P { void M(SyncShark.Core.Store.IBaseStore db) => db.RecordAsync(string.Empty,[],default); }"),
            ("C5", "RemoteFeed", "Due.cs", "class P { void M(SyncShark.Core.Store.IObservedStore db) => db.ForgetLocalCursorAsync(string.Empty,default); }"),
            ("C5 observer -> OpenRepairAsync", "LocalFeed", "LocalWalk.cs", "using SyncShark.Core.Contracts; class P { void WalkFolders(SyncShark.Core.Store.IObservedStore store) => store.OpenRepairAsync(string.Empty,false,PathNames.Key(string.Empty),default); }"),
            ("C5 observer -> OpenRepairAsync", "LocalFeed", "VolumeFeed.cs", "using SyncShark.Core.Contracts; class P { void Other(SyncShark.Core.Store.IObservedStore store) => store.OpenRepairAsync(string.Empty,false,PathNames.Key(string.Empty),default); }"),
            ("C5 observer -> OpenRepairAsync", "LocalFeed", "VolumeFeed.cs", "class P { void WalkFolders(SyncShark.Core.Store.IObservedStore store) => store.OpenRepairAsync(string.Empty,false,null,default); }"),
            ("C5 observer -> OpenRepairAsync", "LocalFeed", "VolumeFeed.cs", "using SyncShark.Core.Contracts; class P { void WalkFolders(SyncShark.Core.Store.IObservedStore store) => store.OpenRepairAsync(string.Empty,true,PathNames.Key(string.Empty),default); }"),
            ("C6 LocalFeed -> IRepairSession.AddRemoteAsync", "LocalFeed", "VolumeFeed.cs", "class P { void WalkFolders(SyncShark.Core.Store.IRepairSession listing) => listing.AddRemoteAsync([],default); }"),
            ("C6 LocalFeed -> IRepairSession.AddDeletedNamesAsync", "LocalFeed", "VolumeFeed.cs", "class P { void WalkFolders(SyncShark.Core.Store.IRepairSession listing) => listing.AddDeletedNamesAsync([],default); }"),
            ("C6 LocalFeed -> IRepairSession.MergeAsync", "LocalFeed", "VolumeFeed.cs", "class P { void WalkFolders(SyncShark.Core.Store.IRepairSession listing) => listing.MergeAsync(true,true,default); }"),
            ("C6 reader -> ForObserver", "Host", "Commands.cs", "class P { object M(SyncShark.Core.Contracts.IRemoteReader reader) => reader.ForObserver(); }"),
            ("C6 Shared -> LocalStat.Read", "Shared", "LogFiles.cs", "class P { object? M() => SyncShark.Core.LocalFeed.LocalStat.Read(string.Empty); }"),
            ("C6", "Decide", "FeedType.cs", "class P { object M() => typeof(SyncShark.Core.LocalFeed.VolumeFeed); }")];
        Provider(compilation, faults);
        ModuleEdges.Probe(faults);
        foreach (var (rule, module, file, code) in cases)
        {
            var path = file == "ReleaseUpdates.cs" ? Path.Combine(CoreLayoutChecks.Arguments.Root, "core", "SyncShark.Cli", "Shared", "Update", file) : file;
            var tree = CSharpSyntaxTree.ParseText(code, path: path); var model = compilation.AddSyntaxTrees(tree).GetSemanticModel(tree);
            if (model.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error)) faults.Add($"Invalid {rule} fixture: {code}");
            if (!LayoutRules.Violations(model, module, file).Any(f => f.StartsWith(rule, StringComparison.Ordinal))) faults.Add($"Undetected {rule} fixture: {code}");
        }
    }

    private static void Provider(CSharpCompilation compilation, List<string> faults)
    {
        const string provider = "class Probe { string Read(SyncShark.Core.Contracts.PairDef pair) => pair.Provider; }";
        var access = CSharpSyntaxTree.ParseText(provider);
        var resolved = compilation.AddSyntaxTrees(access).GetSemanticModel(access);
        if (resolved.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error)) faults.Add("Invalid PairDef fixture");
        foreach (var module in new[] { "Decide", "LocalFeed", "RemoteFeed", "Act", "Loop", "Repair", "Store" })
            if (LayoutRules.Violations(resolved, module, "Probe.cs").Contains($"C6 {module} -> PairDef.Provider") != (module != "Store"))
                faults.Add($"Wrong provider boundary: {module}");
    }
}
