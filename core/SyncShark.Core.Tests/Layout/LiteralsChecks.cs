using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SyncShark.Core.Store;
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
        using var catalog = CliCatalogResource.Load(typeof(Text).Assembly, ResourceNames.Cli);
        var words = catalog.RootElement.GetProperty("commands").EnumerateArray()
            .SelectMany(row => System.Text.RegularExpressions.Regex.Replace(row.GetProperty("usage").GetString()!, "<[^>]*>", string.Empty)
            .Split(new[] { ' ', '[', ']', '|' }, StringSplitOptions.RemoveEmptyEntries)).ToHashSet(StringComparer.Ordinal);
        var trees = Files(Path.Combine(root, "core")).Select(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file), WindowsSource, path: file)).ToArray();
        var compilation = CSharpCompilation.Create("Literals", trees.Append(ImplicitUsings), CoreLayoutChecks.References());
        var faults = new List<string>();
        foreach (var tree in trees)
        {
            var path = Path.GetRelativePath(root, tree.FilePath).Replace(Path.DirectorySeparatorChar, '/');
            if (Offends(tree.GetText().ToString(), path, words, compilation, tree)) faults.Add(path);
        }
        foreach (var tree in trees)
        {
            var owner = Path.GetFileNameWithoutExtension(tree.FilePath);
            var model = compilation.GetSemanticModel(tree);
            foreach (var name in tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
                if (model.GetSymbolInfo(name).Symbol is IFieldSymbol { ContainingType.Name: nameof(SqlKey) } field && Enum.TryParse<SqlKey>(field.Name, out var key))
                    if (!SqlOwner(owner, Sql.Get(key))) faults.Add($"{owner}: forbidden write in {key}");
        }
        if (!(SqlOwner("ObservedStore", "UPDATE item SET dirty=1 WHERE base_size IS NULL") &&
            SqlOwner("ObservedStore", "UPDATE item SET last_error=@error") &&
            !SqlOwner("ObservedStore", "UPDATE item SET dirty=1, base_size=local_size") &&
            !SqlOwner("ObservedStore", "UPDATE main.[item] SET base_size=local_size") &&
            !SqlOwner("ObservedStore", "INSERT INTO item(key, base_size) VALUES('x',1)") &&
            SqlOwner("BaseStore", "UPDATE item SET base_size=local_size") &&
            SqlOwner("ObservedStore", Sql.Get(SqlKey.SaveLocal)) && SqlOwner("ObservedStore", Sql.Get(SqlKey.SaveRemote)) &&
            !SqlOwner("ObservedStore", "INSERT INTO item(key) VALUES(@k) ON CONFLICT DO UPDATE SET value=@v") &&
            !SqlOwner("ObservedStore", "INSERT INTO cursor(pair_id) VALUES(@p) ON CONFLICT DO UPDATE SET base_size=0") &&
            !SqlOwner("ObservedStore", "DELETE FROM item WHERE key=@key") && SqlOwner("PairStore", "DELETE FROM item WHERE pair_id=@pair"))) faults.Add("SQL column ownership probe");
        if (!Offends("class A { void M() => Console.WriteLine(\"Please retry now\"); }", "A.cs")) faults.Add("Missing message probe");
        const string log = "class P { void M(SyncShark.Core.Contracts.ILog log,Exception error) => log.Line(";
        if (!Offends(log+"\"Unowned diagnostic\"); }", "Probe.cs",context:compilation) || Offends(log+"error.Message); }","Probe.cs",context:compilation)) faults.Add("Diagnostic literal or exception data probe");
        const string dispatch = "bool Match(string word) => word == \"bin\";";
        if (!Offends("class Parser { " + dispatch + " }", "core/SyncShark.Cli/Shared/Probe.cs", words) ||
            !Offends("partial class HostApi { " + dispatch + " }", "core/SyncShark.Host/Probe.cs", words)) faults.Add("Missing command dispatch literal probe");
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
        Check.Require(faults.Count == 0, string.Join(Environment.NewLine, faults));
        return Task.CompletedTask;
    }

    // Only assignment targets and INSERT columns count; names in WHERE, expressions and strings are reads.
    private static bool SqlOwner(string owner, string sql)
    {
        var clean = Regex.Replace(sql, @"'(?:''|[^'])*'|--[^\n]*|/\*[\s\S]*?\*/", " ");
        const string item = """(?:main\s*\.\s*)?(?:item\b|"item"|`item`|\[item\])""";
        if (owner is not ("BaseStore" or "PairStore" or "Importer") && Regex.IsMatch(clean, @"\bDELETE\s+FROM\s+" + item, RegexOptions.IgnoreCase)) return false;
        bool Allowed(string column) => owner == "BaseStore" || (!column.StartsWith("base_", StringComparison.OrdinalIgnoreCase) &&
            (owner != "ObservedStore" || column.ToLowerInvariant() is "pair_id" or "key" or "path" or "dirty" or "next_try" or "last_error" ||
             column.StartsWith("local_", StringComparison.OrdinalIgnoreCase) || column.StartsWith("remote_", StringComparison.OrdinalIgnoreCase)));
        foreach (Match insert in Regex.Matches(clean, @"\b(?:INSERT(?:\s+OR\s+\w+)?|REPLACE)\s+INTO\s+" + item + @"\s*(?:\(([^)]*)\))?", RegexOptions.IgnoreCase))
            if (!insert.Groups[1].Success || !insert.Groups[1].Value.Split(',').All(c => Allowed(c.Trim().Trim('"', '[', ']', '`')))) return false;
        foreach (Match set in Regex.Matches(clean, @"\b(?:UPDATE(?:\s+OR\s+\w+)?\s+" + item + @"|DO\s+UPDATE)\s+SET\s+(.+?)(?=\bWHERE\b|\bRETURNING\b|;|$)", RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            // The same UPSERT syntax saves feed checkpoints in cursor; those names are not writable item columns.
            bool cursor = owner == "ObservedStore" && set.Value.StartsWith("DO", StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(clean[..set.Index], @"(?:^|;)\s*INSERT\s+INTO\s+cursor\b[^;]*$", RegexOptions.IgnoreCase);
            foreach (Match target in Regex.Matches(set.Groups[1].Value, """(?:^|,)\s*[\["`]?([a-zA-Z_]\w*)[\]"`]?\s*="""))
                if (cursor ? target.Groups[1].Value.ToLowerInvariant() is not ("value" or "journal_id" or "next_usn") : !Allowed(target.Groups[1].Value)) return false;
        }
        return true;
    }

    private static bool Offends(string source, string file, ISet<string>? words=null,CSharpCompilation? context=null,SyntaxTree? existing=null)
    {
        var tree = existing ?? CSharpSyntaxTree.ParseText(source);var root=tree.GetRoot(); SemanticModel? model=null; var fileName=Path.GetFileName(file);
        bool Emits(InvocationExpressionSyntax call)
        {
            if (call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText:"Line" } sink && context!=null) {
                model ??= (existing==null ? context.AddSyntaxTrees(tree) : context).GetSemanticModel(tree);
                // A formatted record has separate protocol fields; only a direct constant here is a message.
                return model.GetTypeInfo(sink.Expression).Type?.ToDisplayString()=="SyncShark.Core.Contracts.ILog" &&
                    call.ArgumentList.Arguments.Any(a=>model.GetConstantValue(a.Expression) is {HasValue:true,Value:string});
            }
            if (call.Expression is not MemberAccessExpressionSyntax access || access.Name.Identifier.ValueText is not
                ("Write" or "WriteLine" or "WriteAsync" or "WriteLineAsync" or "LogInformation" or "LogWarning" or "LogError")) return false;
            if (context is null) return true;
            model ??= (existing == null ? context.AddSyntaxTrees(tree) : context).GetSemanticModel(tree);
            // Transaction callbacks and Dropbox requests are not user output. Nested calls are checked independently.
            return (model.GetTypeInfo(access.Expression).Type?.ToDisplayString(), access.Name.Identifier.ValueText) is not
                ("SyncShark.Core.Store.Db", "Write") and not ("SyncShark.Dropbox.DropboxApi", "WriteAsync");
        }
        bool Message(ExpressionSyntax expr)
        {
            foreach(var node in expr.DescendantNodesAndSelf())
            {
                if(node is InterpolatedStringTextSyntax part && part.TextToken.ValueText.Any(char.IsLetter) || node is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression) && literal.Token.ValueText.Any(char.IsLetter)) return true;
                if(node is not IdentifierNameSyntax id || context==null) continue;
                model??=(existing==null ? context.AddSyntaxTrees(tree) : context).GetSemanticModel(tree);
                var symbol=model.GetSymbolInfo(id).Symbol;
                if (symbol is IPropertySymbol property && property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is PropertyDeclarationSyntax { ExpressionBody.Expression: var result } &&
                    model.Compilation.GetSemanticModel(result.SyntaxTree).GetConstantValue(result) is { HasValue: true, Value: string label } && label.Any(char.IsLetter)) return true;
                if(symbol is ILocalSymbol { IsConst:true,ConstantValue:string local } && local.Any(char.IsLetter) || symbol is IFieldSymbol { IsConst:true,ConstantValue:string field } && field.Any(char.IsLetter)) return true;
                if(symbol is IFieldSymbol { IsStatic:true,IsReadOnly:true } stored && stored.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is VariableDeclaratorSyntax {Initializer.Value:var value} && value!=null && model.Compilation.GetSemanticModel(value.SyntaxTree).GetConstantValue(value) is {HasValue:true,Value:string text} && text.Any(char.IsLetter)) return true;
            }
            return false;
        }
        if(fileName is "Render.cs" or "LogText.cs")
            foreach(var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(m=>(fileName=="Render.cs" || m.Identifier.ValueText=="Format") && m.ReturnType is PredefinedTypeSyntax type && type.Keyword.IsKind(SyntaxKind.StringKeyword)))
                if(method.ExpressionBody is {} arrow && Message(arrow.Expression) || method.Body?.DescendantNodes().OfType<ReturnStatementSyntax>().Any(ret=>ret.Expression is {} expr && Message(expr))==true) return true;
        foreach(var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(Emits))
            if(call.ArgumentList.Arguments.Any(a=>Message(a.Expression))) return true;
        foreach(var obj in root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
        {
            var target=obj is ObjectCreationExpressionSyntax typed ? typed.Type.ToString() :
                obj.FirstAncestorOrSelf<VariableDeclarationSyntax>()?.Type.ToString() ?? obj.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.ReturnType.ToString();
            if(obj is ImplicitObjectCreationExpressionSyntax && obj.Parent is ArgumentSyntax && context!=null)
            {
                model??=(existing==null ? context.AddSyntaxTrees(tree) : context).GetSemanticModel(tree);
                target=model.GetTypeInfo(obj).ConvertedType?.ToDisplayString();
            }
            if(target?.Split('.').Last()=="RunEvent" && obj.ArgumentList?.Arguments.Any(a=>Message(a.Expression))==true) return true;
        }
        bool cliProject = file.StartsWith("core/SyncShark.Cli/", StringComparison.Ordinal);
        bool hostProject = file.StartsWith("core/SyncShark.Host/", StringComparison.Ordinal);
        foreach (var literal in root.DescendantNodes().OfType<LiteralExpressionSyntax>())
        {
            if (literal.Token.Value is string text && (text.StartsWith("https://", StringComparison.Ordinal) ||
                literal.Ancestors().OfType<ObjectCreationExpressionSyntax>().Any(creation=>creation.Type.ToString().EndsWith("Exception",StringComparison.Ordinal) && creation.Type.ToString().Split('.').Last() is not ("ArgumentNullException" or "ArgumentOutOfRangeException" or "ObjectDisposedException") &&
                    (text.Any(char.IsWhiteSpace) || text.Any(char.IsLetter) && literal.Parent is ArgumentSyntax arg && creation.ArgumentList?.Arguments.FirstOrDefault()==arg)))) return true;
            if(literal.Token.Value is string word && words?.Contains(word)==true &&
                (cliProject || hostProject && literal.Ancestors().OfType<TypeDeclarationSyntax>().Any(type => type.Identifier.ValueText == nameof(SyncShark.Host.HostApi))) &&
                (literal.Ancestors().Any(n=>n is CaseSwitchLabelSyntax or ConstantPatternSyntax or BinaryExpressionSyntax or SwitchExpressionArmSyntax) ||
                literal.Parent is ArgumentSyntax && literal.FirstAncestorOrSelf<InvocationExpressionSyntax>()?.Expression is MemberAccessExpressionSyntax lookup && lookup.Name.Identifier.ValueText is "Contains" or "IndexOf" or "TryGetValue" or "ContainsKey")) return true;
            if(literal.Token.Value is int or long or float or double or decimal)
            {
                if(literal.Ancestors().OfType<InvocationExpressionSyntax>().Any(i=>i.Expression is MemberAccessExpressionSyntax a && a.Name.Identifier.ValueText is "Delay" or "Sleep" or "FromMilliseconds" or "FromSeconds" or "FromMinutes")) return true;
                // Only a literal used as the threshold is an inline limit; a unit factor inside computed backoff is not.
                ExpressionSyntax operand=literal;
                while(operand.Parent is ParenthesizedExpressionSyntax paren) operand=paren;
                var comparison=operand.Parent as BinaryExpressionSyntax;
                if(comparison?.OperatorToken.Text is (">=" or ">" or "<=" or "<" or "==" or "!=") && comparison.DescendantNodes().OfType<IdentifierNameSyntax>().Any(n=>System.Text.RegularExpressions.Regex.IsMatch(n.Identifier.ValueText,"attempt|retr(y|ies)|timeout|backoff|delay",System.Text.RegularExpressions.RegexOptions.IgnoreCase))) return true;
                if(operand.Parent is RelationalPatternSyntax && operand.FirstAncestorOrSelf<IsPatternExpressionSyntax>()?.Expression is {} tested &&
                    tested.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(n=>System.Text.RegularExpressions.Regex.IsMatch(n.Identifier.ValueText,"attempt|retr(y|ies)|timeout|backoff|delay",System.Text.RegularExpressions.RegexOptions.IgnoreCase))) return true;
                var variable=literal.Ancestors().OfType<VariableDeclaratorSyntax>().FirstOrDefault()?.Identifier.ValueText;
                if(variable!=null && System.Text.RegularExpressions.Regex.IsMatch(variable,"retry|retries|delay|backoff|timeout",System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return true;
            }
            if (fileName == "EngineSettings.cs" && literal.Parent is EqualsValueClauseSyntax && literal.Token.Value is int or double && OwnerOf(literal.Parent, file) != "EngineSettings") return true;
        }
        return false;
    }
    private static readonly Dictionary<string, string> OwnerFiles = new(StringComparer.Ordinal)
    {
        ["EngineSettings"] = "core/SyncShark.Core/Contracts/EngineSettings.cs",
        ["SettingsParser"] = "core/SyncShark.Core/Contracts/SettingsParser.cs",
        ["ResourceNames"] = "core/SyncShark.Core/Contracts/ResourceNames.cs",
        ["PathNames"] = "core/SyncShark.Core/Contracts/PathNames.cs",
        ["StageNames"] = "core/SyncShark.Core/Contracts/StageNames.cs",
        ["LocalErrors"] = "core/SyncShark.Core/Contracts/LocalErrors.cs",
        ["TimeRules"] = "core/SyncShark.Core/Decide/TimeRules.cs",
        ["DropboxProtocol"] = "core/SyncShark.Dropbox/DropboxProtocol.cs",
        ["DropboxEntries"] = "core/SyncShark.Dropbox/DropboxEntries.cs",
        ["DropboxListing"] = "core/SyncShark.Dropbox/DropboxListing.cs",
    };
    private static readonly Dictionary<string, IReadOnlySet<string>> MemberOwners = new(StringComparer.Ordinal)
    {
        ["EngineSettings"] = new HashSet<string>(StringComparer.Ordinal) { "AtomicReplaceDelayMultiplier", "StreamCopyBufferBytes", "QuietSeconds" },
        ["SettingsParser"] = new HashSet<string>(StringComparer.Ordinal)
            { "MaximumAtomicReplaceAttempts", "MaximumAtomicReplaceInitialDelayMilliseconds" },
        ["DropboxListing"] = new HashSet<string>(StringComparer.Ordinal) { "SpellingQueued", "SpellingReleased" },
    };

    // The owner class of a const field, or null when the field is not a const, its class is not an owner, the
    // declaration is not in that owner's exact repo-relative file (a nested path is not the owner's file, R6), or
    // The owner's exemption names specific members and this is not one of them.
    private static string? OwnerOf(SyntaxNode? node, string? relativePath)
    {
        var field = ConstField(node);
        if (field?.Parent is not TypeDeclarationSyntax type ||
            type.Parent is not (BaseNamespaceDeclarationSyntax or CompilationUnitSyntax)) return null;
        var name = type.Identifier.ValueText;
        if (!OwnerFiles.TryGetValue(name, out var file) || relativePath != file) return null;
        return !MemberOwners.TryGetValue(name, out var members) || members.Contains(MemberOf(node)) ? name : null;
    }

    private static string MemberOf(SyntaxNode? node) =>
        node?.Ancestors().OfType<VariableDeclaratorSyntax>().FirstOrDefault()?.Identifier.ValueText ?? "";

    private static FieldDeclarationSyntax? ConstField(SyntaxNode? node) =>
        node?.Ancestors().OfType<FieldDeclarationSyntax>()
            .FirstOrDefault(field => field.Modifiers.Any(SyntaxKind.ConstKeyword));

    // The SDK's implicit usings for the product projects (ImplicitUsings=enable).
    private static readonly SyntaxTree ImplicitUsings = CSharpSyntaxTree.ParseText("global using System; global using System.IO; " +
        "global using System.Collections.Generic; global using System.Linq; global using System.Net.Http; " +
        "global using System.Threading; global using System.Threading.Tasks; global using SyncShark.Core.Contracts;", new CSharpParseOptions(LanguageVersion.CSharp14));

    /// <summary>Writes each source root's literal sites, keyed by repository-relative path, for the candidate and release trees.</summary>
    internal static void WriteLiteralSites(string candidate, string release, string output, IReadOnlyList<string> sourceRoots)
    {
        using var stream = new StreamWriter(output, false, new UTF8Encoding(false));
        foreach (var (tree, repository) in new[] { ("candidate", candidate), ("release", release) })
        {
            // The ratchet consumes syntax locations, source hashes and owner permissions.
            var files = sourceRoots.Select(name => Path.Combine(repository, name)).SelectMany(root =>
                Directory.Exists(root) ? Files(root) : tree == "release" ? [] : throw new DirectoryNotFoundException(root)).Select(file =>
            {
                var source = File.ReadAllText(file).Replace("\r\n", "\n").Replace('\r', '\n');
                return (path: Path.GetRelativePath(repository, file).Replace('\\', '/'), source, syntax: SiteTree(source));
            });
            foreach (var (path, source, syntax) in files)
            {
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))).ToLowerInvariant();
                stream.WriteLine(JsonSerializer.Serialize(new { tree, path, hash, sites = Sites(syntax, source, path) }));
            }
        }
    }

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

    // The lexical inventory includes inactive branches, but not directive lines.
    internal static SyntaxTree SiteTree(string source)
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
    internal static IEnumerable<object> Sites(SyntaxTree tree, string source, string path)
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
                (value.Token.ValueText.Length == 0 || OwnerOf(value, path) is not null &&
                 (!value.Token.ValueText.Contains(' ') || value.Token.ValueText == ResourceNames.RootBinFolder && MemberOf(value) == nameof(ResourceNames.RootBinFolder)));
            yield return new { line, text, ordinal, permitted };

        }
    }

}
