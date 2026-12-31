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
        Probe("Google/DriveApi.cs", google + "Connections.IsGoogle(null); }", null);
        Probe("Google/Nested/Google/DriveApi.cs", google + "Connections.IsGoogle(null); }", "C6 Google -> Connections.IsGoogle");
        Probe("Google/DriveMedia.cs", google + "ResponseStream.Open(null!, null!, default, null); }", null);
        Probe("Google/DriveApi.cs", google + "ResponseStream.OrdinaryAllowance; }", null);
        Probe("Google/Nested/Google/DriveApi.cs", google + "ResponseStream.OrdinaryAllowance; }", "C6 Google -> ResponseStream.OrdinaryAllowance");
        Probe("Google/Nested/Google/DriveMedia.cs", google + "ResponseStream.Open(null!, null!, default, null); }", "C6 Google -> ResponseStream.Open");
        Probe(nested, google + "ResponseStream.Open(null!, null!, default, null); }", "C6 Google -> ResponseStream.Open");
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
        // The one listing of Android's recorder, as it stands there; each change of it below is refused.
        const string recorder = "using SyncShark.Core.Contracts; using SyncShark.Core.Store; class P { readonly Dictionary<string, IRepairSession> listings = []; " +
            "async Task List(IObservedStore store, PairDef pair, LocalSeen folder, CancellationToken ct) { var listing = await store.OpenRepairAsync(pair.Id, false, PathNames.Key(RelativePaths.StoredPath(folder.Path)), ct); await listing.AddLocalAsync([folder], ct); } " +
            "async Task Record(IRepairSession listing, LocalSeen name, CancellationToken ct) { await listing.AddLocalAsync([name], ct); await listing.MergeAsync(true, false, ct); } }";
        // The one method that removes old logs, as it is declared; a second one of its name beside it is refused.
        const string retention = "namespace SyncShark.Cli.Shared; static class LogRetention { static void Prune(string folder, TimeSpan olderThan, DateTimeOffset now, " +
            "Action<Exception> report, SyncShark.Core.Contracts.ILog? logSink = null) => File.Delete(folder); }";
        (string? Rule, string Module, string File, string Source)[] cases = [
            (null, "Android.Storage", "ObservationRecorder.cs", recorder),
            ("C6 Android.Storage -> IObservedStore.OpenRepairAsync", "Android.Storage", "ObservationRecorder.cs", recorder.Replace("PathNames.Key(RelativePaths.StoredPath(folder.Path))", "null")),
            ("C6 Android.Storage -> IObservedStore.OpenRepairAsync", "Android.Storage", "ObservationRecorder.cs", recorder.Replace("PathNames.Key", "PathNames.Folder")),
            ("C6 Android.Storage -> IObservedStore.OpenRepairAsync", "Android.Storage", "ObservationRecorder.cs", recorder.Replace("pair.Id, false", "pair.Id, true")),
            ("C6 Android.Storage -> IObservedStore.OpenRepairAsync", "Android.Storage", "ObservationRecorder.cs", recorder.Replace("Task List", "Task Other")),
            ("C6 Android.Storage -> IObservedStore.OpenRepairAsync", "Android.Storage", "ChangeObserver.cs", recorder),
            ("C6 Android.Storage -> IRepairSession.MergeAsync", "Android.Storage", "ObservationRecorder.cs", recorder.Replace("true, false", "true, true")),
            ("C6 Android.Storage -> IRepairSession.MergeAsync", "Android.Storage", "ObservationRecorder.cs", recorder.Replace("Task Record", "Task Other")),
            ("C6 Android.Storage -> IRepairSession.AddRemoteAsync", "Android.Storage", "ObservationRecorder.cs", "class P { void Record(SyncShark.Core.Store.IRepairSession listing) => listing.AddRemoteAsync([],default); }"),
            ("C6 Android.Storage -> IObservedStore.ApplyRemoteAsync", "Android.Storage", "ObservationRecorder.cs", "class P { void M(SyncShark.Core.Store.IObservedStore store) => store.ApplyRemoteAsync(string.Empty,[],null,default); }"),
            ("C6 Android.Storage -> DownloadNote.Clear", "Android.Storage", "SelectedFiles.cs", "class P { void M() => SyncShark.Core.Act.DownloadNote.Clear(string.Empty,null); }"),
            ("C6 Android.Screens -> IObservedStore", "Android.Screens", "Probe.cs", "class P { SyncShark.Core.Store.IObservedStore? store; }"),
            ("C1", "Contracts", "Namespace.cs", "namespace Massdex.Probe { class A {} } class P { Massdex.Probe.A? field; }"),
            ("C2", "Repair", "DecideCall.cs", "class P { void M() => SyncShark.Core.Decide.Decider.For(null!); }"),
            ("C3 file write", "Host", "HostServer.cs", "class P { void M(string file) => File.Delete(file); }"),
            ("C3 file write", "Shared", "ReleaseUpdates.cs", "class P { object DownloadAndLaunchAsync(string path) => new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.None); }"),
            ("C3 file write", "Shared", "LogRetention.cs", "class P { void ExportToAsync(string file) => File.Delete(file); }"),
            ("C3 file write", "Shared", "LogRetention.cs", "class P { void Prune(string file) { void Inner() => File.Delete(file); Inner(); } }"),
            (null, "Shared", "LogRetention.cs", retention),
            ("C3 file write", "Shared", "LogRetention.cs", retention.Replace("File.Delete(folder);", "Prune(folder); static void Prune(string file) => File.Delete(file);")),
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
            ("C5 observer -> OpenRepairAsync", "LocalFeed", "PageObserver.cs", "using SyncShark.Core.Contracts; class P { void Other(SyncShark.Core.Store.IObservedStore store) => store.OpenRepairAsync(string.Empty,false,PathNames.Key(string.Empty),default); }"),
            ("C5 observer -> OpenRepairAsync", "LocalFeed", "PageObserver.cs", "class P { void WalkFolders(SyncShark.Core.Store.IObservedStore store) => store.OpenRepairAsync(string.Empty,false,null,default); }"),
            ("C5 observer -> OpenRepairAsync", "LocalFeed", "PageObserver.cs", "using SyncShark.Core.Contracts; class P { void WalkFolders(SyncShark.Core.Store.IObservedStore store) => store.OpenRepairAsync(string.Empty,true,PathNames.Key(string.Empty),default); }"),
            ("C6 LocalFeed -> IRepairSession.AddRemoteAsync", "LocalFeed", "PageObserver.cs", "class P { void WalkFolders(SyncShark.Core.Store.IRepairSession listing) => listing.AddRemoteAsync([],default); }"),
            ("C6 LocalFeed -> IRepairSession.AddDeletedNamesAsync", "LocalFeed", "PageObserver.cs", "class P { void WalkFolders(SyncShark.Core.Store.IRepairSession listing) => listing.AddDeletedNamesAsync([],default); }"),
            ("C6 LocalFeed -> IRepairSession.MergeAsync", "LocalFeed", "PageObserver.cs", "class P { void WalkFolders(SyncShark.Core.Store.IRepairSession listing) => listing.MergeAsync(true,true,default); }"),
            ("C6 reader -> ForObserver", "Host", "Commands.cs", "class P { object M(SyncShark.Core.Contracts.IRemoteReader reader) => reader.ForObserver(); }"),
            ("C6 Shared -> LocalStat.Read", "Shared", "LogFiles.cs", "class P { object? M() => SyncShark.Core.LocalFeed.LocalStat.Read(string.Empty); }"),
            ("C6", "Decide", "FeedType.cs", "class P { object M() => typeof(SyncShark.Core.LocalFeed.VolumeFeed); }")];
        Provider(compilation, faults);
        ModuleEdges.Probe(faults);
        foreach (var (rule, module, file, code) in cases)
        {
            var path = file switch
            {
                "ReleaseUpdates.cs" => Path.Combine(CoreLayoutChecks.Arguments.Root, "core", "SyncShark.Cli", "Shared", "Update", file),
                "LogRetention.cs" => Path.Combine(CoreLayoutChecks.Arguments.Root, "core", "SyncShark.Cli", "Shared", file),
                _ => file
            };
            var tree = CSharpSyntaxTree.ParseText(code, path: path); var model = compilation.AddSyntaxTrees(tree).GetSemanticModel(tree);
            if (model.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error)) faults.Add($"Invalid {rule} fixture: {code}");
            var found = LayoutRules.Violations(model, module, file);
            if (rule == null ? found.Any() : !found.Any(f => f.StartsWith(rule, StringComparison.Ordinal))) faults.Add($"{(rule == null ? "Refused" : "Undetected")} {rule} fixture: {code}");
        }
    }

    /// <summary>Runs a check on a small Android app on disk: a screen with the forbidden source and a storage file with the allowed one. Only the first may be a fault, and nothing may be read when an input is missing.</summary>
    internal static void Android(Func<string, CSharpCompilation, SyntaxTree[], IEnumerable<string>> rules, string rule, string forbidden, string allowed, List<string> faults)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var app = AndroidSource.Folder(root.FullName);
            string screen = Path.Combine("Screens", "Probe.cs"), storage = Path.Combine("Storage", "Probe.cs"), arguments = Path.Combine(root.FullName, "compiler.txt");
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(app, "Screens")).FullName, "Probe.cs"), forbidden);
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(app, "Storage")).FullName, "Probe.cs"), allowed);
            string[] given = ["/target:library", "/nostdlib", .. CoreLayoutChecks.References().OfType<PortableExecutableReference>().Select(r => "/reference:" + r.FilePath), screen, storage];
            File.WriteAllLines(arguments, given);
            var found = AndroidSource.Faults(rule, root.FullName, arguments, rules).ToArray();
            if (found is not [var fault] || !fault.Contains("Screens", StringComparison.Ordinal) || !fault.Contains(rule, StringComparison.Ordinal))
                faults.Add($"Android probe for {rule}: {string.Join("; ", found)}");

            // Without the last own source, and with a source and a reference that do not exist: the refusal has to name all three.
            File.WriteAllLines(arguments, [.. given[..^1], "Absent.cs", "/reference:Absent.dll"]);
            try { AndroidSource.Faults(rule, root.FullName, arguments, rules); faults.Add("Android was read without all its inputs"); }
            catch (InvalidDataException error) when (new[] { storage, "Absent.cs", "Absent.dll" }.All(part => error.Message.Contains(part, StringComparison.OrdinalIgnoreCase))) { }
        }
        finally { root.Delete(recursive: true); }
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
