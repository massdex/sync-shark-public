using System.Text.Json.Serialization;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Create a single child under an account's Dropbox parent (empty or / for the root).</summary>
public sealed record CreateFolder([property: JsonRequired] string Account, [property: JsonRequired] string Parent, [property: JsonRequired] string ChildName)
{
    /// <summary>Builds the Dropbox path after validating the child as a single name.</summary>
    public string DropboxPath() {
        if (!PathNames.IsSingleSegment(ChildName)) throw new ArgumentException(Text.Get(TextKey.UnsafePathSegment));
        var parent = Parent.StartsWith('/') ? Parent[1..] : Parent;
        return "/" + PathNames.NormalizeInventoryPath(PathNames.Child(parent,ChildName));
    }
}
