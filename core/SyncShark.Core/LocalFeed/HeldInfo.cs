namespace SyncShark.Core.LocalFeed;

/// <summary>The identity, attributes, size, write time and link count read from one held handle.</summary>
internal sealed record HeldInfo(DirectoryIdentity Identity,FileAttributes Attributes,long Size,DateTimeOffset Modified,uint Links)
{ internal bool Folder => (Attributes & FileAttributes.Directory) != 0; }
