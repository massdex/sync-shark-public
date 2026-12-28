using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SyncShark.Core.Tests.Layout;

/// <summary>Applies every layout rule to each name of a compiled source file.</summary>
internal static class LayoutRules
{
    internal static IEnumerable<string> Violations(SemanticModel model, string module, string file, bool installer = false, bool googleRoot = false)
    {
        foreach (var node in model.SyntaxTree.GetRoot().DescendantNodes())
        {
            if (node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax && model.GetDeclaredSymbol(node) is INamedTypeSymbol declared)
            {
                var google = CoreLayoutChecks.GoogleNamespace(declared.ContainingNamespace.ToDisplayString());
                if (google != (module == "Google")) yield return "C1 Google path and namespace disagree";
                if (google && declared.DeclaredAccessibility == Accessibility.Public &&
                    (declared.ContainingNamespace.ToDisplayString() != "SyncShark.Google" || declared.ContainingType != null ||
                     declared.Name is not ("GoogleSignIn" or "DriveApi"))) yield return "C1 public Google wire type";
            }
            foreach (var fault in NativeCalls.Faults(model, node, module, file, installer)) yield return fault;
            if (node is not (SimpleNameSyntax or BaseObjectCreationExpressionSyntax) || model.GetSymbolInfo(node).Symbol is not { } symbol) continue;
            var ns = (symbol as INamespaceSymbol ?? symbol.ContainingNamespace)?.ToDisplayString() ?? "";
            if (!installer && (ns == "Massdex" || ns.StartsWith("Massdex.", StringComparison.Ordinal))) yield return "C1 old namespace";
            if (ns == "Microsoft.Data.Sqlite" && module != "Store") yield return "C3 SQLite outside Store";
            var type = symbol as INamedTypeSymbol ?? (symbol is IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol ? symbol.ContainingType : null);
            if (type is null) continue;
            foreach (var fault in FileWrites.Faults(model, node, symbol, type, module, file, installer).Concat(ModuleEdges.Faults(node, symbol, type, module, module == "Google" && !googleRoot ? "" : file))) yield return fault;
        }
    }
}
