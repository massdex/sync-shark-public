namespace SyncShark.Core.Contracts;

public enum Op { Record, Upload, Download, CreateRemoteFolder, CreateLocalFolder, DeleteRemote, DeleteLocal, MoveRemote, MoveLocal, RenameCaseRemote, RenameCaseLocal, NeedHash, NeedDeletion, Fail }

public sealed record Step(Op Op, ItemRow Row, string? Target = null, string? Note = null, ItemRow? Other = null);

public sealed record Prepared(ItemRow Row, string? LocalHash, DeletionRecord? Deletion);
