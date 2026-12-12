using System.IO;
using System.Text.Json.Serialization;
using SyncShark.Core.Contracts;
namespace SyncShark.Cli.Shared.Api;

/// <summary>The created folder's rename precondition. Windows cloud attribute bits need not name a FileAttributes member.</summary>
public sealed record CreatedLocalFolder([property: JsonRequired] long FileId, [property: JsonRequired] long Size,
    [property: JsonRequired] long MtimeTicks, [property: JsonRequired] int Cloud)
{
    internal static CreatedLocalFolder From(LocalFacts folder) => new(folder.FileId,folder.Size,folder.MtimeTicks,(int)folder.Cloud);
    internal LocalFacts Facts() => new(true,FileId,Size,MtimeTicks,(FileAttributes)Cloud);
}
