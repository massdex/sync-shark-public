using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SyncShark.Core.Tests.Layout;

/// <summary>Which store class may write which columns of the item table.</summary>
internal static class SqlOwnership
{
    internal static IEnumerable<string> Faults(IEnumerable<SyntaxTree> trees, CSharpCompilation compilation, bool requireSqlKey)
    {
        foreach (var fault in trees.SelectMany(tree => Writes(tree, compilation))) yield return fault;
        // A type nested in a store class, in a file of its own, writes as that class.
        var nested = CSharpSyntaxTree.ParseText($"class ObservedStore {{ class Session {{ object Key => SyncShark.Core.Store.SqlKey.{nameof(SqlKey.Ignore)}; }} }}",
            LiteralsChecks.WindowsSource, path: "ObservedStore.Session.cs");
        var resolved = compilation.Assembly.GetTypeByMetadataName("SyncShark.Core.Store.SqlKey") != null;
        if (requireSqlKey && !resolved) yield return "SQL nested type probe";
        else if (resolved && !Writes(nested, compilation.AddSyntaxTrees(nested)).Any()) yield return "SQL nested type probe";
        if (!(SqlOwner("ObservedStore", "UPDATE item SET dirty=1 WHERE base_size IS NULL") &&
            SqlOwner("ObservedStore", "UPDATE item SET last_error=@error") &&
            !SqlOwner("ObservedStore", "UPDATE item SET dirty=1, base_size=local_size") &&
            !SqlOwner("ObservedStore", "UPDATE main.[item] SET base_size=local_size") &&
            !SqlOwner("ObservedStore", "INSERT INTO item(key, base_size) VALUES('x',1)") &&
            SqlOwner("BaseStore", "UPDATE item SET base_size=local_size") &&
            SqlOwner("ObservedStore", Sql.Get(SqlKey.SaveLocal)) && SqlOwner("ObservedStore", Sql.Get(SqlKey.SaveRemote)) &&
            !SqlOwner("ObservedStore", "INSERT INTO item(key) VALUES(@k) ON CONFLICT DO UPDATE SET value=@v") &&
            !SqlOwner("ObservedStore", "INSERT INTO cursor(pair_id) VALUES(@p) ON CONFLICT DO UPDATE SET base_size=0") &&
            !SqlOwner("ObservedStore", "DELETE FROM item WHERE key=@key") && SqlOwner("PairStore", "DELETE FROM item WHERE pair_id=@pair"))) yield return "SQL column ownership probe";
    }

    private static IEnumerable<string> Writes(SyntaxTree tree, CSharpCompilation compilation)
    {
        var model = compilation.GetSemanticModel(tree);
        foreach (var name in tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
            if (model.GetSymbolInfo(name).Symbol is IFieldSymbol { ContainingType.Name: nameof(SqlKey) } field && Enum.TryParse<SqlKey>(field.Name, out var key))
            {
                var owner = name.Ancestors().OfType<BaseTypeDeclarationSyntax>().LastOrDefault()?.Identifier.ValueText ?? string.Empty;
                if (!SqlOwner(owner, Sql.Get(key))) yield return $"{owner}: forbidden write in {key}";
            }
    }

    // Only assignment targets and INSERT columns count; names in WHERE, expressions and strings are reads.
    private static bool SqlOwner(string owner, string sql)
    {
        var clean = Regex.Replace(sql, @"'(?:''|[^'])*'|--[^\n]*|/\*[\s\S]*?\*/", " ");
        const string item = """(?:main\s*\.\s*)?(?:item\b|"item"|`item`|\[item\])""";
        if (owner is not ("BaseStore" or "PairStore") && Regex.IsMatch(clean, @"\bDELETE\s+FROM\s+" + item, RegexOptions.IgnoreCase)) return false;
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
}
