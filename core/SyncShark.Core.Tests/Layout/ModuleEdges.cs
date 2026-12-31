using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SyncShark.Core.Tests.Layout;

/// <summary>Which module may use which member of another module.</summary>
internal static class ModuleEdges
{
    internal static IEnumerable<string> Faults(SyntaxNode node, ISymbol symbol, INamedTypeSymbol type, string module, string file)
    {
        var target = CoreLayoutChecks.Module(type); var name = symbol.Name; var member = symbol is not INamedTypeSymbol;
        if (target == "Contracts" && type.Name == "PairDef" && name == "Provider" &&
            module is "Decide" or "LocalFeed" or "RemoteFeed" or "Act" or "Loop" or "Repair")
            yield return $"C6 {module} -> PairDef.Provider";
        // The Windows entry point owns the real sender's account source. The fake senders supply their own.
        if (module == "Host" && file == "Program.cs" && type.Name == "Host" && name == "Sender" &&
            node.FirstAncestorOrSelf<AssignmentExpressionSyntax>() is { } assignment &&
            !assignment.Right.DescendantNodes().OfType<PrefixUnaryExpressionSyntax>().Any(n => n.IsKind(SyntaxKind.LogicalNotExpression) &&
                n.Operand is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "IsGoogle" } }))
            yield return "C3 device history sender includes non-Dropbox accounts";
        if (target == "Dropbox" && type.Name == "LoopbackReturn" && name == "StartBrowser" &&
            (module, file) is not (("Dropbox", "SignInCallback.cs") or ("Host", "GoogleAccounts.cs")))
            yield return "C3 browser launch outside sign-in";
        // Inactive until the Windows SDK target supplies the WinRT symbols to this compilation.
        if (type.Name == "StorageProviderSyncRootManager" && type.ContainingNamespace.ToDisplayString() == "Windows.Storage.Provider" && member && !(module == "LocalFeed" && file == "CloudFiles.cs")) yield return "C3 sync root declaration owner";
        if (target == "LocalFeed" && type.Name == "CloudFiles" && member && module == "LocalFeed" && file != "CloudFiles.cs" && !CloudAccess(module, name)) yield return $"C3 {module} -> CloudFiles.{name}";
        if (symbol is IMethodSymbol)
        {
            if ((type.Name is "Decider" or "Actor") && target != module && module != "Loop") yield return "C2 entry point";
            if (type.Name == "RecycleBin" && name == "TrimAsync" && !(module == "Act" && file == "LocalWrites.cs")) yield return "C2 recycle trim";
            if (type.Name == "IRemoteWriter" && module != "Act") yield return "C3 remote write";
            if (type.Name == "IBaseStore" && module != "Act") yield return "C4 base write";
        }
        if (module is "LocalFeed" or "RemoteFeed" or "Repair" && member && (target is "Decide" or "Act" || type.Name is "IBaseStore" or "IRemoteWriter" or "IPairStore" || type.Name == "IObservedStore" && !Observed(module, name) && !LocalListing(module, type.Name, name, member, file, node))) yield return $"C5 observer -> {name}";
        if (target == "Dropbox" && type.Name == "DropboxApi" && member && module != "Dropbox" &&
            !(module == "Host" && file == "Commands.cs" && name is ".ctor" or "CreateAccountScope" or "WithBearer" or "SendAsync") &&
            (module, name) is not ("Android", ".ctor"))
            yield return $"C3 Dropbox request outside adapter: {name}";
        if (target == "Contracts" && type.Name == "IRemoteReader" && member && !Reader(module, name, file)) yield return $"C6 reader -> {name}";
        if (target != "" && module != target && !Allowed(module, target, type.Name, name, member, file, node)) yield return $"C6 {module} -> {type.Name}.{name}";
    }

    private static bool Reader(string module, string name, string file = "") => module switch
    {
        "Act" => name is "RootIdAsync" or "ReadOneAsync" or "Clock" or "DownloadAsync" or "LastDeletionAsync" or "NewHash" or "ChildrenAsync" or "WithTransferAsync" || file == "ActivityFolder.cs" && name is "ContinueAsync" or "WaitForChangeAsync",
        "Repair" => name is "For" or "ValidateListing" or "ListAsync" or "ReadOneAsync" or "RootIdAsync" or "ChildrenAsync",
        "Host" => name is "RootIdAsync" or "ChildrenAsync" || (file, name) == ("HostProviders.cs", "ForObserver"),
        "RemoteFeed" => name is "RootIdAsync" or "ContinueAsync" or "WaitForChangeAsync", "Loop" => name is "Clock" or "RootIdAsync" or "ContinueAsync", _ => module is "Dropbox" or "Contracts"
    };
    private static bool Observed(string module, string name) => name switch
    {
        "RecoveryAsync" => module == "Act",
        "ApplyRemoteAsync" => module == "RemoteFeed", "ApplyLocalAsync" => module == "LocalFeed",
        "ForgetLocalCursorAsync" or "PinnedAncestorAsync" => module == "Loop", "OnlineOnlyListAsync" => module == "Host",
        "OpenRepairAsync" => module == "Repair", _ => true
    };

    // The engine's local feed and Android's recorder each list an unread folder through the store's session of a scan. They store the side of their own
    // device alone there: nothing they stage or complete may speak for Dropbox, where a missing name would count as deleted. They open the session for
    // one named folder: without a name the session stands for the whole pair, and everything that this listing did not find would count as deleted.
    // The recorder keeps its open sessions in a field, so it names their type outside its two methods as well.
    private static bool LocalListing(string from, string type, string name, bool member, string file, SyntaxNode? site) =>
        site != null && (from, file, site.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText) switch {
            ("LocalFeed", "PageObserver.cs", "WalkFolders") => true,
            ("Android.Storage", "ObservationRecorder.cs", var method) => !member || (method, name) is ("List", "OpenRepairAsync" or "AddLocalAsync") or ("Record", "AddLocalAsync" or "MergeAsync"),
            _ => false } && (type, name) switch {
            ("IObservedStore", "OpenRepairAsync") => site.Parent?.Parent is InvocationExpressionSyntax { ArgumentList.Arguments: [_, { NameColon: null } first, { NameColon: null } range, ..] } && first.Expression.IsKind(SyntaxKind.FalseLiteralExpression)
                && range.Expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "PathNames" }, Name.Identifier.ValueText: "Key" } },
            ("IRepairSession", "AddLocalAsync") => true,
            ("IRepairSession", "MergeAsync") => site.Parent?.Parent is InvocationExpressionSyntax { ArgumentList.Arguments: [_, { NameColon: null } remoteComplete, ..] } && remoteComplete.Expression.IsKind(SyntaxKind.FalseLiteralExpression),
            _ => type == "IRepairSession" && !member };

    private static bool Allowed(string from, string to, string type, string name, bool member, string file, SyntaxNode? site = null)
    {
        // The Google transport permissions belong to these two source files, not to any file sharing their name.
        if (from == "Google" && to == "Dropbox" && file == "DriveApi.cs") return type switch {
            "Connections" => !member || name is "IsGoogle" or "GoogleService",
            "ProviderActivityStream" => !member || name == ".ctor",
            "ResponseStream" => !member || name == "OrdinaryAllowance",
            _ => false };
        if (from == "Google" && to == "Dropbox" && file == "DriveMedia.cs") return type switch {
            "TransferSlots" => !member || name is ".ctor" or "AdmitAsync" or "Finished" or "SlowDown",
            "ResponseStream" => !member || name == "Open",
            "BodyOutcome" => !member || name == "Completed",
            _ => false };
        if (from.StartsWith("Android", StringComparison.Ordinal)) return AndroidEdges.Allowed(from, to, type, name, member) || to == "Store" && LocalListing(from, type, name, member, file, site);
        if (from == "Google") return to == "Contracts" || to == "Dropbox" && type switch {
            "SignIn" => !member || name == "CreatePkceFlow",
            "LoopbackReturn" => !member || name == "ReceiveAsync",
            _ => false };
        if (to == "Google") return from == "Host" && file == "GoogleAccounts.cs" && type switch {
            "GoogleSignIn" => !member || name is ".ctor" or "AuthorizeAsync" or "OpenAsync",
            "DriveApi" => !member || name is ".ctor" or "AccountAsync" or "FoldersAsync" or "Bind" or "NewHash",
            _ => false };
        if (from == "Act" && to == "LocalFeed" && file == "RecycleBin.cs")
        {
            if (type == "IdentityPaths") return !member || name == "FinalPath";
            if (type == "DirectoryIdentity") return !member || name == "VolumeSerialNumber";
        }
        if (to == "Store" && type == "Db" && name == "CanRetryStartup") return from == "Host" && file == "Host.cs";
        if (to == "Contracts" || DriveEdge(from,to,type,name,member,file)) return true;
        if (from == "Host" && file == "HostApi.Backup.cs" && to == "Store" && type == "SettingsBackup") return !member || name is "WriteAsync" or "ReadAsync" or "Validate";
        if (from == "Host" && file == "HostApi.Backup.cs" && to == "Act" && type == "SelectedFiles") return !member || name == "Export";
        if(to=="LocalFeed" && type=="LocalChildren")return (!member || name=="In") && (from=="Act" && file=="SelectedUpload.cs" || from=="Host" && file=="PairChildren.cs");
        if(to=="Act" && type=="AccountActions")return from=="Host" && (file=="DropboxRouteCalls.cs" ? !member || name is "Files" or "RouteFiles" : file=="FolderEdits.cs" ? !member || name=="CreateFolderAsync" : file.StartsWith("AccountFileActions",StringComparison.Ordinal) && (!member || name==".ctor" && file=="AccountFileActions.cs" || name is "Files" or "Stat" or "Root" or "Delete" or "Preview" or "Download" or "Upload"));
        if (to == "Act" && type == "ExplorerMarks") return from == "Loop" && (file == "PairLoop.cs" ? !member || name == "Pin" : file == "PairLoop.Ranges.cs" && (!member || name is "ReconcilePin" or "MarkAgreedRoot"));
        if (to == "Store" && type == "NoticeStore") return from == "Host" && (file, name) is ("NoticeLists.cs", "NoticesAsync" or "NoticeCountsAsync") or ("PairReads.cs", "NoticeCountsAsync") or ("ActivitySender.cs", "Report");
        if (to == "LocalFeed" && type == "ReadOplock")
        {
            // Act receives the native proof; only the source factory may hand it to the read stream.
            if (from != "Act" || site?.FirstAncestorOrSelf<TypeDeclarationSyntax>()?.Identifier.ValueText + ".cs" != file) return false;
            var owner = site?.FirstAncestorOrSelf<MemberDeclarationSyntax>();
            return (file, owner) switch {
                ("LocalWrites.cs", MethodDeclarationSyntax m) when m.Identifier.ValueText == "SourceFile" => member ? name is "Verify" or "Dispose" : site is IdentifierNameSyntax { IsVar: true },
                _ => false };
        }
        if (to == "LocalFeed" && type == "CloudFiles") return (from is "Host" or "Loop" or "Repair" or "Act") && (!member || CloudAccess(from, name));
        if (from == "Host" && file == "Render.cs" && to == "LocalFeed" && type == "LocalStat") return !member || name == "Read";
        if (to == "Store" && type == "IObservedStore") return (from is "Act" or "Loop" or "Repair" or "LocalFeed" or "RemoteFeed") && (!member || Observed(from, name) || LocalListing(from, type, name, member, file, site)) || from == "Host" && (!member || file is ("Render.cs" or "NoticeLists.cs") && name is "SubtreeAsync" or "OnlineOnlyListAsync" || (file, name) == ("GoogleAccounts.cs", "RemoteRowsAsync")) || (from, file, name) == ("Act", "Actor.Unread.cs", "ApplyLocalAsync");
        return from switch
        {
            "Act" => to == "Store" && type is "IBaseStore" or "Recorded" or "RecordKind" || to == "LocalFeed" && type is "LocalStat" or "LocalWalk" or "WalkBatch" or "LocalNative" or "HeldInfo" || to == "LocalFeed" && (type == "DriveIdentity" && (!member || name == "ToExtendedWindowsPath") || file == "LocalWrites.cs" && (type, name) is ("DriveIdentity", "Open" or "Read") or ("DirectoryIdentity", "FileId" or "FileIdHigh" or "VolumeSerialNumber")),
            "Repair" => to == "Store" && type == "IRepairSession", "LocalFeed" => to == "Store" && LocalListing(from, type, name, member, file, site),
            "Loop" => to is "Repair" or "RemoteFeed" || to == "Decide" && type is "Decider" or "DecideInput" or "RenameChecks" || to == "Act" && type == "Actor" || to == "Store" && (type is "Db" or "IPairStore" or "DueBatch" or "MoveMatch" or "DirtyKey" or "RecordKind" || type == "IBaseStore" && !member),
            "Host" => to is "Dropbox" or "Shared" || to == "Decide" && type == "RenameChecks" || to == "Loop" && type is "PairLoop" or "PairStatus" || to == "Act" && (type is "ActivityFolder" or "DeviceStore" || type == "LocalWrites" && file == "Host.cs" && (!member || name == ".ctor") || type == "RecycleRefusal" && (!member || (file, name) is ("Commands.cs", "Delete") or ("Render.cs", "BoundHash") or ("NoticeLists.cs", "BoundHash")) || type == "StageSweep" && file == "Host.cs" && (!member || name == "RecycleAsync") || type == "DownloadNote" && file == "Host.cs" && (!member || name == "Clear")) || to == "LocalFeed" && type == "VolumeFeed" || to == "Store" && (type == "Db" && (!member || name is "OpenAsync" or "DisposeAsync" or "Base" or "Pairs" or "Notices" or "Observed" or "FixWindowsNames" or "AppSettings" or "OpenExistingAsync" || name == "PruneRecoveryAsync" && file is "Host.cs" or "HostApi.cs") || type is "IPairStore" or "Notice" || type == "AppSettingsEdits" && name == "SetAppSettingsAsync"),
            "Cli" => to == "Shared", _ => false
        };
    }

    // Native entry names are also the edge vocabulary; Binding is the typed root-info read.
    internal static string CloudEntry(string name) => name switch
    {
        "Register" or "Unregister" or "CfConnectSyncRoot" or "CfDisconnectSyncRoot" => "Host",
        "CfCreatePlaceholders" or "CfConvertToPlaceholder" or "CfUpdatePlaceholder" or "CfSetPinState" or "CfSetInSyncState" or "CfHydratePlaceholder" or "CfExecute" or "CfReportProviderProgress" => "Act",
        "CfGetSyncRootInfoByPath" or "Binding" => "Binding", "CfGetPlaceholderInfo" or "CfGetPlaceholderStateFromAttributeTag" or "IsInSync" => "Info", _ => ""
    };

    private static bool CloudAccess(string module, string name) => CloudEntry(name) switch
    {
        "Binding" => module is "Loop" or "Repair" or "LocalFeed" or "Host",
        "Info" => module is "LocalFeed" or "Act", "Host" => module == "Host", "Act" => module == "Act",
        _ => false
    };

    private static bool DriveEdge(string from,string to,string type,string name,bool member,string file) {
        if (from=="DriveMount" && to=="Shared") return true; // Same typed pipe client boundary as the CLI.
        if (to=="Act" && (from,file) is ("Shared","DriveProgram.cs") or ("Host","HostApi.DrivePeer.cs") or
            ("DriveMount","DriveOperations.cs" or "WinFspInstaller.cs")) {
            if (type=="SelectedFiles") return !member || name=="OpenFile";
            if (type=="DirectoryChain") return !member || name==".ctor";
        }
        if (to=="Act" && type=="DriveImages") return (from,file) switch {
            ("DriveMount","DriveClient.cs") => !member || name is "NewBody" or "KeepFailedSave",
            ("DriveMount","WinFspInstaller.cs") or ("Host","HostDrives.cs") => !member || name=="NewRun",
            ("Host","HostApi.DrivePeer.cs") => !member || name=="Body",
            ("Host","HostDrives.Notices.cs") => !member || name is "Root" or "ReadFailedSaves",
            _ => false };
        if (from!="Act" || to!="LocalFeed") return false;
        return (file,type) switch {
            ("NativeWrites.cs","IoStatusBlock") => !member,
            ("HeldTarget.cs","DriveIdentity") => !member || name=="Open",
            ("LocalWrites.cs","IdentityPaths") => !member || name=="FinalPath",
            ("DriveImages.Validation.cs","DriveIdentity") => !member || name=="Open",
            ("DriveImages.Validation.cs","IdentityPaths") => !member || name=="FinalPath",
            ("DirectoryChain.cs" or "SelectedFiles.OpenFile.cs","DriveIdentity") => !member || name=="Basic",
            ("DirectoryChain.cs","ByHandleFileInformation") => !member || name=="FileAttributes",
            ("SelectedFiles.OpenFile.cs","ByHandleFileInformation") => !member || name is "FileAttributes" or "NumberOfLinks",
            _ => false
        };
    }

    /// <summary>Answers the table must keep, at the edges a wrong row would open.</summary>
    internal static void Probe(List<string> faults)
    {
        if (!Allowed("Host", "Store", "Db", "CanRetryStartup", true, "Host.cs") || Allowed("Host", "Store", "Db", "CanRetryStartup", true, "HostApi.cs") ||
            Allowed("Loop", "Store", "Db", "CanRetryStartup", true, "PairLoop.cs")) faults.Add("Startup storage ownership");
        foreach (var (type, member) in new[] { ("DriveApi", ".ctor"), ("DriveApi", "AccountAsync"), ("DriveApi", "FoldersAsync"), ("DriveApi", "Bind"), ("DriveApi", "NewHash"),
            ("GoogleSignIn", ".ctor"), ("GoogleSignIn", "AuthorizeAsync"), ("GoogleSignIn", "OpenAsync") })
            if (!Allowed("Host", "Google", type, member, true, "GoogleAccounts.cs") ||
                Allowed("Host", "Google", type, member, true, "Commands.cs") || Allowed("Dropbox", "Google", type, member, true, "GoogleAccounts.cs") ||
                Allowed("Host", "Google", type, "SendAsync", true, "GoogleAccounts.cs")) faults.Add($"Google boundary: {type}.{member}");
        if (!Allowed("Host", "Store", "IObservedStore", "RemoteRowsAsync", true, "GoogleAccounts.cs") || Allowed("Host", "Store", "IObservedStore", "RemoteRowsAsync", true, "Commands.cs"))
            faults.Add("Google Drive row lookup ownership");
        if (!CloudAccess("Act", "CfExecute") || CloudAccess("Host", "CfExecute") || CloudAccess("LocalFeed", "CfHydratePlaceholder") ||
            !CloudAccess("Host", "Register") || CloudAccess("Act", "Register") || !CloudAccess("Loop", "Binding") || !CloudAccess("Repair", "Binding") ||
            !Reader("Act", "ReadOneAsync") || Reader("Host", "ReadOneAsync") || !Reader("Host", "ChildrenAsync") || !Observed("Loop", "ForgetLocalCursorAsync") || Observed("Repair", "PinnedAncestorAsync") ||
            !Allowed("Host", "Store", "IObservedStore", "OnlineOnlyListAsync", true, "Render.cs") || Observed("LocalFeed", "OnlineOnlyListAsync") ||
            Allowed("Host", "LocalFeed", "LocalWalk", "WalkAsync", true, "Render.cs") || !Allowed("Host", "LocalFeed", "LocalStat", "Read", true, "Render.cs") ||
            Allowed("Host", "LocalFeed", "LocalStat", "Write", true, "Render.cs")) faults.Add("Online-only module boundaries");
        if (!Allowed("Act", "Store", "IObservedStore", "ApplyLocalAsync", true, "Actor.Unread.cs") || Allowed("Act", "Store", "IObservedStore", "ApplyLocalAsync", true, "Actor.cs")) faults.Add("Local facts have two writers in Act");
        if (Allowed("Host", "LocalFeed", "LocalChildren", "In", true, "Host.Children.cs")) faults.Add("Pair children ownership");
        if (Allowed("Host","Act","AccountActions","RouteFiles",true,"AccountFileActions.cs") ||
            !Allowed("Host","Act","AccountActions","RouteFiles",true,"DropboxRouteCalls.cs")) faults.Add("Dropbox route file ownership");
        if (Allowed("Host","Act","SelectedFiles","Export",true,"HostApi.cs") || Allowed("Host","Act","SelectedFiles","Upload",true,"HostApi.Backup.cs") ||
            Allowed("Host","Store","SettingsBackup","ReadAsync",true,"HostApi.cs") || Allowed("Host","Store","SettingsFile","Read",true,"HostApi.Backup.cs")) faults.Add("Settings backup ownership");
        if (!Reader("Act","ContinueAsync","ActivityFolder.cs") || !Reader("Act","WaitForChangeAsync","ActivityFolder.cs") || Reader("Act","ContinueAsync","Actor.cs") ||
            Reader("Act","WaitForChangeAsync","AccountActions.cs") || Reader("Act","ListAsync","ActivityFolder.cs") || Reader("Host","WaitForChangeAsync","ActivitySender.cs") ||
            !Allowed("Host","Act","ActivityFolder","WriteAsync",true,"ActivitySender.cs") || !Allowed("Host","Act","DeviceStore","Clear",true,"DeviceHistory.cs") ||
            Allowed("Loop","Act","ActivityFolder","WriteAsync",true,"PairLoop.cs") || Allowed("Loop","Act","DeviceStore","Clear",true,"PairLoop.cs")) faults.Add("Device history ownership");
        if (Allowed("Host","Act","DownloadNote","Clear",true,"HostApi.cs") || Allowed("Host","Act","DownloadNote","Write",true,"Host.cs")) faults.Add("Download note ownership");
        if (!Allowed("Loop", "Act", "ExplorerMarks", "Pin", true, "PairLoop.cs") || Allowed("Loop", "Act", "ExplorerMarks", "Pin", true, "PairLoop.Ranges.cs") ||
            !Allowed("Loop", "Act", "ExplorerMarks", "ReconcilePin", true, "PairLoop.Ranges.cs") || Allowed("Loop", "Act", "ExplorerMarks", "ReconcilePin", true, "PairLoop.cs") ||
            !Allowed("Loop", "Act", "ExplorerMarks", "MarkAgreedRoot", true, "PairLoop.Ranges.cs") || Allowed("Loop", "Act", "ExplorerMarks", "MarkAgreedRoot", true, "PairLoop.cs") ||
            Allowed("Loop", "Act", "ExplorerMarks", "Badge", true, "PairLoop.Ranges.cs")) faults.Add("Explorer marks ownership");
        if (!Allowed("Host", "Store", "NoticeStore", "NoticesAsync", true, "NoticeLists.cs") || Allowed("Host", "Store", "NoticeStore", "NoticesAsync", true, "PairReads.cs") ||
            !Allowed("Host", "Store", "NoticeStore", "NoticeCountsAsync", true, "NoticeLists.cs") || !Allowed("Host", "Store", "NoticeStore", "NoticeCountsAsync", true, "PairReads.cs") ||
            Allowed("Host", "Store", "NoticeStore", "NoticeCountsAsync", true, "HostApi.cs") || Allowed("Host", "Store", "NoticeStore", ".ctor", true, "NoticeLists.cs") ||
            !Allowed("Host", "Store", "NoticeStore", "Report", true, "ActivitySender.cs") || Allowed("Host", "Store", "NoticeStore", "Report", true, "HostApi.cs") || Allowed("Host", "Store", "NoticeStore", "NoticesAsync", true, "ActivitySender.cs")) faults.Add("Notice reads ownership");
        if (!Allowed("Host", "Act", "AccountActions", ".ctor", true, "AccountFileActions.cs") || Allowed("Host", "Act", "AccountActions", ".ctor", true, "AccountFileActions.Content.cs") ||
            !Allowed("Host", "Act", "AccountActions", "CreateFolderAsync", true, "FolderEdits.cs") || Allowed("Host", "Act", "AccountActions", "CreateFolderAsync", true, "AccountFileActions.cs")) faults.Add("Account actions ownership");
        if (DriveEdge("DriveMount","Store","Db","OpenAsync",true,"DriveClient.cs") ||
            DriveEdge("Shared","Act","SelectedFiles","Export",true,"DriveProgram.cs") ||
            DriveEdge("Host","Act","DriveImages","KeepFailedSave",true,"HostDrives.Notices.cs")) faults.Add("Drive ownership boundaries");
    }
}
