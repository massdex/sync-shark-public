using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace SyncShark.Core.Tests.Layout;

/// <summary>Which code may change files: only the modules and the named owners below.</summary>
internal static class FileWrites
{
    internal static IEnumerable<string> Faults(SemanticModel model, SyntaxNode node, ISymbol symbol, INamedTypeSymbol type, string module, string file, bool installer)
    {
        var name = symbol.Name;
        if (module is "Act" or "Android.Storage" or "Android.Update" || module == "Dropbox" && file is "Connections.cs" or "CredentialStore.cs" || module == "Shared" && file == "LogFiles.cs" ||
            module == "Store" && file == "SettingsFile.cs") yield break;
        if (symbol is IPropertySymbol { SetMethod: not null } && type.ContainingNamespace.ToDisplayString() == "System.IO" && type.Name is "FileSystemInfo" or "FileInfo" or "DirectoryInfo" &&
            node.Ancestors().OfType<AssignmentExpressionSyntax>().Any(assign => assign.Left == node || assign.Left is MemberAccessExpressionSyntax access && access.Name == node)) yield return $"C3 file property {name}";
        if (symbol is not IMethodSymbol m) yield break;
        var updateWrite = module == "Shared" && (type.Name, name) is ("SetupFileSystem", "Delete") or
            ("ReleaseUpdates", "CreateDirectory") or ("FileSystemAclExtensions", "SetAccessControl");
        var setupWrite = installer && type.ToDisplayString() == "SetupFileSystem" &&
            name is "MarkDeleted" or "Delete" or "DeleteIfEmpty" or "Rename";
        if (!(setupWrite || updateWrite || FileWrite(model, node, m)) || DriveWrite(module, file, m) || StoreFolder(module, file, node, m) || UpdaterWrite(model, module, node, m) || RetentionWrite(model, module, node, m)) yield break;
        var effect = node is BaseObjectCreationExpressionSyntax ? node : node.FirstAncestorOrSelf<InvocationExpressionSyntax>();
        if (installer && file == Path.GetFileName(InstallerCalls.SetupFiles) && effect is not null && InstallerCalls.Write(model, effect, m)) yield break;
        yield return $"C3 file write {m}";
    }

    private static string? Owner(SyntaxNode node) => node.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText;

    // Host makes only the folder its database lives in.
    private static bool StoreFolder(string module, string file, SyntaxNode node, IMethodSymbol m) =>
        (module, file, Owner(node), m.ContainingType.Name, m.Name) == ("Host", "Host.cs", "OpenStore", "Directory", "CreateDirectory");

    // The updater writes only files that did not exist, seals its launch folder, and removes what its own attempts left.
    private static bool UpdaterWrite(SemanticModel model, string module, SyntaxNode node, IMethodSymbol m) => module == "Shared" &&
        Path.GetRelativePath(CoreLayoutChecks.Arguments.Root, model.SyntaxTree.FilePath).Replace('\\', '/') == "core/SyncShark.Cli/Shared/Update/ReleaseUpdates.cs" &&
        (Owner(node), m.ContainingType.Name, m.Name) switch
        {
            ("DownloadAndLaunchAsync", "FileStream", ".ctor") => Constant(model, node, nameof(FileMode), (int)FileMode.CreateNew) && Constant(model, node, nameof(FileShare), (int)FileShare.None),
            ("DownloadAndLaunchAsync", "ReleaseUpdates", "CreateDirectory") or ("SealLaunchDirectory", "FileSystemAclExtensions", "SetAccessControl") or
                ("DeleteAttemptEntry" or "CleanCompleted", "SetupFileSystem", "Delete") => true,
            _ => false
        };

    // Log retention removes only expired logs and their activity companions, and only from this one method, not from another Prune beside it.
    private static bool RetentionWrite(SemanticModel model, string module, SyntaxNode node, IMethodSymbol m) => module == "Shared" &&
        Path.GetRelativePath(CoreLayoutChecks.Arguments.Root, model.SyntaxTree.FilePath).Replace('\\', '/') == "core/SyncShark.Cli/Shared/LogRetention.cs" &&
        model.GetEnclosingSymbol(node.SpanStart)?.ToDisplayString() == "SyncShark.Cli.Shared.LogRetention.Prune(string, System.TimeSpan, System.DateTimeOffset, " +
            "System.Action<System.Exception>, SyncShark.Core.Contracts.ILog?)" &&
        (m.ContainingType.Name, m.Name) switch
        {
            ("FileInfo", "Delete") => m.Parameters.Length == 0,
            ("File", "Delete") => m.Parameters is [{ Type.SpecialType: SpecialType.System_String }],
            _ => false
        };

    private static IEnumerable<IArgumentOperation>? Arguments(SemanticModel model, SyntaxNode node) => node is BaseObjectCreationExpressionSyntax
        ? (model.GetOperation(node) as IObjectCreationOperation)?.Arguments
        : node.FirstAncestorOrSelf<InvocationExpressionSyntax>() is {} call ? (model.GetOperation(call) as IInvocationOperation)?.Arguments : null;

    private static bool Constant(SemanticModel model, SyntaxNode node, string type, int value) =>
        Arguments(model, node)?.Any(a => a.Parameter?.Type.Name == type && a.Value.ConstantValue is { HasValue: true, Value: int actual } && actual == value) == true;

    private static bool FileWrite(SemanticModel model, SyntaxNode node, IMethodSymbol m)
    {
        if (m.ContainingNamespace.ToDisplayString() != "System.IO") return false;
        var type = m.ContainingType.Name;
        if (type == "StreamWriter" && m.MethodKind == MethodKind.Constructor) return m.Parameters.FirstOrDefault()?.Type.SpecialType == SpecialType.System_String;
        if (type is "FileSystemInfo" or "DirectoryInfo" or "FileInfo" && m.Name != "Open")
            return m.Name is "Delete" or "MoveTo" or "CopyTo" or "Replace" or "Create" or "CreateSubdirectory" or "CreateText" or "OpenWrite" or "AppendText" or "Encrypt" or "Decrypt" or "CreateAsSymbolicLink";
        if (type is "Directory" or "File" && (m.Name.StartsWith("Set", StringComparison.Ordinal) || m.Name.StartsWith("WriteAll", StringComparison.Ordinal) || m.Name.StartsWith("Append", StringComparison.Ordinal) || m.Name is "Move" or "Delete" or "Create" or "CreateText" or "CreateDirectory" or "Copy" or "Replace" or "OpenWrite" or "CreateSymbolicLink")) return true;
        if (!(type is "File" or "FileInfo" && m.Name is "Open" or "OpenHandle" || type == "FileStream" && m.MethodKind == MethodKind.Constructor)) return false;
        return !Constant(model, node, nameof(FileAccess), (int)FileAccess.Read);
    }

    // The separate mount owns writable file images and installer staging, not general host or store writes.
    private static bool DriveWrite(string module,string file,IMethodSymbol method) => (module,file,method.ContainingType.Name,method.Name) switch {
        ("DriveMount","DriveNode.cs" or "AccountVolume.Data.cs","File","Delete") => true,
        ("DriveMount","DriveNode.cs" or "AccountVolume.Data.cs","File","Open") =>
            method.Parameters.Select(p => p.Type.ToDisplayString()).SequenceEqual(
                new[] { "string", "System.IO.FileMode", "System.IO.FileAccess", "System.IO.FileShare" }),
        ("DriveMount","AccountVolume.Data.cs","File","SetLastWriteTimeUtc") => true,
        ("DriveMount","WinFspInstaller.cs","FileStream",".ctor") or ("DriveMount","WinFspInstaller.cs","File","Delete") => true,
        ("DriveMount","WinFspInstaller.cs" or "DriveNode.cs","Directory","Delete") or
        ("Host","HostDrives.cs","Directory","Delete") => method.Parameters.Length==1, // Never recursive cleanup.
        _ => false
    };
}
