using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SyncShark.Core.Tests.Layout;

/// <summary>Checks core project references and linked sources, and inspects the compiled code of each project and of the Android app.</summary>
internal static class CoreLayoutChecks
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
        foreach (var project in projects) Inspect(core, project, libraries, seen, faults);
        faults.AddRange(AndroidSource.Faults(nameof(CoreLayoutChecks), Arguments.Root, AndroidSource.Given, Android));
        const string write = "class Probe { void M(string file) => System.IO.File.Delete(file); }";
        LayoutProbes.Android(Android, "C3 file write", write, write.Replace("Probe", "Owner"), faults);
        Check.Require(faults.Count == 0, string.Join(Environment.NewLine, faults));
        return Task.CompletedTask;
    }

    // The app's own files, each in the module that its folder names.
    private static IEnumerable<string> Android(string root, CSharpCompilation compilation, SyntaxTree[] own)
    {
        foreach (var tree in own)
        {
            var model = compilation.GetSemanticModel(tree);
            var folders = Path.GetRelativePath(AndroidSource.Folder(root), tree.FilePath).Split(Path.DirectorySeparatorChar)[..^1];
            foreach (var error in model.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)) yield return error.ToString();
            foreach (var fault in LayoutRules.Violations(model, string.Join('.', folders.Prepend("Android")), Path.GetFileName(tree.FilePath))) yield return $"{tree.FilePath}: {fault}";
        }
    }

    // One project's references, linked sources and compiled code.
    private static void Inspect(string core, string project, MetadataReference[] libraries, HashSet<string> seen, List<string> faults)
    {
        var cli = Path.Combine(core, "SyncShark.Cli");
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
        if (project.EndsWith(".Tests.csproj", StringComparison.Ordinal) || project.EndsWith("SyncShark.Cases.Export.csproj", StringComparison.Ordinal)) return;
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
        if (folder == cli)
        {
            LayoutProbes.Installer(compilation, core, cli, faults);
            PortableShared(compilation, core, cli, faults);
        }
        if (Path.GetFileNameWithoutExtension(project) == "SyncShark.Dropbox")
            LayoutProbes.Accounts(compilation, core, folder, faults);
        if (Path.GetFileNameWithoutExtension(project) == "SyncShark.Core") LayoutProbes.Core(compilation, faults);
    }

    internal static IEnumerable<string> Scan(CSharpCompilation compilation, SyntaxTree tree, string core, string folder, HashSet<string> seen)
    {
        var installer = !Inside(core, tree.FilePath);
        if (installer && !InstallerLink(core, folder, Path.GetRelativePath(folder, tree.FilePath).Replace('\\', '/'))) return [];
        if (!seen.Add(tree.FilePath)) return [];
        var parts = Path.GetRelativePath(core, tree.FilePath).Replace('\\', '/').Split('/');
        var module = installer ? "Installer" : parts[0] switch {
            "SyncShark.Core" => parts[^1] == "Repair.cs" ? "Repair" : parts[1],
            "SyncShark.Cli" when parts[1] == "Shared" => "Shared",
            "SyncShark.Dropbox" when parts[1] == "Google" => "Google",
            _ => parts[0].Split('.')[^1] };
        return LayoutRules.Violations(compilation.GetSemanticModel(tree), module, parts[^1], installer, parts is ["SyncShark.Dropbox", "Google", _]).Select(fault => $"{tree.FilePath}: {fault}");
    }

    // Shared also builds without WINDOWS. The branches the Windows parse drops obey the same rules.
    private static void PortableShared(CSharpCompilation compilation, string core, string cli, List<string> faults)
    {
        var branched = compilation.SyntaxTrees.Where(t => t.FilePath.Length != 0 && Inside(Path.Combine(cli, "Shared"), t.FilePath) && t.GetRoot().ContainsDirectives).ToArray();
        var portable = branched.Select(t => CSharpSyntaxTree.ParseText(t.GetText(), path: t.FilePath)).ToArray();
        compilation = compilation.RemoveSyntaxTrees(branched).AddSyntaxTrees(portable);
        foreach (var tree in portable)
            faults.AddRange(compilation.GetSemanticModel(tree).GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString())
                .Concat(Scan(compilation, tree, core, cli, new(StringComparer.OrdinalIgnoreCase))));
    }

    private static bool InstallerLink(string core, string folder, string pattern) =>
        folder == Path.Combine(core, "SyncShark.Cli") && pattern is InstallerCalls.SetupFiles or InstallerCalls.SetupMessages;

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

    internal static bool GoogleNamespace(string ns) => ns == "SyncShark.Google" || ns.StartsWith("SyncShark.Google.", StringComparison.Ordinal);

    internal static string Module(INamedTypeSymbol type) => type.ContainingNamespace.ToDisplayString() switch
    {
        "SyncShark.Core.Loop" when type.Name is "Repair" or "RepairResult" => "Repair",
        "SyncShark.Cli.Shared" or "SyncShark.Cli.Shared.Api" => "Shared",
        "SyncShark.Host.Presentation" => "Host",
        var ns when GoogleNamespace(ns) => "Google",
        var ns when ns.StartsWith("SyncShark.Dropbox.", StringComparison.Ordinal) => "Dropbox",
        var ns when ns == "SyncShark.Android" || ns.StartsWith("SyncShark.Android.", StringComparison.Ordinal) => ns["SyncShark.".Length..],
        var ns when ns.StartsWith("SyncShark.", StringComparison.Ordinal) => ns.Split('.')[^1],
        _ => ""
    };
}
