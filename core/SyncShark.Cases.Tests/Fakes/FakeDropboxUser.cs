namespace SyncShark.Cases.Tests.Fakes;

/// <summary>External edits use the account tree without consuming writer faults or preconditions.</summary>
public sealed class FakeDropboxUser(FakeDropbox account)
{
    /// <summary>The account this user edits.</summary>
    public FakeDropbox Account => account;
    /// <summary>Creates a folder.</summary>
    public RemoteFacts CreateFolder(string path) => account.Tree.UserFolder(path);
    /// <summary>Creates a file.</summary>
    public RemoteFacts Create(string path, byte[] bytes, long? modified = null) => account.Tree.UserFile(path, bytes, modified, false);
    /// <summary>Writes a new version of a file.</summary>
    public RemoteFacts Edit(string path, byte[] bytes, long? modified = null) => account.Tree.UserFile(path, bytes, modified, true);
    /// <summary>Moves or renames an item.</summary>
    public void Move(string from, string to) => account.Tree.UserMove(from, to);
    /// <summary>Deletes an item.</summary>
    public void Delete(string path) => account.Tree.UserDelete(path);
}
