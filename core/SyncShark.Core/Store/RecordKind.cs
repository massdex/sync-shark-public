using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public enum RecordKind { Synced, Refused, Waiting, Lost, Failed, Unbase, Split, ExportOnly }
