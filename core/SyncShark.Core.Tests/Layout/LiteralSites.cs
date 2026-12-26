using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SyncShark.Core.Tests.Layout;

/// <summary>Writes the inventory of string literals that the spec ratchet compares between a candidate and the live release.</summary>
internal static class LiteralSites
{
    /// <summary>Writes each source root's literal sites, keyed by repository-relative path, for the candidate and release trees.</summary>
    internal static void Write(string candidate, string release, string output, IReadOnlyList<string> sourceRoots)
    {
        using var stream = new StreamWriter(output, false, new UTF8Encoding(false));
        foreach (var (tree, repository) in new[] { ("candidate", candidate), ("release", release) })
        {
            // The ratchet consumes syntax locations, source hashes and owner permissions.
            var files = sourceRoots.Select(name => Path.Combine(repository, name)).SelectMany(root =>
                Directory.Exists(root) ? LiteralsChecks.Files(root) : tree == "release" ? [] : throw new DirectoryNotFoundException(root)).Select(file =>
            {
                var source = File.ReadAllText(file).Replace("\r\n", "\n").Replace('\r', '\n');
                return (path: Path.GetRelativePath(repository, file).Replace('\\', '/'), source, syntax: Tree(source));
            });
            foreach (var (path, source, syntax) in files)
            {
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))).ToLowerInvariant();
                stream.WriteLine(JsonSerializer.Serialize(new { tree, path, hash, sites = Sites(syntax, source, path) }));
            }
        }
    }

    // The lexical inventory includes inactive branches, but not directive lines.
    private static SyntaxTree Tree(string source)
    {
        var options = new CSharpParseOptions(LanguageVersion.CSharp14);
        var tree = CSharpSyntaxTree.ParseText(source, options);
        if (!tree.GetRoot().ContainsDirectives) return tree;
        var parsed = source.ToCharArray();
        foreach (var directive in tree.GetRoot().DescendantTrivia(descendIntoTrivia: true).Where(trivia => trivia.IsDirective))
            for (var i = directive.SpanStart; i < directive.Span.End; i++)
                if (parsed[i] != '\n') parsed[i] = ' ';
        return CSharpSyntaxTree.ParseText(new string(parsed), options);
    }

    /// <summary>Each string literal site with its source-owner permission.</summary>
    private static IEnumerable<object> Sites(SyntaxTree tree, string source, string path)
    {
        var root = tree.GetRoot();
        var ordinals = new Dictionary<string, int>(StringComparer.Ordinal);
        var line = 1;
        var previous = 0;
        foreach (var expression in root.DescendantNodes().OfType<ExpressionSyntax>().Where(node =>
            node is InterpolatedStringExpressionSyntax || node is LiteralExpressionSyntax literal &&
            literal.Token.Kind().ToString().Contains("StringLiteral", StringComparison.Ordinal)))
        {
            for (var i = previous; i < expression.SpanStart; i++)
                if (source[i] == '\n') { line++; ordinals.Clear(); }
            previous = expression.SpanStart;
            var text = source.Substring(expression.SpanStart, expression.Span.Length);
            var ordinal = ordinals.GetValueOrDefault(text);
            ordinals[text] = ordinal + 1;
            var permitted = expression is LiteralExpressionSyntax value &&
                (value.Token.ValueText.Length == 0 || LiteralsChecks.OwnerOf(value, path) is not null &&
                 (!value.Token.ValueText.Contains(' ') || value.Token.ValueText == ResourceNames.RootBinFolder && LiteralsChecks.MemberOf(value) == nameof(ResourceNames.RootBinFolder)));
            yield return new { line, text, ordinal, permitted };
        }
    }
}
