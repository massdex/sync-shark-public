using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SyncShark.Core.Tests.Layout;

/// <summary>Finds a message, address, command word or limit written as a literal in one source file. The file is part of compiled, or is
/// added to host when its names must be resolved; with neither, only its syntax is read.</summary>
internal sealed class LiteralRules(SyntaxTree tree, string file, ISet<string>? words, CSharpCompilation? compiled, CSharpCompilation? host)
{
    private readonly SyntaxNode root = tree.GetRoot();
    private string FileName => Path.GetFileName(file);
    private readonly Lazy<SemanticModel?> model = new(() => (compiled ?? host?.AddSyntaxTrees(tree))?.GetSemanticModel(tree));
    private SemanticModel? Model => model.Value;

    internal bool Offends() => RendersMessage() || root.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(Emits).Any(call => call.ArgumentList.Arguments.Any(a => Message(a.Expression))) ||
        root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>().Any(EventMessage) ||
        root.DescendantNodes().OfType<LiteralExpressionSyntax>().Any(literal => AddressOrError(literal) || CommandWord(literal) || InlineLimit(literal) || SettingDefault(literal));

    // The text a view returns.
    private bool RendersMessage()
    {
        if(FileName is "Render.cs" or "LogText.cs")
            foreach(var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(m=>(FileName=="Render.cs" || m.Identifier.ValueText=="Format") && m.ReturnType is PredefinedTypeSyntax type && type.Keyword.IsKind(SyntaxKind.StringKeyword)))
                if(method.ExpressionBody is {} arrow && Message(arrow.Expression) || method.Body?.DescendantNodes().OfType<ReturnStatementSyntax>().Any(ret=>ret.Expression is {} expr && Message(expr))==true) return true;
        return false;
    }

    // A call that writes to a log, a console or a stream the user reads.
    private bool Emits(InvocationExpressionSyntax call)
    {
        if (call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText:"Line" } sink && Model!=null) {
            // A formatted record has separate protocol fields; only a direct constant here is a message.
            return Model.GetTypeInfo(sink.Expression).Type?.ToDisplayString()=="SyncShark.Core.Contracts.ILog" &&
                call.ArgumentList.Arguments.Any(a=>Model.GetConstantValue(a.Expression) is {HasValue:true,Value:string});
        }
        if (call.Expression is not MemberAccessExpressionSyntax access || access.Name.Identifier.ValueText is not
            ("Write" or "WriteLine" or "WriteAsync" or "WriteLineAsync" or "LogInformation" or "LogWarning" or "LogError")) return false;
        if (Model is null) return true;
        // Transaction callbacks and Dropbox requests are not user output. Nested calls are checked independently.
        return (Model.GetTypeInfo(access.Expression).Type?.ToDisplayString(), access.Name.Identifier.ValueText) is not
            ("SyncShark.Core.Store.Db", "Write") and not ("SyncShark.Dropbox.DropboxApi", "WriteAsync");
    }

    // A literal with letters in the expression, directly or through a constant it names.
    private bool Message(ExpressionSyntax expr)
    {
        foreach(var node in expr.DescendantNodesAndSelf())
        {
            if(node is InterpolatedStringTextSyntax part && part.TextToken.ValueText.Any(char.IsLetter) || node is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression) && literal.Token.ValueText.Any(char.IsLetter)) return true;
            if(node is not IdentifierNameSyntax id || Model==null) continue;
            var symbol=Model.GetSymbolInfo(id).Symbol;
            if (symbol is IPropertySymbol property && property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is PropertyDeclarationSyntax { ExpressionBody.Expression: var result } &&
                Model.Compilation.GetSemanticModel(result.SyntaxTree).GetConstantValue(result) is { HasValue: true, Value: string label } && label.Any(char.IsLetter)) return true;
            if(symbol is ILocalSymbol { IsConst:true,ConstantValue:string local } && local.Any(char.IsLetter) || symbol is IFieldSymbol { IsConst:true,ConstantValue:string field } && field.Any(char.IsLetter)) return true;
            if(symbol is IFieldSymbol { IsStatic:true,IsReadOnly:true } stored && stored.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is VariableDeclaratorSyntax {Initializer.Value:var value} && value!=null && Model.Compilation.GetSemanticModel(value.SyntaxTree).GetConstantValue(value) is {HasValue:true,Value:string text} && text.Any(char.IsLetter)) return true;
        }
        return false;
    }

    private bool EventMessage(BaseObjectCreationExpressionSyntax obj)
    {
        var target=obj is ObjectCreationExpressionSyntax typed ? typed.Type.ToString() :
            obj.FirstAncestorOrSelf<VariableDeclarationSyntax>()?.Type.ToString() ?? obj.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.ReturnType.ToString();
        if(obj is ImplicitObjectCreationExpressionSyntax && obj.Parent is ArgumentSyntax && Model!=null)
            target=Model.GetTypeInfo(obj).ConvertedType?.ToDisplayString();
        return target?.Split('.').Last()=="RunEvent" && obj.ArgumentList?.Arguments.Any(a=>Message(a.Expression))==true;
    }

    private bool AddressOrError(LiteralExpressionSyntax literal) =>
        literal.Token.Value is string text && (text.StartsWith("https://", StringComparison.Ordinal) ||
            literal.Ancestors().OfType<ObjectCreationExpressionSyntax>().Any(creation=>creation.Type.ToString().EndsWith("Exception",StringComparison.Ordinal) && creation.Type.ToString().Split('.').Last() is not ("ArgumentNullException" or "ArgumentOutOfRangeException" or "ObjectDisposedException") &&
                (text.Any(char.IsWhiteSpace) || text.Any(char.IsLetter) && literal.Parent is ArgumentSyntax arg && creation.ArgumentList?.Arguments.FirstOrDefault()==arg)));

    // Command vocabulary compared or looked up in the CLI or the host's dispatch.
    private bool CommandWord(LiteralExpressionSyntax literal)
    {
        bool cliProject = file.StartsWith("core/SyncShark.Cli/", StringComparison.Ordinal);
        bool hostProject = file.StartsWith("core/SyncShark.Host/", StringComparison.Ordinal);
        return literal.Token.Value is string word && words?.Contains(word)==true &&
            (cliProject || hostProject && literal.Ancestors().OfType<TypeDeclarationSyntax>().Any(AnswersCalls)) &&
            (literal.Ancestors().Any(n=>n is CaseSwitchLabelSyntax or ConstantPatternSyntax or BinaryExpressionSyntax or SwitchExpressionArmSyntax) ||
            literal.Parent is ArgumentSyntax && literal.FirstAncestorOrSelf<InvocationExpressionSyntax>()?.Expression is MemberAccessExpressionSyntax lookup && lookup.Name.Identifier.ValueText is "Contains" or "IndexOf" or "TryGetValue" or "ContainsKey");
    }

    // HostApi, and each type that answers one of its calls with an ApiResult.
    private static bool AnswersCalls(TypeDeclarationSyntax type) => type.Identifier.ValueText == nameof(SyncShark.Host.HostApi) ||
        type.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name => name.Identifier.ValueText == nameof(SyncShark.Cli.Shared.Api.ApiResult));

    private static bool InlineLimit(LiteralExpressionSyntax literal)
    {
        if(literal.Token.Value is int or long or float or double or decimal)
        {
            if(literal.Ancestors().OfType<InvocationExpressionSyntax>().Any(i=>i.Expression is MemberAccessExpressionSyntax a && a.Name.Identifier.ValueText is "Delay" or "Sleep" or "FromMilliseconds" or "FromSeconds" or "FromMinutes")) return true;
            // Only a literal used as the threshold is an inline limit; a unit factor inside computed backoff is not.
            ExpressionSyntax operand=literal;
            while(operand.Parent is ParenthesizedExpressionSyntax paren) operand=paren;
            var comparison=operand.Parent as BinaryExpressionSyntax;
            if(comparison?.OperatorToken.Text is (">=" or ">" or "<=" or "<" or "==" or "!=") && comparison.DescendantNodes().OfType<IdentifierNameSyntax>().Any(n=>Regex.IsMatch(n.Identifier.ValueText,"attempt|retr(y|ies)|timeout|backoff|delay",RegexOptions.IgnoreCase))) return true;
            if(operand.Parent is RelationalPatternSyntax && operand.FirstAncestorOrSelf<IsPatternExpressionSyntax>()?.Expression is {} tested &&
                tested.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(n=>Regex.IsMatch(n.Identifier.ValueText,"attempt|retr(y|ies)|timeout|backoff|delay",RegexOptions.IgnoreCase))) return true;
            var variable=literal.Ancestors().OfType<VariableDeclaratorSyntax>().FirstOrDefault()?.Identifier.ValueText;
            if(variable!=null && Regex.IsMatch(variable,"retry|retries|delay|backoff|timeout",RegexOptions.IgnoreCase)) return true;
        }
        return false;
    }

    private bool SettingDefault(LiteralExpressionSyntax literal) => FileName == "EngineSettings.cs" && literal.Parent is EqualsValueClauseSyntax &&
        literal.Token.Value is int or double;
}
