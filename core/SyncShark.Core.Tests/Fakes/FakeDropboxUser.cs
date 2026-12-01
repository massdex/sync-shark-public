namespace SyncShark.Core.Tests.Fakes;

/// <summary>External edits use the account tree without consuming writer faults or preconditions.</summary>
public sealed class FakeDropboxUser(FakeDropbox account)
{
    public FakeDropboxUser() : this(new FakeDropbox(TimeProvider.System)) { }
    public FakeDropbox Account => account;
    public RemoteFacts CreateFolder(string path) => account.UserFolder(path);
    public RemoteFacts Create(string path, byte[] bytes, long? modified = null) => account.UserFile(path, bytes, modified, false);
    public RemoteFacts Edit(string path, byte[] bytes, long? modified = null) => account.UserFile(path, bytes, modified, true);
    public void Move(string from, string to) => account.UserMove(from, to);
    public void Delete(string path) => account.UserDelete(path);
}
