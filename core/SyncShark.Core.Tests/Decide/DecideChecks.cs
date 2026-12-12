using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SyncShark.Core.Tests.Layout;
using SyncShark.Core.Decide;

namespace SyncShark.Core.Tests.Decide;

internal static class DecideChecks
{
    internal static readonly DateTimeOffset Stamp = DateTimeOffset.UnixEpoch.AddDays(1);
    internal static readonly ItemRow Synced = new("DIR/FILE", "Dir/File", "File", "File",
        new(false, 1, 3, Stamp.UtcTicks), new(false, "id", "rev", "base", 3, Stamp.ToUnixTimeSeconds()),
        new(false, 1, 3, Stamp.UtcTicks, "id", "rev", "base", 3, Stamp.ToUnixTimeSeconds()), 0, null);
    private static DecideInput Input(ItemRow row) => new(row, null, Stamp.AddDays(1), null, false, null, null, ".hop");
    internal static FirstSyncRange Whole(FirstRunPolicy differs = FirstRunPolicy.NewestWins, OneSidePolicy oneSide = OneSidePolicy.RespectDeletes) => new("", differs, oneSide);
    private static void Expect(DecideInput input, Op op, string? note = null, string? target = null)
    {
        var actual = Decider.For(input);
        Check.Require(actual == new Step(op, input.Row, target, note), $"Expected {op}/{note}/{target}, got {actual}");
    }

    public static Task Run()
    {
        var row = Synced;
        var local = row.Local!;
        var remote = row.Remote!;
        var pcEdit = local with { Size = local.Size + 1 };
        var cloudEdit = remote with { Hash = "edited", Modified = remote.Modified + 1 };
        var gone = row with { Local = null, Remote = null };
        Expect(Input(gone), Op.Record);
        Expect(Input(gone with { Base = null }), Op.Record);
        Expect(Input(row), Op.Record);
        Expect(Input(row with { Remote = remote with { Rev = "echo" } }), Op.Record);
        Expect(Input(row with { Local = pcEdit }), Op.Upload);
        Expect(Input(row with { Remote = cloudEdit }), Op.Download);
        Expect(Input(row with { Local = null }), Op.DeleteRemote);
        Expect(Input(row with { Local = null, Remote = cloudEdit }), Op.Download);
        Expect(Input(row with { Local = null, Remote = remote with { Id = "replacement" } }), Op.Download);
        Expect(Input(row with { Local = pcEdit, Remote = null }), Op.Upload);
        Expect(Input(row with { Local = local with { FileId = 2 }, Remote = null }), Op.Upload);
        var deletion = Input(row with { Remote = null });
        Expect(deletion, Op.NeedHash);
        Expect(deletion with { LocalHash = "edited" }, Op.Upload);
        Expect(deletion with { LocalHash = "base" }, Op.DeleteLocal);
        Expect(deletion with { Row = deletion.Row with { Base = row.Base! with { RemoteHash = null } } }, Op.DeleteLocal);
        var touched = Input(row with { Local = local with { MtimeTicks = local.MtimeTicks + 1 } });
        Expect(touched, Op.NeedHash);
        Expect(touched with { LocalHash = "base" }, Op.Record);
        Expect(touched with { LocalHash = "edited" }, Op.Upload);
        var again = touched with { First = Whole(FirstRunPolicy.DropboxWins) };
        Expect(again, Op.NeedHash);
        Expect(again with { LocalHash = "edited" }, Op.Download);
        Expect(again with { LocalHash = remote.Hash }, Op.Record);
        Expect(again with { Row = row, LocalHash = "edited" }, Op.Download);
        var copy = again with { First = Whole(FirstRunPolicy.LocalWins, OneSidePolicy.CopyOnly) };
        Expect(copy, Op.NeedHash);
        Expect(copy with { LocalHash = "edited" }, Op.Fail, nameof(TextKey.FailBothCopiesKept));
        Expect(copy with { Row = row }, Op.Record);
        var unbased = Input(row with { Base = null });
        Expect(unbased, Op.NeedHash);
        Expect(unbased with { LocalHash = "base" }, Op.Record);
        Expect(unbased with { First = Whole() }, Op.Record);
        Expect(unbased with { First = Whole(FirstRunPolicy.LocalWins), LocalHash = "edited" }, Op.Upload);
        Expect(unbased with { Row = unbased.Row with { Remote = null } }, Op.Upload);
        Expect(unbased with { Row = unbased.Row with { Local = null } }, Op.Download);
        var conflict = Input(row with { Local = pcEdit, Remote = cloudEdit });
        Expect(conflict with { First = Whole(FirstRunPolicy.LocalWins) }, Op.Upload);
        Expect(conflict with { Row = conflict.Row with { Remote = cloudEdit with { Modified = remote.Modified - 1 } } }, Op.Upload, nameof(TextKey.InfoNewestPcWon));
        Expect(conflict with { Row = conflict.Row with { Remote = cloudEdit with { Modified = remote.Modified } } }, Op.Upload, nameof(TextKey.InfoTiePcWon));
        Expect(conflict with { Now = Stamp }, Op.Upload, nameof(TextKey.InfoTiePcWon));
        var equalEdits = Input(row with { Local = pcEdit, Remote = cloudEdit with { Size = pcEdit.Size } });
        Expect(equalEdits, Op.NeedHash);
        Expect(equalEdits with { LocalHash = "edited" }, Op.Record);
        var first = conflict with { First = Whole(), Row = conflict.Row with { Base = null } };
        Expect(first with { First = Whole(FirstRunPolicy.LocalWins) }, Op.Upload);
        Expect(first with { First = Whole(FirstRunPolicy.DropboxWins) }, Op.Download);
        CheckBaselineComparison(Input(row with { Remote = cloudEdit }) with { First = Whole(FirstRunPolicy.DropboxWins) });
        CheckOnlineOnly(row);
        CheckFoldersAndNames(row);
        CheckHistory(deletion with { First = Whole(), IsDeletedName = true, Row = deletion.Row with { Base = null }, Clock = (TimeSpan.Zero, TimeSpan.Zero) });
        return Task.CompletedTask;
    }

    // Count calls on the actual decision path without a counter or test hook in the shipping planner.
    private static void CheckBaselineComparison(DecideInput input)
    {
        var path = Path.Combine(CoreLayoutChecks.Arguments.Root, "core", "SyncShark.Core", "Decide", "Decider.cs");
        var source = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetCompilationUnitRoot();
        var type = source.DescendantNodes().OfType<ClassDeclarationSyntax>().Single();
        var method = type.Members.OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.ValueText == nameof(Decider.LocalChanged));
        var body = method.Body!;
        var counted = type.ReplaceNode(body, body.WithStatements(body.Statements.Insert(0, SyntaxFactory.ParseStatement("ComparisonCount++;"))))
            .AddMembers(SyntaxFactory.ParseMemberDeclaration("public static int ComparisonCount;")!);
        var tree = CSharpSyntaxTree.Create(source.ReplaceNode(type, counted).AddUsings(SyntaxFactory.ParseCompilationUnit("using System;").Usings.Single()));
        // The test assembly is already a friend of Core; reuse that access for the instrumented copy.
        var build = CSharpCompilation.Create(typeof(DecideChecks).Assembly.GetName().Name, [tree],
            CoreLayoutChecks.References().Append(MetadataReference.CreateFromFile(typeof(Decider).Assembly.Location)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        var emitted = build.Emit(image);
        Check.Require(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var planner = System.Reflection.Assembly.Load(image.ToArray()).GetType(typeof(Decider).FullName!, true)!;
        var decide = planner.GetMethod(nameof(Decider.For))!.CreateDelegate<Func<DecideInput, Step>>();
        Check.Require(decide(input).Op == Op.Download && (int)planner.GetField("ComparisonCount")!.GetValue(null)! == 1,
            "A Dropbox edit in Sync again must download after comparing the local file to its base once.");
    }

    private static void CheckOnlineOnly(ItemRow row)
    {
        var local = row.Local!;
        var remote = row.Remote!;
        var wanted = Input(row) with { WantOnline = true };
        Expect(wanted, Op.Release);
        var touched = wanted with { Row = row with { Local = local with { MtimeTicks = local.MtimeTicks + 1 } } };
        Expect(touched, Op.NeedHash);
        Expect(touched with { LocalHash = remote.Hash }, Op.Release);
        Expect(touched with { LocalHash = "edited" }, Op.Upload);
        Expect(wanted with { Row = row with { LocalName = "FILE" } }, Op.RenameCaseRemote, target: "Dir/FILE");
        foreach (var replacement in new[] { remote with { Id = "replacement" }, remote with { Rev = "next" } })
        {
            var replaced = row with { Remote = replacement };
            Expect(wanted with { Row = replaced }, Op.Record);
            Expect(wanted with { Row = replaced with { Base = row.Base! with { RemoteId = replacement.Id, RemoteRev = replacement.Rev } } }, Op.Release);
        }

        var rebuilt = row with { Local = local with { Cloud = FileAttributes.Offline, FileId = local.FileId + 1, MtimeTicks = local.MtimeTicks + 1 } };
        var pointer = Input(rebuilt) with { WantOnline = true };
        Expect(pointer, Op.NeedHash);
        pointer = pointer with { LocalHash = remote.Hash };
        Expect(pointer, Op.Record);
        Expect(pointer with { WantOnline = false }, Op.Download);
        var deleted = pointer with { Row = rebuilt with { Remote = null } };
        Expect(deleted with { LocalHash = null }, Op.NeedHash);
        Expect(deleted, Op.DeleteLocal);
        Expect(deleted with { WantOnline = false }, Op.DeleteLocal);
        Expect(deleted with { Row = deleted.Row with { Local = rebuilt.Local! with { Cloud = default } } }, Op.Upload);
        var edit = remote with { Hash = "edited", Rev = "next" };
        var incoming = pointer with { Row = rebuilt with { Remote = edit } };
        Expect(incoming, Op.PlaceOnline);
        Expect(incoming with { WantOnline = false }, Op.Download);
        Expect(wanted with { Row = row with { Remote = edit } }, Op.Download);
        var arrival = wanted with { Row = row with { Local = null, Base = null } };
        Expect(arrival, Op.PlaceOnline);
        Expect(arrival with { WantOnline = false }, Op.Download);
        Expect(Input(row with { Remote = null, Base = null }), Op.Upload);
    }

    private static void CheckFoldersAndNames(ItemRow row)
    {
        var localFolder = row.Local! with { IsFolder = true };
        var remoteFolder = row.Remote! with { IsFolder = true };
        var savedFolder = row.Base! with { IsFolder = true };
        Expect(Input(row with { Local = localFolder }), Op.DeleteRemote);
        Expect(Input(row with { Remote = remoteFolder }), Op.DeleteLocal);
        Expect(Input(row with { Local = localFolder, Base = savedFolder }), Op.Download);
        Expect(Input(row with { Base = savedFolder }) with { LocalHash = "base" }, Op.Record);
        Expect(Input(row with { Local = localFolder, Base = null }), Op.DeleteRemote, nameof(TextKey.InfoTiePcWon));
        var first = Input(row with { Remote = remoteFolder, Base = null }) with { First = Whole() };
        Expect(first with { First = Whole(FirstRunPolicy.DropboxWins) }, Op.DeleteLocal);
        Expect(first with { First = Whole(FirstRunPolicy.LocalWins) }, Op.DeleteRemote);
        Expect(Input(row with { Local = localFolder, Remote = remoteFolder }), Op.Record);
        Expect(Input(row with { Local = localFolder, Remote = remoteFolder, RemoteName = "file", Base = null }), Op.Record);
        Expect(Input(row with { Local = localFolder, Remote = null, Base = savedFolder }), Op.DeleteLocal);
        Expect(Input(row with { Local = null, Remote = remoteFolder, Base = null }), Op.CreateLocalFolder);
        Expect(Input(row with { LocalName = "FILE" }), Op.RenameCaseRemote, target: "Dir/FILE");
        Expect(Input(row with { RemoteName = "file" }), Op.RenameCaseLocal, target: "Dir/file");
        Expect(Input(row with { LocalName = "FILE", RemoteName = "File.hop" }), Op.RenameCaseRemote, target: "Dir/FILE");
        Expect(Input(row with { LocalName = "FILE", RemoteName = "file" }), Op.Record, nameof(TextKey.InfoCapitalsDiffer));
    }

    private static void CheckHistory(DecideInput input)
    {
        Expect(input, Op.NeedDeletion);
        var history = input with { Deletion = new(true, Stamp.AddSeconds(1), "base") };
        Expect(history, Op.NeedHash);
        var matching = history with { LocalHash = "base" };
        Expect(matching, Op.DeleteLocal);
        Expect(matching with { LocalHash = "edited" }, Op.Upload);
        Expect(matching with { First = null }, Op.Upload);
        Expect(matching with { IsDeletedName = false }, Op.Upload);
        Expect(matching with { Now = Stamp.AddSeconds(-1) }, Op.Upload);
        Expect(matching with { Clock = null }, Op.Upload);
        Expect(matching with { Clock = (TimeSpan.Zero, TimeSpan.FromSeconds(1)) }, Op.Upload);
        Expect(matching with { Deletion = new(false, Stamp.AddSeconds(1), "base") }, Op.Upload);
        Expect(matching with { Deletion = new(true, null, "base") }, Op.Upload);
        Expect(matching with { Deletion = new(true, Stamp.AddSeconds(1), null) }, Op.Upload);
        var folder = input.Row with { Local = input.Row.Local! with { IsFolder = true } };
        Expect(input with { Row = folder }, Op.DeleteLocal);
        Expect(input with { Row = folder with { LastError = nameof(TextKey.InfoFolderKept) } }, Op.CreateRemoteFolder);
        Expect(input with { Row = folder with { LastError = $"{nameof(TextKey.InfoFolderKept)}\tchild" } }, Op.CreateRemoteFolder);
    }
}
