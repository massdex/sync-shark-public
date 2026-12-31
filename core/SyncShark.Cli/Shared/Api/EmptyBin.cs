using System.Text.Json.Serialization;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared.Api;

/// <summary>Previews emptying the private bin without deleting anything; an explicit false confirms permanent removal.
/// A preview answers with a <see cref="PrivateBinSize"/> for each bin; Recount asks the host to count again first. Folder names the one bin that is
/// emptied, waited for or counted; without it all are. Shown is the folder under which the question showed that bin; a bin that is shown under another one now is absent.</summary>
public sealed record EmptyBin([property: JsonRequired] bool Preview, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Recount = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] string? Folder = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] string? Shown = null);
