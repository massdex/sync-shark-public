using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SyncShark.Core.Tests.Layout;

/// <summary>Checks settings defaults, provider URLs and user-visible messages at their source owners.</summary>
public static class LiteralsChecks
{
    internal static readonly CSharpParseOptions WindowsSource = CSharpParseOptions.Default.WithPreprocessorSymbols("WINDOWS");

    public static Task Run()
    {
        var root = CoreLayoutChecks.Arguments.Root;
        using var catalog = EmbeddedJson.Load(typeof(Text).Assembly, ResourceNames.Cli);
        var words = catalog.RootElement.GetProperty("commands").EnumerateArray()
            .SelectMany(row => System.Text.RegularExpressions.Regex.Replace(row.GetProperty("usage").GetString()!, "<[^>]*>", string.Empty)
            .Split(new[] { ' ', '[', ']', '|' }, StringSplitOptions.RemoveEmptyEntries)).ToHashSet(StringComparer.Ordinal);
        var trees = Files(Path.Combine(root, "core")).Select(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file), WindowsSource, path: file)).ToArray();
        var compilation = CSharpCompilation.Create("Literals", trees.Append(ImplicitUsings), CoreLayoutChecks.References());
        var faults = Faults(root, compilation, trees, true).ToList();
        faults.AddRange(AndroidSource.Faults(nameof(LiteralsChecks), root, AndroidSource.Given, AndroidFaults));
        Probe(faults, compilation, words);
        LayoutProbes.Android(AndroidFaults, "Probe.cs", "class Probe { void M() => System.Console.WriteLine(\"Please retry now\"); }", "class Owner { }", faults);
        Check.Require(faults.Count == 0, string.Join(Environment.NewLine, faults));
        return Task.CompletedTask;

        IEnumerable<string> AndroidFaults(string from, CSharpCompilation compiled, SyntaxTree[] read) => Faults(from, compiled, read, false);

        IEnumerable<string> Faults(string from, CSharpCompilation compiled, SyntaxTree[] read, bool requireSqlKey)
        {
            foreach (var tree in read)
            {
                var path = Path.GetRelativePath(from, tree.FilePath).Replace(Path.DirectorySeparatorChar, '/');
                if (Offends(tree.GetText().ToString(), path, words, compiled, tree)) yield return path;
            }
            foreach (var fault in SqlOwnership.Faults(read, compiled, requireSqlKey)) yield return fault;
        }
    }

    // A literal in each forbidden place, and the uses that are no message.
    private static void Probe(List<string> faults, CSharpCompilation compilation, HashSet<string> words)
    {
        if (!Offends("class A { void M() => Console.WriteLine(\"Please retry now\"); }", "A.cs")) faults.Add("Missing message probe");
        const string log = "class P { void M(SyncShark.Core.Contracts.ILog log,Exception error) => log.Line(";
        if (!Offends(log+"\"Unowned diagnostic\"); }", "Probe.cs",context:compilation) || Offends(log+"error.Message); }","Probe.cs",context:compilation)) faults.Add("Diagnostic literal or exception data probe");
        const string dispatch = "bool Match(string word) => word == \"bin\";";
        if (!Offends("class Parser { " + dispatch + " }", "core/SyncShark.Cli/Shared/Probe.cs", words) ||
            !Offends("partial class HostApi { " + dispatch + " }", "core/SyncShark.Host/Probe.cs", words) ||
            !Offends("class PairChanges { Task<ApiResult> Update(string word) => Answer(word == \"bin\"); }", "core/SyncShark.Host/PairChanges.cs", words)) faults.Add("Missing command dispatch literal probe");
        const string nestedDispatch = "partial class HostApi { class DrivePeer { void Scope(string key) { switch (key) { case \"bin\": break; } } } }";
        if (!Offends(nestedDispatch, "core/SyncShark.Host/Drive/Probe.cs", words)) faults.Add("Missing nested Host dispatch literal probe");
        const string jsonKey = "class P { string Read(JsonElement json) => json.GetProperty(\"bin\").GetString() ?? string.Empty; }";
        const string pathSegment = "class P { bool Ready(string root) => root != null && File.Exists(Path.Combine(root, \"bin\")); }";
        if (Offends(jsonKey, "core/SyncShark.Core/Contracts/Probe.cs", words) || Offends(pathSegment, "core/SyncShark.DriveMount/Probe.cs", words) ||
            Offends(pathSegment, "core/SyncShark.Host/Probe.cs", words)) faults.Add("Non-dispatch command literal probe");
        if (!Offends("class P { static string Label => \"Unowned message\"; void M() => Console.WriteLine(Label); }", "Probe.cs", context: compilation))
            faults.Add("Indirect property message probe");
        const string transaction = "class P { void M(SyncShark.Core.Store.Db db) => db.Write(c => ";
        if (Offends(transaction + "\"transaction payload\", default); }", "Probe.cs", context: compilation) ||
            !Offends(transaction + "{ Console.WriteLine(\"Please retry now\"); return 0; }, default); }", "Probe.cs", context: compilation))
            faults.Add("Transaction callback message probe");
        if (!Offends("namespace SyncShark.Core.Contracts; record EngineSettings { public const int QuietSeconds = 30; }",
            "core/SyncShark.Core/Contracts/EngineSettings.cs")) faults.Add("Setting default in code probe");
        if (!Offends("namespace SyncShark.Host.Presentation; class DropboxFolderLink { const string Home = \"https://www.dropbox.com/home\"; }",
            "core/SyncShark.Host/Presentation/DropboxFolderLink.cs")) faults.Add("Dropbox web link probe");
    }

    private static bool Offends(string source, string file, ISet<string>? words = null, CSharpCompilation? context = null, SyntaxTree? existing = null) =>
        new LiteralRules(existing ?? CSharpSyntaxTree.ParseText(source), file, words, existing == null ? null : context, existing == null ? context : null).Offends();

    private static readonly Dictionary<string, string> OwnerFiles = new(StringComparer.Ordinal)
    {
        ["ResourceNames"] = "core/SyncShark.Core/Contracts/ResourceNames.cs",
        ["PathNames"] = "core/SyncShark.Core/Contracts/PathNames.cs",
        ["StageNames"] = "core/SyncShark.Core/Contracts/StageNames.cs",
        ["LocalErrors"] = "core/SyncShark.Core/Contracts/LocalErrors.cs",
        ["TimeRules"] = "core/SyncShark.Core/Contracts/TimeRules.cs",
        ["DropboxProtocol"] = "core/SyncShark.Dropbox/DropboxProtocol.cs",
        ["DropboxEntries"] = "core/SyncShark.Dropbox/DropboxEntries.cs",
    };

    // The owner class of a const field, or null when the field is not a const, its class is not an owner, or the
    // declaration is not in that owner's exact repo-relative file (a nested path is not the owner's file).
    internal static string? OwnerOf(SyntaxNode? node, string? relativePath)
    {
        var field = ConstField(node);
        if (field?.Parent is not TypeDeclarationSyntax type ||
            type.Parent is not (BaseNamespaceDeclarationSyntax or CompilationUnitSyntax)) return null;
        var name = type.Identifier.ValueText;
        return OwnerFiles.TryGetValue(name, out var file) && relativePath == file ? name : null;
    }

    internal static string MemberOf(SyntaxNode? node) =>
        node?.Ancestors().OfType<VariableDeclaratorSyntax>().FirstOrDefault()?.Identifier.ValueText ?? "";

    private static FieldDeclarationSyntax? ConstField(SyntaxNode? node) =>
        node?.Ancestors().OfType<FieldDeclarationSyntax>()
            .FirstOrDefault(field => field.Modifiers.Any(SyntaxKind.ConstKeyword));

    // The SDK's implicit usings for the product projects (ImplicitUsings=enable).
    private static readonly SyntaxTree ImplicitUsings = CSharpSyntaxTree.ParseText("global using System; global using System.IO; " +
        "global using System.Collections.Generic; global using System.Linq; global using System.Net.Http; " +
        "global using System.Threading; global using System.Threading.Tasks; global using SyncShark.Core.Contracts;", new CSharpParseOptions(LanguageVersion.CSharp14));

    internal static IEnumerable<string> Files(string folder)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("literal artifact: source symlink");
            if ((attributes & FileAttributes.Directory) != 0)
            {
                if (Path.GetFileName(entry) is not ("bin" or "obj" or ".git") && !entry.EndsWith(".Tests", StringComparison.Ordinal) && !entry.EndsWith(".Cases.Export", StringComparison.Ordinal))
                    foreach (var child in Files(entry)) yield return child;
            }
            else if (Path.GetExtension(entry) == ".cs") yield return entry;
        }
    }
}
