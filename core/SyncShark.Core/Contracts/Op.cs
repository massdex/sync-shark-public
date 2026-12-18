namespace SyncShark.Core.Contracts;

public enum Op { Record, Upload, Download, CreateRemoteFolder, CreateLocalFolder, DeleteRemote, DeleteLocal, MoveRemote, MoveLocal, RenameCaseRemote, RenameCaseLocal, NeedHash, NeedDeletion, ExportOnly, Fail, Release, PlaceOnline, RenameRemote, Keep }
