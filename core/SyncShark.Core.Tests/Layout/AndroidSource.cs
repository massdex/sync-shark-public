using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SyncShark.Core.Tests.Layout;

/// <summary>The Android app as its own build compiles it, read from the arguments that build gave its compiler.</summary>
internal static class AndroidSource
{
    /// <summary>Where the job that builds the app puts these arguments, beside the other references that only the checks read.</summary>
    internal static string Given { get; } = Path.Combine(AppContext.BaseDirectory, "layout-refs", "SyncShark.Android.compiler.txt");

    internal static string Folder(string root) => Path.GetFullPath(Path.Combine(root, "apps", "SyncShark.Android"));

    /// <summary>What the rules find in the app's own files, apart from linked and generated code. Fails on a missing input; without arguments nothing is read, and the output says so.</summary>
    internal static IEnumerable<string> Faults(string check, string root, string arguments, Func<string, CSharpCompilation, SyntaxTree[], IEnumerable<string>> rules)
    {
        if (!File.Exists(arguments))
        {
            Console.WriteLine($"{check}: Android was not read; there are no compiler arguments of an Android build.");
            return [];
        }
        var app = Folder(root);
        var given = CSharpCommandLineParser.Default.Parse(File.ReadAllLines(arguments), app, sdkDirectory: null);
        var own = LiteralsChecks.Files(app).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sources = given.SourceFiles.Select(source => Path.GetFullPath(source.Path, app)).ToArray();
        var references = given.MetadataReferences.Select(reference => (File: Path.GetFullPath(reference.Reference, app), reference.Properties)).ToArray();
        string[] missing = [.. given.Errors.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()),
            .. sources.Concat(references.Select(reference => reference.File)).Where(file => !File.Exists(file)),
            .. own.Except(sources, StringComparer.OrdinalIgnoreCase)];
        Check.Require(own.Count != 0 && missing.Length == 0, string.Join(Environment.NewLine, missing.Prepend("Android's compiler inputs are not complete:")));
        Console.WriteLine($"{check}: Android was read, {own.Count} own files.");
        var trees = sources.Select(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file), given.ParseOptions, file)).ToArray();
        var compilation = CSharpCompilation.Create(given.CompilationName, trees,
            references.Select(reference => MetadataReference.CreateFromFile(reference.File, reference.Properties)), given.CompilationOptions);
        return rules(root, compilation, [.. trees.Where(tree => own.Contains(tree.FilePath))]);
    }
}
