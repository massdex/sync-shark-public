using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace SyncShark.Core.Tests.Layout;

/// <summary>Which native entry points may be declared, and with which constant arguments they may be called.</summary>
internal static class NativeCalls
{
    internal static IEnumerable<string> Faults(SemanticModel model, SyntaxNode node, string module, string file, bool installer)
    {
        if (node is MethodDeclarationSyntax decl && model.GetDeclaredSymbol(decl) is IMethodSymbol method && method.GetDllImportData() is {} import &&
            (module == "Contracts" || (IsCloudImport(method, import) && !(module == "LocalFeed" && file == "CloudFiles.cs" && method.ContainingType.Name == "CloudFiles" && ModuleEdges.CloudEntry(Entry(method, import)) != "")) || WriteEntry(Entry(method, import)) && (module != "Act" || file != "NativeWrites.cs") &&
            !(module == "Store" && file == "SettingsFile.cs" && method.ContainingType.Name == "SettingsFile" && method.DeclaredAccessibility == Accessibility.Private && Entry(method, import) == "MoveFileExW") &&
            !(installer && file == Path.GetFileName(InstallerCalls.SetupFiles) && InstallerCalls.Import(method, import)))) yield return "C3 native declaration";
        if (node is InvocationExpressionSyntax call && model.GetOperation(call) is IInvocationOperation invoke && !SafeNative(model, invoke, file, installer)) yield return "C3 native arguments";
        // A method group would escape the checked call site.
        if (installer && node is SimpleNameSyntax && model.GetSymbolInfo(node).Symbol is IMethodSymbol m && m.GetDllImportData() is {} native && InstallerCalls.Entry(Entry(m, native)) &&
            node.Parent is not InvocationExpressionSyntax) yield return "C3 native arguments";
    }

    internal static string Entry(IMethodSymbol m, DllImportData data) => data.EntryPointName ?? m.Name;

    private static bool IsCloudImport(IMethodSymbol method, DllImportData data) =>
        string.Equals(Path.GetFileNameWithoutExtension(data.ModuleName), "cldapi", StringComparison.OrdinalIgnoreCase) || Entry(method, data).StartsWith("Cf", StringComparison.Ordinal);

    internal static bool WriteEntry(string name) => name is "SetFileInformationByHandle" or "NtSetInformationFile" or "CreateDirectoryW" or "MoveFileExW" or "DeleteFileW" or "RemoveDirectoryW" or "WriteFile" or "SetFileTime";

    private static bool SafeNative(SemanticModel model, IInvocationOperation call, string file, bool installer)
    {
        var m = call.TargetMethod; var data = m.GetDllImportData();
        var name = data is null ? m.ContainingType.Name + "." + m.Name : Entry(m, data);
        if (file == "NativeWrites.cs" && m.ContainingType.Name == "NativeWrites") return true;
        bool At(int index, Func<uint, bool> accepts) => NativeCalls.At(model, call, index, accepts);
        bool Access(uint n) => (n & ~0x801000A1u) == 0;
        bool Control(uint n) => n is 0x000900f4 or 0x000900bb or 0x000903ab ||
            n == 0x00090240 && file == "ReadOplock.cs" && m.Name == "DeviceIoControlOverlapped" && m.ContainingType.ToDisplayString() == "SyncShark.Core.LocalFeed.LocalNative" &&
            model.GetEnclosingSymbol(call.Syntax.SpanStart) is IMethodSymbol { MethodKind: MethodKind.Constructor } owner && owner.ContainingType.ToDisplayString() == "SyncShark.Core.LocalFeed.ReadOplock";
        if (installer && data != null && InstallerCalls.Entry(name)) return InstallerCalls.Safe(model, call, data, name, file);
        return name switch
        {
            "CreateFile" or "CreateFileW" => At(1, Access) && At(4, n => n == 3) && At(5, n => (n & 0x04000000) == 0),
            "NtOpenFile" => At(1, Access) && At(5, n => (n & 0x1000) == 0),
            "OpenFileById" => At(2, Access) && At(5, n => (n & 0x04000000) == 0),
            "LocalNative.Open" => At(1, Access), "DeviceIoControl" or "JournalDevice.ReadPageAsync" => At(1, Control), _ => true
        };
    }

    /// <summary>Whether the argument is a constant, or a choice of constants, that the test accepts.</summary>
    internal static bool At(SemanticModel model, IInvocationOperation call, int index, Func<uint, bool> accepts) =>
        call.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == index) is {} arg && Leaves(model, arg.Value, accepts, new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default));

    private static bool Leaves(SemanticModel model, IOperation value, Func<uint, bool> accepts, HashSet<ILocalSymbol> visited)
    {
        if (value.ConstantValue is { HasValue: true, Value: {} v }) return accepts(unchecked((uint)Convert.ToInt64(v)));
        if (value is IConversionOperation conv) return Leaves(model, conv.Operand, accepts, visited);
        if (value is IConditionalOperation cond && cond.WhenFalse is {} other) return Leaves(model, cond.WhenTrue, accepts, visited) && Leaves(model, other, accepts, visited);
        if (value is IBinaryOperation { OperatorKind: BinaryOperatorKind.Or } op) return Leaves(model, op.LeftOperand, accepts, visited) && Leaves(model, op.RightOperand, accepts, visited);
        if (value is IParameterReferenceOperation par) return par.Parameter.ContainingSymbol is IMethodSymbol owner && (owner.ContainingType.Name, owner.Name, par.Parameter.Ordinal) is ("JournalDevice", "ReadPageAsync", 1) or ("LocalNative", "Open", 1);
        if (value is ILocalReferenceOperation local && visited.Add(local.Local) && local.Local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: {} init } && model.GetOperation(init) is {} initial)
        {
            var ok = Leaves(model, initial, accepts, visited); visited.Remove(local.Local); return ok;
        }
        return false;
    }
}
