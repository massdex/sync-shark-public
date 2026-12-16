namespace SyncShark.Core.Contracts;

/// <summary>PC folder picker actions on absolute directories, including before a pair exists.</summary>
public interface ISelectedFolders
{
    /// <summary>Create a child without replacement and return its identity for rename.</summary>
    LocalFacts CreateChild(string directory,string name);
    /// <summary>Rename the same child without replacing a sibling.</summary>
    void RenameChild(string directory,string oldName,string name,LocalFacts expected);
}
