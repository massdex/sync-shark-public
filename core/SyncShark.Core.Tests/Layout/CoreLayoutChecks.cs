using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace SyncShark.Core.Tests.Layout;

/// <summary>Checks core project references, module ownership.</summary>
internal static partial class CoreLayoutChecks
{
    internal static CheckArguments Arguments { get; } = CheckArguments.Parse(Environment.GetCommandLineArgs()[1..]);

    internal static IEnumerable<MetadataReference> References() => ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
        .Where(p => !Path.GetFileName(p).StartsWith("SyncShark", StringComparison.OrdinalIgnoreCase) && Path.GetFileName(p) != "Sync Shark.dll")
        .Append(typeof(Microsoft.Data.Sqlite.SqliteConnection).Assembly.Location).Append(typeof(SQLitePCL.raw).Assembly.Location)
        .Distinct(StringComparer.OrdinalIgnoreCase).Select(p => MetadataReference.CreateFromFile(p));

    public static Task Run()
    {
        var core = Path.Combine(Arguments.Root, "core");
        var projects = Directory.GetDirectories(core).SelectMany(dir => Directory.GetFiles(dir, "*.csproj")).ToArray();
        var faults = new List<string>();
        if (projects.Length == 0 || Inside(core, Path.Combine(core, "..", "outside.csproj"))) faults.Add("C1 project boundary");
        var cli = Path.Combine(core, "SyncShark.Cli");
        var rejected = new List<string>();
        if (LinkedSources(core, cli, "../../Installer/SyncSharkSetup.cs", rejected).Any() || rejected.Count == 0)
            faults.Add("C1 installer source boundary");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var libraries = References().ToArray();
        foreach (var project in projects)
        {
            var folder = Path.GetDirectoryName(project)!;
            var xml = XDocument.Load(project);
            string[] Includes(string tag) => xml.Descendants(tag).Attributes("Include").SelectMany(x => x.Value.Split(';')).ToArray();
            var refs = Includes("ProjectReference").Select(p => Path.GetFullPath(p, folder)).ToArray();
            foreach (var path in refs.Where(p => !Inside(core, p))) faults.Add($"C1 {project}: {path}");
            var linked = Includes("Compile").SelectMany(pattern => LinkedSources(core, folder, pattern, faults)).ToArray();
            if (folder == cli && !xml.Descendants("EmbeddedResource").Any(x =>
                (string?)x.Attribute("Include") == "../../Installer/setup-strings.xml" && (string?)x.Attribute("LogicalName") == "setup-strings.xml"))
                faults.Add("C1 CLI setup messages");
            if (folder == Path.Combine(core, "SyncShark.Host") && xml.Descendants("Compile").Any(x =>
                (string?)x.Attribute("Remove") == "../SyncShark.Cli/Shared/Update/**/*.cs" && !x.AncestorsAndSelf().Attributes("Condition").Any()))
                linked = linked.Where(path => !Inside(Path.Combine(cli, "Shared", "Update"), path)).ToArray();
            // Test projects and the case exporter (which reads the real planner and decider to write shared vectors) are not production modules.
            if (project.EndsWith(".Tests.csproj", StringComparison.Ordinal) || project.EndsWith("SyncShark.Cases.Export.csproj", StringComparison.Ordinal)) continue;
            var trees = LiteralsChecks.Files(folder).Concat(linked).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), LiteralsChecks.WindowsSource, path: f)).ToArray();
            var imports = new[] { "System", "System.IO", "System.Collections.Generic", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks" }.Concat(Includes("Using"));
            var usings = CSharpSyntaxTree.ParseText(string.Join("\n", imports.Select(n => $"global using {n};")));
            var references = libraries.Concat(refs.Where(p => Inside(core, p)).Select(p => MetadataReference.CreateFromFile(Path.Combine(AppContext.BaseDirectory, AssemblyName(p) + ".dll"))));
            var external = Path.Combine(AppContext.BaseDirectory,"layout-refs",AssemblyName(project));
            if (Directory.Exists(external)) references = references.Concat(Directory.GetFiles(external,"*.dll").Select(p => MetadataReference.CreateFromFile(p)));
            var compilation = CSharpCompilation.Create(AssemblyName(project), trees.Append(usings), references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, nullableContextOptions: NullableContextOptions.Enable));
            var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            faults.AddRange(errors.Select(d => d.ToString()));
            foreach (var tree in trees) faults.AddRange(Scan(compilation, tree, core, folder, seen));
            if (folder == cli) InstallerProbes(compilation, core, cli, faults);
            if (Path.GetFileNameWithoutExtension(project) == "SyncShark.Core") Probes(compilation, faults);
        }
        Check.Require(faults.Count == 0, string.Join(Environment.NewLine, faults));
        return Task.CompletedTask;
    }

    private const string SetupFiles = "../../Installer/SetupFileSystem.cs";
    private const string SetupMessages = "../../Installer/SetupMessages.cs";

    private static IEnumerable<string> Scan(CSharpCompilation compilation, SyntaxTree tree, string core, string folder, HashSet<string> seen)
    {
        var installer = !Inside(core, tree.FilePath);
        if (installer && !InstallerLink(core, folder, Path.GetRelativePath(folder, tree.FilePath).Replace('\\', '/'))) return [];
        if (!seen.Add(tree.FilePath)) return [];
        var parts = Path.GetRelativePath(core, tree.FilePath).Replace('\\', '/').Split('/');
        var module = installer ? "Installer" : parts[0] switch { "SyncShark.Core" => parts[^1] == "Repair.cs" ? "Repair" : parts[1], "SyncShark.Cli" when parts[1] == "Shared" => "Shared", _ => parts[0].Split('.')[^1] };
        return Violations(compilation.GetSemanticModel(tree), module, parts[^1], installer).Select(fault => $"{tree.FilePath}: {fault}");
    }

    private static void InstallerProbes(CSharpCompilation compilation, string core, string cli, List<string> faults)
    {
        // Mutate only the linked syntax trees, never the installer files or the file system.
        foreach (var (link, owner, rule) in new[] { (SetupMessages, "Text", "C3 file write"),
            (SetupFiles, "OpenResourceWriter", "C3 file write"), (SetupFiles, "Rename", "C3 native arguments") })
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
            if (!Scan(candidate, probe, core, cli, new(StringComparer.OrdinalIgnoreCase)).Any(f => f.StartsWith($"{path}: {rule}", StringComparison.Ordinal)))
                faults.Add($"Undetected {rule} in {path}: {owner}");
        }
    }

    private static bool InstallerLink(string core, string folder, string pattern) =>
        folder == Path.Combine(core, "SyncShark.Cli") && pattern is SetupFiles or SetupMessages;

    private static IEnumerable<string> LinkedSources(string core, string folder, string pattern, List<string> faults)
    {
        const string recursive = "/**/*.cs";
        pattern = pattern.Replace(Path.DirectorySeparatorChar, '/');
        var glob = pattern.EndsWith(recursive, StringComparison.Ordinal);
        var path = Path.GetFullPath(glob ? pattern[..^recursive.Length] : pattern, folder);
        if (InstallerLink(core, folder, pattern)) return [path];
        if (!Inside(core, path)) { faults.Add($"C1 linked source {pattern}"); return []; }
        if (glob) return LiteralsChecks.Files(path);
        return Path.GetFileName(path).Contains('*') ? Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path)) : [path];
    }

    private static string AssemblyName(string project) => XDocument.Load(project).Descendants("AssemblyName").Select(x => x.Value).FirstOrDefault() ?? Path.GetFileNameWithoutExtension(project);
    private static bool Inside(string root, string path) => !Path.IsPathRooted(Path.GetRelativePath(root, path)) && Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar)[0] != "..";

    private static string Module(INamedTypeSymbol type) => type.ContainingNamespace.ToDisplayString() switch
    {
        "SyncShark.Core.Loop" when type.Name is "Repair" or "RepairResult" => "Repair",
        "SyncShark.Cli.Shared" or "SyncShark.Cli.Shared.Api" => "Shared",
        "SyncShark.Host.Presentation" => "Host",
        var ns when ns.StartsWith("SyncShark.", StringComparison.Ordinal) => ns.Split('.')[^1],
        _ => ""
    };

    private static IEnumerable<string> Violations(SemanticModel model, string module, string file, bool installer = false)
    {
        var setup = installer && file == Path.GetFileName(SetupFiles);
        var updater = module == "Shared" && Path.GetRelativePath(Arguments.Root, model.SyntaxTree.FilePath).Replace('\\', '/') ==
            "core/SyncShark.Cli/Shared/Update/ReleaseUpdates.cs";
        foreach (var node in model.SyntaxTree.GetRoot().DescendantNodes())
        {
            if (node is MethodDeclarationSyntax decl && model.GetDeclaredSymbol(decl) is IMethodSymbol method && method.GetDllImportData() is {} import &&
                (module == "Contracts" || (IsCloudImport(method, import) && !(module == "LocalFeed" && file == "CloudFiles.cs" && method.ContainingType.Name == "CloudFiles" && CloudEntry(Entry(method, import)) != "")) || WriteEntry(Entry(method, import)) && (module != "Act" || file != "NativeWrites.cs") &&
                !(module == "Store" && file == "SettingsFile.cs" && method.ContainingType.Name == "SettingsFile" && method.DeclaredAccessibility == Accessibility.Private && Entry(method, import) == "MoveFileExW") &&
                !(setup && InstallerImport(method, import)))) yield return "C3 native declaration";
            if (node is InvocationExpressionSyntax call && model.GetOperation(call) is IInvocationOperation invoke && !SafeNative(model, invoke, file, installer)) yield return "C3 native arguments";
            if (node is not (SimpleNameSyntax or BaseObjectCreationExpressionSyntax)) continue;
            var symbol = model.GetSymbolInfo(node).Symbol;
            if (symbol is null) continue;
            var ns = (symbol as INamespaceSymbol ?? symbol.ContainingNamespace)?.ToDisplayString() ?? "";
            if (!installer && (ns == "Massdex" || ns.StartsWith("Massdex.", StringComparison.Ordinal))) yield return "C1 old namespace";
            if (ns == "Microsoft.Data.Sqlite" && module is not ("Store" or "Import")) yield return "C3 SQLite outside Store/Import";
            var type = symbol as INamedTypeSymbol ?? (symbol is IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol ? symbol.ContainingType : null);
            if (type is null) continue;
            var target = Module(type); var name = symbol.Name; var member = symbol is not INamedTypeSymbol;
            // Inactive until the Windows SDK target supplies the WinRT symbols to this compilation.
            if (type.Name == "StorageProviderSyncRootManager" && ns == "Windows.Storage.Provider" && member && !(module == "LocalFeed" && file == "CloudFiles.cs")) yield return "C3 sync root declaration owner";
            if (target == "LocalFeed" && type.Name == "CloudFiles" && member && module == "LocalFeed" && file != "CloudFiles.cs" && !CloudAccess(module, name)) yield return $"C3 {module} -> CloudFiles.{name}";
            var mayWrite = module == "Act" || module == "Dropbox" && file is "Connections.cs" or "CredentialStore.cs" || module == "Shared" && file == "LogFiles.cs" || module == "Host" && file == "ImportStep.cs"
                || module == "Store" && file == "SettingsFile.cs";
            if (!mayWrite && symbol is IPropertySymbol { SetMethod: not null } && type.ContainingNamespace.ToDisplayString() == "System.IO" && type.Name is "FileSystemInfo" or "FileInfo" or "DirectoryInfo" && node.Ancestors().OfType<AssignmentExpressionSyntax>().Any(assign => assign.Left == node || assign.Left is MemberAccessExpressionSyntax access && access.Name == node)) yield return $"C3 file property {name}";
            if (symbol is IMethodSymbol m)
            {
                if ((type.Name is "Decider" or "Actor") && target != module && module != "Loop") yield return "C2 entry point";
                if (type.Name == "RecycleBin" && name == "TrimAsync" && !(module == "Act" && file == "LocalWrites.cs")) yield return "C2 recycle trim";
                if (type.Name == "IRemoteWriter" && module != "Act") yield return "C3 remote write";
                if (type.Name == "IBaseStore" && module != "Act" && !(module == "Import" && name == "ImportAsync")) yield return "C4 base write";
                var updateWrite = module == "Shared" && (type.Name, name) is ("SetupFileSystem", "Delete") or
                    ("ReleaseUpdates", "CreateDirectory") or ("FileSystemAclExtensions", "SetAccessControl");
                var setupWrite = installer && type.ToDisplayString() == "SetupFileSystem" &&
                    name is "MarkDeleted" or "Delete" or "DeleteIfEmpty" or "Rename" or "OpenResourceWriter";
                if (installer && m.GetDllImportData() is {} native && InstallerEntry(Entry(m, native)) && node.Parent is not InvocationExpressionSyntax)
                    yield return "C3 native arguments"; // A method group would escape the checked call site.
                if (!mayWrite && (setupWrite || updateWrite || FileWrite(model, node, m)) && !DriveWrite(module,file,m))
                {
                    if (module == "Host" && file == "Host.cs" && node.Parent?.Parent is InvocationExpressionSyntax callSite &&
                        callSite.ToString() == "Directory.CreateDirectory(Path.GetDirectoryName(database)!)") continue;
                    var owner = node.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText;
                    var effect = node is BaseObjectCreationExpressionSyntax ? node : node.FirstAncestorOrSelf<InvocationExpressionSyntax>();
                    if (setup && effect is not null && InstallerWrite(model, effect, m)) continue;
                    if (updater && (owner, effect?.ToString()) is
                        ("DownloadAndLaunchAsync", "new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)" or
                            "new FileStream(folder+\".complete\",FileMode.CreateNew,FileAccess.Write,FileShare.None)" or "CreateDirectory(folder,0)") or
                        ("DeleteAttemptEntry", "entry.Delete()") or ("CleanCompleted", "exe.Delete()" or "dir.Delete()" or "record.Delete()") or
                        ("SealLaunchDirectory", "new DirectoryInfo(folder).SetAccessControl(security)")) continue;
                    yield return $"C3 file write {m}";
                }
            }
            if (module is "LocalFeed" or "RemoteFeed" or "Repair" && member && (target is "Decide" or "Act" || type.Name is "IBaseStore" or "IRemoteWriter" or "IPairStore" || type.Name == "IObservedStore" && !Observed(module, name))) yield return $"C5 observer -> {name}";
            if (target == "Dropbox" && type.Name == "DropboxApi" && member && module != "Dropbox" &&
                !(module == "Host" && file == "Commands.cs" && name is ".ctor" or "CreateAccountScope" or "WithBearer" or "SendAsync"))
                yield return $"C3 Dropbox request outside adapter: {name}";
            if (target == "Contracts" && type.Name == "IRemoteReader" && member && !Reader(module, name)) yield return $"C6 reader -> {name}";
            if (target != "" && module != target && !Allowed(module, target, type.Name, name, member, file, node)) yield return $"C6 {module} -> {type.Name}.{name}";
        }
    }

    private static bool Reader(string module, string name) => module switch
    {
        "Act" => name is "RootIdAsync" or "ReadOneAsync" or "Clock" or "DownloadAsync" or "LastDeletionAsync" or "NewHash" or "ChildrenAsync" or "WithTransferAsync", "Repair" => name is "ListAsync" or "ReadOneAsync" or "RootIdAsync", "Host" => name is "RootIdAsync" or "ChildrenAsync",
        "RemoteFeed" => name is "RootIdAsync" or "ContinueAsync" or "WaitForChangeAsync", "Loop" => name is "Clock" or "RootIdAsync" or "ContinueAsync", _ => module is "Dropbox" or "Contracts"
    };
    private static bool Observed(string module, string name) => name switch
    {
        "RecoveryAsync" => module == "Act",
        "ApplyRemoteAsync" => module == "RemoteFeed", "ApplyLocalAsync" => module == "LocalFeed",
        "ForgetLocalCursorAsync" or "PinnedAncestorAsync" => module == "Loop", "OnlineOnlyListAsync" => module == "Host",
        "OpenRepairAsync" => module == "Repair", _ => true
    };

    private static bool Allowed(string from, string to, string type, string name, bool member, string file, SyntaxNode? site = null)
    {
        if (from == "Act" && to == "LocalFeed" && file == "RecycleBin.cs")
        {
            if (type == "IdentityPaths") return !member || name == "FinalPath";
            if (type == "DirectoryIdentity") return !member || name == "VolumeSerialNumber";
        }
        if (to == "Contracts" || DriveEdge(from,to,type,name,member,file)) return true;
        if(to=="LocalFeed" && type=="LocalChildren")return (!member || name=="In") && (from=="Act" && file=="SelectedFiles.cs" || from=="Host" && file=="PairChildren.cs");
        if(to=="Act" && type=="AccountActions")return (from=="Loop" && file=="PairLoop.cs" && (!member || name==".ctor")) || (from=="Host" && file.StartsWith("HostApi.Files",StringComparison.Ordinal) && (!member || file=="HostApi.Files.Dropbox.cs" && name=="RouteFiles" || name is "Files" or "Stat" or "Root" or "Delete" or "Preview" or "Download" or "Upload"));
        if (to == "LocalFeed" && type == "ReadOplock")
        {
            // Act receives the native proof; only the source factory may hand it to the read stream.
            if (from != "Act" || site?.FirstAncestorOrSelf<TypeDeclarationSyntax>()?.Identifier.ValueText + ".cs" != file) return false;
            var owner = site?.FirstAncestorOrSelf<MemberDeclarationSyntax>();
            return (file, owner) switch {
                ("LocalWrites.cs", MethodDeclarationSyntax m) when m.Identifier.ValueText == "SourceFile" => member ? name is "Verify" or "Dispose" : site is IdentifierNameSyntax { IsVar: true },
                _ => false };
        }
        if (to == "LocalFeed" && type == "CloudFiles") return (from is "Host" or "Loop" or "Repair" or "Act") && (!member || CloudAccess(from, name));
        if (from == "Host" && file == "Render.cs" && to == "LocalFeed" && type == "LocalStat") return !member || name == "Read";
        if (to == "Store" && type == "IObservedStore") return (from is "Act" or "Loop" or "Repair" or "LocalFeed" or "RemoteFeed") && (!member || Observed(from, name)) || from == "Host" && (!member || file is ("Render.cs" or "HostApi.Pages.cs") && name is "SubtreeAsync" or "OnlineOnlyListAsync");
        return from switch
        {
            "Act" => to == "Store" && type is "IBaseStore" or "Recorded" or "RecordKind" || to == "LocalFeed" && type is "LocalStat" or "LocalWalk" or "WalkBatch" or "LocalNative" or "HeldInfo" || to == "LocalFeed" && (type == "DriveIdentity" && (!member || name == "ToExtendedWindowsPath") || file == "LocalWrites.cs" && (type, name) is ("DriveIdentity", "Open" or "Read") or ("DirectoryIdentity", "FileId" or "FileIdHigh" or "VolumeSerialNumber")),
            "Repair" => to == "Store" && type == "IRepairSession",
            "Loop" => to is "Repair" or "RemoteFeed" || to == "Decide" && type is "Decider" or "DecideInput" or "RenameChecks" || to == "Act" && type == "Actor" || to == "Store" && (type is "Db" or "IPairStore" or "DueBatch" or "MoveMatch" or "DirtyKey" or "RecordKind" || type == "IBaseStore" && !member),
            "Import" => to == "Store" && (type == "IBaseStore" && (!member || name == "ImportAsync") || type == "SqlKey" || type == "Sql" && (!member || name == "Get")),
            "Host" => to is "Dropbox" or "Import" or "Shared" || to == "Decide" && type == "RenameChecks" || to == "Loop" && type is "PairLoop" or "PairStatus" || to == "Act" && (type == "LocalWrites" && file == "Host.cs" && (!member || name == ".ctor") || type == "RecycleRefusal" && (!member || (file, name) is ("Commands.cs", "Delete") or ("Render.cs", "BoundHash") or ("HostApi.Pages.cs", "BoundHash")) || type == "StageSweep" && file == "Host.cs" && (!member || name == "RecycleAsync")) || to == "LocalFeed" && type == "VolumeFeed" || to == "Store" && (type == "Db" && (!member || name is "OpenAsync" or "DisposeAsync" or "Base" or "Pairs" or "Observed" or "FixWindowsNames" or "AppSettings" or "SetAppSettingsAsync" or "OpenExistingAsync" || name == "PruneRecoveryAsync" && file is "Host.cs" or "HostApi.cs") || type is "IPairStore" or "Notice"),
            "Cli" => to == "Shared", _ => false
        };
    }

    private static bool FileWrite(SemanticModel model, SyntaxNode node, IMethodSymbol m)
    {
        if (m.ContainingNamespace.ToDisplayString() != "System.IO") return false;
        var type = m.ContainingType.Name;
        if (type == "StreamWriter" && m.MethodKind == MethodKind.Constructor) return m.Parameters.FirstOrDefault()?.Type.SpecialType == SpecialType.System_String;
        if (type is "FileSystemInfo" or "DirectoryInfo" or "FileInfo" && m.Name != "Open")
            return m.Name is "Delete" or "MoveTo" or "CopyTo" or "Replace" or "Create" or "CreateSubdirectory" or "CreateText" or "OpenWrite" or "AppendText" or "Encrypt" or "Decrypt" or "CreateAsSymbolicLink";
        if (type is "Directory" or "File" && (m.Name.StartsWith("Set", StringComparison.Ordinal) || m.Name.StartsWith("WriteAll", StringComparison.Ordinal) || m.Name.StartsWith("Append", StringComparison.Ordinal) || m.Name is "Move" or "Delete" or "Create" or "CreateText" or "CreateDirectory" or "Copy" or "Replace" or "OpenWrite" or "CreateSymbolicLink")) return true;
        if (!(type is "File" or "FileInfo" && m.Name is "Open" or "OpenHandle" || type == "FileStream" && m.MethodKind == MethodKind.Constructor)) return false;
        var args = node is BaseObjectCreationExpressionSyntax ? (model.GetOperation(node) as IObjectCreationOperation)?.Arguments : (node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is {} call ? (model.GetOperation(call) as IInvocationOperation)?.Arguments : null);
        return args?.Any(a => a.Parameter?.Type.Name == "FileAccess" && a.Value.ConstantValue is { HasValue: true, Value: (int)FileAccess.Read }) != true;
    }

    private static string Entry(IMethodSymbol m, DllImportData data) => data.EntryPointName ?? m.Name;
    // Native entry names are also the edge vocabulary; Binding is the typed root-info read.
    private static string CloudEntry(string name) => name switch
    {
        "Register" or "Unregister" or "CfConnectSyncRoot" or "CfDisconnectSyncRoot" => "Host",
        "CfCreatePlaceholders" or "CfConvertToPlaceholder" or "CfUpdatePlaceholder" or "CfSetPinState" or "CfSetInSyncState" or "CfHydratePlaceholder" or "CfExecute" or "CfReportProviderProgress" => "Act",
        "CfGetSyncRootInfoByPath" or "Binding" => "Binding", "CfGetPlaceholderInfo" or "CfGetPlaceholderStateFromAttributeTag" or "IsInSync" => "Info", _ => ""
    };
    private static bool IsCloudImport(IMethodSymbol method, DllImportData data) =>
        string.Equals(Path.GetFileNameWithoutExtension(data.ModuleName), "cldapi", StringComparison.OrdinalIgnoreCase) || Entry(method, data).StartsWith("Cf", StringComparison.Ordinal);
    private static bool CloudAccess(string module, string name) => CloudEntry(name) switch
    {
        "Binding" => module is "Loop" or "Repair" or "LocalFeed" or "Host",
        "Info" => module is "LocalFeed" or "Act", "Host" => module == "Host", "Act" => module == "Act",
        _ => (module is "Act" or "LocalFeed") && (name is "TryParseIdentity" or "FormatIdentity")
    };
    private static bool WriteEntry(string name) => name is "SetFileInformationByHandle" or "NtSetInformationFile" or "CreateDirectoryW" or "MoveFileExW" or "DeleteFileW" or "RemoveDirectoryW" or "WriteFile" or "SetFileTime";

    private static bool InstallerWrite(SemanticModel model, SyntaxNode effect, IMethodSymbol method)
    {
        var owner = model.GetEnclosingSymbol(effect.SpanStart)?.ToDisplayString();
        return (owner, method.ToDisplayString()) switch
        {
            ("SetupFileSystem.OpenAncestry(string, bool)", "System.IO.Directory.CreateDirectory(string)") =>
                effect.Parent?.Parent is IfStatementSyntax guard && guard.Parent?.Parent is WhileStatementSyntax &&
                SyntaxFactory.AreEquivalent(guard, SyntaxFactory.ParseStatement("if (create && !Exists(folder)) Directory.CreateDirectory(folder);")),
            ("SetupFileSystem.OpenResourceWriter()", "System.IO.FileStream.FileStream(Microsoft.Win32.SafeHandles.SafeFileHandle, System.IO.FileAccess)") =>
                SyntaxFactory.AreEquivalent(effect, SyntaxFactory.ParseExpression("new FileStream(writer, FileAccess.Write)")) &&
                effect.Parent?.Parent is BlockSyntax { Statements: [var verify, ReturnStatementSyntax] } && SyntaxFactory.AreEquivalent(verify, SyntaxFactory.ParseStatement("Verify();")),
            ("SetupFileSystem.Delete()", "SetupFileSystem.MarkDeleted(bool)") =>
                effect.Parent?.Parent is BlockSyntax { Statements: [var mark, var dispose] } && mark == effect.Parent &&
                SyntaxFactory.AreEquivalent(effect, SyntaxFactory.ParseExpression("MarkDeleted(true)")) && SyntaxFactory.AreEquivalent(dispose, SyntaxFactory.ParseStatement("Dispose();")),
            ("SetupFileSystem.DeleteIfEmpty()", "SetupFileSystem.MarkDeleted(bool)") =>
                effect.Parent?.Parent is BlockSyntax { Statements: [var verify, var mark, ..] } && mark == effect.Parent &&
                SyntaxFactory.AreEquivalent(verify, SyntaxFactory.ParseStatement("Verify();")) && SyntaxFactory.AreEquivalent(effect, SyntaxFactory.ParseExpression("MarkDeleted(true)")) ||
                effect.Parent?.Parent is IfStatementSyntax restore && restore.Parent?.Parent is FinallyClauseSyntax &&
                SyntaxFactory.AreEquivalent(restore, SyntaxFactory.ParseStatement("if (!empty) MarkDeleted(false);")),
            _ => false
        };
    }

    private static bool InstallerEntry(string name) => WriteEntry(name) || name is "CreateFile" or "CreateFileW" or "ReOpenFile" or "DeviceIoControl";

    private static bool InstallerImport(IMethodSymbol method, DllImportData import) =>
        import.ModuleName == "kernel32.dll" && Entry(method, import) == method.Name && method.ContainingType.ToDisplayString() == "SetupFileSystem" &&
        method.DeclaredAccessibility == Accessibility.Private && method.ContainingType.GetMembers(method.Name).Length == 1 &&
        (method.Name is "CreateFile" or "ReOpenFile" or "DeviceIoControl" || method.Name == "SetFileInformationByHandle" &&
        method.ReturnType.SpecialType == SpecialType.System_Boolean && method.Parameters is [
            { RefKind: RefKind.None } file, { RefKind: RefKind.None, Type.SpecialType: SpecialType.System_Int32 },
            { RefKind: RefKind.None, Type.SpecialType: SpecialType.System_IntPtr }, { RefKind: RefKind.None, Type.SpecialType: SpecialType.System_UInt32 }] &&
        file.Type.ToDisplayString() == "Microsoft.Win32.SafeHandles.SafeFileHandle");

    private static bool InstallerOpen(SyntaxNode call)
    {
        // The claim alone may create; delete and write access come only from the constructor modes.
        if (call.Parent is not ConditionalExpressionSyntax { Parent: AssignmentExpressionSyntax assignment } ||
            assignment.Parent?.Parent is not BlockSyntax block) return false;
        var index = block.Statements.IndexOf((StatementSyntax)assignment.Parent);
        return block.Statements.Take(index).ToArray() is [.., var access, var delete, var write, var share] &&
            SyntaxFactory.AreEquivalent(access, SyntaxFactory.ParseStatement("uint access = ReadAttributes | GenericRead;")) &&
            SyntaxFactory.AreEquivalent(delete, SyntaxFactory.ParseStatement("if (mutable || junction || writable) access |= DeleteAccess;")) &&
            SyntaxFactory.AreEquivalent(write, SyntaxFactory.ParseStatement("if (writable) access |= GenericWrite;")) &&
            SyntaxFactory.AreEquivalent(share, SyntaxFactory.ParseStatement("uint share = isDirectory && !junction ? 3U : 1U;")) &&
            SyntaxFactory.AreEquivalent(assignment, SyntaxFactory.ParseExpression("handle = created == null ? " +
                "CreateFile(Path, access, claim ? 0U : share, IntPtr.Zero, claim ? 4U : 3U, OpenReparsePoint | BackupSemantics, IntPtr.Zero) : " +
                "ReOpenFile(created.SafeFileHandle, access, (uint)(FileShare.Read | FileShare.Write), OpenReparsePoint)"));
    }

    private static bool SafeNative(SemanticModel model, IInvocationOperation call, string file, bool installer)
    {
        var m = call.TargetMethod; var data = m.GetDllImportData();
        var name = data is null ? m.ContainingType.Name + "." + m.Name : Entry(m, data);
        if (file == "NativeWrites.cs" && m.ContainingType.Name == "NativeWrites") return true;
        bool At(int index, Func<uint, bool> accepts) => call.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == index) is {} arg && Leaves(arg.Value, accepts, new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default));
        bool Leaves(IOperation value, Func<uint, bool> accepts, HashSet<ILocalSymbol> visited)
        {
            if (value.ConstantValue is { HasValue: true, Value: {} v }) return accepts(unchecked((uint)Convert.ToInt64(v)));
            if (value is IConversionOperation conv) return Leaves(conv.Operand, accepts, visited);
            if (value is IConditionalOperation cond && cond.WhenFalse is {} other) return Leaves(cond.WhenTrue, accepts, visited) && Leaves(other, accepts, visited);
            if (value is IBinaryOperation { OperatorKind: BinaryOperatorKind.Or } op) return Leaves(op.LeftOperand, accepts, visited) && Leaves(op.RightOperand, accepts, visited);
            if (value is IParameterReferenceOperation par) return par.Parameter.ContainingSymbol is IMethodSymbol owner && (owner.ContainingType.Name, owner.Name, par.Parameter.Ordinal) is ("JournalDevice", "TryDeviceIoControlPage", 1) or ("LocalNative", "Open", 1);
            if (value is ILocalReferenceOperation local && visited.Add(local.Local) && local.Local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: {} init } && model.GetOperation(init) is {} initial)
            {
                var ok = Leaves(initial, accepts, visited); visited.Remove(local.Local); return ok;
            }
            return false;
        }
        bool Access(uint n) => (n & ~0x801000A1u) == 0;
        bool Control(uint n) => n is 0x000900f4 or 0x000900bb or 0x000903ab ||
            n == 0x00090240 && file == "ReadOplock.cs" && m.Name == "DeviceIoControlOverlapped" && m.ContainingType.ToDisplayString() == "SyncShark.Core.LocalFeed.LocalNative" &&
            model.GetEnclosingSymbol(call.Syntax.SpanStart) is IMethodSymbol { MethodKind: MethodKind.Constructor } owner && owner.ContainingType.ToDisplayString() == "SyncShark.Core.LocalFeed.ReadOplock";
        if (installer && data != null && InstallerEntry(name))
        {
            if (file != Path.GetFileName(SetupFiles) || !InstallerImport(m, data)) return false;
            if (model.GetEnclosingSymbol(call.Syntax.SpanStart) is not IMethodSymbol site ||
                site.MethodKind != MethodKind.Constructor && call.Arguments is not [{ Value: IFieldReferenceOperation { Field.Name: "handle", Instance: IInstanceReferenceOperation } }, ..]) return false;
            // Windows SDK: FILE_FLAG_OPEN_REPARSE_POINT with optional BACKUP_SEMANTICS, FSCTL_GET_REPARSE_POINT and FILE_INFO_BY_HANDLE_CLASS.
            bool Matches(string expression) => SyntaxFactory.AreEquivalent(call.Syntax, SyntaxFactory.ParseExpression(expression));
            return (site.ToDisplayString(), name) switch
            {
                ("SetupFileSystem.SetupFileSystem(string, bool, bool, bool, bool, bool, System.IO.FileStream)", "CreateFile" or "ReOpenFile") =>
                    InstallerOpen(call.Syntax) && (name == "CreateFile" ? At(5, n => n == 0x02200000) : At(3, n => n == 0x00200000)),
                ("SetupFileSystem.OpenResourceWriter()", "ReOpenFile") => At(1, n => n == 0x40000000) && At(3, n => n == 0x00200000) &&
                    Matches("ReOpenFile(handle, GenericWrite, (uint)FileShare.Read, OpenReparsePoint)") &&
                    call.Syntax.Parent?.Parent is VariableDeclaratorSyntax { Identifier.ValueText: "writer" },
                ("SetupFileSystem.ReadJunction()", "DeviceIoControl") => At(1, n => n == 0x000900A8) &&
                    Matches("DeviceIoControl(handle, GetReparsePoint, null, 0, buffer, buffer.Length, out count, IntPtr.Zero)"),
                ("SetupFileSystem.Rename(string)", "SetFileInformationByHandle") => At(1, n => n == 3) &&
                    Matches("SetFileInformationByHandle(handle, FileRenameInfo, buffer, (uint)bufferSize)") &&
                    call.Syntax.Parent?.Parent is IfStatementSyntax { Parent: BlockSyntax { Statements: [.., var rename, _, var verify] } } check &&
                    check == rename && SyntaxFactory.AreEquivalent(verify, SyntaxFactory.ParseStatement("Verify();")),
                ("SetupFileSystem.MarkDeleted(bool)", "SetFileInformationByHandle") => At(1, n => n == 4) &&
                    Matches("SetFileInformationByHandle(handle, FileDispositionInfo, buffer, sizeof(int))") &&
                    call.Syntax.Parent?.Parent is IfStatementSyntax { Parent: BlockSyntax { Statements: [var flag, var mark] } } disposition &&
                    disposition == mark && SyntaxFactory.AreEquivalent(flag, SyntaxFactory.ParseStatement("Marshal.WriteInt32(buffer, delete ? 1 : 0);")),
                _ => false
            };
        }
        return name switch
        {
            "CreateFile" or "CreateFileW" => At(1, Access) && At(4, n => n == 3) && At(5, n => (n & 0x04000000) == 0),
            "NtOpenFile" => At(1, Access) && At(5, n => (n & 0x1000) == 0),
            "OpenFileById" => At(2, Access) && At(5, n => (n & 0x04000000) == 0),
            "LocalNative.Open" => At(1, Access), "DeviceIoControl" or "JournalDevice.TryDeviceIoControlPage" => At(1, Control), _ => true
        };
    }

    private static void Probes(CSharpCompilation compilation, List<string> faults)
    {
        (string Rule, string Module, string File, string Source)[] cases = [
            ("C1", "Contracts", "Namespace.cs", "namespace Massdex.Probe { class A {} } class P { Massdex.Probe.A? field; }"),
            ("C2", "Repair", "DecideCall.cs", "class P { void M() => SyncShark.Core.Decide.Decider.For(null!); }"),
            ("C3 file write", "Host", "HostNames.cs", "class P { void M(string file) => File.Delete(file); }"),
            ("C3 file write", "Shared", "ReleaseUpdates.cs", "class P { object DownloadAndLaunchAsync(string path) => new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.None); }"),
            ("C3", "LocalFeed", "DeleteFile.cs", "class P { void M() => System.IO.File.Delete(string.Empty); }"),
            ("C3 file write", "DriveMount", "DriveNode.cs", "class P { object M(string path) => System.IO.File.Open(path, System.IO.FileMode.Create); }"),
            ("C3", "LocalFeed", "DeleteInfo.cs", "class P { void M(System.IO.FileInfo info) => info.Delete(); }"),
            ("C3", "LocalFeed", "Attributes.cs", "class P { void M() => System.IO.File.SetAttributes(string.Empty, default); }"),
            ("C3", "LocalFeed", "Writer.cs", "class P { object M() => new System.IO.StreamWriter(string.Empty); }"),
            ("C3", "LocalFeed", "Handle.cs", "class P { object M() => System.IO.File.OpenHandle(string.Empty, System.IO.FileMode.Open, System.IO.FileAccess.Write); }"),
            ("C3", "LocalFeed", "NativeOpen.cs", "class P { void M() => SyncShark.Core.LocalFeed.LocalNative.Open(string.Empty, 0x00010000, default); }"),
            ("C3", "LocalFeed", "NativeWrite.cs", "class P { [System.Runtime.InteropServices.DllImport(\"probe\", EntryPoint=\"SetFileInformationByHandle\")] static extern void Probe(); }"),
            ("C3", "LocalFeed", "DeviceControl.cs", "class P { void M() => SyncShark.Core.LocalFeed.JournalDevice.TryDeviceIoControlPage(null!,0x000900ef,[],[],out _,out _,default); }"),
            ("C3 native arguments", "LocalFeed", "ReadOplock.cs", "class P { void M() => SyncShark.Core.LocalFeed.LocalNative.DeviceIoControlOverlapped(null!,0x00090240,0,0,0,0,out _,0); }"),
            ("C6 Act -> ReadOplock..ctor", "Act", "LocalReadStream.cs", "class LocalReadStream { object Checked() => new SyncShark.Core.LocalFeed.ReadOplock(null!,null!); }"),
            ("C6 Act -> ReadOplock.Verify", "Act", "Other.cs", "class Other { void M(SyncShark.Core.LocalFeed.ReadOplock proof) => proof.Verify(); }"),
            ("C3", "Host", "HostPin.cs", "class P { [System.Runtime.InteropServices.DllImport(\"cldapi.dll\", EntryPoint=\"CfSetPinState\")] static extern int Pin(); }"),
            ("C3 native declaration", "LocalFeed", "CloudFiles.cs", "class CloudFiles { [System.Runtime.InteropServices.DllImport(\"cldapi.dll\")] static extern int CfRevertPlaceholder(); }"),
            ("C3 LocalFeed -> CloudFiles.CfSetPinState", "LocalFeed", "Placeholders.cs", "namespace SyncShark.Probe.LocalFeed { static class CloudFiles { internal static void CfSetPinState() {} } class P { void M() => CloudFiles.CfSetPinState(); } }"),
            ("C3 Dropbox request", "Host", "Commands.cs", "namespace SyncShark.Dropbox { class DropboxApi { public void WriteAsync() {} } } class P { void M(SyncShark.Dropbox.DropboxApi api) => api.WriteAsync(); }"),
            ("C4", "LocalFeed", "BaseWrite.cs", "class P { void M(SyncShark.Core.Store.IBaseStore db) => db.RecordAsync(string.Empty,[],default); }"),
            ("C5", "RemoteFeed", "Due.cs", "class P { void M(SyncShark.Core.Store.IObservedStore db) => db.ForgetLocalCursorAsync(string.Empty,default); }"),
            ("C6", "Decide", "FeedType.cs", "class P { object M() => typeof(SyncShark.Core.LocalFeed.VolumeFeed); }")];
        if (!CloudAccess("Act", "CfExecute") || CloudAccess("Host", "CfExecute") || CloudAccess("LocalFeed", "CfHydratePlaceholder") ||
            !CloudAccess("Host", "Register") || CloudAccess("Act", "Register") || !CloudAccess("Loop", "Binding") || !CloudAccess("Repair", "Binding") ||
            !Reader("Act", "ReadOneAsync") || Reader("Host", "ReadOneAsync") || !Reader("Host", "ChildrenAsync") || !Observed("Loop", "ForgetLocalCursorAsync") || Observed("Repair", "PinnedAncestorAsync") ||
            !Allowed("Host", "Store", "IObservedStore", "OnlineOnlyListAsync", true, "Render.cs") || Observed("LocalFeed", "OnlineOnlyListAsync") ||
            Allowed("Host", "LocalFeed", "LocalWalk", "WalkAsync", true, "Render.cs") || !Allowed("Host", "LocalFeed", "LocalStat", "Read", true, "Render.cs") ||
            Allowed("Host", "LocalFeed", "LocalStat", "Write", true, "Render.cs")) faults.Add("Online-only module boundaries");
        if (Allowed("Host", "LocalFeed", "LocalChildren", "In", true, "Host.Children.cs")) faults.Add("Pair children ownership");
        if (Allowed("Host","Act","AccountActions","RouteFiles",true,"HostApi.Files.cs") ||
            !Allowed("Host","Act","AccountActions","RouteFiles",true,"HostApi.Files.Dropbox.cs")) faults.Add("Dropbox route file ownership");
        if (DriveEdge("DriveMount","Store","Db","OpenAsync",true,"DriveClient.cs") ||
            DriveEdge("Shared","Act","SelectedFiles","Export",true,"DriveProgram.cs") ||
            DriveEdge("Host","Act","DriveImages","KeepFailedSave",true,"HostDrives.Notices.cs")) faults.Add("Drive ownership boundaries");
        foreach (var (rule, module, file, code) in cases)
        {
            var path = file == "ReleaseUpdates.cs" ? Path.Combine(Arguments.Root, "core", "SyncShark.Cli", "Shared", "Update", file) : file;
            var tree = CSharpSyntaxTree.ParseText(code, path: path); var model = compilation.AddSyntaxTrees(tree).GetSemanticModel(tree);
            if (model.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error)) faults.Add($"Invalid {rule} fixture: {code}");
            if (!Violations(model, module, file).Any(f => f.StartsWith(rule, StringComparison.Ordinal))) faults.Add($"Undetected {rule} fixture: {code}");
        }
    }
}
