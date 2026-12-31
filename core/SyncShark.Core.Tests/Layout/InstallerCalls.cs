using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace SyncShark.Core.Tests.Layout;

/// <summary>The installer's file and native calls: each is allowed at one place, in the order of statements that makes it safe.</summary>
internal static class InstallerCalls
{
    internal const string SetupFiles = "../../Installer/SetupFileSystem.cs";
    internal const string SetupMessages = "../../Installer/SetupMessages.cs";

    // These compare whole statements, not names: what makes them safe is the check that stands before or after the call. Layout and comments do not count.
    internal static bool Write(SemanticModel model, SyntaxNode effect, IMethodSymbol method)
    {
        var owner = model.GetEnclosingSymbol(effect.SpanStart)?.ToDisplayString();
        return (owner, method.ToDisplayString()) switch
        {
            ("SetupFileSystem.OpenAncestry(string, bool, bool)", "System.IO.Directory.CreateDirectory(string)") =>
                effect.Parent?.Parent is IfStatementSyntax guard && guard.Parent?.Parent is WhileStatementSyntax &&
                SyntaxFactory.AreEquivalent(guard, SyntaxFactory.ParseStatement("if (create && !Exists(folder)) Directory.CreateDirectory(folder);")),
            ("SetupFileSystem.Delete()", "SetupFileSystem.MarkDeleted(bool)") =>
                effect.Parent?.Parent is BlockSyntax { Statements: [var mark, var dispose] } && mark == effect.Parent &&
                SyntaxFactory.AreEquivalent(effect, SyntaxFactory.ParseExpression("MarkDeleted(true)")) && SyntaxFactory.AreEquivalent(dispose, SyntaxFactory.ParseStatement("Dispose();")),
            ("SetupFileSystem.DeleteIfEmpty()", "SetupFileSystem.MarkDeleted(bool)") =>
                effect.Parent?.Parent is BlockSyntax { Statements: [var verify, var mark, ..] } && mark == effect.Parent &&
                SyntaxFactory.AreEquivalent(verify, SyntaxFactory.ParseStatement("Verify();")) && SyntaxFactory.AreEquivalent(effect, SyntaxFactory.ParseExpression("MarkDeleted(true)")) ||
                effect.Parent?.Parent is IfStatementSyntax restore && restore.Parent?.Parent is FinallyClauseSyntax &&
                SyntaxFactory.AreEquivalent(restore, SyntaxFactory.ParseStatement("if (!empty) MarkDeleted(false);")),
            _ => false
        };
    }

    internal static bool Entry(string name) => NativeCalls.WriteEntry(name) || name is "CreateFile" or "CreateFileW" or "ReOpenFile" or "DeviceIoControl";

    internal static bool Import(IMethodSymbol method, DllImportData import) =>
        import.ModuleName == "kernel32.dll" && NativeCalls.Entry(method, import) == method.Name && method.ContainingType.ToDisplayString() == "SetupFileSystem" &&
        method.DeclaredAccessibility == Accessibility.Private && method.ContainingType.GetMembers(method.Name).Length == 1 &&
        (method.Name == "CreateFile" || method.Name == "SetFileInformationByHandle" &&
        method.ReturnType.SpecialType == SpecialType.System_Boolean && method.Parameters is [
            { RefKind: RefKind.None } file, { RefKind: RefKind.None, Type.SpecialType: SpecialType.System_Int32 },
            { RefKind: RefKind.None, Type.SpecialType: SpecialType.System_IntPtr }, { RefKind: RefKind.None, Type.SpecialType: SpecialType.System_UInt32 }] &&
        file.Type.ToDisplayString() == "Microsoft.Win32.SafeHandles.SafeFileHandle");

    private static bool Open(SyntaxNode call)
    {
        // The claim alone may create; delete and write access come only from the constructor modes.
        if (call.Parent is not AssignmentExpressionSyntax assignment ||
            assignment.Parent?.Parent is not BlockSyntax block) return false;
        var index = block.Statements.IndexOf((StatementSyntax)assignment.Parent);
        return block.Statements.Take(index).ToArray() is [.., var access, var delete, var write, var share] &&
            SyntaxFactory.AreEquivalent(access, SyntaxFactory.ParseStatement("uint access = ReadAttributes | GenericRead;")) &&
            SyntaxFactory.AreEquivalent(delete, SyntaxFactory.ParseStatement("if (mutable || writable) access |= DeleteAccess;")) &&
            SyntaxFactory.AreEquivalent(write, SyntaxFactory.ParseStatement("if (writable) access |= GenericWrite;")) &&
            SyntaxFactory.AreEquivalent(share, SyntaxFactory.ParseStatement("FileShare share = claim ? FileShare.None : isDirectory ? FileShare.ReadWrite : FileShare.Read;")) &&
            SyntaxFactory.AreEquivalent(assignment, SyntaxFactory.ParseExpression(
                "handle = CreateFile(Path, access, (uint)share, IntPtr.Zero, (uint)(claim ? FileMode.OpenOrCreate : FileMode.Open), OpenReparsePoint | BackupSemantics, IntPtr.Zero)"));
    }

    internal static bool Safe(SemanticModel model, IInvocationOperation call, DllImportData data, string name, string file)
    {
        bool At(int index, Func<uint, bool> accepts) => NativeCalls.At(model, call, index, accepts);
        if (file != Path.GetFileName(SetupFiles) || !Import(call.TargetMethod, data)) return false;
        if (model.GetEnclosingSymbol(call.Syntax.SpanStart) is not IMethodSymbol site ||
            site.MethodKind != MethodKind.Constructor && call.Arguments is not [{ Value: IFieldReferenceOperation { Field.Name: "handle", Instance: IInstanceReferenceOperation } }, ..]) return false;
        // Windows SDK: FILE_FLAG_OPEN_REPARSE_POINT with optional BACKUP_SEMANTICS, and FILE_INFO_BY_HANDLE_CLASS.
        bool Matches(string expression) => SyntaxFactory.AreEquivalent(call.Syntax, SyntaxFactory.ParseExpression(expression));
        return (site.ToDisplayString(), name) switch
        {
            ("SetupFileSystem.SetupFileSystem(string, bool, bool, bool, bool, bool)", "CreateFile") => Open(call.Syntax) && At(5, n => n == 0x02200000),
            ("SetupFileSystem.Rename(string)", "SetFileInformationByHandle") => At(1, n => n == 3) &&
                Matches("SetFileInformationByHandle(handle, FileRenameInfo, buffer, (uint)bufferSize)") &&
                call.Syntax.Parent?.Parent is IfStatementSyntax { Parent: BlockSyntax { Statements: [.., var rename, _, var verify] } } check &&
                check == rename && SyntaxFactory.AreEquivalent(verify, SyntaxFactory.ParseStatement("Verify();")),
            ("SetupFileSystem.MarkDeleted(bool)", "SetFileInformationByHandle") => At(1, n => n == 4) &&
                Matches("SetFileInformationByHandle(handle, FileDispositionInfo, buffer, sizeof(int))") &&
                call.Syntax.Parent?.Parent is IfStatementSyntax { Parent: BlockSyntax { Statements: [var flag, var mark] } } disposition &&
                disposition == mark && SyntaxFactory.AreEquivalent(flag, SyntaxFactory.ParseStatement("Marshal.WriteInt32(buffer, delete ? 1 : 0);")),
            _ => false
        };
    }
}
