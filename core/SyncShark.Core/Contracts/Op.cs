namespace SyncShark.Core.Contracts;

/// <summary>The actions a decision can ask for: a change on one side, a record, or a fact that is still missing.</summary>
public enum Op { Record, Upload, Download, CreateRemoteFolder, CreateLocalFolder, DeleteRemote, DeleteLocal, MoveRemote, MoveLocal, RenameCaseRemote, RenameCaseLocal, NeedHash, NeedDeletion, ExportOnly, Fail, Release, PlaceOnline, RenameRemote, Keep }
