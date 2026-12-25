using System;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

/// <summary>Locates compiler documentation warnings on API declarations rather than source lines.</summary>
public static class DocSymbol
{
    /// <summary>Return the qualified declaration or null for a member outside the documentation rule.</summary>
    public static string At(SyntaxTree tree, int line, int column, string rule, string message)
    {
        int position = tree.GetText().Lines[line - 1].Start + column - 1;
        var scope = tree.GetRoot().FindToken(position).Parent.AncestorsAndSelf().ToArray();
        var member = scope.OfType<MemberDeclarationSyntax>().FirstOrDefault();
        // The documentation rule covers public types and functions (including constructors, properties and events), not fields or enum values.
        if (member is FieldDeclarationSyntax || member is EnumMemberDeclarationSyntax) return null;
        if (rule != "CS1591" && scope.OfType<MemberDeclarationSyntax>().Any(IsHidden)) return null;
        var ns = string.Join(".", scope.OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n => n.Name.ToString()));
        var quoted = Regex.Matches(message, "'([^']+)'");
        if (rule == "CS1591" || rule == "CS1573") {
            var symbol = quoted[quoted.Count - 1].Groups[1].Value;
            var type = member is MethodDeclarationSyntax m ? m.ReturnType : member is BasePropertyDeclarationSyntax p ? p.Type :
                member is EventFieldDeclarationSyntax e ? e.Declaration.Type : null;
            return ns + ":" + symbol + (type == null ? "" : ":" + type.NormalizeWhitespace()) +
                (rule == "CS1573" ? ":" + quoted[0].Groups[1].Value : "");
        }
        // Neither malformed XML nor an orphan comment necessarily has a compiler-supplied symbol.
        // Reject it at its source, never fold unrelated bad comments into a generic allowance.
        throw new FormatException($"{tree.FilePath}({line},{column}): {rule}: {message}");
    }

    private static bool IsHidden(MemberDeclarationSyntax member)
    {
        if (member is BaseNamespaceDeclarationSyntax) return false;
        var modifiers = member.Modifiers.Select(m => m.ValueText).ToArray();
        return modifiers.Contains("private") || (!modifiers.Contains("public") && !modifiers.Contains("protected") &&
            !(member.Parent is InterfaceDeclarationSyntax && !modifiers.Contains("internal")));
    }
}
