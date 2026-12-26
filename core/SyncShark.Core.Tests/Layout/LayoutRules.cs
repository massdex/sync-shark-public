using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SyncShark.Core.Tests.Layout;

/// <summary>Applies every layout rule to each name of a compiled source file.</summary>
internal static class LayoutRules
{
    internal static IEnumerable<string> Violations(SemanticModel model, string module, string file, bool installer = false)
    {
        foreach (var node in model.SyntaxTree.GetRoot().DescendantNodes())
        {
            foreach (var fault in NativeCalls.Faults(model, node, module, file, installer)) yield return fault;
            if (node is not (SimpleNameSyntax or BaseObjectCreationExpressionSyntax) || model.GetSymbolInfo(node).Symbol is not { } symbol) continue;
            var ns = (symbol as INamespaceSymbol ?? symbol.ContainingNamespace)?.ToDisplayString() ?? "";
            if (!installer && (ns == "Massdex" || ns.StartsWith("Massdex.", StringComparison.Ordinal))) yield return "C1 old namespace";
            if (ns == "Microsoft.Data.Sqlite" && module != "Store") yield return "C3 SQLite outside Store";
            var type = symbol as INamedTypeSymbol ?? (symbol is IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol ? symbol.ContainingType : null);
            if (type is null) continue;
            foreach (var fault in FileWrites.Faults(model, node, symbol, type, module, file, installer).Concat(ModuleEdges.Faults(node, symbol, type, module, file))) yield return fault;
        }
    }
}
